using System;

namespace Scarlett.Services
{
    /// <summary>
    /// How tall a game's banner (its wide background art) is drawn across the top of a screen, and how it fades out
    /// below (BannerFit.Fade.cs): Home, the game page with its loading screen, and the Quick Resume screen all show
    /// it the same way. A banner is about three times as wide as it is high, so stretched over a whole screen it
    /// would show only its middle, zoomed in.
    /// </summary>
    public static partial class BannerFit
    {
        // On the 16:9 design (1280 × 720) both give the same height, 490: the banner ends a quarter of the way into
        // Home's game row, which sits a fixed 284 above the bottom of the screen (52 below it, 232 for the row).
        private const double OfWidth = 0.383, FromBottom = 230;
        private const double MostOfHeight = 0.86;

        /// <summary>
        /// The banner's height on a screen of this size. It follows the width, so the art shows whole. A screen
        /// taller than 16:9 (16:10, 4:3) would leave it ending above the game row, which keeps its size and its
        /// place at the bottom: there it keeps its distance from the bottom instead and gives up a little at the
        /// sides. On a very wide screen it would be taller than the screen itself: there it stops short, so its
        /// faded lower edge stays in view.
        /// </summary>
        internal static double Height(double width, double height) =>
            Math.Round(Math.Min(Math.Max(width * OfWidth, height - FromBottom), height * MostOfHeight));
    }
}
