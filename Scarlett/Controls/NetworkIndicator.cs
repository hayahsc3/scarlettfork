using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Scarlett.Controls
{
    /// <summary>
    /// The network on Home's top bar, beside the battery: Wi-Fi bars by signal strength (the bars a weak signal doesn't
    /// have show faintly under it), an Ethernet plug, or offline, as Quick access's status corner shows it
    /// (QuickStatusStrip.NetworkNow, QuickStatus). It reads the network while it is on screen: at once when Windows says it
    /// changed, and every few seconds for the Wi-Fi signal, which Windows doesn't announce. Hidden until it has been read,
    /// and when it can't be.
    /// </summary>
    public sealed class NetworkIndicator : Grid
    {
        private readonly FontIcon _missing, _icon;
        private DispatcherQueueTimer? _timer;
        private bool _watching, _reading;

        public NetworkIndicator()
        {
            _missing = new FontIcon { FontSize = TypeRamp.Subtitle, Foreground = Palette.Paint(Palette.LightAt(Scarlett.Theming.Opacity.Strong)), Glyph = QuickStatus.WiFiGlyph };
            _icon = new FontIcon { FontSize = TypeRamp.Subtitle };
            Children.Add(_missing);
            Children.Add(_icon);
            VerticalAlignment = VerticalAlignment.Center;
            Visibility = Visibility.Collapsed;
            Loaded += (_, _) => Start();
            Unloaded += (_, _) => Stop();
        }

        private void Start()
        {
            if (_timer == null)
            {
                _timer = DispatcherQueue.CreateTimer();
                _timer.Interval = TimeSpan.FromSeconds(QuickStatus.ReadEverySeconds);
                _timer.Tick += (_, _) => Read();
            }
            _timer.Start();
            if (!_watching)
            {
                NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
                _watching = true;
            }
            Read();
        }

        private void Stop()
        {
            _timer?.Stop();
            if (!_watching) return;
            NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
            _watching = false;
        }

        // Raised on a thread of Windows' own.
        private void OnNetworkStatusChanged(object sender) => DispatcherQueue.TryEnqueue(Read);

        /// <summary>The network, read off the UI thread (Windows can take a moment to answer), shown once read.</summary>
        private void Read()
        {
            if (_reading) return;
            _reading = true;
            var ui = DispatcherQueue;
            _ = Task.Run(() =>
            {
                var network = QuickStatusStrip.NetworkNow();
                ui.TryEnqueue(() =>
                {
                    _reading = false;
                    Show(network);
                });
            });
        }

        private void Show((NetworkLink Link, int? Bars)? network)
        {
            if (network is not { } read)
            {
                Visibility = Visibility.Collapsed;
                return;
            }
            var (link, bars) = read;
            _icon.Glyph = QuickStatus.NetworkGlyph(link, bars);
            _missing.Visibility = QuickStatus.ShowsMissingBars(link, bars) ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(this, L10n.Get(link switch
            {
                NetworkLink.Offline => "Offline",
                NetworkLink.WiFi => "WiFi",
                _ => "Connected",
            }));
            Visibility = Visibility.Visible;
        }
    }
}
