using Scarlett.Services.MouseControls;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The stick that aims around the character: where the pointer goes, and when it is left alone.</summary>
    public sealed class StickAimTests
    {
        // A 1920 x 1200 window on a second monitor to the left: middle (-960, 600), half the shorter side 600.
        private static readonly AimArea Area = new(-1920, 0, 1920, 1200);

        private static (int X, int Y)? Step(StickAim aim, double x, double y, double now = 0, int reach = 50, bool returns = false, int offsetX = 0, int offsetY = 0) =>
            aim.Step(x, y, now, Area, reach, offsetX, offsetY, returns);

        [Theory]
        [InlineData(1, 0, -660, 600)]
        [InlineData(-1, 0, -1260, 600)]
        [InlineData(0, 1, -960, 300)] // up on the stick is up on the screen
        [InlineData(0, -1, -960, 900)]
        public void ThePointerGoesToThatSideOfTheCharacter(double x, double y, int toX, int toY) =>
            Assert.Equal((toX, toY), Step(new StickAim(), x, y));

        [Fact]
        public void OnlyTheDirectionCounts()
        {
            var full = Step(new StickAim(), 0.8, 0.6);
            Assert.Equal(full, Step(new StickAim(), 0.4, 0.3));
            Assert.Equal((-960 + 240, 600 - 180), full);
        }

        [Fact]
        public void AStickNearRestDoesNothing()
        {
            var aim = new StickAim();
            Assert.Null(Step(aim, 0, 0));
            Assert.Null(Step(aim, 0.3, 0));
            Assert.NotNull(Step(aim, 0.4, 0));
            // Kept a little below where it began, so it doesn't flicker at the edge.
            Assert.NotNull(Step(aim, 0, 0.3));
            Assert.Null(Step(aim, 0, 0.2));
            Assert.False(aim.Aiming);
            Assert.Null(Step(aim, double.NaN, 0));
        }

        [Fact]
        public void TheSamePlaceIsNotSentAgain()
        {
            var aim = new StickAim();
            Assert.NotNull(Step(aim, 1, 0));
            Assert.Null(Step(aim, 1, 0, now: 0.01));
            Assert.NotNull(Step(aim, 0, 1, now: 0.02));
        }

        [Fact]
        public void LettingGoStaysOrReturnsOnce()
        {
            var stays = new StickAim();
            Step(stays, 1, 0);
            Assert.Null(Step(stays, 0, 0));

            var returns = new StickAim();
            Assert.Null(Step(returns, 0, 0, returns: true));
            Step(returns, 1, 0, returns: true);
            Assert.Equal((-960, 600), Step(returns, 0, 0, returns: true));
            Assert.Null(Step(returns, 0, 0, returns: true));
        }

        [Fact]
        public void ItGivesWayToTheTrackpadThenTakesThePointerBack()
        {
            var aim = new StickAim();
            Step(aim, 1, 0, now: 10);
            aim.OtherMoved(10.1);
            Assert.Null(Step(aim, 0, 1, now: 10.2));
            Assert.Null(Step(aim, 1, 0, now: 10.6));
            Assert.Equal((-660, 600), Step(aim, 1, 0, now: 10.8));
        }

        [Fact]
        public void LettingGoWhileGivingWayDoesNotPullThePointerToTheCentre()
        {
            var aim = new StickAim();
            Step(aim, 1, 0, now: 10, returns: true);
            aim.OtherMoved(10.1);
            Assert.Null(Step(aim, 0, 0, now: 10.2, returns: true));
            Assert.Null(Step(aim, 0, 0, now: 11, returns: true));
        }

        [Fact]
        public void TheCentreCanBeMovedAndThePointerNeverLeavesTheWindow()
        {
            Assert.Equal((-960 + 192, 600 - 120), Rounded(StickAim.Center(Area, 10, -10)));
            // Reach 100 to the right of a centre at the right edge: held at the last pixel.
            Assert.Equal((-1, 600), Step(new StickAim(), 1, 0, reach: 100, offsetX: 50));
            Assert.Equal((-960, 1199), Step(new StickAim(), 0, -1, reach: 100));

            static (int, int) Rounded((double X, double Y) p) => ((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }

        [Fact]
        public void ReachIsKeptInItsRange()
        {
            Assert.Equal(60, StickAim.Radius(Area, 0), 6);
            Assert.Equal(600, StickAim.Radius(Area, 500), 6);
        }

        [Fact]
        public void AWindowWithoutASizeIsLeftAlone() =>
            Assert.Null(new StickAim().Step(1, 0, 0, new AimArea(0, 0, 0, 0), 50, 0, 0, false));

        [Fact]
        public void APointerMovedByTheTrackpadIsLeftAloneForAMoment()
        {
            var aim = new StickAim();
            aim.Saw(0, 0, 0);
            var sent = Step(aim, 1, 0)!.Value;
            // Where it was sent, a pixel off, or not moved yet: nothing else moved it.
            aim.Saw(sent.X + 1, sent.Y, 0.01);
            Assert.NotNull(Step(aim, 0, 1, now: 0.01));
            aim.Saw(sent.X + 1, sent.Y, 0.02);
            Assert.NotNull(Step(aim, -1, 0, now: 0.02));

            aim.Saw(sent.X + 40, sent.Y + 90, 0.03);
            Assert.Null(Step(aim, 0, 1, now: 0.04));
            Assert.Null(Step(aim, 0, 1, now: 0.03 + StickAim.GiveWay - 0.01));
            Assert.NotNull(Step(aim, 0, 1, now: 0.03 + StickAim.GiveWay + 0.01));
        }

        [Fact]
        public void SlowMovementCountsOnceItAddsUp()
        {
            var aim = new StickAim();
            aim.Saw(0, 0, 0);
            var sent = Step(aim, 1, 0)!.Value;
            aim.Saw(sent.X, sent.Y, 0.01);
            aim.Saw(sent.X + 2, sent.Y, 0.02);
            Assert.NotNull(Step(aim, 0, 1, now: 0.02));
            aim.Saw(sent.X + 4, sent.Y, 0.03);
            aim.Saw(sent.X + 8, sent.Y, 0.04);
            Assert.Null(Step(aim, -1, 0, now: 0.05));
        }

        [Fact]
        public void AimSettingsStayInRange()
        {
            Assert.Equal(new AimSettings(100, -30, 30, true),
                AimSettings.Of(new Scarlett.Models.GameMouseControls { AimReach = 400, AimCenterX = -80, AimCenterY = 80, AimReturns = true }));
            Assert.Equal(StickAim.MinReach, AimSettings.Of(new Scarlett.Models.GameMouseControls { AimReach = 0 }).Reach);
        }
    }
}
