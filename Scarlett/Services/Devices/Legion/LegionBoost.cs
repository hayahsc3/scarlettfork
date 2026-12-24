using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

// Pure: no settings, no firmware, so the tests can check every rule (Scarlett.Tests/LegionBoostTests.cs).
namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Boost on a Legion Go. Lenovo's limits aren't kept in Scarlett: each device carries them in its firmware's capability
    /// table, which the helper reads ("caps"). A level at Lenovo's own watts runs in Lenovo's own mode (Quiet, Balanced or
    /// Performance), whose boosts and their times are then Lenovo's by nature; anything else runs in Custom mode with the
    /// three limits written.
    /// </summary>
    internal static class LegionBoost
    {
        /// <summary>
        /// Whether Lenovo's table says what its modes really do on this power source, so its numbers may be used to work limits
        /// out and be shown. On battery a Go 2 was seen to settle at the steady watts its table gives. Plugged in, reviewers saw
        /// a Go 2's Performance hold about 32 W where the table says 20 W steady, and nobody has read one for Scarlett yet:
        /// until then a limit written on the charger is level, and nothing is said about how high a level goes there. A power
        /// level runs in Lenovo's own mode all the same (<see cref="OwnMode"/>), which needs no number. A reading changes this
        /// line (and the watts the level shows, should it hold the slow limit).
        /// </summary>
        internal static bool TableStandsOn(PowerSource source) => source == PowerSource.Battery;

        /// <summary>Lenovo's limits to use on a power source: none where <see cref="TableStandsOn"/> says no.</summary>
        internal static BoostTable? Usable(BoostTable? read, PowerSource source) => TableStandsOn(source) ? read : null;

        /// <summary>
        /// Lenovo's limits from the helper's "caps" answer, or null when a value is missing (an older helper) or they make no
        /// sense: in every mode steady, slow and fast must rise, and no mode may be below the one before.
        /// </summary>
        internal static BoostTable? TableFrom(Dictionary<string, string> caps)
        {
            BoostLimits? Row(string steady, string slow, string fast)
            {
                int? Watts(string name) => LegionHelperProtocol.Number(caps, name) is uint w and > 0 and < 100 ? (int)w : null;
                return Watts(steady) is int s && Watts(slow) is int m && Watts(fast) is int f && s <= m && m <= f ? new(s, m, f) : null;
            }
            if (Row("quiet", "quietslow", "quietfast") is not { } quiet || Row("balanced", "balancedslow", "balancedfast") is not { } balanced
                || Row("performance", "performanceslow", "performancefast") is not { } performance || Row("splmax", "slowmax", "fastmax") is not { } most) return null;
            static bool Rises(BoostLimits a, BoostLimits b) => a.Steady < b.Steady && a.Slow <= b.Slow && a.Fast <= b.Fast;
            if (!Rises(quiet, balanced) || !Rises(balanced, performance)) return null;
            // A Go 2 at low battery narrows the most by hand to 25 / 25 / 30 W, below its own Performance mode. The modes stay
            // what they are then, and the helper fits what is written by hand to the firmware's range as it is now.
            var highest = new BoostLimits(Math.Max(most.Steady, performance.Steady), Math.Max(most.Slow, performance.Slow), Math.Max(most.Fast, performance.Fast));
            return new BoostTable(LimitBasis.Read, quiet, balanced, performance, highest);
        }

        /// <summary>
        /// Lenovo's own mode for a limit, or null for Custom mode: only a power level left as Lenovo has it (never the same
        /// watts set by hand, nor with Stop boosting or boost limits of the player's own: <see cref="BoostSettings.LevelAsMade"/>),
        /// and only with an automatic fan (a fan choice needs Custom mode). On battery its limits are the mode's exactly.
        /// Plugged in they are only the mode's steady watts, as the rest of the table isn't used there
        /// (<see cref="TableStandsOn"/>): the mode decides what the chip may use.
        /// </summary>
        /// <param name="read">Lenovo's table as read on <paramref name="source"/>, whether or not its numbers may be used there.</param>
        internal static uint? OwnMode(string? level, BoostLimits limits, BoostTable? read, PowerSource source, bool fanAutomatic)
        {
            int i = PowerLevelRules.IndexOf(level);
            if (read == null || !fanAutomatic || i < 0) return null;
            var mode = read.Modes[i];
            bool asMade = TableStandsOn(source) ? limits.Boosts && limits == mode : limits == BoostLimits.Level(mode.Steady);
            return asMade ? (uint)(LenovoFirmware.ModeQuiet + i) : null;
        }

        /// <summary>
        /// The request that writes a limit in Custom mode, fitted to the device's range as <paramref name="steady"/>:
        /// "limits 12 21 26", or "watts 12" where it doesn't boost.
        /// </summary>
        internal static string Request(int steady, BoostLimits limits, BoostLimits most)
        {
            var fitted = limits.Fitted(steady, most);
            return fitted.Boosts ? FormattableString.Invariant($"limits {fitted.Steady} {fitted.Slow} {fitted.Fast}") : FormattableString.Invariant($"watts {steady}");
        }
    }
}
