using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What Settings' code needs of its layout, free of XAML: its parts, the regions its code reads by ID, the check a
    /// plan must pass before Settings is drawn from it, the last-resort arrangement used when it can't be, and the
    /// regions the cursor moves between while Settings has the controller. The layout is the frame around the
    /// categories and their pages, below Settings' own head: the rail (or, in the hub layout, the tiles) and the page,
    /// which is the rows and the preview beside them. Each of the rail and the hub shows only in its own layout, as the
    /// player's setting picks it, so the layout places both.
    /// </summary>
    internal static class SettingsLayout
    {
        public const string Surface = "settings";

        /// <summary>The categories in a column (the rail layout), the page (rows and preview), and the categories as tiles (the hub layout).</summary>
        public const string Rail = "settings.rail", Page = "settings.page", Hub = "settings.hub";

        /// <summary>The regions' IDs, which Settings' code reads.</summary>
        public const string RailId = "rail", PageId = "page", HubId = "hub";

        /// <summary>The parts a Settings layout places.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Rail, Page, Hub };

        /// <summary>The region each part must be, by its ID.</summary>
        public static readonly IReadOnlyList<(string Part, string Id)> Regions = new[] { (Rail, RailId), (Page, PageId), (Hub, HubId) };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves Settings'
        /// variant for the load's device with Settings' own checks. A package with no <c>settings.json</c> inherits its base's.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What Settings' code needs beyond what the validator checks: every part placed exactly once (one left out would be
        /// missing from the screen), each the region with the ID the code knows it by, and the cursor starting on the rail
        /// (the hub layout opens on its tiles instead, which take the rail's place there).
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Array.Empty<string>(), "Settings'", problems);
            foreach (var node in plan.Root.DescendantsAndSelf())
                foreach (var (part, id) in Regions)
                    if (node.Type == "part" && node.Name == part && node.Id != id)
                        problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                            $"Settings' code finds \"{part}\" by the id \"{id}\". Give it that id."));
            if (plan.FocusStart != RailId)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"Settings starts on its categories: its \"focus\" needs \"start\": \"{RailId}\"."));
        }

        /// <summary>How many times each Settings part is placed in a plan.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Array.Empty<string>());

        /// <summary>
        /// Settings' regions for its own cursor, from its drawn plan. A region counts as showing while it can take the
        /// cursor: the rail only in the rail layout and the tiles only in the hub layout (where they are behind an open
        /// page, and B brings them back), and the page while <paramref name="pageTakesCursor"/> says so (the category has
        /// a row to focus or a body of its own: one whose rows can't be used keeps the cursor on the rail).
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan, bool hub, Func<bool> pageTakesCursor) =>
            FocusGraph.FromPlan(plan, showing: id => id switch
            {
                RailId => !hub,
                HubId => hub,
                PageId => pageTakesCursor(),
                _ => true,
            });

        /// <summary>
        /// Where <paramref name="move"/> takes the cursor from the region <paramref name="from"/>: the first of the move's
        /// targets that is showing and whose <c>when</c> holds, or null when it stays (Settings then does what it did
        /// with the press before: B on the categories closes it).
        /// </summary>
        public static string? Move(FocusGraph graph, string from, string move)
        {
            if (graph.Region(from) is not { } region || !region.Moves.TryGetValue(move, out var targets)) return null;
            for (int i = 0; i < targets.Count; i++)
                if (graph.Takes(targets[i])) return targets[i].Id;
            return null;
        }

        /// <summary>
        /// Settings as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so it
        /// looks and works as it does with it: in a column as wide as it needs, the rail, 236 wide and 18 from the page;
        /// the page, and the hub's tiles in its place, in the rest. Its regions, their moves and the start are the
        /// layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var back = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal)
            {
                ["left"] = new[] { new MoveTarget(RailId) },
                ["back"] = new[] { new MoveTarget(RailId), new MoveTarget(HubId) },
            };
            var root = new PlanNode("grid", At)
            {
                Columns = new[] { new PlanLength(PlanLengthKind.Auto, 1), new PlanLength(PlanLengthKind.Star, 1) },
                Children = new[]
                {
                    Region(Part(Rail, new PlanPlacement { Width = 236, Margin = new PlanThickness(0, 0, 18, 0) }), RailId, ("right", PageId)),
                    Region(Part(Page, new PlanPlacement { Column = 1 }), PageId) with { Moves = back },
                    Region(Part(Hub, new PlanPlacement { Column = 1 }), HubId),
                },
            };
            return Plan(Surface, root, RailId);
        }
    }
}
