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

        /// <summary>A key at <paramref name="at"/>, looked at when it is due.</summary>
        private static void Key(long at)
        {
            PadFace.KeyUsed(at);
            Assert.False(PadFace.Settle(at + PadFace.SettleMs - 1));
            Assert.True(PadFace.Settle(at + PadFace.SettleMs));
        }

        [Fact]
        public void AKeyBringsTheKeysAndAPadItsButtons()
        {
            PadFace.Reset();
            PadFace.Used(true, 1000);
            Key(5000);
            Assert.Equal(ButtonFaces.Keyboard, PadFace.Faces);
            Assert.False(PadFace.PlayStation);
            PadFace.Used(true, 9000);
            Assert.Equal(ButtonFaces.PlayStation, PadFace.Faces);
            Key(12000);
            PadFace.Used(false, 13000);
            Assert.Equal(ButtonFaces.Xbox, PadFace.Faces);
        }

        [Theory]
        [InlineData("A", "Enter")]
        [InlineData("B", "Esc")]
        [InlineData("X", "X")]
        [InlineData("LB", "Q")]
        [InlineData("RT", "PgDn")]
        [InlineData("≡", "M")]
        [InlineData("⧉", "V")]
        [InlineData("LB / RB", "Q / E")]
        [InlineData("← / B", "← / Esc")]
        [InlineData("↑↓", "↑↓")]
        public void WithTheKeyboardTheButtonsAreItsKeys(string button, string key)
        {
            PadFace.Reset();
            Key(5000);
            Assert.Equal(key, PadFace.RemapText(button));
        }

        [Fact]
        public void SentencesNameTheButtonOrTheKey()
        {
            const string text = "Press [Y] in [LB] and [RB], not [this]";
            PadFace.Reset();
            Assert.Equal("Press Y in LB and RB, not [this]", PadFace.InWords(text));
            PadFace.Used(true, 1000);
            Assert.Equal("Press Y in LB and RB, not [this]", PadFace.InWords(text)); // as they always were
            Key(5000);
            Assert.Equal("Press Y in Q and E, not [this]", PadFace.InWords(text));
        }

        [Theory]
        [InlineData(4700)] // the controller just before the key
        [InlineData(5000)]
        [InlineData(5050)] // the key arrives before the reading that shows the button behind it
        public void AKeySentForAControllersButtonChangesNothing(long pad)
        {
            PadFace.Reset();
            int changes = 0;
            void Watch() => changes++;
            PadFace.Changed += Watch;
            try
            {
                if (pad <= 5000) PadFace.Used(false, pad);
                PadFace.KeyUsed(5000);
                if (pad > 5000) PadFace.Used(false, pad);
                Assert.True(PadFace.Settle(5000 + PadFace.SettleMs));
                Assert.Equal(ButtonFaces.Xbox, PadFace.Faces);
                Assert.Equal(0, changes);
            }
            finally
            {
                PadFace.Changed -= Watch;
            }
        }

        [Fact]
        public void TheMouseBringsTheKeysOnlyWhereItCounts()
        {
            PadFace.Reset();
            PadFace.MouseUsed(5000, counts: false); // a handheld's trackpad
            Assert.True(PadFace.Settle(5100));
            Assert.False(PadFace.Keyboard);
            PadFace.MouseUsed(6000, counts: true);
            Assert.True(PadFace.Settle(6100));
            Assert.True(PadFace.Keyboard);
        }

        [Fact]
        public void APressInAStrokeOfTheMouseChangesNothing()
        {
            PadFace.Reset();
            PadFace.MouseUsed(5000, counts: true);
            PadFace.Settle(5100);
            PadFace.MouseUsed(8000, counts: true);
            PadFace.Used(false, 8000 + PointerRules.StrokeMs - 1);
            Assert.True(PadFace.Keyboard);
            PadFace.Used(false, 8000 + PointerRules.StrokeMs);
            Assert.False(PadFace.Keyboard);
        }

        [Fact]
        public void AHandheldsOwnButtonBringsBackThePadsFaces()
        {
            PadFace.Reset();
            PadFace.Used(true, 1000);
            Key(5000);
            PadFace.Used(null, 9000); // Command Center: no pad's button
            Assert.Equal(ButtonFaces.PlayStation, PadFace.Faces);
        }

        [Fact]
        public void APadConnectingLeavesTheKeys()
        {
            PadFace.Reset();
            Key(5000);
            PadFace.Set(true);
            Assert.True(PadFace.Keyboard);
            PadFace.Used(null, 9000);
            Assert.True(PadFace.PlayStation);
        }
    }
}
