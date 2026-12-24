using Scarlett.Services.Library;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The Epic Games Launcher's record of an install (Manifests\*.item), as the launcher writes it.</summary>
    public sealed class EpicManifestTests
    {
        private static string Item(string app = "Sugar", string main = "Sugar", string categories = "[\"public\",\"games\",\"applications\"]", bool incomplete = false) =>
            $$"""
            { "FormatVersion": 0, "bIsIncompleteInstall": {{(incomplete ? "true" : "false")}}, "LaunchExecutable": "Binaries/Win64/RocketLeague.exe",
              "AppCategories": {{categories}}, "DisplayName": "Rocket League é", "InstallLocation": "D:\\Épic\\rocketleague",
              "CatalogNamespace": "9773aa1aa54f4f7b80e44bef04986cea", "CatalogItemId": "530145df28a24424923f5828cc9031a1",
              "AppName": "{{app}}", "MainGameAppName": "{{main}}" }
            """;

        [Fact]
        public void AnInstalledGameIsReadWithTheAddressThatStartsIt()
        {
            Assert.Equal(new EpicManifest.Installed("Sugar", "Rocket League é", @"D:\Épic\rocketleague",
                "com.epicgames.launcher://apps/9773aa1aa54f4f7b80e44bef04986cea%3A530145df28a24424923f5828cc9031a1%3ASugar?action=launch&silent=true"),
                EpicManifest.Read(Item()));
        }

        [Fact]
        public void AGameThatNamesNoMainGameOrItselfInOtherLettersIsAGame()
        {
            Assert.NotNull(EpicManifest.Read(Item(main: "")));
            Assert.NotNull(EpicManifest.Read(Item(main: "SUGAR")));
        }

        [Fact]
        public void AnAddOnAnUnfinishedInstallAndWhatIsNoGameAreLeftOut()
        {
            Assert.Null(EpicManifest.Read(Item(app: "SugarPass")));
            Assert.Null(EpicManifest.Read(Item(incomplete: true)));
            Assert.Null(EpicManifest.Read(Item(app: "UE_5.6", main: "", categories: "[\"public\",\"engines\"]")));
            Assert.Null(EpicManifest.Read(Item(categories: "null")));
        }

        [Fact]
        public void AnUnfinishedGameThatWasInstalledBeforeIsBeingUpdatedAndStays()
        {
            Assert.False(EpicManifest.Read(Item(incomplete: true), app => app == "Sugar")!.Finished);
            Assert.True(EpicManifest.Read(Item(), _ => false)!.Finished);
            Assert.Null(EpicManifest.Read(Item(incomplete: true), app => app == "Salt"));
            Assert.Null(EpicManifest.Read(Item(app: "SugarPass", incomplete: true), _ => true)); // an add-on's update
        }
    }

    public sealed class XboxPackageNamesTests
    {
        [Theory]
        [InlineData("Forza Horizon 6", "Microsoft.624F8B84B80", false)]
        [InlineData("Halo: The Master Chief Collection", "Microsoft.Chelan", false)]
        [InlineData("Starfield DLC1", "BethesdaSoftworks.Starfield1", true)]
        [InlineData("Shattered Space", "BethesdaSoftworks.Starfield.DLC.2", true)]
        [InlineData("Call of Duty Game Stub", "38985CA0.COREBase", true)]
        [InlineData("Launch Tracker", "Contoso.Tracker", true)]
        public void AddOnsAndHelpersAreNoGames(string name, string package, bool addOn) =>
            Assert.Equal(addOn, XboxPackageNames.IsAddOn(name, package));
    }
}
