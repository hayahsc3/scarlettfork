using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The player's own "hibernate after" times come back whatever happened to the power plans in between: copied,
    /// deleted, or already set to the same time by hand. The everyday cases are in HibernateTimeoutPlansTests.
    /// </summary>
    public sealed class HibernateCopiedPlansTests
    {
        private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111"), B = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            Copy = Guid.Parse("33333333-3333-3333-3333-333333333333");

        /// <summary>Windows' power plans: plugged-in and on-battery seconds, and each plan that was applied.</summary>
        private sealed class Windows : IPowerPlanStore
        {
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Values = new();
            public readonly List<Guid> Applied = new();
            public Guid Active = A;
            public IReadOnlyList<Guid> Plans() => Values.Keys.ToList();
            public Guid? ActivePlan() => Active;
            public (uint Ac, uint Dc)? Read(Guid plan) => Values.TryGetValue(plan, out var v) ? v : null;
            public bool Write(Guid plan, uint ac, uint dc)
            {
                if (!Values.ContainsKey(plan)) return false;
                Values[plan] = (ac, dc);
                return true;
            }
            public void Apply(Guid plan) => Applied.Add(plan);
        }

        private sealed class Marker : IPlanMarker
        {
            private Dictionary<Guid, ButtonAction>? _saved;
            public bool Exists => _saved != null;
            public Dictionary<Guid, ButtonAction>? Load() => _saved == null ? null : new(_saved);
            public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals)
            {
                _saved = originals.ToDictionary(p => p.Key, p => p.Value);
                return true;
            }
            public void Delete() => _saved = null;
        }

        private static (HibernateTimeoutPlans Plans, Windows Windows) Setup((uint, uint) a, (uint, uint) b)
        {
            var windows = new Windows();
            windows.Values[A] = a;
            windows.Values[B] = b;
            return (new HibernateTimeoutPlans(windows, new Marker()), windows);
        }

        [Fact]
        public void ACopyInUseGetsWhatTheOtherPlansAgreeOn()
        {
            var (plans, windows) = Setup(a: (0, 10800), b: (0, 10800));
            Assert.True(plans.Set(1800));
            // The player copies a plan and switches to the copy: there is no other active plan to ask.
            windows.Values[Copy] = (0, 1800);
            windows.Active = Copy;
            Assert.True(plans.Set(1800));
            plans.Restore("test");
            Assert.Equal((0u, 10800u), windows.Values[Copy]);
        }

        [Fact]
        public void ACopyMadeDuringASleepIsNotLeftWithTheSleepsMinute()
        {
            var (plans, windows) = Setup(a: (600, 10800), b: (0, 0));
            Assert.True(plans.Set(60, 60)); // a sleep Scarlett starts, plugged in too
            windows.Values[Copy] = (60, 60);
            Assert.True(plans.Set(300)); // awake again: another timeout than the one the copy holds
            Assert.Equal((600u, 300u), windows.Values[Copy]);
            plans.Restore("test");
            Assert.Equal((600u, 10800u), windows.Values[Copy]);
        }

        [Fact]
        public void APlanThePlayerSetToTheSameTimeKeepsIt()
        {
            // Nothing of Scarlett's was in the plans yet, so half an hour on battery is the player's own choice, not a copy.
            var (plans, windows) = Setup(a: (0, 10800), b: (0, 1800));
            Assert.True(plans.Set(1800));
            plans.Restore("test");
            Assert.Equal((0u, 1800u), windows.Values[B]);
        }

        [Fact]
        public void APlanDeletedMeanwhileDoesNotKeepTheRestUnfinished()
        {
            var (plans, windows) = Setup(a: (0, 10800), b: (0, 0));
            Assert.True(plans.Set(1800));
            windows.Values.Remove(B);
            plans.Restore("test");
            Assert.Equal((0u, 10800u), windows.Values[A]);
            Assert.False(plans.HasMarker, "Scarlett would put old values back at every start");
        }

        [Fact]
        public void ThePlayersTimesCountAgainAtOnce()
        {
            // Windows only takes a changed value from the active plan once that plan is applied again.
            var (plans, windows) = Setup(a: (0, 10800), b: (0, 0));
            plans.Set(1800);
            windows.Applied.Clear();
            plans.Restore("test");
            Assert.Equal(new[] { A }, windows.Applied);
        }
    }
}
