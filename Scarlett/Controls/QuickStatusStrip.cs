using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Scarlett.Controls
{
    /// <summary>
    /// The network, the battery and the time at the screen's top right while Quick access is open over a game or app,
    /// which hides most of what Windows would show of them. A small window of its own beside the card's: never activated
    /// and click-through (a <see cref="GameSurfaceWindow"/> as the achievement pop-ups use), so the card's window keeps
    /// the focus and the game keeps every click. It wears the card's look (fill, edge, corners, given by the menu), sits
    /// the card's margin in from the top and right edges of the game's display, is as big as what it shows, and fades in
    /// and out with the card. It reads the time each second and the battery and network every few seconds
    /// (<see cref="QuickStatus.ReadEverySeconds"/>), and the network at once when Windows says it changed. The performance
    /// overlay moves clear of it (OverlayService.SetStatusStrip). What it shows is decided in <see cref="QuickStatus"/>.
    /// UI thread only.
    /// </summary>
    internal sealed class QuickStatusStrip : IDisposable
    {
        // A first size (design units) to show the window at before its content has one: it is fitted to that once laid
        // out (Fit), and nothing of it is seen until then.
        private const double StartWidth = 240, StartHeight = 44;

        private readonly DispatcherQueue _dispatcher;
        private readonly DispatcherQueueTimer _timer;
        private readonly Windows.UI.Color _fill, _edge;
        private readonly CornerRadius _corner;
        private readonly double _margin;
        private GameSurfaceWindow? _window;
        private Border? _body;
        private FrameworkElement? _networkPart, _batteryPart;
        private FontIcon? _network, _networkMissing, _battery;
        private TextBlock? _batteryText, _clock;
        private IntPtr _over;
        private TimeSpan _fadeIn;
        // Which showing a late fit, reading or leaving belongs to: each Show, Leave and Hide moves it on.
        private int _generation;
        private int _ticks;
        private bool _fitted, _networkKnown, _watchingNetwork;
        // The network as last read, so the next showing has it from its first frame.
        private (NetworkLink Link, int? Bars)? _lastNetwork;

        /// <param name="fill">The card's fill.</param>
        /// <param name="edge">The card's edge.</param>
        /// <param name="corner">The card's corners.</param>
        /// <param name="margin">The card's margin from the screen's edges, in design units.</param>
        public QuickStatusStrip(DispatcherQueue dispatcher, Windows.UI.Color fill, Windows.UI.Color edge, CornerRadius corner, double margin)
        {
            _dispatcher = dispatcher;
            _fill = fill;
            _edge = edge;
            _corner = corner;
            _margin = margin;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.IsRepeating = true;
            _timer.Tick += (_, _) => Tick();
        }

        /// <summary>On screen, or fading out.</summary>
        public bool Showing { get; private set; }

        /// <summary>
        /// Show it at the top right of the display <paramref name="over"/> is on, fading in over <paramref name="fadeIn"/>
        /// once it has its size. False when it couldn't be shown (logged): Quick access opens without it.
        /// </summary>
        public bool Show(IntPtr over, TimeSpan fadeIn)
        {
            int generation = ++_generation;
            _over = over;
            _fadeIn = fadeIn;
            _fitted = false;
            try
            {
                _window ??= new GameSurfaceWindow(clickThrough: true);
                _window.Content = Build(generation);
                ShowClock();
                ReadBattery();
                if (_lastNetwork is { } known) ShowNetwork(known);
                ReadNetwork();
                _window.ShowPopup(over, StartWidth, StartHeight, AchievementPopupLook.TopRight, _margin, _margin);
                Showing = true;
                _ticks = 0;
                _timer.Start();
                if (!_watchingNetwork)
                {
                    NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
                    _watchingNetwork = true;
                }
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickMenu] status strip unavailable: {ex.Message}");
                Showing = true; // so Hide takes down whatever of it got on screen
                Hide();
                return false;
            }
        }

        /// <summary>Fade out over <paramref name="duration"/> (the card's leaving slide), then hide, unless shown again meanwhile.</summary>
        public void Leave(TimeSpan duration)
        {
            if (!Showing) return;
            int generation = ++_generation;
            StopReading();
            if (_body is { } body)
            {
                body.OpacityTransition = new ScalarTransition { Duration = duration };
                body.Opacity = 0;
            }
            _ = HideAfterAsync(generation, duration);
        }

        private async Task HideAfterAsync(int generation, TimeSpan after)
        {
            await Task.Delay(after);
            if (generation == _generation) Hide();
        }

        /// <summary>Hidden now, and the performance overlay back in its place.</summary>
        public void Hide()
        {
            _generation++;
            StopReading();
            if (!Showing) return;
            Showing = false;
            OverlayService.SetStatusStrip(0, 0, 0, 0);
            try
            {
                _window?.Hide();
                if (_window != null) _window.Content = null;
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickMenu] hiding the status strip failed: {ex.Message}"); }
            _body = null;
            _networkPart = _batteryPart = null;
            _network = _networkMissing = _battery = null;
            _batteryText = _clock = null;
        }

        /// <summary>Put it in its corner again (the display's mode or scaling changed).</summary>
        public void Place()
        {
            if (Showing && _fitted) Fit(_generation);
        }

        public void Dispose()
        {
            Hide();
            _window?.Dispose();
            _window = null;
        }

        private UIElement Build(int generation)
        {
            _networkMissing = Icon(Palette.LightAt(Opacity.Strong));
            _network = Icon(Palette.Text);
            // The bars a weak Wi-Fi signal doesn't have show faintly under the ones it has (QuickStatus.ShowsMissingBars).
            var network = new Grid { Children = { _networkMissing, _network }, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            _networkPart = network;
            _networkKnown = false;

            _battery = Icon(Palette.Text);
            _batteryText = Text();
            var battery = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _battery, _batteryText }, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(battery, L10n.Get("Battery"));
            _batteryPart = battery;

            _clock = Text();
            AutomationProperties.SetName(_clock, L10n.Get("Clock"));

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Center,
                Children = { network, battery, _clock },
            };
            _body = new Border
            {
                Background = Palette.Paint(_fill), BorderBrush = Palette.Paint(_edge), BorderThickness = new Thickness(1),
                CornerRadius = _corner, Padding = new Thickness(16, 9, 16, 9), Child = row,
                RequestedTheme = ElementTheme.Dark, IsHitTestVisible = false, Opacity = 0,
            };
            _body.SizeChanged += (_, _) => Fit(generation);
            // A canvas lets it be as big as what it shows, whatever the window's size; on a clear ground, so only its own
            // shape shows.
            var ground = new Canvas { Background = Palette.Paint(Palette.Clear), IsHitTestVisible = false };
            ground.Children.Add(_body);
            return ground;
        }

        private static FontIcon Icon(Windows.UI.Color ink) => new()
        {
            FontSize = TypeRamp.Subtitle, Foreground = Palette.Paint(ink), VerticalAlignment = VerticalAlignment.Center,
        };

        private static TextBlock Text() => new()
        {
            FontSize = TypeRamp.Body, FontWeight = TypeRamp.Medium, Foreground = Palette.Paint(Palette.Text), VerticalAlignment = VerticalAlignment.Center,
        };

        /// <summary>
        /// The window takes the size of what it shows, at the top right, and tells the overlay where it is. The first time,
        /// once the network is known too (its icon would widen it), it fades in.
        /// </summary>
        private void Fit(int generation)
        {
            if (generation != _generation || !Showing || _window == null || _body is not { } body) return;
            double width = Math.Ceiling(body.ActualWidth), height = Math.Ceiling(body.ActualHeight);
            if (width <= 0 || height <= 0) return;
            try
            {
                _window.ShowPopup(_over, width, height, AchievementPopupLook.TopRight, _margin, _margin);
                var bounds = _window.Bounds;
                OverlayService.SetStatusStrip(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickMenu] status strip could not be placed: {ex.Message}");
                return;
            }
            if (_fitted || !_networkKnown) return;
            _fitted = true;
            // Drawn once where it is first, then faded in, as the card slides in beside it.
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (generation != _generation || !ReferenceEquals(body, _body)) return;
                body.OpacityTransition = new ScalarTransition { Duration = _fadeIn };
                body.Opacity = 1;
            });
        }

        private void Tick()
        {
            if (!Showing)
            {
                _timer.Stop();
                return;
            }
            ShowClock();
            if (++_ticks % QuickStatus.ReadEverySeconds != 0) return;
            ReadBattery();
            ReadNetwork();
        }

        private void StopReading()
        {
            _timer.Stop();
            if (!_watchingNetwork) return;
            NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
            _watchingNetwork = false;
        }

        private void ShowClock()
        {
            if (_clock == null) return;
            string time = QuickStatus.Clock(DateTime.Now, SettingsStore.Data.Clock24h);
            if (_clock.Text != time) _clock.Text = time;
        }

        /// <summary>The battery as Home's top bar reads it; left out where there is none.</summary>
        private void ReadBattery()
        {
            if (_batteryPart == null || _battery == null || _batteryText == null) return;
            int? percent = null;
            bool charging = false;
            try
            {
                var report = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                percent = QuickStatus.BatteryPercent(report.FullChargeCapacityInMilliwattHours, report.RemainingCapacityInMilliwattHours);
                charging = report.Status == Windows.System.Power.BatteryStatus.Charging;
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickMenu] status strip: battery unreadable: {ex.Message}"); }
            _batteryPart.Visibility = percent is null ? Visibility.Collapsed : Visibility.Visible;
            if (percent is not int p) return;
            _battery.Glyph = QuickStatus.BatteryGlyph(p, charging);
            _batteryText.Text = QuickStatus.BatteryText(p);
        }

        // Raised on a thread of Windows' own.
        private void OnNetworkStatusChanged(object sender) => _dispatcher.TryEnqueue(() =>
        {
            if (Showing) ReadNetwork();
        });

        /// <summary>The network, read off the UI thread (Windows can take a moment to answer), shown once read.</summary>
        private void ReadNetwork()
        {
            int generation = _generation;
            _ = Task.Run(() =>
            {
                var network = NetworkNow();
                _dispatcher.TryEnqueue(() =>
                {
                    if (generation != _generation || !Showing) return;
                    if (network is { } read)
                    {
                        _lastNetwork = read;
                        ShowNetwork(read);
                    }
                    else if (!_networkKnown)
                    {
                        // Unreadable: the strip shows without it rather than not at all.
                        _networkKnown = true;
                        Fit(generation);
                    }
                });
            });
        }

        /// <summary>How the PC is online now, as Windows' internet connection profile says; null when it can't be read.</summary>
        internal static (NetworkLink Link, int? Bars)? NetworkNow()
        {
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile == null) return (NetworkLink.Offline, (int?)null);
                var level = profile.GetNetworkConnectivityLevel();
                bool internet = level is NetworkConnectivityLevel.InternetAccess or NetworkConnectivityLevel.ConstrainedInternetAccess;
                bool wlan = profile.IsWlanConnectionProfile;
                bool ethernet = profile.NetworkAdapter?.IanaInterfaceType == 6; // IANA ethernetCsmacd
                int? bars = wlan && profile.GetSignalBars() is byte signal ? signal : null;
                return (QuickStatus.Link(connected: true, internet, wlan, ethernet), bars);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[QuickMenu] status strip: network unreadable: {ex.Message}");
                return null;
            }
        }

        private void ShowNetwork((NetworkLink Link, int? Bars) network)
        {
            if (_networkPart == null || _network == null || _networkMissing == null) return;
            var (link, bars) = network;
            _network.Glyph = QuickStatus.NetworkGlyph(link, bars);
            _networkMissing.Glyph = QuickStatus.WiFiGlyph;
            _networkMissing.Visibility = QuickStatus.ShowsMissingBars(link, bars) ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(_networkPart, L10n.Get(link switch
            {
                NetworkLink.Offline => "Offline",
                NetworkLink.WiFi => "WiFi",
                _ => "Connected",
            }));
            _networkPart.Visibility = Visibility.Visible;
            if (_networkKnown) return;
            _networkKnown = true;
            // Its size may not change with it (a known network shown from the first frame): fitted here, not only on SizeChanged.
            Fit(_generation);
        }
    }
}
