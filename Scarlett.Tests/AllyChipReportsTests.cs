using Scarlett.Models;
using Scarlett.Services.Devices;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Reports = Scarlett.Services.Devices.AllyChipReports;

namespace Scarlett.Tests
{
    /// <summary>
    /// The bytes written to an Ally's controller chip, against reports written out by hand from the protocol
    /// AllyController documents (the Linux hid-asus Ally driver's): 5A D1, the command, the pair or length, the values.
    /// A wrong byte here is a wrong button in every game, or controls that stay off.
    /// </summary>
    public sealed class AllyChipReportsTests
    {
        private static (GamepadInputId, int) Itself(GamepadInputId id) =>
            id is GamepadInputId.BackLeft or GamepadInputId.BackRight ? (GamepadInputId.Nothing, 0) : (id, 0);

        /// <summary>The reports for a map where every button is itself but the ones changed.</summary>
        private static Dictionary<byte, byte[]> Written(params (GamepadInputId Button, GamepadInputId Pad, int Key)[] changed) =>
            Reports.Wanted(id =>
            {
                foreach (var (button, pad, key) in changed) if (button == id) return (pad, key);
                return Itself(id);
            }).ToDictionary(w => w.Key, w => Reports.Mapping(w.Key, w.Value));

        /// <summary>A 64-byte report of zeroes but for these bytes.</summary>
        private static byte[] Bytes(params (int At, byte Value)[] set)
        {
            var report = new byte[64];
            foreach (var (at, value) in set) report[at] = value;
            return report;
        }

        private static byte[] PadPair(byte pair, byte first, byte second) =>
            Bytes((0, 0x5A), (1, 0xD1), (2, 0x02), (3, pair), (4, 0x2C), (5, 0x01), (6, first), (27, 0x01), (28, second));

