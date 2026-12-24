using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What Game Pass's code needs of its layout, free of XAML: its parts and smart primitives, the regions its code reads
    /// by ID, the check a plan must pass before Game Pass is drawn from it, the last-resort arrangement used when it can't
    /// be, and the regions it gives the one cursor.
    /// </summary>
    internal static class GamePassLayout
    {
        public const string Surface = "game-pass";

        /// <summary>
        /// The title, the count beside it, the All games button, the search results' grid (in the shelves' place while
        /// something is searched) and the loading spinner over the whole tab.
        /// </summary>
        public const string Title = "gamepass.title", Count = "gamepass.count", AllGames = "gamepass.allGames", Results = "gamepass.results",
            Loading = "gamepass.loading";

        /// <summary>Game Pass's own controls that its layout places as smart primitives, by node type.</summary>
        public const string Search = "searchBar", Shelves = "shelves";

        /// <summary>The parts a Game Pass layout places.</summary>
        public static readonly IReadOnlyList<string> Parts = new[] { Title, Count, AllGames, Results, Loading };

        /// <summary>The smart primitives a Game Pass layout places, each Game Pass's own control.</summary>
        public static readonly IReadOnlyList<string> Smart = new[] { Search, Shelves };

        /// <summary>
        /// The region each smart primitive must be, by its ID: the shell's code knows the shelves as the content Game Pass
        /// starts on (<see cref="ScreenRegions.Main"/>) and the search bar (<see cref="ScreenRegions.Search"/>) by these.
        /// </summary>
        public static readonly IReadOnlyList<(string Type, string Id)> Regions = new[]
        {
            (Shelves, ScreenRegions.Main), (Search, ScreenRegions.Search),
        };

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves Game Pass's
        /// variant for the load's device with Game Pass's own checks. A package with no <c>game-pass.json</c> inherits its base's. The
        /// plan is null when anything is an error.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What Game Pass's code needs beyond what the validator checks: every part and smart primitive placed exactly once
        /// (one left out would be missing from the screen), each smart primitive the region with the ID the shell's code
        /// knows it by, and the cursor starting on the shelves.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Smart, "Game Pass's", problems);
            foreach (var node in plan.Root.DescendantsAndSelf())
                foreach (var (type, id) in Regions)
                    if (node.Type == type && node.Id != id)
                        problems.Add(LayoutProblem.Error(plan.File, node.Path + ".id",
                            $"Game Pass's code finds its \"{type}\" by the id \"{id}\". Give it that id."));
            if (plan.FocusStart != ScreenRegions.Main)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"Game Pass starts on its shelves: its \"focus\" needs \"start\": \"{ScreenRegions.Main}\"."));
        }

        /// <summary>How many times each Game Pass part and smart primitive is placed in a plan, by name or node type.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>
        /// Game Pass's regions for the one cursor, from its drawn plan: the shelves (where it starts, and where the cursor
        /// stays while the search results show in their place) and the search bar above them, which always shows.
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan) => FocusGraph.FromPlan(plan);

        /// <summary>
        /// Game Pass as Scarlett Default's layout arranges it, written in code for when that layout can't be used, so it
        /// looks and works as it does with it: a row 44 high over the shelves, 10 apart; in that row, in columns of what is
        /// left, what it needs and 360, 18 apart, the title and the count (a row of them, 12 apart, the title centred down
        /// it), All games (centred down the row) and the search bar, 360 wide; the search results in the shelves' place;
        /// and the loading spinner in the middle of both rows. Its regions, their moves and actions and the start are the
        /// layout's too. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            static PlanLength Px(double pixels) => new(PlanLengthKind.Pixels, pixels);
            static PlanLength Star(double share) => new(PlanLengthKind.Star, share);
            static Dictionary<string, string> Binds(params (string Property, string Value)[] binds)
            {
                var named = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (property, value) in binds) named[property] = value;
                return named;
            }
            var root = new PlanNode("grid", At)
            {
                Rows = new[] { Px(44), Star(1) },
                RowSpacing = 10,
                Children = new[]
                {
                    new PlanNode("grid", At)
                    {
                        Columns = new[] { Star(1), new PlanLength(PlanLengthKind.Auto, 1), Px(360) },
                        ColumnSpacing = 18,
                        Children = new[]
                        {
                            new PlanNode("grid", At)
                            {
                                Columns = new[] { new PlanLength(PlanLengthKind.Auto, 1), Star(1) },
                                ColumnSpacing = 12,
                                Children = new[] { Part(Title, new PlanPlacement { AlignY = PlanAlignY.Center }), Part(Count, new PlanPlacement { Column = 1 }) },
                            },
                            Part(AllGames, new PlanPlacement { Column = 1, AlignY = PlanAlignY.Center }),
                            Region(Supplied(Search, new PlanPlacement { Column = 2, Width = 360 }),
                                ScreenRegions.Search, ("down", ScreenRegions.Main), ("back", ScreenRegions.Main)) with
                            {
                                Binds = Binds(("typed", "gamepass.search")),
                            },
                        },
                    },
                    Region(Supplied(Shelves, new PlanPlacement { Row = 1 }), ScreenRegions.Main, ("up", ScreenRegions.Search)) with
                    {
                        Binds = Binds(("items", "gamepass.shelves"), ("activate", "gamepass.open"), ("x", "gamepass.all")),
                    },
                    Part(Results, new PlanPlacement { Row = 1 }),
                    Part(Loading, new PlanPlacement { RowSpan = 2, AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center }),
                },
            };
            return Plan(Surface, root, ScreenRegions.Main);
        }
    }
}
