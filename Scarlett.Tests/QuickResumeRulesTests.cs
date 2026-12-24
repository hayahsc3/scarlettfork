using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using static Scarlett.Services.QuickResumeRules;

namespace Scarlett.Tests
{
    /// <summary>
    /// What Quick Resume decides about frozen games. A mistake here loses a game's progress, or leaves it running unseen or
    /// frozen for good.
    /// </summary>
    public class QuickResumeRulesTests
    {
        private const long GB = 1L << 30;
        private const long Second = 10_000_000; // in ticks

        private static SuspendedGame Game(string key, params int[] pids) =>
            new() { Key = key, Name = key, Pids = pids.ToList(), Starts = pids.Select(p => p * Second).ToList() };

        // ── Is it still the frozen game ─────────────────────────────

        [Theory]
        [InlineData(100 * Second, 100 * Second, true)]
        [InlineData(100 * Second + Second - 1, 100 * Second, true)]   // read a little differently
        [InlineData(100 * Second - Second + 1, 100 * Second, true)]
        [InlineData(101 * Second, 100 * Second, false)]               // another process that was given the same ID
        [InlineData(99 * Second, 100 * Second, false)]
        [InlineData(0L, 100 * Second, false)]                         // gone
        [InlineData(0L, 0L, false)]
        [InlineData(100 * Second, 0L, true)]                          // saved by an older build, without a start time
        public void AProcessIsTheGamesOnlyWhenItStartedWhenTheGamesDid(long now, long recorded, bool same) =>
            Assert.Equal(same, SameProcess(now, recorded));

        [Fact]
        public void EachProcessIsComparedWithItsOwnStart()
        {
            var game = Game("a", 5, 6, 7);
            game.Starts.RemoveAt(2); // an older build could save fewer
            var asked = new List<(int, long)>();
            var there = StillThere(game, (pid, start) => { asked.Add((pid, start)); return pid != 6; }).ToList();
            Assert.Equal(new[] { 5, 7 }, there);
            Assert.Equal(new[] { (5, 5 * Second), (6, 6 * Second), (7, 0L) }, asked);
        }

        [Fact]
        public void OtherGamesProcessesAreHeldButNotTheGamesOwnOrEndedOnes()
        {
            // Two games on one emulator run as the same program: freezing or closing one must not touch the other's.
            var games = new[] { Game("a", 1, 2), Game("b", 3, 4), Game("c", 5) };
            Assert.Equal(new[] { 1, 2, 5 }, Held(games, "b", (_, _) => true).Order());
            Assert.Equal(new[] { 1, 3, 4, 5 }, Held(games, null, (pid, _) => pid != 2).Order());
        }

        [Fact]
        public void OnlyGamesThatAreGoneLeaveTheList()
        {
            var twice = Game("a", 9);
            var games = new List<SuspendedGame> { Game("a", 1), Game("b", 2), twice, Game("c", 3) };
            var gone = TakeGone(games, g => g.Key != "b");
            Assert.Equal(new[] { "a", "c" }, games.Select(g => g.Key));
            Assert.Equal(1, games[0].Pids[0]); // the first entry of a game listed twice stays
            // The second one hasn't ended: telling plugins that its game has would be wrong.
            Assert.Equal("b", Assert.Single(gone).Key);
        }

        // ── Freezing and letting go ─────────────────────────────────

        [Theory]
        [InlineData(7u, new[] { 5, 7 }, true)]
        [InlineData(7u, new[] { 5, 6 }, false)]  // the one with the window still runs: the game plays on unseen
        [InlineData(0u, new[] { 5 }, true)]      // no window yet
        [InlineData(0u, new int[0], false)]
        [InlineData(7u, new int[0], false)]
        public void AGameIsFrozenOnlyWithTheProcessThatHasItsWindow(uint window, int[] frozen, bool holds) =>
            Assert.Equal(holds, FreezeHolds(window, frozen, Array.Empty<int>(), _ => true));

