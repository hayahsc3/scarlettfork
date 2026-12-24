using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class QuickLaunchRulesTests
    {
        private static readonly QuickLaunchFacts Going = new(Seconds: 30, Control: true, Override: false, PowerWay.Manual, PowerSource.Battery, Charge: 75);

        // The maintainer's own test decides it (2026-12-23): off until then.
        [Fact]
        public void IsOffForAPlayerWhoHasNotChosen() => Assert.False(QuickLaunchRules.OnByDefault);

        [Fact]
        public void GoesOnWhileTheGameStarts()
        {
            Assert.Null(QuickLaunchRules.Ends(Going));
            Assert.Null(QuickLaunchRules.Ends(Going with { Seconds = 0 }));
            Assert.Null(QuickLaunchRules.Ends(Going with { Seconds = 119.9 }));
            Assert.Null(QuickLaunchRules.Ends(Going with { Way = PowerWay.Dynamic })); // Dynamic starts once the game is up
        }

        [Fact]
        public void EndsAfterTwoMinutes() => Assert.NotNull(QuickLaunchRules.Ends(Going with { Seconds = 120 }));

        [Fact]
        public void EndsWithoutScarlettsControlAndInDownloadMode()
        {
            Assert.NotNull(QuickLaunchRules.Ends(Going with { Control = false }));
            Assert.NotNull(QuickLaunchRules.Ends(Going with { Override = true }));
        }

        [Fact]
        public void APlayerWhoWantsTheBatteryToLastKeepsTheirLimit() =>
            Assert.NotNull(QuickLaunchRules.Ends(Going with { Way = PowerWay.BatteryLife }));

        [Theory]
        [InlineData(PowerSource.Battery, 19, true)]
        [InlineData(PowerSource.Battery, 20, false)]
        [InlineData(PowerSource.Battery, null, false)] // can't be read
        [InlineData(PowerSource.Plugged, 5, false)]
        public void EndsOnALowBatteryOnly(PowerSource source, int? charge, bool ends) =>
            Assert.Equal(ends, QuickLaunchRules.Ends(Going with { Source = source, Charge = charge }) != null);

        [Theory]
        [InlineData(7, 20, 35, 20)]
        [InlineData(20, 20, 35, null)]  // there already
        [InlineData(30, 25, 35, null)]  // never lower
        [InlineData(15, 25, 20, 20)]    // inside the device's range
        [InlineData(20, 25, 20, null)]
        [InlineData(0, 25, 35, null)]   // no limit set: Windows decides
        [InlineData(7, 0, 35, null)]    // a device without that level
        public void RaisesToTheTurboLevelAndNeverLowers(int target, int turbo, int max, int? expected) =>
            Assert.Equal(expected, QuickLaunchRules.Raised(target, turbo, max));

        // Turbo's boosts set by hand below the ones of the level in use.
        [Fact]
        public void NoneOfTheThreeLimitsGetsLower() =>
            Assert.Equal(new BoostLimits(20, 28, 32), QuickLaunchRules.Higher(new BoostLimits(15, 28, 30), new BoostLimits(20, 25, 32)));
    }
}
