using Scarlett.Services.Downloads;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SteamGameFolderTests
    {
        private static readonly string[] Libraries = { @"C:\Program Files (x86)\Steam\steamapps", @"D:\SteamLibrary\steamapps" };

        /// <summary>The folder as the library makes it from the record's "installdir" (GameSources).</summary>
        private static bool MayDelete(string? installdir, int library = 1) =>
            SteamGameFolder.MayDelete(Path.Combine(Libraries[library], "common", installdir ?? ""), Libraries);

        [Theory]
        [InlineData("Hades")]
        [InlineData("Half-Life 2")]
        [InlineData("S.T.A.L.K.E.R. 2")]
        [InlineData(@"Publisher\Game")]
        public void AGamesOwnFolderMayGo(string installdir)
        {
            Assert.True(MayDelete(installdir, 0));
            Assert.True(MayDelete(installdir, 1));
        }

        [Theory]
        [InlineData(null)]              // the record has no "installdir": this was steamapps\common, every game in it
        [InlineData("")]
        [InlineData(" ")]
        [InlineData(".")]
        [InlineData("...")]
        [InlineData(@"\")]
        [InlineData("..")]              // steamapps
        [InlineData(@"..\..")]          // the library
        [InlineData(@"Hades\..")]
        [InlineData(@"..\common")]
        [InlineData(@"..\common\")]
        [InlineData(@"..\commonplace")]
        [InlineData(@"..\workshop")]
        [InlineData(@"C:\Windows")]     // a full path takes the place of the library's
        [InlineData(@"D:\")]
        public void NothingElseEverGoes(string? installdir) => Assert.False(MayDelete(installdir));

        [Fact]
        public void TheSpellingOfTheLibraryDoesNotMatter()
        {
            Assert.True(SteamGameFolder.MayDelete(@"d:\steamlibrary\STEAMAPPS\common\Hades\", Libraries));
            Assert.False(SteamGameFolder.MayDelete(@"d:/steamlibrary/STEAMAPPS/common/", Libraries));
        }

        [Fact]
        public void AFolderOfNoLibraryStays()
        {
            Assert.False(SteamGameFolder.MayDelete(null, Libraries));
            Assert.False(SteamGameFolder.MayDelete(@"E:\Games\Hades", Libraries));
            Assert.False(SteamGameFolder.MayDelete(@"D:\SteamLibrary\steamapps\common\Hades", new string[0]));
        }
    }
}
