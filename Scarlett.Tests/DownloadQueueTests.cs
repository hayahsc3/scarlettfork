using Scarlett.Services.Downloads;
using Scarlett.Services.Sleep;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DownloadQueueTests
    {
        private static QueueEntry Queued(bool held = false) => new(DownloadState.Queued, Started: false, held, CanPause: true);
        private static QueueEntry Started(DownloadState state, bool canPause = true) => new(state, Started: true, Held: false, canPause);

        [Fact]
        public void OneRunsAtATimeAndPausingOneByItselfStartsTheNext()
        {
            Assert.Equal(-1, DownloadQueue.Next(new[] { Started(DownloadState.Downloading), Queued() }));
            Assert.Equal(-1, DownloadQueue.Next(new[] { Started(DownloadState.Installing), Queued() }));
            Assert.Equal(1, DownloadQueue.Next(new[] { Started(DownloadState.Paused), Queued(), Queued() }));
            Assert.Equal(1, DownloadQueue.Next(new[] { Started(DownloadState.WaitingForGame, canPause: false), Queued() }));
        }

        [Fact]
        public void AfterPauseAllNothingStartsUntilLetGo()
        {
            Assert.Equal(-1, DownloadQueue.Next(new[] { Started(DownloadState.Paused), Queued(held: true), Queued(held: true) }));
            // A game installed afterwards isn't held with them.
            Assert.Equal(2, DownloadQueue.Next(new[] { Started(DownloadState.Paused), Queued(held: true), Queued() }));
        }

        [Fact]
        public void TheButtonPausesWhileAnythingCanBePaused()
        {
            Assert.False(DownloadQueue.ResumesAll(new QueueEntry[0]));
            Assert.False(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Downloading), Queued() }));
            Assert.False(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Paused), Started(DownloadState.Starting) }));
            // The current one is installing, which can't be paused, but the queue behind it can be held.
            Assert.False(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Installing), Queued() }));
            Assert.False(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Downloading, canPause: false) }));
        }

        [Fact]
        public void TheButtonResumesOnceEverythingIsPausedOrHeld()
        {
            Assert.True(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Paused), Queued(held: true) }));
            Assert.True(DownloadQueue.ResumesAll(new[] { Queued(held: true) }));
            // Steam's download goes on, as Scarlett can't pause it: the others can still be resumed.
            Assert.True(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Downloading, canPause: false), Queued(held: true) }));
        }

        [Fact]
        public void AfterResumeAllThePausedOnesGoOnOneAtATimeInTheirOrder()
        {
            var turn = Started(DownloadState.Paused) with { InTurn = true };
            // Two paused (Download now paused the first): only the first goes on, the queue behind them waits.
            Assert.Equal(0, DownloadQueue.Next(new[] { turn, turn, Queued() }));
            Assert.Equal(-1, DownloadQueue.Next(new[] { Started(DownloadState.Downloading), turn, Queued() }));
            Assert.Equal(0, DownloadQueue.Next(new[] { turn, Queued() }));
            // One the player paused by itself afterwards is passed over.
            Assert.Equal(1, DownloadQueue.Next(new[] { Started(DownloadState.Paused), turn }));
            // Waiting its turn is something Pause all can pause, and work to stay awake for.
            Assert.False(DownloadQueue.ResumesAll(new[] { Started(DownloadState.Downloading, canPause: false), turn }));
            Assert.Equal(DownloadState.Queued, DownloadQueue.WorkState(turn));
        }

        /// <summary>The list after "Download first" on a download, as the manager carries it out.</summary>
        private static List<(string Name, QueueEntry Job)> First(string name, params (string Name, QueueEntry Job)[] jobs)
        {
            var list = jobs.ToList();
            int at = list.FindIndex(j => j.Name == name);
            Assert.True(DownloadQueue.CanGoFirst(list.Select(j => j.Job).ToList(), at));
            var (place, letGo) = DownloadQueue.PutFirst(list.Select(j => j.Job).ToList(), at);
            var moved = list[at];
            list.RemoveAt(at);
            list.Insert(place, moved);
            if (letGo) list = list.Select(j => (j.Name, j.Job with { Held = false })).ToList();
            var after = list.Select(j => j.Job).ToList();
            Assert.True(DownloadQueue.IsNext(after, place), "it must be the next one afterwards");
            Assert.False(DownloadQueue.CanGoFirst(after, place), "and not be offered again");
            return list;
        }

        private static string Names(List<(string Name, QueueEntry Job)> list) => string.Concat(list.Select(j => j.Name));

        /// <summary>Which download starts once what runs is through.</summary>
        private static string StartsAfterwards(List<(string Name, QueueEntry Job)> list)
        {
            var left = list.Where(j => j.Job.State is not (DownloadState.Downloading or DownloadState.Installing or DownloadState.Starting)).ToList();
            return DownloadQueue.Next(left.Select(j => j.Job).ToList()) is >= 0 and var next ? left[next].Name : "";
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)] // Steam's: it can't be paused, and needn't be
        public void DownloadFirstGoesBeforeTheOthersAndLeavesTheRunningOneAlone(bool canPause)
        {
            var running = Started(DownloadState.Downloading, canPause);
            var list = First("c", ("r", running), ("a", Queued()), ("b", Queued()), ("c", Queued()));
            Assert.Equal("rcab", Names(list));
            Assert.Equal(running, list[0].Job);
            Assert.Equal(-1, DownloadQueue.Next(list.Select(j => j.Job).ToList())); // nothing starts beside it
            Assert.Equal("c", StartsAfterwards(list));
        }

        [Fact]
        public void DownloadFirstWorksForOnesPausedUntilTheirTurnToo()
        {
            var turn = Started(DownloadState.Paused) with { InTurn = true };
            Assert.Equal("rba", Names(First("b", ("r", Started(DownloadState.Downloading)), ("a", Queued()), ("b", turn))));
            Assert.Equal("rba", Names(First("b", ("r", Started(DownloadState.Downloading)), ("a", turn), ("b", Queued()))));
            Assert.Equal("rba", Names(First("b", ("r", Started(DownloadState.Downloading)), ("a", turn), ("b", turn))));
        }

        [Fact]
        public void DownloadFirstIsOfferedOnlyWhereItChangesSomething()
        {
            var jobs = new[] { Started(DownloadState.Downloading), Started(DownloadState.Paused), Started(DownloadState.WaitingForGame, canPause: false),
                new QueueEntry(DownloadState.Failed, Started: false, Held: false, CanPause: true), Queued(), Queued() };
            // Not on the running one, one the player paused, one its store already has or one that failed; nor on the next.
            Assert.Equal(new[] { 5 }, Enumerable.Range(0, jobs.Length).Where(i => DownloadQueue.CanGoFirst(jobs, i)));
            Assert.Equal(new[] { 4 }, Enumerable.Range(0, jobs.Length).Where(i => DownloadQueue.IsNext(jobs, i)));
        }

        [Fact]
        public void WithEverythingPausedDownloadFirstOnlyChangesTheOrder()
        {
            var list = First("c", ("a", Started(DownloadState.Paused)), ("b", Queued(held: true)), ("c", Queued(held: true)));
            Assert.Equal("cab", Names(list));
            Assert.True(list[0].Job.Held);
            Assert.Equal("", StartsAfterwards(list)); // nothing starts by itself
            // Resume all: the held ones are let go, the paused ones go on in their turn.
            var resumed = list.Select(j => (j.Name, j.Job with { Held = false, InTurn = j.Job.State == DownloadState.Paused })).ToList();
            Assert.Equal("c", StartsAfterwards(resumed));
        }

        [Fact]
        public void AHeldDownloadPutFirstSetsTheHeldOnesGoingWithTheQueue()
        {
            // Pause all held a and b; x was added afterwards and isn't held, so the queue goes on without them.
            var list = First("b", ("r", Started(DownloadState.Downloading)), ("a", Queued(held: true)), ("b", Queued(held: true)), ("x", Queued()));
            Assert.Equal("rbax", Names(list));
            Assert.Equal("b", StartsAfterwards(list));
            Assert.DoesNotContain(list, j => j.Job.Held); // a isn't left behind, still saying "Queued"
            // One that isn't held changes nothing for those that are.
            Assert.True(First("y", ("r", Started(DownloadState.Downloading)), ("a", Queued(held: true)), ("x", Queued()), ("y", Queued())).Single(j => j.Name == "a").Job.Held);
            // Steam's download runs on after Pause all, with only held ones behind it.
            list = First("b", ("r", Started(DownloadState.Downloading, canPause: false)), ("a", Queued(held: true)), ("b", Queued(held: true)));
            Assert.Equal("rba", Names(list));
            Assert.Equal("b", StartsAfterwards(list));
            // Before the others already, but passed over as it is held.
            Assert.Equal("b", StartsAfterwards(First("b", ("b", Queued(held: true)), ("r", Started(DownloadState.Downloading)), ("x", Queued()))));
        }

        [Theory]
        [InlineData(DownloadState.Downloading, true, true, false)]  // it is paused for this one
        [InlineData(DownloadState.Starting, true, true, false)]
        [InlineData(DownloadState.Downloading, false, true, true)]  // Steam's can't be paused
        [InlineData(DownloadState.Installing, true, true, true)]    // nor can one that is installing
        [InlineData(DownloadState.Downloading, true, false, true)]  // after sleep nothing is interrupted
        [InlineData(DownloadState.Paused, true, true, false)]       // nothing runs
        [InlineData(DownloadState.WaitingForGame, false, true, false)]
        public void AResumedDownloadNeverRunsBesideAnother(DownloadState other, bool canPause, bool byPlayer, bool waits)
        {
            var jobs = new[] { Started(other, canPause), Started(DownloadState.Paused), Queued() };
            Assert.Equal(waits, DownloadQueue.WaitsWhenResumed(jobs, 1, byPlayer));
        }

        [Fact]
        public void PauseAllHasNothingToPauseWithOnlySteam()
        {
            Assert.False(DownloadQueue.PausesAny(new[] { Started(DownloadState.Downloading, canPause: false), Started(DownloadState.WaitingForGame, canPause: false) }));
            Assert.True(DownloadQueue.PausesAny(new[] { Started(DownloadState.Downloading, canPause: false), Queued() }));
        }

        [Fact]
        public void AHeldQueueDoesNotKeepTheDeviceAwakeInDownloadMode()
        {
            static bool Awake(params QueueEntry[] jobs) => SleepModeDecision.IsDownloadMode(jobs.Select(job => DownloadQueue.WorkState(job).ToString()));
            Assert.False(Awake(Started(DownloadState.Paused), Queued(held: true)));
            Assert.True(Awake(Started(DownloadState.Paused), Queued()));
            Assert.True(Awake(Started(DownloadState.Downloading), Queued(held: true)));
        }

        [Fact]
        public void PauseAllHoldsAnUpdateThatWaitsForItsTurn()
        {
            // The queue let it start, but it waits for its game or for its turn.
            var waits = Started(DownloadState.Queued) with { Waits = true };
            Assert.True(DownloadQueue.PausesAny(new[] { waits }));
            Assert.True(DownloadQueue.PausesAny(new[] { waits with { State = DownloadState.WaitingForGame } }));
            Assert.Equal(DownloadState.Queued, DownloadQueue.WorkState(waits));

            var held = waits with { Held = true };
            Assert.False(DownloadQueue.PausesAny(new[] { held }));
            Assert.True(DownloadQueue.ResumesAll(new[] { held }));
            Assert.Equal(DownloadState.Paused, DownloadQueue.WorkState(held));
        }

        [Fact]
        public void AnUpdateWhoseGameClosedWaitsInTheQueueLikeTheOthers()
        {
            var closed = Started(DownloadState.Queued) with { Waits = true };
            var running = Started(DownloadState.Downloading);

            // Its turn comes by its place, and nothing else starts then.
            Assert.Equal(0, DownloadQueue.Next(new[] { closed, Queued() }));
            Assert.True(DownloadQueue.MayTakeTurn(new[] { closed, Queued() }, 0));
            Assert.False(DownloadQueue.MayTakeTurn(new[] { Queued(), closed }, 1));
            Assert.False(DownloadQueue.MayTakeTurn(new[] { running, closed }, 1));
            Assert.False(DownloadQueue.MayTakeTurn(new[] { closed with { Held = true } }, 0));

            // "Download first" and the mark cover it too.
            Assert.True(DownloadQueue.IsNext(new[] { running, closed, Queued() }, 1));
            Assert.True(DownloadQueue.CanGoFirst(new[] { running, Queued(), closed }, 2));
            Assert.Equal((1, false), DownloadQueue.PutFirst(new[] { running, Queued(), closed }, 2));
            Assert.Equal((1, false), DownloadQueue.PutFirst(new[] { running, closed, Queued() }, 2));
        }

        [Fact]
        public void AnUpdateKeepsTheTurnItWasGivenWhileItLooksForItsGame()
        {
            var looks = Started(DownloadState.Starting) with { Waits = true };
            Assert.True(DownloadQueue.MayTakeTurn(new[] { Queued(), looks }, 1));
            Assert.False(DownloadQueue.MayTakeTurn(new[] { Started(DownloadState.Installing), looks }, 1));
        }

        [Fact]
        public void AnUpdateThatWaitsForItsGameIsPassedOver()
        {
            var open = Started(DownloadState.WaitingForGame) with { Waits = true };
            var jobs = new[] { open, Queued(), Queued() };
            Assert.Equal(1, DownloadQueue.Next(jobs));
            Assert.False(DownloadQueue.IsNext(jobs, 0));
            Assert.False(DownloadQueue.CanGoFirst(jobs, 0));
            Assert.True(DownloadQueue.IsNext(jobs, 1));
            Assert.Equal((1, false), DownloadQueue.PutFirst(jobs, 2));
        }

        [Fact]
        public void TheListPutsWhatRunsFirstThenTheQueueAsItStands()
        {
            var states = new Dictionary<string, DownloadState>
            {
                ["a"] = DownloadState.Paused, ["b"] = DownloadState.Queued, ["c"] = DownloadState.Downloading, ["d"] = DownloadState.Queued,
            };
            Assert.Equal(new[] { "c", "a", "b", "d" }, DownloadQueue.Listed(new[] { "a", "b", "c", "d" }, id => states[id]));
            // Moved up: the same downloads, listed in another order.
            Assert.Equal(new[] { "c", "a", "d", "b" }, DownloadQueue.Listed(new[] { "a", "d", "b", "c" }, id => states[id]));
        }
    }
}
