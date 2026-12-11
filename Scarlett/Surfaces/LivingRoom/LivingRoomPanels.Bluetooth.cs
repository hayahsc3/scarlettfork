using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Bluetooth pages: the living room's Bluetooth page (Quick settings' and the Controllers page's: the switch, the
    /// paired devices, the devices nearby), Pair a new device (Settings → Connections' and Quick access's: the switch and
    /// the devices nearby only, as Settings lists the paired ones), and Re-pair (Settings → Connections: a paired device
    /// forgotten and paired again as soon as it shows up). The searches show each device the moment Windows finds it
    /// (BluetoothWatch), under a searching line with a turning ring, and stop by themselves after a while.
    /// </summary>
    internal sealed partial class LivingRoomPanels
    {
        /// <summary>How long Re-pair gives the device after a pairing try that didn't work, before it tries again.</summary>
        private static readonly TimeSpan RepairPause = TimeSpan.FromSeconds(3);

        /// <summary>The living room's Bluetooth page, with the paired devices over the devices nearby.</summary>
        private void OpenBluetooth() => OpenBluetooth(pairedList: true);

        private void OpenBluetooth(bool pairedList)
        {
            string title = L10n.Get(pairedList ? "Bluetooth" : "PairANewDevice");
            var page = new PairingPage(this, ManagedPanel(title, L10n.Get("PutYourControllerOrHeadsetInPairingMode")), pairedList);
            _ = page.FillAsync();
        }

        /// <summary>
        /// Re-pair a paired device, from Settings → Connections: it is forgotten (every endpoint it has), then a page named
        /// after it asks to put it in pairing mode while a search looks for it (by its address, its name as the fallback:
        /// ConnectionRules.FindForgotten) for up to a minute, and pairs it the moment it shows up, trying again while time
        /// is left when a try doesn't work. A toast says how it went and the page goes back. B stops the search; the device
        /// stays forgotten, which the page says. <paramref name="changed"/> is called when the paired devices changed (the
        /// device forgotten, and again once it is paired or the search is over), for Settings' list to follow.
        /// </summary>
        public async void RepairBluetoothDevice(BluetoothEntry device, Action changed)
        {
            string name = device.Name;
            if (!await Connections.UnpairAsync(device))
            {
                _host.ShowToast(L10n.Format("CouldntRemove0", name), NoticeKind.Error);
                changed();
                return;
            }
            DebugLogger.Log($"[Connections] re-pair: forgot the device, searching for it for {ConnectionRules.RepairSearchTime.TotalSeconds:0} s");
            changed();

            var status = new SearchStatus();
            status.Show(L10n.Format("Put0InPairingModeToRepair", name), searching: true);
            var panel = new PadPanel(PanelSide.Left, L10n.Get("Bluetooth"), name, 440, settingsRows: true) { Extra = status.Element };
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Format("RepairForgotten0", name), Glyph = "", Fact = true },
                new() { Label = L10n.Get("Cancel"), Glyph = "", Invoke = () => panel.Back?.Invoke() },
            }, 1);
            var watch = new BluetoothWatch(paired: false);
            var clock = Stopwatch.StartNew();
            int tries = 0;
            bool pairing = false, closed = false, over = false;
            watch.Changed += Look;
            panel.Closed += () =>
            {
                closed = true;
                // A pairing under way finishes and says how it went.
                if (pairing || over) return;
                over = true;
                watch.Changed -= Look;
                watch.Stop();
                DebugLogger.Log("[Connections] re-pair: search stopped before the device was found");
                changed();
            };
            _host.OpenSettingsPage(panel, name);
            if (!watch.Start(ConnectionRules.RepairSearchTime)) Finish(L10n.Get("BluetoothScanningUnavailable"), "Windows wouldn't search", NoticeKind.Error);

            async void Look()
            {
                if (over || pairing) return;
                var found = ConnectionRules.FindForgotten(watch.Seen(), device.Address, name);
                if (found == null || watch.Device(found.Id) is not { } endpoint)
                {
                    if (!watch.Running) Finish(L10n.Format("CouldntFind0", name), "not found in time", NoticeKind.Error);
                    return;
                }
                pairing = true;
                tries++;
                status.Show(L10n.Format("Pairing0", name), searching: true);
                var (paired, _) = await Connections.PairAsync(endpoint);
                pairing = false;
                switch (ConnectionRules.AfterRepairTry(paired, tries, clock.Elapsed))
                {
                    case RepairStep.Done:
                        Finish(L10n.Format("Paired0Again", name), "paired again", NoticeKind.Info);
                        break;
                    case RepairStep.TryAgain when !closed:
                        status.Show(L10n.Format("Put0InPairingModeToRepair", name), searching: true);
                        // The watcher may have nothing new to say about a device it already listed: look again after a moment.
                        await Task.Delay(RepairPause);
                        Look();
                        break;
                    default:
                        Finish(L10n.Format("CouldntPair0", name), "pairing didn't work", NoticeKind.Error);
                        break;
                }
            }

            void Finish(string toast, string log, NoticeKind kind)
            {
                if (over) return;
                over = true;
                watch.Changed -= Look;
                watch.Stop();
                DebugLogger.Log($"[Connections] re-pair: {log} after {clock.Elapsed.TotalSeconds:0} s, {tries} tries");
                _host.ShowToast(toast, kind);
                if (!closed) panel.Back?.Invoke();
                changed();
            }
        }

        /// <summary>
        /// The searching line over a search's list: a turning ring while it searches, what it says (what to do, or how the
        /// search ended), and how many devices it has found so far.
        /// </summary>
        private sealed class SearchStatus
        {
            private readonly ProgressRing _ring = new()
            {
                Width = 20, Height = 20, IsActive = true, Foreground = new SolidColorBrush(Palette.Text), VerticalAlignment = VerticalAlignment.Center,
            };
            private readonly TextBlock _line = new() { FontSize = TypeRamp.Body, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
            private readonly TextBlock _count = new()
            {
                FontSize = TypeRamp.Label, Foreground = new SolidColorBrush(Palette.TextSecondary), Visibility = Visibility.Collapsed,
            };

            public SearchStatus()
            {
                var top = new Grid { ColumnSpacing = 12 };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_line, 1);
                top.Children.Add(_ring);
                top.Children.Add(_line);
                Element = new StackPanel { Spacing = 4, Margin = new Thickness(16, 0, 16, 12), Children = { top, _count } };
            }

            public FrameworkElement Element { get; }

            /// <summary>Show <paramref name="line"/>, with the ring while <paramref name="searching"/>, and <paramref name="count"/> under it when given.</summary>
            public void Show(string line, bool searching, string? count = null)
            {
                Element.Visibility = Visibility.Visible;
                _line.Text = line;
                _ring.IsActive = searching;
                _ring.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
                _count.Text = count ?? "";
                _count.Visibility = count == null ? Visibility.Collapsed : Visibility.Visible;
            }

            public void Hide()
            {
                Element.Visibility = Visibility.Collapsed;
                _ring.IsActive = false;
            }
        }

        /// <summary>
        /// The living room's Bluetooth page and Pair a new device: the Bluetooth switch, the paired devices (the living
        /// room's page only: A asks to remove one), then the devices nearby, each the moment Windows finds it, in the order
        /// found so the cursor stays put (A pairs one: Pairing… on its row meanwhile, the search going on for the others).
        /// The search stops after a while (ConnectionRules.NearbySearchTime) or when the page closes; Search again starts it
        /// over.
        /// </summary>
        private sealed class PairingPage
        {
            private readonly LivingRoomPanels _owner;
            private readonly PadPanel _panel;
            private readonly bool _pairedList;
            private readonly BluetoothWatch _watch = new(paired: false);
            private readonly SearchStatus _status = new();
            // A row's value while its device pairs and once it has, by the endpoint's ID.
            private readonly Dictionary<string, string> _states = new(StringComparer.Ordinal);
            private IReadOnlyList<BluetoothEntry> _paired = Array.Empty<BluetoothEntry>();
            // The rows showing, by key (what each is) and as drawn (key, label and icon), to keep the cursor on its row.
            private List<string> _keys = new();
            private string _drawn = "";
            private bool _failed;
            private bool _closed;

            public PairingPage(LivingRoomPanels owner, PadPanel panel, bool pairedList)
            {
                _owner = owner;
                _panel = panel;
                _pairedList = pairedList;
                _status.Hide();
                panel.Extra = _status.Element;
                _watch.Changed += Draw;
                panel.Closed += Close;
            }

            /// <summary>Read whether Bluetooth is on (and the paired devices), then search, or say Bluetooth is off.</summary>
            public async Task FillAsync()
            {
                _watch.Stop();
                _status.Hide();
                _keys = new List<string> { "#checking" };
                _drawn = "";
                _panel.List.SetRows(new[] { PadRow.Section(L10n.Get("Checking")) });
                await Connections.RefreshAsync();
                if (_closed) return;
                if (Connections.Status.Bluetooth == false)
                {
                    Draw();
                    return;
                }
                if (_pairedList) _paired = await Connections.PairedDevicesAsync();
                if (!_closed) Search();
            }

            private void Search()
            {
                _failed = !_watch.Start(ConnectionRules.NearbySearchTime);
                if (!_failed) DebugLogger.Log($"[Connections] searching for Bluetooth devices nearby for {ConnectionRules.NearbySearchTime.TotalSeconds:0} s");
                Draw();
            }

            /// <summary>The page closed: the search stops and lets go of the watchers.</summary>
            private void Close()
            {
                if (_closed) return;
                _closed = true;
                _watch.Changed -= Draw;
                _watch.Stop();
            }

            private void Draw()
            {
                if (_closed) return;
                bool? on = Connections.Status.Bluetooth;
                bool listing = on != false && !_failed;
                var nearby = listing ? _watch.Nearby() : Array.Empty<BluetoothEntry>();
                if (!listing) _status.Hide();
                else
                {
                    var line = ConnectionRules.SearchLineFor(_watch.Running, nearby.Count);
                    _status.Show(line switch
                        {
                            SearchLine.Searching => L10n.Get("SearchingForDevices"),
                            SearchLine.Finished => L10n.Get("SearchFinishedPickADevice"),
                            _ => L10n.Get("NoDevicesInPairingMode"),
                        },
                        searching: line == SearchLine.Searching,
                        count: line == SearchLine.Searching && nearby.Count > 0 ? L10n.Format("FoundCount0", nearby.Count) : null);
                }

                var rows = new List<(string Key, PadRow Row)>();
                if (on != null) rows.Add(("#switch", _owner.RadioSwitchRow(ConnectionRadio.Bluetooth, FillAsync)));
                if (on == false) rows.Add(("#off", PadRow.Section(L10n.Get("BluetoothIsOff"))));
                else
                {
                    if (_pairedList && _paired.Count > 0)
                    {
                        rows.Add(("#paired", PadRow.Section(L10n.Get("PairedDevices"))));
                        rows.AddRange(_paired.Select(device => ("paired:" + device.Id, PairedRow(device))));
                    }
                    if (_pairedList) rows.Add(("#nearby", PadRow.Section(L10n.Get("PairANewDevice"))));
                    if (_failed) rows.Add(("#failed", PadRow.Section(L10n.Get("BluetoothScanningUnavailable"))));
                    // In place of the searching line once the search is over.
                    if (!_watch.Running) rows.Add(("#again", new PadRow { Label = L10n.Get("SearchAgain"), Glyph = "", Invoke = Search }));
                    rows.AddRange(nearby.Select(device => ("nearby:" + device.Id, NearbyRow(device))));
                }
                rows.Add(("#windows", _owner.WindowsSettingsRow(L10n.Get("WindowsBluetoothSettings"), "ms-settings:bluetooth")));
                Show(rows);
            }

            /// <summary>
            /// The rows are built again only when what they say changed (a device found or gone, a name arrived); otherwise
            /// only their values are read again. The cursor stays on the row it was on, else where it was.
            /// </summary>
            private void Show(List<(string Key, PadRow Row)> rows)
            {
                string drawn = string.Join("\n", rows.Select(row => $"{row.Key}\t{row.Row.Label}\t{row.Row.Glyph}"));
                if (drawn == _drawn)
                {
                    _panel.List.RefreshValues();
                    return;
                }
                int index = _panel.List.Index;
                string? at = index >= 0 && index < _keys.Count ? _keys[index] : null;
                int focus = at == null ? -1 : rows.FindIndex(row => row.Key == at);
                _keys = rows.Select(row => row.Key).ToList();
                _drawn = drawn;
                _panel.List.SetRows(rows.Select(row => row.Row), focus >= 0 ? focus : Math.Max(0, index));
            }

            private PadRow PairedRow(BluetoothEntry device) => new()
            {
                Label = device.Name, Glyph = ConnectionRules.Glyph(device.Kind),
                Value = () => device.Connected ? L10n.Get("Connected") : "",
                Invoke = () => _owner._host.Confirm(PanelSide.Left, L10n.Format("Remove0", device.Name), L10n.Get("Remove"), () => _ = Unpair(device)),
            };

            private PadRow NearbyRow(BluetoothEntry device) => new()
            {
                Label = device.Name, Glyph = ConnectionRules.Glyph(device.Kind),
                Value = () => _states.TryGetValue(device.Id, out var state) ? state : "",
                Invoke = () => Pair(device),
            };

            private async Task Unpair(BluetoothEntry device)
            {
                bool removed = await Connections.UnpairAsync(device);
                _owner._host.ShowToast(removed ? L10n.Format("Removed0", device.Name) : L10n.Format("CouldntRemove0", device.Name), removed ? NoticeKind.Info : NoticeKind.Error);
                if (_closed) return;
                _paired = await Connections.PairedDevicesAsync();
                Draw();
            }

            /// <summary>Pair a device found nearby: Pairing… on its row meanwhile, then Paired, or the row as it was and a toast saying why not.</summary>
            private async void Pair(BluetoothEntry device)
            {
                // Pairing now, or paired already.
                if (_states.ContainsKey(device.Id)) return;
                _states[device.Id] = L10n.Get("PairingInProgress");
                _panel.List.RefreshValues();
                var (paired, status) = await Connections.PairAsync(device.Device);
                if (paired)
                {
                    _states[device.Id] = L10n.Get("Paired");
                    _owner._host.ShowToast(L10n.Format("0IsPaired", device.Name));
                    if (_pairedList && !_closed) _paired = await Connections.PairedDevicesAsync();
                }
                else
                {
                    _states.Remove(device.Id);
                    _owner._host.ShowToast(status != null ? L10n.Format("PairingEnded0TryScanningAgain", status) : L10n.Get("BluetoothPairingFailed"), NoticeKind.Error);
                }
                Draw();
            }
        }
    }
}
