using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the Library's code needs of its layout, free of XAML: its parts and smart primitives, the regions its code
    /// reads by ID, the check a plan must pass before the Library is drawn from it, the last-resort arrangement used when
    /// it can't be, and the regions it gives the one cursor.
    /// </summary>
    internal static class LibraryLayout
    {
        public const string Surface = "library";

        /// <summary>The count above the grid, X Sort and filter beside the search bar, and Downloads' list in the grid's place.</summary>
        public const string Count = "library.count", Sort = "library.sort", Downloads = "library.downloads";

        /// <summary>The Library's own controls that its layout places as smart primitives, by node type.</summary>
        public const string Rail = "rail", Search = "searchBar", Grid = "coverGrid";

        /// <summary>The parts a Library layout places.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Count, Sort, Downloads };

        /// <summary>The smart primitives a Library layout places, each the Library's own control.</summary>
        public static readonly IReadOnlyList<string> Smart = new[] { Rail, Search, Grid };

        /// <summary>
        /// The region each smart primitive must be, by its ID: the shell's code knows the grid as the content the Library
        /// starts on (<see cref="ScreenRegions.Main"/>), the search bar (<see cref="ScreenRegions.Search"/>) and the rail
        /// (<see cref="ScreenRegions.Rail"/>) by these.
        /// </summary>
        public static readonly IReadOnlyList<(string Type, string Id)> Regions = new[]
        {
            (Grid, ScreenRegions.Main), (Search, ScreenRegions.Search), (Rail, ScreenRegions.Rail),
        };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the
        /// Library's variant for the load's device with the Library's own checks. A package with no <c>library.json</c> inherits its
        /// base's. The plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What the Library's code needs beyond what the validator checks: every part and smart primitive placed exactly
        /// once (one left out would be missing from the screen), each smart primitive the region with the ID the shell's
        /// code knows it by, and the cursor starting on the grid.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Smart, "The Library's", problems);
            foreach (var node in plan.Root.DescendantsAndSelf())
                foreach (var (type, id) in Regions)
                    if (node.Type == type && node.Id != id)
                        problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                            $"The Library's code finds its \"{type}\" by the id \"{id}\". Give it that id."));
            if (plan.FocusStart != ScreenRegions.Main)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"The Library starts on its grid: its \"focus\" needs \"start\": \"{ScreenRegions.Main}\"."));
        }

        /// <summary>How many times each Library part and smart primitive is placed in a plan, by name or node type.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>
        /// The Library's regions for the one cursor, from its drawn plan: the grid (where it starts), the search bar above
        /// it, which counts as showing only while <paramref name="searchShowing"/> says so (it hides in Downloads, and Up
        /// from the grid then goes on to the header), and the rail on its left.
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan, Func<bool> searchShowing) =>
            FocusGraph.FromPlan(plan, showing: id => id != ScreenRegions.Search || searchShowing());

        /// <summary>
        /// The Library as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so it
        /// looks and works as it does with it: the rail in a 190-pixel column, 32 from the rest; above the grid, in a row
        /// of its own 10 over it with 6 of padding at each side, the count, the search bar (at most 420 wide, 12 in at
        /// each side) and X Sort and filter at the right, in columns of one share, two shares and what it needs; the grid
        /// and Downloads' list in the same place below. Its regions, their moves and actions and the start are the
        /// layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            static PlanLength Star(double share) => new(PlanLengthKind.Star, share);
            static Dictionary<string, string> Binds(params (string Property, string Value)[] binds)
            {
                var named = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (property, value) in binds) named[property] = value;
                return named;
            }
            var root = new PlanNode("grid", At)
            {
                Columns = new[] { new PlanLength(PlanLengthKind.Pixels, 190), Star(1) },
                ColumnSpacing = 32,
                Children = new[]
                {
                    Region(Supplied(Rail), ScreenRegions.Rail, ("right", ScreenRegions.Main), ("back", ScreenRegions.Main)) with
                    {
                        Binds = Binds(("items", "library.sections"), ("selected", "library.section"),
                            ("previous", "library.section.previous"), ("next", "library.section.next")),
                    },
                    new PlanNode("grid", At)
                    {
                        Placement = new PlanPlacement { Column = 1 },
                        Rows = new[] { new PlanLength(PlanLengthKind.Auto, 1), Star(1) },
                        RowSpacing = 10,
                        Children = new[]
                        {
                            new PlanNode("grid", At)
                            {
                                Columns = new[] { Star(1), Star(2), new PlanLength(PlanLengthKind.Auto, 1) },
                                Padding = new PlanThickness(6, 0, 6, 0),
                                Children = new[]
                                {
                                    Part(Count),
                                    Region(Supplied(Search, new PlanPlacement { Column = 1, MaxWidth = 420, Margin = new PlanThickness(12, 0, 12, 0) }),
                                        ScreenRegions.Search, ("down", ScreenRegions.Main), ("back", ScreenRegions.Main)) with
                                    {
                                        Binds = Binds(("typed", "library.search")),
                                    },
                                    Part(Sort, new PlanPlacement { Column = 2, AlignX = PlanAlignX.Right }),
                                },
                            },
                            Region(Supplied(Grid, new PlanPlacement { Row = 1 }), ScreenRegions.Main, ("up", ScreenRegions.Search), ("left", ScreenRegions.Rail)) with
                            {
                                Binds = Binds(("items", "library.tiles"), ("activate", "library.open"), ("x", "library.sort.set")),
                            },
                            Part(Downloads, new PlanPlacement { Row = 1 }),
                        },
                    },
                },
            };
            return Plan(Surface, root, ScreenRegions.Main);
        }
    }
}
