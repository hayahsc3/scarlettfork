using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The bytes of what <see cref="AllyController"/> writes to an Ally's controller chip: which buttons the chip pairs,
    /// the codes of the controller buttons and keys it can send, and the 64-byte feature reports they go in (report id
    /// 0x5A, command page 0xD1, the command, the number of value bytes, the values). Kept apart from the HID code so the
    /// tests can check it; the protocol's sources are on <see cref="AllyController"/>. The stick dead zones and the
    /// vibration strength are in <see cref="ControllerFeel"/>.
    /// </summary>
    internal static class AllyChipReports
    {
        public const int ReportLength = 64;
        public const byte ReportId = 0x5A, CodePage = 0xD1;
        private const byte CmdSetMapping = 0x02, CmdControllerDisabled = 0x0B, CmdSetTriggerRange = 0x05;
        private const byte CmdSetMode = 0x01, ModeGamepad = 0x01;
        private const byte TypeNone = 0, TypePad = 1, TypeKeyboard = 2;

        /// <summary>Pairs as the chip groups them: (pair index, first button, second button). Left back = M2 (first).</summary>
        private static readonly (byte Pair, GamepadInputId First, GamepadInputId Second)[] Pairs =
        {
            (0x01, GamepadInputId.DPadUp, GamepadInputId.DPadDown),
            (0x02, GamepadInputId.DPadLeft, GamepadInputId.DPadRight),
            (0x03, GamepadInputId.LS, GamepadInputId.RS),
            (0x04, GamepadInputId.LB, GamepadInputId.RB),
            (0x05, GamepadInputId.A, GamepadInputId.B),
            (0x06, GamepadInputId.X, GamepadInputId.Y),
            (0x08, GamepadInputId.BackLeft, GamepadInputId.BackRight),
        };

        /// <summary>Controller outputs the chip can produce.</summary>
        private static readonly Dictionary<GamepadInputId, byte> PadCodes = new()
        {
            [GamepadInputId.A] = 0x01, [GamepadInputId.B] = 0x02, [GamepadInputId.X] = 0x03, [GamepadInputId.Y] = 0x04,
            [GamepadInputId.LB] = 0x05, [GamepadInputId.RB] = 0x06, [GamepadInputId.LS] = 0x07, [GamepadInputId.RS] = 0x08,
            [GamepadInputId.DPadUp] = 0x09, [GamepadInputId.DPadDown] = 0x0A, [GamepadInputId.DPadLeft] = 0x0B, [GamepadInputId.DPadRight] = 0x0C,
            [GamepadInputId.LT] = 0x0D, [GamepadInputId.RT] = 0x0E,
        };

        /// <summary>
        /// Buttons whose output can be changed. Not the triggers: Scarlett writes their pair only to keep them from the game
        /// for as long as a paddle is held (<see cref="AllyTriggerHold"/>).
        /// </summary>
        public static readonly HashSet<GamepadInputId> Remappable = Pairs.SelectMany(p => new[] { p.First, p.Second }).ToHashSet();

        /// <summary>Windows virtual-key code → the chip's keyboard code (PS/2 set 2 style), for back buttons that type a key.</summary>
        private static readonly Dictionary<int, byte> KeyCodes = BuildKeyCodes();

        public static bool CanType(int vk) => KeyCodes.ContainsKey(vk);

        /// <summary>The Ally's own gamepad by its USB ids: 1B4C on the Ally X and the Xbox Allys, 1ABE on the original ROG Ally.</summary>
        public static bool IsBuiltInGamepad(ushort vendorId, ushort productId) =>
            vendorId == 0x0B05 && productId is 0x1ABE or 0x1B4C;

        /// <summary>
        /// Every pair as the chip should have it, in the chip's order. <paramref name="outputFor"/>: what a button sends,
        /// a controller output (or Nothing), or else a key the chip types (0: none).
        /// </summary>
        public static List<KeyValuePair<byte, AllyChipWrites.PairMapping>> Wanted(Func<GamepadInputId, (GamepadInputId Pad, int Key)> outputFor)
        {
            var wanted = new List<KeyValuePair<byte, AllyChipWrites.PairMapping>>(Pairs.Length);
            foreach (var (pair, first, second) in Pairs)
            {
                var a = Encode(outputFor(first));
                var b = Encode(outputFor(second));
                wanted.Add(new(pair, new AllyChipWrites.PairMapping(a.Type, a.Code, b.Type, b.Code)));
            }
            return wanted;
        }

        /// <summary>The triggers' pair with each trigger as itself: LT and RT, their whole travel.</summary>
        internal static readonly AllyChipWrites.PairMapping TriggersThemselves = new(TypePad, 0x0D, TypePad, 0x0E);

        /// <summary>The triggers' pair with a trigger typing a key (0, or one the chip can't type: that trigger is itself).</summary>
        internal static AllyChipWrites.PairMapping Triggers(int leftKey, int rightKey)
        {
            var left = Encode((CanType(leftKey) ? GamepadInputId.Nothing : GamepadInputId.LT, leftKey));
            var right = Encode((CanType(rightKey) ? GamepadInputId.Nothing : GamepadInputId.RT, rightKey));
            return new(left.Type, left.Code, right.Type, right.Code);
        }

        /// <summary>Command 0x02: one button pair's mapping.</summary>
        public static byte[] Mapping(byte pair, AllyChipWrites.PairMapping want)
        {
            var buf = Report(CmdSetMapping, pair); // the pair stands where other commands have their length
            buf[4] = 0x2C;
            Entry(buf, 5, want.Type, want.Code);     // first remap (16: first macro, unused)
            Entry(buf, 27, want.Type2, want.Code2);  // second remap (38: second macro, unused)
            return buf;
        }

        /// <summary>Command 0x0B: the controller off (2) or on (1).</summary>
        public static byte[] Switch(bool off)
        {
            var buf = Report(CmdControllerDisabled, 1);
            buf[4] = off ? (byte)2 : (byte)1;
            return buf;
        }

        /// <summary>Command 0x01 with mode 1 (gamepad).</summary>
        public static byte[] GamepadMode()
        {
            var buf = Report(CmdSetMode, 1);
            buf[4] = ModeGamepad;
            return buf;
        }

        /// <summary>
        /// Command 0x05: a range per trigger in percent (where output starts, where it reaches 100%). The actuation point
        /// is the top of the range, with output starting at once.
        /// </summary>
        public static byte[] TriggerRanges(int left, int right)
        {
            var buf = Report(CmdSetTriggerRange, 4);
            buf[4] = 0; buf[5] = (byte)left; buf[6] = 0; buf[7] = (byte)right;
            return buf;
        }

        private static byte[] Report(byte cmd, byte length)
        {
            var buf = new byte[ReportLength];
            buf[0] = ReportId; buf[1] = CodePage; buf[2] = cmd; buf[3] = length;
            return buf;
        }

        private static (byte Type, byte Code) Encode((GamepadInputId Pad, int Key) o)
        {
            if (o.Pad != GamepadInputId.Nothing && PadCodes.TryGetValue(o.Pad, out var pad)) return (TypePad, pad);
            if (o.Key > 0 && KeyCodes.TryGetValue(o.Key, out var kb)) return (TypeKeyboard, kb);
            return (TypeNone, 0);
        }

        private static void Entry(byte[] buf, int offset, byte type, byte code)
        {
            buf[offset] = type;
            if (type == TypePad) buf[offset + 1] = code;
            else if (type == TypeKeyboard) buf[offset + 2] = code;
        }

        private static Dictionary<int, byte> BuildKeyCodes()
        {
            var d = new Dictionary<int, byte>
            {
                [0x1B] = 0x76, [0x70] = 0x05, [0x71] = 0x06, [0x72] = 0x04, [0x73] = 0x0C, [0x74] = 0x03, [0x75] = 0x0B,
                [0x76] = 0x80, [0x77] = 0x0A, [0x78] = 0x01, [0x79] = 0x09, [0x7A] = 0x78, [0x7B] = 0x07, [0x7C] = 0x08,
                [0x7D] = 0x10, [0x7E] = 0x18, [0xC0] = 0x0E, [0xBD] = 0x4E, [0xBB] = 0x55, [0x08] = 0x66, [0x09] = 0x0D,
                [0xDB] = 0x54, [0xDD] = 0x5B, [0xDC] = 0x5D, [0x14] = 0x58, [0xBA] = 0x4C, [0xDE] = 0x52, [0x0D] = 0x5A,
                [0xA0] = 0x88, [0x10] = 0x88, [0xA1] = 0x89, [0x5B] = 0x82, [0xA4] = 0x8A, [0x12] = 0x8A, [0xA5] = 0x8B,
                [0x20] = 0x29, [0x5D] = 0x84, [0xA3] = 0x8D, [0x2C] = 0xC3, [0x91] = 0x7E, [0x13] = 0x91, [0x2D] = 0xC2,
                [0x24] = 0x94, [0x21] = 0x96, [0x2E] = 0xC0, [0x23] = 0x95, [0x22] = 0x97,
                [0x26] = 0x98, [0x28] = 0x99, [0x25] = 0x9A, [0x27] = 0x9B, [0xBC] = 0x41, [0xBE] = 0x49, [0xBF] = 0x4A,
                [0x90] = 0x77, [0x6F] = 0x90, [0x6A] = 0x7C, [0x6D] = 0x7B, [0x6B] = 0x79, [0x6E] = 0x71,
                [0x60] = 0x70, [0x61] = 0x69, [0x62] = 0x72, [0x63] = 0x7A, [0x64] = 0x6B, [0x65] = 0x73, [0x66] = 0x74,
                [0x67] = 0x6C, [0x68] = 0x75, [0x69] = 0x7D,
            };
            byte[] digits = { 0x45, 0x16, 0x1E, 0x26, 0x25, 0x2E, 0x36, 0x3D, 0x3E, 0x46 };   // 0-9
            for (int i = 0; i < 10; i++) d[0x30 + i] = digits[i];
            byte[] letters =
            {
                0x1C, 0x32, 0x21, 0x23, 0x24, 0x2B, 0x34, 0x33, 0x43, 0x3B, 0x42, 0x4B, 0x3A,   // A-M
                0x31, 0x44, 0x4D, 0x15, 0x2D, 0x1B, 0x2C, 0x3C, 0x2A, 0x1D, 0x22, 0x35, 0x1A,   // N-Z
            };
            for (int i = 0; i < 26; i++) d[0x41 + i] = letters[i];
            return d;
        }
    }
}
