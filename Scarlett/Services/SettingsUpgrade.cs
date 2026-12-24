using Scarlett.Models;
using Scarlett.Services.Power;
using System;

namespace Scarlett.Services
{
    /// <summary>
    /// What older versions saved, read as this version has it: the steps SettingsStore runs once, right after reading the
    /// settings file. Changes only the settings it is given; reading, saving and logging are SettingsStore's.
    /// </summary>
    internal static class SettingsUpgrade
    {
        internal enum Step { X20Profile, BackButtonShortcuts, ButtonShortcuts, Highlight, Accent, DeviceButtonMaps }

        /// <summary>
        /// Runs the steps these settings still need, in order. <paramref name="ran"/> hears of each one as it finishes, with
        /// a line for the log (or null): the settings are whole then, and are to be saved. Settings this version saved need
        /// none.
        /// </summary>
        /// <param name="hasSettings">There was a settings file; false on a new install.</param>
        /// <param name="ally">The ROG Ally this is, if it is one.</param>
        /// <param name="isLegionGo">Whether this is a Legion Go; asked only when there are old device button maps.</param>
        /// <param name="selectedTheme">The selected theme's id; asked only when a theme has an accent of its own.</param>
        public static void Run(ScarlettSettingsData data, bool hasSettings, AllyModel? ally, Func<bool> isLegionGo,
            Func<string> selectedTheme, Action<Step, string?> ran)
        {
            // Older settings without a clip preference still use the original default.
            if (!hasSettings) data.QuickResumeClipsWhere = "off";
            if (DeviceProfile.UpgradeX20Selection(data, ally)) ran(Step.X20Profile, null);
            // Back button shortcuts from an unreleased build become the secondary layer.
            data.SecondaryPaddles ??= new();
            data.SecondaryFunctions ??= new();
            if (SecondaryLayer.Migrate(data.BackButtonShortcuts, data.SecondaryPaddles, data.SecondaryFunctions))
            {
                data.BackButtonShortcuts = null;
                ran(Step.BackButtonShortcuts, "[Settings] moved back button shortcuts to secondary functions");
            }
            // Button shortcuts from before the device buttons had maps applied everywhere: into both base maps.
            if (data.PressShortcuts != null || data.HoldShortcuts != null)
            {
                data.DeviceButtons = DeviceButtons.Migrate(data.PressShortcuts, data.HoldShortcuts, data.DeviceButtons);
                data.PressShortcuts = null;
                data.HoldShortcuts = null;
                ran(Step.ButtonShortcuts, "[Settings] moved button shortcuts to the device buttons' maps");
            }
            // The highlight from before each theme kept its own colours: Scarlett Default's pick. The accent from then
            // is still the one accent pick, and stays as it is.
            data.ThemeColors ??= new();
            if (Theming.ThemeColorPicks.MigrateHighlight(data.ThemeColors, Layout.ThemeLoader.DefaultId, data.HighlightColor))
            {
                data.HighlightColor = null;
                ran(Step.Highlight, "[Settings] moved the highlight to Scarlett Default's colours");
            }
            // Accents a build kept for each theme: the selected theme's (else Scarlett Default's) is the one accent
            // pick again. The theme store is opened only when a theme has one.
            string? accent = data.AccentColor;
            if (Theming.ThemeColorPicks.MigrateAccent(data.ThemeColors, selectedTheme, Layout.ThemeLoader.DefaultId, ref accent))
            {
                data.AccentColor = accent;
                ran(Step.Accent, $"[Settings] the accent is one pick for every theme again: {accent}");
            }
            // Device button maps from before the Global map (and, on a Legion Go, before Legion L and R swapped slots),
            // or from before each map had its own secondary functions (the old ones are the Global map's now).
            if (data.DeviceButtons is { Version: < DeviceButtons.CurrentVersion } oldMaps)
            {
                bool legionGo = isLegionGo();
                int from = oldMaps.Version;
                data.DeviceButtons = DeviceButtons.Upgrade(oldMaps, legionGo);
                ran(Step.DeviceButtonMaps, $"[Settings] device button maps upgraded from version {from}: read as Global, In games and per game, "
                    + $"secondary functions in the Global map{(legionGo && from < 1 ? ", Legion L and R swapped" : "")}");
            }
        }
    }
}
