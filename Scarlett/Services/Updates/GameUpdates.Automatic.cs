using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Updates
{
    /// <summary>
    /// Updates that start by themselves (Settings → Library → Update games automatically): on the charger, with nobody
    /// playing, over a connection that isn't paid by use. They go through the downloads like the player's own, so the power
    /// button lets them finish with the screen off as it does any download. A game starting, the charger pulled out or the
    /// connection changing sets them aside until it is quiet again. Steam's and Epic's only: Windows updates its own.
    /// On the Experimental channel only: on Stable there is no timer, and nothing here is offered.
    /// </summary>
    internal static partial class GameUpdates
    {
        /// <summary>How often it is looked at: slowly while nothing goes, quickly while an update has to give way in time.</summary>
        private static readonly TimeSpan Look = TimeSpan.FromMinutes(1), LookWhileUpdating = TimeSpan.FromSeconds(3);

        private static DispatcherQueueTimer? _automatic;
        private static DateTimeOffset _busyUntil = DateTimeOffset.UtcNow, _lookedAt = DateTimeOffset.UtcNow;
        /// <summary>Not again by itself before then: it is done, it failed, or the player stopped it.</summary>
        private static readonly Dictionary<string, DateTimeOffset> NotBefore = new();

        private static bool AutomaticOffered => ExperimentalFeatures.IsOn(ExperimentalFeature.AutomaticGameUpdates);

        /// <summary>At the start, and when the player changes the update channel: looks around on Experimental, and on Stable not at all.</summary>
        internal static void FollowChannel()
        {
            if (_ui == null || AutomaticOffered == (_automatic != null)) return;
            if (AutomaticOffered) StartAutomatic(_ui);
            else StopAutomatic();
        }

        /// <summary>
        /// What hasn't begun leaves the downloads, and Steam is asked to leave its download for later, as when a game starts:
        /// kept, it could start Steam or bring up its window for something nobody asked for. An Epic update that has begun
        /// would leave a game that can't start: it is an ordinary download from here on. One that was set aside stays paused
        /// until the player resumes it, as the charger may be out or the connection paid by use.
        /// </summary>
        private static void StopAutomatic()
        {
            _automatic!.Stop();
            _automatic = null;
            foreach (var job in AutomaticJobs)
            {
                if (job.Begun && job.CanPause) job.Automatic = job.SetAside = false;
                else Drop(job);
            }
        }

        private static void StartAutomatic(DispatcherQueue ui)
        {
            _busyUntil = _lookedAt = DateTimeOffset.UtcNow;
            _automatic = ui.CreateTimer();
            _automatic.Interval = Look;
            _automatic.Tick += (_, _) =>
            {
                try { LookAround(); }
                catch (Exception ex) { DebugLogger.Log($"[Updates] automatic: {ex.GetType().Name} {ex.Message}"); }
            };
            _automatic.Start();
        }

        private static List<DownloadJob> AutomaticJobs => DownloadManager.ActiveJobs.Where(j => j.Automatic).ToList();

        private static void LookAround()
        {
            try { LookOnce(); }
            finally { SetPace(); }
        }

        /// <summary>The next look is soon while an update goes, so it gives way in time.</summary>
        private static void SetPace()
        {
            // One that is paused or waits for its game has nothing to give way with.
            var interval = AutomaticJobs.Any(j => j.State is not (DownloadState.Paused or DownloadState.WaitingForGame)) ? LookWhileUpdating : Look;
            if (_automatic is not { } timer || timer.Interval == interval) return; // none: the channel is Stable now
            timer.Stop();
            timer.Interval = interval;
            timer.Start();
        }

        private static void LookOnce()
        {
            if (!AutomaticOffered) return;
            var now = DateTimeOffset.UtcNow;
            // A long gap between two looks: the device slept in between (or the clock was changed).
            bool woke = (now - _lookedAt).Duration() > Look * 3;
            _lookedAt = now;
            var going = AutomaticJobs;
            if (going.Count == 0 && !SettingsStore.Data.AutomaticGameUpdates && !SettingsStore.Data.GameAutoUpdate.ContainsValue(true)) return;

            bool playing = PowerService.ForegroundGame != null || SteamInstaller.GameLaunching?.Invoke() == true;
            if (woke || playing) _busyUntil = now;
            // What is cheap to know comes first: Windows is asked about the connection only when that decides it.
            bool may = !playing && PowerService.Source == PowerSource.Plugged
                && GameUpdateRules.MayUpdateByItself(playing, pluggedIn: true, Metered(), BatterySaver());
            if (going.Count > 0)
            {
                // The player has switched it off meanwhile: what hasn't begun goes, what has isn't set going again.
                foreach (var job in going.Where(j => !j.Begun && !UpdatesItself(j.Updates!)).ToList()) Drop(job);
                if (!may || PlayersDownloads()) GiveWay();
                else if (!SleepCoordinator.Active) GoOn();
            }
            if (may && now - _busyUntil >= GameUpdateRules.QuietFor && Free()) _ = BeginAsync();
        }

        /// <summary>
        /// Nothing else is in the downloads but what waits for its game to be closed. One the player left paused counts: they
        /// may want nothing downloaded just now.
        /// </summary>
        private static bool Free() => !SleepCoordinator.Active && !DownloadManager.ActiveJobs.Any(j => j.State != DownloadState.WaitingForGame || j.Held);

        private static bool _metered = true, _askingMetered;
        private static DateTimeOffset _meteredAt;

        /// <summary>
        /// The connection as last looked at, in the background. Not known, or only from before the last look (it isn't asked on
        /// battery, and the device may be on a phone's hotspot since), counts as paid by use.
        /// </summary>
        private static bool Metered()
        {
            var age = (DateTimeOffset.UtcNow - _meteredAt).Duration();
            if (!_askingMetered && age > TimeSpan.FromSeconds(10)) _ = AskAsync();
            return _metered || age > Look * 1.5;

            static async Task AskAsync()
            {
                _askingMetered = true;
                try { _metered = await Task.Run(Connection.Metered); }
                finally { (_askingMetered, _meteredAt) = (false, DateTimeOffset.UtcNow); }
            }
        }

        /// <summary>Something the player asked for downloads or waits its turn to.</summary>
        private static bool PlayersDownloads() => DownloadManager.ActiveJobs.Any(j => !j.Automatic
            && DownloadQueue.WorkState(j.Entry) is DownloadState.Queued or DownloadState.Starting or DownloadState.Downloading or DownloadState.Installing);

        private static bool _beginning;

        /// <summary>All of them at once: the queue takes them one after the other, and one notice says how they went.</summary>
        private static async Task BeginAsync()
        {
            if (_beginning) return;
            _beginning = true;
            try
            {
                var now = DateTimeOffset.UtcNow;
                bool Wanted(Game game) => UpdatesItself(game) && Job(game) == null && !(NotBefore.TryGetValue(game.Key, out var then) && now < then);
                var start = Startable().Where(Wanted).Select(game => (Game: game, Update: For(game)!)).ToList();
                if (start.Count == 0) return;
                // Steam isn't started for this: it could come up with a window nobody asked for. Its games wait until it runs.
                // The connection, and what Steam was told about each game, are looked at now: both may have changed since the last look.
                var (steam, metered, left, room) = await Task.Run(() => (SteamInstaller.SteamRunning(), Connection.Metered(),
                    start.Where(s => LeftToLaunch(s.Game)).Select(s => s.Game.Key).ToHashSet(),
                    start.Where(s => RoomFor(s.Game, s.Update)).Select(s => s.Game.Key).ToHashSet()));
                // Someone may have begun to play or to download something meanwhile: then the next look decides.
                if (metered || BatterySaver() || PowerService.ForegroundGame != null || SteamInstaller.GameLaunching?.Invoke() == true || PowerService.Source != PowerSource.Plugged || !Free()) return;
                foreach (var (game, _) in start)
                {
                    if (!Wanted(game) || IsOpen(game.Key) || game.Source == GameSource.Steam && !steam || left.Contains(game.Key)) continue;
                    if (!room.Contains(game.Key))
                    {
                        DebugLogger.Log($"[Updates] {game.Name} isn't updated by itself: too little free on the drive");
                        NotBefore[game.Key] = now + GameUpdateRules.CheckEvery;
                        continue;
                    }
                    DebugLogger.Log($"[Updates] {game.Name}: updating by itself");
                    DownloadManager.Update(game, ItemOf(game), together: true, automatic: true);
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Updates] automatic: {ex.GetType().Name} {ex.Message}"); }
            finally
            {
                _beginning = false;
                SetPace(); // LookAround has set it before these were in the downloads
            }
        }

        /// <summary>
        /// Someone plays, the charger is out, or the player wants something else downloaded: what waits its turn leaves the
        /// queue (it is found again later), what can be paused is paused, and Steam is asked to leave its download for later.
        /// What the player paused or held is left as it is.
        /// </summary>
        internal static void GiveWay()
        {
            foreach (var job in AutomaticJobs)
            {
                if (job.State == DownloadState.Paused)
                {
                    // Set going again, but still waiting its turn: not now after all.
                    if (job.InTurn) (job.InTurn, job.SetAside) = (false, true);
                    continue;
                }
                if (job.Held) continue;
                if (!job.Begun || !job.CanPause) { Drop(job); continue; }
                if (job.State is not (DownloadState.Downloading or DownloadState.Starting)) continue; // the store is finishing it
                DownloadManager.Pause(job);
                job.SetAside = job.State == DownloadState.Paused;
                if (job.SetAside) DebugLogger.Log($"[Updates] {job.Title}: paused for now");
            }
        }

        private static void Drop(DownloadJob job)
        {
            DebugLogger.Log($"[Updates] {job.Title}: left for later");
            job.LeftForLater = true;
            DownloadManager.Cancel(job);
        }

        /// <summary>What was set aside here goes on, one at a time. What the player paused stays paused.</summary>
        private static void GoOn()
        {
            foreach (var job in AutomaticJobs.Where(j => j.SetAside && UpdatesItself(j.Updates!)))
            {
                job.SetAside = false;
                DownloadManager.GoOnInTurn(job);
            }
        }

        /// <summary>
        /// An update is through (DownloadManager), the player's own too: whether it is done, failed or was stopped, the game
        /// isn't updated by itself for a day, so none can go round and round. Not one that was only left for later.
        /// </summary>
        internal static void Ended(DownloadJob job)
        {
            if (!job.LeftForLater && job.Updates is { } game) NotBefore[game.Key] = DateTimeOffset.UtcNow + GameUpdateRules.CheckEvery;
        }

        // ── Per game ────────────────────────────────────────────────────

        /// <summary>The games Scarlett can update by itself: Steam's, and Epic's installed through Scarlett. None on Stable.</summary>
        public static bool CanUpdateItself(Game game) => AutomaticOffered
            && (game.Source == GameSource.Steam || game.Source == GameSource.Epic && Legendary.IsInstalled);

        /// <summary>The game's own choice (≡ Options → Automatic updates); null: as the setting says.</summary>
        public static bool? OwnChoice(Game game) => SettingsStore.Data.GameAutoUpdate.TryGetValue(game.Key, out bool own) ? own : null;

        public static void Choose(Game game, bool? own)
        {
            if (own is { } choice) SettingsStore.Data.GameAutoUpdate[game.Key] = choice;
            else SettingsStore.Data.GameAutoUpdate.Remove(game.Key);
            SettingsStore.Save();
        }

        private static bool UpdatesItself(Game game) => CanUpdateItself(game)
            && GameUpdateRules.UpdatesItself(OwnChoice(game), SettingsStore.Data.AutomaticGameUpdates, Of(game) is { OnlyAtLaunch: true });

        /// <summary>
        /// Steam's manifest says now that the game is updated only when it is launched, and the player chose nothing else here.
        /// One that can't be read counts as such. Not for the UI thread.
        /// </summary>
        private static bool LeftToLaunch(Game game)
        {
            if (game.Source != GameSource.Steam || OwnChoice(game) != null) return false;
            try
            {
                if (SteamInstaller.ReadManifest(game.SourceId).Text is not { } text) return true;
                var fields = SteamRemoteData.ManifestFields(text);
                return SteamUpdate.OnlyAtLaunch(name => fields.GetValueOrDefault(name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }

        // ── Conditions ──────────────────────────────────────────────────

        private static bool BatterySaver()
        {
            try { return Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On; }
            catch { return false; }
        }

        /// <summary>Room for the download and the files it replaces. A drive that can't be read has none.</summary>
        private static bool RoomFor(Game game, GameUpdate update)
        {
            try
            {
                string? root = game.InstallDir is { Length: > 0 } dir ? Path.GetPathRoot(dir) : null;
                return root != null && new DriveInfo(root).AvailableFreeSpace >= GameUpdateRules.RoomNeeded(update.Bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        }
    }
}
