using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>The settings a game preset holds beside its power and frame rate limits, as a change names them (GamePresets.Keep).</summary>
    [Flags]
    internal enum PresetPart
    {
        None = 0,
        /// <summary>Width and height, together.</summary>
        Resolution = 1,
        RefreshRate = 2,
        Rsr = 4,
        RsrSharpness = 8,
        Fsr4 = 16,
        FrameGen = 32,
        CpuBoost = 64,
        FanMode = 128,
    }

    /// <summary>
    /// Game preset's rules, with no hardware or settings file behind them (GamePresets does the reading, writing and
    /// saving): what a preset starts as, which one is in force, what applies for a game, what has to be written to move
    /// from one set of settings to another, how a change made while a preset is in force is kept, and how the power
    /// profiles of earlier versions become presets. Linked into the tests.
    /// </summary>
    internal static class GamePresetRules
    {
        /// <summary>
        /// The preset a game gets the first time Game preset is turned on for it: a copy of the settings in use now (the
        /// normal power limits for both power sources and the normal frame rate limit too), so nothing changes as it comes on.
        /// </summary>
        public static GamePreset StartFrom(PresetValues current, int wattsBattery, int wattsPlugged, int? frameLimit) => new()
        {
            On = true,
            WattsBattery = wattsBattery,
            WattsPlugged = wattsPlugged,
            FrameLimit = frameLimit,
            Values = current.Copy(),
        };

        /// <summary>
        /// The game's preset with Game preset turned on: the one saved before, as it was, or when there is none yet a new
        /// one from <paramref name="start"/> (<see cref="StartFrom"/>). The second value says whether it is new.
        /// </summary>
        public static (GamePreset Preset, bool New) TurnOn(GamePreset? saved, Func<GamePreset> start)
        {
            if (saved == null) return (start(), true);
            saved.On = true;
            return (saved, false);
        }

        /// <summary>The game's own power limit for a power source (W, 0 = Windows decides), or -1: its preset is off or missing, or it follows the normal limit there.</summary>
        public static int Watts(GamePreset? preset, bool plugged) =>
            preset is { On: true } p ? Math.Max(-1, plugged ? p.WattsPlugged : p.WattsBattery) : -1;

        /// <summary>The game's own frame rate limit (FPS, 0 = off), or null: its preset is off or missing, or it follows the normal limit.</summary>
        public static int? FrameLimit(GamePreset? preset) => preset is { On: true } p ? p.FrameLimit : null;

        /// <summary>
        /// Whose preset should be in force: the running game's (<paramref name="gameKey"/>, null when none runs) when its
        /// preset is on and Scarlett controls performance here (<paramref name="control"/>), as the power limits need;
        /// otherwise none (null), and the normal settings apply.
        /// </summary>
        public static string? Wanted(bool control, string? gameKey, GamePreset? preset) =>
            control && !string.IsNullOrEmpty(gameKey) && preset is { On: true } ? gameKey : null;

        /// <summary>
        /// The normal settings, as a change of preset needs them: those kept when a preset went into force
        /// (<paramref name="kept"/>, while <paramref name="applied"/> names its game), because the device has the
        /// preset's then; otherwise what the device has now.
        /// </summary>
        public static PresetValues Normal(string? applied, PresetValues? kept, PresetValues live) =>
            applied != null && kept != null ? kept : live;

        /// <summary>The settings to put in force: the preset's where it holds a value, the normal ones elsewhere (all of them with no preset).</summary>
        public static PresetValues Target(PresetValues? preset, PresetValues normal) => preset == null ? normal.Copy() : new PresetValues
        {
            Width = preset.Width != null && preset.Height != null ? preset.Width : normal.Width,
            Height = preset.Width != null && preset.Height != null ? preset.Height : normal.Height,
            RefreshRate = preset.RefreshRate ?? normal.RefreshRate,
            Rsr = preset.Rsr ?? normal.Rsr,
            RsrSharpness = preset.RsrSharpness ?? normal.RsrSharpness,
            Fsr4 = preset.Fsr4 ?? normal.Fsr4,
            FrameGen = preset.FrameGen ?? normal.FrameGen,
            CpuBoost = preset.CpuBoost ?? normal.CpuBoost,
            FanMode = preset.FanMode ?? normal.FanMode,
        };

        /// <summary>
        /// What has to be written to go from <paramref name="live"/> to <paramref name="target"/>: each value the target
        /// holds that the device doesn't have now, nothing else (so a game switch rewrites only what differs, and never
        /// the display mode when it is the same). What can't be read now (null in <paramref name="live"/>) isn't written:
        /// the device doesn't have it, or it is out of Scarlett's hands. RSR's sharpness only while RSR stays on.
        /// </summary>
        public static PresetValues Changes(PresetValues target, PresetValues live)
        {
            static T? Diff<T>(T? want, T? now) where T : struct => want is T a && now is T b && !a.Equals(b) ? a : null;
            bool resolution = target.Width is int tw && target.Height is int th && live.Width is int lw && live.Height is int lh && (tw != lw || th != lh);
            return new PresetValues
            {
                Width = resolution ? target.Width : null,
                Height = resolution ? target.Height : null,
                RefreshRate = Diff(target.RefreshRate, live.RefreshRate),
                Rsr = Diff(target.Rsr, live.Rsr),
                RsrSharpness = (target.Rsr ?? live.Rsr) == true ? Diff(target.RsrSharpness, live.RsrSharpness) : null,
                Fsr4 = Diff(target.Fsr4, live.Fsr4),
                FrameGen = Diff(target.FrameGen, live.FrameGen),
                CpuBoost = Diff(target.CpuBoost, live.CpuBoost),
                FanMode = target.FanMode != null && live.FanMode != null && target.FanMode != live.FanMode ? target.FanMode : null,
            };
        }

        /// <summary>Nothing to write: every value null.</summary>
        public static bool IsEmpty(PresetValues v) =>
            v.Width == null && v.Height == null && v.RefreshRate == null && v.Rsr == null && v.RsrSharpness == null && v.Fsr4 == null
            && v.FrameGen == null && v.CpuBoost == null && v.FanMode == null;

        /// <summary>
        /// <paramref name="values"/> with the <paramref name="parts"/> a change just set taken from what the device has
        /// now (<paramref name="live"/>): how a change made while a preset is in force is kept in it (or, over Home, in
        /// the normal settings). A part that can't be read now keeps what it had.
        /// </summary>
        public static PresetValues With(PresetValues values, PresetPart parts, PresetValues live)
        {
            var next = values.Copy();
            if (parts.HasFlag(PresetPart.Resolution) && live.Width != null && live.Height != null) { next.Width = live.Width; next.Height = live.Height; }
            if (parts.HasFlag(PresetPart.RefreshRate) && live.RefreshRate != null) next.RefreshRate = live.RefreshRate;
            if (parts.HasFlag(PresetPart.Rsr) && live.Rsr != null) next.Rsr = live.Rsr;
            if (parts.HasFlag(PresetPart.RsrSharpness) && live.RsrSharpness != null) next.RsrSharpness = live.RsrSharpness;
            if (parts.HasFlag(PresetPart.Fsr4) && live.Fsr4 != null) next.Fsr4 = live.Fsr4;
            if (parts.HasFlag(PresetPart.FrameGen) && live.FrameGen != null) next.FrameGen = live.FrameGen;
            if (parts.HasFlag(PresetPart.CpuBoost) && live.CpuBoost != null) next.CpuBoost = live.CpuBoost;
            if (parts.HasFlag(PresetPart.FanMode) && live.FanMode != null) next.FanMode = live.FanMode;
            return next;
        }

        /// <summary>
        /// The Command Center widget turns Game preset off the way it turned Game profile off: the game's power limit back
        /// to the normal one (-1) for both power sources. With neither left, the preset goes off (and is kept).
        /// </summary>
        public static bool OffByWatts(GamePreset? preset) => preset is { On: true, WattsBattery: < 0, WattsPlugged: < 0 };

        /// <summary>
        /// The power profiles of earlier versions as presets: every game with a power limit of its own (for either power
        /// source) gets a preset that is on, with those limits (-1 where it had none: the normal one), its frame rate
        /// limit if it had one, and the settings in use now (<paramref name="current"/>) for the rest. A game that already
        /// has a preset keeps it. Returns the presets to add, by game key.
        /// </summary>
        public static Dictionary<string, GamePreset> FromProfiles(IReadOnlyDictionary<string, int> battery, IReadOnlyDictionary<string, int> plugged,
            IReadOnlyDictionary<string, int> frameLimits, IReadOnlyDictionary<string, GamePreset> existing, PresetValues current)
        {
            var added = new Dictionary<string, GamePreset>();
            foreach (var key in battery.Keys.Concat(plugged.Keys).Distinct())
            {
                if (string.IsNullOrEmpty(key) || existing.ContainsKey(key)) continue;
                int b = battery.TryGetValue(key, out var bw) && bw >= 0 ? bw : -1;
                int p = plugged.TryGetValue(key, out var pw) && pw >= 0 ? pw : -1;
                if (b < 0 && p < 0) continue;
                added[key] = new GamePreset
                {
                    On = true,
                    WattsBattery = b,
                    WattsPlugged = p,
                    FrameLimit = frameLimits.TryGetValue(key, out var fps) && fps >= 0 ? fps : null,
                    Values = current.Copy(),
                };
            }
            return added;
        }

        /// <summary>The values held, for the log: "1280×800 120 Hz RSR on (8) FSR 4 off AFMF off boost on fans quiet".</summary>
        public static string Describe(PresetValues v)
        {
            var parts = new List<string>();
            if (v.Width != null && v.Height != null) parts.Add($"{v.Width}×{v.Height}");
            if (v.RefreshRate != null) parts.Add($"{v.RefreshRate} Hz");
            if (v.Rsr != null) parts.Add("RSR " + (v.Rsr == true ? "on" : "off") + (v.RsrSharpness != null ? $" ({v.RsrSharpness})" : ""));
            else if (v.RsrSharpness != null) parts.Add($"RSR sharpness {v.RsrSharpness}");
            if (v.Fsr4 != null) parts.Add("FSR 4 " + (v.Fsr4 == true ? "on" : "off"));
            if (v.FrameGen != null) parts.Add("AFMF " + (v.FrameGen == true ? "on" : "off"));
            if (v.CpuBoost != null) parts.Add("boost " + (v.CpuBoost == true ? "on" : "off"));
            if (v.FanMode != null) parts.Add("fans " + v.FanMode);
            return parts.Count == 0 ? "nothing" : string.Join(" ", parts);
        }
    }
}