        [Theory]
        // What was frozen, what Windows refused, and which of that still runs.
        [InlineData(0u, new[] { 5 }, new[] { 6 }, new[] { 6 }, false)]        // no window yet: 6 could be the game, playing on unseen
        [InlineData(0u, new[] { 5 }, new[] { 6, 7 }, new[] { 7 }, false)]
        [InlineData(0u, new[] { 5 }, new[] { 6 }, new int[0], true)]          // a launcher that has ended is no game left running
        [InlineData(5u, new[] { 5 }, new[] { 6 }, new[] { 6 }, true)]         // the game is frozen, only a helper runs on
        public void WithoutAWindowNothingOfTheGameMayRunOn(uint window, int[] frozen, int[] missed, int[] running, bool holds) =>
            Assert.Equal(holds, FreezeHolds(window, frozen, missed, running.Contains));

        [Theory]
        // Processes 1, 2, 3; which has the window (0: not known); what comes of each; whether the game was let go; the order tried;
        // which are frozen again.
        [InlineData(2, "RRR", true, "2 1 3", "")]
        [InlineData(2, "RSR", false, "2", "")]       // the window's process is stuck: the others stay frozen beside it
        [InlineData(2, "SRS", true, "2 1 3", "")]    // only helpers are stuck
        [InlineData(2, "RGR", true, "2 1 3", "")]    // it ended meanwhile
        [InlineData(0, "RRR", true, "1 2 3", "")]
        [InlineData(0, "RSR", false, "1 2", "1")]    // 2 could be the game: off the list, it would stay frozen for good
        [InlineData(0, "RRS", false, "1 2 3", "1 2")]
        [InlineData(0, "SSS", false, "1", "")]
        [InlineData(0, "GSG", false, "1 2", "")]     // one that has ended wasn't let go
        [InlineData(0, "GRG", true, "1 2 3", "")]    // a launcher and a helper that have ended are no failure
        [InlineData(0, "GGG", true, "1 2 3", "")]
        public void AGameIsLetGoAsAWholeOrStaysFrozen(int window, string outcomes, bool letGo, string order, string again) =>
            Assert.Equal((letGo, order, again), LetGoOf(window, outcomes, inPart: false));

        [Theory]
        [InlineData(2, "RSR", "2 1 3")]
        [InlineData(0, "RSR", "1 2 3")]
        public void AFreezeThatIsUndoneLetsGoOfAllThatCanBe(int window, string outcomes, string order) =>
            // There is no entry for it: what isn't let go now stays frozen for good.
            Assert.Equal((false, order, ""), LetGoOf(window, outcomes, inPart: true));

        private static (bool LetGo, string Order, string Again) LetGoOf(int window, string outcomes, bool inPart)
        {
            var game = Game("a", 1, 2, 3);
            game.WindowPid = window;
            var tried = new List<int>();
            var again = new List<int>();
            bool letGo = LetGo(game, i =>
            {
                tried.Add(game.Pids[i]);
                return outcomes[i] switch { 'R' => Thaw.Running, 'G' => Thaw.Gone, _ => Thaw.Stuck };
            }, i => again.Add(game.Pids[i]), inPart);
            return (letGo, string.Join(" ", tried), string.Join(" ", again));
        }

        // ── Room for the next game ──────────────────────────────────

        [Theory]
        // RAM, page file now, held by everything; the drive's size and free space (0: the page file can't grow); what is left, in GB.
        [InlineData(24, 8, 20, 0, 0, 12)]
        [InlineData(24, 8, 20, 1000, 500, 76)]   // three times the RAM: 24 + 72 - 20
        [InlineData(24, 8, 20, 400, 300, 54)]    // an eighth of the drive: 24 + 50 - 20
        [InlineData(24, 8, 20, 1000, 12, 22)]    // the drive is nearly full, and 2 GB of it stay free: 24 + 8 + 10 - 20
        [InlineData(24, 8, 20, 1000, 1, 12)]     // full: the page file stays as it is
        [InlineData(24, 40, 20, 160, 100, 44)]   // already larger than an eighth of the drive
        [InlineData(24, 0, 30, 0, 0, -6)]
        public void ThePageFileCountsAtTheSizeItCanGrowTo(int ram, int pageFile, int used, int drive, int driveFree, int left)
        {
            long limit = (ram + pageFile) * GB;
            Assert.Equal(left * GB, FreeCommit(limit, limit - used * GB, ram * GB, drive == 0 ? null : (drive * GB, driveFree * GB)));
        }

