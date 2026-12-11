using Microsoft.UI.Xaml.Media;
using Scarlett.Theming;

namespace Scarlett.Services
{
    public static partial class BannerFit
    {
        /// <summary>
        /// The fade over the banner's lower half, into the page's background. It eases out: the art stays clear
        /// most of the way down and gives way near its edge, rather than thinning evenly from the middle.
        /// </summary>
        public static LinearGradientBrush Fade() => new()
        {
            StartPoint = new Windows.Foundation.Point(0, 1),
            EndPoint = new Windows.Foundation.Point(0, 0),
            GradientStops =
            {
                new GradientStop { Color = Palette.Background, Offset = 0 },
                new GradientStop { Color = Palette.Alpha(Palette.Background, 190), Offset = 0.12 },
                new GradientStop { Color = Palette.Alpha(Palette.Background, 100), Offset = 0.25 },
                new GradientStop { Color = Palette.Alpha(Palette.Background, 30), Offset = 0.4 },
                new GradientStop { Color = Palette.Alpha(Palette.Background, 0), Offset = 0.5 },
            },
        };
    }
}
