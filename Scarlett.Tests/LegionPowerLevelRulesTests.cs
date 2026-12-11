using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A Legion Go's power levels: the presets, a level set apart, and which run in Lenovo's own modes.</summary>
    public sealed class LegionPowerLevelRulesTests
    {
        // The Go 2's capability table (read on a Go 2, 2026-12-11) and the range Scarlett writes there.
        private static readonly int[] Go2 = { 7, 15, 20 };
        private const int Min = 7, Max = 30;

        private static Dictionary<string, int> Set(string level, int watts) => new() { [level] = watts };

        [Fact]
        public void LenovosPresetIsTheDefaultAndFollowsTheFirmware()
        {
            Assert.Equal(LegionPowerLevelRules.Lenovo, LegionPowerLevelRules.PresetOf(null));
            Assert.Equal(LegionPowerLevelRules.Lenovo, LegionPowerLevelRules.PresetOf("something else"));
            Assert.Equal(LegionPowerLevelRules.Asus, LegionPowerLevelRules.PresetOf("asus"));
            Assert.Equal(new[] { 8, 15, 25 }, LegionPowerLevelRules.PresetWatts("lenovo", new[] { 8, 15, 25 }));
            Assert.Equal(new[] { 13, 17, 25 }, LegionPowerLevelRules.PresetWatts("asus", Go2));
        }

        [Fact]
        public void UnreadOrFallingFirmwareValuesFallBackToTheGo2s()
        {
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(null));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 15, 7, 20 }));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 0, 15, 20 }));
            Assert.Equal(new[] { 7, 15, 20 }, LegionPowerLevelRules.LenovoWatts(new[] { 7, 15 }));
        }

        [Fact]
        public void ALevelSetApartChangesThePresetAndBackAtItsValueItDoesNot()
        {
            var set = LegionPowerLevelRules.WithLevel(null, "silent", 9, "lenovo", Go2);
            Assert.Equal(new[] { 9, 15, 20 }, LegionPowerLevelRules.Watts("lenovo", set, Go2, Min, Max));
            Assert.True(LegionPowerLevelRules.Changed("lenovo", set, Go2, Min, Max));

            set = LegionPowerLevelRules.WithLevel(set, "silent", 7, "lenovo", Go2);
            Assert.Empty(set);
            Assert.False(LegionPowerLevelRules.Changed("lenovo", set, Go2, Min, Max));

            // ASUS's own values are the ones it is compared with.
            Assert.Empty(LegionPowerLevelRules.WithLevel(null, "turbo", 25, "asus", Go2));
            Assert.False(LegionPowerLevelRules.Changed("asus", null, Go2, Min, Max));
        }

        [Fact]
        public void LevelsStayInTheDevicesRangeAndBetweenTheirNeighbours()
        {
            int[] watts = { 7, 15, 20 };
            Assert.Equal((7, 14), LegionPowerLevelRules.Range("silent", watts, Min, Max));
            Assert.Equal((8, 19), LegionPowerLevelRules.Range("perf", watts, Min, Max));
            Assert.Equal((16, 30), LegionPowerLevelRules.Range("turbo", watts, Min, Max));
            // Neighbours a watt apart: the level stays put.
            Assert.Equal((15, 15), LegionPowerLevelRules.Range("perf", new[] { 14, 15, 16 }, Min, Max));
            // A saved value outside the range is brought inside it.
            Assert.Equal(new[] { 7, 15, 30 }, LegionPowerLevelRules.Watts("lenovo", Set("turbo", 40), Go2, Min, Max));
        }

        [Theory]
        [InlineData("silent", 7, LenovoFirmware.ModeQuiet)]
        [InlineData("perf", 15, LenovoFirmware.ModeBalanced)]
        [InlineData("turbo", 20, LenovoFirmware.ModePerformance)]
        public void LenovosLevelsRunInLenovosModes(string level, int watts, uint mode)
        {
            var run = LegionPowerLevelRules.Decide(level, watts, "lenovo", null, Go2, Min, Max);
            Assert.Equal((uint?)mode, run.LenovoMode);
            Assert.False(run.Custom);
            Assert.Equal(watts, run.Watts);
        }

        [Fact]
        public void EverythingElseRunsInCustomWithItsWatts()
        {
            // The ASUS preset.
            Assert.Equal(new LegionLevelRun(null, 13), LegionPowerLevelRules.Decide("silent", 13, "asus", null, Go2, Min, Max));
            // ASUS with a level at Lenovo's value is still ASUS's: Custom.
            Assert.True(LegionPowerLevelRules.Decide("silent", 7, "asus", Set("silent", 7), Go2, Min, Max).Custom);
            // A level set apart from Lenovo's.
            Assert.True(LegionPowerLevelRules.Decide("silent", 9, "lenovo", Set("silent", 9), Go2, Min, Max).Custom);
            // Manual, the idle limit, download mode: no level.
            Assert.True(LegionPowerLevelRules.Decide(null, 15, "lenovo", null, Go2, Min, Max).Custom);
            Assert.True(LegionPowerLevelRules.Decide("manual", 15, "lenovo", null, Go2, Min, Max).Custom);
            // Watts that aren't the level's (a limit that only passes through it).
            Assert.True(LegionPowerLevelRules.Decide("perf", 16, "lenovo", null, Go2, Min, Max).Custom);
            // Lenovo's value outside the range Scarlett writes: not Lenovo's mode at another value.
            Assert.True(LegionPowerLevelRules.Decide("silent", 7, "lenovo", null, new[] { 5, 15, 20 }, Min, Max).Custom);
        }

        [Fact]
        public void TheOtherLevelsKeepLenovosModesWhenOneIsSetApart()
        {
            var set = Set("turbo", 25);
            Assert.True(LegionPowerLevelRules.Decide("turbo", 25, "lenovo", set, Go2, Min, Max).Custom);
            Assert.Equal((uint?)LenovoFirmware.ModeQuiet, LegionPowerLevelRules.Decide("silent", 7, "lenovo", set, Go2, Min, Max).LenovoMode);
        }

        [Fact]
        public void TheLogNamesTheModeOrTheWatts()
        {
            Assert.Equal("Lenovo Quiet", new LegionLevelRun(LenovoFirmware.ModeQuiet, 7).Describe());
            Assert.Equal("Custom 13 W", new LegionLevelRun(null, 13).Describe());
        }
    }
}
