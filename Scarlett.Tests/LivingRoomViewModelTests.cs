using Scarlett.Models;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LivingRoomViewModelTests
    {
        private static Game Game(string name) => new() { Key = $"steam:{name}".ToLowerInvariant(), Source = GameSource.Steam, SourceId = name, Name = name };

        private sealed class Harness
        {
            public readonly List<Game> Running = new();
            public ulong Display;
            public readonly List<(string Id, object? Argument)> Opened = new();
            public readonly LivingRoomViewModel Model;

            public Harness(params Game[] running)
            {
                Running.AddRange(running);
                Model = new LivingRoomViewModel(() => Running.ToArray(), () => Display, display => Display = display,
                    (id, argument) => Opened.Add((id, argument)));
            }
        }

        private sealed record Network(string? Ssid, int Bars, string Security);

        [Fact]
        public void TheContractIdsNeverChange()
        {
            // A theme's layout binds to these (phase 4): a renamed ID would break every theme that uses it.
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "livingroom.display", "livingroom.quick-settings", "livingroom.running-game.actions", "livingroom.running-games" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "livingroom.audio-output", "livingroom.bluetooth", "livingroom.checkout.open", "livingroom.controllers",
                    "livingroom.display.select", "livingroom.game.ask-close", "livingroom.game.force-close", "livingroom.game.return",
                    "livingroom.launcher-display", "livingroom.quick-settings.open", "livingroom.running-game.open",
                    "livingroom.running-games.open", "livingroom.wifi" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
        }

        [Fact]
        public void QuickSettingsListsItsPagesInOrder()
        {
            var model = new Harness().Model;
            Assert.Equal(new[] { "livingroom.audio-output", "livingroom.launcher-display", "livingroom.wifi", "livingroom.bluetooth", "livingroom.controllers" },
                (IReadOnlyList<string>)model.Read(LivingRoomViewModel.QuickSettingsFeed)!);
        }

        [Fact]
        public void EachQuickSettingsEntryOpensItsPage()
        {
            var harness = new Harness();
            foreach (var page in harness.Model.QuickSettings) Assert.True(harness.Model.Run(page));
            Assert.Equal(harness.Model.QuickSettings, harness.Opened.Select(open => open.Id));
            Assert.All(harness.Opened, open => Assert.Null(open.Argument));
        }

        [Fact]
        public void TheMenusOpenByTheirActions()
        {
            var harness = new Harness();
            Assert.True(harness.Model.Run(LivingRoomViewModel.OpenQuickSettings));
            Assert.True(harness.Model.Run(LivingRoomViewModel.OpenRunningGames));
            Assert.Equal(new[] { LivingRoomViewModel.OpenQuickSettings, LivingRoomViewModel.OpenRunningGames }, harness.Opened.Select(open => open.Id));
        }

        [Fact]
        public void RunningGamesAreReadAsTheyAreNow()
        {
            var harness = new Harness(Game("Hades"));
            Assert.Equal(new[] { "Hades" }, harness.Model.RunningGames.Select(game => game.Name));
            harness.Running.Add(Game("Celeste"));
            Assert.Equal(new[] { "Hades", "Celeste" }, ((IReadOnlyList<Game>)harness.Model.Read(LivingRoomViewModel.RunningGamesFeed)!).Select(game => game.Name));
        }

        [Fact]
        public void NoRunningGamesIsAnEmptyList()
        {
            var harness = new Harness();
            Assert.Empty(harness.Model.RunningGames);
        }

        [Fact]
        public void ARunningGameOffersReturnThenAskThenForceClose()
        {
            Assert.Equal(new[] { "livingroom.game.return", "livingroom.game.ask-close", "livingroom.game.force-close" },
                (IReadOnlyList<string>)new Harness().Model.Read(LivingRoomViewModel.RunningGameActionsFeed)!);
        }

        [Fact]
        public void ARunningGamesActionsNeedTheGame()
        {
            var hades = Game("Hades");
            var harness = new Harness(hades);
            foreach (var action in harness.Model.RunningGameActions.Append(LivingRoomViewModel.OpenRunningGame))
            {
                Assert.False(harness.Model.Run(action));
                Assert.False(harness.Model.Run(action, "Hades"));
            }
            Assert.Empty(harness.Opened);

            Assert.True(harness.Model.Run(LivingRoomViewModel.OpenRunningGame, hades));
            Assert.True(harness.Model.Run(LivingRoomViewModel.ForceClose, hades));
            Assert.Equal(new[] { (LivingRoomViewModel.OpenRunningGame, (object?)hades), (LivingRoomViewModel.ForceClose, hades) }, harness.Opened);
        }

        [Fact]
        public void ChoosingADisplaySavesIt()
        {
            var harness = new Harness();
            Assert.True(harness.Model.IsChosen(0));
            Assert.True(harness.Model.Run(LivingRoomViewModel.SelectDisplay, 42UL));
            Assert.Equal(42UL, harness.Display);
            Assert.Equal(42UL, harness.Model.Read(LivingRoomViewModel.DisplayFeed));
            Assert.True(harness.Model.IsChosen(42));
            Assert.False(harness.Model.IsChosen(0));
            // Choosing the same one again is still a choice (the page refreshes its marks).
            Assert.True(harness.Model.Run(LivingRoomViewModel.SelectDisplay, 42UL));
            Assert.True(harness.Model.Run(LivingRoomViewModel.SelectDisplay, 0UL));
            Assert.Equal(0UL, harness.Display);
            Assert.False(harness.Model.Run(LivingRoomViewModel.SelectDisplay, 42));
            Assert.False(harness.Model.Run(LivingRoomViewModel.SelectDisplay));
            Assert.Empty(harness.Opened);
        }

        [Fact]
        public void TheChosenDisplayIsNamedByItsPlace()
        {
            var displays = new ulong[] { 10, 20, 30 };
            Assert.Equal(1, LivingRoomViewModel.DisplayNumber(10, displays));
            Assert.Equal(3, LivingRoomViewModel.DisplayNumber(30, displays));
            // Its number follows when displays come or go before it.
            Assert.Equal(2, LivingRoomViewModel.DisplayNumber(30, new ulong[] { 10, 30 }));
        }

        [Fact]
        public void NoDisplayOrADisconnectedOneIsWindowsMainDisplay()
        {
            Assert.Null(LivingRoomViewModel.DisplayNumber(0, new ulong[] { 0, 10 }));
            Assert.Null(LivingRoomViewModel.DisplayNumber(99, new ulong[] { 10, 20 }));
            Assert.Null(LivingRoomViewModel.DisplayNumber(10, Array.Empty<ulong>()));
        }

        [Fact]
        public void ACheckoutOpensByItsLink()
        {
            var harness = new Harness();
            Assert.False(harness.Model.Run(LivingRoomViewModel.OpenCheckout));
            Assert.True(harness.Model.Run(LivingRoomViewModel.OpenCheckout, "steam://store/1145360"));
            Assert.Equal(new[] { (LivingRoomViewModel.OpenCheckout, (object?)"steam://store/1145360") }, harness.Opened);
        }

        [Theory]
        [InlineData("https://store.epicgames.com/p/hades", "https://store.epicgames.com/p/hades")]
        [InlineData("steam://store/1145360", "https://store.steampowered.com/app/1145360")]
        [InlineData("steam://store/1145360/", "https://store.steampowered.com/app/1145360")]
        [InlineData("ms-windows-store://pdp/?productid=9MV0B5HZVK9Z", "https://apps.microsoft.com/detail/9MV0B5HZVK9Z")]
        [InlineData("ms-windows-store://pdp/?ProductId=9MV0B5HZVK9Z", "https://apps.microsoft.com/detail/9MV0B5HZVK9Z")]
        public void ACheckoutOpensOnThePhoneAsAWebPage(string checkout, string phone) =>
            Assert.Equal(new Uri(phone), LivingRoomViewModel.PhoneLink(new Uri(checkout)));

        [Theory]
        [InlineData("http://example.com/buy")]
        [InlineData("steam://run/1145360")]
        [InlineData("ms-windows-store://pdp/?cid=1")]
        [InlineData("com.epicgames.launcher://store/p/hades")]
        public void ACheckoutAPhoneCantOpenStaysOnThisPc(string checkout) =>
            Assert.Null(LivingRoomViewModel.PhoneLink(new Uri(checkout)));

        [Fact]
        public void NetworksAreListedStrongestFirstEachOnce()
        {
            var networks = new[]
            {
                new Network("Home", 2, "WPA2"), new Network("Cafe", 4, "Open"), new Network("", 5, "Open"), new Network("  ", 5, "Open"),
                new Network(null, 5, "Open"), new Network("Home", 3, "WPA2"), new Network("Home", 1, "WPA3"),
            };
            var listed = LivingRoomViewModel.NetworksToList(networks, n => n.Ssid, n => n.Bars, n => n.Security).ToArray();
            Assert.Equal(new[] { new Network("Cafe", 4, "Open"), new Network("Home", 3, "WPA2"), new Network("Home", 1, "WPA3") }, listed);
        }

        [Fact]
        public void NoNamedNetworksIsAnEmptyList()
        {
            Assert.Empty(LivingRoomViewModel.NetworksToList(new[] { new Network("", 3, "Open") }, n => n.Ssid, n => n.Bars, n => n.Security));
            Assert.Empty(LivingRoomViewModel.NetworksToList(Array.Empty<Network>(), n => n.Ssid, n => n.Bars, n => n.Security));
        }
    }
}
