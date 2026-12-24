using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// CPU boost over Windows' power plans: off follows from plan to plan, and each plan gets its own values back. 0 is
    /// boost off, 1 Enabled, 2 Aggressive, 4 Efficient aggressive (Windows' numbers), plugged in then on battery.
    /// </summary>
    public sealed class BoostPlansTests
    {
        private static readonly Guid Silent = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Turbo = Guid.Parse("22222222-2222-2222-2222-222222222222"), Quiet = Guid.Parse("33333333-3333-3333-3333-333333333333");

        private readonly Dictionary<Guid, (uint, uint)> _windows = new() { [Silent] = (4, 1), [Turbo] = (2, 2), [Quiet] = (0, 0) };
        private readonly Dictionary<string, string> _saved = new(); // the settings file's: it outlives a crash

        // A new one each time, as CpuBoost makes it: only Windows and the settings file carry anything over.
        private BoostPlans Boost => new(_saved, plan => _windows.TryGetValue(plan, out var v) ? v : null,
            (plan, ac, dc) => { if (_windows.ContainsKey(plan)) _windows[plan] = (ac, dc); });

        [Fact]
        public void OffFollowsToEveryPlanAndControlHandedBackRestoresEachExactly()
        {
            Boost.HoldOff(Silent);
            Boost.HoldOff(Turbo);
            Boost.HoldOff(Quiet);
            Boost.HoldOff(Silent); // back to the first: already off, and that must not become its own value
            Assert.All(_windows.Values, v => Assert.Equal((0u, 0u), v));
            Boost.PutBack(asked: false);
            Assert.Equal((4u, 1u), _windows[Silent]);
            Assert.Equal((2u, 2u), _windows[Turbo]);
            Assert.Equal((0u, 0u), _windows[Quiet]); // the player's own off, from before Scarlett
            Assert.Empty(_saved);
        }

        [Fact]
        public void TurnedOnEveryPlanBoostsAgainWithItsOwnValues()
        {
            Boost.HoldOff(Silent);
            Boost.HoldOff(Quiet);
            Boost.TurnOn(Silent);
            Assert.Equal((4u, 1u), _windows[Silent]);
            Assert.Equal((2u, 2u), _windows[Quiet]); // had it off before; the player asked for on
            Assert.Empty(_saved);
        }

        [Fact]
        public void OnMeansOnInAPlanWindowsHadItOffIn()
        {
            Boost.TurnOn(Quiet);
            Assert.Equal((2u, 2u), _windows[Quiet]);
            _windows[Quiet] = (4, 0); // off on battery only
            Boost.TurnOn(Quiet);
            Assert.Equal((4u, 2u), _windows[Quiet]);
        }

        [Fact]
        public void OnLeavesAPlanThatBoostsAlready()
        {
            Boost.TurnOn(Silent);
            Assert.Equal((4u, 1u), _windows[Silent]);
        }

        [Fact]
        public void APlanDeletedMeanwhileDoesNotStopTheOthers()
        {
            Boost.HoldOff(Silent);
            Boost.HoldOff(Turbo);
            _windows.Remove(Silent);
            _saved["not a plan"] = "2,2";
            Boost.PutBack(asked: false);
            Assert.Equal((2u, 2u), _windows[Turbo]);
            Assert.Empty(_saved);
        }

        [Fact]
        public void AnUnreadableSavedValueGivesBoostBackRatherThanOff()
        {
            Boost.HoldOff(Silent);
            _saved[Silent.ToString("D")] = "damaged";
            Boost.PutBack(asked: false);
            Assert.Equal((2u, 2u), _windows[Silent]);
        }
    }
}
