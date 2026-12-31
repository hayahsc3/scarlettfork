using Scarlett.Extensions;
using Scarlett.Plugins;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What the app deletes by a name it read or by a pattern: only what is Scarlett's goes, whatever the name says. Each test
    /// puts files that must stay all around. A folder deleted with everything in it is only allowed in the files listed at the end.
    /// </summary>
    public sealed class AppDeletionTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-deletion-" + Guid.NewGuid().ToString("N"));

        // Three folders down, so a name that climbs a few folders out of the store still ends in this test's own folder. One that
        // starts at a drive, or climbs further, doesn't: Path.Combine drops the store for it. Those are only ever looked up.
        private string Store => Path.Combine(_root, "player", "app", "store");

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private string Add(params string[] path)
        {
            string file = Path.Combine(path.Prepend(_root).ToArray());
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "keep");
            return file;
        }

        private static void AllThere(IEnumerable<string> files, string after)
        {
            var gone = files.Where(f => !File.Exists(f)).ToList();
            Assert.True(gone.Count == 0, $"{after} deleted files that aren't its own:\n" + string.Join("\n", gone));
        }

        // ── Themes and plugins ───────────────────────────────────────────

        private const string Outside = "<an absolute path>";

        /// <summary>Names that end inside this test's folder, whatever a store does with them, so removing them can be tried.</summary>
        public static TheoryData<string> NamesThatLeadElsewhere() => new()
        {
            "", " ", ".", "..", @"..\..\outside", "../../outside", @"..\outside", @"a\..\..\outside", @"a\..\..\..\outside", "a/../../outside", @"..\..\..\outside",
            // Windows drops trailing dots and spaces and ignores case, so these are the good package's folder.
            "example.good.", "example.good ", "EXAMPLE.GOOD", @"example.good\", @".\example.good", "example.good::$INDEX_ALLOCATION",
            "staging", "data", Outside,
        };

        /// <summary>Names that end outside it: a drive's root or current folder, another computer, or too many folders up.</summary>
        public static TheoryData<string> NamesThatLeadOutOfTheTest() => new()
        {
            @"\", "/", "C:", @"C:\", "C:outside", "C:/outside", @"C:\Users", @"\outside", @"\\server\share\outside", @"\\?\C:\outside", @"..\..\..\..\..\outside", "../../../../../../../../../../../..",
        };

        /// <summary>
        /// Asked before anything is removed: a store that took the name at its word would still delete only in this test's folder.
        /// Where that isn't certain the test ends here, so a mistake in the app can't cost whoever runs the tests their files.
        /// </summary>
        private void OnlyIfItStaysInTheTest(string name, params string[] paths)
        {
            foreach (string path in paths) Assert.True(StaysInTheTest(path), $"\"{name}\" leads to {path}, outside this test's folder, so removing it isn't tried; list it in NamesThatLeadOutOfTheTest.");
        }

        private bool StaysInTheTest(string path) =>
            Path.IsPathFullyQualified(path) && Path.GetFullPath(path).StartsWith(Path.GetFullPath(_root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        [Theory]
        [MemberData(nameof(NamesThatLeadElsewhere))]
        public void AThemeWithAnIdThatLeadsElsewhereDeletesNothing(string id)
        {
            var (name, stay) = Surround(id, ThemeStore.ThemesFolder);
            File.WriteAllText(Path.Combine(Store, "index.json"), Index("themes", name));
            OnlyIfItStaysInTheTest(name, Path.Combine(Store, ThemeStore.ThemesFolder, name));
            var store = new ThemeStore(Store, PackageArchiveTests.Official);
            Assert.Equal(new[] { "example.good" }, store.Index.Themes.Keys);
            Assert.Equal(StoreResult.NotInstalled, store.Remove(name));
            AllThere(stay, $"Removing the theme \"{name}\"");
            store.CleanUp();
            AllThere(stay, $"The themes' clean-up with \"{name}\" in the index");
        }

        [Theory]
        [MemberData(nameof(NamesThatLeadElsewhere))]
        public void APluginWithAnIdThatLeadsElsewhereDeletesNothing(string id)
        {
            var (name, stay) = Surround(id, "");
            File.WriteAllText(Path.Combine(Store, "index.json"), Index("plugins", name));
            OnlyIfItStaysInTheTest(name, Path.Combine(Store, name), Path.Combine(Store, "data", name + ".json"));
            var store = new PluginStore(Store);
            Assert.Equal(new[] { "example.good" }, store.Index.Plugins.Keys);
            Assert.Equal(StoreResult.NotInstalled, store.Remove(name));
            AllThere(stay, $"Removing the plugin \"{name}\"");
            store.CleanUp();
            AllThere(stay, $"The plugins' clean-up with \"{name}\" in the index");
        }

        /// <summary>
        /// Only the index is read here, never a store: were one of these let through, removing it would delete a drive or the
        /// folder the tests run in. A store only removes what its index has.
        /// </summary>
        [TheoryOnWindows] // elsewhere \ and C: are part of an ordinary name
        [MemberData(nameof(NamesThatLeadOutOfTheTest))]
        public void AnIdThatLeadsToADriveOrAnotherComputerIsNeverInTheIndex(string id)
        {
            Assert.False(StaysInTheTest(Path.Combine(Store, id)), $"\"{id}\" stays in the test's folder; it belongs in NamesThatLeadElsewhere, where removing it is tried.");
            Assert.False(Scarlett.Layout.ThemeLoader.IsPackageId(id));
            Assert.Equal(new[] { "example.good" }, ThemeIndex.Parse(System.Text.Encoding.UTF8.GetBytes(Index("themes", id)))!.Themes.Keys);
            Assert.Equal(new[] { "example.good" }, PluginIndex.Parse(System.Text.Encoding.UTF8.GetBytes(Index("plugins", id)))!.Plugins.Keys);
        }

        [Theory]
        [InlineData("")]
        [InlineData(".")]
        [InlineData("..")]
        [InlineData(@"..\..\outside")]
        [InlineData("../1-aaaaaaaa")]
        [InlineData("1-aaaaaaaa.")]
        [InlineData("1-aaaaaaaa ")]
        [InlineData(@"C:\1-aaaaaaaa")]
        public void AKeptVersionInAFolderElsewhereIsForgotten(string folder)
        {
            string version(string name) => $$"""{ "folder": {{JsonSerializer.Serialize(name)}}, "version": "1", "hash": "{{new string('a', 64)}}" }""";
            byte[] index(string list) => System.Text.Encoding.UTF8.GetBytes($$"""
                { "format": 1, "{{list}}": { "example.good": { "name": "G", "current": {{version("2-aaaaaaaa")}}, "previous": {{version(folder)}} } } }
                """);
            Assert.Null(ThemeIndex.Parse(index("themes"))!.Themes["example.good"].Previous);
            Assert.Null(PluginIndex.Parse(index("plugins"))!.Plugins["example.good"].Previous);
        }

        /// <summary>The name to try, and the files around the store and inside its good package, all of which must stay.</summary>
        private (string Name, string[] Stay) Surround(string id, string packages)
        {
            var stay = new[]
            {
                Add("keep.txt"), Add("outside", "keep.txt"), Add("player", "keep.txt"), Add("player", "outside", "keep.txt"), Add("player", "app", "keep.txt"),
                Add("player", "app", "outside", "keep.txt"), Add("player", "app", "store", "keep.txt"),
                Path.Combine(Store, packages, "example.good", "1-aaaaaaaa", "keep.txt"),
            };
            Add(Path.GetRelativePath(_root, stay[^1]));
            return (id == Outside ? Path.Combine(_root, "outside") : id, stay);
        }

        private static string Index(string list, string id)
        {
            string entry = $$"""{ "name": "X", "current": { "folder": "1-aaaaaaaa", "version": "1", "hash": "{{new string('a', 64)}}" } }""";
            return $$"""{ "format": 1, "{{list}}": { {{JsonSerializer.Serialize(id)}}: {{entry}}, "example.good": {{entry}} } }""";
        }

        // ── Files by a pattern ───────────────────────────────────────────

        [Fact]
        public void OnlyDownloadedSetupFilesGoAfterAnUpdate()
        {
            var go = new[] { Add("ScarlettSetup-0.2.7-x64.exe"), Add("ScarlettSetup-0.2.8.75-arm64.exe") };
            var stay = new[]
            {
                Add("ScarlettSetup.exe"), Add("MyScarlettSetup-0.2.7-x64.exe"), Add("ScarlettSetup-0.2.7-x64.exe.log"), Add("ScarlettSetup-notes.txt"), Add("scarlett-settings.json"),
                Add("Drivers", "ScarlettSetup-0.2.7-x64.exe"), Add("ScarlettSetup-folder.exe", "keep.txt"),
            };
            Assert.Equal(2, UpdateInstallers.DeleteOld(_root));
            AllThere(stay, "Clearing old setup files");
            Assert.All(go, f => Assert.False(File.Exists(f), $"{Path.GetFileName(f)} (110 MB) was left behind."));
            Assert.Equal(0, UpdateInstallers.DeleteOld(Path.Combine(_root, "missing")));
        }

        [Fact]
        public void BuildingTheLaunchBoxIndexClearsOnlyItsOwnUnfinishedFiles()
        {
            string name = LaunchBoxMetadataIndex.IndexFileName;
            string left = Add("index", name + ".0123.tmp");
            var stay = new[]
            {
                Add("index", "other.0123.tmp"), Add("index", name + ".tmp.bak"), Add("index", "my-" + name + ".0123.tmp"), Add("index", "keep.txt"),
                Add("index", "more", name + ".0123.tmp"), Add(name + ".0123.tmp"),
            };
            string archive = Path.Combine(_root, "Metadata.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            using (var metadata = new StreamWriter(zip.CreateEntry("Metadata.xml").Open()))
                metadata.Write("<LaunchBox><Game><Name>Alpha</Name><DatabaseID>1</DatabaseID><Platform>Windows</Platform></Game></LaunchBox>");
            LaunchBoxMetadataIndex.BuildFromArchive(archive, Path.Combine(_root, "index"));
            AllThere(stay.Append(archive), "Building the LaunchBox index");
            Assert.False(File.Exists(left), "An unfinished index of an earlier build was left behind.");
        }

        // ── Whole folders ────────────────────────────────────────────────

        /// <summary>
        /// Every deletion of a folder with everything in it, as the code has it, by file; the same one twice is listed twice. What
        /// proves that it takes the right folder is said beside it.
        /// </summary>
        private static readonly Dictionary<string, string[]> WholeFolders = new(StringComparer.Ordinal)
        {
            // The stores' folders: this file, ThemeStoreTests, PluginStoreTests.
            ["Scarlett/Extensions/PackageFolders.cs"] = new[] { "Directory.Delete(path, recursive: true)" },
            // A version folder an install left: this file, ThemeStoreTests, PluginStoreTests.
            ["Scarlett/Extensions/ThemeStore.cs"] = new[] { "Directory.Delete(target, recursive: true)" },
            ["Scarlett/Plugins/PluginStore.cs"] = new[] { "Directory.Delete(target, recursive: true)" },
            // One clip in the cache folder, its name kept to letters, digits and _. Read only, no test.
            ["Scarlett/Services/ClipRecorder.cs"] = new[] { "Directory.Delete(dir, recursive: true)" },
            // A Steam game's own folder: SteamGameFolderTests.
            ["Scarlett/Services/Downloads/SteamGameFolder.cs"] = new[] { "root.Delete(recursive: true)" },
            // An old copy of an Epic save, in Scarlett's own save-backups folder: EpicSaveRulesTests.
            ["Scarlett/Services/Downloads/EpicSaves.cs"] = new[] { "Directory.Delete(old, recursive: true)" },
            // The installer's own temporary folder, made by that run. Read only, no test.
            ["Installer/Setup.cs"] = new[] { "Directory.Delete(_work, true)" },
        };

        [Fact]
        public void AFolderIsDeletedWithEverythingInItOnlyWhereItWasReviewed()
        {
            var found = ElevatedScripts.Sources().SelectMany(f => WholeFolderDeletions(string.Join("\n", f.Lines)).Select(d => (f.Path, Deletion: d))).ToList();
            Assert.Contains(("Scarlett/Extensions/PackageFolders.cs", "Directory.Delete(path, recursive: true)"), found); // the search itself works
            var unknown = found.GroupBy(d => d).Where(g => g.Count() > WholeFolders.GetValueOrDefault(g.Key.Path, Array.Empty<string>()).Count(d => d == g.Key.Deletion))
                .Select(g => $"{g.Key.Path}: {g.Key.Deletion}" + (g.Count() > 1 ? $" ({g.Count()} times)" : "")).ToList();
            Assert.True(unknown.Count == 0, "A folder is deleted here with everything in it, and a wrong path would take a player's files:\n" + string.Join("\n", unknown)
                + "\nAdd a test that proves what it can delete (also for an empty name, \"..\" and an absolute path), then add it to WholeFolders in AppDeletionTests.");
        }

        [Fact]
        public void EveryWayToDeleteAWholeFolderIsFound()
        {
            Assert.Equal(new[] { "Directory.Delete(a, true)", "Directory.Delete(Path.Combine(a, \"b\"), recursive: true)", "folder.Delete(true)", "new DirectoryInfo(a).Delete(recursive: true)", "Directory.Delete( a, true)",
                    "Directory.Delete(a, all)", "Directory.Delete(a, recursive: !IsLink(a))", "Directory.Delete(a, Keep(a, b) == false)", "folder.Delete(recursive: all)" },
                WholeFolderDeletions("Directory.Delete(a, true); File.Delete(a); Directory.Delete(Path.Combine(a, \"b\"), recursive: true);\nfolder.Delete(true); new DirectoryInfo(a).Delete(recursive: true);\n"
                    + "Directory.Delete(a); Directory.Delete(a, false); Directory.Delete(\n    a,\n    true);\nDirectory.Delete(a, all); Directory.Delete(a, recursive: !IsLink(a)); Directory.Delete(a, Keep(a, b) == false);\n"
                    + "folder.Delete(recursive: all); folder.Delete(recursive: false); folder.Delete(); Directory.Delete(a, recursive: false); Directory.Delete(Path.Combine(a, b)); File.Delete(Path.Combine(a, Name(b, true)));"));
        }

        /// <summary>Whatever the second argument is, unless it is plainly false.</summary>
        private static IEnumerable<string> WholeFolderDeletions(string code)
        {
            // The arguments up to the bracket that closes the call.
            foreach (Match m in Regex.Matches(code, @"(new \w+\([^()]*\)|[\w.?!]*)\.Delete\((?<arguments>([^();]|(?<open>\()|(?<-open>\)))*)(?(open)(?!))\)", RegexOptions.CultureInvariant))
            {
                // Without what is in brackets of its own, the commas left are the call's.
                string flat = m.Groups["arguments"].Value, inner;
                while ((inner = Regex.Replace(flat, @"\([^()]*\)", "")) != flat) flat = inner;
                string[] arguments = flat.Split(',');
                string last = arguments[^1].Trim(), value = Regex.Replace(last, @"^recursive:\s*", "");
                if (value != "false" && (arguments.Length > 1 || value != last || value == "true")) yield return Regex.Replace(m.Value, @"\s+", " ");
            }
        }
    }
}
