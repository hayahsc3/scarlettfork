using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// What <see cref="QuickResume"/> decides, apart from the Windows calls that find it out and carry it out, so the tests
    /// can check it: which processes are still the frozen game's, whether a freeze or a thaw counts, how much memory the
    /// next game needs and which game goes for it, and what the controller needs after a resume.
    /// </summary>
    internal static class QuickResumeRules
    {
        // ── Is it still the frozen game ─────────────────────────────

        /// <summary>
        /// The process with this ID is the one recorded, not a later one given the same ID.
        /// </summary>
        /// <param name="now">When the process with the ID started (UTC ticks), or 0 when it is gone or can't be read.</param>
        /// <param name="recorded">The start recorded for the game's process.</param>
        internal static bool SameProcess(long now, long recorded)
        {
            if (now == 0) return false;                 // gone (or not readable at all)
            if (recorded == 0) return true;             // recorded by an older build that couldn't read it
            return Math.Abs(now - recorded) < TimeSpan.TicksPerSecond; // same process, not a reused id
        }

        /// <summary>The game's processes that are still there, by ID. <paramref name="same"/>: this ID still has the process that started then.</summary>
        internal static IEnumerable<int> StillThere(SuspendedGame game, Func<int, long, bool> same) =>
            game.Pids.Where((pid, i) => same(pid, game.Starts.ElementAtOrDefault(i)));

        /// <summary>The processes all <paramref name="games"/> but <paramref name="exceptKey"/>'s hold frozen.</summary>
        internal static HashSet<int> Held(IEnumerable<SuspendedGame> games, string? exceptKey, Func<int, long, bool> same) =>
            games.Where(g => g.Key != exceptKey).SelectMany(g => StillThere(g, same)).ToHashSet();

        /// <summary>
        /// Takes the games that are gone off the list, and gives them. A game listed twice (older builds could add one
        /// twice) keeps its first entry; the second isn't among those gone.
        /// </summary>
        internal static List<SuspendedGame> TakeGone(List<SuspendedGame> games, Func<SuspendedGame, bool> alive)
        {
            var seen = new HashSet<string>();
            games.RemoveAll(g => !seen.Add(g.Key));
            var gone = new List<SuspendedGame>();
            games.RemoveAll(g =>
            {
                if (alive(g)) return false;
                gone.Add(g);
                return true;
            });
            return gone;
        }

        // ── Freezing and letting go ─────────────────────────────────

        /// <summary>
        /// The game counts as frozen: something of it is, and the process with its window is among that. Without that one the
        /// game would keep running unseen behind a Quick Resume entry. A game without a window (still starting, as the device
        /// goes to sleep) must be frozen whole: any process that was missed could be the game itself.
        /// </summary>
        /// <param name="windowPid">The process with the game's window, or 0 when it has none.</param>
        /// <param name="missed">Those Windows didn't let Scarlett freeze.</param>
        /// <param name="running">Whether one of them still runs: a launcher that has ended meanwhile leaves nothing running.</param>
        internal static bool FreezeHolds(uint windowPid, IReadOnlyCollection<int> frozen, IEnumerable<int> missed, Func<int, bool> running) =>
            frozen.Count > 0 && (windowPid != 0 ? frozen.Contains((int)windowPid) : !missed.Any(running));

        /// <summary>What came of letting one frozen process go.</summary>
        internal enum Thaw
        {
            /// <summary>It runs again.</summary>
            Running,
            /// <summary>It has ended, which is no failure.</summary>
            Gone,
            /// <summary>It is still there and still frozen.</summary>
            Stuck,
        }

        /// <summary>
        /// Lets the game's processes go with <paramref name="thaw"/> (by index in <see cref="SuspendedGame.Pids"/>). False
        /// when the one with its window (any of them, if that isn't known) is still there but couldn't be: the game then stays
        /// frozen as it was, and those that ran again already are frozen again with <paramref name="freeze"/>.
        /// </summary>
        /// <param name="inPart">Let go of all that can be, whatever is stuck: for a freeze that is undone and leaves no entry.</param>
        internal static bool LetGo(SuspendedGame game, Func<int, Thaw> thaw, Action<int> freeze, bool inPart = false)
        {
            // The window's process first: with it stuck, the others are better left frozen beside it.
            int window = game.WindowPid == 0 ? -1 : game.Pids.IndexOf(game.WindowPid);
            var running = new List<int>();
            bool stuck = false;
            foreach (int i in Enumerable.Range(0, game.Pids.Count).OrderBy(i => i != window))
            {
                var came = thaw(i);
                if (came == Thaw.Running) running.Add(i);
                if (came != Thaw.Stuck || (window >= 0 && i != window)) continue; // a helper that is stuck beside a game that runs
                stuck = true;
                if (inPart) continue;
                running.ForEach(freeze);
                return false;
            }
            return !stuck;
        }

        // ── Room for the next game ──────────────────────────────────

        /// <summary>Commit kept free for the next game (big games commit 8–10 GB).</summary>
        internal const long ReserveBytes = 10L << 30;

        /// <summary>
        /// Memory Windows can still promise (bytes): RAM + the page file at the size it can grow to, minus what
        /// everything holds. A Windows-managed page file grows on its own up to 3× RAM (and 1/8 of the drive),
        /// as long as there's free space on the drive, so its current size isn't the limit.
        /// </summary>
        /// <param name="limitNow">RAM + the page file at its size now.</param>
        /// <param name="free">What of that nothing holds.</param>
        /// <param name="growsOn">The drive of a page file Windows manages; null for one with a fixed size, or when the drive can't be read.</param>
        internal static long FreeCommit(long limitNow, long free, long ram, (long Size, long Free)? growsOn)
        {
            long used = limitNow - free;
            long limit = limitNow;
            if (growsOn is { } drive)
            {
                long pfNow = Math.Max(0, limitNow - ram);
                long pfMax = Math.Min(3 * ram, drive.Size / 8);
                pfMax = Math.Min(pfMax, pfNow + Math.Max(0, drive.Free - (2L << 30))); // keep 2 GB of disk free
                limit = ram + Math.Max(pfNow, pfMax);
            }
            return limit - used;
        }

        /// <summary>
        /// Closes suspended games, the oldest first and one at a time, until <see cref="ReserveBytes"/> is free. One that
        /// doesn't close stays, and the next is tried.
        /// </summary>
        /// <param name="freeCommit">Reads what is free now (<see cref="FreeCommit"/>).</param>
        /// <param name="close">Closes a game and waits for it to end; false when it didn't.</param>
        internal static async Task MakeRoomAsync(IEnumerable<SuspendedGame> suspended, Func<Task<long>> freeCommit, Func<SuspendedGame, Task<bool>> close, Action<string> log)
        {
            var oldestFirst = suspended.OrderBy(s => s.At).ToList();
            if (oldestFirst.Count == 0) return;
            long free = await freeCommit();
            log($"[QuickResume] before launch: {free / 1048576} MB can still be promised ({oldestFirst.Count} suspended)");
            foreach (var oldest in oldestFirst)
            {
                if (free >= ReserveBytes) break;
                log($"[QuickResume] only {free / 1048576} MB of memory left; closing {oldest.Name} ({oldest.CommitBytes / 1048576} MB)");
                if (await close(oldest)) free = await freeCommit();
            }
        }

        // ── The controller and other devices ────────────────────────

        private static readonly TimeSpan WakeDeviceWindow = TimeSpan.FromSeconds(3);

        /// <summary>
        /// A device change now belongs to the device going to sleep or waking: the built-in controller went away with it.
        /// Modern Standby can deliver device notifications on either side of display wake.
        /// </summary>
        /// <param name="sinceWake">Since the last wake, or null when there was none.</param>
        internal static bool Waking(bool displayOff, TimeSpan? sinceWake) => displayOff || sinceWake < WakeDeviceWindow;

        /// <summary>
        /// Notes for each frozen game that it missed a device change. True means the built-in controller needs to be
        /// reconnected for it, which a later change of another device doesn't take back.
        /// </summary>
        internal static void MarkMissed(Dictionary<string, bool> missed, IEnumerable<string> keys, bool reconnect)
        {
            foreach (var key in keys)
            {
                if (reconnect) missed[key] = true;
                else missed.TryAdd(key, false);
            }
        }

        /// <summary>What a resumed game needs to find its controller again.</summary>
        internal enum ControllerStep
        {
            Nothing,
            /// <summary>Switched off before the game was frozen for sleep: switch it on, now that the game runs.</summary>
            SwitchOn,
            /// <summary>Steam Input missed it going and coming back: see whether it needs a reconnect (<see cref="ControllerReturnRules"/>).</summary>
            Reconnect,
            /// <summary>Tell the game's windows that devices changed.</summary>
            TellWindows,
        }

        /// <param name="switchedOff">The controller was switched off before the game was frozen for sleep.</param>
        /// <param name="missed">The game missed a device change while it was frozen.</param>
        /// <param name="reconnect">That was the built-in controller (<see cref="MarkMissed"/>).</param>
        /// <param name="steamInput">
        /// The game runs through Steam. Only Steam Input needs the reconnect. Other games (Xbox, Epic…) find the controller
        /// through Windows on their own; their windows are only told again that devices changed.
        /// </param>
        /// <param name="stillThere">The game has a window, or a process of it still runs. Asked only where it decides.</param>
        internal static ControllerStep AfterResume(bool switchedOff, bool missed, bool reconnect, bool steamInput, Func<bool> stillThere)
        {
            if (switchedOff && stillThere()) return ControllerStep.SwitchOn;
            if (reconnect && steamInput && stillThere()) return ControllerStep.Reconnect;
            return missed ? ControllerStep.TellWindows : ControllerStep.Nothing;
        }

        /// <summary>
        /// How long a resumed game runs, from answering again, before the built-in controller is reconnected for it: time to
        /// handle the device changes it missed while frozen.
        /// </summary>
        private static readonly TimeSpan ReconnectSettle = TimeSpan.FromSeconds(2);

        /// <summary>How much longer the game needs to settle; zero or less when it has.</summary>
        /// <param name="sinceThaw">Since it was let go.</param>
        /// <param name="answeredAfterMs">How long after that it answered, or null when it didn't.</param>
        internal static TimeSpan SettleLeft(TimeSpan sinceThaw, long? answeredAfterMs) =>
            ReconnectSettle - (sinceThaw - TimeSpan.FromMilliseconds(answeredAfterMs ?? 0));

        /// <summary>
        /// How often the controller is reconnected for a resumed Steam game at most: once, and once more only when Steam
        /// clearly gave it to another app. Every reconnect shows as the controller connecting again.
        /// </summary>
        private const int ReconnectAttempts = 2;

        /// <param name="attempt">The reconnects so far, this one included.</param>
        internal static bool ReconnectAgain(SteamActivation.Outcome outcome, int attempt) =>
            outcome == SteamActivation.Outcome.OtherApp && attempt < ReconnectAttempts;
    }
}
