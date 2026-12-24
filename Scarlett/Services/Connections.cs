using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Foundation;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Scarlett.Services
{
    /// <summary>
    /// What Connections knows now, for Quick access's tiles and Settings → Connections: whether Wi-Fi and Bluetooth are
    /// on (null: no such radio), the Wi-Fi network joined, the Bluetooth devices connected, and airplane mode.
    /// <see cref="RadiosKnown"/> is false until the radios have been read once (or when Windows wouldn't say): the tiles
    /// are offered then, as the device most likely has the radios.
    /// </summary>
    internal sealed record ConnectionsStatus(bool? WiFi, string? Network, bool? Bluetooth, IReadOnlyList<string> BluetoothConnected,
        bool AirplaneMode, bool RadiosKnown)
    {
        public static readonly ConnectionsStatus Unknown = new(null, null, null, Array.Empty<string>(), false, false);
    }

    /// <summary>Why a Wi-Fi scan has no networks to show.</summary>
    internal enum WifiProblem { None, NoAdapter, NoAccess, Failed }

    /// <summary>A Wi-Fi scan: the adapter to join through and the networks in the order the lists show them.</summary>
    internal sealed record WifiNetworks(WiFiAdapter? Adapter, IReadOnlyList<WiFiAvailableNetwork> Networks, WifiProblem Problem);

    /// <summary>
    /// A Bluetooth device as the lists show it: the endpoint shown (<see cref="Device"/>), what the rules made of it, and
    /// every endpoint it has (both halves of a dual-mode device, which removing it forgets together).
    /// </summary>
    internal sealed record BluetoothEntry(DeviceInformation Device, BluetoothListed Listed, IReadOnlyList<DeviceInformation> Endpoints)
    {
        public string Id => Listed.Shown.Id;
        public string Name => Listed.Shown.Name;
        public bool Connected => Listed.Connected;
        public BluetoothKind Kind => Listed.Shown.Kind;
        public string? Address => Listed.Shown.Address;
    }

    /// <summary>
    /// Wi-Fi, Bluetooth and airplane mode, switched the way Windows' quick settings switch them (Windows.Devices.Radios),
    /// for Quick access's Connections tiles and Settings → Connections, which make up for Game Bar and Windows' quick
    /// settings not being there in Xbox mode. The radios are read once and kept; their state, the network joined and the
    /// Bluetooth devices connected are read again in the background when <see cref="Status"/> is asked for and is a few
    /// seconds old (the menu asks every second while it is open). Airplane mode has no public switch in Windows, so it
    /// is every radio off, remembering which were on to bring them back (ConnectionRules). Used on the UI thread only.
    /// Failures are logged with [Connections] and answered with false or an empty list; the callers show the toast.
    /// </summary>
    internal static class Connections
    {
        /// <summary>How old <see cref="Status"/> may get before reading it starts a fresh read.</summary>
        private static readonly TimeSpan StatusAge = TimeSpan.FromSeconds(3);
        /// <summary>How long the list of radios is kept: a Bluetooth dongle may be plugged in or out.</summary>
        private static readonly TimeSpan RadiosAge = TimeSpan.FromMinutes(1);

        private static IReadOnlyList<Radio> _radios = Array.Empty<Radio>();
        private static DateTime _radiosAt = DateTime.MinValue;
        private static bool _radioAccess;
        private static ConnectionsStatus _status = ConnectionsStatus.Unknown;
        private static DateTime _statusAt = DateTime.MinValue;
        private static Task? _refresh;
        private static bool _again;
        // Set from Windows' thread when a radio is switched (here, in Windows, or by its key): the next read is fresh.
        private static volatile bool _stale;
        // The radios airplane mode turned off, by ConnectionRules' key, to bring back when it is turned off.
        private static readonly HashSet<string> BeforeAirplane = new(StringComparer.Ordinal);
        private static bool _airplaneSwitching;
        private static WiFiAdapter? _adapter;
        private static string? _adapterId;
        private static WifiNetworks? _lastScan;
        private static string? _lastError;

        /// <summary>What is known now; a fresh read starts in the background when this is a few seconds old.</summary>
        public static ConnectionsStatus Status
        {
            get
            {
                // Not while a read runs: the menu asks every second, and each ask would send that read round again.
                if ((_stale || DateTime.UtcNow - _statusAt > StatusAge) && _refresh is not { IsCompleted: false }) _ = RefreshAsync();
                return _status;
            }
        }

        /// <summary>The last Wi-Fi scan, for a list to show at once while a new one runs; null before the first.</summary>
        public static WifiNetworks? LastScan => _lastScan;

        /// <summary>
        /// The device may have a radio of <paramref name="kind"/>: it has one, or the radios haven't been read yet. Where
        /// a tile or row for it shows (GameMenuDevice, Settings → Connections).
        /// </summary>
        public static bool MayHave(ConnectionRadio kind)
        {
            var status = Status;
            return !status.RadiosKnown || (kind == ConnectionRadio.WiFi ? status.WiFi : status.Bluetooth) != null;
        }

        /// <summary>Whether the radios of <paramref name="kind"/> are on, as last read (null: none, or not read yet).</summary>
        public static bool? IsOn(ConnectionRadio kind) => kind == ConnectionRadio.WiFi ? Status.WiFi : Status.Bluetooth;

        /// <summary>
        /// Read the radios, the network joined and the Bluetooth devices connected again. A read asked for while one runs
        /// makes that one go round again, so the answer awaited is never older than the ask.
        /// </summary>
        public static Task RefreshAsync()
        {
            if (_refresh is { IsCompleted: false })
            {
                _again = true;
                return _refresh;
            }
            return _refresh = RunRefreshAsync();
        }

        private static async Task RunRefreshAsync()
        {
            do
            {
                _again = false;
                _stale = false;
                await ReadStatusAsync();
            }
            while (_again);
            _statusAt = DateTime.UtcNow;
        }

        private static async Task ReadStatusAsync()
        {
            try
            {
                var radios = Readings(await RadiosAsync());
                // Not halfway through switching them: the radios still to go off are on then.
                if (!_airplaneSwitching) Remember(ConnectionRules.StillOff(BeforeAirplane, radios.Select(r => r.Reading).ToList()));
                bool? wifi = ConnectionRules.IsOn(radios.Select(r => r.Reading), ConnectionRadio.WiFi);
                bool? bluetooth = ConnectionRules.IsOn(radios.Select(r => r.Reading), ConnectionRadio.Bluetooth);
                string? network = wifi == true ? ConnectedNetwork() : null;
                IReadOnlyList<string> connected = bluetooth == true
                    ? (await PairedDevicesAsync()).Where(d => d.Connected).Select(d => d.Name).ToList()
                    : Array.Empty<string>();
                // Without access Windows may list no radios at all: that says nothing about the device, so the tiles stay.
                bool known = _radioAccess || radios.Count > 0;
                _status = new ConnectionsStatus(wifi, network, bluetooth, connected,
                    ConnectionRules.AirplaneModeOn(radios.Select(r => r.Reading).ToList()), known);
            }
            catch (Exception ex) { LogOnce($"reading the radios failed: {ex.GetType().Name} {ex.Message}"); }
        }

        /// <summary>The Wi-Fi network joined now, by name; null when none is.</summary>
        public static string? ConnectedNetwork()
        {
            try
            {
                foreach (var profile in NetworkInformation.GetConnectionProfiles())
                    if (profile.IsWlanConnectionProfile && profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None
                        && profile.WlanConnectionProfileDetails?.GetConnectedSsid() is { Length: > 0 } ssid)
                        return ssid;
            }
            catch (Exception ex) { LogOnce($"reading the network failed: {ex.GetType().Name}"); }
            return null;
        }

        // ── Radios ─────────────────────────────────────────────────────

        /// <summary>
        /// The radios, read once a minute at most. Access is asked for first, as switching needs it (the package declares
        /// the radios capability); Windows lists them either way.
        /// </summary>
        private static async Task<IReadOnlyList<Radio>> RadiosAsync(bool fresh = false)
        {
            if (!fresh && DateTime.UtcNow - _radiosAt < RadiosAge) return _radios;
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed) LogOnce($"Windows didn't allow switching the radios ({access})");
            _radioAccess = access == RadioAccessStatus.Allowed;
            var radios = await Radio.GetRadiosAsync();
            foreach (var old in _radios) old.StateChanged -= OnRadioChanged;
            foreach (var radio in radios) radio.StateChanged += OnRadioChanged;
            _radios = radios.ToList();
            _radiosAt = DateTime.UtcNow;
            return _radios;
        }

        private static readonly TypedEventHandler<Radio, object> OnRadioChanged = (_, _) => _stale = true;

        /// <summary>The radios that can be switched (on or off: not disabled or unknown), each with what the rules read.</summary>
        private static List<(Radio Radio, RadioReading Reading)> Readings(IReadOnlyList<Radio> radios) =>
            radios.Where(r => r.State is RadioState.On or RadioState.Off)
                .Select(r => (Radio: r, Reading: new RadioReading(KindOf(r.Kind), r.Name ?? "", r.State == RadioState.On)))
                .ToList();

        private static ConnectionRadio KindOf(RadioKind kind) => kind switch
        {
            RadioKind.WiFi => ConnectionRadio.WiFi,
            RadioKind.Bluetooth => ConnectionRadio.Bluetooth,
            _ => ConnectionRadio.Other,
        };

        /// <summary>Wi-Fi or Bluetooth on or off (every radio of that kind). False when it couldn't be, or there is none.</summary>
        public static async Task<bool> SetAsync(ConnectionRadio kind, bool on)
        {
            bool ok;
            try
            {
                var radios = Readings(await RadiosAsync(fresh: true)).Where(r => r.Reading.Kind == kind).Select(r => r.Radio).ToList();
                ok = radios.Count > 0 && await SwitchAsync(radios, on);
                if (radios.Count == 0) DebugLogger.Log($"[Connections] no {kind} radio to turn {(on ? "on" : "off")}");
                else DebugLogger.Log($"[Connections] {kind} {(on ? "on" : "off")}: {(ok ? "done" : "refused")}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] {kind} {(on ? "on" : "off")} failed: {ex.GetType().Name} {ex.Message}");
                ok = false;
            }
            await RefreshAsync();
            return ok;
        }

        /// <summary>
        /// Airplane mode on (every radio that is on turned off, and remembered) or off (the radios it turned off back on,
        /// or every radio when it remembers none: ConnectionRules.ToRestore). False when a radio couldn't be switched.
        /// A press while an earlier one is still switching does nothing: the status it went by is not true any more, and
        /// turning on again halfway would remember only the radios not off yet, so the others never came back.
        /// </summary>
        public static async Task<bool> SetAirplaneModeAsync(bool on)
        {
            if (_airplaneSwitching) return true;
            _airplaneSwitching = true;
            try { return await SwitchAirplaneModeAsync(on); }
            finally { _airplaneSwitching = false; }
        }

        private static void Remember(IReadOnlyList<string> keys)
        {
            BeforeAirplane.Clear();
            BeforeAirplane.UnionWith(keys);
        }

        private static async Task<bool> SwitchAirplaneModeAsync(bool on)
        {
            bool ok;
            try
            {
                var radios = Readings(await RadiosAsync(fresh: true));
                var readings = radios.Select(r => r.Reading).ToList();
                IReadOnlyList<RadioReading> targets;
                if (on)
                {
                    targets = ConnectionRules.ToTurnOff(readings);
                    Remember(ConnectionRules.ToRemember(BeforeAirplane, readings));
                }
                else
                {
                    targets = ConnectionRules.ToRestore(BeforeAirplane, readings);
                    BeforeAirplane.Clear();
                }
                var keys = targets.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
                ok = await SwitchAsync(radios.Where(r => keys.Contains(r.Reading.Key)).Select(r => r.Radio).ToList(), !on);
                DebugLogger.Log($"[Connections] airplane mode {(on ? "on" : "off")}: {string.Join(", ", keys)} {(ok ? "switched" : "not all switched")}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] airplane mode {(on ? "on" : "off")} failed: {ex.GetType().Name} {ex.Message}");
                ok = false;
            }
            await RefreshAsync();
            return ok;
        }

        private static async Task<bool> SwitchAsync(IEnumerable<Radio> radios, bool on)
        {
            bool ok = true;
            foreach (var radio in radios)
            {
                var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                if (result != RadioAccessStatus.Allowed)
                {
                    DebugLogger.Log($"[Connections] {radio.Name} not switched: {result}");
                    ok = false;
                }
            }
            return ok;
        }

        // ── Wi-Fi ──────────────────────────────────────────────────────

        /// <summary>
        /// The Wi-Fi networks nearby, strongest first (LivingRoomViewModel.NetworksToList), through the first Wi-Fi
        /// adapter. <paramref name="scan"/>: scan first (a few seconds); otherwise the adapter's last scan, unless it has
        /// none yet. Scanning needs Windows' location setting to allow it (<see cref="WifiProblem.NoAccess"/>).
        /// </summary>
        public static async Task<WifiNetworks> ReadNetworksAsync(bool scan)
        {
            WifiNetworks result;
            try
            {
                var adapters = await DeviceInformation.FindAllAsync(WiFiAdapter.GetDeviceSelector());
                if (adapters.Count == 0) return new WifiNetworks(null, Array.Empty<WiFiAvailableNetwork>(), WifiProblem.NoAdapter);
                if (await WiFiAdapter.RequestAccessAsync() != WiFiAccessStatus.Allowed)
                    return new WifiNetworks(null, Array.Empty<WiFiAvailableNetwork>(), WifiProblem.NoAccess);
                if (_adapter == null || _adapterId != adapters[0].Id)
                {
                    _adapter = await WiFiAdapter.FromIdAsync(adapters[0].Id);
                    _adapterId = adapters[0].Id;
                }
                var adapter = _adapter;
                if (scan || adapter.NetworkReport.AvailableNetworks.Count == 0) await adapter.ScanAsync();
                var networks = LivingRoomViewModel.NetworksToList(adapter.NetworkReport.AvailableNetworks,
                    network => network.Ssid, network => network.SignalBars, network => network.SecuritySettings.NetworkAuthenticationType).ToList();
                result = new WifiNetworks(adapter, networks, WifiProblem.None);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] Wi-Fi scan failed: {ex.GetType().Name} {ex.Message}");
                result = new WifiNetworks(null, Array.Empty<WiFiAvailableNetwork>(), WifiProblem.Failed);
            }
            if (result.Problem == WifiProblem.None) _lastScan = result;
            return result;
        }

        /// <summary>The network asks for a password (anything but an open network).</summary>
        public static bool Secured(WiFiAvailableNetwork network) =>
            network.SecuritySettings.NetworkAuthenticationType != NetworkAuthenticationType.Open80211;

        /// <summary>
        /// Join <paramref name="network"/>, Windows reconnecting to it later by itself. Without a password a saved or open
        /// network joins; a secured one Windows has no password for answers <see cref="WifiJoinOutcome.NeedsPassword"/>.
        /// </summary>
        public static async Task<WifiJoinOutcome> JoinAsync(WiFiAdapter adapter, WiFiAvailableNetwork network, PasswordCredential? password)
        {
            WifiJoinOutcome outcome;
            try
            {
                var result = password == null
                    ? await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic)
                    : await adapter.ConnectAsync(network, WiFiReconnectionKind.Automatic, password);
                outcome = ConnectionRules.AfterJoin(result.ConnectionStatus.ToString(), Secured(network), password != null);
                // The network's name stays out of the log: it can say where the player is.
                DebugLogger.Log($"[Connections] joining a {(Secured(network) ? "secured" : "open")} network{(password != null ? " with a password" : "")}: {result.ConnectionStatus} ({outcome})");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] joining a network failed: {ex.GetType().Name} {ex.Message}");
                outcome = WifiJoinOutcome.Failed;
            }
            await RefreshAsync();
            return outcome;
        }

        // ── Bluetooth ──────────────────────────────────────────────────

        /// <summary>
        /// The paired Bluetooth devices (classic and LE), each once, connected ones first (ConnectionRules.PairedToList), read
        /// once: Quick access's Bluetooth list and the living room's Bluetooth page. Settings watches them instead
        /// (BluetoothWatch). Empty when they couldn't be read.
        /// </summary>
        public static async Task<IReadOnlyList<BluetoothEntry>> PairedDevicesAsync()
        {
            try
            {
                var found = await Task.WhenAll(new[] { true, false }.Select(async classic =>
                    (await BluetoothDevices.FindAllAsync(classic, paired: true)).Select(device => (Device: device, Classic: classic))));
                var devices = found.SelectMany(list => list).GroupBy(device => device.Device.Id).ToDictionary(group => group.Key, group => group.First());
                return ConnectionRules.PairedToList(devices.Values.Select(device => BluetoothDevices.Read(device.Device, device.Classic)))
                    .Select(listed => new BluetoothEntry(devices[listed.Shown.Id].Device, listed, listed.Ids.Select(id => devices[id].Device).ToList()))
                    .ToList();
            }
            catch (Exception ex)
            {
                LogOnce($"reading paired Bluetooth devices failed: {ex.GetType().Name} {ex.Message}");
                return Array.Empty<BluetoothEntry>();
            }
        }

        /// <summary>
        /// Forget a paired device (Windows' Remove device): every endpoint it has, so a dual-mode device doesn't stay
        /// half paired. False when Windows wouldn't.
        /// </summary>
        public static async Task<bool> UnpairAsync(BluetoothEntry device)
        {
            bool ok = true;
            foreach (var endpoint in device.Endpoints.DefaultIfEmpty(device.Device))
            {
                try
                {
                    var result = await endpoint.Pairing.UnpairAsync();
                    ok &= result.Status is DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired;
                    // Device names stay out of the log: they often carry the owner's name.
                    DebugLogger.Log($"[Connections] removing a paired device: {result.Status}");
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Connections] removing a paired device failed: {ex.GetType().Name} {ex.Message}");
                    ok = false;
                }
            }
            await RefreshAsync();
            return ok;
        }

        /// <summary>
        /// Pair a device found nearby, the way Windows' basic pairing does (a device that asks for a PIN gets Windows'
        /// own prompt). Paired: it paired, now or already; Status: Windows' answer, null when the try threw.
        /// </summary>
        public static async Task<(bool Paired, string? Status)> PairAsync(DeviceInformation device)
        {
            (bool, string?) outcome;
            try
            {
                var result = await device.Pairing.PairAsync();
                string status = result.Status.ToString();
                outcome = (ConnectionRules.PairingSucceeded(status), status);
                DebugLogger.Log($"[Connections] pairing a device: {status}");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] pairing a device failed: {ex.GetType().Name} {ex.Message}");
                outcome = (false, null);
            }
            await RefreshAsync();
            return outcome;
        }

        /// <summary>A failure of a read that repeats every few seconds while the menu is open: logged once until it changes.</summary>
        private static void LogOnce(string message)
        {
            if (message == _lastError) return;
            _lastError = message;
            DebugLogger.Log("[Connections] " + message);
        }
    }
}
