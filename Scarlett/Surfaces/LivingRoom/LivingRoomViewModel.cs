using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The living room's own menus as data: Quick settings' pages in their order, the running games and what can be done
    /// to one, the display Scarlett opens on, and the link a checkout opens as on a phone. Each opens or runs through the
    /// action of its ID. What the pages list from Windows (audio outputs, Wi-Fi networks, Bluetooth devices, controllers)
    /// is read by the view (LivingRoomPanels); the order networks are listed in is here (Bluetooth devices': ConnectionRules).
    /// </summary>
    internal sealed class LivingRoomViewModel : SurfaceModel
    {
        // Data feeds
        public const string QuickSettingsFeed = "livingroom.quick-settings", RunningGamesFeed = "livingroom.running-games",
            RunningGameActionsFeed = "livingroom.running-game.actions", DisplayFeed = "livingroom.display";

        // Quick settings' pages, as QuickSettingsFeed lists them: each is also the action that opens it.
        public const string AudioOutput = "livingroom.audio-output", LauncherDisplay = "livingroom.launcher-display",
            WiFi = "livingroom.wifi", Bluetooth = "livingroom.bluetooth", Controllers = "livingroom.controllers";

        // What can be done to a running game, as RunningGameActionsFeed lists them: each is also an action, given the game.
        public const string ReturnToGame = "livingroom.game.return", AskToClose = "livingroom.game.ask-close",
            ForceClose = "livingroom.game.force-close";

        // Actions
        public const string OpenQuickSettings = "livingroom.quick-settings.open", OpenRunningGames = "livingroom.running-games.open",
            OpenRunningGame = "livingroom.running-game.open", SelectDisplay = "livingroom.display.select",
            OpenCheckout = "livingroom.checkout.open";

        private static readonly string[] QuickSettingsPages = { AudioOutput, LauncherDisplay, WiFi, Bluetooth, Controllers };
        private static readonly string[] GameActions = { ReturnToGame, AskToClose, ForceClose };

        private readonly Func<IReadOnlyList<Game>> _running;
        private readonly Func<ulong> _display;
        private readonly Action<ulong> _chooseDisplay;
        private readonly Action<string, object?> _open;

        /// <param name="running">The library's games running now.</param>
        /// <param name="display">The display Scarlett opens on (0: Windows' main display).</param>
        /// <param name="chooseDisplay">Saves the display Scarlett opens on.</param>
        /// <param name="open">Opens a page or does what a row does, by its ID, with the game or the checkout it's for.</param>
        public LivingRoomViewModel(Func<IReadOnlyList<Game>> running, Func<ulong> display, Action<ulong> chooseDisplay,
            Action<string, object?> open)
        {
            _running = running;
            _display = display;
            _chooseDisplay = chooseDisplay;
            _open = open;

            AddFeed(QuickSettingsFeed, () => QuickSettings);
            AddFeed(RunningGamesFeed, () => RunningGames);
            AddFeed(RunningGameActionsFeed, () => RunningGameActions);
            AddFeed(DisplayFeed, () => Display);

            foreach (var page in QuickSettingsPages)
                AddAction(page, _ => Open(page, null));
            AddAction(OpenQuickSettings, _ => Open(OpenQuickSettings, null));
            AddAction(OpenRunningGames, _ => Open(OpenRunningGames, null));
            AddAction(OpenRunningGame, arg => arg is Game game && Open(OpenRunningGame, game));
            foreach (var action in GameActions)
                AddAction(action, arg => arg is Game game && Open(action, game));
            AddAction(SelectDisplay, arg =>
            {
                if (arg is not ulong display) return false;
                _chooseDisplay(display);
                return true;
            });
            AddAction(OpenCheckout, arg => arg is string checkout && Open(OpenCheckout, checkout));
        }

        /// <summary>Quick settings' pages, top to bottom.</summary>
        public IReadOnlyList<string> QuickSettings => QuickSettingsPages;

        /// <summary>A running game's choices, top to bottom.</summary>
        public IReadOnlyList<string> RunningGameActions => GameActions;

        public IReadOnlyList<Game> RunningGames => _running();

        /// <summary>The display Scarlett opens on, by its ID; 0 for Windows' main display.</summary>
        public ulong Display => _display();

        public bool IsChosen(ulong display) => Display == display;

        /// <summary>
        /// The chosen display's number as the Launcher display page names it (its place among the displays, from 1), or
        /// null for Windows' main display: none chosen, or the one chosen isn't connected.
        /// </summary>
        public static int? DisplayNumber(ulong chosen, IEnumerable<ulong> displays)
        {
            if (chosen == 0) return null;
            int index = 0;
            foreach (var display in displays)
            {
                if (display == chosen) return index + 1;
                index++;
            }
            return null;
        }

        /// <summary>
        /// The checkout as a link a phone can open: a web page as it is, a Steam or Microsoft Store page as the store's web
        /// page. Null when the phone can't open it (it's opened on this PC instead).
        /// </summary>
        public static Uri? PhoneLink(Uri checkout) => checkout.Scheme switch
        {
            "https" => checkout,
            "steam" when checkout.Host == "store" => new Uri("https://store.steampowered.com/app/" + checkout.AbsolutePath.Trim('/')),
            "ms-windows-store" when checkout.Query.StartsWith("?productid=", StringComparison.OrdinalIgnoreCase)
                => new Uri("https://apps.microsoft.com/detail/" + Uri.EscapeDataString(checkout.Query[11..])),
            _ => null,
        };

        /// <summary>Wi-Fi networks as the Wi-Fi page lists them: named ones only, strongest first, each name and security once.</summary>
        public static IEnumerable<T> NetworksToList<T, TSecurity>(IEnumerable<T> networks, Func<T, string?> ssid, Func<T, int> bars,
            Func<T, TSecurity> security) =>
            networks.Where(network => !string.IsNullOrWhiteSpace(ssid(network)))
                .OrderByDescending(bars)
                .DistinctBy(network => (ssid(network), security(network)));

        private bool Open(string id, object? argument)
        {
            _open(id, argument);
            return true;
        }
    }
}
