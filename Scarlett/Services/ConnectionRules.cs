using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>The radios Connections tells apart: Wi-Fi, Bluetooth, and every other kind (mobile broadband, FM).</summary>
    internal enum ConnectionRadio { WiFi, Bluetooth, Other }

    /// <summary>
    /// A radio as Connections read it: its kind, its name (to tell two of a kind apart) and whether it is on. Only radios
    /// that can be switched are read: one Windows reports as disabled or unknown is left out.
    /// </summary>
    internal readonly record struct RadioReading(ConnectionRadio Kind, string Name, bool On)
    {
        /// <summary>How airplane mode remembers the radio between turning it off and bringing it back.</summary>
        public string Key => $"{Kind}:{Name}";
    }

    /// <summary>How joining a Wi-Fi network went.</summary>
    internal enum WifiJoinOutcome { Joined, NeedsPassword, Failed }

    /// <summary>
    /// The rules of Connections (Wi-Fi, Bluetooth and airplane mode, from Quick access and Settings → Connections), free
    /// of Windows calls so they can be tested: whether a kind of radio is on, what airplane mode turns off and brings back,
    /// what a try at joining a network means, the tiles' values, and for Bluetooth devices: which are listed, once each
    /// and in what order, what kind each is (its icon), and how Re-pair finds a forgotten device again.
    /// </summary>
    internal static class ConnectionRules
    {
        /// <summary>Whether the radios of <paramref name="kind"/> are on (any of them); null when there is none.</summary>
        public static bool? IsOn(IEnumerable<RadioReading> radios, ConnectionRadio kind)
        {
            bool? on = null;
            foreach (var radio in radios)
                if (radio.Kind == kind) on = on == true || radio.On;
            return on;
        }

        /// <summary>
        /// Airplane mode is on when there are radios and every one is off. Windows has no public switch for its own
        /// airplane mode, so Scarlett's is all radios off: Windows' own turns them all off too, so it reads as on here.
        /// </summary>
        public static bool AirplaneModeOn(IReadOnlyCollection<RadioReading> radios) => radios.Count > 0 && radios.All(r => !r.On);

        /// <summary>What turning airplane mode on turns off: the radios that are on, which it remembers to bring back.</summary>
        public static IReadOnlyList<RadioReading> ToTurnOff(IEnumerable<RadioReading> radios) => radios.Where(r => r.On).ToList();

        /// <summary>
        /// What airplane mode still has off, of what it remembers: a radio seen on since was brought back another way (or
        /// never went off), so it isn't airplane mode's to bring back. One not there now (a dongle pulled out) stays.
        /// </summary>
        public static IReadOnlyList<string> StillOff(IEnumerable<string> remembered, IReadOnlyCollection<RadioReading> radios) =>
            remembered.Where(key => !radios.Any(r => r.On && r.Key == key)).ToList();

        /// <summary>
        /// What to remember when airplane mode is turned on: the radios it turns off now, and those an earlier try turned
        /// off that are still off (one radio refused then, so the player presses again).
        /// </summary>
        public static IReadOnlyList<string> ToRemember(IEnumerable<string> remembered, IReadOnlyCollection<RadioReading> radios) =>
            StillOff(remembered, radios).Concat(ToTurnOff(radios).Select(r => r.Key)).Distinct().ToList();

        /// <summary>
        /// What turning airplane mode off turns on: the radios it turned off that are still there; when it remembers none
        /// (Scarlett has restarted since, or airplane mode was turned on in Windows), every radio, as nothing says which
        /// were on.
        /// </summary>
        public static IReadOnlyList<RadioReading> ToRestore(IReadOnlyCollection<string> remembered, IReadOnlyCollection<RadioReading> radios)
        {
            var kept = radios.Where(r => remembered.Contains(r.Key)).ToList();
            return kept.Count > 0 ? kept : radios.ToList();
        }

        /// <summary>
        /// What a try at joining a network means, from Windows' answer (WiFiConnectionStatus by name). A secured network
        /// tried without a password joins when Windows has it saved; when it hasn't, Windows answers that the credential is
        /// wrong (or, on some drivers, an unspecified failure), so the password is asked for.
        /// </summary>
        public static WifiJoinOutcome AfterJoin(string status, bool secured, bool withPassword) => status switch
        {
            "Success" => WifiJoinOutcome.Joined,
            "InvalidCredential" or "UnspecifiedFailure" when secured && !withPassword => WifiJoinOutcome.NeedsPassword,
            _ => WifiJoinOutcome.Failed,
        };

        /// <summary>The Wi-Fi tile's value: the network joined, Not connected, Off, or <paramref name="unknown"/> without a Wi-Fi radio.</summary>
        public static string WifiValue(bool? on, string? network, string off, string notConnected, string unknown) => on switch
        {
            null => unknown,
            false => off,
            true => string.IsNullOrWhiteSpace(network) ? notConnected : network,
        };

        /// <summary>
        /// The Bluetooth tile's value: the device connected (the first, and how many more: "Controller +1"), On with none,
        /// Off, or <paramref name="unknown"/> without a Bluetooth radio.
        /// </summary>
        public static string BluetoothValue(bool? on, IReadOnlyList<string> connected, string onText, string off, string unknown) => on switch
        {
            null => unknown,
            false => off,
            true when connected.Count == 0 => onText,
            true when connected.Count == 1 => connected[0],
            _ => $"{connected[0]} +{connected.Count - 1}",
        };

        // ── Bluetooth devices ──────────────────────────────────────────

        /// <summary>How long Pair a new device searches before it offers Search again: nearby LE devices keep advertising, so the search never ends by itself.</summary>
        public static readonly TimeSpan NearbySearchTime = TimeSpan.FromSeconds(30);

        /// <summary>How long Re-pair waits for the forgotten device to show up in pairing mode.</summary>
        public static readonly TimeSpan RepairSearchTime = TimeSpan.FromSeconds(60);

        /// <summary>How many times Re-pair tries to pair the device it found before it gives up (the first try can meet a device not yet ready).</summary>
        public const int RepairAttempts = 3;

        /// <summary>
        /// Paired Bluetooth devices as the lists show them: named ones, each once (a dual-mode device once, not as its
        /// classic and LE halves), the connected ones first, by name.
        /// </summary>
        public static IReadOnlyList<BluetoothListed> PairedToList(IEnumerable<BluetoothSeen> devices) =>
            OnePerDevice(devices)
                .Where(device => !string.IsNullOrWhiteSpace(device.Shown.Name))
                .OrderByDescending(device => device.Connected)
                .ThenBy(device => device.Shown.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

        /// <summary>
        /// The devices nearby as Pair a new device lists them: named ones that can pair, each once, in the order given
        /// (the order they were found: <see cref="FoundOrder"/>), so a row doesn't move under the cursor when another
        /// device turns up. A device whose name hasn't arrived yet stays out until it has one.
        /// </summary>
        public static IReadOnlyList<BluetoothListed> NearbyToList(IEnumerable<BluetoothSeen> devices) =>
            OnePerDevice(devices.Where(device => device.CanPair))
                .Where(device => !string.IsNullOrWhiteSpace(device.Shown.Name))
                .ToList();

        /// <summary>
        /// Each device once. Windows lists a dual-mode device twice, as a classic and an LE endpoint with the same address:
        /// they become one, shown as the classic one (it carries the class of device, and is what Windows Settings shows)
        /// unless only the LE one has a name yet, and connected when either is. Endpoints without an address stay apart.
        /// The order is that of each device's first endpoint.
        /// </summary>
        public static IReadOnlyList<BluetoothListed> OnePerDevice(IEnumerable<BluetoothSeen> devices) =>
            devices.DistinctBy(device => device.Id)
                .GroupBy(device => AddressKey(device.Address) ?? "#" + device.Id)
                .Select(group =>
                {
                    var all = group.ToList();
                    var shown = all.OrderByDescending(device => !string.IsNullOrWhiteSpace(device.Name))
                        .ThenByDescending(device => device.Classic).First();
                    return new BluetoothListed(shown, all.Any(device => device.Connected), all.Select(device => device.Id).ToList());
                })
                .ToList();

        /// <summary>A Bluetooth address as twelve upper-case hex digits, whatever Windows separated it with; null when it isn't one.</summary>
        public static string? AddressKey(string? address)
        {
            if (string.IsNullOrWhiteSpace(address)) return null;
            var digits = new string(address.Where(Uri.IsHexDigit).Select(char.ToUpperInvariant).ToArray());
            return digits.Length == 12 && digits != "000000000000" ? digits : null;
        }

        /// <summary>
        /// What kind of device it is, for its icon: from its class of device (classic), else its appearance (LE), else
        /// a word in its name, else <see cref="BluetoothKind.Other"/>.
        /// </summary>
        public static BluetoothKind KindOf(int? codMajor, int? codMinor, int? appearanceCategory, int? appearanceSubcategory, string? name)
        {
            var kind = codMajor is int major ? KindFromClass(major, codMinor ?? 0) : BluetoothKind.Other;
            if (kind == BluetoothKind.Other && appearanceCategory is int category) kind = KindFromAppearance(category, appearanceSubcategory ?? 0);
            if (kind == BluetoothKind.Other) kind = KindFromName(name);
            return kind;
        }

        /// <summary>
        /// The kind from a classic device's class of device (Bluetooth Assigned Numbers): the major class and its
        /// six-bit minor class. Peripherals carry two fields in the minor class: keyboard and pointing device in its top
        /// two bits, the device type (joystick, gamepad, pen...) in the low four.
        /// </summary>
        public static BluetoothKind KindFromClass(int major, int minor) => major switch
        {
            1 => BluetoothKind.Computer,
            2 => BluetoothKind.Phone,
            // Audio/video: headset, hands-free, headphones; loudspeaker, portable, car and hi-fi audio; gaming toy.
            4 => minor switch
            {
                1 or 2 or 6 => BluetoothKind.Headphones,
                5 or 7 or 8 or 10 => BluetoothKind.Speaker,
                18 => BluetoothKind.Controller,
                _ => BluetoothKind.Other,
            },
            5 => (minor & 0x0F) switch
            {
                1 or 2 => BluetoothKind.Controller,
                5 or 7 => BluetoothKind.Pen,
                _ => ((minor >> 4) & 0x03) switch
                {
                    1 or 3 => BluetoothKind.Keyboard,
                    2 => BluetoothKind.Mouse,
                    _ => BluetoothKind.Other,
                },
            },
            // Toy: controller, game.
            8 when minor is 4 or 5 => BluetoothKind.Controller,
            _ => BluetoothKind.Other,
        };

        /// <summary>
        /// The kind from an LE device's appearance (Bluetooth Assigned Numbers): its category (the top ten bits)
        /// and subcategory (the low six).
        /// </summary>
        public static BluetoothKind KindFromAppearance(int category, int subcategory) => category switch
        {
            0x001 => BluetoothKind.Phone,
            0x002 => BluetoothKind.Computer,
            // Human interface device: keyboard, mouse, joystick, gamepad, digitizer tablet, digital pen, touchpad.
            0x00F => subcategory switch
            {
                1 => BluetoothKind.Keyboard,
                2 or 9 => BluetoothKind.Mouse,
                3 or 4 => BluetoothKind.Controller,
                5 or 7 => BluetoothKind.Pen,
                _ => BluetoothKind.Other,
            },
            0x021 => BluetoothKind.Speaker,                 // Audio sink
            0x025 or 0x029 => BluetoothKind.Headphones,     // Wearable audio device, hearing aid
            0x02A => BluetoothKind.Controller,              // Gaming
            _ => BluetoothKind.Other,
        };

        /// <summary>
        /// The two halves of an appearance value: its category (the top ten bits) and subcategory (the low six), for
        /// <see cref="KindFromAppearance"/>.
        /// </summary>
        public static (int Category, int Subcategory) SplitAppearance(int appearance) => ((appearance >> 6) & 0x3FF, appearance & 0x3F);

        private static readonly string[] HeadphoneWords = { "headphone", "headset", "earbud", "buds", "airpods", "earphone" };
        private static readonly string[] ControllerWords = { "controller", "gamepad", "dualsense", "dualshock", "joy-con", "joycon", "8bitdo" };
        private static readonly string[] SpeakerWords = { "speaker", "soundbar", "soundlink" };
        private static readonly string[] MouseWords = { "mouse", "trackpad", "touchpad" };

        /// <summary>
        /// The kind from a word in the device's name, for devices that don't say what they are. Headphones are looked for
        /// first, so "Xbox Wireless Headset" is a headset and "headphones" isn't taken for a phone.
        /// </summary>
        public static BluetoothKind KindFromName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return BluetoothKind.Other;
            string lower = name.ToLowerInvariant();
            var words = lower.Split(new[] { ' ', '-', '_', '(', ')', '[', ']', '.', ',', '\'', '’' }, StringSplitOptions.RemoveEmptyEntries);
            if (HeadphoneWords.Any(word => lower.Contains(word))) return BluetoothKind.Headphones;
            if (ControllerWords.Any(word => lower.Contains(word)) || words.Contains("xbox")) return BluetoothKind.Controller;
            if (SpeakerWords.Any(word => lower.Contains(word))) return BluetoothKind.Speaker;
            if (lower.Contains("keyboard")) return BluetoothKind.Keyboard;
            if (MouseWords.Any(word => lower.Contains(word))) return BluetoothKind.Mouse;
            if (words.Any(word => word is "pen" or "stylus" or "pencil")) return BluetoothKind.Pen;
            if (lower.Contains("phone")) return BluetoothKind.Phone;
            if (words.Any(word => word is "pc" or "laptop" or "desktop" or "macbook")) return BluetoothKind.Computer;
            return BluetoothKind.Other;
        }

        /// <summary>The kind's icon (Segoe Fluent Icons), as Windows Settings draws its Bluetooth devices.</summary>
        public static string Glyph(BluetoothKind kind) => kind switch
        {
            BluetoothKind.Controller => "",
            BluetoothKind.Headphones => "",
            BluetoothKind.Speaker => "",
            BluetoothKind.Keyboard => "",
            BluetoothKind.Mouse => "",
            BluetoothKind.Phone => "",
            BluetoothKind.Computer => "",
            BluetoothKind.Pen => "",
            _ => "",
        };

        /// <summary>A pairing try worked: Windows' answer (DevicePairingResultStatus, by name) says paired, now or already.</summary>
        public static bool PairingSucceeded(string status) => status is "Paired" or "AlreadyPaired";

        /// <summary>What Pair a new device's searching line says.</summary>
        public static SearchLine SearchLineFor(bool searching, int found) =>
            searching ? SearchLine.Searching : found > 0 ? SearchLine.Finished : SearchLine.NothingFound;

        /// <summary>
        /// The device Re-pair is waiting for, among those that can pair now: the one at the forgotten device's address.
        /// Its name is the fallback when either address is unknown, and for an LE endpoint, which may come back at a new
        /// random address once Windows has forgotten its keys; a classic device keeps its address, so a classic one at
        /// another address is another device. An address match wins over a name match, and classic over LE.
        /// </summary>
        public static BluetoothSeen? FindForgotten(IEnumerable<BluetoothSeen> nearby, string? address, string name)
        {
            string? wanted = AddressKey(address);
            BluetoothSeen? byName = null;
            foreach (var device in nearby.Where(device => device.CanPair).OrderByDescending(device => device.Classic))
            {
                string? seen = AddressKey(device.Address);
                if (wanted != null && seen == wanted) return device;
                bool sameName = !string.IsNullOrWhiteSpace(name) && string.Equals(device.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
                if (sameName && (wanted == null || seen == null || !device.Classic)) byName ??= device;
            }
            return byName;
        }

        /// <summary>
        /// What Re-pair does after a pairing try: done when it paired; another try (once the device has had a moment) while
        /// tries and time are left, as the first can meet a device not yet ready; otherwise it gives up.
        /// </summary>
        public static RepairStep AfterRepairTry(bool paired, int tries, TimeSpan elapsed) =>
            paired ? RepairStep.Done
            : tries < RepairAttempts && elapsed < RepairSearchTime ? RepairStep.TryAgain
            : RepairStep.GiveUp;
    }

    /// <summary>What a Bluetooth device is, for its icon in the lists.</summary>
    internal enum BluetoothKind { Other, Controller, Headphones, Speaker, Keyboard, Mouse, Phone, Computer, Pen }

    /// <summary>What Pair a new device's searching line says: searching, done with devices to pick, or done with none.</summary>
    internal enum SearchLine { Searching, Finished, NothingFound }

    /// <summary>What Re-pair does after a pairing try.</summary>
    internal enum RepairStep { Done, TryAgain, GiveUp }

    /// <summary>
    /// One Bluetooth endpoint as Windows reported it (Connections reads it from the device's properties): classic or LE,
    /// its address, whether it is connected and can pair now, and its kind. <see cref="Name"/> may be empty while Windows
    /// hasn't read it yet.
    /// </summary>
    internal sealed record BluetoothSeen(string Id, string Name, string? Address, bool Classic, bool Connected, bool CanPair, BluetoothKind Kind);

    /// <summary>A device as the lists show it: the endpoint shown, whether it is connected, and every endpoint it has (to forget them all).</summary>
    internal sealed record BluetoothListed(BluetoothSeen Shown, bool Connected, IReadOnlyList<string> Ids);

    /// <summary>
    /// The order a search found devices in, by ID, so a list in that order keeps its rows where they are. A device that
    /// goes and comes back keeps its place.
    /// </summary>
    internal sealed class FoundOrder
    {
        private readonly Dictionary<string, long> _order = new(StringComparer.Ordinal);
        private long _next;

        /// <summary>A device was found (again).</summary>
        public void Seen(string id)
        {
            if (!_order.ContainsKey(id)) _order[id] = _next++;
        }

        /// <summary>A new search: every place is given up.</summary>
        public void Clear()
        {
            _order.Clear();
            _next = 0;
        }

        /// <summary><paramref name="items"/> in the order they were found; ones never seen go last.</summary>
        public IEnumerable<T> Sort<T>(IEnumerable<T> items, Func<T, string> id) =>
            items.OrderBy(item => _order.TryGetValue(id(item), out long at) ? at : long.MaxValue);
    }
}
