using Scarlett.Services.Downloads;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Whose folder it is, from real manifests in two libraries on disk; and deleting it.</summary>
    public sealed class SteamGameFolderSharedTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-steam-" + Guid.NewGuid().ToString("N"));
        private readonly string[] _libraries;

        public SteamGameFolderSharedTests()
        {
            _libraries = new[] { Path.Combine(_root, "Steam", "steamapps"), Path.Combine(_root, "SteamLibrary", "steamapps") };
            foreach (var library in _libraries) Directory.CreateDirectory(Path.Combine(library, "common"));
        }

        public void Dispose() => SteamGameFolder.Delete(_root);

        private string Manifest(int app, string? installdir, int library = 0)
        {
            string file = Path.Combine(_libraries[library], $"appmanifest_{app}.acf");
            string line = installdir == null ? "" : $"\t\"installdir\"\t\t\"{installdir.Replace(@"\", @"\\")}\"\n";
            File.WriteAllText(file, $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{app}\"\n{line}\t\"StateFlags\"\t\t\"4\"\n}}\n");
            return file;
        }

        private string? Own(string manifest) => SteamGameFolder.Own(manifest, _libraries, out _);

        [Fact]
        public void AFolderNoOtherAppUsesIsItsOwn()
        {
            string manifest = Manifest(1, "Hades");
            Manifest(2, "Hades II");                 // starts the same, is another folder
            Manifest(3, "Hades", library: 1);        // the same name in the other library
            Assert.Equal(Path.Combine(_libraries[0], "common", "Hades"), Own(manifest));
        }

        [Theory]
        [InlineData("Half-Life", "Half-Life")]       // two apps in one folder
        [InlineData("Half-Life", "half-life")]
        [InlineData("Half-Life", @"Half-Life\mod")]  // the other lies inside this one
        [InlineData(@"Half-Life\mod", "Half-Life")]  // and the other way round
        [InlineData("Half-Life", @"Portal\..\Half-Life")]
        [InlineData("Half-Life", null)]              // the other names no folder: it could be any
        public void AFolderAnotherAppUsesIsNot(string mine, string? other)
        {
            string manifest = Manifest(1, mine);
            Manifest(2, other);
            Assert.Null(Own(manifest));
        }

        [Fact]
        public void AnotherLibrarysAppCountsToo()
        {
            string manifest = Manifest(1, "Hades");
            Manifest(2, @"..\..\..\Steam\steamapps\common\Hades", library: 1);
            Assert.Null(Own(manifest));
        }

        [Fact]
        public void AManifestThatCannotBeReadRefuses()
        {
            string manifest = Manifest(1, "Hades"), other = Manifest(2, "Portal");
            Assert.NotNull(Own(manifest));
            using (new FileStream(other, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Null(Own(manifest));
            File.WriteAllText(other, "");            // cut short by a power loss
            Assert.Null(Own(manifest));
            File.Delete(other);
            using (new FileStream(manifest, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Null(Own(manifest));
        }

        [Fact]
        public void AManifestWithoutAFolderRefuses()
        {
            Assert.Null(Own(Manifest(1, null)));
            Assert.Null(Own(Manifest(1, "")));
            Assert.Null(Own(Manifest(1, "..")));
        }

        [Fact]
        public void ALibraryListedTwiceIsNotAnotherApp()
        {
            string manifest = Manifest(1, "Hades");
            Assert.NotNull(SteamGameFolder.Own(manifest, new[] { _libraries[0], _libraries[0].ToUpperInvariant() }, out _));
        }

        [Fact]
        public void ReadOnlyFilesGoToo()
        {
            string game = Path.Combine(_libraries[0], "common", "Hades"), data = Path.Combine(game, "data");
            Directory.CreateDirectory(data);
            string file = Path.Combine(data, "pak.bin");
            File.WriteAllText(file, "x");
            File.SetAttributes(file, FileAttributes.ReadOnly);
            SteamGameFolder.Delete(game);
            Assert.False(Directory.Exists(game));
            SteamGameFolder.Delete(game);            // gone already: nothing to do
        }
    }
}
