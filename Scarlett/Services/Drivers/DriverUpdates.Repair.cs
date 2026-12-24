using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Drivers
{
    /// <summary>
    /// Settings → Drivers → Repair the graphics driver (asked for by the user 2026-12-22): deletes the graphics driver and
    /// installs the maker's again (<see cref="DriverScripts.Repair"/>), for a damaged one. The player presses and agrees
    /// first; it never runs by itself.
    /// </summary>
    internal static partial class DriverUpdates
    {
        /// <summary>The repair's state is under this key (<see cref="StateOf"/>).</summary>
        public const string RepairKey = "repair:graphics";

        /// <summary>
        /// Only on a Legion Go 2, whose package was read to have one graphics driver and a switch that only unpacks it. An
        /// Ally's comes from ASUS in another installer, which hasn't been. And on the Experimental channel only
        /// (<see cref="DriverChecks.RepairOffered"/>); a repair already under way is seen to its end on either.
        /// </summary>
        public static bool CanRepair => Device.Value is { } device && DriverChecks.RepairOffered(ExperimentalFeatures.Channel, device.Source, device.Model)
            && Graphics is { } gpu && DriverChecks.Makers(gpu.InfName) && GraphicsListed is { Url: not null, Sha256: not null };

        /// <summary>
        /// Repairs in the background, with one admin prompt. False when an install is running, or there is nothing to do it
        /// with. Call on the UI thread.
        /// </summary>
        public static bool Repair()
        {
#if DEBUG
            if (_pretend != null) return false;
#endif
            if (!CanRepair || RestartPending || Interlocked.Exchange(ref _installing, 1) == 1) return false;
            _ = RepairAsync(GraphicsListed!, Graphics!);
            return true;
        }

        private static async Task RepairAsync(DriverPackage package, InstalledDevice gpu)
        {
            var record = new DriverRepairRecord { Run = Guid.NewGuid(), InstanceId = gpu.InstanceId, Title = package.Title, Offered = DriverMatching.ShownVersion(package), Boot = BootNow() };
            var result = DriverScriptResult.Failed;
            IReadOnlyDictionary<string, string> lines = new Dictionary<string, string>();
            using var awake = Sleep.StayAwakeRequest.Create("Scarlett is repairing the graphics driver");
            string holdFile = Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "Drivers", $"hold-{record.Run:N}.txt");
            SetState(RepairKey, new(InstallStep.Waiting));
            Changed?.Invoke();
            try
            {
                await StopFetchAsync();
                DebugLogger.Log($"[Drivers] repairing the graphics driver: {gpu.Version} ({gpu.InfName}, problem {gpu.Problem}), with {package.Source} {package.Title} {package.Version}");
                if (await PrepareRepairAsync(package) is { } early) result = early;
                else if (DriverScripts.Repair(package, gpu, DownloadPath(package.Sha256!), record.Run, holdFile) is not { } script) result = DriverScriptResult.CouldNotStart;
                else
                {
                    SettingsStore.Data.DriverRepair = record;
                    SettingsStore.Save();
                    SetState(RepairKey, new(InstallStep.Approve));
                    (result, lines) = await RunAsync(script, record.Run, "repair the graphics driver", () => SetState(RepairKey, new(InstallStep.Checking)), () => FollowRepair(record.Run, holdFile));
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] repair: {ex}");
                // The script goes on without this: its own end is what is said.
                while (ScriptRunning()) await Task.Delay(2000);
                lines = ReadResultFile(record.Run);
                result = EndOf(lines);
            }
            finally { TryDelete(holdFile); }
            EndRepair(record, result, lines);
        }

        /// <summary>Each second of a repair: its step, and until something is removed, a game or the charger still stops it.</summary>
        private static void FollowRepair(Guid run, string? holdFile)
        {
            if (StateOf(RepairKey)?.Step == InstallStep.Installing) return;
            if (ReadResultFile(run).ContainsKey("installing"))
            {
                SetState(RepairKey, new(InstallStep.Installing));
                GraphicsInstalling?.Invoke();
            }
            else if (holdFile != null && Block(ignoreBusy: true) is var block and not DriverInstallBlock.None && !File.Exists(holdFile))
                try { File.WriteAllText(holdFile, block.ToString()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DebugLogger.Log($"[Drivers] hold file: {ex.Message}"); }
        }

        private static void EndRepair(DriverRepairRecord record, DriverScriptResult ended, IReadOnlyDictionary<string, string> lines)
        {
            // Ended in the middle by something else: the device may have no driver.
            var result = DriverChecks.RepairResult(ended, lines.ContainsKey("installing"));
            string? now = lines.TryGetValue("now", out var read) && read.Length > 0 ? read : null;
            int? problem = lines.TryGetValue("problem", out var p) && int.TryParse(p, out int code) ? code : null;
            bool restorePoint = !lines.TryGetValue("restore", out var made) || made == "made";
            bool put = result is DriverScriptResult.Installed or DriverScriptResult.InstalledNeedsRestart or DriverScriptResult.EarlierPutBack or DriverScriptResult.EarlierPutBackNeedsRestart;
            // Windows has restarted since (Scarlett was closed): read again now rather than after another restart.
            bool restarted = record.Boot != BootNow();
            bool restart = result is DriverScriptResult.InstalledNeedsRestart or DriverScriptResult.FinishesAtRestart or DriverScriptResult.EarlierPutBackNeedsRestart or DriverScriptResult.LeftBroken;
            if (restart || (put && restarted))
                AwaitRestart(new() { Title = record.Title, InstanceId = record.InstanceId, Offered = record.Offered, Judged = true, HadMakersDriver = true, Boot = record.Boot });
            else if (put) Forget(record.InstanceId);
            restart &= !restarted;
            SettingsStore.Data.DriverRepair = null;
            SettingsStore.Save();
            if ((put || result == DriverScriptResult.LeftBroken) && Graphics is { } gpu && Same(gpu.InstanceId, record.InstanceId))
                Graphics = gpu with { Version = now, Made = now == gpu.Version ? gpu.Made : null };
            lock (Gate)
            {
                if (restarted || result is DriverScriptResult.Installed or DriverScriptResult.Declined) States.Remove(RepairKey);
                else States[RepairKey] = new(result is DriverScriptResult.InstalledNeedsRestart or DriverScriptResult.FinishesAtRestart ? InstallStep.NeedsRestart : InstallStep.Failed, Result: result, Now: now, Problem: problem);
            }
            RestartPending = _restartPending || restart;
            Volatile.Write(ref _installing, 0);
            Changed?.Invoke();
            Progress?.Invoke();
            if (restarted) return; // the check after the restart says it
            InstallEnded?.Invoke(new DriverBatchOutcome(new[] { (record.Title, result, now) }, 0, DriverInstallBlock.None, restart, PutBack: false, Repair: true, RestorePoint: restorePoint, Problem: problem));
            if (put && !restart) _ = CheckAsync(force: true);
        }

        /// <summary>
        /// A repair an earlier Scarlett started and didn't see the end of (it closed while the screen was black): waited for
        /// while its script still runs, then ended as usual. Does nothing when there is none.
        /// </summary>
        private static async Task TakeUpRepairAsync()
        {
            if (SettingsStore.Data.DriverRepair is not { } record || Interlocked.Exchange(ref _installing, 1) == 1) return;
            DebugLogger.Log($"[Drivers] taking up the repair {record.Run:D} from before Scarlett closed");
            try
            {
                if (ScriptRunning())
                {
                    SetState(RepairKey, new(InstallStep.Checking));
                    Changed?.Invoke();
                    while (ScriptRunning()) { FollowRepair(record.Run, null); await Task.Delay(2000); }
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] taking up the repair: {ex.GetType().Name} {ex.Message}"); }
            var lines = ReadResultFile(record.Run);
            if (lines.Count == 0)
            {
                // The admin prompt was never answered, or declined: nothing happened, and there is nothing to say.
                SettingsStore.Data.DriverRepair = null;
                SettingsStore.Save();
                lock (Gate) States.Remove(RepairKey);
                Volatile.Write(ref _installing, 0);
                Changed?.Invoke();
                return;
            }
            EndRepair(record, EndOf(lines), lines);
        }

        /// <summary>How a repair's script says it ended; Failed when it didn't get to say it.</summary>
        private static DriverScriptResult EndOf(IReadOnlyDictionary<string, string> lines) =>
            lines.TryGetValue("end", out var end) && int.TryParse(end, out int code) ? DriverScripts.ResultOf(null, code) : DriverScriptResult.Failed;

        /// <summary>An elevated driver script runs, whoever started it: it holds a name in Windows until it ends.</summary>
        private static bool ScriptRunning()
        {
            try
            {
                if (!Mutex.TryOpenExisting(DriverScripts.ScriptMutex, out var held)) return false;
                held.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; } // an administrator's, which can't be opened from here
        }

        /// <summary>The maker's package here and checked, before the admin prompt; what went wrong otherwise.</summary>
        private static async Task<DriverScriptResult?> PrepareRepairAsync(DriverPackage package)
        {
            if (!RoomFor(package)) return DriverScriptResult.NoRoom;
            SetState(RepairKey, new(InstallStep.Downloading));
            var (file, wrong) = await DownloadAsync(package, f => SetState(RepairKey, new(InstallStep.Downloading, f)), CancellationToken.None);
            if (file == null) return wrong ? DriverScriptResult.HashMismatch : DriverScriptResult.DownloadFailed;
            SetState(RepairKey, new(InstallStep.Checking));
            string? signer = await Task.Run(() => Authenticode.ValidSigner(file));
            if (signer == null || !DriverScripts.SignerAllowed(signer, package.Source, package.Kind))
            {
                TryDelete(file);
                return signer == null ? DriverScriptResult.BadSignature : DriverScriptResult.WrongSigner;
            }
            return Block(ignoreBusy: true) != DriverInstallBlock.None ? DriverScriptResult.HeldBack : null;
        }
    }
}
