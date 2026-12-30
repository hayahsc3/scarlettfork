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
            var copies = Enumerable.Range(10, EpicSaveRules.Copies + 2).Select(i => $"20261230-1200{i}");
            Assert.Equal(new[] { "20261230-120011", "20261230-120010" }, EpicSaveRules.Outdated(copies));
        }

        [Theory]
        [InlineData(@"C:\Games\Epic\Crab\Crab.exe", true)]
        [InlineData(@"c:\games\epic\crab\bin\Crab.exe", true)]
        [InlineData(@"C:\Games\Epic\Crab2\Crab.exe", false)]
        public void KnowsTheGamesPrograms(string program, bool inside) =>
            Assert.Equal(inside, EpicSaveRules.IsInside(program, "C:/Games/Epic/Crab/"));
    }
}
