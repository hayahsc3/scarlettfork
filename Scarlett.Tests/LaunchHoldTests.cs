using Scarlett.Services.Power;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public class LaunchHoldTests
    {
        private static readonly DateTime Play = new(2026, 12, 23, 20, 40, 52, DateTimeKind.Utc);
        private static DateTime At(double seconds) => Play.AddSeconds(seconds);

        private static LaunchHold Started()
        {
            var hold = new LaunchHold();
            hold.Begin("steam:3751950");
            return hold;
        }

        // Black Flag on a Legion Go 2: its program ran for 7 s, Ubisoft Connect had it for 35 s, then it ran again. The
        // preset (12 W, CPU boost on) was in force for 1 s of the first 51.
        [Fact]
        public void TheProfileStaysWhileALauncherHasTheGameBetweenTwoPrograms()
        {
            var hold = Started();
            Assert.Null(hold.Held(running: false, frozen: false, At(1)));               // Steam is getting it ready
            Assert.Equal("steam:3751950", hold.Held(running: true, frozen: false, At(4)));
            Assert.Equal("steam:3751950", hold.Held(running: false, frozen: false, At(11)));
            Assert.Equal("steam:3751950", hold.Held(running: false, frozen: false, At(44)));
            Assert.Equal("steam:3751950", hold.Held(running: true, frozen: false, At(46)));
        }

        [Fact]
        public void AGameNeverSeenHoldsNothing()
        {
            var hold = Started();
            Assert.Null(hold.Held(running: false, frozen: false, At(120)));
            Assert.True(hold.UnderWay);
        }

        [Fact]
        public void OnceUpTheGamesProcessesDecideAgain()
        {
            var hold = Started();
            hold.Held(running: true, frozen: false, At(46));
            hold.HandOver(At(61));
            Assert.False(hold.UnderWay);
            Assert.Null(hold.Held(running: true, frozen: false, At(61)));
            Assert.False(hold.Active);
            Assert.Null(hold.Held(running: false, frozen: false, At(62))); // closed by the player right after: not held
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(20, true)]
        [InlineData(21, false)]
        public void HandedOverWhileTheGameIsNotSeenItIsHeldForTwentySeconds(int after, bool held)
        {
            var hold = Started();
            hold.Held(running: true, frozen: false, At(4));
            hold.HandOver(At(30));
            Assert.Equal(held, hold.Held(running: false, frozen: false, At(30 + after)) != null);
            Assert.Equal(held, hold.Active);
        }

        [Fact]
        public void HandedOverWithoutTheGameEverSeenNothingIsWaitedFor()
        {
            var hold = Started();
            hold.HandOver(At(30));
            Assert.Null(hold.Held(running: false, frozen: false, At(30)));
            Assert.False(hold.Active);
        }

        [Fact]
        public void ALaunchThatFailedOrWasLeftLetsGoAtOnce()
        {
            var hold = Started();
            hold.Held(running: true, frozen: false, At(4));
            hold.End();
            Assert.Null(hold.Held(running: false, frozen: false, At(5)));
            Assert.False(hold.UnderWay);
            hold.HandOver(At(6)); // a hand-over that comes late changes nothing
            Assert.False(hold.Active);
        }

        [Fact]
        public void AGameFrozenWhileItStartsLetsGo()
        {
            var hold = Started();
            hold.Held(running: true, frozen: false, At(4));
            Assert.Null(hold.Held(running: true, frozen: true, At(10)));
            Assert.Null(hold.Held(running: true, frozen: false, At(20))); // awake again: a running game like any other
            Assert.False(hold.UnderWay);
        }

        [Fact]
        public void ANewLaunchReplacesTheOneBefore()
        {
            var hold = Started();
            hold.Held(running: true, frozen: false, At(4));
            hold.Begin("epic:other");
            Assert.True(hold.UnderWay);
            Assert.Null(hold.Held(running: false, frozen: false, At(5))); // the other one wasn't seen yet
            Assert.Equal("epic:other", hold.Held(running: true, frozen: false, At(6)));
        }

        [Fact]
        public void WithoutALaunchNothingIsHeld()
        {
            var hold = new LaunchHold();
            Assert.False(hold.UnderWay);
            Assert.Null(hold.Held(running: true, frozen: false, Play));
        }
    }
}
