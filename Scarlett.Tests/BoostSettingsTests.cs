using Scarlett.Services.Power;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The slow and fast limits a player sets for a power level (BoostSettings, Settings → Performance → Boost limits).</summary>
    public sealed class BoostSettingsTests
    {
        private const PowerSource Battery = PowerSource.Battery, Plugged = PowerSource.Plugged;
        private static readonly BoostTable Table = MakerLimits.Ally("RC73X", Battery)!;
        private static readonly int[] Watts = { 13, 17, 25 };

        private static Dictionary<string, List<int>> Saved(string key, params int[] limits) => new() { [key] = new(limits) };

        [Fact]
        public void ALevelSetApartIsUsedOnItsOwnPowerSourceOnly()
        {
            var saved = Saved("perf|battery", 20, 30);
            Assert.Equal(new BoostLimits(17, 20, 30), BoostSettings.Of("perf", saved, Watts, Battery, Table));
            Assert.Equal(new BoostLimits(17, 24, 30), BoostSettings.Of("perf", saved, Watts, Plugged, Table));
            Assert.Equal(new BoostLimits(13, 19, 23), BoostSettings.Of("silent", saved, Watts, Battery, Table));
            Assert.Equal(new BoostLimits(17, 24, 30), BoostSettings.Makers("perf", saved, Watts, Battery, Table)); // what it goes back to
        }

        [Fact]
        public void PutBackAtTheMakersLimitsNothingIsKept()
        {
            var makers = new BoostLimits(17, 24, 30);
            var saved = BoostSettings.With(null, "perf", Battery, makers with { Slow = 20 }, makers);
            Assert.Equal(new[] { 20, 30 }, saved["perf|battery"]);
            Assert.Empty(BoostSettings.With(saved, "perf", Battery, makers, makers));
            Assert.Single(saved); // the one it came from is left as it was
        }

        [Fact]
        public void SteppingStopsAtTheOtherLimitsAndTheMakersMost()
        {
            var most = new BoostLimits(35, 45, 55);
            var now = new BoostLimits(17, 18, 19);
            Assert.Equal(17, BoostSettings.Step(now, fast: false, -1, most).Slow);
            Assert.Equal(17, BoostSettings.Step(now with { Slow = 17 }, fast: false, -1, most).Slow); // never below the level
            Assert.Equal(19, BoostSettings.Step(now with { Slow = 19 }, fast: false, +1, most).Slow); // never above the fast one
            Assert.Equal(18, BoostSettings.Step(now with { Fast = 18 }, fast: true, -1, most).Fast);
            Assert.Equal(55, BoostSettings.Step(new(17, 45, 55), fast: true, +1, most).Fast);
            Assert.Equal(45, BoostSettings.Step(new(17, 45, 55), fast: false, +1, most).Slow);
            // A level above the maker's most (35 W on a ROG Ally X's battery): nothing to step, and nothing thrown.
            Assert.Equal(new BoostLimits(35, 35, 35), BoostSettings.Step(BoostLimits.Level(35), fast: true, +1, new(25, 30, 35)));
            Assert.Equal(new BoostLimits(35, 35, 35), BoostSettings.Step(BoostLimits.Level(35), fast: false, +1, new(25, 30, 35)));
        }

        [Fact]
        public void ADamagedEntryCountsForNothing()
        {
            foreach (var saved in new[] { Saved("perf|battery"), Saved("perf|battery", 20), Saved("perf|battery", 1, 2, 3), Saved("x", 20, 30), new() { ["perf|battery"] = null! } })
                Assert.Equal(new BoostLimits(17, 24, 30), BoostSettings.Of("perf", saved, Watts, Battery, Table));
            Assert.Equal(new BoostLimits(17, 45, 55), BoostSettings.Of("perf", Saved("perf|battery", 900, 900), Watts, Battery, Table));
        }

        [Fact]
        public void ALevelWithSomethingOfThePlayersIsNotAsMade()
        {
            foreach (var source in new[] { Battery, Plugged })
            {
                Assert.Equal("perf", BoostSettings.LevelAsMade("perf", null, source, stopped: false));
                Assert.Null(BoostSettings.LevelAsMade("perf", null, source, stopped: true));
                Assert.Null(BoostSettings.LevelAsMade(null, null, source, stopped: false));
            }
            var saved = Saved("perf|plugged", 20, 30);
            Assert.Null(BoostSettings.LevelAsMade("perf", saved, Plugged, stopped: false));
            Assert.Equal("perf", BoostSettings.LevelAsMade("perf", saved, Battery, stopped: false)); // its own power source only
            Assert.Equal("turbo", BoostSettings.LevelAsMade("turbo", saved, Plugged, stopped: false));
        }

        [Fact]
        public void TheLevelsAreThePowerLevels() => Assert.Equal(Scarlett.Services.Devices.PowerLevelRules.Levels, BoostSettings.Levels);
    }
}
