using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    // Controller settings: trigger actuation and the plumbing shared by the Controller panel's pages
    // (ControllerPages.cs) and the in-game menu's Controller tab.
    internal sealed partial class ControllerPages
    {
        /// <summary>Whether this Ally's controller chip takes trigger actuation points.</summary>
        internal static bool TriggersAdjustable => Services.Devices.Handheld.Current.ControllerConfig?.TriggerRanges == true;

        /// <summary>
        /// Trigger actuation, on Allys whose controller chip takes it: how far each trigger is pulled before it counts as
        /// fully pressed, for a map (null: the default map). A game's map copies the default the first time it's changed.
        /// </summary>
        private static IEnumerable<PadRow> TriggerRows(Game? map)
        {
            if (!TriggersAdjustable) yield break;
            yield return PadRow.Section(L10n.Get("Triggers"));
            foreach (var left in new[] { true, false }) yield return TriggerRow(map, left);
            if (map is Game game && GameControllerMapping.TriggersOf(game, inherit: false) != null)
                yield return new PadRow
                {
                    Label = L10n.Get("UseTheDefaultTriggers"), Glyph = "",
                    PreviewDetail = L10n.Get("UseTheDefaultTriggersDescription"),
                    Blocked = SetByMaker,
                    Invoke = () => { SettingsStore.Data.GameTriggers.Remove(game.Key); SettingsStore.Save(); },
                };
        }

        /// <summary>One trigger's actuation point as a stepper, with the live trigger meter as its preview.</summary>
        private static PadRow TriggerRow(Game? map, bool left) => new PadRow
        {
            Label = L10n.Get(left ? "LeftTriggerActuation" : "RightTriggerActuation"),
            Glyph = "",
            PreviewDetail = L10n.Get("HowFarPullBeforeTriggerCounts"),
            Stepper = true,
            Value = () => TriggerValue(map, left),
            Fraction = () => (left ? TriggerPoints(map).Left : TriggerPoints(map).Right) / 100.0,
            Preview = () => new TriggerMeter(left, () => TriggerPoints(map)),
            Blocked = SetByMaker,
            Adjust = step => AdjustTrigger(map, left, step),
        };

        internal static (int Left, int Right) TriggerPoints(Game? game) =>
            (GameControllerMapping.TriggersOf(game) ?? new TriggerRange()) is var t ? (t.Left, t.Right) : (100, 100);

        /// <summary>"Instant", "35%", "Full press", with "· default" when a game follows the default map.</summary>
        internal static string TriggerValue(Game? game, bool left)
        {
            var t = GameControllerMapping.TriggersOf(game) ?? new TriggerRange();
            bool inherited = game != null && GameControllerMapping.TriggersOf(game, inherit: false) == null;
            return TriggerRange.Describe(left ? t.Left : t.Right) + (inherited ? L10n.Get("DefaultSuffixMid") : "");
        }

        /// <summary>Move a trigger's actuation point 5% (game = null: the default map) and write it to the chip.</summary>
        internal static void AdjustTrigger(Game? game, bool left, int step)
        {
            var data = SettingsStore.Data;
            var t = GameControllerMapping.TriggersOf(game)?.Copy() ?? new TriggerRange();
            if (left) t.Left += step * 5; else t.Right += step * 5;
            t = t.Clamped();
            if (game != null) data.GameTriggers[game.Key] = t; else data.DefaultTriggers = t;
            SettingsStore.Save();
        }

        /// <summary>A page of the Controller panel: a settings list with compact rows.</summary>
        /// <param name="above">Over the title where the page is a panel of its own (Settings has its breadcrumb): "Controller" when null.</param>
        private static PadPanel NewMappingPage(string title, string? above = null)
        {
            var panel = new PadPanel(PanelSide.Full, above ?? L10n.Get("Controller"), title, settingsRows: true);
            panel.List.ItemHeight = 42;
            return panel;
        }

        /// <summary>
        /// Into Settings (a sub-page with breadcrumb and preview pane; wide: no preview pane), or onto the in-game menu
        /// when it is open.
        /// </summary>
        private void PushMappingPage(PadPanel panel, string title, string? detail, bool wide = false)
        {
            if (_host.GameMenuOpen) _host.OpenOnGameMenu(panel);
            else _settings.OpenPage(panel, title, detail, wide);
        }
    }
}
