using Scarlett.Layout;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class HomeRowLabelsTests
    {
        [Fact]
        public void LabelsBelowGoUnderTheFocusedTile() =>
            Assert.Equal(6 + 210 + 2 + 6, HomeRowLabels.TopBelow(tilesTop: 6, restingHeight: 150, focusedHeight: 210, cartridgeLift: 2, titleSpace: 0, gap: 6));

        [Fact]
        public void LabelsBelowGoUnderTheRestingTilesWhereThoseAreTaller() =>
            Assert.Equal(6 + 150 + 2 + 6, HomeRowLabels.TopBelow(tilesTop: 6, restingHeight: 150, focusedHeight: 105, cartridgeLift: 2, titleSpace: 0, gap: 6));

        [Fact]
        public void ATitleThatFitsBesideTheFocusedTileDoesNotMoveTheLabels() =>
            Assert.Equal(HomeRowLabels.TopBelow(6, 150, 210, 2, titleSpace: 0, gap: 6), HomeRowLabels.TopBelow(6, 150, 210, 2, titleSpace: 36, gap: 6));

        [Theory]
        [InlineData(180, 210)] // portrait tiles
        [InlineData(150, 150)] // a focused tile that doesn't grow
        public void ATitleThatHangsLowerThanTheFocusedTilePushesTheLabelsDown(double resting, double focused) =>
            Assert.Equal(6 + resting + 36 + 6, HomeRowLabels.TopBelow(6, resting, focused, 2, titleSpace: 36, gap: 6));
    }
}
