using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// One achievement, in a small panel over whatever list it was picked from (≡ Options' Achievements, the in-game menu's
    /// Achievements tab): its name and picture, what it asks, when it was unlocked or how far along it is (a bar, where the
    /// store keeps progress, such as collectibles), and for a locked one a button that searches YouTube for how to get it.
    /// Over the shell the search opens in Scarlett's YouTube app; over a running game (<paramref name="inApp"/> false) in the
    /// browser, as the app's window sits behind the game.
    /// </summary>
    internal static class AchievementDetail
    {
        public static void Open(IShellHost host, Game game, Achievement a, bool inApp)
        {
            bool secret = !a.Unlocked && a.Hidden;
            string name = secret ? L10n.Get("HiddenAchievement") : a.Name;
            string? description = secret ? L10n.Get("RevealedWhenYouUnlockIt") : a.Description.Length > 0 ? a.Description : null;
            var rows = new List<PadRow>
            {
                new PadRow
                {
                    Label = name, Detail = description,
                    Glyph = a.Unlocked ? "\uE73E" : "\uE72E", ImageUrl = a.Unlocked ? a.IconUrl : secret ? null : a.LockedIconUrl,
                },
                new PadRow
                {
                    Label = a.Unlocked ? L10n.Get("AchievementStatusUnlocked") : L10n.Get("AchievementStatusLocked"),
                    Value = a.UnlockedAt is DateTimeOffset at && a.Unlocked ? () => at.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : null,
                    Glyph = a.Unlocked ? "\uE930" : "\uE72E",
                },
            };
            if (a.ShowsProgress && !secret)
            {
                double current = a.Current ?? 0, target = a.Target ?? 1;
                rows.Add(new PadRow
                {
                    Label = L10n.Get("AchievementProgressLabel"), Glyph = "\uE9D9",
                    Value = () => Progress(current, target),
                    Fraction = () => Math.Clamp(current / target, 0, 1),
                });
            }
            int focus = 0;
            if (!a.Unlocked)
            {
                string query = YouTubeRules.AchievementSearch(game.Name, secret ? "" : a.Name,
                    L10n.Get(secret ? "HiddenAchievementsGuideWords" : "AchievementGuideWords"));
                rows.Add(new PadRow
                {
                    Label = L10n.Get("HowToGetIt"), Detail = L10n.Get(inApp ? "HowToGetItInApp" : "HowToGetItInBrowser"),
                    Glyph = "\uE721", OpensPage = inApp,
                    Invoke = () =>
                    {
                        if (inApp) host.OpenYouTube(query);
                        else host.OpenUri("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query));
                    },
                });
                focus = rows.Count - 1;
            }
            var p = new PadPanel(PanelSide.Right, L10n.Get("Achievements"), game.Name);
            p.List.SetRows(rows, focus);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            host.OpenPanel(p);
        }

        /// <summary>"12 / 50", with whole numbers as whole numbers.</summary>
        private static string Progress(double current, double target)
        {
            static string Number(double d) => d.ToString(Math.Abs(d - Math.Round(d)) < 0.005 ? "N0" : "N1", CultureInfo.CurrentCulture);
            return L10n.Format("AchievementProgress", Number(current), Number(target));
        }
    }
}
