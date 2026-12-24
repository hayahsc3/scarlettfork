using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ConnectionRulesTests
    {
        private static RadioReading WiFi(bool on) => new(ConnectionRadio.WiFi, "Wi-Fi", on);
        private static RadioReading Bluetooth(bool on) => new(ConnectionRadio.Bluetooth, "Bluetooth", on);

        [Fact]
        public void AKindIsOnWhenAnyOfItsRadiosIsAndUnknownWithoutOne()
        {
            var radios = new[] { WiFi(false), Bluetooth(true), new RadioReading(ConnectionRadio.Bluetooth, "Dongle", false) };
            Assert.False(ConnectionRules.IsOn(radios, ConnectionRadio.WiFi));
            Assert.True(ConnectionRules.IsOn(radios, ConnectionRadio.Bluetooth));
            Assert.Null(ConnectionRules.IsOn(new[] { WiFi(true) }, ConnectionRadio.Bluetooth));
            Assert.Null(ConnectionRules.IsOn(Array.Empty<RadioReading>(), ConnectionRadio.WiFi));
        }

        [Fact]
        public void AirplaneModeIsEveryRadioOff()
        {
            Assert.True(ConnectionRules.AirplaneModeOn(new[] { WiFi(false), Bluetooth(false) }));
            Assert.False(ConnectionRules.AirplaneModeOn(new[] { WiFi(false), Bluetooth(true) }));
            // No radios: nothing to fly without.
            Assert.False(ConnectionRules.AirplaneModeOn(Array.Empty<RadioReading>()));
        }

        [Fact]
        public void AirplaneModeBringsBackOnlyWhatItTurnedOff()
        {
            var radios = new[] { WiFi(true), Bluetooth(false) };
            var off = ConnectionRules.ToTurnOff(radios);
            Assert.Equal(new[] { WiFi(true) }, off);
            var remembered = off.Select(r => r.Key).ToHashSet();
            // Later both are off: only Wi-Fi comes back, Bluetooth stays off as the player had it.
            var flying = new[] { WiFi(false), Bluetooth(false) };
            Assert.Equal(new[] { ConnectionRadio.WiFi }, ConnectionRules.ToRestore(remembered, flying).Select(r => r.Kind));
            // Nothing remembered (Scarlett restarted, or Windows' own airplane mode): every radio comes back.
            Assert.Equal(new[] { ConnectionRadio.WiFi, ConnectionRadio.Bluetooth },
                ConnectionRules.ToRestore(new HashSet<string>(), flying).Select(r => r.Kind));
            // What it remembered is gone (a dongle pulled out): every radio there is comes back.
            Assert.Equal(2, ConnectionRules.ToRestore(new HashSet<string> { "Bluetooth:Dongle" }, flying).Count);
        }

        [Fact]
        public void AirplaneModeTriedAgainAfterARefusalStillBringsBackWhatItTurnedOffFirst()
        {
            // Wi-Fi went off, Bluetooth refused; the player presses again.
            var first = ConnectionRules.ToRemember(Array.Empty<string>(), new[] { WiFi(true), Bluetooth(true) });
            var second = ConnectionRules.ToRemember(first, new[] { WiFi(false), Bluetooth(true) });
            var flying = new[] { WiFi(false), Bluetooth(false) };
            Assert.Equal(new[] { ConnectionRadio.WiFi, ConnectionRadio.Bluetooth }, ConnectionRules.ToRestore(second, flying).Select(r => r.Kind));
        }

        [Fact]
        public void ARadioTurnedOnSinceIsNotAirplaneModesToBringBack()
        {
            var remembered = new[] { WiFi(true).Key, Bluetooth(true).Key };
            // Bluetooth was turned on by itself, then off again: airplane mode forgets it.
            var kept = ConnectionRules.StillOff(remembered, new[] { WiFi(false), Bluetooth(true) });
            Assert.Equal(new[] { WiFi(true).Key }, kept);
            Assert.Equal(new[] { WiFi(true).Key }, ConnectionRules.ToRemember(kept, new[] { WiFi(true), Bluetooth(false) }));
            // A dongle pulled out isn't there to be seen: still remembered.
            Assert.Equal(new[] { "Bluetooth:Dongle" }, ConnectionRules.StillOff(new[] { "Bluetooth:Dongle" }, new[] { WiFi(true) }));
        }

        [Fact]
        public void ASecuredNetworkWithoutASavedPasswordAsksForOne()
        {
            Assert.Equal(WifiJoinOutcome.Joined, ConnectionRules.AfterJoin("Success", secured: true, withPassword: false));
            Assert.Equal(WifiJoinOutcome.NeedsPassword, ConnectionRules.AfterJoin("InvalidCredential", secured: true, withPassword: false));
            Assert.Equal(WifiJoinOutcome.NeedsPassword, ConnectionRules.AfterJoin("UnspecifiedFailure", secured: true, withPassword: false));
            // A wrong password typed, an open network, or a network gone: it failed, nothing more to ask.
            Assert.Equal(WifiJoinOutcome.Failed, ConnectionRules.AfterJoin("InvalidCredential", secured: true, withPassword: true));
            Assert.Equal(WifiJoinOutcome.Failed, ConnectionRules.AfterJoin("UnspecifiedFailure", secured: false, withPassword: false));
            Assert.Equal(WifiJoinOutcome.Failed, ConnectionRules.AfterJoin("NetworkNotAvailable", secured: true, withPassword: false));
            Assert.Equal(WifiJoinOutcome.Failed, ConnectionRules.AfterJoin("Timeout", secured: true, withPassword: false));
        }

        [Fact]
        public void TheTilesSayWhatIsConnected()
        {
            Assert.Equal("Home", ConnectionRules.WifiValue(true, "Home", "Off", "Not connected", "—"));
            Assert.Equal("Not connected", ConnectionRules.WifiValue(true, null, "Off", "Not connected", "—"));
            Assert.Equal("Off", ConnectionRules.WifiValue(false, "Home", "Off", "Not connected", "—"));
            Assert.Equal("—", ConnectionRules.WifiValue(null, null, "Off", "Not connected", "—"));

            Assert.Equal("On", ConnectionRules.BluetoothValue(true, Array.Empty<string>(), "On", "Off", "—"));
            Assert.Equal("Pad", ConnectionRules.BluetoothValue(true, new[] { "Pad" }, "On", "Off", "—"));
            Assert.Equal("Pad +2", ConnectionRules.BluetoothValue(true, new[] { "Pad", "Buds", "Mouse" }, "On", "Off", "—"));
            Assert.Equal("Off", ConnectionRules.BluetoothValue(false, new[] { "Pad" }, "On", "Off", "—"));
            Assert.Equal("—", ConnectionRules.BluetoothValue(null, Array.Empty<string>(), "On", "Off", "—"));
        }

        private static BluetoothSeen Seen(string id, string name, string? address = null, bool classic = true, bool connected = false,
            bool canPair = true, BluetoothKind kind = BluetoothKind.Other) => new(id, name, address, classic, connected, canPair, kind);

        [Fact]
        public void PairedDevicesListConnectedFirstThenByNameEachOnce()
        {
            var devices = new[]
            {
                Seen("1", "Zeta buds"),
                Seen("2", "Alpha pad"),
                Seen("3", "Mouse", connected: true),
                Seen("2", "Alpha pad"),
                Seen("4", " ", connected: true),
            };
            Assert.Equal(new[] { "Mouse", "Alpha pad", "Zeta buds" }, ConnectionRules.PairedToList(devices).Select(d => d.Shown.Name));
        }

        [Fact]
        public void ADualModeDeviceIsListedOnceAsItsClassicHalf()
        {
            var devices = new[]
            {
                // The LE half first, connected; the classic half at the same address written another way.
                Seen("le", "Pad", "c8:3f:26:01:02:03", classic: false, connected: true, kind: BluetoothKind.Controller),
                Seen("bt", "Pad", "C83F26010203", classic: true, connected: false, kind: BluetoothKind.Controller),
                Seen("other", "Buds", "11:22:33:44:55:66"),
                // No address: never merged with anything.
                Seen("x", "Pad"),
            };
            var listed = ConnectionRules.PairedToList(devices);
            Assert.Equal(3, listed.Count);
            var pad = listed.Single(d => d.Shown.Id == "bt");
            Assert.True(pad.Connected); // connected through either half
            Assert.Equal(new[] { "le", "bt" }, pad.Ids); // both forgotten together
            Assert.Contains(listed, d => d.Shown.Id == "x");
        }

        [Fact]
        public void TheNamedHalfIsShownWhileTheClassicOneHasNoNameYet()
        {
            var listed = ConnectionRules.OnePerDevice(new[]
            {
                Seen("bt", "", "AA:BB:CC:DD:EE:FF", classic: true),
                Seen("le", "Buds", "AA:BB:CC:DD:EE:FF", classic: false),
            });
            Assert.Equal("le", Assert.Single(listed).Shown.Id);
        }

        [Fact]
        public void NearbyDevicesKeepTheOrderFoundAndWaitForTheirNames()
        {
            var order = new FoundOrder();
            foreach (var id in new[] { "c", "a", "b", "d" }) order.Seen(id);
            var devices = new[]
            {
                Seen("a", "Alpha"), Seen("b", ""), Seen("c", "Zeta"), Seen("d", "Paired one", canPair: false),
            };
            var listed = ConnectionRules.NearbyToList(order.Sort(devices, d => d.Id));
            // Found order, not by name: Zeta was found first. b has no name yet, d can't pair.
            Assert.Equal(new[] { "Zeta", "Alpha" }, listed.Select(d => d.Shown.Name));

            // A device that goes and comes back keeps its place; one never seen goes last.
            order.Seen("c");
            Assert.Equal(new[] { "c", "a", "b", "d", "new" },
                order.Sort(new[] { "new", "d", "b", "a", "c" }, id => id));
            order.Clear();
            order.Seen("b");
            Assert.Equal("b", order.Sort(new[] { "a", "b" }, id => id).First());
        }

        [Fact]
        public void AddressesAreComparedAsTwelveHexDigits()
        {
            Assert.Equal("C83F26010203", ConnectionRules.AddressKey("c8:3f:26:01:02:03"));
            Assert.Equal("C83F26010203", ConnectionRules.AddressKey("C8-3F-26-01-02-03"));
            Assert.Null(ConnectionRules.AddressKey(null));
            Assert.Null(ConnectionRules.AddressKey(""));
            Assert.Null(ConnectionRules.AddressKey("00:00:00:00:00:00"));
            Assert.Null(ConnectionRules.AddressKey("c8:3f:26"));
        }

        [Fact]
        public void TheClassOfDeviceSaysTheKind()
        {
            Assert.Equal(BluetoothKind.Computer, ConnectionRules.KindFromClass(1, 3));
            Assert.Equal(BluetoothKind.Phone, ConnectionRules.KindFromClass(2, 3));
            // Audio/video: headset, hands-free, headphones; loudspeaker, portable audio; gaming toy; a video display.
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromClass(4, 1));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromClass(4, 2));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromClass(4, 6));
            Assert.Equal(BluetoothKind.Speaker, ConnectionRules.KindFromClass(4, 5));
            Assert.Equal(BluetoothKind.Speaker, ConnectionRules.KindFromClass(4, 7));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromClass(4, 18));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromClass(4, 14));
            // Peripherals: gamepad and joystick (with or without the keyboard/pointing bits), pen, keyboard, mouse, combo.
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromClass(5, 0x02));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromClass(5, 0x01));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromClass(5, 0x22));
            Assert.Equal(BluetoothKind.Pen, ConnectionRules.KindFromClass(5, 0x07));
            Assert.Equal(BluetoothKind.Keyboard, ConnectionRules.KindFromClass(5, 0x10));
            Assert.Equal(BluetoothKind.Mouse, ConnectionRules.KindFromClass(5, 0x20));
            Assert.Equal(BluetoothKind.Keyboard, ConnectionRules.KindFromClass(5, 0x30));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromClass(5, 0x03)); // remote control
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromClass(8, 4));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromClass(31, 0)); // uncategorized
        }

        [Fact]
        public void TheAppearanceSaysAnLeDevicesKind()
        {
            // 0x03C4: human interface device, gamepad (an Xbox Wireless Controller over LE).
            var (category, subcategory) = ConnectionRules.SplitAppearance(0x03C4);
            Assert.Equal((0x00F, 4), (category, subcategory));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromAppearance(category, subcategory));
            Assert.Equal(BluetoothKind.Keyboard, ConnectionRules.KindFromAppearance(0x00F, 1));
            Assert.Equal(BluetoothKind.Mouse, ConnectionRules.KindFromAppearance(0x00F, 2));
            Assert.Equal(BluetoothKind.Pen, ConnectionRules.KindFromAppearance(0x00F, 7));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromAppearance(0x025, 1));
            Assert.Equal(BluetoothKind.Speaker, ConnectionRules.KindFromAppearance(0x021, 1));
            Assert.Equal(BluetoothKind.Phone, ConnectionRules.KindFromAppearance(0x001, 0));
            Assert.Equal(BluetoothKind.Computer, ConnectionRules.KindFromAppearance(0x002, 0));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromAppearance(0x003, 0)); // watch
        }

        [Fact]
        public void TheNameIsTheLastHint()
        {
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromName("Xbox Wireless Controller"));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindFromName("DualSense Wireless Controller"));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromName("Xbox Wireless Headset"));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromName("Galaxy Buds2 Pro"));
            Assert.Equal(BluetoothKind.Headphones, ConnectionRules.KindFromName("WH-1000XM5 Headphones"));
            Assert.Equal(BluetoothKind.Speaker, ConnectionRules.KindFromName("Living room speaker"));
            Assert.Equal(BluetoothKind.Keyboard, ConnectionRules.KindFromName("MX Keyboard"));
            Assert.Equal(BluetoothKind.Mouse, ConnectionRules.KindFromName("Arc Mouse"));
            Assert.Equal(BluetoothKind.Pen, ConnectionRules.KindFromName("Surface Pen"));
            Assert.Equal(BluetoothKind.Phone, ConnectionRules.KindFromName("Sam's iPhone"));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromName("Open Run")); // "pen" inside a word isn't a pen
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindFromName(null));

            // The class of device comes first, the appearance next, the name last.
            Assert.Equal(BluetoothKind.Keyboard, ConnectionRules.KindOf(5, 0x10, null, null, "Controller"));
            Assert.Equal(BluetoothKind.Controller, ConnectionRules.KindOf(31, 0, null, null, "Pro Controller"));
            Assert.Equal(BluetoothKind.Mouse, ConnectionRules.KindOf(null, null, 0x00F, 2, "Buds"));
            Assert.Equal(BluetoothKind.Other, ConnectionRules.KindOf(null, null, null, null, "Thing"));
        }

        [Fact]
        public void EachKindHasItsIcon()
        {
            Assert.Equal("\uE7FC", ConnectionRules.Glyph(BluetoothKind.Controller));
            Assert.Equal("\uE7F6", ConnectionRules.Glyph(BluetoothKind.Headphones));
            Assert.Equal("\uE702", ConnectionRules.Glyph(BluetoothKind.Other));
            Assert.Equal(Enum.GetValues<BluetoothKind>().Length,
                Enum.GetValues<BluetoothKind>().Select(ConnectionRules.Glyph).Distinct().Count());
        }

        [Fact]
        public void PairingWorkedWhenWindowsSaysPaired()
        {
            Assert.True(ConnectionRules.PairingSucceeded("Paired"));
            Assert.True(ConnectionRules.PairingSucceeded("AlreadyPaired"));
            Assert.False(ConnectionRules.PairingSucceeded("AuthenticationTimeout"));
            Assert.False(ConnectionRules.PairingSucceeded("Failed"));
        }

        [Fact]
        public void TheSearchingLineFollowsTheSearch()
        {
            Assert.Equal(SearchLine.Searching, ConnectionRules.SearchLineFor(searching: true, found: 0));
            Assert.Equal(SearchLine.Searching, ConnectionRules.SearchLineFor(searching: true, found: 3));
            Assert.Equal(SearchLine.Finished, ConnectionRules.SearchLineFor(searching: false, found: 2));
            Assert.Equal(SearchLine.NothingFound, ConnectionRules.SearchLineFor(searching: false, found: 0));
        }

        [Fact]
        public void RepairFindsTheForgottenDeviceByAddressThenName()
        {
            const string address = "c8:3f:26:01:02:03";
            // Same address, another name (Windows hasn't read it yet): found.
            Assert.Equal("a", ConnectionRules.FindForgotten(new[] { Seen("a", "", "C8:3F:26:01:02:03") }, address, "Pad")?.Id);
            // An address match wins over a name match found earlier.
            Assert.Equal("b", ConnectionRules.FindForgotten(new[] { Seen("n", "Pad", "11:22:33:44:55:66", classic: false), Seen("b", "Other", address) }, address, "Pad")?.Id);
            // A classic device at another address is another device, even by the same name.
            Assert.Null(ConnectionRules.FindForgotten(new[] { Seen("c", "Pad", "11:22:33:44:55:66", classic: true) }, address, "Pad"));
            // An LE device may come back at a new random address: its name finds it.
            Assert.Equal("d", ConnectionRules.FindForgotten(new[] { Seen("d", "pad ", "11:22:33:44:55:66", classic: false) }, address, "Pad")?.Id);
            // Without the forgotten address, the name is all there is.
            Assert.Equal("e", ConnectionRules.FindForgotten(new[] { Seen("e", "Pad", "11:22:33:44:55:66") }, null, "Pad")?.Id);
            // One that can't pair (not in pairing mode yet) isn't taken.
            Assert.Null(ConnectionRules.FindForgotten(new[] { Seen("f", "Pad", address, canPair: false) }, address, "Pad"));
            // Both halves of a dual-mode device: the classic one.
            Assert.Equal("bt", ConnectionRules.FindForgotten(new[] { Seen("le", "Pad", address, classic: false), Seen("bt", "Pad", address) }, address, "Pad")?.Id);
            Assert.Null(ConnectionRules.FindForgotten(Array.Empty<BluetoothSeen>(), address, "Pad"));
        }

        [Fact]
        public void RepairTriesAgainWhileTriesAndTimeAreLeft()
        {
            Assert.Equal(RepairStep.Done, ConnectionRules.AfterRepairTry(paired: true, tries: 3, elapsed: TimeSpan.FromSeconds(90)));
            Assert.Equal(RepairStep.TryAgain, ConnectionRules.AfterRepairTry(paired: false, tries: 1, elapsed: TimeSpan.FromSeconds(10)));
            Assert.Equal(RepairStep.GiveUp, ConnectionRules.AfterRepairTry(paired: false, tries: ConnectionRules.RepairAttempts, elapsed: TimeSpan.FromSeconds(10)));
            Assert.Equal(RepairStep.GiveUp, ConnectionRules.AfterRepairTry(paired: false, tries: 1, elapsed: ConnectionRules.RepairSearchTime));
        }
    }
}
