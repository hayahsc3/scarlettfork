using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Surfaces
{
    // A game's achievements (≡ Options and Library → Achievements), and the newest unlocks across every game. Built from
    // the record of unlocks (PlayStats.Live.cs), so it shows without asking any store. The Achievements page itself is the
    // Library's (Surfaces/Library).
    internal sealed partial class GameOptionsPanels
    {
        /// <summary>
        /// The game's achievements as its launcher has them: unlocked (newest first), then locked, each with its icon
        /// where the store gives one, and the store's progress on locked ones that have it. A hidden one that is still
        /// locked shows neither its name nor its picture.
        /// </summary>
        private void OpenAchievements(Game g)
        {
            if (PlayStats.Achievements(g) is not { Count: > 0 } all) return;
            var rows = new List<PadRow>();
            var unlocked = all.Where(a => a.Unlocked).OrderByDescending(a => a.UnlockedAt ?? DateTimeOffset.MinValue).ToList();
            var locked = all.Where(a => !a.Unlocked).ToList();
            if (unlocked.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Format("Unlocked0", unlocked.Count)));
                foreach (var a in unlocked)
                    rows.Add(new PadRow
                    {
                        Label = a.Name, Detail = a.Description.Length > 0 ? a.Description : null, Glyph = "\uE73E", ImageUrl = a.IconUrl,
                        Value = a.UnlockedAt is DateTimeOffset at ? () => at.LocalDateTime.ToString("d MMM yyyy") : null,
                        Invoke = () => AchievementDetail.Open(_host, g, a, inApp: true),
                    });
            }
            if (locked.Count > 0)
            {
                rows.Add(PadRow.Section(L10n.Format("Locked0", locked.Count)));
                foreach (var a in locked)
                    rows.Add(new PadRow
                    {
                        Label = a.Hidden ? L10n.Get("HiddenAchievement") : a.Name,
                        Detail = a.Hidden ? L10n.Get("RevealedWhenYouUnlockIt") : a.Description.Length > 0 ? a.Description : null,
                        Glyph = "\uE72E", ImageUrl = a.Hidden ? null : a.LockedIconUrl,
                        Value = a.ShowsProgress && !a.Hidden ? () => AchievementProgress(a) : null,
                        Invoke = () => AchievementDetail.Open(_host, g, a, inApp: true),
                    });
            }
            var p = new PadPanel(PanelSide.Right, L10n.Get("Achievements"), L10n.Format("Text01Of2", g.Name, unlocked.Count, all.Count));
            p.List.SetRows(rows, 1);
            p.SetHints(("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>A game's list from the Achievements page. Epic's and Xbox's may still be on their way the first time they're asked for.</summary>
        internal void OpenAchievementsFromLibrary(Game g)
        {
            if (PlayStats.Achievements(g) is { Count: > 0 }) OpenAchievements(g);
            else _host.ShowToast(L10n.Get("AchievementsNotReady"));
        }

        /// <summary>The newest unlocks across every game, from the record. A opens that game's achievements.</summary>
        internal void OpenRecentUnlocks()
        {
            var games = new Dictionary<string, Game>();
            foreach (var g in LibraryService.Games)
                if (PlayStats.AchievementKey(g) is string key) games.TryAdd(key, g);
            var recent = PlayStats.RecentUnlocks(100);
            var rows = new List<PadRow>();
            foreach (var u in recent)
            {
                games.TryGetValue(u.GameKey, out var game);
                rows.Add(new PadRow
                {
                    Label = u.Name,
                    Detail = L10n.Format("AchievementGameAndDate", u.GameName, u.When.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture)),
                    Glyph = "", ImageUrl = u.IconUrl,
                    Invoke = game != null ? () => OpenAchievementsFromLibrary(game) : null,
                });
            }
            if (rows.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NoUnlocksYet"), Detail = L10n.Get("NoUnlocksYetDescription"), Enabled = false });
            var p = new PadPanel(PanelSide.Right, L10n.Get("Achievements"), L10n.Get("RecentUnlocks"), 480);
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>"12 / 50", with whole numbers as whole numbers.</summary>
        private static string AchievementProgress(Achievement a)
        {
            static string Number(double d) => d.ToString(Math.Abs(d - Math.Round(d)) < 0.005 ? "N0" : "N1", CultureInfo.CurrentCulture);
            return L10n.Format("AchievementProgress", Number(a.Current ?? 0), Number(a.Target ?? 0));
        }
    }
}
