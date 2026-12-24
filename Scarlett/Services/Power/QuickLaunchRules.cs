using System;

namespace Scarlett.Services.Power
{
    /// <summary>What <see cref="QuickLaunchRules.Ends"/> judges, as it is now.</summary>
    /// <param name="Seconds">Since Play.</param>
    /// <param name="Control">Scarlett controls the power limits.</param>
    /// <param name="Override">Download mode holds the limit.</param>
    /// <param name="Way">The way of control the game being started has (its preset's, or the normal one).</param>
    /// <param name="Charge">The battery's charge (%), or null when it can't be read.</param>
    internal readonly record struct QuickLaunchFacts(double Seconds, bool Control, bool Override, PowerWay Way, PowerSource Source, int? Charge);

    /// <summary>
    /// Quick launch: while a game starts, the device runs at its Turbo level with CPU boost on. When that is, and how high,
    /// with no Windows calls so it can be tested; <see cref="QuickLaunch"/> asks.
    /// </summary>
    internal static class QuickLaunchRules
    {
        /// <summary>For a player who hasn't chosen. Off until a launch was timed with and without it on a device.</summary>
        internal const bool OnByDefault = false;
        /// <summary>A launch that takes longer waits for something else than the processor: a server, a sign-in, a click.</summary>
        internal const double MostSeconds = 120;
        /// <summary>Below this charge, on battery, the device's own limits get narrower (a Legion Go 2's), and what is left matters more.</summary>
        internal const int LowestCharge = 20;

        /// <summary>Why it stops now (for the log), or null: it goes on. It doesn't come back in the same launch.</summary>
        internal static string? Ends(QuickLaunchFacts now) =>
            !now.Control ? "Scarlett doesn't control performance"
            : now.Override ? "download mode holds the limit"
            : now.Seconds >= MostSeconds ? $"{MostSeconds:0} s are over"
            : now.Way == PowerWay.BatteryLife ? "the profile is on Battery life"
            : now.Source == PowerSource.Battery && now.Charge < LowestCharge ? $"the battery is below {LowestCharge} %"
            : null;

        /// <summary>
        /// The limit for the launch: the Turbo level's watts, inside the device's range. Null when that wouldn't raise
        /// <paramref name="target"/> (never lower than what would apply anyway), or when no limit is set (0: Windows decides).
        /// </summary>
        internal static int? Raised(int target, int turbo, int max)
        {
            int watts = Math.Min(turbo, max);
            return target > 0 && watts > target ? watts : null;
        }

        /// <summary>
        /// The chip's three limits with the raise: for each the higher one, as a player can set Turbo's boosts below those of
        /// the level it is raised from.
        /// </summary>
        internal static BoostLimits Higher(BoostLimits own, BoostLimits raised) =>
            new(Math.Max(own.Steady, raised.Steady), Math.Max(own.Slow, raised.Slow), Math.Max(own.Fast, raised.Fast));
    }
}
