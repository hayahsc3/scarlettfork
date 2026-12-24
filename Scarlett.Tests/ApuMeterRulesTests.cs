using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public class ApuMeterRulesTests
    {
        [Theory]
        [InlineData("Apu Power")]
        [InlineData("apu power")]
        [InlineData("APU POWER")]
        public void AmdsOwnApuMeterIsFoundInAnyCaseAndKeptAsWindowsSpellsIt(string name) =>
            Assert.Equal(name, ApuMeterRules.Pick(new[] { "VDDCR_SOC Power", name }, packageIsApu: true));

        [Fact]
        public void WithoutItTheProcessorPackageIsTheApu() =>
            Assert.Equal("RAPL_Package0_PKG", ApuMeterRules.Pick(
                new[] { "RAPL_Package0_Core0_CORE", "RAPL_Package0_PP0", "RAPL_Package0_PKG", "RAPL_Package0_DRAM" }, packageIsApu: true));

        [Fact]
        public void AmdsOwnApuMeterComesBeforeThePackage() =>
            Assert.Equal("Apu Power", ApuMeterRules.Pick(new[] { "RAPL_Package0_PKG", "Apu Power" }, packageIsApu: true));

        [Fact]
        public void ALivingRoomPcsPackageIsNotCalledAnApu()
        {
            Assert.Null(ApuMeterRules.Pick(new[] { "RAPL_Package0_PKG" }, packageIsApu: false));
            Assert.Equal("Apu Power", ApuMeterRules.Pick(new[] { "Apu Power" }, packageIsApu: false));
        }

        [Fact]
        public void OneOfSeveralPackagesIsNotTheWhole() =>
            Assert.Null(ApuMeterRules.Pick(new[] { "RAPL_Package0_PKG", "RAPL_Package1_PKG" }, packageIsApu: true));

        [Theory]
        [InlineData("Power Meter (0)")] // the battery, on the original Ally in the report
        [InlineData("_Total")]
        [InlineData("RAPL_Package0_PP0")]
        [InlineData("RAPL_Package0_PP1")]
        [InlineData("RAPL_Package0_Core3_CORE")]
        [InlineData("RAPL_Package0_DRAM")]
        [InlineData("VDDCR_VDD Power")]
        [InlineData("VDDCR_SOC Power")]
        [InlineData("Current Socket Power")]
        public void WhatIsNotTheApuGivesNoReading(string name) =>
            Assert.Null(ApuMeterRules.Pick(new[] { name }, packageIsApu: true));

        [Fact]
        public void NoMetersGiveNoReading() => Assert.Null(ApuMeterRules.Pick(System.Array.Empty<string>(), packageIsApu: true));

        [Fact]
        public void TheLogListsTheNamesWithoutTheCores()
        {
            Assert.Equal("none", ApuMeterRules.Listed(System.Array.Empty<string>()));
            Assert.Equal("RAPL_Package0_PKG", ApuMeterRules.Listed(new[] { "RAPL_Package0_PKG" }));
            Assert.Equal("RAPL_Package0_PKG, 2 more", ApuMeterRules.Listed(
                new[] { "RAPL_Package0_Core0_CORE", "RAPL_Package0_PKG", "RAPL_Package0_Core1_CORE" }));
        }

        [Fact]
        public void ZeroIsNoReadingUntilTheMeterHasGivenOne()
        {
            var readings = new ApuMeterReadings();
            Assert.Null(readings.Take(0));
            Assert.Null(readings.Take(0));
            Assert.Equal(12.5, readings.Take(12500));
            // A meter that works can say 0 between two updates: the kind of reading doesn't change back and forth.
            Assert.Equal(0.0, readings.Take(0));
        }
    }
}