        /// <summary>Starts a game with <paramref name="free"/> GB left; each frozen game holds 4 GB. Gives what was closed.</summary>
        private static async Task<string> MakeRoom(int free, string wontClose = "")
        {
            var day = new DateTime(2026, 12, 24);
            var games = new[] { ("newest", 3), ("oldest", 1), ("middle", 2) }
                .Select(g => new SuspendedGame { Key = g.Item1, Name = g.Item1, At = day.AddHours(g.Item2), CommitBytes = 4 * GB });
            var tried = new List<string>();
            await MakeRoomAsync(games, () => Task.FromResult(free * GB), game =>
            {
                tried.Add(game.Name);
                if (game.Name == wontClose) return Task.FromResult(false);
                free += 4;
                return Task.FromResult(true);
            }, _ => { });
            return string.Join(" ", tried);
        }

        [Fact]
        public async Task NoGameIsClosedWhileTheNextOneHasRoom()
        {
            Assert.Equal("", await MakeRoom(free: 10));
            Assert.Equal("", await MakeRoom(free: 50));
        }

        [Fact]
        public async Task TheOldestGamesAreClosedUntilTheNextOneHasRoomAndNoMore()
        {
            Assert.Equal("oldest", await MakeRoom(free: 9));
            Assert.Equal("oldest middle", await MakeRoom(free: 2));
            Assert.Equal("oldest middle newest", await MakeRoom(free: -20));
        }

        [Fact]
        public async Task AGameThatDoesNotCloseIsLeftAndTheNextOldestIsTried() =>
            Assert.Equal("oldest middle", await MakeRoom(free: 9, wontClose: "oldest"));

        [Fact]
        public async Task WithNoFrozenGameTheMemoryIsNotEvenRead() =>
            await MakeRoomAsync(Array.Empty<SuspendedGame>(), () => throw new InvalidOperationException("read"), _ => throw new InvalidOperationException("closed"),
                _ => throw new InvalidOperationException("logged"));

        [Fact]
        public async Task TheLogSaysWhatWasClosedAndWhy()
        {
            var log = new List<string>();
            var game = new SuspendedGame { Name = "Forza", CommitBytes = 9 * GB };
            await MakeRoomAsync(new[] { game }, () => Task.FromResult(3 * GB), _ => Task.FromResult(true), log.Add);
            Assert.Equal(new[]
            {
                "[QuickResume] before launch: 3072 MB can still be promised (1 suspended)",
                "[QuickResume] only 3072 MB of memory left; closing Forza (9216 MB)",
            }, log);
        }

        // ── The controller and other devices ────────────────────────

        [Theory]
        [InlineData(true, null, true)]
        [InlineData(true, 60_000, true)]
        [InlineData(false, 2999, true)]
        [InlineData(false, 3000, false)]
        [InlineData(false, null, false)]         // it hasn't slept yet
        public void ADeviceChangeAroundASleepIsTheBuiltInController(bool displayOff, int? sinceWakeMs, bool waking) =>
            Assert.Equal(waking, Waking(displayOff, sinceWakeMs is int ms ? TimeSpan.FromMilliseconds(ms) : null));

        [Fact]
        public void AnotherDevicesChangeDoesNotTakeBackThatTheControllerWasMissed()
        {
            var missed = new Dictionary<string, bool>();
            MarkMissed(missed, new[] { "a", "b" }, reconnect: false);
            Assert.Equal(new Dictionary<string, bool> { ["a"] = false, ["b"] = false }, missed);
            MarkMissed(missed, new[] { "a" }, reconnect: true);
            MarkMissed(missed, new[] { "a", "b" }, reconnect: false);
            Assert.Equal(new Dictionary<string, bool> { ["a"] = true, ["b"] = false }, missed);
        }

        [Theory]
        // switched off for sleep, missed a change, it was the controller, a Steam game, still there
        [InlineData(true, true, true, true, true, ControllerStep.SwitchOn)]      // never a reconnect on top
        [InlineData(true, false, false, false, true, ControllerStep.SwitchOn)]
        [InlineData(false, true, true, true, true, ControllerStep.Reconnect)]
        [InlineData(false, true, true, false, true, ControllerStep.TellWindows)] // Xbox, Epic: Windows tells them
        [InlineData(false, true, false, true, true, ControllerStep.TellWindows)] // a headset, not the controller
        [InlineData(false, false, false, true, true, ControllerStep.Nothing)]
        [InlineData(true, true, true, true, false, ControllerStep.TellWindows)]  // the game ended as it woke
        [InlineData(true, false, false, true, false, ControllerStep.Nothing)]
        public void AResumedGameGetsWhatItsControllerNeeds(bool switchedOff, bool missed, bool reconnect, bool steam, bool there, object step) =>
            Assert.Equal((ControllerStep)step, AfterResume(switchedOff, missed, reconnect, steam, () => there));

