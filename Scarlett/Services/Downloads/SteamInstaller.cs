using Microsoft.Win32;
using Scarlett.Services.Library;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Steam games, downloaded by the Steam client running silently in the background (no Steam window).
    /// Scarlett writes the game's install manifest marked "needs download", then quietly restarts Steam so it
    /// picks it up. If a Steam game is being played, the restart waits until that game is closed.
    /// Progress comes from the manifest Steam keeps updating.
    /// When Steam is running, the download is first asked of the running client through Steam's remote-install
    /// service (<see cref="SteamRemoteClient"/>), which needs no restart and so doesn't wait for a game; anything that
    /// stops that route before Steam has taken the game on falls back to the method above. While that one waits for a game
    /// to close, the running Steam is asked again now and then (<see cref="SteamRetry"/>).
    /// </summary>
    /// <param name="restored">It was waiting when Scarlett last closed (<see cref="WaitingInstalls"/>).</param>
    internal sealed class SteamInstaller(bool restored = false) : IInstaller
    {
        public bool CanPause => false;

        /// <summary>Set once Steam accepted this job through the remote route (account, this PC's session).</summary>
        private (string User, ulong Instance)? _remote;

        /// <summary>The last request that ended without an answer: Steam may have got it all the same.</summary>
        private (string User, ulong Instance)? _maybe;

        /// <summary>The game's manifest before Steam was first asked. Null when there was none, or for a restored job, whose manifest is Scarlett's.</summary>
        private string? _before;

        /// <summary>Set by the shell: a game is being started, which Steam doesn't report as running until it is up.</summary>
        internal static Func<bool>? GameLaunching { get; set; }

        /// <summary>How long a restored download leaves Steam and Scarlett to start before it may restart Steam.</summary>
        private static readonly TimeSpan StartsWithin = TimeSpan.FromMinutes(2);

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            var steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamIsnTInstalled"));
            var appId = job.Item.Id;

            if (!restored) _before = ReadManifest(appId).Text;
            else if (await LetScarlettStartAsync(job, report, appId, ct) is string pickedUp)
            {
                await MonitorAsync(job, report, steam, appId, pickedUp, ct);
                return;
            }

            if (SteamRunning() && await TryRemoteAsync(job, report, appId, waiting: false, ct) is string remoteManifest)
            {
                await MonitorAsync(job, report, steam, appId, remoteManifest, ct);
                return;
            }
            ct.ThrowIfCancellationRequested(); // renewing the sign-in doesn't end early: canceled meanwhile

            WriteManifest(job, appId);
            if (await WaitForGameAsync(job, report, appId, ct) is string taken)
            {
                await MonitorAsync(job, report, steam, appId, taken, ct);
                return;
            }

            job.State = DownloadState.Starting;
            job.Message = L10n.Get("StartingSteamInTheBackground");
            report();
            string manifest = WriteManifest(job, appId);
            await RestartSteamSilentlyAsync(steam, ct);
            await MonitorAsync(job, report, steam, appId, manifest, ct);
        }

        /// <summary>
        /// The manifest Steam finds when it next starts: the game's own when any Steam library has one, else a new one in
        /// the library with the most space. Never over an existing file.
        /// </summary>
        private static string WriteManifest(DownloadJob job, string appId)
        {
            if (ReadManifest(appId).Path is string existing) return existing;
            var manifest = Path.Combine(PickLibrary(), $"appmanifest_{appId}.acf");
            var installDir = Regex.Replace(job.Item.Title, @"[<>:""/\\|?*]", "").Trim();
            File.WriteAllText(manifest, $$"""
                "AppState"
                {
                	"appid"		"{{appId}}"
                	"Universe"		"1"
                	"name"		"{{job.Item.Title.Replace("\"", "")}}"
                	"StateFlags"		"1026"
                	"installdir"		"{{installDir}}"
                	"LastUpdated"		"0"
                	"SizeOnDisk"		"0"
                	"buildid"		"0"
                	"BytesToDownload"		"0"
                	"BytesDownloaded"		"0"
                	"AutoUpdateBehavior"		"0"
                	"AllowOtherDownloadsWhileRunning"		"0"
                	"ScheduledAutoUpdate"		"0"
                }
                """);
            DebugLogger.Log($"[Steam] wrote {manifest}");
            return manifest;
        }

        /// <summary>
        /// Never interrupt a play session: wait for any Steam game to close before restarting Steam (null). Meanwhile the
        /// running Steam is asked again; the manifest to monitor once it has taken the game on.
        /// </summary>
        private async Task<string?> WaitForGameAsync(DownloadJob job, Action report, string appId, CancellationToken ct)
        {
            int waitingFor = 0;
            DateTime? launchSeen = null;
            // A launch canceled on the loading screen may still go through, so one counts for a while after it was seen.
            bool Launching()
            {
                if (GameLaunching?.Invoke() == true) launchSeen = DateTime.UtcNow;
                return launchSeen is { } seen && (DateTime.UtcNow - seen).Duration() < TimeSpan.FromSeconds(60);
            }
            var retry = new SteamRetry(DateTime.UtcNow, Online(), TokenUsable());
            while (GameInTheWay() is var running && (Launching() | running != 0))
            {
                var game = GameOf(running);
                if (running == 0) { waitingFor = 0; job.WaitingFor = null; } // still starting
                else if (running != waitingFor)
                {
                    waitingFor = running;
                    job.WaitingFor = game?.Name ?? SteamAppName(running);
                    DebugLogger.Log($"[Steam] {job.Title} waits for {job.WaitingFor ?? "an unknown game"} ({running}) to close");
                }
                job.WaitingForSuspended = game != null && QuickResume.IsSuspended(game.Key);
                bool tokenUsable = TokenUsable();
                job.WaitReason = SteamWait.Reason(SettingsStore.Data.LinkedSteamId != null, tokenUsable, SteamCommunity.SignIn);
                job.State = DownloadState.WaitingForGame;
                report();

                if (TakenMeanwhile(appId) is string taken) { DoneWaiting(job); return taken; }
                if (retry.Due(DateTime.UtcNow, Online(), tokenUsable, SteamCommunity.SignIn == SteamSignInState.Expired))
                {
                    DebugLogger.Log($"[SteamRemote] {appId}: still waiting; asking the running Steam again");
                    var manifest = await TryRemoteAsync(job, report, appId, waiting: true, ct);
                    retry.Tried(DateTime.UtcNow);
                    if (manifest != null) { DoneWaiting(job); return manifest; }
                    ct.ThrowIfCancellationRequested();
                    WriteManifest(job, appId); // asking takes ours away, so that Steam makes its own
                }
                await Task.Delay(5000, ct);
            }
            DoneWaiting(job);
            return TakenMeanwhile(appId);
        }

        private static void DoneWaiting(DownloadJob job)
        {
            job.WaitingFor = null;
            job.WaitingForSuspended = false;
            job.WaitReason = SteamWaitReason.GameCloses;
        }

        /// <summary>Steam has taken the game on since the download was asked for, without this job knowing: its manifest, else null.</summary>
        private string? TakenMeanwhile(string appId)
        {
            var (path, text) = ReadManifest(appId);
            if (path == null || !SteamRemoteData.TakenWhileWaiting(text, _before, appId)) return null;
            RemoveOurUntouchedStub(appId); // ours may be in another library: Steam would find two
            DebugLogger.Log($"[Steam] {appId}: Steam has it already ({path}); no restart needed");
            _remote = _maybe;
            return path;
        }

        /// <summary>The linked account's Web API token is at hand, so the running Steam can be asked.</summary>
        private static bool TokenUsable() => SteamCommunity.SignIn != SteamSignInState.Expired // Steam can end a sign-in before its token runs out
            && SteamRemoteClient.Account is string user && SteamCommunity.HasUsableToken(user);

        private static bool Online()
        {
            try
            {
                return NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
                    is NetworkConnectivityLevel.InternetAccess or NetworkConnectivityLevel.ConstrainedInternetAccess;
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] network state unavailable: {ex.Message}"); return true; }
        }

        private static Scarlett.Models.Game? GameOf(int appId) => LibraryService.Games.Concat(LibraryService.Hidden)
            .FirstOrDefault(g => g.Source == Scarlett.Models.GameSource.Steam && g.SourceId == appId.ToString());

        /// <summary>
        /// The Steam games whose manifests Scarlett wrote and Steam never loaded, as downloads: they were waiting for a
        /// game to close when Scarlett closed.
        /// </summary>
        internal static System.Collections.Generic.List<Scarlett.Models.StoreItem> WaitingInstalls()
        {
            var items = new System.Collections.Generic.List<Scarlett.Models.StoreItem>();
            var steams = new System.Collections.Generic.HashSet<string>(); // Steam has these, whatever else is on the disk
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var path in Directory.EnumerateFiles(dir, "appmanifest_*.acf"))
                {
                    string text;
                    try { text = File.ReadAllText(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                    if (SteamRemoteData.WaitingInstall(text) is not var (id, name))
                    {
                        if (SteamRemoteData.ManifestFields(text).TryGetValue("appid", out var other)) steams.Add(other);
                        continue;
                    }
                    if (items.Any(i => i.Id == id)) continue;
                    items.Add(new()
                    {
                        Id = id, Title = name, Source = Scarlett.Models.GameSource.Steam, InstallUri = "steam://install/" + id,
                        CoverUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_600x900.jpg",
                        HeroUrl = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{id}/library_hero.jpg",
                    });
                }
            }
            items.RemoveAll(i => steams.Contains(i.Id));
            return items;
        }

        /// <summary>
        /// Scarlett has just started, perhaps with Windows and with Steam beside it: until both are up and signed in, Steam
        /// is asked again rather than restarted, or picks the download up by itself. Its manifest then; null when that
        /// didn't come about in time, or a game is in the way.
        /// </summary>
        private async Task<string?> LetScarlettStartAsync(DownloadJob job, Action report, string appId, CancellationToken ct)
        {
            job.State = DownloadState.Starting;
            job.Message = L10n.Get("WaitingForSteam");
            report();
            var waited = Stopwatch.StartNew();
            var next = TimeSpan.Zero;
            while (waited.Elapsed < StartsWithin && GameInTheWay() == 0)
            {
                if (TakenMeanwhile(appId) is string taken) return taken;
                if (waited.Elapsed >= next && SteamRunning() && TokenUsable())
                {
                    if (await TryRemoteAsync(job, report, appId, waiting: true, ct) is string manifest) return manifest;
                    ct.ThrowIfCancellationRequested();
                    WriteManifest(job, appId);
                    next = waited.Elapsed + TimeSpan.FromSeconds(20);
                }
                await Task.Delay(2000, ct);
            }
            return TakenMeanwhile(appId);
        }

        /// <summary>
        /// Follows an update Steam has begun (<see cref="SteamUpdater"/>) until nothing of it is left. The game counts as
        /// installed all along, so what ends an install or says that Steam gave up reads differently here.
        /// </summary>
        internal Task FollowUpdateAsync(DownloadJob job, Action report, string steam, string appId, string manifest, (string User, ulong Instance)? remote, CancellationToken ct)
        {
            _remote = remote;
            _update = true;
            return MonitorAsync(job, report, steam, appId, manifest, ct);
        }

        /// <summary>This follows an update of an installed game, not an install.</summary>
        private bool _update;

        /// <summary>Until the manifest says installed. Progress as below; on the remote route Steam's own figures when it gives them.</summary>
        private async Task MonitorAsync(DownloadJob job, Action report, string steam, string appId, string manifest, CancellationToken ct)
        {
            // Steam doesn't update the manifest while downloading, so progress is estimated from the total size
            // in Steam's content log and the bytes Steam has written to disk since the download began.
            var logPath = Path.Combine(steam, "logs", "content_log.txt");
            var startedAt = DateTime.Now;
            var started = DateTime.UtcNow;
            long baseline = SteamBytesWritten();
            long lastWritten = 0;
            var lastTime = DateTime.UtcNow;
            long totalHint = 0, already = 0;
            // For an update only: Steam has let it lie, or leaves it for the game that is open.
            Updates.SteamStall stall = new(Updates.SteamStall.GivenUp), quiet = new(Updates.SteamStall.HeldBack);
            var remote = new RemoteProgress(_remote, appId);
            Stopwatch? stopped = null;
            var poll = new SteamManifestPoll();
            var hold = new SteamHold();
            var silence = new SteamSilence();
            var nudge = new SteamNudge();
            var paused = new SteamPause();
            // Steam has the game but holds it back for the one that runs: say so, and let the other downloads go on.
            void ShowHeld(int running, Scarlett.Models.Game? game, SteamWaitReason reason = SteamWaitReason.HeldBySteam)
            {
                job.WaitingFor = game?.Name ?? SteamAppName(running);
                job.WaitReason = reason;
                job.BytesPerSecond = 0;
                if (job.State != DownloadState.WaitingForGame)
                    DebugLogger.Log($"[SteamRemote] {appId}: waits for {job.WaitingFor ?? "a game"} ({running}): {reason}, {(silence.Answered ? "Steam gave figures before" : "Steam never gave figures")}");
                job.State = DownloadState.WaitingForGame;
                report();
            }
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(1500, ct);
                // Steam may be writing the file just now: then the next look tells.
                string? text = null;
                Exception? failed = null;
                bool there = File.Exists(manifest);
                try { if (there) text = File.ReadAllText(manifest); }
                catch (FileNotFoundException) { there = false; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = ex; }
                if (poll.Unreadable(failed != null)) throw failed!;
                if (poll.Removed(there)) throw new InvalidOperationException(L10n.Get("SteamRemovedTheInstall"));
                if (text == null) continue;
                var st = VdfNode.Parse(text).Child("AppState");
                int.TryParse(st?.Get("StateFlags"), out var flags);
                if (_update ? Updates.SteamUpdate.Finished(flags) : flags == 4) return; // fully installed

                // Steam gave up (it keeps the game paused in its own queue): say why instead of sitting at 0%.
                // A full disk is final; anything else gets a minute in case Steam picks it up again by itself.
                if (SteamRemoteData.SteamGaveUp(text, _update) is int result)
                {
                    stopped ??= Stopwatch.StartNew();
                    if (result == SteamRemoteData.DiskFull || stopped.Elapsed > TimeSpan.FromSeconds(60))
                    {
                        string why = StopMessage(result, manifest, text);
                        DebugLogger.Log($"[Steam] {job.Title}: Steam stopped the download (result {result}): {why}");
                        throw new InstallFailedException(result == SteamRemoteData.DiskFull ? DownloadFailure.DiskSpace : DownloadFailure.Other, why);
                    }
                }
                else stopped = null;

                var app = await remote.PollAsync(ct);
                int running = GameInTheWay();
                nudge.Look(DateTime.UtcNow);
                if (app != null) silence.Heard();
                // Steam gave figures before: one question it didn't answer (a slow network) changes nothing. The hold's count
                // goes on: the same bytes after the gap mean that nothing came in during it either.
                else if (silence.Brief(DateTime.UtcNow)) continue;
                bool pausedInSteam = paused.ByPlayer(DateTime.UtcNow, app?.DownloadPaused == true, running != 0 || GameLaunching?.Invoke() == true);
                if (app != null && hold.Held(DateTime.UtcNow, running != 0, Online(),
                    waiting: !pausedInSteam && app.InSteamsQueue && app.BytesDownloadRate == 0 && (app.BytesToDownload == 0 || app.BytesDownloaded < app.BytesToDownload), app.BytesDownloaded))
                {
                    var game = GameOf(running);
                    stall.Rest();
                    // Behind another in Steam's queue: that one may be what it waits for, and it mustn't jump ahead.
                    if (app.QueuePosition > 0) { ShowHeld(running, game, SteamWaitReason.QueuedInSteam); continue; }
                    // Nobody is playing the frozen game: ask for this download, as Resume in Steam's own list does, and give it
                    // its time before it counts as waiting. Download mode would put the device to sleep the moment it does.
                    if (game != null && QuickResume.IsSuspended(game.Key)
                        && nudge.Due(running, app.BytesDownloaded, Sleep.SleepCoordinator.InDownloadMode))
                    {
                        var resumed = await SteamRemoteClient.SetUpdateStateAsync(_remote!.Value.User, _remote.Value.Instance, appId, resume: true, ct);
                        DebugLogger.Log($"[SteamRemote] {appId}: Steam holds it while {game.Name} ({running}) is suspended (paused {app.DownloadPaused}, queue {app.QueuePosition}, downloading {app.NumDownloading}); asked it to go on: {resumed.Status}, {resumed.Detail}");
                        nudge.Asked(reached: resumed.Status == SteamRemoteStatus.Ok);
                        hold.Rest();
                        continue;
                    }
                    ShowHeld(running, game);
                    continue;
                }
                if (_update)
                {
                    if (running == 0) quiet.Rest();
                    if (running != 0 || !Online())
                    {
                        stall.Rest();
                        // Without Steam's figures that is all there is to see of it. The other downloads go on meanwhile.
                        // Steam answered before and doesn't now: the long silence below decides, or a slow network would do.
                        if (running != 0 && app is not { BytesToDownload: > 0 } && (app != null || !silence.Answered) && quiet.Stuck(DateTime.UtcNow, text, 0, SteamTraffic()))
                        {
                            ShowHeld(running, GameOf(running));
                            continue;
                        }
                    }
                    else if (stall.Stuck(DateTime.UtcNow, text, app?.BytesDownloaded ?? 0, SteamTraffic()))
                    {
                        DebugLogger.Log($"[Steam] {job.Title}: nothing of the update has moved for {Updates.SteamStall.GivenUp.TotalMinutes:0} minutes (flags {flags})");
                        throw new InvalidOperationException(L10n.Get("SteamDidntBeginTheUpdate"));
                    }
                }
                if (app is { BytesToDownload: > 0 })
                {
                    // Steam's own figures, when the remote service gives them.
                    DoneWaiting(job);
                    job.BytesTotal = (long)Math.Min(app.BytesToDownload, long.MaxValue);
                    job.BytesDone = (long)Math.Min(app.BytesDownloaded, app.BytesToDownload);
                    job.BytesPerSecond = app.BytesDownloadRate;
                    job.BytesKind = "steam download bytes";
                    job.WrittenBytes = app.BytesToStage > 0 ? (long)Math.Min(app.BytesStaged, long.MaxValue) : null;
                    job.Progress = Math.Min(0.99, (double)job.BytesDone / job.BytesTotal);
                    job.State = DownloadState.Downloading;
                    report();
                    continue;
                }

                if (totalHint == 0 && _update)
                {
                    var fields = SteamRemoteData.ManifestFields(text);
                    (totalHint, already) = Updates.SteamUpdate.Size(name => fields.TryGetValue(name, out var value) ? value : null);
                }
                if (totalHint == 0) totalHint = TotalFromContentLog(logPath, appId, startedAt);
                long written = Math.Max(0, SteamBytesWritten() - baseline);
                if (baseline == 0) { baseline = SteamBytesWritten(); written = 0; } // Steam wasn't up yet

                // Without Steam's figures: its log says when it begins. It doesn't for a download Steam was already at when
                // it was asked for again, so what Steam writes counts too once it has given figures.
                if (app == null && silence.Held(DateTime.UtcNow, running != 0, Online(), begun: totalHint > 0, written))
                {
                    ShowHeld(running, GameOf(running));
                    continue;
                }
                DoneWaiting(job);

                var now = DateTime.UtcNow;
                job.BytesPerSecond = Math.Max(0, (written - lastWritten) / Math.Max(0.5, (now - lastTime).TotalSeconds));
                lastWritten = written;
                lastTime = now;

                if (totalHint > 0)
                {
                    job.BytesTotal = totalHint;
                    job.BytesDone = Math.Min(already + written, totalHint);
                    // Everything Steam's processes wrote to disk (decompressed files, and its own small writes).
                    job.BytesKind = "steam disk writes";
                    job.WrittenBytes = null;
                    job.Progress = Math.Min(0.99, (double)job.BytesDone / totalHint);
                    job.State = DownloadState.Downloading;
                }
                else
                {
                    job.State = DownloadState.Starting;
                    job.Message = remote.Last is { InSteamsQueue: true, NumDownloading: 0 } ? L10n.Get("QueuedInSteam") : L10n.Get("WaitingForSteam");
                    if (!job.Automatic && DateTime.UtcNow - started > TimeSpan.FromMinutes(2) && Process.GetProcessesByName("steam").Length == 0)
                    {
                        started = DateTime.UtcNow;
                        StartSteamSilently(steam);
                    }
                }
                report();
            }
        }

        private static string StopMessage(int result, string manifest, string text)
        {
            if (result != SteamRemoteData.DiskFull) return $"Steam stopped the download (Steam error {result})";
            ulong needed = SteamRemoteData.BytesNeeded(text);
            long free = 0;
            try { free = new DriveInfo(Path.GetPathRoot(manifest)!).AvailableFreeSpace; } catch { }
            return DownloadFailures.DiskSpace(needed, free);
        }

        private static readonly Regex UpdateStarted = new(@"^\[(?<t>[\d\- :]+)\] AppID (?<id>\d+) update started : download \d+/(?<dl>\d+), store \d+/\d+, reuse \d+/\d+, delta \d+/\d+, stage \d+/(?<stage>\d+)", RegexOptions.Compiled);

        /// <summary>Bytes Steam will write for this update ("stage" size, else download size), from content_log.txt.</summary>
        private static long TotalFromContentLog(string logPath, string appId, DateTime since)
        {
            try
            {
                using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(Math.Max(0, fs.Length - 256 * 1024), SeekOrigin.Begin);
                using var reader = new StreamReader(fs);
                long total = 0;
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    var m = UpdateStarted.Match(line);
                    if (!m.Success || m.Groups["id"].Value != appId) continue;
                    if (DateTime.TryParse(m.Groups["t"].Value, out var t) && t < since.AddMinutes(-1)) continue;
                    long.TryParse(m.Groups["stage"].Value, out var stage);
                    long.TryParse(m.Groups["dl"].Value, out var dl);
                    total = stage > 0 ? stage : dl;
                }
                return total;
            }
            catch { return 0; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);

        /// <summary>Total bytes written by Steam's processes so far.</summary>
        private static long SteamBytesWritten() => SteamBytes(c => c.WriteBytes);

        /// <summary>Total bytes Steam's processes have read and written so far: checking files only reads.</summary>
        internal static long SteamTraffic() => SteamBytes(c => c.ReadBytes + c.WriteBytes);

        private static long SteamBytes(Func<IoCounters, ulong> of)
        {
            long total = 0;
            foreach (var p in Process.GetProcessesByName("steam"))
            {
                try { if (GetProcessIoCounters(p.Handle, out var c)) total += (long)of(c); }
                catch { }
                finally { p.Dispose(); }
            }
            return total;
        }

        public void Pause(DownloadJob job) { }
        public void Resume(DownloadJob job) { }

        public void Cancel(DownloadJob job)
        {
            string appId = job.Item.Id;
            if ((_remote ?? _maybe) is { } remote)
            {
                RemoveOurUntouchedStub(appId); // or Steam would still load it at its next start
                // Started in the running Steam: ask it to drop the game, unless a manifest already says it's installed.
                if (InstalledManifestExists(appId)) { DebugLogger.Log($"[SteamRemote] cancel: {appId} is already installed; leaving it"); return; }
                _ = Task.Run(async () =>
                {
                    var result = await SteamRemoteClient.UninstallAsync(remote.User, remote.Instance, appId);
                    if (result.Status == SteamRemoteStatus.Ok) { DebugLogger.Log($"[SteamRemote] cancel: Steam is removing {appId}"); return; }
                    DebugLogger.Log($"[SteamRemote] cancel: {result.Detail}; removing the manifest instead");
                    DeleteManifests(appId);
                });
                return;
            }
            DeleteManifests(appId);
        }

        /// <summary>Removing the manifest stops Steam from continuing the download after its next restart. Never an installed one.</summary>
        private static void DeleteManifests(string appId)
        {
            try
            {
                foreach (var dir in GameSources.SteamAppsFolders())
                {
                    var m = Path.Combine(dir, $"appmanifest_{appId}.acf");
                    if (File.Exists(m) && !SteamRemoteData.IsInstalled(File.ReadAllText(m))) File.Delete(m);
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] cancel cleanup failed: {ex.Message}"); }
        }

        // ── The remote route ──────────────────────────────────────────────

        /// <summary>
        /// Ask the running Steam to install the game. Returns the manifest to monitor once Steam has visibly taken the game
        /// on, or null to fall back (logged with the reason). After Steam accepted, it never falls back: it waits, then fails.
        /// While the job is waiting for a game, it goes on showing that until Steam accepts.
        /// </summary>
        private async Task<string?> TryRemoteAsync(DownloadJob job, Action report, string appId, bool waiting, CancellationToken ct)
        {
            string? user = SteamRemoteClient.Account;
            SteamRemoteResult<System.Collections.Generic.List<SteamClientSession>>? sessions = null;
            SteamSessionMatch? match = null;
            SteamRemoteResult<string>? install = null;
            string? atInstall = null;
            if (user != null)
            {
                if (!waiting)
                {
                    job.State = DownloadState.Starting;
                    job.Message = L10n.Get("AskingSteamToStartTheDownload");
                    report();
                }
                sessions = await SteamRemoteClient.SessionsAsync(user, ct);
                if (sessions.Value != null) match = SteamRemoteData.MatchThisPc(sessions.Value, Environment.MachineName);
                if (match?.InstanceId is ulong instance)
                {
                    // Renewing the sign-in can take a while: don't ask for what Steam took on meanwhile.
                    if (waiting && TakenMeanwhile(appId) is string taken) return taken;
                    RemoveOurUntouchedStub(appId);
                    atInstall = ReadManifest(appId).Text;
                    // Set before asking: a cancel that lands while the request is on its way still tells Steam to drop it.
                    _remote = (user, instance);
                    install = await SteamRemoteClient.InstallAsync(user, instance, appId, ct);
                }
            }
            var route = SteamRemoteData.Route(true, user != null, sessions?.Status, match, install?.Status);
            if (route != SteamRemoteFallback.None)
            {
                string detail = route switch
                {
                    SteamRemoteFallback.NoAccount => "no Steam account",
                    SteamRemoteFallback.NoMatchingPc => $"this PC is '{Environment.MachineName}', Steam sees [{string.Join(", ", match?.MachineNames.Select(n => $"'{n}'") ?? Array.Empty<string>())}]",
                    SteamRemoteFallback.InstallFailed or SteamRemoteFallback.NotSignedIn when install != null => install.Detail,
                    _ => sessions?.Detail ?? "",
                };
                if (install?.Status == SteamRemoteStatus.HttpError) _maybe = _remote;
                _remote = null;
                DebugLogger.Log($"[SteamRemote] {appId}: not using the running Steam ({route}: {detail}); using the manifest and a Steam restart");
                return null;
            }

            DebugLogger.Log($"[SteamRemote] {appId}: Steam accepted the download on this PC");
            job.Message = L10n.Get("WaitingForSteam");
            report();
            var progress = new RemoteProgress(_remote, appId);
            var waited = Stopwatch.StartNew();
            bool saidLonger = false;
            while (true)
            {
                var (path, text) = ReadManifest(appId);
                var app = await progress.PollAsync(ct);
                bool steamHasIt = SteamRemoteData.SteamHasIt(text, atInstall, appId, app);
                switch (SteamRemoteData.AfterInstall(waited.Elapsed, steamHasIt))
                {
                    case SteamRemoteWait.Monitor:
                        if (path != null)
                        {
                            DebugLogger.Log($"[SteamRemote] {appId}: Steam took it on after {waited.Elapsed.TotalSeconds:0} s ({path})");
                            return path;
                        }
                        job.Message = L10n.Get("QueuedInSteam"); // Steam knows it; its manifest follows
                        break;
                    case SteamRemoteWait.WaitLonger when !saidLonger:
                        saidLonger = true;
                        DebugLogger.Log($"[SteamRemote] {appId}: no sign of Steam taking it on after {SteamRemoteData.ManifestWait.TotalSeconds:0} s; waiting longer (no restart)");
                        break;
                    case SteamRemoteWait.Fail:
                        DebugLogger.Log($"[SteamRemote] {appId}: Steam never took it on; giving up");
                        throw new InvalidOperationException(L10n.Get("SteamAcceptedTheDownloadButDidnTStartIt"));
                }
                job.State = DownloadState.Starting;
                report();
                await Task.Delay(1500, ct);
            }
        }

        /// <summary>GetClientAppList for the job's game, at most every 5 s; failures are tolerated (null), and logged once.</summary>
        private sealed class RemoteProgress((string User, ulong Instance)? remote, string appId)
        {
            private DateTime _next = DateTime.MinValue;
            private bool _failedOnce;
            private int _failures;
            public SteamClientApp? Last { get; private set; }

            public async Task<SteamClientApp?> PollAsync(CancellationToken ct)
            {
                if (remote is not { } r || DateTime.UtcNow < _next) return Last;
                _next = DateTime.UtcNow.AddSeconds(5);
                var list = await SteamRemoteClient.AppListAsync(r.User, r.Instance, appId, ct);
                if (list.Value == null)
                {
                    if (!_failedOnce) DebugLogger.Log($"[SteamRemote] progress unavailable: {list.Detail}");
                    _failedOnce = true;
                    // Steam keeps refusing: ask only now and then (the local estimate carries on meanwhile).
                    if (++_failures >= 3) _next = DateTime.UtcNow.AddSeconds(60);
                    return Last = null;
                }
                _failures = 0;
                return Last = list.Value.Apps.FirstOrDefault(a => a.AppId.ToString() == appId);
            }
        }

        /// <summary>
        /// The game's manifest in any Steam library (the running Steam picks the library), or nulls. Steam's own comes
        /// before one Scarlett wrote, which may be in another library.
        /// </summary>
        internal static (string? Path, string? Text) ReadManifest(string appId)
        {
            (string? Path, string? Text) ours = (null, null);
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                try
                {
                    if (!File.Exists(path)) continue;
                    var text = File.ReadAllText(path);
                    if (!SteamRemoteData.IsUntouchedStub(text, appId)) return (path, text);
                    ours = (path, text);
                }
                catch (IOException) { return (path, null); }
            }
            return ours;
        }

        /// <summary>
        /// A manifest the old method wrote that the running Steam never loaded (Steam wasn't restarted): remove it so Steam
        /// creates its own. Only an exact untouched copy of ours is ever removed.
        /// </summary>
        internal static void RemoveOurUntouchedStub(string appId)
        {
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                try
                {
                    if (!File.Exists(path) || !SteamRemoteData.IsUntouchedStub(File.ReadAllText(path), appId)) continue;
                    File.Delete(path);
                    DebugLogger.Log($"[SteamRemote] {appId}: removed Scarlett's earlier manifest that Steam never loaded ({path})");
                }
                catch (IOException ex) { DebugLogger.Log($"[SteamRemote] {appId}: couldn't check {path}: {ex.Message}"); }
                catch (UnauthorizedAccessException ex) { DebugLogger.Log($"[SteamRemote] {appId}: couldn't check {path}: {ex.Message}"); }
            }
        }

        /// <summary>A manifest anywhere says the game is installed (the fully-installed state bit).</summary>
        private static bool InstalledManifestExists(string appId)
        {
            foreach (var dir in GameSources.SteamAppsFolders())
            {
                try
                {
                    var path = Path.Combine(dir, $"appmanifest_{appId}.acf");
                    if (File.Exists(path) && SteamRemoteData.IsInstalled(File.ReadAllText(path))) return true;
                }
                catch (IOException) { return true; } // unsure: treat as installed, so nothing is removed
            }
            return false;
        }

        internal static bool SteamRunning()
        {
            var steams = Process.GetProcessesByName("steam");
            foreach (var p in steams) p.Dispose();
            return steams.Length > 0;
        }

        /// <summary>The Steam library with the most free space.</summary>
        private static string PickLibrary()
        {
            var libs = GameSources.SteamAppsFolders();
            if (libs.Count == 0) throw new InvalidOperationException(L10n.Get("NoSteamLibraryFound"));
            return libs.OrderByDescending(d =>
            {
                try { return new DriveInfo(Path.GetPathRoot(d)!).AvailableFreeSpace; } catch { return 0L; }
            }).First();
        }

        /// <summary>The Steam game being played, ignoring a RunningAppID left behind when Steam isn't running.</summary>
        private static int GameInTheWay() => SteamWait.GameInTheWay(RunningAppId(), SteamRunning());

        /// <summary>The name Steam keeps for an app (HKCU\Software\Valve\Steam\Apps\&lt;id&gt;\Name), or null.</summary>
        private static string? SteamAppName(int appId)
        {
            try { return Registry.CurrentUser.OpenSubKey($@"Software\Valve\Steam\Apps\{appId}")?.GetValue("Name") as string is { Length: > 0 } name ? name : null; }
            catch { return null; }
        }

        /// <summary>The Steam game currently running (0 when none).</summary>
        internal static int RunningAppId() =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("RunningAppID") is int id ? id : 0;

        internal static string SteamExe(string steam) =>
            Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamExe") as string is string exe && File.Exists(exe.Replace('/', '\\'))
                ? exe.Replace('/', '\\')
                : Path.Combine(steam, "steam.exe");

        internal static async Task RestartSteamSilentlyAsync(string steam, CancellationToken ct)
        {
            var exe = SteamExe(steam);
            if (Process.GetProcessesByName("steam").Length > 0)
            {
                DebugLogger.Log("[Steam] shutting down Steam to pick up the new download");
                Process.Start(new ProcessStartInfo(exe, "-shutdown") { UseShellExecute = false, CreateNoWindow = true });
                for (int i = 0; i < 60 && Process.GetProcessesByName("steam").Length > 0; i++)
                    await Task.Delay(500); // not ended by a cancel: Steam is closing, and must come back
            }
            StartSteamSilently(steam);
            ct.ThrowIfCancellationRequested();
        }

        internal static void StartSteamSilently(string steam)
        {
            DebugLogger.Log("[Steam] starting Steam silently");
            Process.Start(new ProcessStartInfo(SteamExe(steam), "-silent") { UseShellExecute = false, WorkingDirectory = steam });
        }
    }
}
