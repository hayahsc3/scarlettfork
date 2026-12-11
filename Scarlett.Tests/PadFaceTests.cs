using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class PadFaceTests
    {
        [Fact]
        public void ShouldersAreSpelledThePadSpellsThem()
        {
            PadFace.Reset();
            PadFace.Set(true); // the PlayStation faces are the ones showing
            Assert.Equal("L1", PadFace.RemapText("LB"));
            Assert.Equal("R1", PadFace.RemapText("RB"));
            Assert.Equal("L2", PadFace.RemapText("LT"));
            Assert.Equal("R2", PadFace.RemapText("RT"));
            Assert.Equal("L1 / R1", PadFace.RemapText("LB / RB"));
            Assert.Equal("L2 / R2", PadFace.RemapText("LT / RT"));
        }

        [Fact]
        public void WithTheXboxFacesShowingTheShouldersKeepTheirNames()
        {
            PadFace.Reset(); // the Xbox faces, as every other pad gets
            Assert.Equal("LB", PadFace.RemapText("LB"));
            Assert.Equal("RB", PadFace.RemapText("RB"));
            Assert.Equal("LT", PadFace.RemapText("LT"));
            Assert.Equal("RT", PadFace.RemapText("RT"));
            Assert.Equal("LB / RB", PadFace.RemapText("LB / RB"));
            Assert.Equal("LT / RT", PadFace.RemapText("LT / RT"));
        }

        [Fact]
        public void EverythingElseIsLeftAlone()
        {
            // The face buttons are drawn, not spelled, and the marks both pads share (the D-pad's
            // arrows, the sticks) read the same on either.
            foreach (var key in new[] { "A", "B", "X", "Y", "≡", "", "↑↓←→", "LB / RT" })
                Assert.Equal(key, PadFace.RemapText(key));
        }

        [Fact]
        public void TheFlagOnlyMovesWhenThePadDoes()
        {
            PadFace.Reset();
            int changes = 0;
            void Watch() => changes++;
            PadFace.Changed += Watch;
            try
            {
                PadFace.Set(false); // as it starts: no pad of either kind yet
                Assert.Equal(0, changes);
                PadFace.Set(true);
                Assert.True(PadFace.PlayStation);
                Assert.Equal(1, changes);
                PadFace.Set(true); // a second pad: still PlayStation, no second change
                Assert.Equal(1, changes);
                PadFace.Set(false);
                Assert.False(PadFace.PlayStation);
                Assert.Equal(2, changes);
            }
            finally
            {
                PadFace.Changed -= Watch;
            }
        }

        [Fact]
        public void TheFacesFollowThePadLastTouched()
        {
            PadFace.Reset();
            PadFace.Set(true); // a PlayStation pad is connected: its faces, as they always were
            Assert.True(PadFace.PlayStation);

            int changes = 0;
            void Watch() => changes++;
            PadFace.Changed += Watch;
            try
            {
                PadFace.Used(false); // the Xbox pad beside it is touched: its faces take over
                Assert.False(PadFace.PlayStation);
                Assert.Equal(1, changes);

                PadFace.Set(true); // the PlayStation pad is still connected: the touched pad's faces stay
                Assert.False(PadFace.PlayStation);
                Assert.Equal(1, changes);

                PadFace.Used(true); // the PlayStation pad is touched too: its faces come back
                Assert.True(PadFace.PlayStation);
                Assert.Equal(2, changes);
            }
            finally
            {
                PadFace.Changed -= Watch;
            }
        }

        [Fact]
        public void TheTouchedPadKeepsItsFacesWhenTheOtherLeaves()
        {
            PadFace.Reset();
            PadFace.Used(true); // the PlayStation pad was touched last...
            Assert.True(PadFace.PlayStation);

            PadFace.Set(false); // ...and it is the one unplugged: the faces fall back to the pad that stays
            Assert.False(PadFace.PlayStation);
        }

        [Fact]
        public void UntilOneIsTouchedTheConnectedPadSpellsTheFaces()
        {
            PadFace.Reset();
            PadFace.Set(true);  // nothing touched yet: the connected pad's faces, as before
            Assert.True(PadFace.PlayStation);

            PadFace.Set(false); // it left with nothing ever touched: the other kind's faces
            Assert.False(PadFace.PlayStation);
        }
    }
}
