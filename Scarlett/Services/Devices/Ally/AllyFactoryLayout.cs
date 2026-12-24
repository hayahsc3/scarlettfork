using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The button mapping an Ally's controller chip comes with, as the mapping reports that write it (AllyController
    /// sends them once when the buttons go back to Armoury Crate, <see cref="Power.ControlSoftware.MakerHasButtons"/>).
    /// <para>
    /// Why it is needed: no command is known that reads a mapping or has the chip put its own back, and nothing published
    /// says when Armoury Crate writes its mapping again. Without this the chip would keep Scarlett's: a back paddle typing
    /// F13 with nobody listening, and no "back paddle + button" shortcuts, which Scarlett's own writes blank.
    /// </para>
    /// <para>
    /// A report holds one pair of buttons: a header, then for each button an 11-byte entry for the button by itself and
    /// one for the button with a back paddle held. An entry is its type, a code in the place that goes with the type, and
    /// for a key combination its length and keys. The defaults are the ones other software for these devices restores
    /// (the Linux kernel's Ally driver and Handheld Daemon agree on them); unverified by Scarlett on a device, and the
    /// Xbox Allys may come with other paddle shortcuts.
    /// </para>
    /// Only the pairs Scarlett writes are here: View and Menu are never touched, and the triggers are
    /// put back by themselves if they were held (<see cref="AllyTriggerHold"/>). Pure: the tests check it.
    /// </summary>
    internal static class AllyFactoryLayout
    {
        public const int ReportLength = 64;
        /// <summary>Where the four entries start: the first button, it with a paddle, the second button, it with a paddle.</summary>
        internal const int First = 5, FirstWithPaddle = 16, Second = 27, SecondWithPaddle = 38;

        private const byte Pad = 1, Key = 2, Combination = 4, Media = 5;
        // Keyboard codes as the chip takes them (PS/2 set 2 style, as AllyChipReports.BuildKeyCodes).
        private const byte Win = 0x82, Shift = 0x88, Ctrl = 0x8C, Esc = 0x76, Tab = 0x0D, D = 0x23, N = 0x31, P = 0x4D;
        /// <summary>The back paddles' own codes, by which Armoury Crate and the chip know them.</summary>
        private const byte LeftPaddle = 0x8E, RightPaddle = 0x8F;
        private const byte Screenshot = 0x16, TouchKeyboard = 0x19, Record = 0x1E;

        private static readonly byte[] None = System.Array.Empty<byte>();

        /// <summary>One report per pair, in the chip's order.</summary>
        public static IReadOnlyList<byte[]> Reports() => new[]
        {
            Pair(0x01, Button(0x09), Function(TouchKeyboard), Button(0x0A), Keys(Ctrl, Shift, Esc)),   // D-pad up, down
            Pair(0x02, Button(0x0B), Keys(Win, D), Button(0x0C), Keys(Win, Tab)),                      // D-pad left, right
            Pair(0x03, Button(0x07), None, Button(0x08), None),                                        // stick clicks
            Pair(0x04, Button(0x05), None, Button(0x06), None),                                        // bumpers
            Pair(0x05, Button(0x01), Function(Screenshot), Button(0x02), Keys(Win, N)),                // A, B
            Pair(0x06, Button(0x03), Keys(Win, P), Button(0x04), Function(Record)),                    // X, Y
            Pair(0x08, OneKey(LeftPaddle), OneKey(LeftPaddle), OneKey(RightPaddle), OneKey(RightPaddle)), // back paddles
        };

        private static byte[] Button(byte code) => new byte[] { Pad, code };
        private static byte[] OneKey(byte code) => new byte[] { Key, 0, code };
        private static byte[] Function(byte code) => new byte[] { Media, 0, 0, code };

        private static byte[] Keys(params byte[] keys)
        {
            var entry = new byte[6 + keys.Length];
            entry[0] = Combination;
            entry[5] = (byte)keys.Length;
            keys.CopyTo(entry, 6);
            return entry;
        }

        private static byte[] Pair(byte pair, byte[] first, byte[] firstWithPaddle, byte[] second, byte[] secondWithPaddle)
        {
            var report = new byte[ReportLength];
            report[0] = 0x5A; report[1] = 0xD1; report[2] = 0x02; report[3] = pair; report[4] = 0x2C;
            first.CopyTo(report, First);
            firstWithPaddle.CopyTo(report, FirstWithPaddle);
            second.CopyTo(report, Second);
            secondWithPaddle.CopyTo(report, SecondWithPaddle);
            return report;
        }
    }
}
