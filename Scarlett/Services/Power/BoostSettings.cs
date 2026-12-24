using System;
using System.Collections.Generic;

// Pure: the settings are handed in, so the tests can check every rule (Scarlett.Tests/BoostSettingsTests.cs).
namespace Scarlett.Services.Power
{
    /// <summary>
    /// The slow and fast limits a player set for a power level on one power source (ScarlettSettingsData.BoostLimits:
    /// "silent|battery" → slow, fast). Only what differs from the maker's is kept, so a level put back follows it again. The
    /// steady limit is the level's own watts, set with the power levels.
    /// </summary>
    internal static class BoostSettings
    {
        /// <summary>The power levels, lowest first (Devices.PowerLevelRules.Levels).</summary>
        internal static readonly string[] Levels = { "silent", "perf", "turbo" };

        internal static string Key(string level, PowerSource source) => level + "|" + (source == PowerSource.Plugged ? "plugged" : "battery");

        /// <summary>
        /// The player's limits on a power source, for <see cref="PowerBoost.For"/>: per level (<paramref name="watts"/>: what
        /// each stands for there), null where the maker's apply. An entry that can't be one is left out.
        /// </summary>
        internal static BoostLimits?[] Own(IReadOnlyDictionary<string, List<int>>? saved, IReadOnlyList<int> watts, PowerSource source, string? except = null)
        {
            var own = new BoostLimits?[Levels.Length];
            for (int i = 0; saved != null && i < Levels.Length && i < watts.Count; i++)
                if (Levels[i] != except && watts[i] > 0 && saved.TryGetValue(Key(Levels[i], source), out var limits) && limits is { Count: 2 })
                    own[i] = new BoostLimits(watts[i], limits[0], limits[1]);
            return own;
        }

        /// <summary>
        /// The power level a limit stands for, for a device that can run one in its maker's own mode: null, a limit like any
        /// other, with Stop boosting or with limits of the player's own for it on this power source. Those can't always be
        /// told from the three limits: where the maker's numbers aren't used, every limit is level.
        /// </summary>
        internal static string? LevelAsMade(string? level, IReadOnlyDictionary<string, List<int>>? saved, PowerSource source, bool stopped) =>
            level == null || stopped || saved?.ContainsKey(Key(level, source)) == true ? null : level;

        /// <summary>A level's limits now, the player's or the maker's.</summary>
        internal static BoostLimits Of(string level, IReadOnlyDictionary<string, List<int>>? saved, IReadOnlyList<int> watts, PowerSource source, BoostTable table) =>
            PowerBoost.For(watts[Array.IndexOf(Levels, level)], table, Own(saved, watts, source));

        /// <summary>A level's limits without anything set for it: the maker's, or between them for other watts.</summary>
        internal static BoostLimits Makers(string level, IReadOnlyDictionary<string, List<int>>? saved, IReadOnlyList<int> watts, PowerSource source, BoostTable table) =>
            PowerBoost.For(watts[Array.IndexOf(Levels, level)], table, Own(saved, watts, source, except: level));

        /// <summary>
        /// One limit a watt up or down: the slow one from the steady watts up to the fast one, the fast one from the slow one
        /// up, both at most the maker's most.
        /// </summary>
        internal static BoostLimits Step(BoostLimits now, bool fast, int dir, BoostLimits most) => fast
            ? now with { Fast = Math.Clamp(now.Fast + dir, now.Slow, Math.Max(now.Slow, most.Fast)) }
            : now with { Slow = Math.Clamp(now.Slow + dir, now.Steady, Math.Max(now.Steady, Math.Min(now.Fast, most.Slow))) };

        /// <summary>The settings with a level's limits set, or no longer kept when they are the <paramref name="makers"/>. A new dictionary.</summary>
        internal static Dictionary<string, List<int>> With(IReadOnlyDictionary<string, List<int>>? saved, string level, PowerSource source, BoostLimits limits, BoostLimits makers)
        {
            var next = saved == null ? new Dictionary<string, List<int>>() : new Dictionary<string, List<int>>(saved);
            if (limits == makers) next.Remove(Key(level, source));
            else next[Key(level, source)] = new List<int> { limits.Slow, limits.Fast };
            return next;
        }
    }
}
