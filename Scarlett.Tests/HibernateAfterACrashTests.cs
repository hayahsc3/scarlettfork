using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Scarlett ended while Windows' power plans hold its hibernate timeouts: the next run, or the power button's daemon,
    /// has only the marker file to go by. A minute left in the plans hibernates a device that merely sits there.
    /// </summary>
    public sealed class HibernateAfterACrashTests : IDisposable
    {
        private static readonly Guid Silent = Guid.Parse("11111111-1111-1111-1111-111111111111"), Turbo = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-hibernate-" + Guid.NewGuid().ToString("N"));
        private readonly Windows _windows = new();

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        /// <summary>The plans, which outlive every run. Scarlett can be ended after a number of writes.</summary>
        private sealed class Windows : IPowerPlanStore
        {
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Values = new() { [Silent] = (0, 10800), [Turbo] = (7200, 3600) };
            public int WritesLeft = int.MaxValue;
            public IReadOnlyList<Guid> Plans() => Values.Keys.ToList();
            public Guid? ActivePlan() => Silent;
            public (uint Ac, uint Dc)? Read(Guid plan) => Values[plan];
            public bool Write(Guid plan, uint ac, uint dc)
            {
                if (WritesLeft-- <= 0) throw new OperationCanceledException("Scarlett was ended here");
                Values[plan] = (ac, dc);
                return true;
            }
            public void Apply(Guid plan) { }
        }

        private HibernateTimeoutPlans NewRun() => new(_windows, new PlanMarkerFile(Path.Combine(_folder, "marker.json")));

        private void AssertOriginals()
        {
            Assert.Equal((0u, 10800u), _windows.Values[Silent]);
            Assert.Equal((7200u, 3600u), _windows.Values[Turbo]);
            Assert.False(NewRun().HasMarker);
        }

        [Fact]
        public void EndedDuringASleepTheNextRunTakesTheMinuteOutAndClosingPutsTheOriginalsBack()
        {
            NewRun().Set(60, 60); // asleep, plugged in too; and killed there
            var next = NewRun();
            Assert.True(next.Set(300));
            Assert.Equal((0u, 300u), _windows.Values[Silent]);
            Assert.Equal((7200u, 300u), _windows.Values[Turbo]); // plugged in it is the player's own again
            next.Restore("closing");
            AssertOriginals();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void EndedBetweenTwoPlansTheOriginalsStillComeBack(int written)
        {
            _windows.WritesLeft = written;
            Assert.Throws<OperationCanceledException>(() => NewRun().Set(60, 60));
            _windows.WritesLeft = int.MaxValue;
            NewRun().Restore("the last run ended");
            AssertOriginals();
        }

        [Fact]
        public void ATimeThePlayerChoseAfterwardsStays()
        {
            NewRun().Set(60, 60);
            _windows.Values[Silent] = (0, 10800); // the power button's guard put them back
            _windows.Values[Turbo] = (7200, 1200); // and the player chose another
            NewRun().Restore("the next start");
            Assert.Equal((0u, 10800u), _windows.Values[Silent]);
            Assert.Equal((7200u, 1200u), _windows.Values[Turbo]);
            Assert.False(NewRun().HasMarker);
        }

        [Fact]
        public void ATimeThePlayerChoseAfterwardsComesBackWhenTheNextRunCloses()
        {
            NewRun().Set(60, 60);
            _windows.Values[Turbo] = (7200, 1200);
            var next = NewRun();
            Assert.True(next.Set(300));
            Assert.Equal((7200u, 300u), _windows.Values[Turbo]);
            next.Restore("closing");
            Assert.Equal((0u, 10800u), _windows.Values[Silent]);
            Assert.Equal((7200u, 1200u), _windows.Values[Turbo]);
        }

        [Fact]
        public void EveryTimeOfScarlettsIsTakenOutAgainNotOnlyTheLast()
        {
            var run = NewRun();
            run.Set(300);
            run.Set(1800);
            _windows.Values[Turbo] = (7200, 300); // this plan never took the second one
            NewRun().Restore("the last run ended");
            AssertOriginals();
        }

        [Fact]
        public void WithTheMarkerOfAnOlderVersionTheOriginalsComeBack()
        {
            var marker = new PlanMarkerFile(Path.Combine(_folder, "marker.json"));
            marker.Save(new Dictionary<Guid, ButtonAction> { [Silent] = new(0, 10800), [Turbo] = new(7200, 3600) });
            _windows.Values[Silent] = _windows.Values[Turbo] = (60, 60);
            Assert.True(NewRun().Set(300)); // still doesn't say which times are Scarlett's
            NewRun().Restore("closing");
            AssertOriginals();
        }

        [Fact]
        public void TimesPutBackWhileScarlettRunsAreNoticed()
        {
            var run = NewRun();
            run.Set(300);
            Assert.True(run.InPlace(300));
            Assert.False(run.InPlace(300, 300));
            _windows.Values[Silent] = (0, 10800);
            Assert.False(run.InPlace(300));
        }

        [Fact]
        public void EndedWhilePuttingThemBackTheNextRunFinishes()
        {
            NewRun().Set(60, 60);
            _windows.WritesLeft = 1;
            Assert.Throws<OperationCanceledException>(() => NewRun().Restore("closing"));
            _windows.WritesLeft = int.MaxValue;
            Assert.True(NewRun().HasMarker, "one plan still has Scarlett's timeout and nothing remembers its own");
            NewRun().Restore("the next start");
            AssertOriginals();
        }
    }
}
