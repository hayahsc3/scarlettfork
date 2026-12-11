using System;

namespace Scarlett.Services
{
    /// <summary>
    /// A HID hat switch — a D-pad reported as one value (Generic Desktop usage 0x39): 0 points up and the eighths
    /// go clockwise from there. A value outside the range the pad declares is the centered (null) position.
    /// BackgroundGamepad reads it for Xbox-compatible pads and DualSenseInput for PlayStation ones.
    /// </summary>
    internal static class HatSwitch
    {
        /// <summary>The eighths, clockwise from up. A diagonal covers the two sides beside it.</summary>
        internal const int Up = 0, Right = 2, Down = 4, Left = 6;

        /// <summary>The eighth the hat points to (0 = up, clockwise), or null when it is centered.</summary>
        internal static int? Direction(int hat, int min, int max) =>
            hat >= min && hat <= max ? (hat - min) * 8 / (max - min + 1) : null;

        /// <summary>
        /// Whether the direction <paramref name="direction"/> points to covers <paramref name="eighth"/>: straight
        /// on, or one step off, so a diagonal counts for both of the sides it sits between.
        /// </summary>
        internal static bool Covers(int direction, int eighth)
        {
            int off = Math.Abs(direction - eighth) % 8;
            return off <= 1 || off >= 7;
        }
    }
}