using System.Linq;
using Scarlett.Services.Downloads;
using Xunit;

namespace Scarlett.Tests
{
    public class EpicSaveRulesTests
    {
        [Theory]
        [InlineData("{\"Crab\":{\"save_path\":\"C:/saves\"}}", "C:/saves")]
        [InlineData("{\"Crab\":{\"save_path\":null}}", null)]
        [InlineData("{\"Other\":{}}", null)]
        [InlineData("not json", null)]
        [InlineData(null, null)]
        public void ReadsTheSaveFolder(string? json, string? expected) =>
            Assert.Equal(expected, EpicSaveRules.SavePath(json, "Crab"));

        [Fact]
        public void KeepsTheNewestCopies()
        {
            var copies = Enumerable.Range(10, EpicSaveRules.Copies + 2).Select(i => $"b/20261230-1200{i}-000");
            Assert.Equal(new[] { "b/20261230-120011-000", "b/20261230-120010-000" }, EpicSaveRules.Outdated(copies));
        }

        [Fact]
        public void DeletesOnlyItsOwnCopies()
        {
            var others = new[] { "", "..", @"C:\", @"C:\Users\player\Documents", "b/Save1", "b/20261230" };
            var copies = Enumerable.Range(10, EpicSaveRules.Copies).Select(i => $"b/20261230-1200{i}-000");
            Assert.Empty(EpicSaveRules.Outdated(others.Concat(copies)));
        }

        [Theory]
        [InlineData("Crab_1.0", true)]
        [InlineData("", false)]
        [InlineData(".", false)]
        [InlineData("..", false)]
        [InlineData(@"C:\saves", false)]
        [InlineData("../x", false)]
        [InlineData("-y", false)]
        public void TakesOnlyAPlainAppName(string app, bool plain) => Assert.Equal(plain, EpicSaveRules.IsAppName(app));

        [Theory]
        [InlineData(@"C:\Games\Epic\Crab\Crab.exe", true)]
        [InlineData(@"c:\games\epic\crab\bin\Crab.exe", true)]
        [InlineData(@"C:\Games\Epic\Crab2\Crab.exe", false)]
        public void KnowsTheGamesPrograms(string program, bool inside) =>
            Assert.Equal(inside, EpicSaveRules.IsInside(program, "C:/Games/Epic/Crab/"));
    }
}
