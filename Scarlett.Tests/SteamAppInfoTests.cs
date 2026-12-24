using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Steam's own cache of the apps it knows (appcache\appinfo.vdf, binary): it says which are games and which are software,
    /// and their names in other languages. Read wrongly, the Library loses games or fills with tools.
    /// </summary>
    public sealed class SteamAppInfoTests : IDisposable
    {
        private readonly string _steam = Path.Combine(Path.GetTempPath(), "scarlett-appinfo-" + Guid.NewGuid().ToString("N"));
        private string Info => Path.Combine(_steam, "appcache", "appinfo.vdf");
        private DateTime _written = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

        public SteamAppInfoTests() => Directory.CreateDirectory(Path.Combine(_steam, "appcache"));
        public void Dispose() => Directory.Delete(_steam, recursive: true);

        private const uint V27 = 0x07564427, V28 = 0x07564428, V29 = 0x07564429;

        /// <summary>A file as Steam writes it, by the format's version: 29 keeps the key names in a table at the end.</summary>
        private sealed class CacheFile(uint version)
        {
            private readonly MemoryStream _apps = new();
            private readonly List<string> _keys = new();

            private static void Text(BinaryWriter w, string text) { w.Write(Encoding.UTF8.GetBytes(text)); w.Write((byte)0); }

            private void Entry(BinaryWriter w, byte type, string key)
            {
                w.Write(type);
                if (version != V29) { Text(w, key); return; }
                if (!_keys.Contains(key)) _keys.Add(key);
                w.Write(_keys.IndexOf(key));
            }

            public CacheFile App(int id, string name, string? type, string? japanese = null)
            {
                using var body = new MemoryStream();
                using var w = new BinaryWriter(body);
                w.Write(new byte[version == V27 ? 40 : 60]); // state, times, token, hashes
                Entry(w, 0, "appinfo");
                Entry(w, 2, "appid"); w.Write(id);
                Entry(w, 0, "common");
                Entry(w, 1, "name"); Text(w, name);
                if (type != null) { Entry(w, 1, "type"); Text(w, type); }
                if (japanese != null)
                {
                    Entry(w, 0, "name_localized");
                    Entry(w, 1, "japanese"); Text(w, japanese);
                    w.Write((byte)8);
                }
                Entry(w, 7, "store_asset_mtime"); w.Write(1765900000L);
                w.Write(new byte[] { 8, 8, 8 }); // the ends of common, appinfo and the whole
                w.Flush();
                _apps.Write(BitConverter.GetBytes(id));
                _apps.Write(BitConverter.GetBytes((int)body.Length));
                _apps.Write(body.ToArray());
                return this;
            }

            public byte[] Bytes()
            {
                using var file = new MemoryStream();
                using var w = new BinaryWriter(file);
                w.Write(version);
                w.Write(1); // universe
                if (version == V29) w.Write(16L + _apps.Length + 4);
                w.Write(_apps.ToArray());
                w.Write(0); // no more apps
                if (version == V29)
                {
                    w.Write(_keys.Count);
                    foreach (var key in _keys) Text(w, key);
                }
                w.Flush();
                return file.ToArray();
            }
        }

        private Dictionary<string, SteamAppInfo.App> Read(byte[] file, params string[] wanted)
        {
            File.WriteAllBytes(Info, file);
            return SteamAppInfo.Read(_steam, wanted.Length == 0 ? null : wanted);
        }

        [Theory]
        [InlineData(V27)]
        [InlineData(V28)]
        [InlineData(V29)]
        public void EveryAppsNameTypeAndTranslationIsRead(uint version)
        {
            var apps = Read(new CacheFile(version)
                .App(1145360, "Hades", "Game", japanese: "ハデス")
                .App(431960, "Wallpaper Engine", "Application")
                .App(1493710, "Proton Experimental", "Tool")
                .App(70, "Half-Life é", null).Bytes());

            Assert.Equal(new[] { "1145360", "431960", "1493710", "70" }, apps.Keys);
            Assert.Equal(("Hades", true, false), (apps["1145360"].Name, apps["1145360"].IsGame, apps["1145360"].IsSoftware));
            Assert.Equal("ハデス", apps["1145360"].LocalizedNames?["japanese"]);
            Assert.Equal((false, true), (apps["431960"].IsGame, apps["431960"].IsSoftware));
            Assert.Null(apps["431960"].LocalizedNames);
            Assert.Equal((false, false), (apps["1493710"].IsGame, apps["1493710"].IsSoftware));
            Assert.Equal(("Half-Life é", true), (apps["70"].Name, apps["70"].IsGame)); // no type: better listed than lost
        }

        [Fact]
        public void OnlyTheAppsAskedForAreRead()
        {
            var file = new CacheFile(V28).App(10, "Counter-Strike", "game").App(70, "Half-Life", "game").App(440, "Team Fortress 2", "game").Bytes();
            Assert.Equal("Half-Life", Assert.Single(Read(file, "70", "999")).Value.Name);
        }

        [Fact]
        public void AFileCutShortKeepsTheAppsBeforeTheCut()
        {
            var file = new CacheFile(V28).App(70, "Half-Life", "game").App(440, new string('x', 200), "game").Bytes();
            Assert.Equal(new[] { "70" }, Read(file[..^150]).Keys);
        }

        [Fact]
        public void AFileOfAFormatNotKnownYetOrNoFileGivesNothing()
        {
            Assert.Empty(SteamAppInfo.Read(_steam, null));
            Assert.Empty(Read(new CacheFile(0x07564430).App(70, "Half-Life", "game").Bytes()));
        }

        // ── All: what the file said before is kept while Steam writes it ──

        /// <summary>Writes Steam's file with these apps, cut short by <paramref name="cut"/> bytes; each a minute after the last.</summary>
        private void Write(int cut, params (int Id, string Name, string Type)[] apps)
        {
            var file = new CacheFile(V27);
            foreach (var (id, name, type) in apps) file.App(id, name, type);
            File.WriteAllBytes(Info, file.Bytes()[..^cut]);
            File.SetLastWriteTimeUtc(Info, _written = _written.AddMinutes(1));
        }

        [Fact]
        public void SoftwareIsToldFromGames()
        {
            Write(0, (993090, "Lossless Scaling", "Application"), (1030300, "Silksong", "Game"));
            var apps = SteamAppInfo.All(_steam);
            Assert.True(apps["993090"].IsSoftware);
            Assert.False(apps["1030300"].IsSoftware);
        }

        [Fact]
        public void AFileCutShortKeepsWhatItSaidBeforeAndIsReadAgainOnceItIsWhole()
        {
            Write(0, (993090, "Lossless Scaling", "Application"));
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);

            // Steam is half way through writing it: the new game is in, Lossless Scaling isn't yet.
            Write(30, (1030300, "Silksong", "Game"), (993090, "Lossless Scaling", "Application"));
            var half = SteamAppInfo.All(_steam);
            Assert.True(half["993090"].IsSoftware);
            Assert.Equal("Silksong", half["1030300"].Name);

            Write(0, (1030300, "Silksong", "Game"), (993090, "Lossless Scaling 3", "Application"));
            Assert.Equal("Lossless Scaling 3", SteamAppInfo.All(_steam)["993090"].Name);
        }

        [Fact]
        public void AnAppAWholeFileNoLongerHasIsNotKept()
        {
            void Now(CacheFile file)
            {
                File.WriteAllBytes(Info, file.Bytes());
                File.SetLastWriteTimeUtc(Info, _written = _written.AddMinutes(1));
            }
            Now(new CacheFile(V29).App(1030300, "Silksong", "Game").App(993090, "Lossless Scaling", "Application"));
            Assert.Equal(2, SteamAppInfo.All(_steam).Count);
            Now(new CacheFile(V29).App(1030300, "Silksong", "Game"));
            Assert.Equal(new[] { "1030300" }, SteamAppInfo.All(_steam).Keys);
        }

        [Fact]
        public void AFileCutBetweenTwoAppsOrNotThereOrEmptyKeepsWhatItSaidBefore()
        {
            Write(0, (993090, "Lossless Scaling", "Application"));
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);

            Write(4, (1030300, "Silksong", "Game")); // the end mark is missing
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);
            File.Delete(Info);
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);
            File.WriteAllBytes(Info, new byte[64]); // made, not written yet
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);
        }

        [Fact]
        public void AFileSteamHasOpenIsTriedAgainAtTheNextCall()
        {
            Write(0, (993090, "Lossless Scaling", "Application"));
            Assert.True(SteamAppInfo.All(_steam)["993090"].IsSoftware);
            Write(0, (993090, "Lossless Scaling 3", "Application"));
            using (new FileStream(Info, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Equal("Lossless Scaling", SteamAppInfo.All(_steam)["993090"].Name);
            Assert.Equal("Lossless Scaling 3", SteamAppInfo.All(_steam)["993090"].Name);
        }
    }
}
