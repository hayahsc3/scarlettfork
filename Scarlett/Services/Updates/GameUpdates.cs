using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Updates
{
    /// <summary>
    /// The updates the stores have for installed games. Steam's come out of the manifests the library reads anyway; Epic is
    /// asked once a day on the charger, or when the player opens the list or asks; Xbox's are read from Windows' queue.
    /// Nothing is looked for while a game runs. Everything here is for the UI thread, which <see cref="Changed"/> is raised on.
    /// </summary>
    internal static partial class GameUpdates
    {
        /// <summary>How long a check by itself waits after one that didn't get through (no connection, signed out).</summary>
        private static readonly TimeSpan TryAgainAfter = TimeSpan.FromHours(4);

        private static DispatcherQueue? _ui;
        private static Dictionary<string, GameUpdate> _all = new();
        private static Dictionary<string, GameUpdate> _xbox = new();
        private static DateTimeOffset _failedAt, _xboxReadAt;
        private static int _turn;
        private static bool _ticking;
        /// <summary>Games the player chose to play without their update: once each.</summary>
        private static readonly HashSet<string> Anyway = new();

        public static event Action? Changed;

        /// <summary>The stores are being asked.</summary>
        public static bool Checking { get; private set; }

        /// <summary>Epic couldn't be asked the last time (signed out, or no connection).</summary>
        public static bool EpicNotChecked { get; private set; }

        /// <summary>When the stores were last asked; null for never.</summary>
        public static long? CheckedAt => SettingsStore.Data.GameUpdatesCheckedAt is > 0 and var at ? at : null;

        public static void Init(DispatcherQueue ui)
        {
            _ui = ui;
            LibraryService.ScanFinished += () => _ = RefreshAsync();
            FollowChannel();
#if DEBUG
            if (Pretending) ui.TryEnqueue(() => _ = RefreshAsync()); // a frozen Home is never scanned
#endif
        }

        /// <summary>
        /// The game doesn't start until it is updated: its page offers that, rather than a start that would be refused. Not
        /// while the update is paused half-way: Play asks to continue it then.
        /// </summary>
        public static bool NeedsUpdate(Game game) => For(game) is { Needed: true } && WhenPlayed(game) != PlayAnswer.AskToContinue;

        /// <summary>What Play does with the game as its update stands.</summary>
        /// <param name="refused">Its store has just refused to start it without the update.</param>
        public static PlayAnswer WhenPlayed(Game game, bool refused = false)
        {
            var job = Job(game);
            return GameUpdateRules.WhenPlayed(job?.Entry, job is { Begun: true }, refused || For(game) is { Phase: GameUpdatePhase.Interrupted });
        }

        /// <summary>The game's update; null when it has none, or the player skipped it.</summary>
        public static GameUpdate? For(Game game) => Of(game) is { } update && !Skipped(update) ? update : null;

        /// <summary>The game's update, skipped or not.</summary>
        public static GameUpdate? Of(Game game) => _all.GetValueOrDefault(game.Key);

        private static bool Skipped(GameUpdate update) =>
            GameUpdateRules.Skipped(update, SettingsStore.Data.UpdatesSkipped.GetValueOrDefault(update.Key));

        /// <summary>The games and apps with an update, by name.</summary>
        public static List<(Game Game, GameUpdate Update)> Listed()
        {
            var listed = new List<(Game, GameUpdate)>();
            if (_all.Count == 0) return listed;
            foreach (var game in LibraryService.Games.Concat(LibraryService.Apps))
                if (!LibraryService.IsHidden(game) && For(game) is { } update) listed.Add((game, update));
            listed.Sort((a, b) => string.Compare(a.Item1.Name, b.Item1.Name, StringComparison.CurrentCultureIgnoreCase));
            return listed;
        }

        /// <summary>The game runs, or is suspended in Quick Resume.</summary>
        public static bool IsOpen(string key) => PowerService.ForegroundGame?.Key == key || QuickResume.IsSuspended(key);

        // ── Finding them ────────────────────────────────────────────────

        /// <summary>Puts the list together again from what is known on this PC: no store is asked. After every library scan.</summary>
        public static async Task RefreshAsync()
        {
            int turn = Interlocked.Increment(ref _turn);
            var found = SettingsStore.Data.EpicUpdatesFound;
            var xbox = _xbox;
            var all = await Task.Run(() =>
            {
#if DEBUG
                if (Pretending) return Pretended();
#endif
                var updates = new Dictionary<string, GameUpdate>(GameSources.SteamUpdates);
                if (Legendary.IsInstalled)
                    foreach (var update in GameUpdateRules.Epic(EpicUpdateCheck.InstalledVersions(Legendary.ReadInstalledJson()), found, Legendary.HalfDone))
                        updates[update.Key] = update;
                foreach (var (key, update) in xbox) updates[key] = update;
                return updates;
            });
            OnUi(() =>
            {
                if (turn != _turn || all.Count == _all.Count && all.All(u => _all.GetValueOrDefault(u.Key) == u.Value)) return;
                _all = all;
                Changed?.Invoke();
            });
        }

        /// <summary>A check by itself may start: the last one is a day old, and none failed a short while ago.</summary>
        private static bool Due() => GameUpdateRules.CheckDue(CheckedAt ?? 0, DateTimeOffset.UtcNow)
            && (DateTimeOffset.UtcNow - _failedAt).Duration() > TryAgainAfter;

        /// <summary>
        /// The player opened the list: looked at anew when it is a day old, on battery too. Else only Windows' queue is read, so
        /// an update Windows has finished meanwhile doesn't stay listed; not again within a minute, as the list is built often.
        /// </summary>
        public static void CheckIfDue()
        {
            if (Checking || PowerService.ForegroundGame != null) return;
            if (Due()) _ui?.TryEnqueue(() => _ = CheckAsync(byPlayer: false));
            else if ((DateTimeOffset.UtcNow - _xboxReadAt).Duration() > TimeSpan.FromMinutes(1)) _ui?.TryEnqueue(() => _ = ReadXboxAsync(ask: false));
        }

        /// <summary>
        /// The look taken when Scarlett comes to the front and every hour (ShellPage): Epic once a day, all of it only on the
        /// charger and with no game running. Windows' queue is read each time, as Windows fills it on its own.
        /// </summary>
        public static async Task TickAsync()
        {
            if (_ticking) return;
            _ticking = true;
            try { await Task.Delay(TimeSpan.FromSeconds(30)); } // not while Scarlett comes up or a game was just left
            finally { _ticking = false; }
            if (PowerService.ForegroundGame != null || PowerService.Source != PowerSource.Plugged) return;
            if (Due()) await CheckAsync(byPlayer: false);
            else await ReadXboxAsync(ask: false);
        }

        /// <summary>
        /// Asks Epic, and Windows too when the player pressed Check now. False when nothing was done, as a game is running.
        /// </summary>
        public static async Task<bool> CheckAsync(bool byPlayer)
        {
            if (Checking) return true;
            if (PowerService.ForegroundGame != null) return false;
#if DEBUG
            if (Pretending)
            {
                SettingsStore.Data.GameUpdatesCheckedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                await RefreshAsync();
                return true;
            }
#endif
            Checking = true;
            Changed?.Invoke();
            bool ok = true;
            try
            {
                if (Legendary.IsInstalled && await Task.Run(() => EpicUpdateCheck.InstalledVersions(Legendary.ReadInstalledJson()).Count > 0))
                {
                    // Not beside a download of Epic's, which works with the same lists; a later check asks.
                    bool busy = DownloadManager.ActiveJobs.Any(j => j.Source == GameSource.Epic);
                    var found = busy ? null : await Legendary.CheckUpdatesAsync();
                    if (found != null) SettingsStore.Data.EpicUpdatesFound = found;
                    ok = found != null;
                    EpicNotChecked = !ok && !busy;
                }
                else EpicNotChecked = false;
                await ReadXboxAsync(ask: byPlayer);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Updates] check failed: {ex.GetType().Name} {ex.Message}");
                ok = false;
            }
            finally { Checking = false; }
            if (ok) SettingsStore.Data.GameUpdatesCheckedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            else _failedAt = DateTimeOffset.UtcNow;
            SettingsStore.Save();
            await RefreshAsync();
            OnUi(() => Changed?.Invoke()); // the check ended, whatever it found
            return true;
        }

        private static async Task ReadXboxAsync(bool ask)
        {
            _xboxReadAt = DateTimeOffset.UtcNow;
            var games = LibraryService.Games.Concat(LibraryService.Apps).Where(g => g.Source == GameSource.Xbox).ToList();
            if (games.Count == 0) return;
            if (ask) await XboxUpdates.AskAsync(games.Where(g => !IsOpen(g.Key)).ToList());
            _xbox = await Task.Run(() => XboxUpdates.Queue(games));
            await RefreshAsync();
        }

        /// <summary>An update is through (or was given up): Windows' queue and the installed versions are read again.</summary>
        public static async Task AfterUpdateAsync(DownloadJob job)
        {
            if (job is { State: DownloadState.Done, Updates: { } game })
            {
                // Legendary leaves its record of an unfinished download when it found nothing left to fetch: it is through.
                if (game.Source == GameSource.Epic)
                {
                    Legendary.ForgetHalfDone(game.SourceId);
                    // Nor does it write down the new version then: what the last check found is done with all the same.
                    if (SettingsStore.Data.EpicUpdatesFound.Remove(game.SourceId)) SettingsStore.Save();
                }
                _all = new(_all); // the game can be played at once, before the library has been looked through
                _all.Remove(game.Key);
                _xbox = new(_xbox);
                _xbox.Remove(game.Key);
                Changed?.Invoke();
            }
            if (job.Source == GameSource.Xbox) await ReadXboxAsync(ask: false);
            await LibraryService.ForceRefreshAsync();
        }

        /// <summary>Epic's downloader refused to start the game because it is out of date: that is an update, whatever the last check said.</summary>
        public static void EpicRefused(Game game)
        {
            var version = EpicUpdateCheck.InstalledVersions(Legendary.ReadInstalledJson()).GetValueOrDefault(game.SourceId);
            if (SettingsStore.Data.EpicUpdatesFound.GetValueOrDefault(game.SourceId) is { } known && known.Installed == version) return;
            // A new dictionary: the list may be put together from the old one on another thread.
            SettingsStore.Data.EpicUpdatesFound = new(SettingsStore.Data.EpicUpdatesFound) { [game.SourceId] = new() { Installed = version } };
            SettingsStore.Save();
            _ = RefreshAsync();
        }

        // ── Installing, skipping ────────────────────────────────────────

        /// <summary>The game's update in the downloads, waiting or going; null for none.</summary>
        public static DownloadJob? Job(Game game) => DownloadManager.Jobs.LastOrDefault(j => j.Active && j.Updates?.Key == game.Key);

        /// <summary>The update is at the game's files, so the game can't be started.</summary>
        public static bool Installing(Game game) => Job(game) is { Begun: true };

        /// <summary>Updates the game through the downloads. One that is open waits there until it is closed.</summary>
        public static DownloadJob Start(Game game, bool together = false)
        {
            if (Job(game) is { } going) return going;
            Unskip(game);
            return DownloadManager.Update(game, ItemOf(game), together);
        }

        private static StoreItem ItemOf(Game game) => new() { Id = game.SourceId, Title = game.Name, Source = game.Source };

        /// <summary>The updates Update all would start now.</summary>
        public static List<Game> Startable()
        {
            var listed = Listed();
            var start = GameUpdateRules.ForUpdateAll(listed.Select(l => l.Update), IsOpen).Select(u => u.Key).ToHashSet();
            return listed.Where(l => start.Contains(l.Game.Key) && Job(l.Game) == null).Select(l => l.Game).ToList();
        }

        /// <summary>Not this version: it is out of the list until a newer one comes. Its store may still install it.</summary>
        public static void Skip(Game game)
        {
            if (Of(game) is not { } update) return;
            SettingsStore.Data.UpdatesSkipped[game.Key] = new() { Installed = update.Installed, Available = update.Available };
            SettingsStore.Save();
            Changed?.Invoke();
        }

        private static void Unskip(Game game)
        {
            if (!SettingsStore.Data.UpdatesSkipped.Remove(game.Key)) return;
            SettingsStore.Save();
            Changed?.Invoke();
        }

        /// <summary>The next start of this Epic game is without its update.</summary>
        public static void PlayAnyway(Game game) => Anyway.Add(game.Key);

        /// <summary>Whether Epic's downloader is told to start the game as it is: the player said so just now, or skipped the update.</summary>
        internal static bool TakePlayAnyway(Game game) => Anyway.Remove(game.Key) | (Of(game) is { } update && Skipped(update));

        private static void OnUi(Action action) => _ui?.TryEnqueue(() =>
        {
            try { action(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] game updates: {ex}"); }
        });
    }
}
