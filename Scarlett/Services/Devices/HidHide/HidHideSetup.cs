using Microsoft.Win32;
using Scarlett.Services.Drivers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>One reading of HidHide and Scarlett's record (<see cref="HidHideSetup.ReadAsync"/>).</summary>
    /// <param name="State">Where the set-up stands (<see cref="HidHideSetupRules.Assess"/>).</param>
    /// <param name="Block">Whether the button is free at this start (<see cref="HidHideSetupRules.Block"/>).</param>
    /// <param name="Installed">HidHide's tool is installed.</param>
    /// <param name="HidHide">HidHide's settings, or null when not installed or its tool didn't answer.</param>
    /// <param name="PadPaths">The controller's HID paths and their USB parents.</param>
    /// <param name="Programs">The two programs kept from the controller.</param>
    /// <param name="Record">Scarlett's record, or null.</param>
    internal sealed record HidHideReading(
        SystemButtonSetupState State,
        SystemButtonBlock Block,
        bool Installed,
        HidHideState? HidHide,
        IReadOnlyCollection<string> PadPaths,
        IReadOnlyList<string> Programs,
        HidHideRecord? Record);

    /// <summary>
    /// Setting up HidHide for the system button from Scarlett (<see cref="ISystemButtonSetup"/>), behind one admin prompt:
    /// the bundled installer (Assets\HidHide) when HidHide isn't installed, then the device's controller hidden from
    /// explorer.exe and ShellHost.exe in inverse mode, a record of what Scarlett added, and a start-up task that takes it
    /// out again once Scarlett is uninstalled. The decisions are in <see cref="HidHideSetupRules"/>, the elevated scripts in
    /// <see cref="HidHideSetupScript"/>. Never restarts the device or the controller: restarting the controller's device
    /// stack is vetoed by Scarlett itself and upset Steam on the Ally, so the change waits for a restart.
    /// <para>
    /// Every reading also repairs the one dangerous case at once (<see cref="HidHideSetupRules.RepairPlan"/>), without a
    /// prompt: HidHide's tool needs no admin rights for that. Whether it took is read back (<see cref="Repaired"/>,
    /// <see cref="RepairFailed"/>).
    /// </para>
    /// </summary>
    internal sealed class HidHideSetup : ISystemButtonSetup
    {
        private readonly Func<IReadOnlyCollection<string>> _controllerPaths;
        private readonly Func<IReadOnlyCollection<string>, IReadOnlyCollection<string>> _parentPaths;
        private readonly SemaphoreSlim _reading = new(1, 1);
        private int _state = (int)SystemButtonSetupState.Unknown;
        private int _known, _running, _bus, _repaired, _repairFailed;
        private string? _lastLogged;

        /// <summary>The dev preview's state (dev-hidhide, Debug builds), or -1 when there is none.</summary>
        private int _previewState = -1;
        private readonly bool _previewBus;

        /// <param name="controllerPaths">The instance paths of the device's own controller (HID), as Windows' device manager has them; blocks briefly.</param>
        /// <param name="parentPaths">The USB parents of those paths, hidden with them; blocks briefly.</param>
        internal HidHideSetup(Func<IReadOnlyCollection<string>> controllerPaths, Func<IReadOnlyCollection<string>, IReadOnlyCollection<string>> parentPaths)
        {
            _controllerPaths = controllerPaths;
            _parentPaths = parentPaths;
            if (HidHideSetupRules.ParsePreview(DevPreview.HidHide) is { } preview)
            {
                _previewState = (int)preview.State;
                _previewBus = preview.Bus;
                if (preview.Repaired) _repaired = 1;
                if (preview.RepairFailed) _repairFailed = 1;
                DebugLogger.Log($"[SystemButton] dev preview: HidHide set-up shown as {preview.State}{(preview.Bus ? ", Synthetic Gamepad Bus present" : "")}"
                    + $"{(preview.Repaired ? ", repaired" : "")}{(preview.RepairFailed ? ", repair failed" : "")}; no prompt, tool or registry is used");
            }
            else if (DevPreview.HidHide != null)
                DebugLogger.Log($"[SystemButton] dev preview: dev-hidhide '{DevPreview.HidHide}' isn't a known state; ignored");
        }

        public SystemButtonSetupState State => (SystemButtonSetupState)Volatile.Read(ref _state);
        public bool Known => Volatile.Read(ref _known) != 0;
        public bool Running => Volatile.Read(ref _running) != 0;
        public bool SyntheticBusPresent => Volatile.Read(ref _bus) != 0;
        public bool Repaired => Volatile.Read(ref _repaired) != 0;
        public bool RepairFailed => Volatile.Read(ref _repairFailed) != 0;
        public event Action? Changed;

        private bool Previewing => Volatile.Read(ref _previewState) >= 0;

        public void Refresh() => _ = ReadAsync();

        public Task<SystemButtonSetupResult> SetUpAsync() => RunAsync(setUp: true);

        public Task<SystemButtonSetupResult> RemoveAsync() => RunAsync(setUp: false);

        /// <summary>
        /// How long the app waits on the elevated set-up or removal. Its installer and uninstaller waits are 10 minutes each;
        /// past this the run is reported as failed, but nothing is stopped (an installer must never be cut off half-way).
        /// </summary>
        private static readonly TimeSpan ElevatedLimit = TimeSpan.FromMinutes(15);

        /// <summary>
        /// The elevated run the app stopped waiting for (<see cref="ElevatedLimit"/>), kept so no new run starts while it is
        /// still going; the scripts' own lock (<see cref="HidHideSetupScript.RunLock"/>) refuses one too.
        /// </summary>
        private static Process? s_unfinished;

        /// <summary>A run the app stopped waiting for is still going (then it is let go once it has ended).</summary>
        private static bool UnfinishedRunGoing()
        {
            var p = Interlocked.CompareExchange(ref s_unfinished, null, null);
            if (p == null) return false;
            try { if (!p.HasExited) return true; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            if (Interlocked.CompareExchange(ref s_unfinished, null, p) == p) p.Dispose();
            return false;
        }

        /// <summary>The bundled installer, in the app's package (copied there as content, like Assets\VirtualDisplay).</summary>
        private static string BundledInstaller => Path.Combine(AppContext.BaseDirectory, "Assets", "HidHide", HidHideSetupScript.InstallerName);

        // ── Reading ───────────────────────────────────────────────────────

        /// <summary>
        /// Reads HidHide, the record and the controller off the UI thread (one reading at a time), runs the repair when
        /// needed, keeps the state and raises <see cref="Changed"/>. Never throws.
        /// </summary>
        internal async Task<HidHideReading> ReadAsync()
        {
            HidHideReading reading;
            await _reading.WaitAsync().ConfigureAwait(false);
            try { reading = await Task.Run(Read).ConfigureAwait(false); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemButton] reading HidHide failed: {ex.Message}");
                reading = new HidHideReading(SystemButtonSetupState.Unknown, SystemButtonBlock.NoDriver, false, null,
                    Array.Empty<string>(), Array.Empty<string>(), null);
            }
            finally { _reading.Release(); }
            Volatile.Write(ref _state, (int)reading.State);
            Volatile.Write(ref _known, 1);
            RaiseChanged();
            return reading;
        }

        private HidHideReading Read()
        {
            if (Previewing)
            {
                var state = (SystemButtonSetupState)Volatile.Read(ref _previewState);
                Volatile.Write(ref _bus, _previewBus ? 1 : 0);
                return new HidHideReading(state, HidHideSetupRules.PreviewBlock(state), false, null, Array.Empty<string>(), Array.Empty<string>(), null);
            }

            var hid = _controllerPaths();
            var pad = hid.Concat(hid.Count > 0 ? _parentPaths(hid) : Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var programs = HidHideSetupRules.Programs(windows);
            var record = ReadRecord();
            var (tool, version) = HidHideTool.Find();
            HidHideState? hidHide = null;
            if (tool != null)
            {
                hidHide = HidHideTool.Read(tool);
                if (hidHide == null)
                {
                    // The control device can be busy for a moment (another app changing it): once more.
                    Thread.Sleep(2000);
                    hidHide = HidHideTool.Read(tool);
                }
                if (hidHide != null && HidHideSetupRules.RepairPlan(hidHide, record) is { Count: > 0 } repair)
                {
                    DebugLogger.Log("[SystemButton] HidHide's inverse mode is off while Scarlett's controller paths are hidden: the controller is hidden from games. Unhiding Scarlett's paths now");
                    HidHideTool.RunAll(tool, repair);
                    var after = HidHideTool.Read(tool);
                    // Only a reading that shows the paths gone counts: the tool can fail, or another app can hide them again.
                    if (HidHideSetupRules.RepairTook(after, repair))
                    {
                        Interlocked.Exchange(ref _repaired, 1);
                        Interlocked.Exchange(ref _repairFailed, 0);
                        DebugLogger.Log("[SystemButton] the repair took: Scarlett's controller paths are no longer hidden");
                    }
                    else
                    {
                        Interlocked.Exchange(ref _repairFailed, 1);
                        DebugLogger.Log(after == null
                            ? "[SystemButton] the repair may not have taken: HidHide's settings can't be read back. Remove Scarlett's set-up to take its entries out"
                            : $"[SystemButton] the repair didn't take: still hidden in normal mode [{string.Join(", ", after.Devices)}]. Remove Scarlett's set-up to take its entries out");
                    }
                    hidHide = after ?? hidHide;
                }
                else if (hidHide != null && Interlocked.Exchange(ref _repairFailed, 0) != 0)
                    DebugLogger.Log("[SystemButton] the danger a repair couldn't fix is gone");
            }
            else if (Interlocked.Exchange(ref _repairFailed, 0) != 0)
                DebugLogger.Log("[SystemButton] HidHide is gone, and with it the danger a repair couldn't fix");
            Volatile.Write(ref _bus, SyntheticBus() ? 1 : 0);
            // HidHide's filter only matters when Scarlett installed HidHide, and reading it costs a little: only then.
            var signs = new HidHideShellSigns(LastBootUtc(), OldestStartUtc("explorer"), OldestStartUtc("ShellHost"),
                record?.InstalledAtUtc != null && hid.Count > 0 ? HidHideTool.FilterAttached(hid) : null);
            var setupState = HidHideSetupRules.Assess(hidHide, tool != null, version, pad, record, signs, windows);
            var block = HidHideSetupRules.Block(hidHide, tool != null, hid, programs, record, signs);
            LogOnce($"[SystemButton] HidHide set-up: {setupState}, button {block} (tool {(tool == null ? "none" : version?.ToString() ?? "version unknown")}, "
                + (hidHide == null ? "settings unread" : $"hiding {hidHide.Cloak}, inverse {hidHide.Inverse}, devices [{string.Join(", ", hidHide.Devices)}], programs [{string.Join(", ", hidHide.Apps)}]")
                + $", controller [{string.Join(", ", pad)}], record {(record == null ? "none" : $"{record.Change} at {record.ChangedAtUtc:o}{(record.InstalledAtUtc is { } installed ? $", installed at {installed:o}" : "")}")}"
                + $", boot {signs.LastBootUtc:yyyy-MM-dd HH:mm}Z, explorer {Started(signs.ExplorerStartedUtc)}, ShellHost {Started(signs.ShellHostStartedUtc)}"
                + $"{(signs.FilterAttached is { } attached ? $", filter {(attached ? "in the stack" : "not in the stack")}" : "")}"
                + $"{(SyntheticBusPresent ? ", Synthetic Gamepad Bus present" : "")})");
            return new HidHideReading(setupState, block, tool != null, hidHide, pad, programs, record);
        }

        private static string Started(DateTime? utc) => utc is { } at ? $"{at:yyyy-MM-dd HH:mm:ss}Z" : "unknown";

        /// <summary>
        /// When Windows last started: now less the time since (which counts sleep and hibernation too). With fast startup a
        /// shutdown doesn't reset it, which is why the shell's start times come first (<see cref="HidHideSetupRules.Pending"/>).
        /// </summary>
        private static DateTime LastBootUtc() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

        /// <summary>
        /// When the oldest process of that name in Scarlett's own session started (the shell's, not a later folder window's),
        /// or null when none runs or none can be read.
        /// </summary>
        private static DateTime? OldestStartUtc(string processName)
        {
            DateTime? oldest = null;
            int session;
            using (var self = Process.GetCurrentProcess()) session = self.SessionId;
            Process[] found;
            try { found = Process.GetProcessesByName(processName); }
            catch (InvalidOperationException) { return null; }
            foreach (var process in found)
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId != session) continue;
                        var start = process.StartTime.ToUniversalTime();
                        if (oldest == null || start < oldest) oldest = start;
                    }
                    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                }
            }
            return oldest;
        }

        /// <summary>Scarlett's record in the 64-bit view of HKLM (the scripts write it from 64-bit PowerShell), or null.</summary>
        private static HidHideRecord? ReadRecord()
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = machine.OpenSubKey(HidHideSetupScript.RecordKey);
                return key == null ? null : HidHideRecord.FromValues(name => key.GetValue(name));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                DebugLogger.Log($"[SystemButton] Scarlett's HidHide record can't be read: {ex.Message}");
                return null;
            }
        }

        // ── Runs ──────────────────────────────────────────────────────────

        private async Task<SystemButtonSetupResult> RunAsync(bool setUp)
        {
            string what = setUp ? "set-up" : "removal";
            if (Interlocked.Exchange(ref _running, 1) != 0) return SystemButtonSetupResult.AlreadyRunning;
            if (!Previewing && UnfinishedRunGoing())
            {
                Volatile.Write(ref _running, 0);
                DebugLogger.Log($"[SystemButton] HidHide {what} refused: the last run, which the app stopped waiting for, is still going");
                return SystemButtonSetupResult.AlreadyRunning;
            }
            SystemButtonSetupResult result;
            try
            {
                RaiseChanged();
                result = Previewing ? await PreviewRunAsync(setUp).ConfigureAwait(false)
                    : setUp ? await SetUpLockedAsync().ConfigureAwait(false)
                    : await RemoveLockedAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemButton] the HidHide {what} failed: {ex.Message}");
                result = SystemButtonSetupResult.Failed;
            }
            finally { Volatile.Write(ref _running, 0); }
            await ReadAsync().ConfigureAwait(false);
            return result;
        }

        private async Task<SystemButtonSetupResult> SetUpLockedAsync()
        {
            var reading = await ReadAsync().ConfigureAwait(false);
            switch (reading.State)
            {
                case SystemButtonSetupState.NotInstalled or SystemButtonSetupState.NotSetUp:
                    break;
                case SystemButtonSetupState.InUseByAnotherApp:
                    DebugLogger.Log("[SystemButton] HidHide set-up refused: another app's entries are in HidHide's settings; nothing changed");
                    return SystemButtonSetupResult.InUseByAnotherApp;
                case SystemButtonSetupState.SetUp or SystemButtonSetupState.SetUpElsewhere or SystemButtonSetupState.SetUpPendingRestart:
                    DebugLogger.Log($"[SystemButton] HidHide set-up: nothing to do ({reading.State})");
                    return SystemButtonSetupResult.Done;
                default:
                    // NoController, RemovedPendingRestart (restart first) or Unknown (the tool didn't answer).
                    DebugLogger.Log($"[SystemButton] HidHide set-up refused: {reading.State}");
                    return SystemButtonSetupResult.Failed;
            }
            string source = BundledInstaller;
            if (reading.State == SystemButtonSetupState.NotInstalled && await Task.Run(() => CheckBundled(source)).ConfigureAwait(false) is { } why)
            {
                DebugLogger.Log($"[SystemButton] HidHide set-up refused before the prompt: the bundled installer {why}");
                return SystemButtonSetupResult.FileCheckFailed;
            }
            var plan = HidHideSetupRules.SetUpPlan(reading.HidHide, reading.PadPaths, reading.Programs, reading.Record);
            string runId = Guid.NewGuid().ToString("N");
            string? script = HidHideSetupScript.SetUpScript(runId, source, PackageName(), plan, reading.PadPaths, reading.Programs);
            if (script == null)
            {
                DebugLogger.Log("[SystemButton] HidHide set-up: an input can't go into a script (the app folder, a controller path or the package name)");
                return SystemButtonSetupResult.Failed;
            }
            using var staged = ElevatedScripts.Stage(script, "[SystemButton] HidHide set-up");
            if (staged == null) return SystemButtonSetupResult.Failed;
            DebugLogger.Log($"[SystemButton] HidHide set-up ({reading.State}): asking for admin to run {string.Join(", ", plan.Calls)} (run {runId})");
            var (startError, exitCode) = await RunElevatedAsync(staged.Arguments, "set-up").ConfigureAwait(false);
            CopyLog(runId);
            var result = HidHideSetupRules.SetUpResult(startError, exitCode);
            DebugLogger.Log($"[SystemButton] HidHide set-up ended: {result} ({DescribeExit(startError, exitCode)})");
            if (result == SystemButtonSetupResult.InstalledNotReady)
                DebugLogger.Log("[SystemButton] HidHide was installed but isn't ready yet: its tool didn't answer, so nothing was configured. Recorded as installed by Scarlett");
            return result;
        }

        private async Task<SystemButtonSetupResult> RemoveLockedAsync()
        {
            var reading = await ReadAsync().ConfigureAwait(false);
            // Also after a repair that didn't take, or whenever Scarlett's recorded entries are still there: taking out
            // only Scarlett's own entries is what Remove is for, whatever the state says.
            if (!HidHideSetupRules.Removable(reading.State, reading.Installed, reading.HidHide, reading.Record))
            {
                if (reading.Installed && reading.HidHide == null)
                {
                    DebugLogger.Log($"[SystemButton] HidHide removal refused: HidHide's tool didn't answer, so what to take out isn't known ({reading.State}); nothing changed");
                    return SystemButtonSetupResult.Failed;
                }
                DebugLogger.Log($"[SystemButton] HidHide removal: nothing of Scarlett's to remove ({reading.State})");
                return reading.State == SystemButtonSetupState.InUseByAnotherApp ? SystemButtonSetupResult.InUseByAnotherApp : SystemButtonSetupResult.Failed;
            }
            var plan = HidHideSetupRules.RemovePlan(reading.HidHide, reading.Record);
            // Only a set-up in effect leaves the shell needing a restart; one never in effect (pending, or with inverse
            // mode switched off) is gone at once.
            bool inEffect = reading.State == SystemButtonSetupState.SetUp;
            string runId = Guid.NewGuid().ToString("N");
            string? script = HidHideSetupScript.RemoveScript(runId, plan, inEffect);
            if (script == null)
            {
                DebugLogger.Log("[SystemButton] HidHide removal: a recorded entry can't go into a script");
                return SystemButtonSetupResult.Failed;
            }
            using var staged = ElevatedScripts.Stage(script, "[SystemButton] HidHide removal");
            if (staged == null) return SystemButtonSetupResult.Failed;
            DebugLogger.Log($"[SystemButton] HidHide removal: asking for admin to run {(plan.Calls.Count == 0 ? "nothing" : string.Join(", ", plan.Calls))}"
                + $"{(plan.Uninstall ? ", then uninstall HidHide" : "")} (in effect {inEffect}, run {runId})");
            var (startError, exitCode) = await RunElevatedAsync(staged.Arguments, "removal").ConfigureAwait(false);
            CopyLog(runId);
            var result = HidHideSetupRules.RemoveResult(startError, exitCode);
            DebugLogger.Log($"[SystemButton] HidHide removal ended: {result} ({DescribeExit(startError, exitCode)})");
            return result;
        }

        /// <summary>The dev preview: says what it would do, waits a moment, and moves the previewed state on. Nothing runs.</summary>
        private async Task<SystemButtonSetupResult> PreviewRunAsync(bool setUp)
        {
            var state = (SystemButtonSetupState)Volatile.Read(ref _previewState);
            if (setUp && state == SystemButtonSetupState.InUseByAnotherApp) return SystemButtonSetupResult.InUseByAnotherApp;
            if (setUp && state is not (SystemButtonSetupState.NotInstalled or SystemButtonSetupState.NotSetUp))
            {
                DebugLogger.Log($"[SystemButton] dev preview: a set-up from {state} would be refused or have nothing to do");
                return state is SystemButtonSetupState.SetUp or SystemButtonSetupState.SetUpElsewhere or SystemButtonSetupState.SetUpPendingRestart
                    ? SystemButtonSetupResult.Done : SystemButtonSetupResult.Failed;
            }
            if (!setUp && !RepairFailed && state is not (SystemButtonSetupState.SetUp or SystemButtonSetupState.SetUpPendingRestart))
            {
                DebugLogger.Log($"[SystemButton] dev preview: nothing of Scarlett's to remove from {state}");
                return SystemButtonSetupResult.Failed;
            }
            DebugLogger.Log(setUp
                ? $"[SystemButton] dev preview: would {(state == SystemButtonSetupState.NotInstalled ? "check and run the bundled installer, then " : "")}turn inverse mode on, hide the controller, list explorer.exe and ShellHost.exe, turn hiding on, record it and register {HidHideSetupScript.CleanupTask}"
                : "[SystemButton] dev preview: would take Scarlett's recorded entries out of HidHide's settings and record the removal");
            await Task.Delay(1000).ConfigureAwait(false);
            Volatile.Write(ref _previewState, (int)(setUp ? SystemButtonSetupState.SetUpPendingRestart : HidHideSetupRules.PreviewAfterRemoval(state)));
            if (!setUp) Volatile.Write(ref _repairFailed, 0);
            return SystemButtonSetupResult.Done;
        }

        /// <summary>
        /// Why the bundled installer may not be offered to an admin prompt, or null when it may: it is the pinned file
        /// (SHA-256) and validly signed by the pinned signer. The elevated script checks its own copy again.
        /// </summary>
        private static string? CheckBundled(string path)
        {
            try
            {
                if (!File.Exists(path)) return $"is missing ({path})";
                string hash;
                using (var stream = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(stream));
                if (!hash.Equals(HidHideSetupScript.InstallerSha256, StringComparison.OrdinalIgnoreCase)) return $"has SHA-256 {hash}, not the pinned one";
                if (Authenticode.ValidSigner(path) is not { } subject) return "has no valid signature";
#pragma warning disable SYSLIB0057 // the signer of a signed file; there is no replacement API for this
                using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
                string thumbprint = cert.GetCertHashString();
                if (!thumbprint.Equals(HidHideSetupScript.SignerThumbprint, StringComparison.OrdinalIgnoreCase))
                    return $"is signed by {subject} ({thumbprint}), not the pinned signer";
                return null;
            }
            catch (Exception ex)
            {
                return $"couldn't be checked: {ex.Message}";
            }
        }

        /// <summary>Scarlett's package name, which the clean-up task looks for; empty when it can't be read.</summary>
        private static string PackageName()
        {
            try { return Windows.ApplicationModel.Package.Current.Id.Name ?? ""; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemButton] the package name can't be read ({ex.Message}); the clean-up task won't know Scarlett's package");
                return "";
            }
        }

        /// <summary>
        /// As PanelOffSetup runs its script: powershell.exe as administrator, hidden; a declined prompt is error 1223. Stops
        /// waiting after <see cref="ElevatedLimit"/> (then neither a start error nor an exit code: Failed), without stopping it.
        /// </summary>
        private static async Task<(int? StartError, int? ExitCode)> RunElevatedAsync(string arguments, string what)
        {
            try
            {
                // Off the UI thread: Process.Start waits for the admin prompt.
                var p = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                })).ConfigureAwait(false);
                if (p == null) return (-1, null);
                using var limit = new CancellationTokenSource(ElevatedLimit);
                try { await p.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    DebugLogger.Log($"[SystemButton] the HidHide {what} didn't finish in {ElevatedLimit.TotalMinutes:0} minutes; no longer waiting (it may still be running, and no new run starts until it ends)");
                    // Kept, not disposed: the next run checks it has ended.
                    Interlocked.Exchange(ref s_unfinished, p)?.Dispose();
                    return (null, null);
                }
                using (p) return (null, p.ExitCode);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                DebugLogger.Log(ex.NativeErrorCode == HidHideSetupRules.PromptDeclined
                    ? $"[SystemButton] admin prompt for the HidHide {what} declined"
                    : $"[SystemButton] couldn't start the HidHide {what} ({ex.NativeErrorCode}: {ex.Message})");
                return (ex.NativeErrorCode, null);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[SystemButton] the HidHide {what} didn't run: {ex.Message}");
                return (-1, null);
            }
        }

        private static string DescribeExit(int? startError, int? exitCode) =>
            exitCode is { } code ? $"exit {code}, step '{HidHideSetupScript.StepName(code)}'"
            : startError is { } error ? $"start error {error}" : "no exit code";

        /// <summary>
        /// The script's own lines for this run, from setup.log in Program Files\Scarlett\HidHide (readable by users), into
        /// Scarlett's log. Nothing when the run stopped before the folder was there.
        /// </summary>
        private static void CopyLog(string runId)
        {
            try
            {
                string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Scarlett", "HidHide", HidHideSetupScript.LogName);
                if (!File.Exists(file)) { DebugLogger.Log("[SystemButton] the script left no log"); return; }
                string[] lines;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    lines = reader.ReadToEnd().Split('\n');
                int start = Array.FindLastIndex(lines, line => line.Contains(runId, StringComparison.Ordinal));
                if (start < 0) { DebugLogger.Log("[SystemButton] the script's log has no lines of this run"); return; }
                foreach (var line in lines.Skip(start).Take(300))
                    if (line.Trim().Length > 0) DebugLogger.Log("[SystemButton] script: " + line.TrimEnd('\r'));
            }
            catch (Exception ex) { DebugLogger.Log($"[SystemButton] the script's log can't be read: {ex.Message}"); }
        }

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[SystemButton] a Changed handler failed: {ex.Message}"); }
        }

        private void LogOnce(string line)
        {
            if (Interlocked.Exchange(ref _lastLogged, line) != line) DebugLogger.Log(line);
        }

        // ── Windows' XBOX Synthetic Gamepad Bus ───────────────────────────

        /// <summary>
        /// A present device named like Windows' "XBOX Synthetic Gamepad Bus" (its friendly name or description), which
        /// HidHide is reported to stop from starting on recent Windows builds. False when the list can't be read.
        /// </summary>
        private static bool SyntheticBus()
        {
            try
            {
                IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, 0x2 /*DIGCF_PRESENT*/ | 0x4 /*DIGCF_ALLCLASSES*/);
                if (set == new IntPtr(-1)) return false;
                try
                {
                    var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    var buffer = new byte[1024];
                    for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
                        foreach (uint property in new uint[] { 0x0C /*SPDRP_FRIENDLYNAME*/, 0x00 /*SPDRP_DEVICEDESC*/ })
                            if (SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buffer, (uint)buffer.Length, out uint needed)
                                && HidHideSetupRules.IsSyntheticBus(Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(needed, (uint)buffer.Length)).TrimEnd('\0')))
                                return true;
                    return false;
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                DebugLogger.Log($"[SystemButton] the device list can't be read: {ex.Message}");
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(IntPtr cls, string? enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property, out uint type, byte[] buffer, uint size, out uint needed);
        [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
