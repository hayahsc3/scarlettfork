using Scarlett.Surfaces;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Holds the Friends page's banner to its panel: the friend's name has room at every width a theme and an Interface size give it.</summary>
    public sealed class SpotlightFitTests
    {
        // The panel's width: what the page has beside the 380 list and the 16 between. The blades take about 270 of the
        // window's width, whatever the Interface size. In 16:10 there is only more height.
        [Theory]
        [InlineData(280, 396, true)]   // Blades at 125 %
        [InlineData(414, 470, true)]   // Blades at 110 %
        [InlineData(530, 540, false)]  // Blades at 100 %
        [InlineData(513, 396, false)]  // Scarlett Default at 125 %
        [InlineData(785, 540, false)]  // Scarlett Default at 100 %
        public void TheNameAndTheButtonsFitEveryPanel(double width, double height, bool stacked)
        {
            var fit = SpotlightFit.For(width, height, chatting: false);
            Assert.Equal(stacked, fit.Stacked);
            // A button: its padding, its letter and the space after it, and its words. The short ones as Portuguese draws them: "Jogar" and "Conversar".
            double play = 60 + (fit.ShortWords ? 36 : SpotlightFit.ButtonWords), chat = 60 + (fit.ShortWords ? 64 : 95);
            double buttons = play + SpotlightFit.ButtonGap + chat;
            Assert.True(fit.NameRoom(width, buttons) >= 120, $"{fit.NameRoom(width, buttons)} for the name");
            if (stacked) Assert.True(buttons <= width - 2 * SpotlightFit.Side, $"{buttons} of buttons in {width}");
            // The banner's own paddings, the friend (a name and two lines under it) and, stacked, the buttons under them.
            double needs = 12 + System.Math.Max(fit.Face, 68) + (stacked ? 50 : 0) + 14;
            Assert.True(needs <= fit.Height, $"{needs} in a banner of {fit.Height}");
            Assert.True(fit.Height <= height / 2);
        }

        [Fact]
        public void AConversationsStripHasNoButtonsToMakeRoomFor()
        {
            var fit = SpotlightFit.For(280, 396, chatting: true);
            Assert.False(fit.Stacked);
            Assert.True(fit.WideShade);
            Assert.InRange(fit.Height, 76, 108);
            // One line under the name, or the name is cut at the top.
            Assert.Equal(1, fit.StatusLines);
            Assert.True(12 + fit.Face + 14 <= fit.Height);
        }

        [Fact]
        public void HintsNameTheGameOnlyWhereThereIsRoom()
        {
            Assert.True(SpotlightFit.ShortHints(676));   // Blades at 125 %
            Assert.True(SpotlightFit.ShortHints(810));   // Blades at 110 %
            Assert.False(SpotlightFit.ShortHints(914));  // Scarlett Default at 125 %
            Assert.False(SpotlightFit.ShortHints(0));    // not laid out yet
        }
    }
}
