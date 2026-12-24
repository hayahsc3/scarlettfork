using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The watts that can reach each handheld's firmware, at both ends of its range, and the limit across a change of power source.</summary>
    public sealed class ModelLimitsTests
    {
        [Theory]
        [InlineData("RC71LA", 7, 30)]  // ROG Ally
        [InlineData("RC72LA", 7, 35)]  // ROG Ally X
        [InlineData("RC73YA", 7, 20)]  // ROG Xbox Ally
        [InlineData("RC73XA", 5, 35)]  // ROG Xbox Ally X
        [InlineData("RC74XA", 5, 35)]  // ROG Xbox Ally X20
        public void NoLimitLeavesAnAllysOwnRange(string board, int lowest, int highest)
        {
            var model = AllyModel.Match("ASUSTeK COMPUTER INC.", "", "", board)!;
            Assert.Equal(BoostLimits.Level(highest), model.PowerLimits(highest));
            Assert.Equal(BoostLimits.Level(highest), model.PowerLimits(highest + 1));
            Assert.Equal(BoostLimits.Level(highest), model.PowerLimits(1000));
            Assert.Equal(BoostLimits.Level(lowest), model.PowerLimits(lowest));
            Assert.Equal(BoostLimits.Level(lowest), model.PowerLimits(lowest - 1));
            Assert.Equal(BoostLimits.Level(lowest), model.PowerLimits(-1));
            // Download mode's dark floor only ever opens the range downwards.
            Assert.Equal(BoostLimits.Level(lowest), model.PowerLimits(1, floor: 12));
            Assert.Equal(BoostLimits.Level(highest), model.PowerLimits(1000, floor: 3));
        }

        [Theory]
        [InlineData("83E1", 7, 30)]  // Legion Go
        [InlineData("83N0", 5, 35)]  // Legion Go 2
        [InlineData("83L3", 7, 30)]  // Legion Go S
        public void NoLimitLeavesALegionsOwnRangeHoweverWideTheFirmwares(string product, int lowest, int highest)
        {
            var model = LegionModel.Match("LENOVO", "LENOVO", product)!;
            int Written(int watts) => LegionModel.Clamp(watts, model.LowestWatts, model.MaxWatts, (1u, 60u, 1u));
            Assert.Equal(highest, Written(highest));
            Assert.Equal(highest, Written(highest + 1));
            Assert.Equal(lowest, Written(lowest));
            Assert.Equal(lowest, Written(lowest - 1));
            Assert.Equal(lowest, Written(0));
        }

        [Fact]
        public void EveryModelsOwnLevelsAreInsideItsRangeAndRise()
        {
            // As the models' tables have them, before anything is clamped.
            var levels = AllyModel.Models.Select(m => (m.Name, Min: m.LowestWatts, Max: m.MaxWatts, Watts: m.Presets.Select(p => p.Watts).ToArray()))
                .Concat(LegionModel.Models.Select(m => (m.Name, Min: LegionModel.MinWatts, Max: m.MaxWatts, Watts: m.Presets.Select(p => p.Watts).ToArray()))).ToList();
            Assert.Equal(8, levels.Count);
            Assert.All(levels, m => Assert.True(m.Watts.Length == 3 && m.Watts[0] < m.Watts[1] && m.Watts[1] < m.Watts[2],
                $"{m.Name}: the levels don't rise: {string.Join(" / ", m.Watts)}"));
            var outside = levels.SelectMany(m => m.Watts.Where(w => w < m.Min || w > m.Max).Select(w => $"{m.Name}: {w} W, its range is {m.Min}-{m.Max} W"));
            Assert.Empty(outside);
        }

        [Fact]
        public void TheXboxAllysLevelsStayApartInItsRange()
        {
            var ally = AllyModel.Match("ASUSTeK COMPUTER INC.", "", "", "RC73YA")!;
            foreach (var source in new[] { PowerSource.Battery, PowerSource.Plugged })
                Assert.Equal(new[] { 6, 15, 20 }, PowerLevelRules.Watts(ally.LevelsOn(source), null, ally.LowestWatts, ally.MaxWatts));
        }

        [Fact]
        public void ALevelCanAlwaysBeSetToEitherEndOfWhatItOffers()
        {
            // A level at the device's own limits: nothing below or above is offered.
            Assert.Equal((7, 7), PowerLevelRules.Range("silent", new[] { 7, 8, 20 }, 7, 20));
            Assert.Equal((9, 20), PowerLevelRules.Range("turbo", new[] { 7, 8, 20 }, 7, 20));
            // Levels saved on a bigger device and loaded on a 20 W one end up at the same watts: each stays put, no crash.
            var squeezed = PowerLevelRules.Watts(new[] { 13, 25, 35 }, null, 7, 20);
            Assert.Equal(new[] { 13, 20, 20 }, squeezed);
            Assert.Equal((14, 19), PowerLevelRules.Range("perf", squeezed, 7, 20));
            Assert.Equal((20, 20), PowerLevelRules.Range("turbo", squeezed, 7, 20));
        }

        private static ApplyStep Decide(int target, int applied, bool sameSource, double seconds = 1) =>
            PowerApply.Decide(target, sameSource, sameLevel: true, sameLimits: true, dynamic: false, applied, appliedDynamic: false,
                TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(5));

        [Fact]
        public void PluggingInOrUnpluggingWritesTheLimitAgainEvenWhenItIsTheSame()
        {
            // The firmware goes to its own limit at a change of power source.
            Assert.Equal(new ApplyStep(Write: true, Changed: true, Move: false, Entering: false), Decide(15, 15, sameSource: false));
            Assert.True(Decide(0, 0, sameSource: false).Changed);
            Assert.False(Decide(15, 15, sameSource: true).Write);
        }

        [Fact]
        public void TheSameLimitIsWrittenAgainExactlyWhenItIsDue()
        {
            Assert.False(Decide(15, 15, true, seconds: 4.99).Write);
            Assert.True(Decide(15, 15, true, seconds: 5).Write);
        }
    }
}
