using System;
using System.Collections.Generic;
using System.Linq;
using Scarlett.Services;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public class WindowsPowerRulesTests
    {
        private static readonly Guid Plan = new("381b4222-f694-41f0-9685-ff5bb260df2e");

        [Fact]
        public void EveryModeIsFoundByItsIdAndByWindowsGuid()
        {
            for (int i = 0; i < WindowsPowerRules.Modes.Length; i++)
            {
                var mode = WindowsPowerRules.Modes[i];
                Assert.Equal(i, WindowsPowerRules.IndexOf(mode.Id));
                Assert.Equal(mode.Id, WindowsPowerRules.IdOf(mode.Mode));
            }
            Assert.Equal(WindowsPowerRules.Balanced, WindowsPowerRules.IdOf(Guid.Empty));
        }

        [Fact]
        public void AModeScarlettDoesNotKnowIsNoneOfThem()
        {
            Assert.Equal(WindowsPowerRules.Other, WindowsPowerRules.IdOf(new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f")));
            Assert.Equal(-1, WindowsPowerRules.IndexOf(WindowsPowerRules.Other));
            Assert.Equal(-1, WindowsPowerRules.IndexOf(null));
            Assert.Equal(-1, WindowsPowerRules.IndexOf("turbo"));
        }

        [Fact]
        public void EppIsThePlansOnlyUnderBalanced()
        {
            foreach (var mode in WindowsPowerRules.Modes)
                Assert.Equal(mode.Id == WindowsPowerRules.Balanced ? Plan : mode.Mode, WindowsPowerRules.EppScheme(mode.Mode, Plan, takesModes: true));
        }

        [Fact]
        public void APlanWithoutPowerModesKeepsItsOwnEppWhateverTheMode()
        {
            foreach (var mode in WindowsPowerRules.Modes)
                Assert.Equal(Plan, WindowsPowerRules.EppScheme(mode.Mode, Plan, takesModes: false));
            Assert.True(WindowsPowerRules.TakesModes(2));  // balanced
            Assert.False(WindowsPowerRules.TakesModes(1)); // high performance
            Assert.False(WindowsPowerRules.TakesModes(0)); // power saver
            Assert.True(WindowsPowerRules.TakesModes(null));
        }

        [Fact]
        public void OnlyTheExperimentalChannelHasItAndOnlyWithPowerControl()
        {
            Assert.True(WindowsPowerRules.Offered(powerControl: true, UpdateChannel.Experimental));
            Assert.False(WindowsPowerRules.Offered(powerControl: true, UpdateChannel.Stable));
            Assert.False(WindowsPowerRules.Offered(powerControl: false, UpdateChannel.Experimental));
        }

        [Fact]
        public void BalancesAreSettledOnlyAsScarlettGetsControlItDidNotHave()
        {
            Assert.True(WindowsPowerRules.Settles(hadControl: false, getsControl: true));
            Assert.False(WindowsPowerRules.Settles(hadControl: true, getsControl: true)); // its helper renewed after an update, or control taken back
            Assert.False(WindowsPowerRules.Settles(hadControl: true, getsControl: false));
            Assert.False(WindowsPowerRules.Settles(hadControl: false, getsControl: false));
        }

        [Fact]
        public void OnlyWindowsOwnModesAndPlansHaveKnownDefaults()
        {
            Guid efficiency = WindowsPowerRules.Modes[0].Mode, performance = WindowsPowerRules.Modes[2].Mode, powerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a"),
                makers = new("00000000-0000-0000-0000-0000000000a1");
            foreach (var known in new[] { efficiency, performance, WindowsPowerRules.BalancedPlan, powerSaver }) Assert.True(WindowsPowerRules.HasDefaults(known));
            Assert.False(WindowsPowerRules.HasDefaults(makers));
            // The Balanced mode's EPP is the Balanced plan's; a maker's plan in use stays out of it.
            var modes = new[] { efficiency, WindowsPowerRules.BalancedPlan, performance };
            Assert.Equal(modes, WindowsPowerRules.ToSettle(null));
            Assert.Equal(modes, WindowsPowerRules.ToSettle(WindowsPowerRules.BalancedPlan));
            Assert.Equal(modes, WindowsPowerRules.ToSettle(makers));
            Assert.Equal(modes.Append(powerSaver), WindowsPowerRules.ToSettle(powerSaver));
        }

        [Fact]
        public void EnergySaverDecidesForThePowerSourceInUse()
        {
            Assert.Null(WindowsPowerRules.HeldBy(energySaver: false, sourceInUse: true, takesModes: true));
            Assert.Equal(WindowsPowerRules.Saver, WindowsPowerRules.HeldBy(energySaver: true, sourceInUse: true, takesModes: true));
            Assert.Equal(WindowsPowerRules.Saver, WindowsPowerRules.HeldBy(energySaver: true, sourceInUse: true, takesModes: false));
            // On battery with it on, what happens plugged in can still be chosen.
            Assert.Null(WindowsPowerRules.HeldBy(energySaver: true, sourceInUse: false, takesModes: true));
            foreach (bool inUse in new[] { false, true })
                Assert.Equal(WindowsPowerRules.OwnPlan, WindowsPowerRules.HeldBy(energySaver: false, inUse, takesModes: false));
        }

        [Fact]
        public void WhatDecidesIsSaid()
        {
            Assert.Null(WindowsPowerRules.HeldKey(null));
            Assert.Equal(("WindowsPowerEnergySaver", "EnergySaver"), (WindowsPowerRules.HeldKey(WindowsPowerRules.Saver), WindowsPowerRules.HeldShortKey(WindowsPowerRules.Saver)));
            Assert.Equal(("WindowsPowerModeNotInPlan", "NotAvailable"), (WindowsPowerRules.HeldKey(WindowsPowerRules.OwnPlan), WindowsPowerRules.HeldShortKey(WindowsPowerRules.OwnPlan)));
        }

        [Fact]
        public void AModeWithoutValuesOfItsOwnLeavesThePlansEpp()
        {
            Assert.Equal(Plan, WindowsPowerRules.EppScheme(new Guid("3af9b8d9-7c97-431d-ad78-34a8bfea439f"), Plan, takesModes: true));
        }

        [Theory]
        [InlineData(50, 1, 55)]
        [InlineData(50, -1, 45)]
        [InlineData(33, 1, 35)]
        [InlineData(33, -1, 30)]
        [InlineData(36, -1, 35)]
        [InlineData(0, -1, 0)]
        [InlineData(3, -1, 0)]
        [InlineData(100, 1, 100)]
        [InlineData(98, 1, 100)]
        [InlineData(33, 0, 33)]
        public void EppStepsOntoFivesAndStopsAtTheEnds(int from, int dir, int to) => Assert.Equal(to, WindowsPowerRules.StepEpp(from, dir));

        [Theory]
        [InlineData(0, "100%/0%", 1.0)]
        [InlineData(20, "80%/20%", 0.8)]
        [InlineData(33, "67%/33%", 0.67)]
        [InlineData(100, "0%/100%", 0.0)]
        public void TheBalanceIsASplitWithTheProcessorFirst(int epp, string shown, double cpu)
        {
            Assert.Equal(shown, WindowsPowerRules.Split(epp));
            Assert.Equal(cpu, WindowsPowerRules.CpuShare(epp), 6);
        }

        [Theory]
        [InlineData(20, 1, 15)]
        [InlineData(20, -1, 25)]
        [InlineData(33, 1, 30)]
        [InlineData(0, 1, 0)]
        [InlineData(100, -1, 100)]
        public void RightGivesTheProcessorMore(int from, int dir, int to) => Assert.Equal(to, WindowsPowerRules.StepBalance(from, dir));

        [Fact]
        public void TheBalanceNeedsGraphicsBuiltIntoTheProcessor()
        {
            (bool, bool) integrated = (true, true), card = (true, false), software = (false, false);
            Assert.True(WindowsPowerRules.SharesPower(new[] { integrated, software }));
            Assert.True(WindowsPowerRules.SharesPower(new[] { card, integrated })); // a card or an eGPU beside it
            Assert.False(WindowsPowerRules.SharesPower(new[] { card, software }));
            // Windows doesn't say, or has only its software adapter while a driver is replaced: not hidden for that.
            Assert.True(WindowsPowerRules.SharesPower(null));
            Assert.True(WindowsPowerRules.SharesPower(new[] { software }));
        }

        [Fact]
        public void TheFirstValueIsKeptThroughLaterChanges()
        {
            var before = new Dictionary<string, int>();
            Assert.True(WindowsPowerRules.Remember(before, "a", 33, 35));
            Assert.False(WindowsPowerRules.Remember(before, "a", 35, 40));
            Assert.Equal(33, before["a"]);
        }

        [Fact]
        public void BackOnTheFirstValueThereIsNothingToPutBack()
        {
            var before = new Dictionary<string, int> { ["a"] = 33 };
            Assert.True(WindowsPowerRules.Remember(before, "a", 35, 33));
            Assert.Empty(before);
            Assert.False(WindowsPowerRules.Remember(before, "a", 33, 33)); // no change, nothing to keep
            Assert.Empty(before);
        }

        [Fact]
        public void ARememberedValueBelongsToOnePowerSource()
        {
            string key = WindowsPowerRules.Key(Plan, plugged: true);
            Assert.Equal((Plan, 0), WindowsPowerRules.SchemeOf(key, plugged: true));
            Assert.Equal((Plan, 1), WindowsPowerRules.SchemeOf(WindowsPowerRules.Key(Plan, plugged: true, cores: 1), plugged: true));
            Assert.Null(WindowsPowerRules.SchemeOf(WindowsPowerRules.Key(Plan, plugged: true, cores: 1), plugged: false));
            Assert.Null(WindowsPowerRules.SchemeOf(key, plugged: false));
            Assert.Null(WindowsPowerRules.SchemeOf("nonsense", plugged: true));
            Assert.Null(WindowsPowerRules.SchemeOf("nonsense|plugged", plugged: true));
            foreach (var cores in new[] { "x", "-1", "0", "3" }) Assert.Null(WindowsPowerRules.SchemeOf(key + "|" + cores, plugged: true));
        }
    }
}
