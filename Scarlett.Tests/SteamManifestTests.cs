using Scarlett.Services.Library;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Which games Steam's own files say are installed: libraryfolders.vdf and appmanifest_*.acf, as Steam writes them.</summary>
    public sealed class SteamManifestTests
    {
        private static readonly Dictionary<string, SteamAppInfo.App> NothingKnown = new();

        private static string Manifest(string id = "1145360", string name = "Hades", string? flags = "4", string folder = "Hades") =>
            "\"AppState\"\n{\n\t\"appid\"\t\t\"" + id + "\"\n\t\"universe\"\t\t\"1\"\n\t\"name\"\t\t\"" + name + "\"\n"
            + (flags == null ? "" : "\t\"StateFlags\"\t\t\"" + flags + "\"\n")
            + "\t\"installdir\"\t\t\"" + folder + "\"\n\t\"LastUpdated\"\t\t\"1765000000\"\n\t\"LastPlayed\"\t\t\"1765900000\"\n"
            + "\t\"InstalledDepots\"\n\t{\n\t\t\"1145361\"\n\t\t{\n\t\t\t\"manifest\"\t\t\"4021512011\"\n\t\t\t\"size\"\t\t\"99\"\n\t\t}\n\t}\n"
            + "\t\"UserConfig\"\n\t{\n\t\t\"language\"\t\t\"english\"\n\t\t\"installdir\"\t\t\"elsewhere\"\n\t}\n}\n";

        [Fact]
        public void AnInstalledGameIsReadWithItsNameFolderAndLastPlayed()
        {
            // The values inside its blocks (UserConfig) are not the game's own.
            Assert.Equal(new SteamManifest.Installed("1145360", "Hades", "Hades", 1765900000, IsSoftware: null),
                SteamManifest.Read(Manifest(), NothingKnown));
            // Windows line ends, as a file edited or copied by hand has.
            Assert.Equal("Hades", SteamManifest.Read(Manifest().Replace("\n", "\r\n"), NothingKnown)?.Name);
        }

        [Theory]
        [InlineData("4", true)]      // installed
        [InlineData("6", true)]      // installed, an update waits
        [InlineData("1030", true)]   // installed, updating now
        [InlineData("2", false)]
        [InlineData("1026", false)]  // its first download still going
        [InlineData("", false)]
        [InlineData("four", false)]
        [InlineData(null, false)]
        public void OnlyAFullyInstalledGameIsListedAlsoWhileItUpdates(string? flags, bool listed)
        {
            Assert.True(listed == (SteamManifest.Read(Manifest(flags: flags), NothingKnown) != null),
                $"A game with StateFlags \"{flags}\" should {(listed ? "" : "not ")}be in the Library.");
        }

        [Theory]
        [InlineData("228980", "Steamworks Common Redistributables")]
        [InlineData("250820", "SteamVR")]
        [InlineData("1628350", "Steam Linux Runtime 3.0 (sniper)")]
        [InlineData("3000001", "Proton 11.0")]
        [InlineData("3000002", "Steam Linux Runtime 5.0")]
        public void SteamsOwnToolsAreNoGamesEvenWhenItsCacheCantBeRead(string id, string name)
        {
            Assert.Null(SteamManifest.Read(Manifest(id, name), NothingKnown));
        }

        [Theory]
        [InlineData("Game", true, false)]
        [InlineData("game", true, false)]
        [InlineData(null, true, null)]           // the cache has the app but no type: it stays where it was listed before
        [InlineData("Application", true, true)]  // software: under Apps
        [InlineData("Tool", false, null)]
        [InlineData("DLC", false, null)]
        [InlineData("Music", false, null)]
        public void SteamsTypeDecidesBetweenGamesAppsAndNeither(string? type, bool listed, bool? software)
        {
            var known = new Dictionary<string, SteamAppInfo.App> { ["431960"] = new("Wallpaper Engine", type) };
            var app = SteamManifest.Read(Manifest("431960", "Wallpaper Engine"), known);
            Assert.Equal(listed, app != null);
            Assert.Equal(software, app?.IsSoftware);
        }

        [Theory]
        [InlineData("Tom \\\"Ace\\\" Clancy", "Tom \"Ace\" Clancy")]
        [InlineData("原神 – Édition spéciale", "原神 – Édition spéciale")]
        [InlineData("Fate//hollow {ataraxia}", "Fate//hollow {ataraxia}")]
        public void NamesWithQuotesBracesSlashesAndOtherAlphabetsAreKept(string written, string name)
        {
            var app = SteamManifest.Read(Manifest(name: written, folder: "Éditeur\\\\ゲーム"), NothingKnown);
            Assert.Equal(name, app?.Name);
            Assert.Equal(@"Éditeur\ゲーム", app?.Folder);
        }

        [Fact]
        public void AManifestCutShortAnywhereNeverStopsTheScanNorGivesAHalfName()
        {
            // Its folder may be missing or cut short: not checked here.
            string text = Manifest();
            for (int length = 0; length < text.Length; length++)
            {
                var app = SteamManifest.Read(text[..length], NothingKnown);
                Assert.True(app == null || app is { AppId: "1145360", Name: "Hades" }, $"Cut at {length}: {app}");
            }
        }

        [Fact]
        public void SomethingThatIsNoManifestIsNoGame()
        {
            Assert.Null(SteamManifest.Read("", NothingKnown));
            Assert.Null(SteamManifest.Read("\0\0\0\0\0\0", NothingKnown)); // what a power cut leaves
            Assert.Null(SteamManifest.Read("\"Other\"\n{\n\t\"appid\"\t\t\"1\"\n\t\"name\"\t\t\"x\"\n\t\"StateFlags\"\t\t\"4\"\n}", NothingKnown));
            Assert.Null(SteamManifest.Read(Manifest(id: ""), NothingKnown));
            Assert.Null(SteamManifest.Read(Manifest(name: ""), NothingKnown));
        }

        // ── Library folders ──

        private const string Folders = """
            "libraryfolders"
            {
            	"contentstatsid"		"-1"
            	// Steam's own folder comes first }
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            		"label"		""
            		"apps"
            		{
            			"228980"		"424242"
            		}
            	}
            	"1"
            	{
            		"path"		"D:\\Spiele & Jeux é\\ゲーム {1}"
            		"apps"
            		{
            			"1145360"		"1"
            		}
            	}
            	"2"
            	{
            		"label"		"no path"
            	}
            	"3"
            	{
            		"path"		"E:\\SteamLibrary"
            	}
            }
            """;

        [Fact]
        public void EveryLibraryDriveIsFound()
        {
            Assert.Equal(new[]
            {
                Path.Combine(@"C:\Program Files (x86)\Steam", "steamapps"),
                Path.Combine(@"D:\Spiele & Jeux é\ゲーム {1}", "steamapps"),
                Path.Combine(@"E:\SteamLibrary", "steamapps"),
            }, SteamManifest.LibraryFolders(Folders));
        }

        [Fact]
        public void AnOlderSteamsSpellingIsReadToo()
        {
            Assert.Equal(3, SteamManifest.LibraryFolders(Folders.Replace("\"libraryfolders\"", "\"LibraryFolders\"").Replace("\"path\"", "\"Path\"")).Count());
        }

        [Fact]
        public void AFileCutShortKeepsTheFoldersBeforeTheCut()
        {
            int cut = Folders.IndexOf("\"apps\"", Folders.IndexOf("ゲーム", System.StringComparison.Ordinal), System.StringComparison.Ordinal);
            Assert.Equal(2, SteamManifest.LibraryFolders(Folders[..cut]).Count());
            Assert.Empty(SteamManifest.LibraryFolders(""));
        }
    }
}
