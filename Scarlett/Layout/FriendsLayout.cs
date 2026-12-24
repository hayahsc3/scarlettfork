using System;
using System.Collections.Generic;
using System.Linq;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the Friends tab's code needs of its layout, free of XAML: its parts, the region its code reads by ID, the check
    /// a plan must pass before the tab is drawn from it, the last-resort arrangement used when it can't be, and the
    /// regions it gives the one cursor.
    /// </summary>
    internal static class FriendsLayout
    {
        public const string Surface = "friends";

        /// <summary>
        /// The service chips above the list, the list itself (its sections, rows and scrolling) and the panel beside it
        /// with the picked friend's game and who they are, or the message while nobody is picked.
        /// </summary>
        public const string Filters = "friends.filters", List = "friends.list", Spotlight = "friends.spotlight";

        /// <summary>
        /// The page's name and how many friends are playing and online. A layout may leave it out: it came after the
        /// others, and themes made before it have no place for it.
        /// </summary>
        public const string Title = "friends.title";

        /// <summary>The parts a Friends layout must place.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Filters, List, Spotlight };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the
        /// Friends tab's variant for the load's device with its own checks. A package with no <c>friends.json</c> inherits its base's.
        /// The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What the tab's code needs beyond what the validator checks: every part but the title placed exactly once (one left
        /// out would be missing from the screen), the title at most once, the list the region the shell's code knows as the content
        /// (<see cref="ScreenRegions.Main"/>), and the cursor starting there.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Array.Empty<string>(), "The Friends tab's", problems);
            var titles = plan.Root.DescendantsAndSelf().Where(n => n.Type == "part" && n.Name == Title).ToList();
            if (titles.Count > 1)
                problems.Add(LayoutProblem.Error(plan.File, titles[1].Path + ".name", $"\"{Title}\" is placed {titles.Count} times. The Friends tab has one: place it once, or leave it out."));
            foreach (var node in plan.Root.DescendantsAndSelf())
                if (node.Type == "part" && node.Name == List && node.Id != ScreenRegions.Main)
                    problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                        $"The Friends tab's code finds its list by the id \"{ScreenRegions.Main}\". Give it that id."));
            if (plan.FocusStart != ScreenRegions.Main)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"The Friends tab starts on its list: its \"focus\" needs \"start\": \"{ScreenRegions.Main}\"."));
        }

        /// <summary>How many times each Friends part is placed in a plan, by name.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Array.Empty<string>());

        /// <summary>
        /// The tab's regions for the one cursor, from its plan: the list, where it starts. Scarlett Default's names no
        /// move from it, so Up from the top of the list goes on to the header, and nothing else leaves it.
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan) => FocusGraph.FromPlan(plan);

        /// <summary>
        /// The tab as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so it looks
        /// and works as it does with it: a row as tall as it needs, with the title and, at its right end, the chips; 14 under
        /// it the list in a 380-pixel column, 16 from the panel, which has the rest. Its region, carried actions and start are the
        /// layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var root = new PlanNode("grid", At)
            {
                Rows = new[] { new PlanLength(PlanLengthKind.Auto, 1), new PlanLength(PlanLengthKind.Star, 1) },
                RowSpacing = 14,
                Children = new[]
                {
                    new PlanNode("grid", At)
                    {
                        Columns = new[] { new PlanLength(PlanLengthKind.Star, 1), new PlanLength(PlanLengthKind.Auto, 1) },
                        ColumnSpacing = 16,
                        Children = new[]
                        {
                            Part(Title, new PlanPlacement { AlignY = PlanAlignY.Center }),
                            Part(Filters, new PlanPlacement { Column = 1, AlignY = PlanAlignY.Center }),
                        },
                    },
                    new PlanNode("grid", At)
                    {
                        Placement = new PlanPlacement { Row = 1 },
                        Columns = new[] { new PlanLength(PlanLengthKind.Pixels, 380), new PlanLength(PlanLengthKind.Star, 1) },
                        ColumnSpacing = 16,
                        Children = new[]
                        {
                            Region(Part(List), ScreenRegions.Main),
                            Part(Spotlight, new PlanPlacement { Column = 1 }),
                        },
                    },
                },
            };
            return Plan(Surface, root, ScreenRegions.Main);
        }
    }
}
