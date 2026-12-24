using Scarlett.Models;
using Scarlett.Services.Library;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What a game is started with when the player gave it launch options (its Options → Launch options).</summary>
    public sealed class GameLaunchOptionsTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "Some Game");

        private static Game Exe(string? args = null, string? workingDir = null) =>
            new() { LaunchKind = LaunchKind.Exe, LaunchTarget = Path.Combine(Folder, "game.exe"), LaunchArgs = args, WorkingDir = workingDir };

        [Theory]
        [InlineData("-dx12", "-windowed -fps 60", "-dx12 -windowed -fps 60")] // the game's own come first
        [InlineData("-dx12", null, "-dx12")]
        [InlineData(null, "-windowed", "-windowed")]
        [InlineData(" ", "-windowed", "-windowed")]
        [InlineData(null, null, "")]
        public void ThePlayersOptionsAreAddedToTheGamesOwn(string? own, string? options, string expected) =>
            Assert.Equal(expected, GameLaunchOptions.Executable(Exe(own), options).Arguments);

        [Fact]
        public void AProgramStartsInItsOwnFolderUnlessItNamesAnother()
        {
            // Many games look for their files in the folder they are started in.
            var start = GameLaunchOptions.Executable(Exe(), null);
            Assert.Equal(Path.Combine(Folder, "game.exe"), start.FileName);
            Assert.Equal(Folder, start.WorkingDirectory);
            Assert.Equal("another", GameLaunchOptions.Executable(Exe(workingDir: "another"), null).WorkingDirectory);
        }

        [Theory]
        [InlineData("steam://rungameid/1145360", 1145360u)]
        [InlineData("steam://run/440", 440u)]
        [InlineData("steam://rungameid/9876543210123456789", null)] // a program added to Steam by hand: no app to give options to
        [InlineData("steam://rungameid/0", null)]
        [InlineData("steam://install/440", null)]
        [InlineData("steam://run/440//-already%20given", null)]
        [InlineData("com.epicgames.launcher://apps/440", null)]
        [InlineData("", null)]
        public void OnlyASteamGameIsStartedBySteamWithOptions(string target, uint? appId) =>
            Assert.Equal(appId, GameLaunchOptions.SteamAppId(new Game { LaunchKind = LaunchKind.Uri, LaunchTarget = target }));

        [Fact]
        public void SteamIsGivenTheGameThenTheOptions()
        {
            string steam = Path.Combine(Folder, "steam.exe");
            var start = GameLaunchOptions.Steam(steam, 1145360, "-windowed -fps 60");
            Assert.Equal(steam, start.FileName);
            Assert.Equal("-applaunch 1145360 -windowed -fps 60", start.Arguments);
        }
    }
}
