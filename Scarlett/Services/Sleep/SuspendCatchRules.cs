using System;

namespace Scarlett.Services.Sleep
{
    /// <summary>The decisions of <see cref="SuspendCatch"/>, kept free of Windows so they can be tested.</summary>
    internal static class SuspendCatchRules
    {
        /// <summary>
        /// Input this long after Windows' notice still belongs to going to sleep (the sleep key let go, the mouse moved after
        /// choosing Sleep in Start): Windows gives apps up to two seconds before it suspends.
        /// </summary>
        public static readonly TimeSpan StillGoingDown = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Whether a sleep Windows starts is caught here: Enhanced sleep is on, on a PC whose power button stays with Windows.
        /// Where Scarlett has the button (<paramref name="ownsButton"/>) the game sleeps as it is, as before: the controller
        /// would have to go off first, and there is no time for that. A sleep of Scarlett's own has suspended the games already.
        /// </summary>
        public static bool Catches(bool enabled, bool ownsButton, bool suspendsGames, bool ownSleep) =>
            enabled && !ownsButton && suspendsGames && !ownSleep;

        /// <summary>
        /// The input that brings the game back is any after this Stopwatch timestamp: once the PC is awake, or the press that
        /// woke it, but not what sent it to sleep.
        /// </summary>
        public static long InputCountsFrom(long noticeTicks, long resumedTicks, long ticksPerSecond) =>
            Math.Min(resumedTicks, noticeTicks + (long)(StillGoingDown.TotalSeconds * ticksPerSecond));

        /// <summary>
        /// Whether Windows' second notice after waking means that a person woke the PC. Only documented for S3; on Modern
        /// Standby the game waits for input.
        /// </summary>
        public static bool WokenByPerson(SleepWay way) => way == SleepWay.Suspend;
    }
}
