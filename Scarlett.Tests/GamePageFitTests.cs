using Scarlett.Layout;
using Scarlett.Services;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds the game page's fit to its height: as it was at a handheld's own 720 and above, and at a larger Interface
    /// size (0.2.8 drew the Performance strip over the Play button at 110%) nothing on top of anything else.
    /// </summary>
    public sealed class GamePageFitTests
    {
        // GamePageSurface.Performance's: the heading (20), the space under it (6) and a tile (74).
        private const double Strip = 100;

        private static GamePageFit.Places Places => GamePageFit.PlacesOf(GamePageLayoutTests.DefaultGamePage())!;

        private static double PageAt(double windowsHeight, int size) =>
            windowsHeight / InterfaceScale.For(windowsHeight * 16 / 9, windowsHeight, fit: false, size);

        /// <summary>The room between the buttons (or the download) and what is under them.</summary>
        private static double Room(GamePageFit fit, double height, double strip, bool downloading = false)
        {
            double bottomOfControls = downloading ? fit.DownloadTop + GamePageFit.DownloadHeight : fit.ButtonsTop + GamePageFit.ButtonsHeight;
            double under = GamePageFit.Details(fit.DescriptionHeight, fit.MediaScale) + (strip > 0 && fit.StripFits ? strip + Places.Spacing : 0);
            return height - Places.Bottom - under - bottomOfControls;
        }

        private static double UnderTitle(GamePageFit fit) => fit.ButtonsTop - (fit.TitleTop + GamePageFit.AroundLogo + fit.LogoHeight);

        [Fact]
        public void ThePlacesAreTheLayouts()
        {
            Assert.Equal(new GamePageFit.Places(100, 352, 340, 56, 14), Places);
            Assert.Equal(Places, GamePageFit.PlacesOf(GamePageLayout.LastResort()));
        }

        [Fact]
        public void AnotherArrangementKeepsItsPlaces()
        {
            // The buttons at the foot of the page: moving them up would be wrong.
            var plan = GamePageLayout.LastResort();
            var moved = plan.Root.Children.Select(n => n.Name == GamePageLayout.Buttons
                ? n with { Placement = n.Placement with { AlignY = PlanAlignY.Bottom } } : n).ToArray();
            Assert.Null(GamePageFit.PlacesOf(plan with { Root = plan.Root with { Children = moved } }));

            // A "when" on the buttons puts them in a frame that is placed in their stead.
            var shown = plan.Root.Children.Select(n => n.Name == GamePageLayout.Buttons
                ? n with { When = new PlanWhen("game", "installed", null, false) } : n).ToArray();
            Assert.Null(GamePageFit.PlacesOf(plan with { Root = plan.Root with { Children = shown } }));

            var fit = GamePageFit.For(null, 655, Strip, downloading: false);
            Assert.Equal((GamePageFit.ShortDescription, GamePageFit.ShortMedia, true), (fit.DescriptionHeight, fit.MediaScale, fit.StripFits));
        }

        [Theory]
        [InlineData(720, Strip, 86, 0.78)] // the Ally at 100%
        [InlineData(800, Strip, 118, 1)]   // the Go 2 at 100%
        [InlineData(720, 0, 118, 1)]
        [InlineData(655, 0, 118, 1)]       // without the strip there was room at 110%
        public void WhereThereIsRoomThePageStaysAsItWas(double height, double strip, double description, double media)
        {
            var fit = GamePageFit.For(Places, height, strip, downloading: false);
            Assert.Equal((100.0, 352.0, 340.0, 130.0), (fit.TitleTop, fit.ButtonsTop, fit.DownloadTop, fit.LogoHeight));
            Assert.Equal(description, fit.DescriptionHeight, 3);
            Assert.Equal(media, fit.MediaScale, 3);
            Assert.True(fit.StripFits);
        }

        [Theory]
        [InlineData(720, 110)] // the Ally: 655
        [InlineData(720, 125)] // 576
        [InlineData(800, 110)] // the Go 2: 727
        [InlineData(800, 125)] // 640
        public void ALargerInterfaceSizeKeepsTheStripClearOfTheButtons(double windowsHeight, int size)
        {
            double height = PageAt(windowsHeight, size);
            var fit = GamePageFit.For(Places, height, Strip, downloading: false);
            Assert.True(fit.StripFits);
            Assert.True(Room(fit, height, Strip) >= GamePageFit.Gap - 0.01, $"{Room(fit, height, Strip)} under the buttons at {height:0}");
            Assert.True(UnderTitle(fit) >= GamePageFit.LeastUnderTitle - 0.01, $"{UnderTitle(fit)} under the title at {height:0}");
            Assert.True(fit.TitleTop >= GamePageFit.LeastTitleTop);
        }

        [Fact]
        public void TheOldPlacesPutTheStripOverTheButtonsAt110()
        {
            // What 0.2.8 drew: the page's places as they are, the description and the media short.
            var old = new GamePageFit(Places.Title, Places.Buttons, Places.Download, GamePageFit.Logo, GamePageFit.ShortDescription, GamePageFit.ShortMedia, true);
            Assert.True(Room(old, 720, Strip) > 0);
            Assert.True(Room(old, PageAt(720, 110), Strip) < 0);
        }

        [Fact]
        public void TheLogoGivesOnlyOnceTheSpaceIsUsedUp()
        {
            Assert.Equal(GamePageFit.Logo, GamePageFit.For(Places, PageAt(720, 110), Strip, false).LogoHeight);
            var larger = GamePageFit.For(Places, PageAt(720, 125), Strip, false);
            Assert.Equal((GamePageFit.LeastTitleTop, GamePageFit.LeastLogo), (larger.TitleTop, larger.LogoHeight));
        }

        /// <summary>Every height down to Windows' 200% with the largest Interface size (432): nothing over anything, with the strip or without.</summary>
        [Fact]
        public void NothingIsDrawnOverAnythingDownToTheShortestPage()
        {
            for (double height = 432; height <= 1200; height++)
                foreach (double strip in new[] { 0, Strip })
                {
                    var fit = GamePageFit.For(Places, height, strip, downloading: false);
                    Assert.True(Room(fit, height, strip) >= 0, $"under the buttons at {height}, strip {strip}");
                    Assert.True(UnderTitle(fit) >= GamePageFit.LeastUnderTitle - 0.01, $"under the title at {height}, strip {strip}");
                    Assert.True(fit.DescriptionHeight >= GamePageFit.LeastDetails && fit.MediaScale > 0.3, $"the details at {height}, strip {strip}");
                }
        }

        [Fact]
        public void AVeryShortPageGoesWithoutTheStrip()
        {
            Assert.True(GamePageFit.For(Places, 540, Strip, false).StripFits);  // Windows at 200% on a 1080p panel
            Assert.False(GamePageFit.For(Places, 432, Strip, false).StripFits); // and Interface size 125% on top
        }

        [Theory]
        [InlineData(720)]
        [InlineData(655)]
        [InlineData(576)]
        public void ADownloadKeepsClearOfTheDescription(double height)
        {
            var fit = GamePageFit.For(Places, height, 0, downloading: true);
            Assert.True(Room(fit, height, 0, downloading: true) >= GamePageFit.Gap - 0.01);
            Assert.True(fit.DownloadTop - (fit.TitleTop + GamePageFit.AroundLogo + fit.LogoHeight) >= GamePageFit.LeastUnderTitle - 0.01);
        }
    }
}
