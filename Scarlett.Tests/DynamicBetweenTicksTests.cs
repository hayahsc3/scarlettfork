using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What Dynamic and Battery life keep, say and forget while a game is played: the "Can't reach" line's rate
    /// (ReachNotice), what an ordinary tick and a short hold leave alone (WayRun), and Battery life's ceiling when the
    /// range changes under it (BatteryLifePlan).
    /// </summary>
    public sealed class DynamicBetweenTicksTests
    {
        private const string Game = "schedule-i|battery";
        private static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

        // ── The rate the "Can't reach" line names ───────────────────────

        [Fact]
        public void TheLineComesOnNamingWhatTheGameGivesNotTheRulesOldFigure()
        {
            // The rule remembers 33 fps from the best limit it tried; the game now gives 28.
            var line = new ReachNotice();
            for (double t = 0; t < 10; t += 0.5) Assert.Null(line.Sample(t, Game, 45, 33, 28));
            Assert.Equal(28, line.Sample(10, Game, 45, 33, 28));
        }

        [Fact]
        public void WithNoFrameToAverageTheLineNamesTheRulesFigure()
        {
            var line = new ReachNotice();
            for (double t = 0; t < 10; t += 0.5) line.Sample(t, Game, 45, 33, null);
            Assert.Equal(33, line.Sample(10, Game, 45, 33, null));
        }

        [Fact]
        public void OneFastReadingAfterALoadingScreenDoesNotTakeTheLineAway()
        {
            var line = new ReachNotice();
            for (double t = 0; t <= 10; t += 0.5) line.Sample(t, Game, 45, 30, 30);
            Assert.True(line.Shown);
            // Fifteen seconds without a frame: nothing of the scene before is left in the average.
            for (double t = 10.5; t <= 25; t += 0.5) line.Sample(t, Game, 45, null, null);
            // The menu after it runs at 60 for a moment. One reading is not ten seconds at the target.
            line.Sample(25.5, Game, 45, null, 60);
            Assert.True(line.Shown);
            // Ten seconds of it are.
            for (double t = 26; t <= 36; t += 0.5) line.Sample(t, Game, 45, null, 60);
            Assert.False(line.Shown);
        }

        // ── What a tick and a hold leave alone ──────────────────────────

        private static int Step(WayRun run, PowerWay way, PowerWayState state, double at) =>
            run.Step(Game, way, state, frames: true, profileWatts: 17, floor: 5, max: 35, T0.AddSeconds(at));

        [Fact]
        public void AnOrdinaryTickKeepsTheSampleUnderWay()
        {
            // A sample started under another generation is dropped, and none is judged just after the way began to run: a
            // tick that touched either would throw samples away all the time, and Dynamic would answer late.
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            int generation = run.Generation;
            for (int t = 2; t <= 20; t += 2) Step(run, PowerWay.Dynamic, PowerWayState.Run, t);
            Assert.Equal(generation, run.Generation);
            Assert.Equal(T0, run.RunSince);
            // Leaving the front does drop it: its readings are from before the hold.
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 22);
            Assert.NotEqual(generation, run.Generation);
        }

        [Fact]
        public void BatteryLifesCeilingIsStillThereAfterTheMenu()
        {
            var run = new WayRun();
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 0);
            run.Ceiling = 10;
            Step(run, PowerWay.BatteryLife, PowerWayState.Hold, 2);
            Assert.Equal(10, run.Ceiling);
            Step(run, PowerWay.BatteryLife, PowerWayState.Run, 12);
            Assert.Equal(10, run.Ceiling);
        }

        [Fact]
        public void ALimitMovedWhileTheMenuWasOpenMakesTheRuleStartOver()
        {
            var run = new WayRun();
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 0);
            // Held back by its CPU at 70 fps whatever the watts, under a target of 120: the rule learns that it can't.
            for (int i = 0; i < 200 && run.Rule.Reachable == null; i++)
                run.Chosen = run.Rule.Next(i * 2.0, run.Chosen, 120, new DynamicSample(70, 50), 5, 35);
            Assert.NotNull(run.Rule.Reachable);
            Step(run, PowerWay.Dynamic, PowerWayState.Hold, 500);
            Assert.NotNull(run.Rule.Reachable);
            run.Chosen = run.Chosen == 12 ? 13 : 12;
            // Back after five seconds, but not at the limit all that was learned at.
            Step(run, PowerWay.Dynamic, PowerWayState.Run, 505);
            Assert.Null(run.Rule.Reachable);
        }

        // ── Battery life's ceiling ──────────────────────────────────────

        [Theory]
        [InlineData(20, 20.5, 5, 15, 15)]  // the range got smaller than the ceiling in use
        [InlineData(4, 4.5, 5, 30, 5)]     // and the floor went above it
        public void ACeilingInUseComesInsideARangeThatChanged(int current, double budget, int floor, int max, int expected) =>
            Assert.Equal(expected, BatteryLifePlan.Settle(current, budget, floor, max));

        [Fact]
        public void ABudgetThatCannotBeWorkedOutHoldsTheLowestLimit() =>
            // Rounded down like any other it would come out as 0 W, which stands for "no ceiling".
            Assert.Equal(5, BatteryLifePlan.Settle(14, double.NaN, 5, 30));
    }
}
