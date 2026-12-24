using System;
using System.Collections.Generic;

namespace Scarlett.Services.Library
{
    /// <summary>The sums behind the play times (<see cref="PlayStats"/>), without files or services, so they can be tested.</summary>
    internal static class PlaytimeRules
    {
        /// <summary>
        /// What one look at a running game adds. Sleep or a long stall counts as one look and a half at most, and a clock
        /// that was set back as nothing: it must not take time away.
        /// </summary>
        public static TimeSpan Elapsed(TimeSpan sinceLast, TimeSpan tick) =>
            TimeSpan.FromTicks(Math.Clamp(sinceLast.Ticks, 0, tick.Ticks * 3 / 2));

        /// <summary>Puts back the last known totals of a launcher that couldn't be read (its keys start with <paramref name="launcher"/>).</summary>
        public static void Keep(Dictionary<string, long> fresh, IEnumerable<KeyValuePair<string, long>> known, string launcher)
        {
            foreach (var (key, seconds) in known)
                if (key.StartsWith(launcher, StringComparison.Ordinal)) fresh.TryAdd(key, seconds);
        }
    }
}
