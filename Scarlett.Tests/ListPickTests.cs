using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The pick a list or a drawn carousel keeps itself when it binds no selected feed: where it starts, how it steps and
    /// stops at the ends, where it goes when the items change, what the validator says of it, and the Library's tile it
    /// hands to library.open.
    /// </summary>
    public sealed class ListPickTests
    {
        private static StoreGame Store(string title) => new() { Key = title.ToLowerInvariant(), Title = title };

        [Fact]
        public void ItStartsOnTheFirstItemAndStepsOneAtATimeUpToTheEnds()
        {
            var pick = new ListPick();
            Assert.Equal((-1, 0), (pick.Index, pick.Count));
            Assert.False(pick.Step(1));

            var games = new List<StoreGame> { Store("A"), Store("B"), Store("C") };
            pick.Follow(games);
            Assert.Equal((0, 3), (pick.Index, pick.Count));
            Assert.Same(games[0], pick.Item);
            Assert.False(pick.Step(-1));
            Assert.Equal(0, pick.Index);
            Assert.True(pick.Step(1));
            Assert.True(pick.Step(1));
            Assert.Same(games[2], pick.Item);
            Assert.False(pick.Step(1));
            Assert.Equal(2, pick.Index);
            Assert.True(pick.Step(-1));
            Assert.Equal(1, pick.Index);
        }

        [Fact]
        public void AListPicksOnlyAmongTheItemsItDraws()
        {
            var pick = new ListPick(2);
            pick.Follow(new[] { "a", "b", "c" });
            Assert.Equal(2, pick.Count);
            Assert.True(pick.Step(1));
            Assert.False(pick.Step(1));
            Assert.Equal("b", pick.Item);
        }

        [Fact]
        public void WhenTheItemsChangeItStaysOnTheSameItemWhileItIsThere()
        {
            var pick = new ListPick();
            var b = Store("B");
            pick.Follow(new List<StoreGame> { Store("A"), b, Store("C") });
            pick.Step(1);

            // A new list with the same game first: found again by its key, though it is a new object.
            pick.Follow(new List<StoreGame> { Store("B"), Store("A"), Store("C") });
            Assert.Equal(0, pick.Index);
            Assert.Equal("b", ((StoreGame)pick.Item!).Key);

            // Gone: the same place, back onto the last item when the list is shorter now.
            pick.Step(1);
            pick.Step(1);
            pick.Follow(new List<StoreGame> { Store("X"), Store("Y") });
            Assert.Equal(1, pick.Index);
            // Empty: no pick; then items again: the first.
            pick.Follow(new List<StoreGame>());
            Assert.Equal((-1, 0), (pick.Index, pick.Count));
            Assert.Null(pick.Item);
            pick.Follow(new List<StoreGame> { Store("Z") });
            Assert.Equal(0, pick.Index);
        }

        [Fact]
        public void ItemsWithoutAKeyKeepTheirPlace()
        {
            var pick = new ListPick();
            pick.Follow(new[] { "a", "b", "c" });
            pick.Step(1);
            pick.Step(1);
            pick.Follow(new[] { "c", "b", "a", "d" });
            Assert.Equal(2, pick.Index);
            // Read from a sequence that isn't a list too, without a copy kept.
            pick.Follow(Enumerable.Range(0, 5).Select(i => (object)i));
            Assert.Equal((2, 5), (pick.Index, pick.Count));
            Assert.Equal(2, pick.Item);
        }

        [Fact]
        public void AListWithoutASelectedFeedIsWarnedOnlyOfStepsItNeverRuns()
        {
            static List<LayoutProblem> Check(string list)
            {
                var parsed = new List<LayoutProblem>();
                var layout = LayoutParser.ParseLayout("layouts/test.json",
                    $$"""{ "surface": "home", "variants": { "default": { "type": "layer", "children": [ {{list}} ] } } }""", parsed);
                Assert.Empty(parsed);
                return LayoutValidator.ValidateLayout(layout!, LayoutCatalog.BuiltInTemplates.Append("card").ToList(), new List<string> { "card" })
                    .Where(p => p.Path.StartsWith("$.variants.default.children[0]", StringComparison.Ordinal)).ToList();
            }

            Assert.Empty(Check("""{ "type": "list", "id": "q", "items": "home.quick-resume", "itemTemplate": "card", "activate": "home.quick-resume.open" }"""));
            var warned = Check("""{ "type": "list", "id": "q", "items": "home.quick-resume", "itemTemplate": "card", "next": "home.quick-resume.next", "activate": "home.quick-resume.open" }""");
            var warning = Assert.Single(warned);
            Assert.False(warning.IsError);
            Assert.EndsWith(".next", warning.Path);
            Assert.Contains("keeps its own pick", warning.Message);
        }

        // A list on the Library's tiles with no selected feed, A bound to library.open: A runs it with the tile picked.
        [Fact]
        public void AListOnTheLibrarysTilesOpensItsPickedTile()
        {
            var registry = new ContributionRegistry();
            var games = new List<Game>
            {
                new() { Key = "steam:Alpha", Source = GameSource.Steam, SourceId = "Alpha", Name = "Alpha", LastPlayed = 2 },
                new() { Key = "steam:Bravo", Source = GameSource.Steam, SourceId = "Bravo", Name = "Bravo", LastPlayed = 1 },
            };
            var hidden = new List<Game>();
            var owned = new Dictionary<GameSource, List<StoreItem>>();
            var opened = new List<string>();
            LibraryCollections.Register(registry, LibraryCollections.Point, () => LibraryCatalog.Build(games, hidden, owned), () => new List<Game>(),
                () => hidden, _ => null, key => key);
            var model = new LibraryViewModel(registry, LibraryCollections.Point, () => LibraryCatalog.Build(games, hidden, owned), () => hidden,
                () => null, () => 0, () => 0, entry => opened.Add(entry.Name), game => opened.Add(game.Name), _ => { }, () => { }, _ => { }, () => { });
            model.LayOut();
            Assert.True(model.Run(LibraryViewModel.SelectSection, model.Sections.ToList().IndexOf(LibraryViewModel.Installed)));

            var takers = LayoutCatalog.ItemTakers("library", LibraryViewModel.TilesFeed, new Dictionary<string, string> { ["activate"] = LibraryViewModel.Open });
            Assert.Equal(new[] { "activate" }, takers);

            var pick = new ListPick(LayoutLimits.MaxListItems);
            pick.Follow(model.Read(LibraryViewModel.TilesFeed));
            Assert.True(pick.Count >= 2);
            Assert.True(pick.Step(1));
            var picked = Assert.IsType<LibraryTile>(pick.Item);
            Assert.True(model.Run(LibraryViewModel.Open, picked));
            Assert.Equal(new[] { picked.Tag is LibraryEntry entry ? entry.Name : ((Game)picked.Tag).Name }, opened);
        }
    }
}
