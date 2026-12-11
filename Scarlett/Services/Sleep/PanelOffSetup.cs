using Microsoft.Win32;
using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The screen-off set-up: installs the bundled Virtual Display Driver (Assets\VirtualDisplay) and what
    /// <see cref="PanelOff"/> switches it with, behind one admin prompt, and removes it again. Everything the screens
    /// need is here; the decisions are in <see cref="PanelOffSetupRules"/> and the elevated scripts in
    /// <see cref="PanelOffSetupScript"/>.
    /// </summary>
    internal static class PanelOffSetup
    {
        /// <summary>The state changed (after <see cref="Refresh"/>, a set-up or a removal). Raised on any thread.</summary>
        public static event Action? Changed;

        private static int _state = (int)PanelOffSetupState.NotOffered;
        private static int _running, _rideAlong, _known;
        private static string? _lastLogged;

        /// <summary>
        /// Where the set-up stands, as last read (<see cref="Refresh"/>): cheap, for a screen being drawn.
        /// <see cref="PanelOffSetupState.NotOffered"/> until the first reading.
        /// </summary>
        public static PanelOffSetupState State => (PanelOffSetupState)Volatile.Read(ref _state);

        /// <summary>
        /// The state has been read at least once. Until then <see cref="State"/> says "not offered" only because nothing
        /// is known yet: the update screen doesn't count its page as seen on that word (it would never come again).
        /// </summary>
        public static bool Known => Volatile.Read(ref _known) != 0;

        /// <summary>A set-up or a removal is waiting on its admin prompt or working.</summary>
        public static bool Running => Volatile.Read(ref _running) != 0;

        /// <summary>Read the state again in the background (startup, and whenever a screen that shows it opens).</summary>
        public static void Refresh() => _ = ReadAsync();

        /// <summary>
        /// One admin prompt: install or bring up to date. Does not throw. Afterwards the state is read again,
        /// <see cref="PanelOff"/> is told, and <see cref="Changed"/> is raised.
        /// </summary>
        public static Task<PanelOffSetupResult> SetUpAsync() => RunAsync(setUp: true);

        /// <summary>One admin prompt: remove everything the set-up added. Does not throw.</summary>
        public static Task<PanelOffSetupResult> RemoveAsync() => RunAsync(setUp: false);

        /// <summary>
        /// The set-up as a part of another elevated script (Enhanced sleep's own setup), or "" when it shouldn't ride
        /// along (<see cref="PanelOffSetupRules.RideAlong"/>). The part never ends the script it is in and never changes
        /// its exit code; call <see cref="RodeAlong"/> once that script has ended.
        /// </summary>
        public static string RideAlongScript()
        {
            bool claimed = false;
            try
            {
                if (!PanelOffSetupRules.RideAlong(State, SettingsStore.Data.DownloadMode)) return "";
                if (Busy() is string why) { DebugLogger.Log($"[Sleep] panel set-up: not riding along ({why})"); return ""; }
                if (Interlocked.Exchange(ref _running, 1) != 0) return "";
                claimed = true;
                string? part = Stage(PanelOffSetupScript.RideAlongScript, out string described);
                if (part == null)
                {
                    DebugLogger.Log("[Sleep] panel set-up: not riding along (the app folder or the account name can't go into a script)");
                    Volatile.Write(ref _running, 0);
                    return "";
                }
                Volatile.Write(ref _rideAlong, 1);
                DebugLogger.Log($"[Sleep] panel set-up: riding along in Enhanced sleep's admin prompt (state {State}, {described})");
                return part;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel set-up: not riding along: {ex.Message}");
                if (claimed && Volatile.Read(ref _rideAlong) == 0) Volatile.Write(ref _running, 0);
                return "";
            }
        }

        /// <summary>A script holding <see cref="RideAlongScript"/> has ended: read the state again and tell <see cref="PanelOff"/>.</summary>
        public static void RodeAlong()
        {
            if (Interlocked.Exchange(ref _rideAlong, 0) == 0) return;
            Volatile.Write(ref _running, 0);
            Unstage();
            _ = Task.Run(async () =>
            {
                var state = await ReadAsync().ConfigureAwait(false);
                DebugLogger.Log($"[Sleep] panel set-up: the ride-along ended; recorded result {RecordedResult() ?? "none"}, now {state}");
            });
        }

        /// <summary>What the player is told after <see cref="SetUpAsync"/> (a localized sentence).</summary>
        public static string SetUpMessage(PanelOffSetupResult result) => L10n.Get(result switch
        {
            PanelOffSetupResult.Done => "PanelOffSetupDone",
            PanelOffSetupResult.Declined => "PanelOffSetupDeclined",
            PanelOffSetupResult.AlreadyRunning => "PanelOffSetupBusy",
            _ => "PanelOffSetupFailed",
        });

        /// <summary>What the player is told after <see cref="RemoveAsync"/> (a localized sentence).</summary>
        public static string RemoveMessage(PanelOffSetupResult result) => L10n.Get(result switch
        {
            PanelOffSetupResult.Done => "PanelOffRemoveDone",
            PanelOffSetupResult.Declined => "PanelOffRemoveDeclined",
            PanelOffSetupResult.AlreadyRunning => "PanelOffSetupBusy",
            _ => "PanelOffRemoveFailed",
        });

        // ── Runs ──────────────────────────────────────────────────────────

        private static async Task<PanelOffSetupResult> RunAsync(bool setUp)
        {
            string what = setUp ? "set-up" : "removal";
            if (Interlocked.Exchange(ref _running, 1) != 0) return PanelOffSetupResult.AlreadyRunning;
            PanelOffSetupResult result;
            try
            {
                Changed?.Invoke();
                result = await RunLockedAsync(setUp, what).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel set-up: the {what} failed: {ex.Message}");
                result = PanelOffSetupResult.Failed;
            }
            finally
            {
                if (setUp) Unstage();
                Volatile.Write(ref _running, 0);
            }
            try { await ReadAsync().ConfigureAwait(false); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel set-up: reading the state after the {what} failed: {ex.Message}"); }
            return result;
        }

        private static async Task<PanelOffSetupResult> RunLockedAsync(bool setUp, string what)
        {
            // The device must stay as it is while download mode switches it, or while a switch isn't cleaned up.
            if (Busy() is string why)
            {
                DebugLogger.Log($"[Sleep] panel set-up: the {what} refused: {why}");
                return PanelOffSetupResult.Failed;
            }
            string? script;
            if (setUp)
            {
                string described = "";
                script = await Task.Run(() => Stage(PanelOffSetupScript.SetupScript, out described)).ConfigureAwait(false);
                DebugLogger.Log($"[Sleep] panel set-up: asking for admin to set up the screen-off ({described})");
            }
            else
            {
                script = PanelOffSetupScript.RemoveScript();
                DebugLogger.Log("[Sleep] panel set-up: asking for admin to remove the screen-off");
            }
            if (script == null)
            {
                DebugLogger.Log("[Sleep] panel set-up: the app folder or the account name can't go into a script");
                return PanelOffSetupResult.CouldNotStart;
            }
            if (ElevatedCommand.Arguments(script) is not { } arguments)
            {
                DebugLogger.Log($"[Sleep] panel set-up: the {what} script ({script.Length} characters) is too long for Windows to start, even compressed");
                return PanelOffSetupResult.CouldNotStart;
            }
            var (startError, exitCode) = await RunElevatedAsync(arguments, what).ConfigureAwait(false);
            var result = PanelOffSetupRules.Result(startError, exitCode);
            string step = PanelOffSetupScript.StepName(exitCode);
            DebugLogger.Log(result == PanelOffSetupResult.Failed
                ? $"[Sleep] panel set-up: the {what} FAILED at '{step}' (exit {exitCode}){(setUp ? "; see setup.log in Program Files\\Scarlett\\VirtualDisplay" : "")}"
                : $"[Sleep] panel set-up: the {what} ended: {result}{(exitCode is { } code ? $" (exit {code})" : startError is { } error ? $" (start error {error})" : "")}");
            return result;
        }

        /// <summary>As FpsService runs its setup: powershell.exe as administrator, hidden; a declined prompt is error 1223.</summary>
        private static async Task<(int? StartError, int? ExitCode)> RunElevatedAsync(string arguments, string what)
        {
            try
            {
                // Off the UI thread: Process.Start waits for the admin prompt.
                using var p = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                })).ConfigureAwait(false);
                if (p == null) return (-1, null);
                await p.WaitForExitAsync().ConfigureAwait(false);
                return (null, p.ExitCode);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DebugLogger.Log(ex.NativeErrorCode == PanelOffSetupRules.PromptDeclined
                    ? $"[Sleep] panel set-up: admin prompt for the {what} declined"
                    : $"[Sleep] panel set-up: couldn't start the {what} ({ex.NativeErrorCode}: {ex.Message})");
                return (ex.NativeErrorCode, null);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel set-up: the {what} didn't run: {ex.Message}");
                return (-1, null);
            }
        }

        /// <summary>
        /// Why nothing may touch the device right now, or null: a sleep flow under way (download mode may be switching
        /// it), a switch of Scarlett's not cleaned up, or the virtual display still turning off.
        /// </summary>
        private static string? Busy()
        {
            if (SleepCoordinator.Active) return "a sleep flow is under way";
            if (PanelOff.IgnoringDisplayNotices) return "a display switch is under way";
            if (!PanelOff.TurningOff.IsCompleted) return "the virtual display is still turning off";
            if (PanelOff.SwitchLeft) return "a switch of the panel isn't cleaned up yet";
            return null;
        }

        /// <summary>
        /// Writes the set-up's body (<see cref="PanelOffSetupScript.SetupBody"/>) to Scarlett's own folder and returns
        /// the short script that checks and runs it (<paramref name="loader"/>: standalone or riding along), or null when
        /// an input can't go into a script. The body is far longer than a command line can carry.
        /// </summary>
        private static string? Stage(Func<string, string, string?> loader, out string described)
        {
            var (source, user, width, height) = Inputs();
            described = $"for {user}, {width} x {height}, from {source}";
            if (PanelOffSetupScript.SetupBody(source, user, width, height) is not { } body) return null;
            string file = StagedFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, body, new System.Text.UTF8Encoding(false));
            return loader(file, PanelOffSetupScript.Sha256(body));
        }

        /// <summary>The set-up's body is only needed while its script runs.</summary>
        private static void Unstage()
        {
            try { if (File.Exists(StagedFile)) File.Delete(StagedFile); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel set-up: its script file wasn't removed: {ex.Message}"); }
        }

        /// <summary>In LocalState, whose real path elevated PowerShell sees too (not a redirected AppData path).</summary>
        private static string StagedFile => Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "virtual-display", "setup.ps1");

        /// <summary>What the script is given: the app's own driver files, the signed-in user, and the built-in panel's size.</summary>
        private static (string Source, string User, int Width, int Height) Inputs()
        {
            string source = Path.Combine(AppContext.BaseDirectory, "Assets", "VirtualDisplay");
            string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            var (width, height) = PanelSize();
            return (source, user, width, height);
        }

        /// <summary>
        /// The built-in panel's current mode, for the virtual monitor's one mode: the primary display's, read when the
        /// desktop is on the built-in panel only (then that is the panel). 1920 × 1080 otherwise.
        /// </summary>
        private static (int Width, int Height) PanelSize()
        {
            try
            {
                uint layout = DisplayLayout.Current();
                if (layout != PanelOffRules.BuiltInOnly)
                    DebugLogger.Log($"[Sleep] panel set-up: the layout is '{PanelOffRules.LayoutName(layout)}', so the panel's size isn't read; {PanelOffSetupScript.FallbackWidth} x {PanelOffSetupScript.FallbackHeight}");
                else
                {
                    var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                    if (EnumDisplaySettings(null, -1 /* ENUM_CURRENT_SETTINGS */, ref mode)
                        && PanelOffSetupScript.ValidSize((int)mode.dmPelsWidth, (int)mode.dmPelsHeight))
                        return ((int)mode.dmPelsWidth, (int)mode.dmPelsHeight);
                    DebugLogger.Log($"[Sleep] panel set-up: the panel's size couldn't be read ({mode.dmPelsWidth} x {mode.dmPelsHeight}); {PanelOffSetupScript.FallbackWidth} x {PanelOffSetupScript.FallbackHeight}");
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel set-up: the panel's size couldn't be read ({ex.Message}); {PanelOffSetupScript.FallbackWidth} x {PanelOffSetupScript.FallbackHeight}"); }
            return (PanelOffSetupScript.FallbackWidth, PanelOffSetupScript.FallbackHeight);
        }

        // ── Reading ───────────────────────────────────────────────────────

        /// <summary>Reads the state in the background, hands the reading to <see cref="PanelOff"/>, keeps it, raises <see cref="Changed"/>.</summary>
        private static async Task<PanelOffSetupState> ReadAsync()
        {
            var reading = Task.Run(Read);
            PanelOff.UseSetup(reading);
            var state = await reading.ConfigureAwait(false);
            Volatile.Write(ref _state, (int)state);
            Volatile.Write(ref _known, 1);
            try { Changed?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] panel set-up: a Changed handler failed: {ex.Message}"); }
            return state;
        }

        private static PanelOffSetupState Read()
        {
            try
            {
                if (!Offered())
                {
                    LogOnce("[Sleep] panel set-up: not offered on this device");
                    return PanelOffSetupState.NotOffered;
                }
                var install = ReadInstall();
                var state = PanelOffSetupRules.State(true, install);
                LogOnce($"[Sleep] panel set-up: {state} (tasks {install.Tasks}, device {install.Device}, marker {install.Marker}, "
                    + $"driver {install.DriverVersion ?? "none"}, layout {install.Layout?.ToString() ?? "none"}, result {RecordedResult() ?? "none"})");
                return state;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] panel set-up: couldn't read the state: {ex.Message}");
                return PanelOffSetupState.NotOffered;
            }
        }

        /// <summary>Enhanced sleep can run here, on a Windows the bundled driver is built for, on a device it was proven on.</summary>
        private static bool Offered() =>
            PowerButtonService.CanRun
            && RuntimeInformation.OSArchitecture == Architecture.X64
            && Handheld.Current.PowerButton?.PanelOffProven == true;

        /// <summary>What can be read without admin rights: the tasks, the device (present or not), Scarlett's record.</summary>
        private static PanelOffInstall ReadInstall()
        {
            bool tasks = PanelOff.TasksExist();
            bool? device = PanelOff.VirtualDeviceExists();
            if (device == null) DebugLogger.Log("[Sleep] panel set-up: the display devices couldn't be listed; counted as no virtual display");
            using var key = OpenMarker();
            string? version = key?.GetValue(PanelOffSetupScript.DriverVersionValue) as string;
            int? layout = key?.GetValue(PanelOffSetupScript.LayoutValue) is int value ? value : null;
            return new PanelOffInstall(tasks, device == true, key != null, version, layout);
        }

        /// <summary>The result the set-up last recorded ("ok", "running", or the failed step), or null.</summary>
        private static string? RecordedResult()
        {
            try
            {
                using var key = OpenMarker();
                return key?.GetValue(PanelOffSetupScript.ResultValue) as string;
            }
            catch { return null; }
        }

        /// <summary>Scarlett's key in the 64-bit view of HKLM (the set-up writes it from 64-bit PowerShell), or null.</summary>
        private static RegistryKey? OpenMarker()
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            return machine.OpenSubKey(PanelOffSetupScript.MarkerKey);
        }

        private static void LogOnce(string line)
        {
            if (Interlocked.Exchange(ref _lastLogged, line) != line) DebugLogger.Log(line);
        }

        // The display form of DEVMODE, as TouchScreenInput reads it.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public uint dmFields;
            public int dmPositionX, dmPositionY;
            public uint dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE devMode);
    }
}
