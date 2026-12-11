using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The power levels on a Legion Go, experimental (rules: <see cref="LegionPowerLevelRules"/>): Silent, Performance and
    /// Turbo are Lenovo's own Quiet, Balanced and Performance modes by default, with the watts the firmware gives each,
    /// or the ROG Ally's 13 / 17 / 25 W; each level can be set apart in Settings → Performance. LegionPower runs a limit
    /// through <see cref="Decide"/>. Kept in ScarlettSettingsData.PowerLevelPreset and PowerLevelWatts. UI thread.
    /// </summary>
    internal sealed class LegionPowerLevels : IPowerLevels
    {
        private readonly LegionModel _model;

        internal LegionPowerLevels(LegionModel model) => _model = model;

        private static string SavedPreset => LegionPowerLevelRules.PresetOf(SettingsStore.Data.PowerLevelPreset);
        private static IReadOnlyDictionary<string, int> SavedWatts => SettingsStore.Data.PowerLevelWatts ?? new Dictionary<string, int>();

        /// <summary>Lenovo's own watts for Quiet, Balanced and Performance: the firmware's once LegionPower read them, this model's table until then.</summary>
        private int[] Firmware => Array.ConvertAll(PowerService.Backend is LegionPower power ? power.Presets : _model.Presets, preset => preset.Watts);

        /// <summary>The limits Scarlett writes on this device: its range, narrowed by the firmware's once read.</summary>
        private (int Min, int Max) Limits => PowerService.Backend is LegionPower power ? power.LimitRange : (LegionModel.MinWatts, _model.MaxWatts);

        private int[] All()
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Watts(SavedPreset, SavedWatts, Firmware, min, max);
        }

        public string[] Presets => LegionPowerLevelRules.Presets;
        public string Preset => SavedPreset;
        public string PresetKey(string preset) => preset == LegionPowerLevelRules.Asus ? "PowerLevelsAsus" : "PowerLevelsLenovo";
        public string DescriptionKey => "LegionPowerLevelsDescription";

        public int? Watts(string level)
        {
            int i = LegionPowerLevelRules.IndexOf(level);
            return i < 0 ? null : All()[i];
        }

        public (int Min, int Max) Range(string level)
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Range(level, All(), min, max);
        }

        public bool Changed
        {
            get
            {
                var (min, max) = Limits;
                return LegionPowerLevelRules.Changed(SavedPreset, SavedWatts, Firmware, min, max);
            }
        }

        public void SetPreset(string preset)
        {
            var d = SettingsStore.Data;
            string chosen = LegionPowerLevelRules.PresetOf(preset);
            if (chosen == SavedPreset && SavedWatts.Count == 0) return;
            d.PowerLevelPreset = chosen;
            d.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] power levels → {chosen}: {Describe()} (experimental)");
            PowerService.Reapply();
        }

        public IReadOnlyList<int> PresetWatts(string preset)
        {
            var (min, max) = Limits;
            return LegionPowerLevelRules.Watts(preset, null, Firmware, min, max);
        }

        public void SetWatts(string level, int watts)
        {
            if (Watts(level) is not int now) return;
            var (low, high) = Range(level);
            watts = Math.Clamp(watts, low, high);
            if (watts == now) return;
            SettingsStore.Data.PowerLevelWatts = LegionPowerLevelRules.WithLevel(SavedWatts, level, watts, SavedPreset, Firmware);
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] level {Name(level)} set to {watts} W: {Describe()}{(Changed ? $" ({SavedPreset}, changed)" : $" ({SavedPreset})")}");
            PowerService.Reapply();
        }

        public void Reset()
        {
            if (SavedWatts.Count == 0) return;
            SettingsStore.Data.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Legion] power levels back to {SavedPreset}: {Describe()}");
            PowerService.Reapply();
        }

        public string? LevelNoteKey(string level)
        {
            if (Watts(level) is not int watts) return null;
            return Decide(level, watts, Firmware, Limits).LenovoMode switch
            {
                LenovoFirmware.ModeQuiet => "LegionLevelLenovoQuiet",
                LenovoFirmware.ModeBalanced => "LegionLevelLenovoBalanced",
                LenovoFirmware.ModePerformance => "LegionLevelLenovoPerformance",
                _ => "LegionLevelCustom",
            };
        }

        /// <summary>
        /// How a limit runs (LegionPower.Apply): <paramref name="level"/> is the level it stands for, or null for a limit
        /// that is no level (Manual, the idle limit, download mode's). <paramref name="firmware"/> and
        /// <paramref name="limits"/> are LegionPower's own (Lenovo's watts per mode, the range it writes in).
        /// </summary>
        internal static LegionLevelRun Decide(string? level, int watts, IReadOnlyList<int> firmware, (int Min, int Max) limits) =>
            LegionPowerLevelRules.Decide(level, watts, SavedPreset, SavedWatts, firmware, limits.Min, limits.Max);

        /// <summary>A level's name for the log: "Silent", "Performance", "Turbo".</summary>
        internal static string Name(string? level) => level switch
        {
            LegionPowerLevelRules.Silent => "Silent",
            LegionPowerLevelRules.Performance => "Performance",
            LegionPowerLevelRules.Turbo => "Turbo",
            _ => level ?? "none",
        };

        private string Describe()
        {
            var watts = All();
            return $"Silent {watts[0]} W, Performance {watts[1]} W, Turbo {watts[2]} W";
        }
    }
}
