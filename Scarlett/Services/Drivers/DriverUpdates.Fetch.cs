using Microsoft.Win32;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Drivers
{
    /// <summary>
    /// The parts of <see cref="DriverUpdates"/> that run without a press: downloading the maker's drivers ahead, so that
    /// installing is one press, and reading a device again after the restart its driver asked for.
    /// </summary>
    internal static partial class DriverUpdates
    {
        // ── Downloading ahead ──────────────────────────────────────────────────────────────────────────────────

        /// <summary>Kept free on the disk beside what a driver takes (its file, unpacked, and the copy of the one before).</summary>
        private const long DiskSpare = 5L << 30;
        private static CancellationTokenSource? _fetchStop;
        private static Task _fetch = Task.CompletedTask;
        private static string? _fetching;

        /// <summary>The driver being downloaded ahead (its key), or null.</summary>
        public static string? Fetching => Volatile.Read(ref _fetching);

        /// <summary>The maker's installer is here: installing it needs no download.</summary>
        public static bool Ready(DriverOffer offer) =>
#if DEBUG
            _pretend != null ? _pretend == "ready" :
#endif
            offer.Package.Source != DriverSource.WindowsUpdate && offer.Package.Sha256 is { } sha && File.Exists(DownloadPath(sha));

        /// <summary>
        /// Downloads and checks the offered drivers of the maker's that aren't here yet, one after another, while
        /// <see cref="DriverChecks.MayFetch"/> holds; it stops when that ends and goes on from there the next time. Windows
        /// Update downloads its own as it installs them. Nothing is installed. Call on the UI thread; does nothing while
        /// one runs.
        /// </summary>
        public static void FetchSoon()
        {
#if DEBUG
            if (_pretend != null) return;
#endif
            if (!_fetch.IsCompleted || !MayFetchNow()) return;
            _fetchStop = new CancellationTokenSource();
            _fetch = FetchAsync(_fetchStop);
        }

        private static bool MayFetchNow() => DriverChecks.MayFetch(
            gameRunning: PowerService.ForegroundGame != null,
            pluggedIn: PowerService.Source == PowerSource.Plugged,
            downloading: DownloadManager.ActiveJobs.Any(),
            busy: Installing,
            metered: Updates.Connection.Metered());

        private static async Task FetchAsync(CancellationTokenSource stop)
        {
            try
            {
                if (_offersRead) DeleteOldDownloads();
                var kept = Kept();
                foreach (var offer in Offers.ToList())
                {
                    if (stop.IsCancellationRequested || !MayFetchNow()) return;
                    var p = offer.Package;
                    if (p.Source == DriverSource.WindowsUpdate || p.Sha256 == null || Ready(offer) || StateOf(offer.Key) != null
                        || SettingsStore.Data.DriversWithoutEffect.Contains(offer.Key) || SettingsStore.Data.DriversNotTrusted.Contains(p.Sha256)
                        || DriverChecks.WasPutBack(offer, kept)) continue;
                    if (!RoomFor(p)) { DebugLogger.Log($"[Drivers] {p.Title} {p.Version} isn't downloaded ahead: too little free on the disk"); continue; }
                    Volatile.Write(ref _fetching, offer.Key);
                    Changed?.Invoke();
                    var watch = Stopwatch.StartNew();
                    var download = DownloadAsync(p, _ => { }, stop.Token);
                    // Looked at while it downloads only: a game, the charger or another download ends it.
                    while (await Task.WhenAny(download, Task.Delay(2000)) != download)
                        if (!stop.IsCancellationRequested && !MayFetchNow())
                        {
                            DebugLogger.Log($"[Drivers] {p.Title} {p.Version}: the download ahead waits (a game, the charger, the connection or another download)");
                            stop.Cancel();
                        }
                    var (path, wrong) = await download;
                    if (wrong) NotTrusted(p.Sha256);
                    if (path is { } file)
                    {
                        string? signer = await Task.Run(() => Authenticode.ValidSigner(file));
                        if (signer == null || !DriverScripts.SignerAllowed(signer, p.Source, p.Kind))
                        {
                            DebugLogger.Log($"[Drivers] {p.Title} {p.Version} downloaded ahead is signed by '{DriverScripts.Organisation(signer)}': not kept");
                            TryDelete(file);
                            NotTrusted(p.Sha256);
                            SetState(offer.Key, new(InstallStep.Failed, Result: signer == null ? DriverScriptResult.BadSignature : DriverScriptResult.WrongSigner));
                        }
                        else DebugLogger.Log($"[Drivers] {p.Title} {p.Version} downloaded ahead in {watch.Elapsed.TotalSeconds:0} s, ready to install");
                    }
                    Volatile.Write(ref _fetching, null);
                    Changed?.Invoke();
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] downloading ahead: {ex.GetType().Name} {ex.Message}"); }
            finally
            {
                if (Interlocked.Exchange(ref _fetching, null) != null) Changed?.Invoke();
            }
        }

        /// <summary>Kept, so a wrong hash in the maker's list isn't the same download every hour. A press still tries it.</summary>
        private static void NotTrusted(string sha)
        {
            SettingsStore.Data.DriversNotTrusted = SettingsStore.Data.DriversNotTrusted.Where(s => s != sha).Append(sha).TakeLast(20).ToList();
            SettingsStore.Save();
        }

        /// <summary>Ends a download ahead and waits for it, so an install doesn't write the same file.</summary>
        private static async Task StopFetchAsync()
        {
            _fetchStop?.Cancel();
            await _fetch;
        }

        /// <summary>The installer, the same unpacked and the kept driver, beside <see cref="DiskSpare"/>.</summary>
        private static bool RoomFor(DriverPackage p)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(DownloadPath("x"))!);
                return drive.AvailableFreeSpace > 4 * (p.Size ?? 1L << 30) + DiskSpare;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }

        /// <summary>Installers of drivers that aren't offered any more (a newer one came, or it was installed another way).</summary>
        private static void DeleteOldDownloads()
        {
            try
            {
                string folder = Path.GetDirectoryName(DownloadPath("x"))!;
                if (!Directory.Exists(folder)) return;
                var wanted = Offers.Select(o => o.Package.Sha256).Where(s => s != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.GetFiles(folder))
                {
                    string name = Path.GetFileName(file);
                    if ((name.EndsWith(".exe") || name.EndsWith(".exe.part")) && !wanted.Contains(name.Substring(0, name.IndexOf('.')))) TryDelete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // ── After a restart ────────────────────────────────────────────────────────────────────────────────────

        /// <summary>What came of the drivers a restart finished, found this run; shown on the page until Scarlett closes.</summary>
        public static IReadOnlyList<DriverAfterRestart> AfterRestart { get; private set; } = Array.Empty<DriverAfterRestart>();

        private static bool _readingAfterRestart;

        /// <summary>Read again after the restart; only the last thing done to a device counts.</summary>
        private static void AwaitRestart(DriverInstallRecord record)
        {
            Forget(record.InstanceId);
            if (record.Boot.Length == 0) record.Boot = BootNow();
            SettingsStore.Data.DriversAwaitingRestart = SettingsStore.Data.DriversAwaitingRestart.Append(record).ToList();
        }

        /// <summary>Something new was done to a device: what was found or awaited before says nothing any more.</summary>
        private static void Forget(string instanceId)
        {
            SettingsStore.Data.DriversAwaitingRestart = SettingsStore.Data.DriversAwaitingRestart.Where(a => !Same(a.InstanceId, instanceId)).ToList();
            AfterRestart = AfterRestart.Where(a => !Same(a.InstanceId, instanceId)).ToList();
        }

        private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

        /// <summary>After a batch: the drivers a restart finishes are read again after it, and the ones that changed nothing remembered.</summary>
        private static void Remember(List<DriverOffer> order, Dictionary<string, (DriverScriptResult Result, string? Now)> results)
        {
            bool changed = false;
            foreach (var o in order)
            {
                if (!results.TryGetValue(o.Key, out var r)) continue;
                if (StateAfter(o, r.Result, r.Now).Step == InstallStep.NeedsRestart)
                {
                    AwaitRestart(new()
                    {
                        Key = o.Key, Title = o.Package.Title, InstanceId = o.Device.InstanceId, Before = o.Device.Version,
                        Offered = DriverMatching.ShownVersion(o.Package), Judged = DriverChecks.Judged(o.Package), HadMakersDriver = DriverChecks.Makers(o.Device.InfName),
                    });
                    changed = true;
                }
                // The earlier driver is what should be running then.
                else if (r.Result is DriverScriptResult.EarlierPutBackNeedsRestart or DriverScriptResult.LeftBroken)
                {
                    AwaitRestart(new() { Title = o.Package.Title, InstanceId = o.Device.InstanceId, Before = o.Device.Version, Offered = o.Device.Version ?? "", Judged = true, HadMakersDriver = DriverChecks.Makers(o.Device.InfName) });
                    changed = true;
                }
                else if (r.Result is DriverScriptResult.Installed or DriverScriptResult.EarlierPutBack) { Forget(o.Device.InstanceId); changed = true; }
                else if (r.Result == DriverScriptResult.Unchanged) { WithoutEffect(o.Key); changed = true; }
            }
            if (changed) SettingsStore.Save();
        }

        private static void WithoutEffect(string key) =>
            SettingsStore.Data.DriversWithoutEffect = SettingsStore.Data.DriversWithoutEffect.Where(k => k != key).Append(key).TakeLast(20).ToList();

        /// <summary>
        /// Once after a restart that finishes a driver: reads the devices and says what each really has. Empty when no
        /// driver waits for that, or Windows hasn't restarted since. Call on the UI thread.
        /// </summary>
        public static async Task<IReadOnlyList<DriverAfterRestart>> AfterRestartAsync()
        {
            var none = Array.Empty<DriverAfterRestart>();
            var d = SettingsStore.Data;
            await TakeUpRepairAsync();
            string boot = BootNow();
            var due = d.DriversAwaitingRestart.Where(a => a.Boot != boot).ToList();
            if (due.Count == 0 || _readingAfterRestart) return none;
            _readingAfterRestart = true;
            IReadOnlyList<InstalledDevice> devices;
            try
            {
                // Windows can still be putting a driver on when Scarlett opens at sign-in: a problem is only one that stays.
                var watch = Stopwatch.StartNew();
                devices = await Task.Run(ReadDevices);
                while (watch.Elapsed < SettleTime && due.Any(a => After(a, devices).Verdict is null or DriverVerdict.Problem or DriverVerdict.Missing))
                {
                    await Task.Delay(TimeSpan.FromSeconds(15));
                    devices = await Task.Run(ReadDevices);
                }
            }
            finally { _readingAfterRestart = false; }
            if (devices.Count == 0) return none; // read again the next time
            var found = new List<DriverAfterRestart>();
            foreach (var a in due)
            {
                var (device, verdict) = After(a, devices);
                DebugLogger.Log($"[Drivers] after the restart: {a.Title} {a.Before} → {a.Offered}, the device has {device?.Version ?? "no driver"} ({device?.InfName}, problem {device?.Problem}): {verdict?.ToString() ?? "couldn't be read"}");
                // A part that leaves its device's version alone: only a problem can be told.
                bool wrong = verdict is DriverVerdict.Problem or DriverVerdict.Missing;
                if (verdict is not { } v || (!wrong && !a.Judged)) continue;
                if (v == DriverVerdict.Unchanged && a.Key.Length > 0) WithoutEffect(a.Key);
                found.Add(new(a.Title, a.InstanceId, v, device?.Version ?? "", wrong
                    ? Kept().FirstOrDefault(k => k.InstanceId.Equals(a.InstanceId, StringComparison.OrdinalIgnoreCase)) : null));
            }
            d.DriversAwaitingRestart = d.DriversAwaitingRestart.Where(a => !due.Contains(a)).ToList();
            SettingsStore.Save();
            AfterRestart = found;
            Changed?.Invoke();
            return found;
        }

        private static readonly TimeSpan SettleTime = TimeSpan.FromMinutes(2);

        private static (InstalledDevice? Device, DriverVerdict? Verdict) After(DriverInstallRecord a, IReadOnlyList<InstalledDevice> devices)
        {
            var device = devices.FirstOrDefault(x => Same(x.InstanceId, a.InstanceId));
            return (device, device == null ? DriverVerdict.Missing
                : a.HadMakersDriver && !DriverChecks.Makers(device.InfName) ? DriverVerdict.Problem
                : DriverChecks.Judge(a.Before, device.Version, a.Offered, device.Problem, restartDue: false));
        }

        /// <summary>
        /// This run of Windows: the number it counts its starts with, or when it started (to 10 minutes) where that can't
        /// be read.
        /// </summary>
        private static string BootNow() => Boot.Value;
        private static readonly Lazy<string> Boot = new(ReadBoot);

        private static string ReadBoot()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters");
                if (key?.GetValue("BootId") is int id) return "boot " + id;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            return "since " + (DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64)).Ticks / TimeSpan.FromMinutes(10).Ticks;
        }

        // ── AMD Software ───────────────────────────────────────────────────────────────────────────────────────

        private static string? ReadAmdSoftwareVersion()
        {
            try
            {
                switch (AmdSoftware.Installed(out var exe))
                {
                    case AmdSoftware.Install.Desktop:
                        return FileVersionInfo.GetVersionInfo(exe!).ProductVersion?.Trim() is { Length: > 0 } v ? v : null;
                    case AmdSoftware.Install.Store:
                        string family = AmdSoftware.StoreApp.Substring(0, AmdSoftware.StoreApp.IndexOf('!'));
                        var package = new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty, family).FirstOrDefault();
                        return package?.Id.Version is { } n ? $"{n.Major}.{n.Minor}.{n.Build}" : null;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] AMD Software's version: {ex.GetType().Name} {ex.Message}"); }
            return null;
        }
    }
}
