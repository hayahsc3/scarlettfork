using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Devices.WiFi;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The card's Connections tiles, in place of Windows' quick settings, which Xbox mode doesn't have (Connections does
    /// the switching). Wi-Fi shows the network joined (or Not connected, or Off), and A opens a list over the card: Wi-Fi
    /// on or off at the top, then the networks nearby with their signal; picking a saved or open one joins it there and
    /// then, and one that needs a password Windows doesn't have opens Settings → Connections → Wi-Fi with the password
    /// page for it, where the on-screen keyboard has room. Bluetooth shows On, Off or the device connected, and A opens
    /// Bluetooth on or off, the paired devices (the connected ones ticked) and Pair a new device (Settings' pairing
    /// page). Airplane mode turns every radio off and back. Windows Settings opens the Settings app over Scarlett.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>One of the Connections tiles, by its ID.</summary>
        private QuickTileSpec ConnectionTileSpec(string id)
        {
            static string OnOff(bool on) => L10n.Get(on ? "On" : "Off");
            return id switch
            {
                GameMenuViewModel.WifiTile => new("", L10n.Get("WiFi"), _ => WifiTileValue(), (L10n.Get("Connected"), null), Toggle: MenuPickWifi),
                GameMenuViewModel.BluetoothTile => new("", L10n.Get("Bluetooth"), _ => BluetoothTileValue(), (OnOff(true), null), Toggle: MenuPickBluetooth),
                GameMenuViewModel.AirplaneModeTile => new("", L10n.Get("AirplaneMode"),
                    _ => Connections.Status is { RadiosKnown: true } status ? OnOff(status.AirplaneMode) : "—", (OnOff(false), null), Toggle: MenuToggleAirplaneMode),
                _ => new("", L10n.Get("WindowsSettings"), _ => L10n.Get("Open"), (L10n.Get("Open"), null), Toggle: MenuOpenWindowsSettings),
            };
        }

        private static string WifiTileValue()
        {
            var status = Connections.Status;
            return ConnectionRules.WifiValue(status.WiFi, status.Network, L10n.Get("Off"), L10n.Get("NotConnected"), "—");
        }

        private static string BluetoothTileValue()
        {
            var status = Connections.Status;
            return ConnectionRules.BluetoothValue(status.Bluetooth, status.BluetoothConnected, L10n.Get("On"), L10n.Get("Off"), "—");
        }

        /// <summary>
        /// The Wi-Fi tile's list: the switch, then (with Wi-Fi on) the networks of the last scan at once, with a Checking
        /// line, while a new scan runs; when it is done and the list is still the one showing, the networks take its place
        /// (the cursor staying on the row it was on).
        /// </summary>
        private async void MenuPickWifi()
        {
            // Opened within a moment of the card: the radios may not have been read yet.
            if (!Connections.Status.RadiosKnown) await Connections.RefreshAsync();
            if (!_menuOpen) return;
            if (Connections.Status.WiFi != true)
            {
                OpenPicker(L10n.Get("WiFi"), new() { (L10n.Get("TurnWiFiOn"), false, () => MenuSetRadio(ConnectionRadio.WiFi, true)) });
                return;
            }
            var (first, firstKeys) = WifiChoices(Connections.LastScan, searching: true);
            OpenPicker(L10n.Get("WiFi"), first);
            var scan = await Connections.ReadNetworksAsync(scan: true);
            if (!ReferenceEquals(_picker, first)) return; // closed, or another list is showing now
            var (next, nextKeys) = WifiChoices(scan, searching: false);
            string? at = _pickerIndex >= 0 && _pickerIndex < firstKeys.Count ? firstKeys[_pickerIndex] : null;
            int index = at == null ? -1 : nextKeys.IndexOf(at);
            _picker = next;
            _pickerIndex = index >= 0 ? index : Math.Clamp(_pickerIndex, 0, next.Count - 1);
            DrawPicker();
        }

        /// <summary>
        /// The Wi-Fi list's rows ("Name · Signal 4/5", the network joined ticked) and a key for each, which says which row
        /// is which across a new scan. A line saying why there are no networks picks nothing, but for the one that opens
        /// Windows' location settings, where Wi-Fi scanning is allowed.
        /// </summary>
        private (List<(string Label, bool Current, Action Pick)> Rows, List<string> Keys) WifiChoices(WifiNetworks? scan, bool searching)
        {
            var rows = new List<(string Label, bool Current, Action Pick)> { (L10n.Get("TurnWiFiOff"), false, () => MenuSetRadio(ConnectionRadio.WiFi, false)) };
            var keys = new List<string> { "#switch" };
            string? joined = Connections.ConnectedNetwork();
            if (scan?.Adapter is { } adapter)
                foreach (var network in scan.Networks)
                {
                    rows.Add(($"{network.Ssid} · {L10n.Format("Signal0Of5", network.SignalBars)}", network.Ssid == joined, () => MenuJoinWifi(adapter, network)));
                    keys.Add(network.Ssid + "|" + network.SecuritySettings.NetworkAuthenticationType);
                }
            string? line = searching ? L10n.Get("Checking") : scan?.Problem switch
            {
                WifiProblem.NoAdapter => L10n.Get("WindowsHasNoWiFiAdapter"),
                WifiProblem.NoAccess => L10n.Get("AllowWiFiScanningInLocationSettings"),
                WifiProblem.Failed => L10n.Get("CouldnTScanForNetworks"),
                _ => scan?.Networks.Count == 0 ? L10n.Get("NoNetworksFound") : null,
            };
            if (line != null)
            {
                rows.Add((line, false, scan?.Problem == WifiProblem.NoAccess && !searching
                    ? (Action)(() => MenuOpenWindowsSettings("ms-settings:privacy-location")) : () => { }));
                keys.Add("#line");
            }
            return (rows, keys);
        }

        /// <summary>
        /// A network picked in the Wi-Fi list: joined there and then when it is open or Windows has it saved; when it needs
        /// a password Windows doesn't have, Settings → Connections → Wi-Fi opens with its password page (beside a game,
        /// Scarlett comes to the front for it, and leaving Settings goes back to the game: OpenFromMenu).
        /// </summary>
        private async void MenuJoinWifi(WiFiAdapter adapter, WiFiAvailableNetwork network)
        {
            if (Connections.ConnectedNetwork() == network.Ssid) return;
            ShowToast(L10n.Format("ConnectingTo0", network.Ssid), NoticeKind.Working);
            switch (await Connections.JoinAsync(adapter, network, null))
            {
                case WifiJoinOutcome.Joined:
                    ShowToast(L10n.Format("ConnectedTo0", network.Ssid));
                    break;
                case WifiJoinOutcome.NeedsPassword when _menuOpen:
                    _host.HideToast();
                    OpenFromMenu(() => _livingRoom.OpenWiFiInSettings(network.Ssid));
                    break;
                case WifiJoinOutcome.NeedsPassword:
                    // The menu closed while Windows was trying: Settings isn't opened over whatever is in front now.
                    ShowToast(L10n.Get("CouldnTConnectCheckPasswordOrWindowsSettings"), NoticeKind.Error);
                    break;
                default:
                    ShowToast(L10n.Get("WiFiConnectionFailed"), NoticeKind.Error);
                    break;
            }
            if (_menuOpen) ApplyMenuState();
        }

        /// <summary>
        /// The Bluetooth tile's list: the switch, then (with Bluetooth on) the paired devices, the connected ones ticked,
        /// and Pair a new device, which opens Settings → Connections → Pair a new device to search. Windows has no way to
        /// connect a paired device from here (it connects itself when it is turned on), so picking one that isn't connected
        /// says so.
        /// </summary>
        private async void MenuPickBluetooth()
        {
            if (!Connections.Status.RadiosKnown) await Connections.RefreshAsync();
            if (!_menuOpen) return;
            bool on = Connections.Status.Bluetooth == true;
            var rows = new List<(string Label, bool Current, Action Pick)>
            {
                (L10n.Get(on ? "TurnBluetoothOff" : "TurnBluetoothOn"), false, () => MenuSetRadio(ConnectionRadio.Bluetooth, !on)),
            };
            if (on)
            {
                var paired = await Connections.PairedDevicesAsync();
                if (!_menuOpen) return; // closed while the devices were read
                rows.AddRange(paired.Select(device => (Label: device.Name, Current: device.Connected,
                    Pick: (Action)(() => { if (!device.Connected) ShowToast(L10n.Format("TurnOn0ToConnectIt", device.Name)); }))));
            }
            rows.Add((L10n.Get("PairANewDevice"), false, () => OpenFromMenu(_livingRoom.OpenBluetoothInSettings)));
            OpenPicker(L10n.Get("Bluetooth"), rows);
        }

        /// <summary>Wi-Fi or Bluetooth on or off, from its list.</summary>
        private async void MenuSetRadio(ConnectionRadio kind, bool on)
        {
            if (!await Connections.SetAsync(kind, on))
                ShowToast(L10n.Format("CouldntChange0", L10n.Get(kind == ConnectionRadio.WiFi ? "WiFi" : "Bluetooth")), NoticeKind.Error);
            if (_menuOpen) ApplyMenuState();
        }

        /// <summary>The Airplane mode tile: every radio off, or the ones it turned off back on (Connections).</summary>
        private async void MenuToggleAirplaneMode()
        {
            if (!await Connections.SetAirplaneModeAsync(!Connections.Status.AirplaneMode))
                ShowToast(L10n.Format("CouldntChange0", L10n.Get("AirplaneMode")), NoticeKind.Error);
            if (_menuOpen) ApplyMenuState();
        }

        /// <summary>The Windows Settings tile: the Settings app at its start page.</summary>
        private void MenuOpenWindowsSettings() => MenuOpenWindowsSettings("ms-settings:");

        /// <summary>
        /// A page of Windows' Settings app, over Scarlett or the game: the card closes so the app isn't under it. The app is
        /// asked for first, while the card still has the focus, so Windows lets it come to the front; the card then closes
        /// without handing the focus back to the game. The controller drives Settings directly (it navigates with one, so
        /// desktop controls stay off there: DesktopControls.ControllerNativeClasses); closing it brings back what was under it.
        /// </summary>
        private void MenuOpenWindowsSettings(string uri)
        {
            DebugLogger.Log($"[Connections] opening {uri} from the menu");
            _host.OpenUri(uri);
            if (_menuInQuickWindow) CloseQuickMenu("Windows Settings", giveBack: false, atOnce: true);
            else HideGameMenu();
        }
    }
}
