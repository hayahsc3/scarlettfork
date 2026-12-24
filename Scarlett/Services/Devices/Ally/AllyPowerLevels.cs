using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// The power levels on every Ally, a newer one Scarlett doesn't know yet included. One preset, ASUS's watts for this
    /// model (<see cref="AllyModel.LevelsOn"/>: the original Ally's 10 / 15 / 25 W, the Xbox Ally's 6 / 15 / 20 W, the others'
    /// 13 / 17 / 25 W, held inside the model's range); each level can be set apart in Settings → Performance
    /// (rules: <see cref="PowerLevelRules"/>). Turbo is higher plugged in on most models, as in Armoury
    /// Crate; a level set apart has the watts chosen on both power sources. Through LevelWatts the in-game menu, the widget and the profiles set to a
    /// level follow these watts. The first start with them keeps the levels already chosen (PowerService.MigrateLevels):
    /// on an original Ally a profile on Silent goes from 13 W to 10 W, on an Xbox Ally to 6 W; one in Manual stays as
    /// it is. The limit is written as any other (AllyPower). Kept in ScarlettSettingsData.PowerLevelWatts. UI thread.
    /// </summary>
    internal sealed class AllyPowerLevels : IPowerLevels
    {
        internal const string Asus = "asus";
        private static readonly string[] OnlyPreset = { Asus };

        private readonly AllyModel _model;

        internal AllyPowerLevels(AllyModel model) => _model = model;

        private int[] Own => _model.LevelsOn(PowerSource.Battery);
        private int MinWatts => _model.LowestWatts;
        private static IReadOnlyDictionary<string, int> SavedWatts => SettingsStore.Data.PowerLevelWatts ?? new Dictionary<string, int>();
        private int[] All(PowerSource source = PowerSource.Battery) => PowerLevelRules.Watts(_model.LevelsOn(source), SavedWatts, MinWatts, _model.MaxWatts);

        public string[] Presets => OnlyPreset;
        public string Preset => Asus;
        public string PresetKey(string preset) => "PowerLevelsAsus";
        public string DescriptionKey => "AllyPowerLevelsDescription";

        public int? Watts(string level) => Watts(level, PowerSource.Battery);

        public int? Watts(string level, PowerSource source)
        {
            int i = PowerLevelRules.IndexOf(level);
            return i < 0 ? null : All(source)[i];
        }

        public (int Min, int Max) Range(string level) => PowerLevelRules.Range(level, All(), MinWatts, _model.MaxWatts);

        public bool Changed => PowerLevelRules.Changed(Own, SavedWatts, MinWatts, _model.MaxWatts);

        /// <summary>The only preset, chosen again: every level back to it.</summary>
        public void SetPreset(string preset) => Reset();

        public IReadOnlyList<int> PresetWatts(string preset) => PowerLevelRules.Watts(Own, null, MinWatts, _model.MaxWatts);

        public void SetWatts(string level, int watts)
        {
            if (Watts(level) is not int now) return;
            var (low, high) = Range(level);
            watts = Math.Clamp(watts, low, high);
            if (watts == now) return;
            SettingsStore.Data.PowerLevelWatts = PowerLevelRules.WithLevel(SavedWatts, level, watts, Own);
            SettingsStore.Save();
            DebugLogger.Log($"[Power] level {level} set to {watts} W: {Describe()}{(Changed ? " (changed)" : "")}");
            PowerService.Reapply();
        }

        public void Reset()
        {
            if (SavedWatts.Count == 0) return;
            SettingsStore.Data.PowerLevelWatts = new();
            SettingsStore.Save();
            DebugLogger.Log($"[Power] power levels back to ASUS's for the {_model.Name}: {Describe()}");
            PowerService.Reapply();
        }

        /// <summary>A level is written as its watts, like any limit: nothing to say under its row.</summary>
        public string? LevelNoteKey(string level) => null;

        private string Describe()
        {
            var watts = All();
            int plugged = All(PowerSource.Plugged)[2];
            return $"Silent {watts[0]} W, Performance {watts[1]} W, Turbo {watts[2]} W{(plugged != watts[2] ? $" ({plugged} W plugged in)" : "")}";
        }
    }
}
