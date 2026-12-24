using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Which button a controller's report means: the numbers of its HID buttons, which Xbox-compatible pads and
    /// PlayStation pads give in different orders (<see cref="BackgroundGamepad"/>, <see cref="DualSenseInput"/>), and
    /// XInput's bits. All as Windows.Gaming.Input's buttons, which the rest of Scarlett reads. Apart from the readers, which
    /// need Windows, so the tests can check it.
    /// </summary>
    internal static class PadButtonNumbers
    {
        /// <summary>An XInput-compatible pad's button (the ones Scarlett reads; none for the others).</summary>
        internal static GamepadButtons Xbox(ushort number) => number switch
        {
            1 => GamepadButtons.A,
            2 => GamepadButtons.B,
            3 => GamepadButtons.X,
            4 => GamepadButtons.Y,
            5 => GamepadButtons.LeftShoulder,
            6 => GamepadButtons.RightShoulder,
            7 => GamepadButtons.View,
            8 => GamepadButtons.Menu,
            9 => GamepadButtons.LeftThumbstick,
            10 => GamepadButtons.RightThumbstick,
            _ => GamepadButtons.None,
        };

        /// <summary>The PS button, which has no Xbox button opposite.</summary>
        internal const ushort PlayStationGuide = 13;

        /// <summary>
        /// A PlayStation pad's own button numbers, as the Xbox buttons they sit opposite (the way every wrapper on Windows
        /// reads them): Cross is A, Circle is B, Square is X, Triangle is Y.
        /// </summary>
        internal static GamepadButtons PlayStation(ushort number) => number switch
        {
            1 => GamepadButtons.X,                // Square
            2 => GamepadButtons.A,                // Cross
            3 => GamepadButtons.B,                // Circle
            4 => GamepadButtons.Y,                // Triangle
            5 => GamepadButtons.LeftShoulder,     // L1
            6 => GamepadButtons.RightShoulder,    // R1
            // L2 and R2 pulled all the way (usages 7 / 8) have no Xbox button opposite: GamepadButtons
            // carries no trigger bits. They arrive as the analog trigger readings (1.0 pulled),
            // and DualSenseInput.AnyButtonDown counts those.
            9 => GamepadButtons.View,             // Create
            10 => GamepadButtons.Menu,            // Options
            11 => GamepadButtons.LeftThumbstick,  // L3
            12 => GamepadButtons.RightThumbstick, // R3
            // The touch pad's click and the mute button have no Xbox opposite Scarlett uses.
            _ => GamepadButtons.None,
        };

        /// <summary>XInput's bits as buttons, for the menus: the stick clicks, which no menu uses, are left out.</summary>
        internal static GamepadButtons FromXInput(ushort bits) =>
            (GamepadButtons)(((bits & 0x000F) << 6) | ((bits & 0x0030) >> 4) | ((bits & 0x0300) << 2) | ((bits & 0xF000) >> 10));

        /// <summary>Buttons as XInput's bits (the ones GameControllerMapping.Buttons uses).</summary>
        internal static ushort ToXInput(GamepadButtons b)
        {
            ushort bits = 0;
            if ((b & GamepadButtons.DPadUp) != 0) bits |= 0x0001;
            if ((b & GamepadButtons.DPadDown) != 0) bits |= 0x0002;
            if ((b & GamepadButtons.DPadLeft) != 0) bits |= 0x0004;
            if ((b & GamepadButtons.DPadRight) != 0) bits |= 0x0008;
            if ((b & GamepadButtons.Menu) != 0) bits |= 0x0010;
            if ((b & GamepadButtons.View) != 0) bits |= 0x0020;
            if ((b & GamepadButtons.LeftThumbstick) != 0) bits |= 0x0040;
            if ((b & GamepadButtons.RightThumbstick) != 0) bits |= 0x0080;
            if ((b & GamepadButtons.LeftShoulder) != 0) bits |= 0x0100;
            if ((b & GamepadButtons.RightShoulder) != 0) bits |= 0x0200;
            if ((b & GamepadButtons.A) != 0) bits |= 0x1000;
            if ((b & GamepadButtons.B) != 0) bits |= 0x2000;
            if ((b & GamepadButtons.X) != 0) bits |= 0x4000;
            if ((b & GamepadButtons.Y) != 0) bits |= 0x8000;
            return bits;
        }
    }
}
