using Microsoft.Win32;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Drivers
{
    /// <summary>The step a driver's install is at, shown on its row.</summary>
    internal enum InstallStep { Waiting, Downloading, Checking, Approve, Installing, Installed, NeedsRestart, Failed }

    /// <summary>A driver's install as its row shows it: the step, how much is downloaded, and how it ended.</summary>
    /// <param name="Now">The version the device has since, as read after the installer.</param>
    internal sealed record InstallState(InstallStep Step, double? Fraction = null, DriverScriptResult? Result = null, string? Now = null, int? Problem = null);

    /// <summary>A driver a restart finished: what the device has now.</summary>
    /// <param name="Kept">The driver from before, when the new one doesn't work and it can be put back.</param>
    internal sealed record DriverAfterRestart(string Title, string InstanceId, DriverVerdict Verdict, string Now, KeptDriver? Kept);

    /// <summary>An install ended: each driver's result by name, how many were held back and why, and whether a restart finishes it.</summary>
    internal sealed record DriverBatchOutcome(IReadOnlyList<(string Name, DriverScriptResult Result, string? Now)> Results, int Held, DriverInstallBlock HeldFor, bool RestartNeeded, bool PutBack, bool Repair = false, bool RestorePoint = true, int? Problem = null);

    /// <summary>
    /// Settings → Updates and about → Drivers on a ROG Ally or Legion Go (design agreed with the user 2026-12-12): once a
    /// day the maker's catalog (ASUS's support API, Lenovo's) and Windows Update's drivers are checked against the drivers
    /// the handheld has. Newer ones are announced with a toast and the dot on Settings, downloaded ahead on the charger with
    /// no game running (DriverUpdates.Fetch.cs) and installed only when chosen,
    /// in the background with one admin prompt for one driver or all of them (<see cref="DriverScripts"/>), never during a
    /// game or with one frozen in Quick Resume, only on the charger at 30% or more. Scarlett never restarts the handheld
    /// by itself, and never installs a BIOS: a newer one is only listed, with the maker's page. After an install and after
    /// the restart it asks for, the device is read again, and that is what the page says is running (<see cref="DriverChecks"/>).
    /// </summary>
    internal static partial class DriverUpdates
    {
        internal enum State { NotChecked, Checking, UpToDate, Available, Failed }

        private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
        // The maker didn't answer: sooner than a day, not every hour.
        private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(4);
        private static DateTime _retryAt = DateTime.MinValue;
        /// <summary>A check has matched the maker's list against this handheld: the offers are all there are.</summary>
        private static bool _offersRead;
        private static IReadOnlyList<DriverPackage> _makerListed = Array.Empty<DriverPackage>();
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim OneCheck = new(1, 1);
        private static readonly Lazy<(DriverSource Source, string Model, string Bios)?> Device = new(Detect);
        private static int _installing;
        private static readonly object Gate = new();
        private static readonly Dictionary<string, InstallState> States = new();
        private static readonly List<DriverOffer> _finished = new();

        public static State Status { get; private set; } = State.NotChecked;
        public static IReadOnlyList<DriverOffer> Offers { get; private set; } = Array.Empty<DriverOffer>();
        public static BiosOffer? Bios { get; private set; }
        /// <summary>The handheld's graphics (the AMD display adapter) as the last check found it, for its version on the page.</summary>
        public static InstalledDevice? Graphics { get; private set; }
        /// <summary>The maker's own newest driver for <see cref="Graphics"/>, as its list last gave it.</summary>
        public static DriverPackage? GraphicsListed { get; private set; }
        /// <summary>The maker's list came, with drivers in it. False: what it last gave is still used, and nothing is "the newest".</summary>
        public static bool MakerAnswered { get; private set; } = true;
        public static bool WindowsUpdateAnswered { get; private set; } = true;
        /// <summary>AMD Software's own version; null when it isn't installed.</summary>
        public static string? AmdSoftwareVersion { get; private set; }
        public static DateTime? CheckedAt => SettingsStore.Data.DriversCheckedAt;
        /// <summary>The check or the list changed (raised on whatever thread finished the check).</summary>
        public static event Action? Changed;

        /// <summary>A handheld whose maker's catalog Scarlett reads: a ROG Ally or a Legion Go.</summary>
        public static bool Supported => Device.Value != null;
        public static DriverSource? Maker => Device.Value?.Source;
        public static bool Installing => Volatile.Read(ref _installing) != 0;

        /// <summary>
        /// Checks again when the last check is a day old (or <paramref name="force"/>): the maker's catalog, Windows
        /// Update's drivers and the drivers this handheld has. Never throws.
        /// </summary>
        public static async Task<State> CheckAsync(bool force = false)
        {
            if (Device.Value is not { } device) return Status;
            if (!force && Fresh()) return Status;
            // Not while drivers install: the list would change under the rows following them.
            if (Installing) return Status;
            await OneCheck.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!force && Fresh()) return Status;
#if DEBUG
                if (Pretend()) return Status;
#endif
                Status = State.Checking;
                Changed?.Invoke();
                var watch = Stopwatch.StartNew();
                var devicesTask = Task.Run(ReadDevices);
                var windowsTask = Task.Run(ReadWindowsUpdate);
                IReadOnlyList<DriverPackage> maker;
                BiosOffer? bios;
                (maker, bios) = await ReadMakerListAsync(device).ConfigureAwait(false);
                var devices = await devicesTask.ConfigureAwait(false);
                var windows = await windowsTask.ConfigureAwait(false);
                MakerAnswered = maker.Count > 0;
                WindowsUpdateAnswered = windows != null;
                if (!MakerAnswered) _retryAt = DateTime.UtcNow + RetryInterval;
                if (devices.Count == 0 || (maker.Count == 0 && windows == null))
                {
                    DebugLogger.Log($"[Drivers] check failed: {devices.Count} devices read, {maker.Count} maker drivers, Windows Update {(windows == null ? "not answering" : "answered")}");
                    // A failed check keeps the drivers the last one found, but doesn't say there are none.
                    Status = Offers.Count > 0 ? State.Available : State.Failed;
                    return Status;
                }
                // One installed since Scarlett started may still read as the old version until the handheld restarts.
                var done = Done.Select(o => o.Key).Concat(SettingsStore.Data.DriversAwaitingRestart.Where(a => a.Boot == BootNow()).Select(a => a.Key)).ToHashSet();
                if (MakerAnswered) (_makerListed, Bios) = (maker, bios);
                else (maker, bios) = (_makerListed, Bios);
                Offers = DriverMatching.Match(maker.Concat(windows ?? Array.Empty<DriverPackage>()), devices).Where(o => !done.Contains(o.Key)).ToList();
                _offersRead = MakerAnswered;
                Graphics = DriverMatching.GraphicsDevice(devices);
                GraphicsListed = Graphics == null ? null : DriverChecks.Listed(maker, Graphics);
                AmdSoftwareVersion = Graphics == null ? null : ReadAmdSoftwareVersion();
                // Without the maker's list there is no telling that nothing is newer.
                Status = Offers.Count > 0 ? State.Available : MakerAnswered ? State.UpToDate : State.Failed;
                if (MakerAnswered) SettingsStore.Data.DriversCheckedAt = DateTime.UtcNow;
                DebugLogger.Log($"[Drivers] checked {device.Source} {device.Model} in {watch.ElapsedMilliseconds} ms: {devices.Count} devices, "
                    + $"{(MakerAnswered ? $"{maker.Count} maker drivers" : $"no answer from the maker (its last {maker.Count} drivers used)")}, {windows?.Count.ToString() ?? "no"} from Windows Update; offering "
                    + (Offers.Count == 0 ? "nothing" : string.Join("; ", Offers.Select(o => $"{o.Package.Source} {o.Package.Title} {o.Device.Version} → {DriverMatching.ShownVersion(o.Package)}")))
                    + (Graphics != null ? $"; graphics {Graphics.Version} ({Graphics.InfName}, made {Graphics.Made:yyyy-MM-dd}, problem {Graphics.Problem}), the maker lists {GraphicsListed?.Version ?? "none"}" : "")
                + (bios != null ? $"; BIOS {bios.Installed} → {bios.Version} (link only)" : ""));
                return Status;
            }
            finally
            {
                OneCheck.Release();
                Changed?.Invoke();
            }
        }

        private static bool Fresh() => Status != State.NotChecked
            && ((CheckedAt is { } last && DateTime.UtcNow - last < Interval && MakerAnswered) || DateTime.UtcNow < _retryAt);

        /// <summary>
        /// Why a driver can't be installed now (read on the UI thread). <paramref name="ignoreBusy"/>: for the install
        /// running, which asks whether it may go on.
        /// </summary>
        public static DriverInstallBlock Block(bool ignoreBusy = false) =>