        [Fact]
        public void WhetherTheGameIsStillThereIsOnlyAskedWhereItDecides()
        {
            // Asking looks at each of its processes, and logs those that have ended.
            Assert.Equal(ControllerStep.TellWindows, AfterResume(false, true, true, steamInput: false, () => throw new InvalidOperationException("asked")));
            Assert.Equal(ControllerStep.Nothing, AfterResume(false, false, false, steamInput: true, () => throw new InvalidOperationException("asked")));
        }

        [Theory]
        [InlineData(1500, 1000L, 1500)]
        [InlineData(3000, 1000L, 0)]
        [InlineData(5000, 1000L, -2000)]
        [InlineData(500, null, 1500)]            // it never answered: from when it was let go
        public void AGameRunsForTwoSecondsBeforeItsControllerIsReconnected(int sinceThawMs, long? answeredMs, int leftMs) =>
            Assert.Equal(TimeSpan.FromMilliseconds(leftMs), SettleLeft(TimeSpan.FromMilliseconds(sinceThawMs), answeredMs));

        [Theory]
        [InlineData("OtherApp", 1, true)]
        [InlineData("OtherApp", 2, false)]
        [InlineData("Took", 1, false)]
        [InlineData("Settled", 1, false)]        // each reconnect shows, and can crash a Unity game
        [InlineData("Unsettled", 1, false)]
        public void TheControllerIsReconnectedOnceMoreOnlyWhenSteamGaveItToAnotherApp(string outcome, int attempt, bool again) =>
            Assert.Equal(again, ReconnectAgain(Enum.Parse<SteamActivation.Outcome>(outcome), attempt));

        // ── Steam's log after a reconnect ───────────────────────────

        private const string Opened = "[2026-12-13 18:40:25] Controller PollState Changed from 0 to 1\n";
        private const string Closed = "[2026-12-13 18:39:50] Controller PollState Changed from 1 to 0\n";

        private static string ActivationFor(string app) => $"[2026-12-13 18:15:28] Queueing activation for controller: 0 app: {app}\n";

        /// <summary>Follows the log for app 77 (4 s of quiet, 8 s at most): what Steam wrote by which half second.</summary>
        private static string Follow(params (double At, string Wrote)[] log)
        {
            var activation = new SteamActivation("77", TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8));
            for (double at = 0; at < 20; at += 0.5)
                if (activation.Read(string.Concat(log.Where(l => l.At == at).Select(l => l.Wrote)), TimeSpan.FromSeconds(at)) is { } result)
                    return FormattableString.Invariant($"{result.Outcome} {result.App} {at}");
            return "never";
        }

        [Fact]
        public void SteamTakingTheControllerForTheGameEndsTheWait()
        {
            Assert.Equal("Took 77 1.5", Follow((1, Opened), (1.5, ActivationFor("77"))));
            Assert.Equal("Took 77 2", Follow((1, Opened + ActivationFor("5")), (2, ActivationFor("77")))); // first for another app
        }

        [Fact]
        public void TheControllerHasSettledOnceItStaysOpenForFourSeconds()
        {
            Assert.Equal("Settled  5", Follow((1, Opened)));
            // It opens, fails and reopens for a few seconds: each starts the four seconds again.
            Assert.Equal("Settled  7", Follow((1, Opened), (2, Closed), (3, Opened)));
            Assert.Equal("OtherApp 5 5", Follow((1, Opened + ActivationFor("5"))));
        }

        [Fact]
        public void TheWaitEndsAfterEightSeconds()
        {
            Assert.Equal("Unsettled  8", Follow());
            Assert.Equal("Unsettled  8", Follow((1, Opened), (2, Closed)));
            Assert.Equal("OtherApp 5 8", Follow((1, ActivationFor("5"))));
        }
    }
}
