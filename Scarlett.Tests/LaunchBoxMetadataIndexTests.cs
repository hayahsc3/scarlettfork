using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LaunchBoxMetadataIndexTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "scarlett-launchbox-" + Guid.NewGuid().ToString("N"));

        public LaunchBoxMetadataIndexTests() => Directory.CreateDirectory(_dir);
        public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { } }

        private string Folder => Path.Combine(_dir, "index");
        private string IndexFile => Path.Combine(Folder, LaunchBoxMetadataIndex.IndexFileName);

        // ── Synthetic archives ──────────────────────────────────────────

        private static string Field(string name, object? value) =>
            value == null ? "" : $"<{name}>{SecurityElement.Escape(value.ToString())}</{name}>";

        private static string Game(int id, string name, string platform = "Windows", string? date = null, string? year = null, string? overview = null) =>
            "<Game>" + Field("Name", name) + Field("ReleaseDate", date) + Field("ReleaseYear", year) + Field("Overview", overview)
            + Field("MaxPlayers", 2) + Field("DatabaseID", id) + Field("Platform", platform) + Field("Genres", "Action; Racing") + "</Game>";

        private static string Alt(int id, string name, string? region = null) =>
            "<GameAlternateName>" + Field("AlternateName", name) + Field("DatabaseID", id) + Field("Region", region) + "</GameAlternateName>";

        private static string Image(int id, string file, string type, string? region = null) =>
            "<GameImage>" + Field("DatabaseID", id) + Field("FileName", file) + Field("Type", type) + Field("Region", region)
            + Field("CRC32", 12345) + "</GameImage>";

        private static string Pic(int n, string extension = ".jpg") => $"{n:x8}-1111-2222-3333-444455556666{extension}";
        private static string Url(int n, string extension = ".jpg") => LaunchBoxMetadataIndex.ImageHost + Pic(n, extension);

        private static string Xml(params string[] records) =>
            "<?xml version=\"1.0\" standalone=\"yes\"?>\r\n<LaunchBox>\r\n  " + string.Join("\r\n  ", records)
            + "\r\n  <Platform><Name>Windows</Name><Category>PC</Category></Platform>\r\n</LaunchBox>\r\n";

        private string ArchiveOf(string xml, string entryName = "Metadata.xml")
        {
            string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var files = new StreamWriter(zip.CreateEntry("Files.xml").Open()))
                files.Write("<LaunchBox><File><FileName>alpha.sfc</FileName><GameName>Alpha</GameName></File></LaunchBox>");
            using (var metadata = new StreamWriter(zip.CreateEntry(entryName).Open(), new UTF8Encoding(false)))
                metadata.Write(xml);
            return path;
        }

        private long Build(params string[] records) => LaunchBoxMetadataIndex.BuildFromArchive(ArchiveOf(Xml(records)), Folder);

        private IReadOnlyList<LaunchBoxGame> Search(string query, int limit = 30) => LaunchBoxMetadataIndex.Search(Folder, query, limit);

        // ── Building ────────────────────────────────────────────────────

        [Fact]
        public void BuildCountsGamesAndSkipsBrokenRecords()
        {
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
            long games = Build(
                Game(1, "Alpha"),
                Game(2, "Beta"),
                Game(2, "Beta Again"),
                "<Game><Name>No Id</Name><Platform>Windows</Platform></Game>",
                Game(3, " "),
                "<Game />",
                "<Unknown><Thing>1</Thing></Unknown>");
            Assert.Equal(2, games);
            Assert.True(LaunchBoxMetadataIndex.Exists(Folder));
            Assert.Equal(new[] { LaunchBoxMetadataIndex.IndexFileName }, Directory.GetFiles(Folder).Select(Path.GetFileName));
            Assert.Equal("Beta", Assert.Single(Search("beta")).Title);
        }

        [Fact]
        public void AnArchiveWithoutMetadataIsRefused()
        {
            string archive = ArchiveOf(Xml(Game(1, "Alpha")), "Other.xml");
            Assert.Throws<InvalidDataException>(() => LaunchBoxMetadataIndex.BuildFromArchive(archive, Folder));
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
        }

        [Fact]
        public void AnArchiveWithoutGamesIsRefused()
        {
            Assert.Throws<InvalidDataException>(() => Build(Alt(1, "Alpha")));
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
        }

        [Fact]
        public void DoctypeIsRefusedAndTheOldIndexStays()
        {
            Build(Game(1, "Alpha"));
            string secret = Path.Combine(_dir, "secret.txt");
            File.WriteAllText(secret, "Leaked");
            string xml = "<?xml version=\"1.0\"?>\n<!DOCTYPE LaunchBox [<!ENTITY leak SYSTEM \"" + new Uri(secret).AbsoluteUri + "\">]>\n"
                + "<LaunchBox><Game><DatabaseID>2</DatabaseID><Name>&leak;</Name><Platform>Windows</Platform></Game></LaunchBox>";
            Assert.Throws<XmlException>(() => LaunchBoxMetadataIndex.BuildFromArchive(ArchiveOf(xml), Folder));
            Assert.Empty(Search("leaked"));
            Assert.Equal("Alpha", Assert.Single(Search("alpha")).Title);
            Assert.Single(Directory.GetFiles(Folder));
        }

        [Fact]
        public void RecordsCanComeInAnyOrder()
        {
            Build(
                Image(5, Pic(2), "Screenshot - Gameplay"),
                Image(5, Pic(1), "Box - Front"),
                Alt(5, "Kart Master"),
                Game(5, "Rennspiel", "Nintendo 64", overview: "Fast."));
            var game = Assert.Single(Search("kart master"));
            Assert.Equal("Rennspiel", game.Title);
            Assert.Equal(Url(1), game.ImageUrl);
            var details = LaunchBoxMetadataIndex.Fetch(Folder, "5")!;
            Assert.Equal("Fast.", details.Description);
            Assert.Equal(new[] { Url(2) }, details.Screenshots.Select(s => s.Url));
        }

        // ── Search ──────────────────────────────────────────────────────

        [Fact]
        public void SearchRanksExactThenPrefixThenAllWords()
        {
            Build(
                Game(1, "Super Mario Kart", "Super Nintendo Entertainment System"),
                Game(2, "Mario Kart 64", "Nintendo 64"),
                Game(3, "Mario Kart: Super Circuit", "Nintendo Game Boy Advance"),
                Game(4, "Mario Kart", "Arcade"),
                Game(5, "Kart Racer", "Arcade"),
                Alt(5, "Mario Kart Arcade"),
                Game(6, "Totally Unrelated"),
                Game(7, "Kart Mario Party"));
            Assert.Equal(new[] { "4", "2", "3", "5", "1", "7" }, Search("mario kart").Select(g => g.Id));
            Assert.Equal(new[] { "4", "2" }, Search("Mario  Kart", limit: 2).Select(g => g.Id));
            Assert.Empty(Search("zelda"));
            Assert.Empty(Search("  ?! "));
        }

        [Fact]
        public void SearchMatchesAlternateNamesWithOneResultPerGame()
        {
            Build(
                Game(20, "Rennspiel"),
                Alt(20, "Kart Master"),
                Alt(20, "Kart Master", "Europe"),
                Game(21, "Zelda II: The Adventure of Link", "Nintendo Entertainment System"),
                Alt(21, "Zelda 2"),
                Alt(21, "Zelda II"),
                Game(22, "Zelda"),
                Alt(99, "Zelda Orphan"));
            Assert.Equal("Rennspiel", Assert.Single(Search("Kart Master")).Title);
            Assert.Equal(new[] { "22", "21" }, Search("zelda").Select(g => g.Id));
            // An exact alternate name ranks as exact.
            Assert.Equal("21", Search("Zelda 2")[0].Id);
        }

        [Fact]
        public void SearchFoldsAccentsCaseAndAmpersand()
        {
            Build(
                Game(1, "Pokémon Red", "Nintendo Game Boy"),
                Game(2, "Banjo & Kazooie", "Nintendo 64"),
                Game(3, "Ratchet and Clank", "Sony Playstation 2"),
                Game(4, "ＭＥＧＡ Man™"));
            Assert.Equal("1", Assert.Single(Search("POKEMON red")).Id);
            Assert.Equal("2", Assert.Single(Search("banjo and kazooie")).Id);
            Assert.Equal("2", Assert.Single(Search("banjo kazooie")).Id);
            Assert.Equal("3", Assert.Single(Search("Ratchet & Clank")).Id);
            Assert.Equal("4", Assert.Single(Search("mega man")).Id);
            Assert.Equal("pokemonredandblue", LaunchBoxMetadataIndex.NormalizeKey("Pokémon: Red & Blue!"));
            Assert.Equal("ore", LaunchBoxMetadataIndex.NormalizeKey("Øre™"));
        }

        [Fact]
        public void SearchGivesReleaseDatesPlatformsAndTheBestFrontBox()
        {
            Build(
                Game(30, "Dated Game", "Super Nintendo Entertainment System", date: "1994-03-19T00:00:00-05:00", year: "1994"),
                Image(30, Pic(1), "Box - Front", "Japan"),
                Image(30, Pic(2), "Box - Front", "Europe"),
                Image(30, Pic(3), "Box - Back", "North America"),
                Image(30, Pic(4), "Box - Front", "North America"),
                Game(31, "Year Game", "Arcade", year: "1987"),
                Image(31, Pic(5), "Box - Front", "Japan"),
                Game(32, "Undated Game"));
            var games = Search("game").ToDictionary(g => g.Id);
            Assert.Equal(new LaunchBoxGame("30", "Dated Game", "Super Nintendo Entertainment System", "1994-03-19", Url(4)), games["30"]);
            Assert.Equal(new LaunchBoxGame("31", "Year Game", "Arcade", "1987", Url(5)), games["31"]);
            Assert.Equal(new LaunchBoxGame("32", "Undated Game", "Windows", null, null), games["32"]);
        }

        [Fact]
        public void FileNamesThatAreNotLowerCaseGuidsKeepTheirText()
        {
            string upper = "AABBCCDD-1111-2222-3333-444455556666.jpg";
            Build(
                Game(40, "Odd Files"),
                Image(40, "Some Folder/Odd Name.PNG", "Box - Front"),
                Image(40, upper, "Clear Logo"),
                Image(40, Pic(7, ".png"), "Square"));
            var urls = LaunchBoxMetadataIndex.SearchArtwork(Folder, "odd files",
                new[] { LaunchBoxImageKind.BoxFront, LaunchBoxImageKind.ClearLogo, LaunchBoxImageKind.Square }).Select(i => i.Url);
            Assert.Equal(new[]
            {
                LaunchBoxMetadataIndex.ImageHost + "Some%20Folder/Odd%20Name.PNG",
                LaunchBoxMetadataIndex.ImageHost + upper,
                Url(7, ".png"),
            }, urls);
        }

        // ── FindExact ───────────────────────────────────────────────────

        [Fact]
        public void FindExactPrefersThePlatformThenWindowsThenMostImages()
        {
            Build(
                Game(10, "Doom", "Windows"),
                Image(10, Pic(1), "Box - Front"),
                Game(11, "DOOM", "Super Nintendo Entertainment System"),
                Image(11, Pic(2), "Box - Front"), Image(11, Pic(3), "Box - Back"), Image(11, Pic(4), "Disc"),
                Game(12, "Doom!", "Sony Playstation"),
                Image(12, Pic(5), "Box - Front"), Image(12, Pic(6), "Banner"), Image(12, Pic(7), "Disc"), Image(12, Pic(8), "Disc"),
                Game(13, "Tetris", "Nintendo Entertainment System"),
                Image(13, Pic(9), "Disc"),
                Game(14, "Tetris", "Nintendo Game Boy"),
                Image(14, Pic(10), "Disc"), Image(14, Pic(11), "Disc"),
                Game(15, "Rennspiel", "Nintendo 64"),
                Alt(15, "Kart Master"));
            Assert.Equal("10", LaunchBoxMetadataIndex.FindExact(Folder, "doom")?.Id);
            Assert.Equal("11", LaunchBoxMetadataIndex.FindExact(Folder, "Doom", "super nintendo entertainment system")?.Id);
            Assert.Equal("12", LaunchBoxMetadataIndex.FindExact(Folder, "Doom", "Sony Playstation")?.Id);
            Assert.Equal("10", LaunchBoxMetadataIndex.FindExact(Folder, "Doom", "Nintendo 64")?.Id);
            Assert.Equal("14", LaunchBoxMetadataIndex.FindExact(Folder, "Tetris")?.Id);
            Assert.Equal("13", LaunchBoxMetadataIndex.FindExact(Folder, "Tetris", "Nintendo Entertainment System")?.Id);
            var alternate = LaunchBoxMetadataIndex.FindExact(Folder, "Kart Master");
            Assert.Equal(new LaunchBoxGame("15", "Rennspiel", "Nintendo 64", null, null), alternate);
            Assert.Null(LaunchBoxMetadataIndex.FindExact(Folder, "Doom 2"));
            Assert.Null(LaunchBoxMetadataIndex.FindExact(Folder, "Doo"));
            Assert.Null(LaunchBoxMetadataIndex.FindExact(Folder, ""));
        }

        // ── Fetch ───────────────────────────────────────────────────────

        [Fact]
        public void FetchGivesTheOverviewAndScreenshotsGameplayFirst()
        {
            Build(
                Game(50, "Shooter", "Arcade", overview: "  First line.\r\nSecond line with é and <tags> & more.\n"),
                Image(50, Pic(1), "Screenshot - Game Title"),
                Image(50, Pic(2), "Screenshot - High Scores"),
                Image(50, Pic(3), "Screenshot - Gameplay", "Europe"),
                Image(50, Pic(4), "Screenshot - Gameplay", "North America"),
                Image(50, Pic(5), "Screenshot - Gameplay"),
                Image(50, Pic(6), "Box - Front"),
                Image(50, Pic(7), "Screenshot - Game Select"),
                Game(51, "Silent"));
            var details = LaunchBoxMetadataIndex.Fetch(Folder, "50")!;
            Assert.Equal(GameMetadata.LaunchBoxSource, details.Source);
            Assert.Equal("launchbox", details.Source);
            Assert.Equal("50", details.Id);
            Assert.Equal("Shooter", details.Title);
            Assert.Equal("First line.\nSecond line with é and <tags> & more.", details.Description);
            Assert.Equal(new[] { Url(4), Url(5), Url(3), Url(1), Url(7), Url(2) }, details.Screenshots.Select(s => s.Url));
            Assert.All(details.Screenshots, s => Assert.Equal(s.Url, s.Thumb));
            Assert.Empty(details.Videos);
            Assert.True((DateTime.UtcNow - details.Fetched).TotalMinutes < 1);

            var silent = LaunchBoxMetadataIndex.Fetch(Folder, "51")!;
            Assert.Null(silent.Description);
            Assert.Empty(silent.Screenshots);
            Assert.Null(LaunchBoxMetadataIndex.Fetch(Folder, "52"));
            Assert.Null(LaunchBoxMetadataIndex.Fetch(Folder, "abc"));
            Assert.Null(LaunchBoxMetadataIndex.Fetch(Folder, ""));
        }

        [Fact]
        public void FetchKeepsAtMostTwelveScreenshots()
        {
            var records = new List<string> { Game(60, "Many Shots") };
            for (int i = 1; i <= 15; i++) records.Add(Image(60, Pic(i), "Screenshot - Gameplay"));
            Build(records.ToArray());
            Assert.Equal(Enumerable.Range(1, 12).Select(i => Url(i)), LaunchBoxMetadataIndex.Fetch(Folder, "60")!.Screenshots.Select(s => s.Url));
        }

        // ── SearchArtwork ───────────────────────────────────────────────

        [Fact]
        public void SearchArtworkOrdersByGameThenKindThenRegion()
        {
            Build(
                Game(70, "Racer"),
                Image(70, Pic(1), "Box - Front", "Japan"),
                Image(70, Pic(2), "Box - Front", "North America"),
                Image(70, Pic(3), "Clear Logo"),
                Image(70, Pic(4), "Box - Back"),
                Image(70, Pic(5), "Steam Banner"),
                Image(70, Pic(6), "Banner", "Europe"),
                Image(70, Pic(7), "Fanart - Background"),
                Image(70, Pic(8), "Box - Front"),
                Game(71, "Racer Turbo"),
                Image(71, Pic(9), "Clear Logo", "Europe"),
                Image(71, Pic(10), "Box - Front", "Europe"));
            var images = LaunchBoxMetadataIndex.SearchArtwork(Folder, "racer", new[] { LaunchBoxImageKind.ClearLogo, LaunchBoxImageKind.BoxFront });
            Assert.Equal(new[] { Url(3), Url(2), Url(8), Url(1), Url(9), Url(10) }, images.Select(i => i.Url));
            Assert.Equal(new LaunchBoxImage("70", "Racer", "Windows", LaunchBoxImageKind.BoxFront, "North America", Url(2)), images[1]);
            Assert.Equal("", images[2].Region);
            Assert.Equal("Racer Turbo", images[4].Title);

            var banners = LaunchBoxMetadataIndex.SearchArtwork(Folder, "racer", new[] { LaunchBoxImageKind.Banner, LaunchBoxImageKind.Background });
            Assert.Equal(new[] { Url(5), Url(6), Url(7) }, banners.Select(i => i.Url));
            Assert.Equal(2, LaunchBoxMetadataIndex.SearchArtwork(Folder, "racer", new[] { LaunchBoxImageKind.BoxFront }, limit: 2).Count);
            Assert.Empty(LaunchBoxMetadataIndex.SearchArtwork(Folder, "racer", new[] { LaunchBoxImageKind.Screenshot }));
            Assert.Empty(LaunchBoxMetadataIndex.SearchArtwork(Folder, "racer", Array.Empty<LaunchBoxImageKind>()));
        }

        // ── No index, damaged index ─────────────────────────────────────

        [Fact]
        public void AMissingFolderGivesNothing()
        {
            string missing = Path.Combine(_dir, "nowhere");
            Assert.False(LaunchBoxMetadataIndex.Exists(missing));
            Assert.Empty(LaunchBoxMetadataIndex.Search(missing, "doom"));
            Assert.Null(LaunchBoxMetadataIndex.FindExact(missing, "doom"));
            Assert.Null(LaunchBoxMetadataIndex.Fetch(missing, "1"));
            Assert.Empty(LaunchBoxMetadataIndex.SearchArtwork(missing, "doom", new[] { LaunchBoxImageKind.BoxFront }));
            Assert.False(LaunchBoxMetadataIndex.Exists(""));
            Assert.Empty(LaunchBoxMetadataIndex.Search("", "doom"));
        }

        private void AssertNothing()
        {
            Assert.Empty(Search("alpha"));
            Assert.Null(LaunchBoxMetadataIndex.FindExact(Folder, "alpha"));
            Assert.Null(LaunchBoxMetadataIndex.Fetch(Folder, "1"));
            Assert.Empty(LaunchBoxMetadataIndex.SearchArtwork(Folder, "alpha", new[] { LaunchBoxImageKind.BoxFront }));
        }

        private void BuildAlpha() => Build(Game(1, "Alpha", overview: "Words."), Image(1, Pic(1), "Box - Front"));

        [Fact]
        public void ATruncatedIndexGivesNothing()
        {
            BuildAlpha();
            Assert.Single(Search("alpha"));
            byte[] bytes = File.ReadAllBytes(IndexFile);
            File.WriteAllBytes(IndexFile, bytes[..(bytes.Length / 2)]);
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
            AssertNothing();
            File.WriteAllBytes(IndexFile, bytes[..10]);
            AssertNothing();
            File.WriteAllBytes(IndexFile, Array.Empty<byte>());
            AssertNothing();
        }

        [Fact]
        public void GarbageGivesNothing()
        {
            Directory.CreateDirectory(Folder);
            var random = new Random(7);
            byte[] garbage = new byte[100_000];
            random.NextBytes(garbage);
            File.WriteAllBytes(IndexFile, garbage);
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
            AssertNothing();
        }

        [Fact]
        public void ADamagedNameTableGivesNothingUntilRebuilt()
        {
            BuildAlpha();
            byte[] bytes = File.ReadAllBytes(IndexFile);
            bytes[^3] ^= 0x5A;
            File.WriteAllBytes(IndexFile, bytes);
            AssertNothing();
            BuildAlpha();
            Assert.Equal("Words.", LaunchBoxMetadataIndex.Fetch(Folder, "1")?.Description);
        }

        [Fact]
        public void AnotherFormatVersionIsNoIndex()
        {
            BuildAlpha();
            byte[] bytes = File.ReadAllBytes(IndexFile);
            bytes[8]++;
            File.WriteAllBytes(IndexFile, bytes);
            Assert.False(LaunchBoxMetadataIndex.Exists(Folder));
            AssertNothing();
        }

        // ── Rebuilding ──────────────────────────────────────────────────

        [Fact]
        public async Task ARebuildReplacesTheIndexWhileItIsInUse()
        {
            Build(Game(1, "Old Name", overview: "old"), Game(2, "Other Name", overview: "other"));
            Assert.Equal("Old Name", Search("old name")[0].Title);

            var newer = new List<string> { Game(1, "New Name", overview: "new") };
            for (int i = 2; i < 20_000; i++) newer.Add(Game(i, $"Filler {i}", overview: new string('x', 200)));
            string archive = ArchiveOf(Xml(newer.ToArray()));

            using var stop = new CancellationTokenSource();
            var errors = new List<string>();
            int lookups = 0;
            // Threads of their own: these never let go until the rebuild is done, and the thread pool is every other test's too.
            var readers = Enumerable.Range(0, 3).Select(_ => Task.Factory.StartNew(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var title = Search("name", 5).FirstOrDefault(g => g.Id == "1")?.Title;
                    var description = LaunchBoxMetadataIndex.Fetch(Folder, "1")?.Description;
                    bool old = title == "Old Name" && description is "old" or "new";
                    bool fresh = title == "New Name" && description == "new";
                    if (!old && !fresh) lock (errors) errors.Add($"{title} / {description}");
                    Interlocked.Increment(ref lookups);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

            try
            {
                Assert.Equal(19_999, LaunchBoxMetadataIndex.BuildFromArchive(archive, Folder));
                await Task.Delay(50);
            }
            finally
            {
                // Also when the rebuild failed: the readers would go on for the rest of the run.
                stop.Cancel();
                await Task.WhenAll(readers);
            }

            Assert.Empty(errors);
            Assert.True(lookups > 0);
            Assert.Equal("New Name", LaunchBoxMetadataIndex.FindExact(Folder, "new name")?.Title);
            Assert.Null(LaunchBoxMetadataIndex.FindExact(Folder, "old name"));
            Assert.Equal("new", LaunchBoxMetadataIndex.Fetch(Folder, "1")?.Description);
            Assert.Single(Directory.GetFiles(Folder));
        }
    }
}
