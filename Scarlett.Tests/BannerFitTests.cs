using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class BannerFitTests
    {
        [Theory]
        [InlineData(1280, 720, 490)]    // 16:9, the design: the banner follows the width
        [InlineData(1280, 800, 570)]    // 16:10 (Legion Go): the same distance from the bottom as on 16:9
        [InlineData(1536, 960, 730)]    // 16:10 at a lower Windows scale
        [InlineData(1024, 768, 538)]    // 4:3
        [InlineData(1720, 720, 619)]    // 21:9: stops short of the screen's height
        [InlineData(2560, 720, 619)]    // 32:9
        public void TheBannerFitsTheScreen(double width, double height, double expected) =>
            Assert.Equal(expected, BannerFit.Height(width, height));

        [Theory]
        [InlineData(1280, 720)]
        [InlineData(1280, 800)]
        [InlineData(1024, 768)]
        public void ATallerScreenKeepsTheBannersDistanceFromTheBottom(double width, double height) =>
            Assert.Equal(230, height - BannerFit.Height(width, height));
    }
}
