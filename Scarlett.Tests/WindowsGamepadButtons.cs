using System;

namespace Windows.Gaming.Input
{
    /// <summary>
    /// Windows.Gaming.Input's own enum, with its documented values: this project isn't built for Windows, and the files it
    /// links use the real one in the app.
    /// </summary>
    [Flags]
    internal enum GamepadButtons : uint
    {
        None = 0, Menu = 0x1, View = 0x2, A = 0x4, B = 0x8, X = 0x10, Y = 0x20,
        DPadUp = 0x40, DPadDown = 0x80, DPadLeft = 0x100, DPadRight = 0x200,
        LeftShoulder = 0x400, RightShoulder = 0x800, LeftThumbstick = 0x1000, RightThumbstick = 0x2000,
    }
}
