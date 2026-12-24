using System;
using Microsoft.Win32;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading.Tasks;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// Turns Armoury Crate's background services off (Scarlett power control) or back on (Armoury Crate control).
    /// Changing services needs admin rights, so this runs one elevated PowerShell command (one admin prompt).
    /// </summary>
    public static class ArmouryCrateServices
    {
        // The services that apply Armoury Crate's operating modes and power limits.
        private static string[] Services => ArmouryCrateScripts.Services;

        /// <summary>True when Armoury Crate's mode service is running.</summary>
        public static bool Running => Status(Services[0]) == ServiceControllerStatus.Running;

        /// <summary>True when Armoury Crate's services are on this PC (it can be removed, usually for G-Helper).</summary>
        public static bool Installed => Services.Any(name => Status(name) != null);

        /// <summary>
        /// A service's status, or null when it isn't installed. Asked of Windows directly: ServiceController answers "not
        /// installed" by throwing, and the look for control software asks every 15 seconds.
        /// </summary>
        private static ServiceControllerStatus? Status(string name)
        {
            IntPtr manager = OpenSCManager(null, null, 1 /*SC_MANAGER_CONNECT*/);
            if (manager == IntPtr.Zero) return null;
            IntPtr service = OpenService(manager, name, 4 /*SERVICE_QUERY_STATUS*/);
            bool read = QueryServiceStatus(service, out var status);
            if (service != IntPtr.Zero) CloseServiceHandle(service);
            CloseServiceHandle(manager);
            return read ? (ServiceControllerStatus)status.CurrentState : null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS { public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint; }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll")] private static extern bool QueryServiceStatus(IntPtr service, out SERVICE_STATUS status);
        [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr handle);

        /// <summary>
        /// With Scarlett in control, why Armoury Crate is no longer switched off, or null when it still is. Other tools
        /// switch it back on behind Scarlett's back (Winhanced's uninstaller does, for one): then both fight over power
        /// limits, and the Command Center button opens ASUS's widget again. Scarlett's handoff keeps its own widget in the
        /// slot whenever Armoury Crate is off, so Armoury Crate's widget there means something else put it back.
        /// </summary>
        public static string? TakenBackReason()
        {
            try
            {
                foreach (var name in Services)
                {
                    using var sc = new ServiceController(name);
                    ServiceControllerStatus status;
                    ServiceStartMode start;
                    try { status = sc.Status; start = sc.StartType; }
                    catch (InvalidOperationException) { continue; } // not installed
                    if (status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) return $"{name} is running";
                    if (start != ServiceStartMode.Disabled) return $"{name} is set to start ({start})";
                }
                using var config = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration");
                if (config?.GetValue("OEMGameBarWidget") is string slot
                    && string.Equals(slot, ArmouryCrateWidget, StringComparison.OrdinalIgnoreCase) && WidgetInstalled == true)
                    return "the Command Center button opens Armoury Crate's widget";
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Armoury Crate check failed: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// The counterpart of <see cref="TakenBackReason"/>: true when both services are installed, disabled and stopped,
        /// the way Scarlett's handoff leaves them. Read without admin rights; false when anything can't be read.
        /// </summary>
        public static bool SwitchedOff()
        {
            try
            {
                var states = Services.Select(name =>
                {
                    using var sc = new ServiceController(name);
                    try { return new OemServiceState(name, true, sc.StartType == ServiceStartMode.Disabled, sc.Status == ServiceControllerStatus.Stopped); }
                    catch (InvalidOperationException) { return new OemServiceState(name, false, false, false); } // not installed
                }).ToArray();
                return UnfinishedSwitch.OemSwitchedOff(states);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Power] Armoury Crate check failed: {ex.Message}");
                return false;
            }
        }

        private const string AppModelRepository = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository";

        /// <summary>
        /// Whether Scarlett's Game Bar widget is installed for this user; null when that can't be read. Windows lists
        /// this account's packages by full name under Repository\Packages. Until 0.2.1 this looked for a
        /// Repository\Families key, which current Windows 11 doesn't have (checked on a ROG Xbox Ally X on 2026-12-07,
        /// with the widget installed), so it always said no; that key still counts where it exists.
        /// </summary>
        internal static bool? WidgetInstalled
        {
            get
            {
                try
                {
                    string family = WidgetFamily;
                    using (var families = Registry.CurrentUser.OpenSubKey(AppModelRepository + @"\Families\" + family))
                        if (families != null && families.SubKeyCount > 0) return true;
                    using var packages = Registry.CurrentUser.OpenSubKey(AppModelRepository + @"\Packages");
                    if (packages == null) return null;
                    foreach (var name in packages.GetSubKeyNames())
                        if (ArmouryCrateScripts.PackageInFamily(name, family)) return true;
                    return false;
                }
                catch { return null; }
            }
        }

        /// <summary>Whether Windows loads sideloaded packages (Developer Mode), which Game Bar needs for Scarlett's widget: for the log.</summary>
        internal static string DeveloperMode
        {
            get
            {
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock");
                    return key?.GetValue("AllowDevelopmentWithoutDevLicense") is int on && on != 0 ? "on" : "off";
                }
                catch { return "(unreadable)"; }
            }
        }

        /// <summary>
        /// What is in Game Bar's device widget slot now (OEMGameBarWidget), for the log: "(none)" when unset, or "(unreadable)".
        /// Read without admin rights.
        /// </summary>
        internal static string WidgetSlot
        {
            get
            {
                try
                {
                    using var config = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GamingConfiguration");
                    return config?.GetValue("OEMGameBarWidget") as string is { Length: > 0 } slot ? slot : "(none)";
                }
                catch { return "(unreadable)"; }
            }
        }

        /// <summary>Scarlett's Game Bar widget package (same publisher as Scarlett).</summary>
        public static string WidgetFamily
        {
            get
            {
                try { return "ScarlettWidget_" + Windows.ApplicationModel.Package.Current.Id.PublisherId; }
                catch { return "ScarlettWidget_33vtajdqryaqa"; }
            }
        }

        /// <summary>Game Bar link that opens Scarlett's Command Center widget.</summary>
        public static string WidgetUri => $"ms-gamebar:activate/{WidgetFamily}_App_CommandCenter";

        private const string ArmouryCrateWidget = ArmouryCrateScripts.ArmouryCrateWidget;

        /// <summary>
        /// The Game Bar slot change for the handoff (<see cref="ArmouryCrateScripts.SlotScript"/>), with whether Scarlett's
        /// widget is installed read here, unelevated, for the player rather than by the elevated script.
        /// </summary>
        internal static string SlotScript(bool scarlett, string? makersWidget = ArmouryCrateWidget)
        {
            // Unknown counts as installed: the installer puts the widget in with Scarlett, and a slot left on the
            // maker's widget is the worse mistake (the Command Center button then opens that one).
            bool installed = scarlett && WidgetInstalled != false;
            if (scarlett && !installed) DebugLogger.Log("[Power] Scarlett's widget isn't installed for this user: the Game Bar slot stays as it is");
            return ArmouryCrateScripts.SlotScript(scarlett, installed, WidgetFamily, makersWidget);
        }

        /// <param name="enabled">Armoury Crate's services on (it gets the device) or off.</param>
        /// <param name="scarlettWidget">Scarlett's widget goes in Game Bar's device slot; otherwise what was there before
        /// goes back. Only Armoury Crate getting the device should put its widget back: with its services off (Scarlett,
        /// G-Helper or Handheld Companion in control) that widget is dead, while Scarlett's shows who is.</param>
        /// <param name="others">What switches the third-party apps off, or the one that gets the device on
        /// (<see cref="ControlSoftware"/>). Runs after Armoury Crate's own change, inside the same rollback.</param>
        internal static string ChangeScript(bool enabled, bool scarlettWidget, string others = "") =>
            ArmouryCrateScripts.ChangeScript(enabled, SlotScript(scarlettWidget), others);

        /// <param name="onStep">Gets each progress marker the handoff writes (see <see cref="RunElevatedAsync"/>).</param>
        public static Task<bool> SetEnabledAsync(bool enabled, bool scarlettWidget, string others = "", Action<string>? onStep = null)
        {
            DebugLogger.Log($"[Power] {(enabled ? "re-enabling" : "stopping")} Armoury Crate services{(others.Length > 0 ? ", switching other device control software" : "")}");
            return RunElevatedAsync(ChangeScript(enabled, scarlettWidget, others), onStep);
        }

        private static volatile bool s_startBlocked;

        /// <summary>
        /// The last elevated script was kept from running: its file couldn't be written, Windows or security software refused
        /// to start it, or the file was missing or changed by then (<see cref="ElevatedCommand.Blocked"/>). So what the player
        /// is told doesn't blame the admin prompt. A caller that may fail before it gets that far clears it first.
        /// </summary>
        internal static bool StartBlocked { get => s_startBlocked; set => s_startBlocked = value; }

        // Where the handoff leaves its progress markers (under HKLM).
        private const string StepKey = @"SOFTWARE\Scarlett", StepValue = "ControlSwitchStep";

        /// <summary>
        /// Run a PowerShell script as administrator (one admin prompt). True when it ran and exited with 0.
        /// The script can call <c>Step 'name'</c> as it goes, and each marker reaches <paramref name="onStep"/> while it
        /// runs, starting with "approved" once the prompt is answered. An elevated process has no easy way to talk back,
        /// so the marker goes into HKLM\SOFTWARE\Scarlett: only an administrator can write there, and anyone can read it.
        /// A random number tags this run's markers, so one left from an earlier handoff is never taken for this one's.
        /// The script goes in through a file that is checked before it runs (<see cref="ElevatedCommand"/>).
        /// </summary>
        internal static async Task<bool> RunElevatedAsync(string script, Action<string>? onStep = null)
        {
            StartBlocked = false;
            string nonce = Random.Shared.NextInt64(1, long.MaxValue).ToString(CultureInfo.InvariantCulture);
            string full = StepPrologue(nonce) + script;
            using var staged = ElevatedScripts.Stage(full, "[Power] handoff");
            if (staged == null) { StartBlocked = true; return false; }
            try
            {
                // Off the UI thread: Process.Start doesn't return until the admin prompt is answered, and pumps messages
                // meanwhile, so the caller's handler (a controller press) would still be running under the prompt.
                using var process = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", staged.Arguments)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                }));
                if (process == null) return false;
                if (onStep == null) await process.WaitForExitAsync();
                else await WatchStepsAsync(process, nonce, onStep);
                StartBlocked = ElevatedCommand.Blocked(null, process.ExitCode);
                DebugLogger.Log($"[Power] device control handoff exited with {process.ExitCode}{(StartBlocked ? ": the script file was missing or changed, so nothing ran" : "")}");
                return process.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                StartBlocked = ElevatedCommand.Blocked(ex.NativeErrorCode, null);
                DebugLogger.Log($"[Power] could not start the elevated handoff ({ex.NativeErrorCode}{(StartBlocked ? ": blocked by Windows or security software" : "")})");
                return false;
            }
        }

        /// <summary>
        /// Defines Step for the script and marks the prompt as answered. A marker must never fail the handoff, so Step
        /// swallows its own errors (the scripts set $ErrorActionPreference = 'Stop').
        /// </summary>
        private static string StepPrologue(string nonce) => $$"""
            function Step($s) {
                try {
                    if (-not (Test-Path 'HKLM:\{{StepKey}}')) { New-Item 'HKLM:\{{StepKey}}' -Force -ErrorAction Stop | Out-Null }
                    Set-ItemProperty 'HKLM:\{{StepKey}}' {{StepValue}} "{{nonce}} $s" -ErrorAction Stop
                } catch { }
            }
            Step 'approved'

            """;

        /// <summary>
        /// Until the handoff exits: read its marker about every 150 ms and pass on each new one from this run, then read
        /// once more after it exited. A marker replaced between two reads is missed; the caller reports its step anyway.
        /// </summary>
        private static async Task WatchStepsAsync(Process process, string nonce, Action<string> onStep)
        {
            string prefix = nonce + " ";
            string? last = null;
            var exited = process.WaitForExitAsync();
            while (true)
            {
                bool done = exited.IsCompleted;
                if (ReadStep() is { } marker && marker != last && marker.StartsWith(prefix, StringComparison.Ordinal))
                {
                    last = marker;
                    try { onStep(marker.Substring(prefix.Length)); }
                    catch (Exception ex) { DebugLogger.Log($"[Power] reporting a handoff step failed: {ex.Message}"); }
                }
                if (done) break;
                await Task.WhenAny(exited, Task.Delay(150));
            }
            await exited;
        }

        private static string? ReadStep()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(StepKey);
                return key?.GetValue(StepValue) as string;
            }
            catch { return null; }
        }
    }
}
