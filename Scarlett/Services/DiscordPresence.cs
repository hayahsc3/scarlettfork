using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// "Show what you play on Discord": while a library game runs that Discord doesn't recognise by itself, the Discord app
    /// on this device is told its name, so the player's profile shows it (docs/discord-integration.md, Rich Presence
    /// design). Off until the player says yes, once (DiscordPresenceQuestion) or in Settings → In game. Taken back when the
    /// game closes, is suspended by Quick Resume, or the setting goes off. Before a yes nothing is sent, connected to or
    /// fetched. The rules are <see cref="DiscordPresenceRules"/>'; events and the timer run on the UI thread, the looking
    /// and the sending on a worker, one look after another.
    /// </summary>
    internal static class DiscordPresence
    {
        /// <summary>
        /// Scarlett's own application at Discord: a public number, which every program that shows an activity sends, not a
        /// secret. Empty, the feature is hidden everywhere and does nothing.
        /// </summary>
        private const string RegisteredId = "1585281772780781650";

        /// <summary>Discord takes five changes in 20 seconds; one every four is the most this sends.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(4);
        /// <summary>
        /// A game is looked at once more this long after it was first seen, by when its launcher has given way to it. Nothing
        /// repeats after that (Rest while playing counts on it): another window coming to the front brings the next look,
        /// which also finds a Discord started since, or one that closed and is back.
        /// </summary>
        private static readonly TimeSpan Again = TimeSpan.FromSeconds(20);
        /// <summary>After this many looks a game's processes are settled, and only the connection is looked at.</summary>
        private const int Looks = 4;

        private static readonly SemaphoreSlim Turn = new(1, 1);
        private static readonly CancellationTokenSource Closing = new();
        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _timer;
        private static string? _followed; // UI thread: the game whose second look has been asked for
        private static int _asked; // the newest look asked for: an earlier one gives up its turn

        // Under Turn.
        private static DiscordPipe? _discord;
        private static DiscordPresenceRules.Playing? _sent;
        private static string? _lookedAt;
        private static int _looks;
        private static DiscordPresenceRules.Playing? _found;

        private static string ApplicationId
        {
            get
            {
#if DEBUG
                if (DevPreview.DiscordApplication is { } id) return id; // empty: nothing goes to Discord
#endif
                return RegisteredId;
            }
        }

        /// <summary>There is an application to speak for, or this is a preview of it.</summary>
#if DEBUG
        private static bool Exists => ApplicationId.Length > 0 || DevPreview.DiscordApplication != null;
#else
        private static bool Exists => ApplicationId.Length > 0;
#endif

        /// <summary>
        /// The feature can be offered: Scarlett has its application, the player is on the Experimental channel, and
        /// Discord is installed.
        /// </summary>
        public static bool Available
        {
            get
            {
#if DEBUG
                if (DevPreview.DiscordApplication != null) return true;
#endif
                return ApplicationId.Length > 0 && ExperimentalFeatures.IsOn(ExperimentalFeature.DiscordPresence) && DiscordClient.Installed;
            }
        }

        private static bool On => Available && SettingsStore.Data.DiscordShowsGame == true;

        /// <summary>
        /// A game has been running since Scarlett started, and the player hasn't been asked yet: the question means
        /// something now. UI thread.
        /// </summary>
        public static bool QuestionDue => SettingsStore.Data.DiscordShowsGame == null && (_played || Previewed) && Available;
        private static bool _played;
#if DEBUG
        private static bool Previewed => DevPreview.DiscordApplication is { Length: 0 };
#else
        private static bool Previewed => false;
#endif

        public static void Start(DispatcherQueue ui)
        {
            if (_timer != null || !Exists) return;
            _ui = ui;
            _timer = ui.CreateTimer();
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) => Look();
            PowerService.Changed += Soon;
            QuickResume.Changed += Soon;
            SettingsStore.Changed += Soon;
            ForegroundMonitor.Changed += Soon;
            Soon();
        }

        /// <summary>Scarlett is closing: the connection closes, which takes the activity off the profile.</summary>
        public static void Stop()
        {
            if (_timer == null) return;
            PowerService.Changed -= Soon;
            QuickResume.Changed -= Soon;
            SettingsStore.Changed -= Soon;
            ForegroundMonitor.Changed -= Soon;
            _timer.Stop();
            Closing.Cancel();
            _discord?.Dispose();
        }

        // Any thread: the timer is the UI thread's.
        private static void Soon() => _ui?.TryEnqueue(() =>
        {
            if (Closing.IsCancellationRequested) return;
            if (PowerService.ForegroundGame is { IsApp: false }) _played = true;
            if (!On)
            {
                Interlocked.Increment(ref _asked); // turned off: a look under way sends nothing any more
                if (_followed == null) return; // and there is nothing to take back
            }
            _timer!.Stop();
            _timer.Interval = Settle;
            _timer.Start();
        });

        private static void Look()
        {
            var game = On && PowerService.ForegroundGame is { IsApp: false } running ? running : null;
            if (game != null && game.Key != _followed)
            {
                _timer!.Interval = Again;
                _timer.Start();
            }
            _followed = game?.Key;
            int look = Interlocked.Increment(ref _asked);
            string? from = game == null ? null : From(game);
            _ = Task.Run(() => LookAsync(game, from, look));
        }

        /// <summary>Where the game comes from, as its profile line says it: the store, or the system and its emulator.</summary>
        private static string? From(Game game) => game.Source switch
        {
            GameSource.Emulated => EmuPlatforms.Get(game.Platform).Name,
            GameSource.Manual => null, // "Added by you" would say nothing to anyone else
            _ => game.SourceLabel,
        };

        private static async Task LookAsync(Game? game, string? from, int look)
        {
            try
            {
                await Turn.WaitAsync(Closing.Token).ConfigureAwait(false);
                try
                {
                    if (look != Volatile.Read(ref _asked)) return;
                    if (game == null) _lookedAt = null; // its next run is looked at afresh, with a start of its own
                    var playing = game == null ? null : await PlayingAsync(game, from).ConfigureAwait(false);
                    // The first look may have waited for the game list: what runs now may be something else.
                    if (look != Volatile.Read(ref _asked)) return;
                    await SendAsync(playing, look).ConfigureAwait(false);
                }
                finally { Turn.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DebugLogger.Log($"[Discord] what is being played couldn't be shown: {ex.Message}"); }
        }

        /// <summary>What Discord is told about this game; null when it isn't running or Discord names it itself.</summary>
        private static async Task<DiscordPresenceRules.Playing?> PlayingAsync(Game game, string? from)
        {
            if (_lookedAt != game.Key)
            {
                _lookedAt = game.Key;
                _looks = 0;
                _found = null;
            }
            if (_looks >= Looks && (_found == null || IsRunning(_found.Pid))) return _found;

            var pids = GameSession.OwnProcessIds(game);
            if (pids.Count == 0 || QuickResume.IsSuspended(game.Key))
            {
                _lookedAt = null; // not running after all, or no longer: nothing learned about it holds
                return null;
            }
            _looks++;
            string? detected = null;
            if (game.Source != GameSource.Emulated && await DiscordGameList.GetAsync(Closing.Token).ConfigureAwait(false) is { } list)
                detected = pids.Select(pid => list.Detected(ProgramOf(pid))).FirstOrDefault(name => name != null);
            if (!DiscordPresenceRules.Reports(true, suspended: false, game.Source == GameSource.Emulated, detected != null))
            {
                if (_looks == 1) DebugLogger.Log($"[Discord] {game.Name}: left to Discord, which knows it as {detected}");
                return _found = null;
            }
            // The game's window belongs to the game, not to a launcher left beside it.
            GetWindowThreadProcessId(GameSession.MainWindow(pids, includeHidden: true), out uint owner);
            int main = pids.Contains((int)owner) ? (int)owner : _found is { } before && pids.Contains(before.Pid) ? before.Pid : pids.Min();
            // The start stays what it was first said to be, so the time on the profile doesn't start over.
            long started = _found?.StartedUnix ?? (GameSession.StartedAt(game) is { } at ? new DateTimeOffset(at).ToUnixTimeSeconds() : 0);
            return _found = new(game.Name, from ?? "", main, started);
        }

        private static async Task SendAsync(DiscordPresenceRules.Playing? playing, int look)
        {
            if (_discord is { Open: false })
            {
                Close();
                DebugLogger.Log("[Discord] Discord has gone");
            }
            if (playing == null)
            {
                if (_discord == null)
                {
                    if (_sent != null) DebugLogger.Log("[Dev] Discord would be told that nothing is played");
                    _sent = null;
                    return;
                }
                await _discord.SetAsync(null, Environment.ProcessId).ConfigureAwait(false);
                Close(); // nothing to say until the next game
                DebugLogger.Log("[Discord] no longer showing a game");
                return;
            }
            if (playing == _sent) return;
#if DEBUG
            if (ApplicationId.Length == 0)
            {
                _sent = playing;
                DebugLogger.Log("[Dev] Discord would be told: " + Encoding.UTF8.GetString(DiscordPresenceRules.Command(playing, Environment.ProcessId, "preview")));
                return;
            }
#endif
            if (_discord == null)
            {
                if (!DiscordClient.Running) return;
                _discord = await DiscordPipe.ConnectAsync(ApplicationId, text => DebugLogger.Log("[Discord] " + text), Closing.Token).ConfigureAwait(false);
                if (_discord == null) return;
                if (look != Volatile.Read(ref _asked)) { Close(); return; } // connecting took its time, and something changed
            }
            if (await _discord.SetAsync(playing, Environment.ProcessId).ConfigureAwait(false))
            {
                _sent = playing;
                DebugLogger.Log($"[Discord] showing {playing.Name} (process {playing.Pid})");
            }
            else Close();
        }

        private static void Close()
        {
            _discord?.Dispose();
            _discord = null;
            _sent = null;
        }

        private static bool IsRunning(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return true;
            }
            catch (ArgumentException) { return false; }
        }

        /// <summary>The path of a process's program, readable for one that runs as administrator too; null when it can't be read.</summary>
        private static string? ProgramOf(int pid)
        {
            var process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
            if (process == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
            }
            finally { CloseHandle(process); }
        }

        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    }
}
