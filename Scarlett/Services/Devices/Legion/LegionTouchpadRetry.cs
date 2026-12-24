using System;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// How long to wait before a touchpad setting the controller didn't take is sent again. On a Legion Go 2 the controller
    /// came back 4 seconds after the wake, and 26 ms after its first report it refused to switch the touchpad on; with one
    /// try it stayed off for good. No WinUI here.
    /// </summary>
    internal static class LegionTouchpadRetry
    {
        private static readonly int[] Seconds = { 1, 2, 3, 5, 10, 20, 40 };

        /// <summary>The wait after this many tries, or null when it has been tried enough: the controller's next return tries anew.</summary>
        public static TimeSpan? After(int tries) =>
            tries >= 1 && tries <= Seconds.Length ? TimeSpan.FromSeconds(Seconds[tries - 1]) : null;
    }
}
