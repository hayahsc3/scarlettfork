using Scarlett.Services.Sleep;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SuspendCatchRulesTests
    {
        private const long Second = 10_000_000;

        [Fact]
        public void ASleepWindowsStartsIsCaughtWhereWindowsKeepsTheButton() =>
            Assert.True(SuspendCatchRules.Catches(enabled: true, ownsButton: false, suspendsGames: true, ownSleep: false));

        [Theory]
        [InlineData(false, false, true, false)] // Enhanced sleep off, or not offered (Stable)
        [InlineData(true, true, true, false)]   // an Ally or a Legion Go: as before
        [InlineData(true, false, false, false)] // Quick Resume doesn't suspend by itself
        [InlineData(true, false, true, true)]   // Scarlett's own sleep has suspended them already
        public void AnythingElseIsLeftToWindows(bool enabled, bool ownsButton, bool suspendsGames, bool ownSleep) =>
            Assert.False(SuspendCatchRules.Catches(enabled, ownsButton, suspendsGames, ownSleep));

        [Fact]
        public void InputWhileGoingDownDoesNotBringTheGameBack() =>
            Assert.Equal(102 * Second, SuspendCatchRules.InputCountsFrom(100 * Second, 5000 * Second, Second));

        [Fact]
        public void APressThatWokeThePcCounts() =>
            Assert.True(4999 * Second > SuspendCatchRules.InputCountsFrom(100 * Second, 5000 * Second, Second));

        [Fact]
        public void AfterAVeryShortSleepAnyInputFromWakingOnCounts() =>
            Assert.Equal(101 * Second, SuspendCatchRules.InputCountsFrom(100 * Second, 101 * Second, Second));

        [Fact]
        public void WindowsSecondNoticeMeansAPersonOnS3Only()
        {
            Assert.True(SuspendCatchRules.WokenByPerson(SleepWay.Suspend));
            Assert.False(SuspendCatchRules.WokenByPerson(SleepWay.ScreenOff));
        }
    }
}
