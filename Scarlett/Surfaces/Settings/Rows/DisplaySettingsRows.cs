using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Display: the screen's brightness, contrast, saturation and temperature (<see cref="DisplayColor"/>).
    /// The first choices are the default picture and the ready-made looks; the player's own profiles follow. Moving a
    /// slider shows at once; on a look that isn't the player's own it saves a profile of their own (a copy that the
    /// slider then changes), so the ready-made ones stay as they are.
    /// </summary>
    internal sealed class DisplaySettingsRows : SettingsRowsBase
    {
        public DisplaySettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.DisplayId, rail: 350, hub: 450, () => new(L10n.Get("Display"), "", Summary));
            AddRows("display", SettingsViewModel.DisplayId, 0, Rows);
        }

        private static string Summary() => NameOf(SettingsStore.Data.DisplayProfileInUse);

        /// <summary>The name shown for what <c>DisplayProfileInUse</c> holds.</summary>
        private static string NameOf(string use)
        {
            if (use.Length == 0) return L10n.Get("DisplayOriginal");
            var preset = DisplayColor.Presets.FirstOrDefault(p => DisplayColor.PresetKey(p.Id) == use);
            return preset.Key != null ? L10n.Get(preset.Key) : use;
        }

        /// <summary>A look changed: shown now, saved, and Settings follows.</summary>
        private void Changed(bool rebuild)
        {
            DisplayColor.Apply();
            Saved(nameof(ScarlettSettingsData.DisplayProfiles));
            if (rebuild) Settings.Rebuild(); else Settings.Refresh();
        }

        private IReadOnlyList<PadRow> Rows()
        {
            var d = SettingsStore.Data;
            var profiles = d.DisplayProfiles;
            // The choices: the default picture, the ready-made looks, then the player's profiles.
            var choices = new List<string> { "" };
            choices.AddRange(DisplayColor.Presets.Select(p => DisplayColor.PresetKey(p.Id)));
            choices.AddRange(profiles.Select(p => p.Name));
            DisplayProfile Look() => DisplayColor.InUse(d);
            DisplayProfile? Own() => profiles.FirstOrDefault(p => p.Name == d.DisplayProfileInUse);

            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("DisplayProfiles")),
                new() { Label = L10n.Get("Profile"), Glyph = "",
                    Detail = L10n.Get("DisplayProfileDescription"),
                    Options = choices.Select(NameOf).ToList(),
                    Selected = () => Math.Max(0, choices.IndexOf(d.DisplayProfileInUse)),
                    Choose = i => { d.DisplayProfileInUse = choices[i]; Changed(rebuild: true); } },
                PadRow.Section(L10n.Get("DisplayAdjust")),
                Slider("Brightness", p => p.Brightness, (p, v) => p.Brightness = v),
                Slider("Contrast", p => p.Contrast, (p, v) => p.Contrast = v),
                Slider("Saturation", p => p.Saturation, (p, v) => p.Saturation = v),
                Slider("ColorTemperature", p => p.Temperature, (p, v) => p.Temperature = v),
            };
            if (d.DisplayProfileInUse.Length > 0)
                rows.Add(new() { Label = L10n.Get("DisplayRestoreDefault"), Glyph = "",
                    Detail = L10n.Get("DisplayRestoreDefaultDescription"),
                    Invoke = () => { d.DisplayProfileInUse = ""; Changed(rebuild: true); } });

            rows.Add(PadRow.Section(L10n.Get("DisplayManage")));
            rows.Add(new() { Label = L10n.Get("NewDisplayProfile"), Glyph = "",
                Detail = L10n.Get("NewDisplayProfileDescription"),
                Invoke = () => { Fork(); Changed(rebuild: true); } });
            if (Own() is { } own)
                rows.Add(new() { Label = L10n.Get("DeleteDisplayProfile"), Glyph = "",
                    Detail = L10n.Format("DeleteDisplayProfileDescription0", own.Name),
                    Invoke = () => { profiles.Remove(own); d.DisplayProfileInUse = ""; Changed(rebuild: true); } });
            rows.Add(new() { Label = L10n.Get("DisplayHowItWorks"), Fact = true });
            return rows;

            /// <summary>A profile of the player's own with the look in use, now the one in use.</summary>
            DisplayProfile Fork()
            {
                var copy = Look().Copy(NextName(profiles));
                profiles.Add(copy);
                d.DisplayProfileInUse = copy.Name;
                return copy;
            }

            PadRow Slider(string key, Func<DisplayProfile, int> get, Action<DisplayProfile, int> set) => new()
            {
                Label = L10n.Get(key), Glyph = "", Indent = true, Stepper = true,
                Value = () => get(Look()) > 0 ? $"+{get(Look())}" : get(Look()).ToString(),
                Fraction = () => (get(Look()) - DisplayColor.Min) / (double)(DisplayColor.Max - DisplayColor.Min),
                Adjust = step =>
                {
                    bool forked = Own() == null;
                    var target = Own() ?? Fork();
                    set(target, Math.Clamp(get(target) + step * DisplayColor.Step, DisplayColor.Min, DisplayColor.Max));
                    Changed(rebuild: forked);
                },
            };
        }

        /// <summary>"Profile 1", "Profile 2"…: the first not taken.</summary>
        private static string NextName(List<DisplayProfile> profiles)
        {
            for (int n = 1; ; n++)
            {
                string name = L10n.Format("DisplayProfile0", n);
                if (profiles.All(p => p.Name != name)) return name;
            }
        }
    }
}
