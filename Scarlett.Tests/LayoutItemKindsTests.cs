using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The item shapes of the Library's, the Store's, Game Pass's and Friends' feeds (docs/layout-renderer.md, "Item
    /// fields"): the catalog says what each feed's items are and which fields each kind has, a list, a drawn carousel and
    /// a template on those feeds validate and resolve, their fields read the right values from the items the models
    /// hold, and a field or an action that doesn't suit the items is refused with a message that names what would.
    /// </summary>
    public sealed class LayoutItemKindsTests
    {
        private const string File = "layouts/test.json";

        private static TemplateFile ParseTemplate(string name, string root)
        {
            var problems = new List<LayoutProblem>();
            var template = LayoutParser.ParseTemplate($"templates/{name}.json", $$"""{ "name": "{{name}}", "root": {{root}} }""", problems);
            Assert.Empty(problems);
            return template!;
        }

        /// <summary>A row for a game: its cover, its icon, its name and state line, and "Not installed" while it isn't.</summary>
        private static readonly TemplateFile GameRow = ParseTemplate("game-row", """
            { "type": "stack", "orientation": "horizontal", "children": [
              { "type": "image", "field": "art.cover", "width": 48 }, { "type": "image", "field": "art.icon", "width": 24 },
              { "type": "text", "field": "title" }, { "type": "text", "field": "subtitle" },
              { "type": "text", "text": "Not installed", "when": { "field": "installed", "not": true } } ] }
            """);

        /// <summary>A store's tile 200 wide: the wide art, the name, the price, and the badge while it isn't installed.</summary>
        private static readonly TemplateFile StoreTile = ParseTemplate("store-tile", """
            { "type": "layer", "width": 200, "height": 112, "children": [
              { "type": "image", "field": "art.wide" }, { "type": "text", "field": "title" }, { "type": "text", "field": "price" },
              { "type": "text", "field": "badge", "when": { "field": "installed", "not": true } } ] }
            """);

        /// <summary>A friend's row: the picture, the name, the line under it and the game, and a dot while online.</summary>
        private static readonly TemplateFile FriendRow = ParseTemplate("friend-row", """
            { "type": "stack", "orientation": "horizontal", "children": [
              { "type": "image", "field": "art.avatar", "width": 40, "height": 40 }, { "type": "text", "field": "name" },
              { "type": "text", "field": "status" }, { "type": "text", "field": "game" }, { "type": "text", "field": "service" },
              { "type": "shape", "width": 8, "height": 8, "when": { "field": "online" } } ] }
            """);

        /// <summary>A game's template that places the friend's row for the same item: refused wherever it is drawn.</summary>
        private static readonly TemplateFile Nested = ParseTemplate("nested", """
            { "type": "stack", "children": [ { "type": "text", "field": "title" }, { "type": "template", "name": "friend-row" } ] }
            """);

        private static readonly Dictionary<string, TemplateFile> Templates = new[] { GameRow, StoreTile, FriendRow, Nested }
            .ToDictionary(t => t.Name, StringComparer.Ordinal);

        private static LayoutFile Parse(string json)
        {
            var parsed = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout(File, json, parsed);
            Assert.Empty(parsed);
            return layout!;
        }

        /// <summary>A layout of <paramref name="surface"/> whose root is <paramref name="node"/>, where the cursor starts.</summary>
        private static string Layout(string surface, string node) =>
            $$"""{ "surface": "{{surface}}", "variants": { "default": { "type": "grid", "focus": { "start": "main" }, "children": [ {{node}} ] } } }""";

        private const string At = "$.variants.default.children[0]";

        private static List<LayoutProblem> Validate(string json)
        {
            var names = LayoutCatalog.BuiltInTemplates.Concat(Templates.Keys).ToList();
            return LayoutValidator.ValidateLayout(Parse(json), names, Templates.Keys.ToList(), Templates);
        }

        /// <summary>The problems at the node itself or under it: the test layouts leave the screens' other Required actions out on purpose.</summary>
        private static List<LayoutProblem> At_(List<LayoutProblem> problems) => problems.Where(p => p.Path.StartsWith(At, StringComparison.Ordinal)).ToList();

        /// <summary>The one error at the node or under it, at <paramref name="path"/>; warnings there (a list with no pick of its own) don't count.</summary>
        private static LayoutProblem OnlyError(List<LayoutProblem> problems, string path)
        {
            var mine = At_(problems).Where(p => p.IsError).ToList();
            Assert.True(mine.Count == 1 && mine[0].Path == path, $"Expected one error at {path}:\n{string.Join("\n", problems)}");
            return mine[0];
        }

        private static LayoutPlan Resolve(string json)
        {
            var problems = new List<LayoutProblem>();
            var plan = LayoutResolver.Resolve(Parse(json), LayoutFile.DefaultVariant, problems, Templates);
            Assert.Empty(problems);
            return plan!;
        }

        // ── The catalog ──────────────────────────────────────────────────────

        [Fact]
        public void EveryFieldIsListedOnceWithOneKindOfValue()
        {
            // The two lists can't disagree: every field of every kind has a kind of value, and nothing else has one.
            var all = LayoutCatalog.ItemKindFields.Values.SelectMany(fields => fields).Distinct().OrderBy(f => f, StringComparer.Ordinal);
            Assert.Equal(all, LayoutCatalog.ItemFieldKinds.Keys.OrderBy(f => f, StringComparer.Ordinal));
            foreach (var (kind, fields) in LayoutCatalog.ItemKindFields)
                Assert.Equal(fields.Count, fields.Distinct().Count());
            Assert.Equal(ItemFieldKind.Art, LayoutCatalog.ItemFieldKinds["art.icon"]);
            Assert.Equal(LayoutCatalog.FieldsOf(ItemKind.Game), GameProjection.Fields);

            Assert.Equal(new[] { "title", "price", "badge", "installed", "art.cover", "art.wide" }, LayoutCatalog.FieldsOf(ItemKind.StoreGame));
            Assert.Equal(new[] { "name", "status", "game", "service", "online", "art.avatar" }, LayoutCatalog.FieldsOf(ItemKind.Friend));
        }

        [Fact]
        public void EveryFeedOfItemsSaysWhatItsItemsAre()
        {
            foreach (var surface in LayoutCatalog.Surfaces.Values)
                foreach (var feed in surface.Feeds)
                {
                    bool items = LayoutCatalog.ShapeOf(feed) is FeedShape.Items or FeedShape.Item;
                    Assert.True(items == (LayoutCatalog.ItemsOf(feed) != null), feed);
                }
            Assert.All(LayoutCatalog.FeedItems.Keys, feed => Assert.Contains(LayoutCatalog.Surfaces.Values, s => s.HasFeed(feed)));

            Assert.Equal(ItemKind.Game, LayoutCatalog.ItemsOf("library.tiles"));
            Assert.Equal(new[] { "store.front", "store.games" },
                LayoutCatalog.Surfaces["store"].Feeds.Where(f => LayoutCatalog.ItemsOf(f) == ItemKind.StoreGame));
            Assert.Equal(new[] { "gamepass.front", "gamepass.games", "gamepass.search.results" },
                LayoutCatalog.Surfaces["game-pass"].Feeds.Where(f => LayoutCatalog.ItemsOf(f) == ItemKind.StoreGame));
            Assert.Equal(FeedShape.Item, LayoutCatalog.ShapeOf("friends.selected"));
            Assert.Equal(FeedShape.Index, LayoutCatalog.ShapeOf("friends.selected.place"));
            // The shelves are rows, not games: a list of them is no list of games.
            Assert.Null(LayoutCatalog.ItemsOf("store.sections"));
            Assert.Null(LayoutCatalog.ItemsOf("gamepass.shelves"));
        }

        [Fact]
        public void TheActionsThatTakeAnItemSayWhichKind()
        {
            static ActionSpec Action(string surface, string id) => LayoutCatalog.Surfaces[surface].Action(id)!;
            Assert.Equal((ActionArgument.Item, ItemKind.Game), (Action("library", "library.open").Takes, Action("library", "library.open").Item));
            Assert.Equal((ActionArgument.Item, ItemKind.StoreGame), (Action("store", "store.open").Takes, Action("store", "store.open").Item));
            Assert.Equal((ActionArgument.Item, ItemKind.StoreGame), (Action("game-pass", "gamepass.open").Takes, Action("game-pass", "gamepass.open").Item));
            Assert.Equal(ActionArgument.Place, Action("friends", "friends.select").Takes);
            Assert.Equal(ActionArgument.Other, Action("library", "library.sort.set").Takes);
            Assert.Equal(ActionArgument.None, Action("friends", "friends.play").Takes);
            Assert.Equal(ActionArgument.None, Action("home", "home.open").Takes);

            // A list runs only those of its buttons with its pick.
            var buttons = new Dictionary<string, string> { ["activate"] = "library.open", ["previous"] = "library.section.previous" };
            Assert.Equal(new[] { "activate" }, LayoutCatalog.ItemTakers("library", "library.tiles", buttons));
            Assert.Empty(LayoutCatalog.ItemTakers("home", "home.games", new Dictionary<string, string> { ["activate"] = "home.open" }));
        }

        // ── The Library's tiles ──────────────────────────────────────────────

        private const string LibraryList = """
            { "type": "list", "id": "main", "items": "library.tiles", "itemTemplate": "game-row", "x": "library.open" }
            """;

        private static Game Game(string name, bool app = false) => new()
        {
            Key = "steam:" + name, Source = GameSource.Steam, SourceId = name, Name = name, IsApp = app, LastPlayed = 1,
        };

        private static LibraryTileProjection LibraryFields() => new(
            new GameProjection(store: g => "Steam", subtitle: g => "Played " + g.Name, lastPlayed: g => "", playTime: g => null, badge: g => null),
            extra: tag => tag == LibraryViewModel.AddGameTag ? "Add a game" : "Recent unlocks");

        [Fact]
        public void AListOfTheLibrarysTilesValidatesResolvesAndReadsEachTile()
        {
            // The Library keeps no place for a list's pick, so the list keeps its own and opens it: nothing to say.
            Assert.Empty(At_(Validate(Layout("library", LibraryList))));
            var plan = Resolve(Layout("library", LibraryList));
            Assert.Equal("game-row", plan.Find("main")!.Template);

            var installed = new LibraryEntry { Key = "alpha", Name = "Alpha", MatchName = "alpha" };
            installed.Games.Add(Game("Alpha"));
            var owned = new LibraryEntry { Key = "beta", Name = "Beta", MatchName = "beta" };
            owned.Owned.Add(new StoreItem { Id = "b1", Title = "Beta", Source = GameSource.Epic, CoverUrl = "https://example.com/beta.jpg" });
            var app = Game("Notes", app: true);
            var listing = new LibraryListing(new[]
            {
                new LibraryTile(installed), new LibraryTile(owned), new LibraryTile(app), new LibraryTile(LibraryViewModel.AddGameTag),
            }, 3);

            // The listing is the list of its tiles, with no copy; its count is still the games matched.
            Assert.Equal(4, ((IReadOnlyList<LibraryTile>)listing).Count);
            Assert.Equal(3, listing.Count);
            Assert.Same(listing.Tiles[1], LayoutValues.ItemAt(listing, 1));
            Assert.Null(LayoutValues.ItemAt(listing, 4));
            Assert.False(LayoutValues.HasValue(new LibraryListing(Array.Empty<LibraryTile>(), 0)));

            var fields = LibraryFields();
            Assert.Equal(("Alpha", "Played Alpha", true), (fields.Text(listing.Tiles[0], "title"), fields.Text(listing.Tiles[0], "subtitle"), fields.Flag(listing.Tiles[0], "installed")));
            Assert.Equal(new ArtSource(ItemArt.Cover, installed.Primary), fields.Art(listing.Tiles[0], "art.cover"));
            // A title owned but not installed: its name and its store's cover, and nothing a game gives.
            Assert.Equal(("Beta", "", false), (fields.Text(listing.Tiles[1], "title"), fields.Text(listing.Tiles[1], "subtitle"), fields.Flag(listing.Tiles[1], "installed")));
            Assert.Equal(new ArtSource(ItemArt.Cover, Url: "https://example.com/beta.jpg", CacheKey: "store_Epic_b1_cover", Title: "beta"),
                fields.Art(listing.Tiles[1], "art.cover"));
            Assert.Null(fields.Art(listing.Tiles[1], "art.icon"));
            // An app's icon; an extra tile's title and nothing else.
            Assert.Equal(new ArtSource(ItemArt.Icon, app), fields.Art(listing.Tiles[2], "art.icon"));
            Assert.Equal(("Add a game", "", false), (fields.Text(listing.Tiles[3], "title"), fields.Text(listing.Tiles[3], "store"), fields.Flag(listing.Tiles[3], "installed")));
            Assert.Null(fields.Art(listing.Tiles[3], "art.cover"));
            // Not a tile: nothing.
            Assert.Null(fields.Art(app, "art.cover"));
        }

        // ── The Store's and Game Pass's games ────────────────────────────────

        private static StoreGame StoreGame(string title) => new() { Key = title.ToLowerInvariant(), Title = title, WideUrl = $"https://example.com/{title}.jpg" };

        private static StoreProjection StoreFields() => new(
            price: item => item is StoreGame g ? "$" + g.Title.Length : "Included",
            badge: item => item is StoreGame { Title: "Hades" } ? "Owned" : null,
            installed: item => item is StoreItem);

        private const string StoreCarousel = """
            { "type": "carousel", "id": "main", "items": "store.games", "tile": "store-tile", "spacing": 16, "activate": "store.open" }
            """;

        [Fact]
        public void ACarouselOfTheStoresGamesValidatesResolvesAndReadsEachGame()
        {
            var problems = At_(Validate(Layout("store", StoreCarousel)));
            Assert.DoesNotContain(problems, p => p.IsError);
            var plan = Resolve(Layout("store", StoreCarousel));
            Assert.Equal(("store-tile", 16d), (plan.Find("main")!.Template, plan.Find("main")!.Spacing));
            // A list of the featured block too.
            Assert.DoesNotContain(Validate(Layout("store", """{ "type": "list", "id": "main", "items": "store.front", "itemTemplate": "store-tile" }""")),
                p => p.IsError && p.Path.StartsWith(At, StringComparison.Ordinal));

            var shelves = new List<(string Title, List<StoreGame> Games)>
            {
                ("Top sellers", new() { StoreGame("Hades"), StoreGame("Celeste") }), ("New releases", new() { StoreGame("Tunic") }),
            };
            var known = shelves.SelectMany(s => s.Games).ToDictionary(g => g.Key);
            var opened = new List<StoreGame>();
            var model = new StoreViewModel(() => shelves, () => false, known, _ => Task.FromResult(new List<StoreGame>()), opened.Add, _ => { });
            model.PickFront();

            // The games the rows show, row by row, and the featured block's games: read from what the model holds.
            var games = Assert.IsType<List<StoreGame>>(model.Read(StoreViewModel.GamesFeed));
            Assert.Equal(model.Sections().SelectMany(s => s.Shown), games);
            var front = Assert.IsAssignableFrom<IEnumerable<StoreGame>>(model.Read(StoreViewModel.FrontFeed));
            Assert.Equal(model.Front!.Games, front);
            Assert.Contains(known["hades"], front);

            var fields = StoreFields();
            var hades = known["hades"];
            Assert.Equal(("Hades", "$5", "Owned", false), (fields.Text(hades, "title"), fields.Text(hades, "price"), fields.Text(hades, "badge"), fields.Flag(hades, "installed")));
            Assert.Equal(new ArtSource(ItemArt.Wide, Url: "https://example.com/Hades.jpg", CacheKey: "store_Steam_hades_wide", Title: "Hades"), fields.Art(hades, "art.wide"));
            Assert.Equal("", fields.Text(hades, "subtitle"));

            // store.open opens the game a list or carousel hands it, as it opens a shelf's tile.
            Assert.True(model.Run(StoreViewModel.Open, hades));
            Assert.Same(hades, Assert.Single(opened));
        }

        [Fact]
        public void GamePassesGamesAreStoreGames()
        {
            var catalog = new List<StoreItem>
            {
                new() { Id = "h1", Title = "Halo", Source = GameSource.Xbox, CoverUrl = "https://example.com/halo.jpg", Categories = new() { "Shooter" } },
                new() { Id = "f1", Title = "Forza", Source = GameSource.Xbox, Categories = new() { "Racing" } },
            };
            var opened = new List<StoreItem>();
            var model = new GamePassViewModel(() => catalog, () => new(), () => new(), Array.Empty<string>(), () => false, () => true,
                () => Array.Empty<Game>(), title => title.ToLowerInvariant(), opened.Add, _ => { });
            model.Build(new HashSet<string>());
            Assert.Equal(GamePassViewModel.Games(model.Shelves), Assert.IsType<List<StoreItem>>(model.Read(GamePassViewModel.GamesFeed)));
            Assert.Equal(model.Shelves.SelectMany(s => s.Shown), GamePassViewModel.Games(model.Shelves));
            model.Run(GamePassViewModel.Search, "hal");
            var results = Assert.IsType<List<StoreItem>>(model.Read(GamePassViewModel.ResultsFeed));
            var halo = Assert.Single(results);

            var fields = StoreFields();
            Assert.Equal(("Halo", "Included", "", true), (fields.Text(halo, "title"), fields.Text(halo, "price"), fields.Text(halo, "badge"), fields.Flag(halo, "installed")));
            Assert.Equal(new ArtSource(ItemArt.Cover, Url: "https://example.com/halo.jpg", CacheKey: "store_Xbox_h1_cover", Title: "Halo"), fields.Art(halo, "art.cover"));
            // A View all tile isn't a game.
            Assert.Equal("", fields.Text(new StoreItem { Id = "gpall:0", Title = "View all", OpensList = true }, "title"));

            var featured = new FrontPicks.GamePass<StoreItem>(new FrontPicks.Pick<StoreItem>(halo, "Most popular"), new() { catalog[1] }, new());
            Assert.Equal(new[] { halo, catalog[1] }, featured);
            Assert.DoesNotContain(Validate(Layout("game-pass",
                    """{ "type": "list", "id": "main", "items": "gamepass.search.results", "itemTemplate": "store-tile", "activate": "gamepass.open" }""")),
                p => p.IsError && p.Path.StartsWith(At, StringComparison.Ordinal));
        }

        // ── Friends ──────────────────────────────────────────────────────────

        private const string FriendsList = """
            { "type": "list", "id": "main", "items": "friends.people", "selected": "friends.selected.place", "itemTemplate": "friend-row",
              "previous": "friends.select.previous", "next": "friends.select.next", "activate": "friends.play", "y": "friends.profile" }
            """;

        [Fact]
        public void AListOfFriendsValidatesResolvesAndReadsEachFriend()
        {
            Assert.Empty(At_(Validate(Layout("friends", FriendsList))));
            var plan = Resolve(Layout("friends", FriendsList));
            var region = plan.Regions.Single(r => r.Id == "main");
            Assert.Equal("friends.play", region.Buttons["activate"]);
            // The friend picked, as one item, for a template node.
            Assert.Empty(At_(Validate(Layout("friends", """{ "type": "template", "name": "friend-row", "data": "friends.selected" }"""))));

            var ada = new Person(FriendService.Steam, "1", "Ada", "https://example.com/ada.png", true, "Hades", null, null);
            var bo = new Person(FriendService.Xbox, "2", "Bo", null, false, null, "Tunic", null);
            var model = new FriendsViewModel(() => new[] { ada, bo }, _ => { }, _ => { });
            model.Refresh();
            var told = new List<string>();
            model.FeedChanged += told.Add;
            Assert.True(model.Run(FriendsViewModel.SelectNext));
            Assert.Equal(1, model.Read(FriendsViewModel.PlaceFeed));
            Assert.Contains(FriendsViewModel.PlaceFeed, told);
            Assert.Same(bo, LayoutValues.ItemAt(model.Read(FriendsViewModel.PeopleFeed), model.Read(FriendsViewModel.PlaceFeed)));

            var fields = new FriendProjection(p => p.Online ? "Online" : "Offline");
            Assert.Equal(("Ada", "Online", "Hades", "Steam", true), (fields.Text(ada, "name"), fields.Text(ada, "status"), fields.Text(ada, "game"), fields.Text(ada, "service"), fields.Flag(ada, "online")));
            Assert.Equal(("Bo", "Tunic", false), (fields.Text(bo, "name"), fields.Text(bo, "game"), fields.Flag(bo, "online")));
            Assert.Equal(new ArtSource(ItemArt.Avatar, Url: "https://example.com/ada.png", CacheKey: "avatar_steam:1"), fields.Art(ada, "art.avatar"));
            Assert.Null(fields.Art(bo, "art.avatar"));
            // Never an ID or a profile, and nothing of a game.
            Assert.Equal("", fields.Text(ada, "title"));
            Assert.Equal("", fields.Text(ada, "id"));
        }

        // ── Refusals ─────────────────────────────────────────────────────────

        [Fact]
        public void AFieldTheItemsHaventGotIsRefusedNamingTheirFields()
        {
            // A game's row drawn for friends: one error, naming what it reads that friends haven't got, and their fields.
            var error = OnlyError(Validate(Layout("friends", FriendsList.Replace("friend-row", "game-row"))), At + ".itemTemplate");
            Assert.Equal("The items of \"friends.people\" are friends, and the template \"game-row\" reads \"art.cover\", \"art.icon\", \"title\", " +
                "\"subtitle\", \"installed\", which friends don't have. The fields of friends are \"name\", \"status\", \"game\", \"service\", \"online\", \"art.avatar\".",
                error.Message);

            // A friend's row on the Store's games, by a carousel; a store's tile on the Library's games ("price" isn't a game's).
            Assert.Contains("the template \"friend-row\" reads \"art.avatar\", \"name\", \"status\"",
                OnlyError(Validate(Layout("store", StoreCarousel.Replace("store-tile", "friend-row"))), At + ".tile").Message);
            Assert.Contains("the template \"store-tile\" reads \"price\", which games don't have",
                At_(Validate(Layout("library", LibraryList.Replace("game-row", "store-tile")))).Single(p => p.IsError).Message);

            // A template placed inside one is read for the same item.
            Assert.Contains("the template \"nested\" reads \"art.avatar\" (in \"friend-row\"), \"name\" (in \"friend-row\")",
                At_(Validate(Layout("library", LibraryList.Replace("game-row", "nested")))).Single(p => p.IsError).Message);

            // A template node for the friend picked, and a text reading a field of it.
            Assert.Contains("reads \"art.cover\"",
                OnlyError(Validate(Layout("friends", """{ "type": "template", "name": "game-row", "data": "friends.selected" }""")), At + ".name").Message);
            Assert.Contains("gives one of the friends, which have no \"title\"",
                OnlyError(Validate(Layout("friends", """{ "type": "text", "feed": "friends.selected", "field": "title" }""")), At + ".field").Message);
        }

        [Fact]
        public void AnActionThatDoesntTakeTheListsItemIsRefused()
        {
            // A place, a sort: a list's buttons give nothing or the pick.
            Assert.Contains("\"friends.select\" takes a place in a list",
                OnlyError(Validate(Layout("friends", FriendsList.Replace("\"activate\": \"friends.play\"", "\"activate\": \"friends.select\""))), At + ".activate").Message);
            Assert.Contains("takes something a list can't give",
                At_(Validate(Layout("library", LibraryList.Replace("\"x\": \"library.open\"", "\"x\": \"library.sort.set\"")))).Single(p => p.IsError).Message);
            // Stepping with an action that takes an argument.
            OnlyError(Validate(Layout("friends", FriendsList.Replace("\"previous\": \"friends.select.previous\"", "\"previous\": \"friends.select\""))), At + ".previous");
            // Text the list can't give.
            OnlyError(Validate(Layout("store", """{ "type": "list", "id": "main", "items": "store.games", "itemTemplate": "store-tile", "x": "store.search" }""")), At + ".x");
        }

        [Fact]
        public void TheAppIconIsAFieldAnImageShows()
        {
            // art.icon was listed but had no kind, so an image using it was refused with a message that offered it.
            var problems = LayoutValidator.ValidateTemplate(GameRow, LayoutCatalog.BuiltInTemplates.Concat(Templates.Keys).ToList(), Templates.Keys.ToList());
            Assert.Empty(problems);
            var text = ParseTemplate("icon-text", """{ "type": "text", "field": "art.icon" }""");
            var error = Assert.Single(LayoutValidator.ValidateTemplate(text, Templates.Keys.ToList(), Templates.Keys.ToList()));
            Assert.Contains("isn't text", error.Message);
        }
    }
}
