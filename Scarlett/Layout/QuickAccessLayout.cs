using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What Quick access's card needs of its layout, free of XAML: its parts, the check a plan must pass before the card
    /// is drawn from it, and the last-resort arrangement used when it can't be. The layout arranges the inside of the card
    /// (beside a game or app, and over Home, alike); the card's panel itself, its width, its slide and the dim part over
    /// Home stay the card's code. As on the full menu, the page is the one region.
    /// </summary>
    internal static class QuickAccessLayout
    {
        public const string Surface = "quick-access";

        /// <summary>
        /// The tab strip (LB, the tabs' icons with their dot, RB), the page (the tab's rows), the Full menu row (beside a
        /// game or app, when it is offered; an empty place over Home) and the foot (the clock and battery beside the hints,
        /// under a hairline).
        /// </summary>
        public const string Tabs = "quickaccess.tabs", Page = "quickaccess.page", FullMenu = "quickaccess.fullMenu", Foot = "quickaccess.foot";

        /// <summary>The page's region: the one the card's cursor is on.</summary>
        public const string PageRegion = GameMenuLayout.PageRegion;

        /// <summary>The parts a Quick access layout places.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Tabs, Page, FullMenu, Foot };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the card's
        /// variant for the load's device with its own checks. A package with no <c>quickaccess.json</c> inherits its base's. The plan is
        /// null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What the card's code needs beyond what the validator checks: every part placed exactly once, the page the one
        /// region, with the ID <see cref="PageRegion"/>, and the cursor starting on it.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Array.Empty<string>(), "Quick access's", problems);
            GameMenuLayout.CheckOneRegion(plan, Page, PageRegion, "Quick access's", problems);
        }

        /// <summary>How many times each part is placed in a plan.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Array.Empty<string>());

        /// <summary>
        /// The card's inside as Scarlett Default's layout arranges it, written in code for when that layout can't be used:
        /// in rows, the tab strip (10 over the page), the page in the rest, the Full menu row and the foot (12 under what
        /// is above it). Its padding stays the card's (the <c>gameMenu.sidebarInset</c> token at the sides). The page is
        /// the one region and where the cursor starts. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var auto = new PlanLength(PlanLengthKind.Auto, 1);
            var root = new PlanNode("grid", At)
            {
                Rows = new[] { auto, new PlanLength(PlanLengthKind.Star, 1), auto, auto },
                Children = new[]
                {
                    Part(Tabs, new PlanPlacement { Margin = new PlanThickness(0, 0, 0, 10) }),
                    Region(Part(Page, new PlanPlacement { Row = 1 }), PageRegion),
                    Part(FullMenu, new PlanPlacement { Row = 2 }),
                    Part(Foot, new PlanPlacement { Row = 3, Margin = new PlanThickness(0, 12, 0, 0) }),
                },
            };
            return Plan(Surface, root, PageRegion);
        }
    }
}
