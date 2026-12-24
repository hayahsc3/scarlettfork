using Scarlett.Surfaces;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LevelSlidersTests
    {
        private static LevelSliders Both() => new(LevelSliders.For(livingRoom: false, brightness: true));

        [Fact]
        public void VolumeIsAloneWhereTheScreenHasNoBrightnessToSet()
        {
            Assert.Equal(new[] { LevelSlider.Brightness, LevelSlider.Volume }, LevelSliders.For(livingRoom: false, brightness: true));
            Assert.Equal(new[] { LevelSlider.Volume }, LevelSliders.For(livingRoom: false, brightness: false));
            Assert.Equal(new[] { LevelSlider.Volume }, LevelSliders.For(livingRoom: true, brightness: true));
        }

        [Fact]
        public void TheCursorGoesUpAndDownBetweenThemAndStopsAtTheEnds()
        {
            var levels = Both();
            Assert.False(levels.Focused);
            Assert.False(levels.Move(+1)); // it is in the menu
            levels.Enter(LevelSlider.Brightness);
            Assert.True(levels.Focused);
            Assert.False(levels.Move(-1));
            Assert.True(levels.Move(+1));
            Assert.Equal(LevelSlider.Volume, levels.At);
            Assert.False(levels.Move(+1));
            levels.Leave();
            Assert.False(levels.Focused);
        }

        [Fact]
        public void AHeldSliderKeepsTheCursorUntilItIsLetGo()
        {
            var levels = Both();
            levels.Hold();
            Assert.False(levels.Held); // the cursor is on none
            levels.Enter(LevelSlider.Brightness);
            Assert.False(levels.Held);
            levels.Hold();
            Assert.True(levels.Held);
            Assert.False(levels.Move(+1));
            Assert.Equal(LevelSlider.Brightness, levels.At);
            levels.LetGo();
            Assert.True(levels.Focused);
            Assert.True(levels.Move(+1));
        }

        [Fact]
        public void LeavingLetsGo()
        {
            var levels = Both();
            levels.Enter(LevelSlider.Volume);
            levels.Hold();
            levels.Leave();
            Assert.False(levels.Held);
            levels.Enter(LevelSlider.Volume);
            Assert.False(levels.Held);
        }

        [Fact]
        public void TheCursorIsOnlyEverOnASliderThatShows()
        {
            var levels = Both();
            levels.Enter(LevelSlider.Volume);
            levels.Hold();
            Assert.False(levels.Show(LevelSliders.For(livingRoom: false, brightness: true))); // the same two
            Assert.True(levels.Held);

            // An external screen without a brightness: the volume stays as it is.
            Assert.True(levels.Show(LevelSliders.For(livingRoom: false, brightness: false)));
            Assert.Equal(LevelSlider.Volume, levels.At);
            Assert.True(levels.Held);
            Assert.True(levels.Show(LevelSliders.For(livingRoom: false, brightness: true)));

            // The brightness goes from under the cursor: onto the volume, let go.
            levels.Enter(LevelSlider.Brightness);
            levels.Hold();
            Assert.True(levels.Show(LevelSliders.For(livingRoom: false, brightness: false)));
            Assert.Equal(LevelSlider.Volume, levels.At);
            Assert.False(levels.Held);
            levels.Enter(LevelSlider.Brightness);
            Assert.Equal(LevelSlider.Volume, levels.At);

            // In the menu it stays in the menu.
            levels.Leave();
            levels.Show(LevelSliders.For(livingRoom: false, brightness: true));
            Assert.False(levels.Focused);
        }

        [Theory]
        [InlineData(0, 100)]    // above the top of the fill's travel
        [InlineData(10, 100)]
        [InlineData(110, 50)]
        [InlineData(210, 0)]
        [InlineData(400, 0)]    // dragged off the bottom
        [InlineData(-30, 100)]  // and off the top
        public void AFingerOnTheTrackPointsAtALevel(double y, int level) =>
            Assert.Equal(level, LevelSliders.LevelAt(y, height: 220, width: 20));

        [Fact]
        public void ATrackWithNoRoomIsZero() => Assert.Equal(0, LevelSliders.LevelAt(5, height: 0, width: 20));

        [Fact]
        public void TheFillRunsFromADotToTheWholeTrack()
        {
            Assert.Equal(20, LevelSliders.FillHeight(0, 220, 20));
            Assert.Equal(120, LevelSliders.FillHeight(50, 220, 20));
            Assert.Equal(220, LevelSliders.FillHeight(100, 220, 20));
            Assert.Equal(0, LevelSliders.FillHeight(50, 0, 20)); // not laid out yet
        }
    }
}
