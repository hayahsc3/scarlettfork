using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // Settings → Performance → Boost limits: the slow and fast limits of each power level, on battery and plugged in, for
    // players who want to set them. What they mean and where they start is BoostSettings' and PowerBoost's.
    internal sealed partial class PerformanceSettingsRows
    {
        private static readonly PowerSource[] Sources = { PowerSource.Battery, PowerSource.Plugged };

        /// <summary>The row under Stop boosting that opens the page; none until some limits are known here (a Legion Go reads them after a start).</summary>
        private IEnumerable<PadRow> BoostLimitsRow()
        {
            if (Sources.Select(PowerService.MakersLimits).FirstOrDefault(t => t != null) is not { } table) yield break;
            string maker = PowerService.MakersSoftware;
            string from = L10n.Format(table.Basis == LimitBasis.Read ? "BoostLimitsLike0" : "BoostLimitsBasedOn0", maker);
            yield return new PadRow
            {
                Label = L10n.Get("BoostLimits"), Glyph = "\uE9D9", Indent = true, OpensPage = true,
                Detail = L10n.Get("BoostLimitsDescription"),
                Blocked = NeedsPerformanceControl,
                Value = () => PowerService.BoostLimitsChanged ? L10n.Format("PowerLevelsChanged0", from) : from,
                Note = BoostLimitsUnused,
                Invoke = OpenBoostLimitsPage,
            };
        }

        private static string? BoostLimitsUnused() => SettingsStore.Data.StopBoosting ? L10n.Get("BoostLimitsUnused") : null;

        private void OpenBoostLimitsPage()
        {
            var panel = new PadPanel(PanelSide.Full, L10n.Get("Performance"), L10n.Get("BoostLimits"), settingsRows: true);
            var rows = new List<PadRow>();
            foreach (var source in Sources)
            {
                if (PowerService.MakersLimits(source) is not { } table) continue;
                foreach (string level in BoostSettings.Levels)
                {
                    int watts = LevelWatts.Of(level, source);
                    if (watts <= 0) continue;
                    rows.Add(PadRow.Section($"{L10n.Get(source == PowerSource.Battery ? "OnBattery" : "PluggedIn")} · {L10n.Get(LevelWatts.NameKey(level))} · {watts} W"));
                    rows.Add(BoostLimitRow(level, source, table, fast: false));
                    rows.Add(BoostLimitRow(level, source, table, fast: true));
                }
            }
            rows.Add(new PadRow
            {
                Label = L10n.Format("ResetPowerLevelsTo0", PowerService.MakersSoftware), Glyph = "\uE777",
                Dimmed = () => !PowerService.BoostLimitsChanged,
                Invoke = () =>
                {
                    PowerService.ResetBoostLimits();
                    HostEvents.SettingChanged(nameof(ScarlettSettingsData.BoostLimits));
                    panel.List.RefreshValues();
                },
            });
            panel.List.SetRows(rows);
            Settings.OpenPage(panel, L10n.Get("BoostLimits"), L10n.Get("BoostLimitsDescription"));
        }

        /// <summary>One limit of a level: stepped a watt at a time between the other limits, with the maker's own under it once changed. Y puts it back.</summary>
        private static PadRow BoostLimitRow(string level, PowerSource source, BoostTable table, bool fast)
        {
            int Of(BoostLimits limits) => fast ? limits.Fast : limits.Slow;
            BoostLimits Now() => PowerService.LevelBoost(level, source) ?? default;
            BoostLimits Makers() => PowerService.MakersLevelBoost(level, source) ?? default;
            void Set(BoostLimits limits)
            {
                if (limits == Now()) return;
                PowerService.SetLevelBoost(level, source, limits);
                HostEvents.SettingChanged(nameof(ScarlettSettingsData.BoostLimits));
            }
            return new PadRow
            {
                Label = L10n.Get(fast ? "FastBoost" : "SlowBoost"), Glyph = fast ? "\uE945" : "\uEC4A", Stepper = true,
                Detail = L10n.Get(fast ? "FastBoostDescription" : "SlowBoostDescription"),
                Value = () => $"{Of(Now())} W",
                Note = () => Of(Now()) != Of(Makers()) ? $"{PowerService.MakersSoftware}: {Of(Makers())} W" : BoostLimitsUnused(),
                Fraction = () => Math.Clamp((Of(Now()) - PowerService.MinWatts) / (double)Math.Max(1, Of(table.Highest) - PowerService.MinWatts), 0, 1),
                Adjust = dir => Set(BoostSettings.Step(Now(), fast, dir, table.Highest)),
                ExtraLabel = () => Of(Now()) != Of(Makers()) ? L10n.Get("Reset") : null,
                // Back as far as the other limit lets it: the slow one never ends above the fast one.
                ExtraAction = () => Set(fast ? Now() with { Fast = Math.Max(Now().Slow, Makers().Fast) } : Now() with { Slow = Math.Min(Now().Fast, Makers().Slow) }),
            };
        }
    }
}
