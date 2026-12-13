using Scarlett.Models;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DisplayColorTests
    {
        private static float At(float[] m, int row, int col) => m[row * 5 + col];

        // [r g b a 1] × M for a colour, the way Magnification applies it.
        private static float[] Apply(float[] m, float r, float g, float b)
        {
            var o = new float[3];
            for (int c = 0; c < 3; c++) o[c] = r * At(m, 0, c) + g * At(m, 1, c) + b * At(m, 2, c) + At(m, 4, c);
            return o;
        }

        [Fact]
        public void NothingMovedLeavesThePictureAsItIs()
        {
            var m = DisplayColor.MatrixFor(0, 0, 0, 0);
            for (int row = 0; row < 5; row++)
                for (int col = 0; col < 5; col++)
                    Assert.Equal(row == col ? 1f : 0f, At(m, row, col), 4);
            Assert.True(new DisplayProfile().IsNeutral);
        }

        [Fact]
        public void BrightnessAddsToEveryChannel()
        {
            var up = Apply(DisplayColor.MatrixFor(100, 0, 0, 0), 0.2f, 0.4f, 0.6f);
            Assert.Equal(new[] { 0.5f, 0.7f, 0.9f }, up, new FloatComparer());
            var down = Apply(DisplayColor.MatrixFor(-100, 0, 0, 0), 0.5f, 0.5f, 0.5f);
            Assert.All(down, v => Assert.Equal(0.2f, v, 4));
        }

        [Fact]
        public void ContrastPushesAwayFromMiddleGreyAndKeepsItThere()
        {
            var m = DisplayColor.MatrixFor(0, 50, 0, 0);
            Assert.All(Apply(m, 0.5f, 0.5f, 0.5f), v => Assert.Equal(0.5f, v, 4));
            Assert.All(Apply(m, 0.7f, 0.7f, 0.7f), v => Assert.Equal(0.8f, v, 4));
            Assert.All(Apply(DisplayColor.MatrixFor(0, -100, 0, 0), 0.9f, 0.1f, 0.4f), v => Assert.Equal(0.5f, v, 4));
        }

        [Fact]
        public void NoSaturationIsGreyAndMoreIsMoreVivid()
        {
            var grey = Apply(DisplayColor.MatrixFor(0, 0, -100, 0), 1f, 0f, 0f);
            Assert.Equal(grey[0], grey[1], 4);
            Assert.Equal(grey[1], grey[2], 4);
            var vivid = Apply(DisplayColor.MatrixFor(0, 0, 100, 0), 0.6f, 0.4f, 0.4f);
            Assert.True(vivid[0] - vivid[1] > 0.2f); // the gap between red and green grew from 0.2
        }

        [Fact]
        public void WarmerHasMoreRedAndLessBlue()
        {
            var warm = Apply(DisplayColor.MatrixFor(0, 0, 0, 100), 0.5f, 0.5f, 0.5f);
            Assert.True(warm[0] > warm[1] && warm[1] > warm[2]);
            var cool = Apply(DisplayColor.MatrixFor(0, 0, 0, -100), 0.5f, 0.5f, 0.5f);
            Assert.True(cool[0] < cool[1] && cool[1] < cool[2]);
        }

        [Fact]
        public void ValuesBeyondTheEndsAreHeldAtThem()
        {
            Assert.Equal(DisplayColor.MatrixFor(100, 100, 100, 100), DisplayColor.MatrixFor(900, 900, 900, 900));
            Assert.Equal(DisplayColor.MatrixFor(-100, -100, -100, -100), DisplayColor.MatrixFor(-900, -900, -900, -900));
        }

        [Fact]
        public void TheLookInUseIsTheSavedOneNamedSoElseTheOriginal()
        {
            var d = new ScarlettSettingsData();
            d.DisplayProfiles.Add(new DisplayProfile { Name = "Vivid", Saturation = 40 });
            Assert.True(DisplayColor.InUse(d).IsNeutral);
            d.DisplayProfileInUse = "Vivid";
            Assert.Equal(40, DisplayColor.InUse(d).Saturation);
            d.DisplayProfileInUse = "Gone";
            Assert.True(DisplayColor.InUse(d).IsNeutral);
        }

        [Fact]
        public void TheReadyMadeLooksAreFoundByTheirKeyAndNoneIsNeutral()
        {
            var d = new ScarlettSettingsData();
            foreach (var (id, _, look) in DisplayColor.Presets)
            {
                d.DisplayProfileInUse = DisplayColor.PresetKey(id);
                Assert.Same(look, DisplayColor.InUse(d));
                Assert.False(look.IsNeutral);
            }
            d.DisplayProfileInUse = "@nope";
            Assert.True(DisplayColor.InUse(d).IsNeutral);
        }

        private sealed class FloatComparer : System.Collections.Generic.IEqualityComparer<float>
        {
            public bool Equals(float x, float y) => System.Math.Abs(x - y) < 1e-4;
            public int GetHashCode(float v) => 0;
        }
    }
}
