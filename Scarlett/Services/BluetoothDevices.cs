using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace Scarlett.Services
{
    /// <summary>
    /// How Bluetooth devices are read from Windows' device list (association endpoints, classic and LE apart): the
    /// properties asked for with each, and what the rules make of them (<see cref="BluetoothSeen"/>). Used by
    /// <see cref="BluetoothWatch"/> and Connections' one-off reads.
    /// </summary>
    internal static class BluetoothDevices
    {
        private const string AddressProperty = "System.Devices.Aep.DeviceAddress";
        private const string ConnectedProperty = "System.Devices.Aep.IsConnected";
        private const string PairedProperty = "System.Devices.Aep.IsPaired";
        private const string CanPairProperty = "System.Devices.Aep.CanPair";
        private const string CodMajorProperty = "System.Devices.Aep.Bluetooth.Cod.Major";
        private const string CodMinorProperty = "System.Devices.Aep.Bluetooth.Cod.Minor";
        private const string AppearanceProperty = "System.Devices.Aep.Bluetooth.Le.Appearance";
        private const string AppearanceCategoryProperty = "System.Devices.Aep.Bluetooth.Le.Appearance.Category";
        private const string AppearanceSubcategoryProperty = "System.Devices.Aep.Bluetooth.Le.Appearance.Subcategory";

        /// <summary>Everything the lists use: state, address, and what says the kind of device.</summary>
        private static readonly string[] AllProperties =
        {
            AddressProperty, ConnectedProperty, PairedProperty, CanPairProperty, CodMajorProperty, CodMinorProperty,
            AppearanceProperty, AppearanceCategoryProperty, AppearanceSubcategoryProperty,
        };

        /// <summary>
        /// What is asked for when Windows refuses the full set (a property name it doesn't know makes the whole ask fail):
        /// the kinds then come from the names alone.
        /// </summary>
        private static readonly string[] BasicProperties = { AddressProperty, ConnectedProperty, PairedProperty, CanPairProperty };

        private static bool _basicOnly;

        /// <summary>Classic or LE devices, paired or not.</summary>
        public static string Selector(bool classic, bool paired) =>
            classic ? BluetoothDevice.GetDeviceSelectorFromPairingState(paired) : BluetoothLEDevice.GetDeviceSelectorFromPairingState(paired);

        /// <summary>A watcher over classic or LE devices, paired or not, with the properties the lists read.</summary>
        public static DeviceWatcher CreateWatcher(bool classic, bool paired) =>
            WithProperties(properties => DeviceInformation.CreateWatcher(Selector(classic, paired), properties, DeviceInformationKind.AssociationEndpoint));

        /// <summary>The classic or LE devices, paired or not, read once.</summary>
        public static async Task<DeviceInformationCollection> FindAllAsync(bool classic, bool paired)
        {
            string selector = Selector(classic, paired);
            if (!_basicOnly)
            {
                try { return await DeviceInformation.FindAllAsync(selector, AllProperties, DeviceInformationKind.AssociationEndpoint); }
                catch (ArgumentException ex) { FullSetRefused(ex); }
            }
            return await DeviceInformation.FindAllAsync(selector, BasicProperties, DeviceInformationKind.AssociationEndpoint);
        }

        private static T WithProperties<T>(Func<string[], T> ask)
        {
            if (!_basicOnly)
            {
                try { return ask(AllProperties); }
                catch (ArgumentException ex) { FullSetRefused(ex); }
            }
            return ask(BasicProperties);
        }

        private static void FullSetRefused(Exception ex)
        {
            _basicOnly = true;
            DebugLogger.Log($"[Connections] Windows refused the Bluetooth class and appearance properties ({ex.GetType().Name}); kinds come from names");
        }

        /// <summary>What the rules need to know about one endpoint, from its properties as they are now.</summary>
        public static BluetoothSeen Read(DeviceInformation device, bool classic)
        {
            string name = device.Name ?? "";
            int? category = Number(device, AppearanceCategoryProperty), subcategory = Number(device, AppearanceSubcategoryProperty);
            if (Number(device, AppearanceProperty) is int appearance && appearance != 0)
                (category, subcategory) = ConnectionRules.SplitAppearance(appearance);
            var kind = classic
                ? ConnectionRules.KindOf(Number(device, CodMajorProperty), Number(device, CodMinorProperty), null, null, name)
                : ConnectionRules.KindOf(null, null, category, subcategory, name);
            string? address = device.Properties.TryGetValue(AddressProperty, out var value) ? value as string : null;
            return new BluetoothSeen(device.Id, name, address, classic, Flag(device, ConnectedProperty) ?? false,
                Flag(device, CanPairProperty) ?? device.Pairing.CanPair, kind);
        }

        /// <summary>Whether the endpoint is paired, as its properties say now (they follow a watcher's updates).</summary>
        public static bool IsPaired(DeviceInformation device) => Flag(device, PairedProperty) ?? device.Pairing.IsPaired;

        private static bool? Flag(DeviceInformation device, string property) =>
            device.Properties.TryGetValue(property, out var value) && value is bool flag ? flag : null;

        private static int? Number(DeviceInformation device, string property)
        {
            if (!device.Properties.TryGetValue(property, out var value) || value is not IConvertible number) return null;
            try { return number.ToInt32(CultureInfo.InvariantCulture); }
            catch (Exception) { return null; }
        }
    }

    /// <summary>
    /// A live list of Bluetooth devices, paired or not (classic and LE), from Windows' device watchers: each device shows
    /// as soon as Windows finds it, rather than when a whole search is over (FindAllAsync answers only then, often after
    /// 10–30 seconds). Names that arrive late, connections and pairings follow through the watchers' updates. Changes
    /// come in bursts, so <see cref="Changed"/> is raised once a burst has settled, on the UI thread. A time limit stops
    /// it by itself (a search for devices nearby never ends: LE devices keep advertising); <see cref="Stop"/> stops it at
    /// once. Made and used on the UI thread.
    /// </summary>
    internal sealed class BluetoothWatch
    {
        /// <summary>How long a burst of changes may last before the list is shown again.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

        private sealed class Source
        {
            public required DeviceWatcher Watcher;
            public required TypedEventHandler<DeviceWatcher, DeviceInformation> Added;
            public required TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> Updated;
            public required TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> Removed;
            public required TypedEventHandler<DeviceWatcher, object> Completed;
        }

        private readonly bool _paired;
        private readonly DispatcherQueue _queue;
        private readonly DispatcherQueueTimer _settle;
        private readonly DispatcherQueueTimer _limit;
        private readonly List<Source> _sources = new();
        private readonly Dictionary<string, (DeviceInformation Device, bool Classic)> _devices = new(StringComparer.Ordinal);
        private readonly FoundOrder _order = new();
        // A new start makes the events still on their way from the last one stale.
        private int _generation;
        private int _enumerating;

        /// <param name="paired">Paired devices (Settings' list), or devices nearby that aren't (pairing).</param>
        public BluetoothWatch(bool paired)
        {
            _paired = paired;
            _queue = DispatcherQueue.GetForCurrentThread();
            _settle = _queue.CreateTimer();
            _settle.IsRepeating = false;
            _settle.Interval = Settle;
            _settle.Tick += (_, _) => Changed?.Invoke();
            _limit = _queue.CreateTimer();
            _limit.IsRepeating = false;
            _limit.Tick += (_, _) =>
            {
                Stop();
                Changed?.Invoke();
            };
        }

        /// <summary>The list changed, or the search stopped at its time limit. On the UI thread.</summary>
        public event Action? Changed;

        /// <summary>The watchers are running.</summary>
        public bool Running { get; private set; }

        /// <summary>Every watcher has been through what Windows knew when it started (devices found later still come).</summary>
        public bool Enumerated => Running && _enumerating == 0;

        /// <summary>
        /// Start (again, from an empty list), stopping by itself after <paramref name="limit"/> when one is given. False
        /// when Windows wouldn't watch (logged).
        /// </summary>
        public bool Start(TimeSpan? limit = null)
        {
            Stop();
            _devices.Clear();
            _order.Clear();
            int generation = ++_generation;
            try
            {
                foreach (bool classic in new[] { true, false })
                {
                    // Windows raises these on its own threads: each is handled on the UI thread.
                    var source = new Source
                    {
                        Watcher = BluetoothDevices.CreateWatcher(classic, _paired),
                        Added = (_, device) => _queue.TryEnqueue(() => OnAdded(generation, classic, device)),
                        Updated = (_, update) => _queue.TryEnqueue(() => OnUpdated(generation, update)),
                        Removed = (_, update) => _queue.TryEnqueue(() => OnRemoved(generation, update)),
                        Completed = (_, _) => _queue.TryEnqueue(() => OnCompleted(generation)),
                    };
                    source.Watcher.Added += source.Added;
                    source.Watcher.Updated += source.Updated;
                    source.Watcher.Removed += source.Removed;
                    source.Watcher.EnumerationCompleted += source.Completed;
                    _sources.Add(source);
                }
                _enumerating = _sources.Count;
                foreach (var source in _sources) source.Watcher.Start();
                Running = true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Connections] watching {(_paired ? "paired" : "nearby")} Bluetooth devices failed: {ex.GetType().Name} {ex.Message}");
                Stop();
                return false;
            }
            if (limit is { } time)
            {
                _limit.Interval = time;
                _limit.Start();
            }
            return true;
        }

        /// <summary>Stop watching: the watchers are stopped and let go, the list stays as it was.</summary>
        public void Stop()
        {
            _limit.Stop();
            _settle.Stop();
            Running = false;
            foreach (var source in _sources)
            {
                source.Watcher.Added -= source.Added;
                source.Watcher.Updated -= source.Updated;
                source.Watcher.Removed -= source.Removed;
                source.Watcher.EnumerationCompleted -= source.Completed;
                try
                {
                    if (source.Watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) source.Watcher.Stop();
                }
                catch (Exception ex) { DebugLogger.Log($"[Connections] stopping a Bluetooth watcher: {ex.GetType().Name}"); }
            }
            _sources.Clear();
        }

        /// <summary>Every endpoint found, named or not, in the order found (Re-pair matches by address before a name arrives).</summary>
        public IReadOnlyList<BluetoothSeen> Seen() =>
            _order.Sort(_devices.Where(device => !_paired || BluetoothDevices.IsPaired(device.Value.Device))
                .Select(device => BluetoothDevices.Read(device.Value.Device, device.Value.Classic)), seen => seen.Id).ToList();

        /// <summary>The paired devices as Settings lists them (ConnectionRules.PairedToList).</summary>
        public IReadOnlyList<BluetoothEntry> Paired() => ConnectionRules.PairedToList(Seen()).Select(Entry).ToList();

        /// <summary>The devices nearby that can pair, as Pair a new device lists them, in the order found (ConnectionRules.NearbyToList).</summary>
        public IReadOnlyList<BluetoothEntry> Nearby() => ConnectionRules.NearbyToList(Seen()).Select(Entry).ToList();

        /// <summary>The endpoint with this ID, while it is in the list.</summary>
        public DeviceInformation? Device(string id) => _devices.TryGetValue(id, out var device) ? device.Device : null;

        private BluetoothEntry Entry(BluetoothListed listed) => new(_devices[listed.Shown.Id].Device, listed,
            listed.Ids.Where(_devices.ContainsKey).Select(id => _devices[id].Device).ToList());

        private void OnAdded(int generation, bool classic, DeviceInformation device)
        {
            if (generation != _generation || !Running) return;
            _devices[device.Id] = (device, classic);
            _order.Seen(device.Id);
            Touch();
        }

        private void OnUpdated(int generation, DeviceInformationUpdate update)
        {
            if (generation != _generation || !Running || !_devices.TryGetValue(update.Id, out var device)) return;
            device.Device.Update(update);
            Touch();
        }

        private void OnRemoved(int generation, DeviceInformationUpdate update)
        {
            if (generation != _generation || !Running || !_devices.Remove(update.Id)) return;
            Touch();
        }

        private void OnCompleted(int generation)
        {
            if (generation != _generation || !Running) return;
            _enumerating = Math.Max(0, _enumerating - 1);
            Touch();
        }

        /// <summary>Something changed: <see cref="Changed"/> follows once the burst has settled.</summary>
        private void Touch()
        {
            if (!_settle.IsRunning) _settle.Start();
        }
    }
}
