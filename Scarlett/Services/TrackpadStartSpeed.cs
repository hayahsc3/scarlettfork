using System;

namespace Scarlett.Services
{
    /// <summary>
    /// How many steps Scarlett sends for one of Windows' own, so that the pointer goes about as far with either: Windows
    /// moves the pointer by the touchpad's speed for its own movement, and by the mouse's for what a program sends. Only for
    /// the speeds this was measured at; at any other nothing is sent. No Windows calls.
    /// </summary>
    internal static class TrackpadStartSpeed
    {
        // Pointer precision makes more of a faster movement: the pointer goes about 1.56 times as far, as a power, for more
        // steps in the same time. 1 / 1.56 undoes that.
        private const double Power = 0.64;
        private const int Slowest = 5, Fastest = 20;
        // Below this the pointer went more than a third too far.
        private const double Least = 0.5;

        /// <summary>
        /// Measured in a virtual machine for touchpad speeds 3 to 20 and mouse speeds 5 to 20, for strokes of three lengths of
        /// time: within what is let through here, the pointer went 85 to 135 % as far as with Windows' own movement.
        /// </summary>
        /// <param name="touchpad">Settings → Touchpad → Cursor speed (1 to 20).</param>
        /// <param name="mouse">Settings → Mouse → Mouse pointer speed (1 to 20).</param>
        /// <param name="enhanced">Enhance pointer precision is on. Without it no one factor fits: only Windows' own movement speeds up.</param>
        /// <returns>Null: nothing is sent.</returns>
        internal static double? Factor(int touchpad, int mouse, bool enhanced)
        {
            if (!enhanced || touchpad is < Slowest or > Fastest || mouse is < Slowest or > Fastest) return null;
            double factor = Math.Pow((double)touchpad / mouse, Power);
            return factor < Least ? null : factor;
        }
    }
}
