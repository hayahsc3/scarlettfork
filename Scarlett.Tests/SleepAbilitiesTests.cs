using Scarlett.Services;
using Scarlett.Services.Sleep;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SleepAbilitiesTests
    {
        private static SleepAbilities Other(UpdateChannel channel, bool? modernStandby = true, bool s3 = false, bool livingRoom = false) =>
            SleepAbilities.For(knownButton: false, livingRoom, modernStandby, s3, channel);

        [Theory]
        [InlineData(UpdateChannel.Stable, true, false)]
        [InlineData(UpdateChannel.Experimental, true, false)]
        [InlineData(UpdateChannel.Stable, false, false)]
        [InlineData(UpdateChannel.Stable, null, false)]
        public void AHandheldScarlettKnowsKeepsEverythingOnBothChannels(UpdateChannel channel, bool? modernStandby, bool s3)
        {
            var can = SleepAbilities.For(knownButton: true, livingRoom: false, modernStandby, s3, channel);
            Assert.True(can.Offered);
            Assert.True(can.OwnsButton);
            Assert.Equal(SleepWay.ScreenOff, can.Way);
        }

        [Fact]
        public void AnyOtherPcHasItOnExperimentalOnly()
        {
            Assert.False(Other(UpdateChannel.Stable).Offered);
            Assert.True(Other(UpdateChannel.Experimental).Offered);
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public void AnyOtherPcLeavesThePowerButtonWithWindows(bool modernStandby, bool s3) =>
            Assert.False(Other(UpdateChannel.Experimental, modernStandby, s3).OwnsButton);

        [Theory]
        [InlineData(false, false)] // no sleep state at all (a VM, many boards with it switched off)
        [InlineData(null, false)]  // couldn't be read
        [InlineData(null, true)]
        public void AnyOtherPcThatDoesntSayItSleepsHasNone(bool? modernStandby, bool s3) =>
            Assert.False(Other(UpdateChannel.Experimental, modernStandby, s3).Offered);

        [Fact]
        public void AnS3PcIsSuspended()
        {
            var can = Other(UpdateChannel.Experimental, modernStandby: false, s3: true);
            Assert.True(can.Offered);
            Assert.Equal(SleepWay.Suspend, can.Way);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ALivingRoomPcHasNoneYet(bool knownButton)
        {
            var can = SleepAbilities.For(knownButton, livingRoom: true, modernStandby: true, s3: false, UpdateChannel.Experimental);
            Assert.False(can.Offered);
            Assert.False(can.OwnsButton);
        }
    }
}
