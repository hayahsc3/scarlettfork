using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Holds Scarlett Default's Home layout to today's Home: the numbers ShellPage.xaml had before Home was drawn from
    /// the layout, in the same containers and order, with every part and the row placed once and no problems.
    /// </summary>
    public sealed class HomeLayoutTests
    {
        private static LayoutPlan DefaultHome()
        {
            var result = HomeLayout.Build(new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()));
            Assert.Empty(result.Problems.Select(p => p.ToString()));
            Assert.NotNull(result.Plan);
            return result.Plan!;
        }

        private static PlanNode Part(PlanNode parent, int index, string name)
        {
            var node = parent.Children[index];
            Assert.Equal(("part", name), (node.Type, node.Name));
            Assert.Empty(node.Children);
            return node;
        }

        [Fact]
        public void ScarlettDefaultsHomeLoadsValidatesAndResolvesWithNoProblems()
        {
            var plan = DefaultHome();
            Assert.Equal("layouts/home.json", plan.File);
            Assert.Equal(("home", "default"), (plan.Surface, plan.Variant));
        }

        [Fact]
        public void EveryHomePartAndTheRowArePlacedExactlyOnce()
        {
            var placed = HomeLayout.Placed(DefaultHome());
            Assert.Equal(HomeLayout.Parts.Count + 1, placed.Count);
            Assert.Equal(0, placed[HomeLayout.Media]);
            Assert.All(placed.Where(kv => kv.Key != HomeLayout.Media), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times"));
            // The last-resort arrangement places them all once too.
            var fallback = HomeLayout.Placed(HomeLayout.LastResort());
            Assert.Equal(0, fallback[HomeLayout.Media]);
            Assert.All(fallback.Where(kv => kv.Key != HomeLayout.Media), kv => Assert.True(kv.Value == 1, $"{kv.Key} is placed {kv.Value} times as a last resort"));
        }

        [Fact]
        public void HomeIsArrangedAsTodaysXamlWas()
        {
            var root = DefaultHome().Root;

            // HomeView: one cell, back to front the panel, the hero, the bottom stack and the empty text.
            Assert.Equal("layer", root.Type);
            Assert.Equal(PlanPlacement.None, root.Placement);
            Assert.Equal(4, root.Children.Count);

            // The Quick Resume panel: top right, 0,92,48,0, 360 wide.
            var dock = Part(root, 0, "home.quickResume.dock");
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Top, Margin = new PlanThickness(0, 92, 48, 0), Width = 360 },
                dock.Placement);

            // The hero: a vertical stack (StackPanel's default) at the top left, 64,124,0,0, 700 wide, 12 apart.
            var hero = root.Children[1];
            Assert.Equal(("stack", HomeLayout.HeroStack), (hero.Type, hero.Id));
            Assert.Null(hero.Orientation);
            Assert.Equal(12.0, hero.Spacing!.Value);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Left, AlignY = PlanAlignY.Top, Margin = new PlanThickness(64, 124, 0, 0), Width = 700 },
                hero.Placement);
            Assert.Equal(5, hero.Children.Count);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Left }, Part(hero, 0, "home.hero.source").Placement);
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Left }, Part(hero, 1, "home.hero.title").Placement);
            Assert.Equal(PlanPlacement.None, Part(hero, 2, "home.hero.meta").Placement);
            Assert.Equal(PlanPlacement.None, Part(hero, 3, "home.hero.friends").Placement);

            // The buttons' row: horizontal, 12 apart, 0,6,0,0; the buttons, then the stats 6,0,0,0 and centred vertically.
            var buttonsRow = hero.Children[4];
            Assert.Equal("stack", buttonsRow.Type);
            Assert.Equal(PlanOrientation.Horizontal, buttonsRow.Orientation);
            Assert.Equal(12.0, buttonsRow.Spacing!.Value);
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(0, 6, 0, 0) }, buttonsRow.Placement);
            Assert.Equal(2, buttonsRow.Children.Count);
            Assert.Equal(PlanPlacement.None, Part(buttonsRow, 0, "home.hero.buttons").Placement);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Center, Margin = new PlanThickness(6, 0, 0, 0) }, Part(buttonsRow, 1, "home.hero.stats").Placement);

            // The bottom stack: vertical, at the bottom (stretched across), 0,0,0,52, 10 apart.
            var bottom = root.Children[2];
            Assert.Equal("stack", bottom.Type);
            Assert.Null(bottom.Orientation);
            Assert.Equal(10.0, bottom.Spacing!.Value);
            Assert.Equal(new PlanPlacement { AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(0, 0, 0, 52) }, bottom.Placement);
            Assert.Equal(3, bottom.Children.Count);
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(64, 0, 0, 6) }, Part(bottom, 0, "home.quickResume.strip").Placement);
            Assert.Equal(new PlanPlacement { Margin = new PlanThickness(64, 0, 0, 0) }, Part(bottom, 1, "home.jumpLabel").Placement);
            var row = bottom.Children[2];
            Assert.Equal(("carousel", "row"), (row.Type, row.Id));
            Assert.Equal(new PlanPlacement { Height = 232 }, row.Placement);
            Assert.Null(row.FocusAnchor);
            Assert.False(row.ShowFocusTitle);
            Assert.Equal(PlanRowLabels.Top, row.QuickResumeLabels);

            // The empty text, centred.
            Assert.Equal(new PlanPlacement { AlignX = PlanAlignX.Center, AlignY = PlanAlignY.Center }, Part(root, 3, "home.empty").Placement);

            // Nothing else sets a grid's rows or columns.
            Assert.All(root.DescendantsAndSelf(), n => Assert.True(n.Rows == null && n.Columns == null && n.RowSpacing == null && n.ColumnSpacing == null));
        }

        /// <summary>A move's targets as the tests write them: "buttons", or "buttons?home.on-game" for one with a <c>when</c>.</summary>
        internal static string[] Targets(IReadOnlyList<MoveTarget> targets) =>
            targets.Select(t => t.When is { } when ? $"{t.Id}?{(when.Not ? "!" : "")}{when.Feed}{(when.Is != null ? "=" + when.Is.Text : "")}" : t.Id).ToArray();

        [Fact]
        public void TheNamedMovesAreAsWritten()
        {
            var package = new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder());
            var theme = ThemeLoader.Load(package, _ => package).Theme!;
            var root = theme.Layouts["home"].Variants["default"];
            var nodes = root.DescendantsAndSelf().Where(n => n.Id != null).ToDictionary(n => n.Id!);

            Assert.Equal("row", root.FocusStart);
            // Coming down (or back with B) from the header: the hero's buttons while the hero shows a game, otherwise the row.
            Assert.Equal(new[] { "down", "back" }, root.FocusEnter.Keys);
            Assert.Equal(new[] { "buttons?home.hero", "row" }, Targets(root.FocusEnter["down"]));
            Assert.Equal(new[] { "buttons?home.hero", "row" }, Targets(root.FocusEnter["back"]));
            // Up from the row: the strip when it shows, otherwise the hero's buttons while the row's pick is a game.
            Assert.Equal(new[] { "strip", "buttons?home.on-game" }, Targets(nodes["row"].Moves["up"]));
            // Down from the buttons: the strip when it shows, otherwise the row; Right: the panel, when it shows; B: the row.
            Assert.Equal(new[] { "strip", "row" }, Targets(nodes["buttons"].Moves["down"]));
            Assert.Equal(new[] { "dock" }, Targets(nodes["buttons"].Moves["right"]));
            Assert.Equal(new[] { "row" }, Targets(nodes["buttons"].Moves["back"]));
            // The strip: Up to the buttons while the row's pick is a game, Down and B to the row.
            Assert.Equal(new[] { "buttons?home.on-game" }, Targets(nodes["strip"].Moves["up"]));
            Assert.Equal(new[] { "row" }, Targets(nodes["strip"].Moves["down"]));
            Assert.Equal(new[] { "row" }, Targets(nodes["strip"].Moves["back"]));
            // The panel: Left to the buttons, Down past its last card and B to the row.
            Assert.Equal(new[] { "buttons" }, Targets(nodes["dock"].Moves["left"]));
            Assert.Equal(new[] { "row" }, Targets(nodes["dock"].Moves["down"]));
            Assert.Equal(new[] { "row" }, Targets(nodes["dock"].Moves["back"]));
            // Up from the top goes on from the frame's content to the header, which isn't in Home's layout.
            Assert.False(nodes["buttons"].Moves.ContainsKey("up"));
            Assert.False(nodes["dock"].Moves.ContainsKey("up"));
            Assert.DoesNotContain(root.DescendantsAndSelf(), node => node.Type == "part" && node.Name == HomeLayout.Media);
        }

        [Fact]
        public void MediaNavigationIsAddedOnlyWhenTheOptionalPartIsPresent()
        {
            var defaultPlan = DefaultHome();
            var defaultRegions = new HomeRegions(HomeLayout.WithMediaNavigation(defaultPlan));
            Assert.Null(defaultRegions.Media);
            Assert.Equal(defaultPlan.Regions.Select(r => r.Moves), HomeLayout.WithMediaNavigation(defaultPlan).Regions.Select(r => r.Moves));

            var media = new PlanNode("part", "$.media")
            {
                Id = "media",
                Name = HomeLayout.Media,
                TakesCursor = true,
            };
            var root = defaultPlan.Root with { Children = defaultPlan.Root.Children.Append(media).ToArray() };
            var plan = defaultPlan with
            {
                Root = root,
                Regions = LayoutResolver.RegionsOf(root, LayoutCatalog.Surfaces[HomeLayout.Surface]),
            };
            var routed = HomeLayout.WithMediaNavigation(plan);
            var regions = new HomeRegions(routed);
            Assert.Equal("media", regions.Media);
            var graph = FocusGraph.FromPlan(routed, start: regions.Main);
            var manager = new FocusManager(new FocusGraph(Enumerable.Empty<FocusRegion>(), null));
            manager.Show(graph);
            var buttonsDown = manager.Find(new FocusSpot(false, regions.Buttons!), FocusManager.Down);
            Assert.Equal("media", buttonsDown?.Region);
            Assert.Equal(regions.Buttons, manager.Find(new FocusSpot(false, regions.Media!), FocusManager.Up)?.Region);
            Assert.Equal(regions.Buttons, manager.Find(new FocusSpot(false, regions.Media!), FocusManager.Left)?.Region);
            // Quick Resume's strip lies between the media and the row, so both ways pass it while it shows.
            Assert.Equal(regions.Strip, manager.Find(new FocusSpot(false, regions.Media!), FocusManager.Down)?.Region);
            Assert.Equal(regions.Strip, manager.Find(new FocusSpot(false, regions.Main!), FocusManager.Up)?.Region);
            Assert.Equal("media", manager.Find(new FocusSpot(false, regions.Strip!), FocusManager.Up)?.Region);
            Assert.Equal(regions.Main, manager.Find(new FocusSpot(false, regions.Media!), FocusManager.Right)?.Region);
            Assert.Equal(regions.Main, manager.Find(new FocusSpot(false, regions.Media!), FocusManager.Back)?.Region);

            var noStrip = new FocusManager(new FocusGraph(Enumerable.Empty<FocusRegion>(), null));
            noStrip.Show(FocusGraph.FromPlan(routed, start: regions.Main, showing: id => id != regions.Strip));
            Assert.Equal(regions.Main, noStrip.Find(new FocusSpot(false, regions.Media!), FocusManager.Down)?.Region);
            Assert.Equal("media", noStrip.Find(new FocusSpot(false, regions.Main!), FocusManager.Up)?.Region);

            var hiddenGraph = FocusGraph.FromPlan(routed, start: regions.Main, showing: id => id != regions.Media && id != regions.Strip);
            var hiddenManager = new FocusManager(new FocusGraph(Enumerable.Empty<FocusRegion>(), null));
            hiddenManager.Show(hiddenGraph);
            Assert.Equal(regions.Main, hiddenManager.Find(new FocusSpot(false, regions.Buttons!), FocusManager.Down)?.Region);
        }

        [Fact]
        public void ALayoutThatPlacesTheMediaItselfKeepsItsOwnRoutes()
        {
            var defaultPlan = DefaultHome();
            var media = new PlanNode("part", "$.media")
            {
                Id = "media", Name = HomeLayout.Media, TakesCursor = true,
                Moves = new Dictionary<string, IReadOnlyList<MoveTarget>> { ["up"] = new[] { new MoveTarget("row") } },
            };
            PlanNode WithDown(PlanNode node) => node with
            {
                Moves = node.Id != "row" ? node.Moves
                    : new Dictionary<string, IReadOnlyList<MoveTarget>>(node.Moves) { ["down"] = new[] { new MoveTarget("media") } },
                Children = node.Children.Select(WithDown).ToArray(),
            };
            var root = WithDown(defaultPlan.Root);
            root = root with { Children = root.Children.Append(media).ToArray() };
            var plan = defaultPlan with { Root = root, Regions = LayoutResolver.RegionsOf(root, LayoutCatalog.Surfaces[HomeLayout.Surface]) };

            var moves = HomeLayout.WithMediaNavigation(plan).Regions.ToDictionary(r => r.Id!, r => r.Moves);
            var before = plan.Regions.ToDictionary(r => r.Id!, r => r.Moves);
            Assert.Equal(before["row"]["up"], moves["row"]["up"]);
            Assert.Equal(before["buttons"]["down"], moves["buttons"]["down"]);
            Assert.Equal("row", Assert.Single(moves["media"]["up"]).Id);
            Assert.Equal("row", Assert.Single(moves["media"]["back"]).Id);
        }

        [Theory]
        [InlineData(PadButton.Left, "previous")]
        [InlineData(PadButton.Right, "next")]
        [InlineData(PadButton.A, "open")]
        [InlineData(PadButton.Up, null)]
        [InlineData(PadButton.Down, null)]
        [InlineData(PadButton.B, null)]
        [InlineData(PadButton.X, null)]
        public void APressOnTheMediaStripRunsItsOwnAction(PadButton press, string? expected)
        {
            var media = new PlanNode("part", "$.media") { Id = "media", Name = HomeLayout.Media, TakesCursor = true };
            var root = new PlanNode("layer", "$") { Children = new[] { media } };
            var regions = new HomeRegions(new LayoutPlan("layout.json", "home", "default", root)
            {
                Regions = LayoutResolver.RegionsOf(root, LayoutCatalog.Surfaces[HomeLayout.Surface]),
            });
            var ran = new List<string>();
            var shelves = new ContributionRegistry();
            HomeShelves.Register(shelves);
            // By name, as Home passes them: one more parameter before them can't shift which press runs what.
            var model = new HomeViewModel(() => new List<Game>(), () => new List<Game>(), () => 0, () => QuickResumePlacement.Row, shelves,
                _ => { }, _ => { }, _ => { }, () => { },
                mediaPrevious: () => { ran.Add("previous"); return true; },
                mediaNext: () => { ran.Add("next"); return true; },
                mediaOpen: () => { ran.Add("open"); return true; });

            if (HomeMediaSteps.For(regions, "media", press) is string action) Assert.True(model.Run(action));

            Assert.Equal(expected == null ? new string[0] : new[] { expected }, ran);
        }

        [Fact]
        public void HomeMediaStripStepsToEitherEndWithoutWrappingAndKeepsToItsLimit()
        {
            var strip = new HomeMediaStripState<int>();
            strip.SetItems(Enumerable.Range(0, 7).ToArray());
            Assert.Equal(7, strip.Items.Count);
            Assert.True(strip.IsVisible);
            for (int i = 0; i < 6; i++) Assert.True(strip.Step(1));
            Assert.Equal(6, strip.SelectedIndex);
            Assert.False(strip.Step(1));
            for (int i = 0; i < 6; i++) Assert.True(strip.Step(-1));
            Assert.Equal(0, strip.SelectedIndex);
            Assert.False(strip.Step(-1));

            strip.SetItems(Enumerable.Range(0, 7).ToArray(), limit: 3);
            Assert.Equal(new[] { 0, 1, 2 }, strip.Items);
        }

        [Fact]
        public void HomeMediaStripCollapsesWhenThereAreNoItems()
        {
            var strip = new HomeMediaStripState<int>();
            strip.SetItems(System.Array.Empty<int>());
            Assert.False(strip.IsVisible);
            Assert.Empty(strip.Items);
            Assert.False(strip.Step(1));
        }

        [Theory]
        [InlineData(true, 162)]
        [InlineData(false, 178)]
        public void HomeMediaSlotUsesFixedPartHeightAndSixteenByNineSize(bool showLabel, double expectedHeight)
        {
            var (width, height) = HomeMediaSlot.ForPartHeight(200, showLabel, 16);

            Assert.Equal(expectedHeight, height);
            Assert.Equal(expectedHeight * (16.0 / 9), width, 10);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(0.0)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void HomeMediaSlotUsesSafeFixedHeightWhenPartHeightIsUnavailableOrTooSmall(double? partHeight)
        {
            var (width, height) = HomeMediaSlot.ForPartHeight(partHeight, showLabel: true, labelHeight: 16);

            Assert.Equal(99, height);
            Assert.Equal(99 * (16.0 / 9), width, 10);
        }

        [Fact]
        public void TheLastResortHasTheLayoutsRegionsMovesStartAndEntries()
        {
            var layout = DefaultHome();
            var lastResort = HomeLayout.LastResort();
            Assert.Equal(layout.FocusStart, lastResort.FocusStart);
            Assert.Equal(layout.FocusEnter.Keys, lastResort.FocusEnter.Keys);
            foreach (var (move, targets) in layout.FocusEnter) Assert.Equal(Targets(targets), Targets(lastResort.FocusEnter[move]));
            Assert.Equal(layout.Regions.Select(r => (r.Id, r.Type, r.Name)), lastResort.Regions.Select(r => (r.Id, r.Type, r.Name)));
            // The renderer finds a node's region by its path, so each has its own.
            Assert.Equal(lastResort.Regions.Count, lastResort.Regions.Select(r => r.Path).Distinct().Count());
            for (int i = 0; i < layout.Regions.Count; i++)
            {
                var (expected, actual) = (layout.Regions[i].Moves, lastResort.Regions[i].Moves);
                Assert.Equal(expected.Keys.OrderBy(k => k), actual.Keys.OrderBy(k => k));
                foreach (var (move, targets) in expected) Assert.Equal(Targets(targets), Targets(actual[move]));
            }
        }

        [Fact]
        public void APlanWithoutTheHeroStackOrWithTwoRowsCantBeUsed()
        {
            var problems = new System.Collections.Generic.List<LayoutProblem>();
            var plan = new LayoutPlan("layouts/home.json", "home", "default", new PlanNode("layer", "$.variants.default")
            {
                Children = new[] { new PlanNode("carousel", "$.variants.default.children[0]"), new PlanNode("carousel", "$.variants.default.children[1]") },
            });
            HomeLayout.Check(plan, problems);
            Assert.Equal(2, problems.Count);
            Assert.All(problems, p => Assert.True(p.IsError));
            Assert.Contains(problems, p => p.Path == "$.variants.default.children[1]");

            problems.Clear();
            HomeLayout.Check(HomeLayout.LastResort(), problems);
            Assert.Empty(problems);
        }
    }
}
