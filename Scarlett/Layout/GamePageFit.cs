using System;
using System.Linq;

namespace Scarlett.Layout
{
    /// <summary>
    /// How the game page fits its height, free of XAML. The page is designed for a screen 720 high: the title and the
    /// buttons are placed from the top, the Performance strip with the description and the media from the bottom. On a
    /// shorter page (a larger Interface size: 720 is 655 at 110% and 576 at 125%) the two would meet, so the page gives
    /// up what it is short by as Home does (HomeSurface.FitHero): first the space above the title, then the gap between
    /// the title and the buttons, then logo height, and last the description and the media. A page too short even then
    /// goes without the strip. GamePageSurface.Performance applies it. Linked into the tests.
    /// </summary>
    /// <param name="TitleTop">The title block's place from the top.</param>
    /// <param name="ButtonsTop">The buttons' place from the top.</param>
    /// <param name="DownloadTop">The download's, which stands in the buttons' place.</param>
    /// <param name="LogoHeight">The tallest the logo gets; a title without one takes two lines in it.</param>
    /// <param name="DescriptionHeight">The description's height (it scrolls).</param>
    /// <param name="MediaScale">The media thumbnails' share of their size.</param>
    /// <param name="StripFits">There is room for the Performance strip (true when it wasn't asked for).</param>
    internal sealed record GamePageFit(double TitleTop, double ButtonsTop, double DownloadTop, double LogoHeight,
        double DescriptionHeight, double MediaScale, bool StripFits)
    {
        /// <summary>Where a layout puts the page's parts: the title, buttons and download from the top, the rest from the bottom.</summary>
        internal sealed record Places(double Title, double Buttons, double Download, double Bottom, double Spacing);

        // The parts' heights as ShellPage.xaml has them.
        internal const double Logo = 130, Description = 118, ThumbHeight = 99, ButtonsHeight = 54, DownloadHeight = 100;
        /// <summary>The title block without the logo: the chips (26) and the status line (21), each 12 from it.</summary>
        internal const double AroundLogo = 71;
        /// <summary>The label over the description or the media (16) and the space under it (8).</summary>
        internal const double Label = 24;
        /// <summary>A thumbnail's frame and the room around the row of them.</summary>
        internal const double AroundThumb = 14;

        /// <summary>
        /// A page shorter than this (the Ally's 720) gives the strip room from the description and the media while it shows:
        /// the description this tall, the thumbnails at this share of their size.
        /// </summary>
        internal const double ShortPage = 780, ShortDescription = 86, ShortMedia = 0.78;

        /// <summary>The least room between the buttons and what is under them, and the least on a page with nothing left to give.</summary>
        internal const double Gap = 16, LeastGap = 8;
        /// <summary>What each part keeps: Back above the title, the space under the title, a small logo, two lines of the description.</summary>
        internal const double LeastTitleTop = 72, LeastUnderTitle = 12, LeastLogo = 72, LeastDetails = 54;

        /// <summary>
        /// The page at this height, with a Performance strip <paramref name="strip"/> tall (0: none) and either its buttons
        /// or a download. <paramref name="places"/> null (a theme's own arrangement): only the description and the media give.
        /// </summary>
        internal static GamePageFit For(Places? places, double height, double strip, bool downloading)
        {
            bool tight = strip > 0 && height < ShortPage;
            if (places == null) return new(0, 0, 0, Logo, tight ? ShortDescription : Description, tight ? ShortMedia : 1, true);

            double controls = downloading ? places.Download : places.Buttons;
            double above = strip > 0 ? strip + places.Spacing : 0;
            double room = height - places.Bottom - controls - (downloading ? DownloadHeight : ButtonsHeight) - Gap;
            tight |= above + Details(Description, 1) > room;
            double shortBy = tight ? Math.Max(0, above + Details(ShortDescription, ShortMedia) - room) : 0;

            double Give(double most)
            {
                double given = Math.Min(shortBy, Math.Max(0, most));
                shortBy -= given;
                return given;
            }
            double fromTop = Give(places.Title - LeastTitleTop);
            double fromUnder = Give(controls - (places.Title + AroundLogo + Logo) - LeastUnderTitle);
            double fromLogo = Give(Logo - LeastLogo);
            double up = fromTop + fromUnder + fromLogo;

            // What the description or the media take under their label, the taller of the two.
            double details = Details(ShortDescription, ShortMedia) - Label;
            if (strip > 0 && shortBy > details - LeastDetails + Gap - LeastGap)
                return For(places, height, 0, downloading) with { StripFits = false };
            details = Math.Max(LeastDetails, details - shortBy);
            return new(places.Title - fromTop, places.Buttons - up, places.Download - up, Logo - fromLogo,
                tight ? Math.Min(ShortDescription, details) : Description,
                tight ? Math.Min(ShortMedia, (details - AroundThumb) / ThumbHeight) : 1, true);
        }

        /// <summary>How tall the description and the media are side by side, with their labels.</summary>
        internal static double Details(double description, double mediaScale) =>
            Label + Math.Max(description, ThumbHeight * mediaScale + AroundThumb);

        /// <summary>
        /// A layout's places, when it arranges the page as Scarlett Default does: the title, the buttons and the download
        /// each placed from the top of the page, the description and the media (with the strip, if it has one) in one stack
        /// from the bottom. Null for any other: its parts stay where it puts them.
        /// </summary>
        internal static Places? PlacesOf(LayoutPlan plan)
        {
            var root = plan.Root;
            if (root.Type != "layer" || root.Padding != null || root.When != null || root.Placement != PlanPlacement.None) return null;
            // A part with a "when" is drawn in a frame that takes its place, so moving the part itself would add to it.
            double? Top(string part) => root.Children.FirstOrDefault(n => n.Type == "part" && n.Name == part) is { When: null } node
                && node.Placement is { AlignY: PlanAlignY.Top, Margin: PlanThickness margin } ? margin.Top : null;
            if (Top(GamePageLayout.Title) is not double title || Top(GamePageLayout.Buttons) is not double buttons
                || Top(GamePageLayout.Download) is not double download) return null;
            bool Holds(PlanNode node, string part) => node.DescendantsAndSelf().Any(n => n.Type == "part" && n.Name == part);
            var bottom = root.Children.FirstOrDefault(n => n.Type == "stack" && n.Orientation is null or PlanOrientation.Vertical
                && Holds(n, GamePageLayout.Description) && Holds(n, GamePageLayout.Media));
            if (bottom?.Placement is not { AlignY: PlanAlignY.Bottom, Margin: PlanThickness foot }) return null;
            if (GamePageLayout.PlacesPerformance(plan) && !Holds(bottom, GamePageLayout.Performance)) return null;
            return new Places(title, buttons, download, foot.Bottom, bottom.Spacing ?? 0);
        }
    }
}
