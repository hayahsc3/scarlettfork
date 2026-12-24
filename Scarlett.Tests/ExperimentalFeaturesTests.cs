using Scarlett.Services;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public class ExperimentalFeaturesTests
    {
        [Fact]
        public void EveryFeatureIsOffOnStable()
        {
            Assert.NotEmpty(ExperimentalFeatures.All);
            Assert.All(ExperimentalFeatures.All, feature => Assert.False(ExperimentalFeatures.IsOn(feature, UpdateChannel.Stable)));
        }

        [Fact]
        public void EveryFeatureIsOnOnExperimental()
        {
            Assert.All(ExperimentalFeatures.All, feature => Assert.True(ExperimentalFeatures.IsOn(feature, UpdateChannel.Experimental)));
        }

        [Fact]
        public void ListsTheZeroPointTwoPointNineSplit()
        {
            // The features held back from Stable in 0.2.9. A feature graduates by leaving this list (and the enum).
            Assert.Equal(new[]
            {
                ExperimentalFeature.SteamAccountPerGame, ExperimentalFeature.DiscordTiles, ExperimentalFeature.DiscordPresence,
                ExperimentalFeature.PcXboxButtonQuickAccess, ExperimentalFeature.XboxButtonSetup,
                ExperimentalFeature.RestWhilePlaying,
                ExperimentalFeature.GraphicsDriverRepair,
                ExperimentalFeature.MouseControls,
                ExperimentalFeature.SteamChat,
                ExperimentalFeature.EpicChat,
                ExperimentalFeature.QuickerTrackpad,
                ExperimentalFeature.QuickLaunch,
                ExperimentalFeature.PreloadLaunchers,
                ExperimentalFeature.AutomaticGameUpdates,
                ExperimentalFeature.TrackpadPalmRejection,
                ExperimentalFeature.MouseWheelSecondary,
                ExperimentalFeature.EnhancedSleepOtherPcs,
                ExperimentalFeature.WindowsPower,
            }, ExperimentalFeatures.All);
        }

        [Fact]
        public void QuickLaunchStaysOnTheExperimentalChannel()
        {
            // Power limits that boost graduated in 0.2.9; the raise while a game starts, which goes by the same limits, didn't.
            Assert.DoesNotContain("PowerBoost", Enum.GetNames<ExperimentalFeature>());
            Assert.False(ExperimentalFeatures.IsOn(ExperimentalFeature.QuickLaunch, UpdateChannel.Stable));
            Assert.True(ExperimentalFeatures.IsOn(ExperimentalFeature.QuickLaunch, UpdateChannel.Experimental));
        }

        [Fact]
        public void AnUnknownFeatureIsNeverOn()
        {
            // A value saved or passed from a build where the feature still existed.
            Assert.False(ExperimentalFeatures.IsOn((ExperimentalFeature)999, UpdateChannel.Experimental));
        }

        [Theory]
        [InlineData(null, UpdateChannel.Stable)]
        [InlineData("", UpdateChannel.Stable)]
        [InlineData("stable", UpdateChannel.Stable)]
        [InlineData("something else", UpdateChannel.Stable)]
        [InlineData("experimental", UpdateChannel.Experimental)]
        [InlineData(" Experimental ", UpdateChannel.Experimental)]
        public void ReadsTheSavedChannelWithStableAsTheDefault(string? saved, UpdateChannel channel)
        {
            Assert.Equal(channel, ExperimentalFeatures.ChannelFrom(saved));
        }

        [Fact]
        public void SavesStableAsNothing()
        {
            Assert.Null(ExperimentalFeatures.Saved(UpdateChannel.Stable));
            foreach (var channel in Enum.GetValues<UpdateChannel>())
                Assert.Equal(channel, ExperimentalFeatures.ChannelFrom(ExperimentalFeatures.Saved(channel)));
        }
    }
}
