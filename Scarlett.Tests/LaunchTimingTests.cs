using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class LaunchTimingTests
    {
        private static readonly string[] None = Array.Empty<string>();

        [Fact]
        public void AGameThatGoesThroughAnotherLauncherShowsWhereTheTimeWent()
        {
            var timing = new LaunchTiming(7);
            timing.Look(0.6, running: false, None, 7);
            timing.Look(4.1, running: true, None, 12);
            timing.Look(10.1, running: true, new[] { "UbisoftGameLauncher" }, 12);
            timing.Look(11.0, running: false, new[] { "UbisoftGameLauncher" }, 12);
            timing.Look(14.8, running: false, new[] { "Ubisoft Connect", "UbisoftGameLauncher" }, 12);
            timing.Look(45.7, running: true, new[] { "Ubisoft Connect" }, 12);
            Assert.Equal("up after 60.7 s: game first seen 4.1, UbisoftGameLauncher 10.1, game gone 11.0, Ubisoft Connect 14.8, "
                + "game again 45.7, window 59.9; 7 W for 4 s, 12 W for 57 s", timing.Summary(60.7, LaunchEnd.Up, 59.9));
        }

        [Fact]
        public void ALimitThatComesBackIsAddedToTheTimeItHadBefore()
        {
            var timing = new LaunchTiming(7);
            timing.Look(10, running: true, None, 12);
            timing.Look(11, running: false, None, 7);
            timing.Look(51, running: true, None, 12);
            Assert.EndsWith("; 7 W for 50 s, 12 W for 10 s", timing.Summary(60, LaunchEnd.Up, null));
        }

        // PowerService says -1 while a limit is on its way.
        [Fact]
        public void ALimitBeingWrittenCountsAsTheOneBefore()
        {
            var timing = new LaunchTiming(-1);
            timing.Look(5, running: false, None, 15);
            timing.Look(6, running: false, None, -1);
            Assert.EndsWith("; no limit for 5 s, 15 W for 5 s", timing.Summary(10, LaunchEnd.Failed, null));
        }

        [Theory]
        [InlineData(0, "up after 3.0 s: nothing seen; no power limit set")]
        [InlineData(1, "left by the player after 3.0 s: nothing seen; no power limit set")]
        [InlineData(2, "failed after 3.0 s: nothing seen; no power limit set")]
        [InlineData(3, "no game window after 3.0 s: nothing seen; no power limit set")]
        public void EachEndIsNamed(int end, string expected) =>
            Assert.Equal(expected, new LaunchTiming(0).Summary(3, (LaunchEnd)end, null));

        [Fact]
        public void NumbersKeepTheirPointWhateverThePcsRegionIs() => RegionalSettings.With("de-DE", () =>
            Assert.StartsWith("up after 3.5 s", new LaunchTiming(7).Summary(3.5, LaunchEnd.Up, null)));

        [Fact]
        public void AGameThatKeepsRestartingDoesNotFillTheLine()
        {
            var timing = new LaunchTiming(7);
            for (int i = 0; i < 200; i++) timing.Look(i, running: i % 2 == 0, None, 7);
            Assert.True(timing.Summary(200, LaunchEnd.Failed, null).Length < 300);
        }
    }
}