#if DEBUG
            _pretend != null ? DriverInstallBlock.None :
#endif
            DriverMatching.Block(
            gameRunning: PowerService.ForegroundGame != null,
            gameFrozen: QuickResume.HasSuspendedGames,
            pluggedIn: PowerService.Source == PowerSource.Plugged,
            batteryPercent: BatteryPercent(),
            downloading: DownloadManager.ActiveJobs.Any(),
            busy: !ignoreBusy && Installing);

        private static int? BatteryPercent()
        {
            try
            {
                if (Windows.System.Power.PowerManager.BatteryStatus == Windows.System.Power.BatteryStatus.NotPresent) return null;
                return Windows.System.Power.PowerManager.RemainingChargePercent;
            }
            catch { return null; }
        }

        // ── Installing ─────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>Where a driver's install is, as its row shows it (null: not being installed).</summary>
        public static InstallState? StateOf(string key)
        {
            lock (Gate) return States.TryGetValue(key, out var state) ? state : null;
        }

        /// <summary>The key a kept driver's state is under (<see cref="StateOf"/>).</summary>
        public static string KeptKey(KeptDriver kept) => "kept:" + kept.Name;

        /// <summary>The drivers installed since Scarlett started, shown as done until the handheld restarts.</summary>
        public static IReadOnlyList<DriverOffer> Done
        {
            get { lock (Gate) return _finished.ToList(); }
        }

        /// <summary>A driver installed since Windows started needs a restart to finish, also when Scarlett has restarted since.</summary>
        public static bool RestartPending
        {
            get => _restartPending || SettingsStore.Data.DriversAwaitingRestart.Any(a => a.Boot == BootNow());
            private set => _restartPending = value;
        }
        private static bool _restartPending;

        /// <summary>A row's step changed (raised on any thread): the rows are redrawn, not rebuilt.</summary>
        public static event Action? Progress;
        /// <summary>The graphics driver started installing: the screen may go dark for a moment (raised on any thread).</summary>
        public static event Action? GraphicsInstalling;
        /// <summary>An install (one driver or all of them) or a put-back ended (raised on any thread).</summary>
        public static event Action<DriverBatchOutcome>? InstallEnded;

        /// <summary>
        /// Installs <paramref name="offers"/> in the background, one after another with one admin prompt for them all:
        /// the makers' installers are downloaded and checked first, then one elevated script installs each, the graphics
        /// driver last. Each row follows its own driver (<see cref="StateOf"/>, <see cref="Progress"/>). If a game starts,
        /// a game is frozen in Quick Resume, the charger comes out or the battery falls under 30% meanwhile, the driver
        /// installing finishes and the rest are held back. False when an install is already running. Call on the UI thread.
        /// </summary>
        public static bool Install(IReadOnlyList<DriverOffer> offers)
        {
#if DEBUG
            if (_pretend != null) return false;
#endif
            if (offers.Count == 0 || Interlocked.Exchange(ref _installing, 1) == 1) return false;
            _ = RunBatchAsync(offers.ToList());
            return true;
        }

        /// <summary>Puts back a kept driver in the background, with one admin prompt. False when an install is already running.</summary>
        public static bool RollBack(KeptDriver kept)
        {
#if DEBUG
            if (_pretend != null) return false;
#endif
            if (Interlocked.Exchange(ref _installing, 1) == 1) return false;
            _ = RollBackAsync(kept);
            return true;
        }

        private static void SetState(string key, InstallState state)
        {
            lock (Gate)
            {
                if (States.TryGetValue(key, out var was) && was == state) return;
                States[key] = state;
            }
            Progress?.Invoke();
        }

        /// <summary>The batch itself. Runs on the UI thread between its awaits, where the game and charger are read.</summary>
        private static async Task RunBatchAsync(List<DriverOffer> offers)
        {
            var run = Guid.NewGuid();
            // The graphics driver last: the screen may go dark while it installs, and the others are done by then.
            var order = offers.OrderBy(o => o.Package.Kind == DriverKind.Graphics ? 1 : 0).ToList();
            var results = new Dictionary<string, (DriverScriptResult Result, string? Now)>();
            var heldFor = DriverInstallBlock.None;
            // Windows' own sleep timers wait too (Scarlett's idle sleep does while Installing).
            using var awake = Sleep.StayAwakeRequest.Create("Scarlett is installing drivers");
            string holdFile = Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "Drivers", $"hold-{run:N}.txt");
            lock (Gate) foreach (var o in order) States[o.Key] = new(InstallStep.Waiting);
            Changed?.Invoke();
            Progress?.Invoke();
            await StopFetchAsync(); // a download ahead gives way; this one goes on from what it has
            DebugLogger.Log($"[Drivers] installing {string.Join("; ", order.Select(o => $"{o.Package.Source} {o.Package.Title} {o.Package.Version}"))}");
            try
            {
                var ready = new List<DriverBatchItem>();
                foreach (var offer in order)
                {
                    // Downloads stop too when a game starts: none of them has been installed yet.
                    if (Block(ignoreBusy: true) is var block and not DriverInstallBlock.None) { heldFor = block; break; }
                    DriverBatchItem item;
                    if (offer.Package.Source == DriverSource.WindowsUpdate) item = new(offer, null);
                    else
                    {
                        SetState(offer.Key, new(InstallStep.Downloading));
                        var (file, wrong) = await DownloadAsync(offer.Package, f => SetState(offer.Key, new(InstallStep.Downloading, f)), CancellationToken.None);
                        if (file == null) { Ended(offer, wrong ? DriverScriptResult.HashMismatch : DriverScriptResult.DownloadFailed, null); continue; }
                        SetState(offer.Key, new(InstallStep.Checking));
                        string? signer = await Task.Run(() => Authenticode.ValidSigner(file));
                        if (signer == null) { TryDelete(file); Ended(offer, DriverScriptResult.BadSignature, null); continue; }
                        if (!DriverScripts.SignerAllowed(signer, offer.Package.Source, offer.Package.Kind))
                        {
                            DebugLogger.Log($"[Drivers] {offer.Package.Title} {offer.Package.Version} is signed by '{DriverScripts.Organisation(signer)}': not one {offer.Package.Source} packages may carry");
                            TryDelete(file);
                            Ended(offer, DriverScriptResult.WrongSigner, null);
                            continue;
                        }
                        item = new(offer, file);
                        SetState(offer.Key, new(InstallStep.Waiting));
                    }
                    if (DriverScripts.ItemScript(item) == null)
                    {
                        DebugLogger.Log($"[Drivers] {offer.Package.Title}: a value can't safely go into the install script");
                        Ended(offer, DriverScriptResult.CouldNotStart, null);
                        continue;
                    }
                    ready.Add(item);
                }
                if (ready.Count > 0 && heldFor == DriverInstallBlock.None)
                {
                    if (Block(ignoreBusy: true) is var now and not DriverInstallBlock.None) heldFor = now;
                    else heldFor = await RunElevatedAsync(ready, run, holdFile, Ended);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] install: {ex}");
                foreach (var o in order) if (!results.ContainsKey(o.Key)) Ended(o, DriverScriptResult.Failed, null);
            }
            finally
            {
                TryDelete(holdFile);
                Finish(order, results, heldFor);
            }

            void Ended(DriverOffer offer, DriverScriptResult result, string? now)
            {
                results[offer.Key] = (result, now);
                SetState(offer.Key, StateAfter(offer, result, now));
            }
        }

        /// <summary>
        /// The one elevated script for <paramref name="items"/>, its result file read each second for each driver's step.
        /// The hold file is made when something stops the rest (returned); the driver installing then finishes.
        /// </summary>
        private static async Task<DriverInstallBlock> RunElevatedAsync(List<DriverBatchItem> items, Guid run, string holdFile, Action<DriverOffer, DriverScriptResult, string?> ended)
        {
            var heldFor = DriverInstallBlock.None;
            using var staged = DriverScripts.InstallBatch(items, run, holdFile) is { } script ? ElevatedScripts.Stage(script, "[Drivers] install") : null;
            if (staged == null)
            {
                DebugLogger.Log($"[Drivers] the install script for {items.Count} drivers can't be started (a value isn't safe, or it couldn't be written)");
                foreach (var i in items) ended(i.Offer, DriverScriptResult.CouldNotStart, null);
                return heldFor;
            }
            foreach (var i in items) SetState(i.Offer.Key, new(InstallStep.Approve));
            Process? process = null;
            int? startError = null, exitCode = null;
            try
            {
                // Off the UI thread: Process.Start waits for the admin prompt.
                process = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", staged.Arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                }));
                if (process == null) startError = -1;
            }
            catch (System.ComponentModel.Win32Exception ex) { startError = ex.NativeErrorCode; }
            if (process == null)
            {
                var result = DriverScripts.ResultOf(startError, null);
                DebugLogger.Log($"[Drivers] install: {result} (start error {startError})");
                foreach (var i in items) ended(i.Offer, result, null);
                return heldFor;
            }
            using (process)
            {
                foreach (var i in items) SetState(i.Offer.Key, new(InstallStep.Waiting));
                bool graphicsShown = false;
                var exited = process.WaitForExitAsync();
                while (true)
                {
                    await Task.WhenAny(exited, Task.Delay(1000));
                    var lines = ReadResultFile(run);
                    for (int n = 0; n < items.Count; n++)
                    {
                        var state = DriverScripts.ItemState(lines, n);
                        var offer = items[n].Offer;
                        if (state.Result is { } raw)
                        {
                            var (done, now) = Conclude(offer, raw, lines, n);
                            SetState(offer.Key, StateAfter(offer, done, now));
                        }
                        else if (state.Started)
                        {
                            SetState(offer.Key, new(InstallStep.Installing));
                            if (offer.Package.Kind == DriverKind.Graphics && !graphicsShown) { graphicsShown = true; GraphicsInstalling?.Invoke(); }
                        }
                    }
                    if (heldFor == DriverInstallBlock.None && Block(ignoreBusy: true) is var block and not DriverInstallBlock.None)
                    {
                        heldFor = block;
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(holdFile)!);
                            File.WriteAllText(holdFile, block.ToString());
                            DebugLogger.Log($"[Drivers] {block}: the driver installing finishes, the rest are held back");
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DebugLogger.Log($"[Drivers] hold file: {ex.Message}"); }
                    }
                    if (exited.IsCompleted) break;
                }
                exitCode = process.ExitCode;
            }
            var final = ReadResultFile(run);
            for (int n = 0; n < items.Count; n++)
            {
                var state = DriverScripts.ItemState(final, n);
                if (state.Result is { } raw)
                {
                    var (done, now) = Conclude(items[n].Offer, raw, final, n);
                    ended(items[n].Offer, done, now);
                }
                // Not reached: held back, or the script stopped before it (its own exit code says why).
                else if (!state.Held)
                    ended(items[n].Offer, state.Started || exitCode == 0 ? DriverScriptResult.Failed : DriverScripts.ResultOf(null, exitCode), null);
            }
            DebugLogger.Log($"[Drivers] install script ended (exit {exitCode})"
                + (final.Count > 0 ? " · " + string.Join(", ", final.Select(kv => $"{kv.Key}={kv.Value}")) : ""));
            return heldFor;
        }

        /// <summary>
        /// How a driver's install really ended: an installer's "done" is checked against the version the device had
        /// afterwards. One that waits for a restart is judged after it (<see cref="AfterRestartAsync"/>).
        /// </summary>
        private static (DriverScriptResult Result, string? Now) Conclude(DriverOffer offer, DriverScriptResult result, IReadOnlyDictionary<string, string> lines, int n)
        {
            var (now, problem) = DriverScripts.ItemDevice(lines, n);
            if (result is not (DriverScriptResult.Installed or DriverScriptResult.InstalledNeedsRestart)) return (result, now);
            bool restart = result == DriverScriptResult.InstalledNeedsRestart || offer.Package.NeedsRestart;
            // It didn't work before either: nothing was put back, and it isn't "installed".
            if (!restart && DriverChecks.Broken(problem)) return (DriverScriptResult.LeftBroken, now);
            // Its version says nothing about this one, so none is shown.
            if (!DriverChecks.Judged(offer.Package)) return (result, null);
            return (DriverChecks.Judge(offer.Device.Version, now, DriverMatching.ShownVersion(offer.Package), problem, restart) switch
            {
                DriverVerdict.Unchanged => DriverScriptResult.Unchanged,
                _ => result,
            }, now);
        }

        private static InstallState StateAfter(DriverOffer offer, DriverScriptResult result, string? now) => result switch
        {
            DriverScriptResult.InstalledNeedsRestart => new(InstallStep.NeedsRestart, Result: result, Now: now),
            DriverScriptResult.Installed => new(offer.Package.NeedsRestart ? InstallStep.NeedsRestart : InstallStep.Installed, Result: result, Now: now),
            _ => new(InstallStep.Failed, Result: result, Now: now),
        };

        /// <summary>
        /// After a batch: installed drivers leave the offers for the done list; one declined, held back or not reached
        /// shows Install again; a failed one keeps its reason on its row.
        /// </summary>
        private static void Finish(List<DriverOffer> order, Dictionary<string, (DriverScriptResult Result, string? Now)> results, DriverInstallBlock heldFor)
        {
            var installed = new HashSet<string>();
            bool restart = false;
            lock (Gate)
            {
                foreach (var o in order)
                {
                    if (!results.TryGetValue(o.Key, out var r) || r.Result == DriverScriptResult.Declined) { States.Remove(o.Key); continue; }
                    restart |= r.Result is DriverScriptResult.EarlierPutBackNeedsRestart or DriverScriptResult.LeftBroken;
                    var state = StateAfter(o, r.Result, r.Now);
                    States[o.Key] = state;
                    if (state.Step is InstallStep.Installed or InstallStep.NeedsRestart)
                    {
                        installed.Add(o.Key);
                        _finished.Add(o);
                        restart |= state.Step == InstallStep.NeedsRestart;
                    }
                }
            }
            if (installed.Count > 0)
            {
                Offers = Offers.Where(o => !installed.Contains(o.Key)).ToList();
                if (Offers.Count == 0 && Status == State.Available) Status = State.UpToDate;
                foreach (var o in order)
                    if (installed.Contains(o.Key) && o.Package.Source != DriverSource.WindowsUpdate && o.Package.Sha256 is { } sha) TryDelete(DownloadPath(sha));
            }
            if (Graphics is { } gpu && order.FirstOrDefault(o => o.Device.InstanceId == gpu.InstanceId) is { } g && results.TryGetValue(g.Key, out var after) && after.Now is { } version)
                Graphics = gpu with { Version = version, Made = version == gpu.Version ? gpu.Made : null };
            Remember(order, results);
            RestartPending |= restart;
            int held = order.Count(o => !results.ContainsKey(o.Key));
            var outcome = new DriverBatchOutcome(order.Where(o => results.ContainsKey(o.Key)).Select(o => (o.Package.Title, results[o.Key].Result, results[o.Key].Now)).ToList(),
                held, heldFor, restart, PutBack: false);
            DebugLogger.Log($"[Drivers] install done: {string.Join(", ", outcome.Results.Select(r => $"{r.Name} {r.Result}{(r.Now != null ? $" (the device has {r.Now})" : "")}"))}"
                + (held > 0 ? $"; {held} held back ({heldFor})" : ""));
            Volatile.Write(ref _installing, 0);
            Changed?.Invoke();
            Progress?.Invoke();
            InstallEnded?.Invoke(outcome);
        }

        private static async Task RollBackAsync(KeptDriver kept)
        {
            string key = KeptKey(kept);
            string name = kept.Device.Length > 0 ? kept.Device : kept.Title;
            using var awake = Sleep.StayAwakeRequest.Create("Scarlett is putting back a driver");
            SetState(key, new(InstallStep.Approve));
            Changed?.Invoke();
            DriverScriptResult result;
            string? now = null;
            try
            {
                var run = Guid.NewGuid();
                if (DriverScripts.RollBack(kept.Name, run) is { } script)
                {
                    (result, var lines) = await RunAsync(script, run, $"put back {kept.Device} {kept.Version}", () => SetState(key, new(InstallStep.Installing)));
                    now = lines.TryGetValue("now", out var read) && read.Length > 0 ? read : null;
                }
                else result = DriverScriptResult.NoBackup;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] put back {kept.Device}: {ex}");
                result = DriverScriptResult.Failed;
            }
            bool restart = result is DriverScriptResult.InstalledNeedsRestart or DriverScriptResult.LeftBroken;
            bool put = result is DriverScriptResult.Installed or DriverScriptResult.InstalledNeedsRestart;
            if (put || restart)
            {
                // What was said of the driver it replaces no longer holds.
                lock (Gate) States.Remove(RepairKey);
                if (restart) AwaitRestart(new() { Title = name, InstanceId = kept.InstanceId, Before = now, Offered = kept.Version, Judged = true, HadMakersDriver = true });
                else Forget(kept.InstanceId);
                SettingsStore.Save();
                if (Graphics is { } gpu && Same(gpu.InstanceId, kept.InstanceId) && now != null) Graphics = gpu with { Version = now, Made = now == gpu.Version ? gpu.Made : null };
            }
            lock (Gate)
            {
                if (put)
                    foreach (var o in _finished.Where(o => Same(o.Device.InstanceId, kept.InstanceId)).ToList()) { _finished.Remove(o); States.Remove(o.Key); }
                if (result is DriverScriptResult.Installed or DriverScriptResult.InstalledNeedsRestart or DriverScriptResult.Declined) States.Remove(key);
                else States[key] = new(InstallStep.Failed, Result: result);
            }
            RestartPending |= restart;
            Volatile.Write(ref _installing, 0);
            Changed?.Invoke();
            Progress?.Invoke();
            InstallEnded?.Invoke(new DriverBatchOutcome(new[] { (name, result, now) }, 0, DriverInstallBlock.None, restart, PutBack: true));
            // The driver it replaced is an offer again.
            if (put && !restart) _ = CheckAsync(force: true);
        }

        /// <summary>The drivers kept before updates, newest first.</summary>
        public static IReadOnlyList<KeptDriver> Kept()
        {
            var list = new List<KeptDriver>();
#if DEBUG
            if (_pretend != null) return _pretendKept;
#endif
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DriverScripts.ScarlettFolder, DriverScripts.BackupsFolder);
                if (!Directory.Exists(root)) return list;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    try
                    {
                        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, DriverScripts.BackupManifest)));
                        var r = json.RootElement;
                        string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                        if (Text("infFile").Length == 0) continue;
                        list.Add(new KeptDriver(Path.GetFileName(dir), Text("title"), Text("device"), Text("version"), Text("replacedBy"),
                            DateTime.TryParse(Text("made"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var made) ? made : null, Text("instanceId")));
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return list.OrderByDescending(k => k.Made).ToList();
        }

        private static async Task<(DriverScriptResult Result, IReadOnlyDictionary<string, string> Lines)> RunAsync(string script, Guid run, string what, Action approved, Action? eachSecond = null)
        {
            using var staged = ElevatedScripts.Stage(script, $"[Drivers] {what}");
            if (staged == null) return (DriverScriptResult.CouldNotStart, new Dictionary<string, string>());
            int? startError = null, exitCode = null;
            try
            {
                // Off the UI thread: Process.Start waits for the admin prompt.
                using var p = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", staged.Arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                }));
                if (p == null) startError = -1;
                else
                {
                    approved();
                    var exited = p.WaitForExitAsync();
                    if (eachSecond != null)
                        while (await Task.WhenAny(exited, Task.Delay(1000)) != exited) eachSecond();
                    await exited;
                    exitCode = p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception ex) { startError = ex.NativeErrorCode; }
            var result = DriverScripts.ResultOf(startError, exitCode);
            var lines = ReadResultFile(run);
            DebugLogger.Log($"[Drivers] {what}: {result}{(exitCode is { } c ? $" (exit {c})" : startError is { } e ? $" (start error {e})" : "")}"
                + (lines.Count > 0 ? " · " + string.Join(", ", lines.Select(kv => $"{kv.Key}={kv.Value}")) : ""));
            return (result, lines);
        }

        private static IReadOnlyDictionary<string, string> ReadResultFile(Guid run)
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DriverScripts.ScarlettFolder, DriverScripts.ResultsFolder, run.ToString("D") + ".txt");
                if (!File.Exists(path)) return new Dictionary<string, string>();
                // Shared, so the script can go on writing it.
                using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return DriverScripts.ReadResult(reader.ReadToEnd().Split('\n'));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Dictionary<string, string>(); }
        }

        // ── Reading ────────────────────────────────────────────────────────────────────────────────────────────

        private static async Task<(IReadOnlyList<DriverPackage>, BiosOffer?)> ReadMakerAsync((DriverSource Source, string Model, string Bios) device)
        {
            if (device.Source == DriverSource.Asus)
            {
                var drivers = AsusCatalog.Parse(await Http.GetStringAsync(AsusCatalog.DriversUrl(device.Model)).ConfigureAwait(false));
                BiosOffer? bios = null;
                try { bios = AsusCatalog.Bios(await Http.GetStringAsync(AsusCatalog.BiosUrl(device.Model)).ConfigureAwait(false), device.Bios); }
                catch (Exception ex) { DebugLogger.Log($"[Drivers] ASUS BIOS list: {ex.GetType().Name}"); }
                return (drivers, bios);
            }
            // Lenovo's API answers pages of its own site: Lenovo Legion Toolkit sends that site as the referrer, and so does Scarlett.
            using var request = new HttpRequestMessage(HttpMethod.Get, LenovoCatalog.DriversUrl(device.Model));
            request.Headers.Referrer = new Uri("https://pcsupport.lenovo.com/");
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var (lenovo, listed) = LenovoCatalog.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            return (lenovo, LenovoCatalog.Bios(listed, device.Bios));
        }

        /// <summary>
        /// <see cref="ReadMakerAsync"/>, asked twice: Lenovo's list has come back empty with no error (seen on a Legion Go 2,
        /// 2026-12-13, and from a PC), and full a moment later. No drivers when neither gave any.
        /// </summary>
        private static async Task<(IReadOnlyList<DriverPackage>, BiosOffer?)> ReadMakerListAsync((DriverSource Source, string Model, string Bios) device)
        {
            for (int n = 0; n < 2; n++)
            {
                if (n > 0) await Task.Delay(3000).ConfigureAwait(false);
                try
                {
                    var (drivers, bios) = await ReadMakerAsync(device).ConfigureAwait(false);
                    if (drivers.Count > 0) return (drivers, bios);
                    DebugLogger.Log($"[Drivers] {device.Source} catalog for {device.Model}: no drivers in the answer");
                }
                catch (Exception ex) { DebugLogger.Log($"[Drivers] {device.Source} catalog for {device.Model}: {ex.GetType().Name} {ex.Message}"); }
            }
            return (Array.Empty<DriverPackage>(), null);
        }

        /// <summary>Every device with a driver, with its hardware and compatible IDs (two WMI reads, a few seconds).</summary>
        private static IReadOnlyList<InstalledDevice> ReadDevices()
        {
            try
            {
                var ids = new Dictionary<string, (List<string> Ids, int? Problem)>(StringComparer.OrdinalIgnoreCase);
                using (var entities = new ManagementObjectSearcher("SELECT PNPDeviceID, HardwareID, CompatibleID, ConfigManagerErrorCode FROM Win32_PnPEntity"))
                    foreach (ManagementObject e in entities.Get())
                        using (e)
                        {
                            if (e["PNPDeviceID"] is not string id) continue;
                            var all = new List<string>();
                            if (e["HardwareID"] is string[] hw) all.AddRange(hw);
                            if (e["CompatibleID"] is string[] compatible) all.AddRange(compatible);
                            ids[id] = (all, e["ConfigManagerErrorCode"] is { } code ? Convert.ToInt32(code) : null);
                        }
                var devices = new List<InstalledDevice>();
                using (var drivers = new ManagementObjectSearcher("SELECT DeviceID, DeviceName, DeviceClass, DriverVersion, DriverDate, InfName FROM Win32_PnPSignedDriver"))
                    foreach (ManagementObject d in drivers.Get())
                        using (d)
                        {
                            if (d["DeviceID"] is not string id || !ids.TryGetValue(id, out var entity) || entity.Ids.Count == 0) continue;
                            devices.Add(new InstalledDevice(id, d["DeviceName"] as string ?? "", (d["DeviceClass"] as string ?? "").ToUpperInvariant(),
                                d["DriverVersion"] as string, entity.Ids, d["InfName"] as string, DriverVersion.WmiDate(d["DriverDate"] as string), entity.Problem));
                        }
                return devices;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] reading the installed drivers: {ex.GetType().Name} {ex.Message}");
                return Array.Empty<InstalledDevice>();
            }
        }

        /// <summary>The drivers Windows Update offers this handheld, optional ones too; null when it didn't answer.</summary>
        private static IReadOnlyList<DriverPackage>? ReadWindowsUpdate()
        {
            try
            {
                var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (type == null) return null;
                dynamic session = Activator.CreateInstance(type)!;
                session.ClientApplicationID = "Scarlett";
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
                var list = new List<DriverPackage>();
                int count = result.Updates.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic u = result.Updates[i];
                    string title = u.Title ?? "";
                    string driverClass = u.DriverClass ?? "";
                    string hardwareId = u.DriverHardwareID ?? "";
                    if (DriverMatching.WindowsUpdateKind(driverClass) is not { } kind || hardwareId.Length == 0) continue;
                    DateTime? date = null;
                    try { date = (DateTime)u.DriverVerDate; } catch { }
                    long? size = null;
                    try { size = Convert.ToInt64(u.MaxDownloadSize); } catch { }
                    list.Add(new DriverPackage(DriverSource.WindowsUpdate, kind, DriverMatching.WindowsUpdateName(title), DriverMatching.WindowsUpdateVersion(title) ?? "", date,
                        null, null, size, "", NeedsRestart: false, new[] { hardwareId }, UpdateId: (string)u.Identity.UpdateID));
                }
                return list;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] Windows Update: {ex.GetType().Name} {ex.Message}");
                return null;
            }

        }

        /// <summary>The maker's catalog to read: an Ally's model code ("RC73XA") or a Legion's machine type ("83N0").</summary>
        private static (DriverSource, string, string)? Detect()
        {
#if DEBUG
            if (_pretend != null) return (DriverSource.Lenovo, "83N0", "");
#endif
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string Read(string name) => key?.GetValue(name) as string ?? "";
                string bios = Read("BIOSVersion");
                if (AllyModel.Current != null || AllyModel.Unrecognized != null)
                {
                    string? code = Code(Read("BaseBoardProduct")) ?? Code(Read("SystemProductName"));
                    if (code != null) return (DriverSource.Asus, code, bios);
                }
                if (LegionModel.Current != null && Regex.IsMatch(Read("SystemProductName").Trim(), "^[0-9A-Z]{4}$"))
                    return (DriverSource.Lenovo, Read("SystemProductName").Trim().ToUpperInvariant(), bios);
            }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] model check failed: {ex.Message}"); }
            return null;

            static string? Code(string text) =>
                Regex.Match(text, @"\bRC7\d[A-Z0-9]*", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value.ToUpperInvariant() : null;
        }

        // ── Downloading ────────────────────────────────────────────────────────────────────────────────────────

        private static string DownloadPath(string sha) =>
            Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "Drivers", sha + ".exe");

        /// <summary>
        /// The maker's installer, downloaded and its SHA-256 compared with the catalog's; no file, and Wrong, when it doesn't match. A part
        /// left by an earlier try is gone on from; the hash covers the whole file either way.
        /// </summary>
        private static async Task<(string? File, bool Wrong)> DownloadAsync(DriverPackage package, Action<double?> progress, CancellationToken token)
        {
            if (package.Url is not { } url || package.Sha256 is not { } sha) return (null, false);
            string path = DownloadPath(sha);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && await HashAsync(path, token).ConfigureAwait(false) == sha) return (path, false);
            string part = path + ".part";
            try
            {
                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long had = File.Exists(part) ? new FileInfo(part).Length : 0;
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                if (had > 0) request.Headers.Range = new RangeHeaderValue(had, null);
                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                // Nothing after what is there, or a file that changed: from the start at the next try.
                if (response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable) TryDelete(part);
                response.EnsureSuccessStatusCode();
                // Redirects stay on the maker's host (the catalog's own rule).
                string host = package.Source == DriverSource.Asus ? AsusCatalog.DownloadHost : LenovoCatalog.DownloadHost;
                if (response.RequestMessage?.RequestUri is { } final && (final.Scheme != Uri.UriSchemeHttps || !final.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
                {
                    DebugLogger.Log($"[Drivers] {package.Title}: the download went to {final.Host}, not {host}");
                    return (null, false);
                }
                bool goesOn = had > 0 && response.StatusCode == System.Net.HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == had;
                if (!goesOn && response.StatusCode == System.Net.HttpStatusCode.PartialContent) { TryDelete(part); return (null, false); }
                if (!goesOn) had = 0;
                long? total = response.Content.Headers.ContentLength + had ?? package.Size;
                await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var output = new FileStream(part, goesOn ? FileMode.Open : FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, useAsync: true))
                {
                    var buffer = new byte[1 << 16];
                    long done = had, lastShown = 0;
                    int read;
                    if (goesOn)
                        while ((read = await output.ReadAsync(buffer, token).ConfigureAwait(false)) > 0) sha256.AppendData(buffer, 0, read);
                    // HttpClient's own time limit ends with the headers: a connection that went quiet would be waited for without end.
                    using var quiet = CancellationTokenSource.CreateLinkedTokenSource(token);
                    while (true)
                    {
                        quiet.CancelAfter(TimeSpan.FromSeconds(90));
                        if ((read = await input.ReadAsync(buffer, quiet.Token).ConfigureAwait(false)) <= 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        sha256.AppendData(buffer, 0, read);
                        done += read;
                        if (done - lastShown > 4 << 20) { lastShown = done; progress(total is > 0 ? Math.Min(1, (double)done / total.Value) : null); }
                    }
                }
                string got = Convert.ToHexString(sha256.GetHashAndReset());
                if (got != sha)
                {
                    DebugLogger.Log($"[Drivers] {package.Title} {package.Version}: SHA-256 {got} is not the catalog's {sha}");
                    TryDelete(part);
                    // One gone on from an earlier part may be that part's fault: fetched whole the next time.
                    return (null, !goesOn);
                }
                File.Move(part, path, overwrite: true);
                return (path, false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // What has come is kept: the next try goes on from it.
                if (!token.IsCancellationRequested) DebugLogger.Log($"[Drivers] downloading {package.Title} {package.Version}: {ex.GetType().Name} {ex.Message}");
                return (null, false);
            }
        }

        private static async Task<string> HashAsync(string path, CancellationToken token)
        {
            await using var file = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }
    }
}