        [Fact]
        public void EveryButtonAsItselfIsWrittenToItsOwnPair()
        {
            var written = Written();
            Assert.Equal(new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x08 }, written.Keys);
            Assert.Equal(PadPair(0x01, 0x09, 0x0A), written[0x01]); // D-pad up, down
            Assert.Equal(PadPair(0x02, 0x0B, 0x0C), written[0x02]); // D-pad left, right
            Assert.Equal(PadPair(0x03, 0x07, 0x08), written[0x03]); // stick clicks
            Assert.Equal(PadPair(0x04, 0x05, 0x06), written[0x04]); // LB, RB
            Assert.Equal(PadPair(0x05, 0x01, 0x02), written[0x05]); // A, B
            Assert.Equal(PadPair(0x06, 0x03, 0x04), written[0x06]); // X, Y
            // The back buttons send nothing until they are given something.
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x02), (3, 0x08), (4, 0x2C)), written[0x08]);
        }

        [Fact]
        public void TheLeftBackButtonIsTheFirstOfItsPair()
        {
            var written = Written((GamepadInputId.BackLeft, GamepadInputId.LT, 0), (GamepadInputId.BackRight, GamepadInputId.RT, 0));
            Assert.Equal(PadPair(0x08, 0x0D, 0x0E), written[0x08]);
        }

        [Fact]
        public void ASwappedButtonChangesItsOwnHalfOnly()
        {
            var written = Written((GamepadInputId.B, GamepadInputId.X, 0));
            Assert.Equal(PadPair(0x05, 0x01, 0x03), written[0x05]);
            Assert.Equal(PadPair(0x06, 0x03, 0x04), written[0x06]);
        }

        [Fact]
        public void AKeyGoesOneByteFurtherThanAControllerButton()
        {
            // Left back types Enter (0x5A), right back sends A.
            var written = Written((GamepadInputId.BackLeft, GamepadInputId.Nothing, 0x0D), (GamepadInputId.BackRight, GamepadInputId.A, 0));
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x02), (3, 0x08), (4, 0x2C), (5, 0x02), (7, 0x5A), (27, 0x01), (28, 0x01)), written[0x08]);

            written = Written((GamepadInputId.BackRight, GamepadInputId.Nothing, 0x0D));
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x02), (3, 0x08), (4, 0x2C), (27, 0x02), (29, 0x5A)), written[0x08]);
        }

        [Fact]
        public void AButtonSetToNothingOrToAKeyTheChipCantTypeSendsNothing()
        {
            var nothing = Bytes((0, 0x5A), (1, 0xD1), (2, 0x02), (3, 0x05), (4, 0x2C), (27, 0x01), (28, 0x02));
            Assert.Equal(nothing, Written((GamepadInputId.A, GamepadInputId.Nothing, 0))[0x05]);
            Assert.False(Reports.CanType(0xAD)); // volume mute
            Assert.Equal(nothing, Written((GamepadInputId.A, GamepadInputId.Nothing, 0xAD))[0x05]);
        }

        [Fact]
        public void AControllerButtonWinsOverAKeyOnTheSameButton() =>
            Assert.Equal(PadPair(0x05, 0x04, 0x02), Written((GamepadInputId.A, GamepadInputId.Y, 0x0D))[0x05]);

        [Theory]
        [InlineData(0x0D, 0x5A)] // Enter
        [InlineData(0x1B, 0x76)] // Escape
        [InlineData(0x20, 0x29)] // Space
        [InlineData(0x09, 0x0D)] // Tab
        [InlineData(0x08, 0x66)] // Backspace
        [InlineData(0xA0, 0x88)] // Left Shift
        [InlineData(0xA4, 0x8A)] // Left Alt
        [InlineData(0x70, 0x05)] // F1
        [InlineData(0x74, 0x03)] // F5
        [InlineData(0x7B, 0x07)] // F12
        [InlineData(0x7C, 0x08)] // F13, the left back button's stand-in key
        [InlineData(0x7D, 0x10)] // F14, the right one's
        [InlineData(0x26, 0x98)] // Up
        [InlineData(0x28, 0x99)] // Down
        [InlineData(0x25, 0x9A)] // Left
        [InlineData(0x27, 0x9B)] // Right
        [InlineData(0x30, 0x45)] // 0
        [InlineData(0x31, 0x16)] // 1
        [InlineData(0x39, 0x46)] // 9
        [InlineData(0x41, 0x1C)] // A
        [InlineData(0x45, 0x24)] // E
        [InlineData(0x4D, 0x3A)] // M
        [InlineData(0x4E, 0x31)] // N
        [InlineData(0x57, 0x1D)] // W
        [InlineData(0x5A, 0x1A)] // Z
        public void ABackButtonTypesTheKeyThatWasPicked(int key, int code)
        {
            Assert.True(Reports.CanType(key), $"the chip should type key 0x{key:X2} itself");
            Assert.Equal((byte)code, Written((GamepadInputId.BackLeft, GamepadInputId.Nothing, key))[0x08][7]);
        }

        [Fact]
        public void EveryLetterAndDigitIsTyped()
        {
            // A PS/2 keyboard's codes (scan code set 2), which the chip takes.
            const string expected = "A1C B32 C21 D23 E24 F2B G34 H33 I43 J3B K42 L4B M3A N31 O44 P4D Q15 R2D S1B T2C U3C V2A W1D X22 Y35 Z1A "
                + "045 116 21E 326 425 52E 636 73D 83E 946";
            string typed = string.Join(" ", expected.Split(' ')
                .Select(key => $"{key[0]}{Written((GamepadInputId.BackLeft, GamepadInputId.Nothing, key[0]))[0x08][7]:X2}"));
            Assert.Equal(expected, typed);
        }

        [Fact]
        public void TheTriggersAreTheOnlyButtonsTheChipCantChange()
        {
            Assert.DoesNotContain(GamepadInputId.LT, Reports.Remappable);
            Assert.DoesNotContain(GamepadInputId.RT, Reports.Remappable);
            Assert.Equal(14, Reports.Remappable.Count);
            Assert.Contains(GamepadInputId.BackLeft, Reports.Remappable);
            Assert.Contains(GamepadInputId.BackRight, Reports.Remappable);
        }

        [Fact]
        public void TheSwitchTurnsTheControlsOffWithTwoAndOnWithOne()
        {
            // The wrong way round, or anything else, and a handheld has no controls.
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x0B), (3, 0x01), (4, 0x02)), Reports.Switch(off: true));
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x0B), (3, 0x01), (4, 0x01)), Reports.Switch(off: false));
        }

        [Fact]
        public void TheGamepadModeIsModeOne() => // 2 is WASD, 3 the mouse
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x01), (3, 0x01), (4, 0x01)), Reports.GamepadMode());

        [Fact]
        public void EachTriggerGetsItsOwnActuationPointFromZero() =>
            Assert.Equal(Bytes((0, 0x5A), (1, 0xD1), (2, 0x05), (3, 0x04), (5, 35), (7, 80)), Reports.TriggerRanges(left: 35, right: 80));

        [Theory]
        [InlineData(0x0B05, 0x1ABE, true)]  // ROG Ally
        [InlineData(0x0B05, 0x1B4C, true)]  // Ally X and the Xbox Allys
        [InlineData(0x045E, 0x1B4C, false)] // the same number from another maker
        [InlineData(0x045E, 0x028E, false)] // a wired Xbox 360 controller
        [InlineData(0x0B05, 0x1A30, false)] // another ASUS device
        public void TheAllysOwnGamepadIsKnownByItsIds(int vendor, int product, bool own) =>
            Assert.Equal(own, Reports.IsBuiltInGamepad((ushort)vendor, (ushort)product));
    }
}
