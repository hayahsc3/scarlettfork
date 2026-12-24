using System;
using System.Collections.Generic;

// Pure: no settings, no firmware, so the tests can check every rule (Scarlett.Tests/PowerBoostTests.cs).
namespace Scarlett.Services.Power
{
    /// <summary>
    /// The chip's three power limits (W). <see cref="Steady"/> is what it settles at (SPL), <see cref="Slow"/> what it may
    /// use for up to about two minutes (sPPT) and <see cref="Fast"/> for up to about ten seconds (fPPT). How long each lasts
    /// is the firmware's own; nothing here or in the makers' software sets it. Not to be confused with CPU boost
    /// (<see cref="CpuBoost"/>), a Windows setting for the processor's clock.
    /// </summary>
    internal readonly record struct BoostLimits(int Steady, int Slow, int Fast)
    {
        /// <summary>All three at the same watts: no boost.</summary>
        internal static BoostLimits Level(int watts) => new(watts, watts, watts);

        /// <summary>The chip may go above the steady watts for a while.</summary>
        internal bool Boosts => Slow > Steady || Fast > Steady;

        /// <summary>
        /// These limits for a device that runs at <paramref name="steady"/>, the steady watts fitted to its own range: a limit
        /// that didn't boost still doesn't, a boost is never past <paramref name="most"/>, never below the steady watts, and
        /// the slow limit never above the fast one.
        /// </summary>
        internal BoostLimits Fitted(int steady, BoostLimits most)
        {
            int fast = Fast > Steady ? Math.Max(steady, Math.Min(Fast, most.Fast)) : steady;
            int slow = Slow > Steady ? Math.Clamp(Math.Min(Slow, most.Slow), steady, fast) : steady;
            return new(steady, slow, fast);
        }

        /// <summary>"13/19/23", for the log.</summary>
        public override string ToString() => $"{Steady}/{Slow}/{Fast}";
    }

    /// <summary>Where a maker's limits come from, which decides what Scarlett may say about them.</summary>
    internal enum LimitBasis
    {
        /// <summary>Read on a device by Scarlett or its maintainer.</summary>
        Read,
        /// <summary>Published by someone who read them on a device; not checked by Scarlett.</summary>
        Published,
    }

    /// <summary>
    /// A maker's own limits on one device and power source: its three modes, lowest first, and the most its software
    /// allows by hand. <see cref="Bottom"/> is the lowest its manual sliders go, where that is known.
    /// </summary>
    internal sealed record BoostTable(LimitBasis Basis, BoostLimits Silent, BoostLimits Performance, BoostLimits Turbo, BoostLimits Highest, BoostLimits? Bottom = null)
    {
        /// <summary>The three modes in the power levels' order (Silent, Performance, Turbo).</summary>
        internal BoostLimits[] Modes => new[] { Silent, Performance, Turbo };
    }

    /// <summary>
    /// The one place the slow and fast limits are worked out from the watts chosen. Without a table every limit comes out
    /// level, exactly as before there was any boost.
    /// </summary>
    internal static class PowerBoost
    {
        /// <summary>
        /// The three limits for <paramref name="watts"/>. At the watts of one of the maker's modes they are that mode's own.
        /// Between two modes each limit lies in between, in proportion; neither maker has a rule for such watts (their three
        /// sliders are set separately), so this one is Scarlett's. Above the highest mode they go towards the most the
        /// maker's software allows and stay there; below the lowest towards the bottom of its sliders, or in proportion.
        /// The result never boosts past <see cref="BoostTable.Highest"/>, and the steady limit is always the watts asked for.
        /// </summary>
        /// <param name="table">The maker's limits here, or null where they aren't known: then no boost.</param>
        /// <param name="own">The player's own limits per level (Silent, Performance, Turbo), null for the maker's.</param>
        /// <param name="stopped">Stop boosting is on, or whoever chose these watts must not boost.</param>
        internal static BoostLimits For(int watts, BoostTable? table, IReadOnlyList<BoostLimits?>? own = null, bool stopped = false)
        {
            if (stopped || table == null || watts <= 0) return BoostLimits.Level(watts);
            var points = Points(table, own);
            return Between(watts, points).Fitted(watts, table.Highest);
        }

        /// <summary>Every set of limits known here, by its steady watts: the modes', the most and the least, and the player's own in place of a mode's.</summary>
        private static SortedList<int, BoostLimits> Points(BoostTable table, IReadOnlyList<BoostLimits?>? own)
        {
            var points = new SortedList<int, BoostLimits>();
            var modes = table.Modes;
            for (int i = 0; i < modes.Length; i++)
                if (own == null || i >= own.Count || own[i] == null) points[modes[i].Steady] = modes[i];
            // After the maker's: at the same watts the player's own count.
            for (int i = 0; own != null && i < modes.Length && i < own.Count; i++)
                if (own[i] is { } mine) points[mine.Steady] = mine;
            if (table.Highest.Steady > points.Keys[^1]) points[table.Highest.Steady] = table.Highest;
            if (table.Bottom is { } bottom && bottom.Steady < points.Keys[0])
            {
                // Some sliders start above what the lowest mode uses: fewer watts never boost higher.
                var lowest = points.Values[0];
                points[bottom.Steady] = new(bottom.Steady, Math.Min(bottom.Slow, lowest.Slow), Math.Min(bottom.Fast, lowest.Fast));
            }
            return points;
        }

        private static BoostLimits Between(int watts, SortedList<int, BoostLimits> points)
        {
            var lowest = points.Values[0];
            if (watts < lowest.Steady) return new(watts, Share(0, lowest.Slow, watts, lowest.Steady), Share(0, lowest.Fast, watts, lowest.Steady));
            for (int i = 1; i < points.Count; i++)
            {
                var (below, above) = (points.Values[i - 1], points.Values[i]);
                if (watts > above.Steady) continue;
                int step = watts - below.Steady, span = above.Steady - below.Steady;
                return new(watts, Share(below.Slow, above.Slow, step, span), Share(below.Fast, above.Fast, step, span));
            }
            return points.Values[^1] with { Steady = watts };
        }

        /// <summary>The value <paramref name="step"/> of <paramref name="span"/> steps from one to the other, to the nearest watt (a half goes up).</summary>
        private static int Share(int from, int to, int step, int span) => (int)Math.Floor(from + (to - from) * (decimal)step / span + 0.5m);
    }
}
