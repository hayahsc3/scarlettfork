using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Times to beat: which are worth showing, how they read, and which game a page's are (GameTimes.cs).</summary>
    public sealed class GameTimesTests
    {
        // ── What is worth showing ───────────────────────────────────────

        [Theory]
        [InlineData(2610, 6900, 10410, 29, true)]
        [InlineData(330, 0, 960, 4, true)]   // some of them
        [InlineData(0, 660, 0, 3, true)]
        [InlineData(300, 300, 300, 3, true)] // the same isn't falling
        [InlineData(2610, 6900, 10410, 2, false)] // too few players
        [InlineData(0, 0, 0, 40, false)]     // none
        [InlineData(2190, 1830, 2430, 4, false)]  // Crash Bandicoot: the story longer than with its extras
        [InlineData(228000, 17880, 750000, 29, false)] // Fortnite: a game without an end
        [InlineData(600, 0, 300, 9, false)]  // falls over a gap
        [InlineData(-1, 60, 120, 9, false)]
        public void OnlyTimesThatMakeSenseCount(int story, int extras, int everything, int players, bool shown) =>
            Assert.Equal(shown, GameTimes.Of(story, extras, everything, players) != null);

        [Fact]
        public void OnlyTheKnownTimesAreColumns() =>
            Assert.Equal(new[] { (GameTimeKind.Story, 330), (GameTimeKind.Everything, 960) }, GameTimes.Of(330, 0, 960, 4)!.Known());

        [Fact]
        public void TheOneTimeIsWithExtrasElseTheStory()
        {
            Assert.Equal(6900, GameTimes.Of(2610, 6900, 10410, 29)!.Usual);
            Assert.Equal(330, GameTimes.Of(330, 0, 960, 4)!.Usual);
            Assert.Null(GameTimes.Of(0, 0, 960, 4)!.Usual);
        }

        [Theory]
        [InlineData(1, "½")]
        [InlineData(30, "½")]
        [InlineData(45, "1")]
        [InlineData(60, "1")]
        [InlineData(90, "1½")]
        [InlineData(330, "5½")]
        [InlineData(570, "9½")]
        [InlineData(590, "10")]
        [InlineData(600, "10")]
        [InlineData(630, "11")]
        [InlineData(6900, "115")]
        public void HoursReadAsPeopleSayThem(int minutes, string text) => Assert.Equal(text, GameTimes.Hours(minutes));

        [Theory]
        [InlineData(0, 0, 0, 0)]
        [InlineData(5, 0.5, 0, 0)]
        [InlineData(10, 1, 0, 0)]
        [InlineData(25, 1, 0.75, 0)]
        [InlineData(500, 1, 1, 1)]
        public void TheBarsFillOneAfterTheOther(int hoursPlayed, double story, double extras, double everything) =>
            Assert.Equal(new[] { story, extras, everything }, GameTimes.Of(600, 1800, 6000, 9)!.Filled(hoursPlayed * 3600L));

        [Fact]
        public void EqualTimesFillTogether()
        {
            var times = GameTimes.Of(600, 600, 600, 9)!;
            Assert.Equal(new[] { 0.5, 0, 0 }, times.Filled(5 * 3600));
            Assert.Equal(new double[] { 1, 1, 1 }, times.Filled(10 * 3600));
        }

        // ── The file ────────────────────────────────────────────────────

        internal const string Json = """
            { "format": 1, "source": "IGDB", "made": "2026-12-23T04:00:00Z", "games": [
              { "name": "Elden Ring", "times": [2610, 6900, 10410], "players": 29, "steam": ["1245620"], "xbox": ["9P3J32CTXLRZ"] },
              { "name": "The Witcher 3: Wild Hunt", "times": [2250, 4320, 9720], "players": 50, "steam": ["292030", "292030"], "gog": ["1207664643"] },
              { "name": "Super Mario World", "times": [180, 330, 600], "players": 12, "systems": ["snes", "gba"] },
              { "name": "Aladdin", "times": [60, 90, 120], "players": 5, "systems": ["snes"] },
              { "name": "ALADDIN", "times": [70, 95, 125], "players": 5, "systems": ["snes", "gba"] },
              { "name": "One of a collection", "times": [60, 0, 0], "players": 5, "steam": ["10"] },
              { "name": "Another of it", "times": [90, 0, 0], "players": 5, "steam": ["10"] },
              { "name": "Hardly played", "times": [60, 90, 120], "players": 1, "steam": ["20"] },
              { "name": "Damaged", "times": [60, "x", 120], "players": 9, "steam": ["30"] },
              { "name": "Short", "times": [60], "players": 9, "steam": ["31"] },
              { "name": "Super Mario World", "times": [60, 90, 120], "players": 1, "systems": ["gbc"], "steam": ["40"] },
              { "name": "Super Mario World", "times": [65, 95, 125], "players": 9, "systems": ["gbc"], "steam": ["40", "41"] },
              5
            ] }
            """;

        private static GameTimesFile File() => GameTimesFile.Parse(Encoding.UTF8.GetBytes(Json))!;

        [Fact]
        public void LeavesOutWhatIsDamagedOrNotWorthShowing()
        {
            var file = File();
            Assert.Equal(8, file.Count);
            foreach (var id in new[] { "20", "30", "31", "", " " }) Assert.Null(file.Find(new GameTimesQuery("Any", SteamId: id)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("""{ "games": [] }""")]
        [InlineData("""{ "format": 2, "games": [] }""")]
        [InlineData("""{ "format": 1, "games": 5 }""")]
        [InlineData("""<html>404</html>""")]
        public void AnythingElseIsNotAFile(string text) => Assert.Null(GameTimesFile.Parse(Encoding.UTF8.GetBytes(text)));

        [Fact]
        public void AnEmptyFileIsOneThatHasNone() =>
            Assert.Equal(0, GameTimesFile.Parse(Encoding.UTF8.GetBytes("""{ "format": 1, "games": [] }"""))!.Count);

        // ── Which game ──────────────────────────────────────────────────

        [Fact]
        public void FindsAGameByAnyOfItsCopies()
        {
            var file = File();
            Assert.Equal(6900, file.Find(new GameTimesQuery("x", SteamId: "1245620"))!.Extras);
            Assert.Equal(6900, file.Find(new GameTimesQuery("x", XboxId: "9p3j32ctxlrz"))!.Extras);
            Assert.Equal(4320, file.Find(new GameTimesQuery("x", GogId: "1207664643"))!.Extras);
            Assert.Equal(4320, file.Find(new GameTimesQuery("x", SteamId: "999", GogId: "1207664643"))!.Extras); // Steam's isn't in it
            Assert.Equal(4320, file.Find(new GameTimesQuery("x", SteamId: "292030"))!.Extras); // named twice by one game
        }

        [Fact]
        public void APcGameIsNotGuessedByItsName() => Assert.Null(File().Find(new GameTimesQuery("Elden Ring")));

        [Fact]
        public void AnIdTwoGamesShareFindsNeither() => Assert.Null(File().Find(new GameTimesQuery("x", SteamId: "10")));

        [Fact]
        public void AGameLeftOutStillMakesWhatItSharesUnsure()
        {
            Assert.Null(File().Find(new GameTimesQuery("Super Mario World", System: "gbc")));
            Assert.Null(File().Find(new GameTimesQuery("x", SteamId: "40")));
            Assert.Equal(95, File().Find(new GameTimesQuery("x", SteamId: "41"))!.Extras);
        }

        [Fact]
        public void ThePlayersOwnCopyComesBeforeAGameOfTheSameTitle()
        {
            // A GOG game whose title is also a remake's on Steam.
            Assert.Equal(4320, File().Find(new GameTimesQuery("x", GogId: "1207664643", TitleSteamId: "1245620"))!.Extras);
            Assert.Equal(6900, File().Find(new GameTimesQuery("x", GogId: "999", TitleSteamId: "1245620"))!.Extras);
            Assert.Equal(6900, File().Find(new GameTimesQuery("x", TitleXboxId: "9P3J32CTXLRZ"))!.Extras);
        }

        [Fact]
        public void AnEmulatedGameNeedsItsNameOnItsOwnSystem()
        {
            var file = File();
            Assert.Equal(330, file.Find(new GameTimesQuery("SUPER MARIO WORLD", System: "snes"))!.Extras);
            Assert.Null(file.Find(new GameTimesQuery("Super Mario World", System: "n64")));
            Assert.Null(file.Find(new GameTimesQuery("Super Mario World 2", System: "snes")));
            Assert.Null(file.Find(new GameTimesQuery("Aladdin", System: "snes"))); // two of that name on it
            Assert.Equal(95, file.Find(new GameTimesQuery("Aladdin", System: "gba"))!.Extras);
            // Its Steam namesake is another game.
            Assert.Null(file.Find(new GameTimesQuery("Elden Ring", System: "snes", SteamId: "1245620")));
        }

        [Fact]
        public void ThePlayersPickDecidesWhateverItFinds()
        {
            var file = File();
            GameTimes? Picked(string source, string id, string title, string? system = null) =>
                file.Find(new GameTimesQuery("Super Mario World", new MetadataMatch(source, id, title), system, SteamId: "1245620"));

            Assert.Null(Picked("none", "", ""));
            Assert.Equal(4320, Picked("steam", "292030", "The Witcher 3")!.Extras);
            Assert.Equal(4320, Picked("gog", "1207664643", "The Witcher 3")!.Extras);
            Assert.Null(Picked("steam", "999", "Not in the file"));
            Assert.Equal(330, Picked("launchbox", "123", "Super Mario World (Super Nintendo Entertainment System)", "snes")!.Extras);
            Assert.Null(Picked("launchbox", "123", "Another (Super Nintendo Entertainment System)", "snes"));
            Assert.Null(Picked("launchbox", "123", "Elden Ring (Windows)"));
        }

        // ── Off for one game ────────────────────────────────────────────

        [Fact]
        public void TimesAreTurnedOffPerGameAndResetWithTheRest()
        {
            var path = Path.Combine(Path.GetTempPath(), "scarlett-times-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                System.IO.File.WriteAllText(path, """{ "Matches": {}, "Descriptions": { "a": "Mine" } }"""); // from before
                var choices = new MetadataChoices(path);
                Assert.False(choices.TimesOff(new[] { "a", "b" }));
                choices.SetTimesOff("b", true);
                Assert.True(new MetadataChoices(path).TimesOff(new[] { "a", "b" }));
                Assert.Equal("Mine", new MetadataChoices(path).Description(new[] { "a" }));
                choices.SetTimesOff("b", false);
                Assert.False(new MetadataChoices(path).TimesOff(new[] { "b" }));
                choices.SetTimesOff("b", true);
                choices.Clear("b");
                Assert.False(new MetadataChoices(path).TimesOff(new[] { "b" }));
            }
            finally { System.IO.File.Delete(path); }
        }
    }

    /// <summary>The times file on the device: what is saved, and when a newer one is asked for (GameTimesStore.cs).</summary>
    public sealed class GameTimesStoreTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-times-" + Guid.NewGuid().ToString("N"));
        private readonly FakeCatalogueTransport _transport = new();
        private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        private static readonly GameTimesQuery EldenRing = new("x", SteamId: "1245620");

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private GameTimesStore Store() => new(_folder, _transport, () => _now);
        private void Publish(string json) => _transport.Answer(GameTimesStore.Url, Encoding.UTF8.GetBytes(json));
        private int Calls => _transport.CallsTo(GameTimesStore.Url);

        [Fact]
        public void TheAddressIsOneScarlettMayFetch() => Assert.True(Scarlett.Extensions.CatalogueRules.AllowedUrl(GameTimesStore.Url));

        [Fact]
        public async Task UntilItIsPublishedThereIsNothingAndItIsNotAskedForAgainAtOnce()
        {
            var store = Store();
            int changes = 0;
            store.Changed += () => changes++;
            await store.RefreshAsync();
            await store.RefreshAsync();
            await Store().RefreshAsync(); // Scarlett started again

            Assert.False(store.Available);
            Assert.Null(store.Find(EldenRing));
            Assert.Equal(1, Calls);
            Assert.Equal(0, changes);

            // The day it is there, it is picked up.
            Publish(GameTimesTests.Json);
            _now += GameTimesStore.AskAgain;
            await store.RefreshAsync();
            Assert.True(store.Available);
            Assert.Equal(6900, store.Find(EldenRing)!.Extras);
            Assert.Equal(1, changes);
        }

        [Fact]
        public async Task IsKeptAndAskedForOnceADay()
        {
            Publish(GameTimesTests.Json);
            await Store().RefreshAsync();

            var store = Store();
            await store.LoadAsync();
            Assert.True(store.Available); // from the disk alone
            _now += GameTimesStore.AskEvery - TimeSpan.FromMinutes(1);
            await store.RefreshAsync();
            Assert.Equal(1, Calls);
            _now += TimeSpan.FromMinutes(1);
            await store.RefreshAsync();
            Assert.Equal(2, Calls);
        }

        [Fact]
        public async Task IsNotAskedForOnAMeteredConnection()
        {
            Publish(GameTimesTests.Json);
            bool metered = true;
            var store = new GameTimesStore(_folder, _transport, () => _now, () => metered);
            await store.RefreshAsync();
            Assert.Equal(0, Calls);
            Assert.False(store.Available);

            // On another connection it needn't wait for hours.
            metered = false;
            await store.RefreshAsync();
            Assert.Equal(1, Calls);
            Assert.True(store.Available);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("<html>")]
        [InlineData("""{ "format": 2, "games": [] }""")]
        public async Task ABadAnswerKeepsTheSavedFile(string? answer)
        {
            Publish(GameTimesTests.Json);
            var store = Store();
            await store.RefreshAsync();
            _transport.Answer(GameTimesStore.Url, answer == null ? null : Encoding.UTF8.GetBytes(answer));
            _now += GameTimesStore.AskEvery;
            await store.RefreshAsync();
            Assert.Equal(2, Calls);
            Assert.True(store.Available);

            var next = Store();
            await next.LoadAsync();
            Assert.True(next.Available);
        }

        [Fact]
        public async Task AnEmptyFileTakesTheTimesAwayAgain()
        {
            Publish(GameTimesTests.Json);
            var store = Store();
            await store.RefreshAsync();
            Publish("""{ "format": 1, "games": [] }""");
            _now += GameTimesStore.AskEvery;
            await store.RefreshAsync();
            Assert.False(store.Available);
            Assert.Null(store.Find(EldenRing));
        }

        [Fact]
        public async Task AClockThatWasAheadDoesNotStopIt()
        {
            _now += TimeSpan.FromDays(400);
            await Store().RefreshAsync();
            _now -= TimeSpan.FromDays(400);
            await Store().RefreshAsync();
            Assert.Equal(2, Calls);
        }

        [Fact]
        public async Task ADamagedSavedFileIsReplaced()
        {
            Directory.CreateDirectory(_folder);
            System.IO.File.WriteAllText(Path.Combine(_folder, GameTimesStore.FileName), "{ half");
            Publish(GameTimesTests.Json);
            var store = Store();
            await store.LoadAsync();
            Assert.False(store.Available);
            await store.RefreshAsync();
            Assert.True(store.Available);

            // Damaged soon after it came: not only the next day.
            System.IO.File.WriteAllText(Path.Combine(_folder, GameTimesStore.FileName), "{ half");
            store = Store();
            await store.RefreshAsync();
            Assert.True(store.Available);
            Assert.Equal(2, Calls);
        }

        [Fact]
        public async Task AFileThatCouldNotBeSavedIsFetchedAgainSoon()
        {
            // A folder where the file goes: nothing can be saved there.
            var inTheWay = Path.Combine(_folder, GameTimesStore.FileName);
            Directory.CreateDirectory(Path.Combine(inTheWay, "x"));
            Publish(GameTimesTests.Json);
            var store = Store();
            await store.RefreshAsync();
            await store.RefreshAsync();
            Assert.False(store.Available);
            Assert.Equal(1, Calls);
            Directory.Delete(inTheWay, recursive: true);
            _now += GameTimesStore.AskAgain;
            await store.RefreshAsync();
            Assert.True(store.Available);
        }
    }

    /// <summary>Where the times to beat fit beside the buttons (GameTimesFit.cs).</summary>
    public sealed class GameTimesFitTests
    {
        private static readonly GameTimesFit.Box Place = new(784, 320, 1224, 406);

        private static double? Width(int columns, params GameTimesFit.Box[] others) => GameTimesFit.Width(Place, others, columns, 440, 32, 100);

        [Fact]
        public void TakesItsPlaceWhenNothingReachesIntoIt()
        {
            Assert.Equal(440, Width(3));
            Assert.Equal(440, Width(3, new GameTimesFit.Box(72, 352, 500, 406), new GameTimesFit.Box(72, 280, 1100, 320), new GameTimesFit.Box(72, 330, 72, 350)));
            Assert.Equal(440, GameTimesFit.Width(Place with { Left = 200 }, Array.Empty<GameTimesFit.Box>(), 3, 440, 32, 100));
        }

        [Fact]
        public void KeepsClearOfTheButtonsAndGoesWhenItsColumnsGetTooNarrow()
        {
            Assert.Equal(312, Width(3, new GameTimesFit.Box(72, 352, 880, 406)));
            Assert.Null(Width(3, new GameTimesFit.Box(72, 352, 893, 406)));
            Assert.Equal(299, Width(2, new GameTimesFit.Box(72, 352, 893, 406)));
        }

        [Theory]
        [InlineData(320, true)]
        [InlineData(405, true)]
        [InlineData(406, false)]
        [InlineData(26, false)] // a theme's, in the corner
        [InlineData(500, false)]
        public void GoesWithTheButtonsOnlyBesideThem(double top, bool goes) => Assert.Equal(goes, GameTimesFit.GoesWithButtons(top, 86, 352, 54));
    }
}
