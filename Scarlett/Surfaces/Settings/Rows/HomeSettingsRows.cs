using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Home: time played and achievements (with the achievement pop-ups), what A does on a game, the tabs along the header and how many
    /// games Home's row shows, a group of rows each. Home's look (its tile style, the game logos, the minimal header, the
    /// clock) is under Appearance (<see cref="AppearanceSettingsRows"/>). Home, the Library and the header follow a change
    /// by themselves (setting.changed).
    /// </summary>
    internal sealed class HomeSettingsRows : SettingsRowsBase
    {
        public HomeSettingsRows(SettingsRowsContext context) : base(context) { }

        public override void Register()
        {
            AddCategory(SettingsViewModel.HomeId, rail: 0, hub: 0, () => new(L10n.Get("Home"), "\uE80F", HomeSummary));
            AddRows("home.achievements", SettingsViewModel.HomeId, 0, AchievementRows);
            AddRows("home.open", SettingsViewModel.HomeId, 50, OpenRows);
            AddRows("home.tabs", SettingsViewModel.HomeId, 100, TabRows);
            AddRows("home.jumpBackIn", SettingsViewModel.HomeId, 200, JumpBackInRows);
        }

        /// <summary>Time played and achievements under the selected game, and the achievement pop-ups (home.achievements).</summary>
        private PadRow[] AchievementRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Achievements")),
                new() { Label = L10n.Get("TimePlayedAndAchievements"), Glyph = "",
                    PreviewDetail = L10n.Get("TimePlayedAndAchievementsDescription"),
                    IsOn = () => !d.HidePlayStats,
                    Adjust = _ => { d.HidePlayStats = !d.HidePlayStats; Saved(nameof(d.HidePlayStats)); Settings.Rebuild(); } },
                .. AchievementPopupRows(),
                .. TimesRows(), // after the pop-ups' rows, which stand indented under Time played and achievements
            ];
        }

        /// <summary>Times to beat on game pages: only once there are times to show.</summary>
        private PadRow[] TimesRows()
        {
            var d = SettingsStore.Data;
            if (!GameTimesService.Available) return [];
            return
            [
                new() { Label = L10n.Get("TimeToBeat"), Glyph = "\uE916",
                    PreviewDetail = L10n.Get("TimeToBeatDescription"),
                    IsOn = () => !d.HideTimeToBeat,
                    Adjust = _ => { d.HideTimeToBeat = !d.HideTimeToBeat; Saved(nameof(d.HideTimeToBeat)); GameTimesService.RefreshAsync(); } },
            ];
        }

        /// <summary>What A does on a closed game, on Home and in the Library (home.open, GamePress).</summary>
        private PadRow[] OpenRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("OpeningGames")),
                new() { Label = L10n.Get("PressAOnAGame"), Glyph = "\uE768", Detail = L10n.Get("PressAOnAGameDescription"),
                    Options = [L10n.Get("PressAOpensPage"), L10n.Get("PressAStarts")],
                    Selected = () => d.StartGamesWithA ? 1 : 0,
                    Choose = i => { d.StartGamesWithA = i == 1; Saved(nameof(d.StartGamesWithA)); } },
            ];
        }

        /// <summary>The tabs that can be hidden (home.tabs).</summary>
        private PadRow[] TabRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("Tabs")),
                new() { Label = L10n.Get("GamePassPage"), Glyph = "",
                    IsOn = () => !d.HideGamePass, Adjust = _ => { d.HideGamePass = !d.HideGamePass; Saved(nameof(d.HideGamePass)); } },
                new() { Label = L10n.Get("StorePage"), Glyph = "",
                    IsOn = () => !d.HideStore, Adjust = _ => { d.HideStore = !d.HideStore; Saved(nameof(d.HideStore)); } },
                new() { Label = L10n.Get("AppsPage"), Glyph = "",
                    IsOn = () => !d.HideApps, Adjust = _ => { d.HideApps = !d.HideApps; Saved(nameof(d.HideApps)); } },
                new() { Label = L10n.Get("FriendsPage"), Glyph = "",
                    IsOn = () => !d.HideFriends, Adjust = _ => { d.HideFriends = !d.HideFriends; Saved(nameof(d.HideFriends)); Settings.Rebuild(); } },
                // Without the Friends tab no messages are read.
                .. (d.HideFriends ? [] : MessageRows()),
            ];
        }

        /// <summary>The notice for a friend's new message, under the Friends tab's switch.</summary>
        private PadRow[] MessageRows()
        {
            var d = SettingsStore.Data;
            string[] modes = [MessagePopupRule.Off, MessagePopupRule.OutsideGames];
            return
            [
                new() { Label = L10n.Get("MessagePopups"), Glyph = "\uE8BD", Indent = true, Detail = L10n.Get("MessagePopupsDescription"),
                    Options = [L10n.Get("Off"), L10n.Get("MessagePopupsOutsideGames")],
                    Selected = () => Array.IndexOf(modes, MessagePopupRule.ModeFor(d.MessagePopups)),
                    Choose = i => { d.MessagePopups = modes[i]; Saved(nameof(d.MessagePopups)); } },
            ];
        }

        /// <summary>How many games Home's row shows (home.jumpBackIn).</summary>
        private PadRow[] JumpBackInRows()
        {
            var d = SettingsStore.Data;
            return
            [
                PadRow.Section(L10n.Get("JumpBackIn")),
                new() { Label = L10n.Get("GamesShown"), Glyph = "", Detail = L10n.Get("GamesShownDescription"), Stepper = true,
                    Value = () => d.RecentCount.ToString(),
                    Adjust = dir => { d.RecentCount = Math.Clamp(d.RecentCount + dir, 3, 30); Saved(nameof(d.RecentCount)); } },
            ];
        }

        /// <summary>
        /// Achievement pop-ups, under Time played and achievements, and only while those are shown: with them hidden
        /// there are no pop-ups either. The default leaves them to the store where it shows its own (Steam's overlay, the
        /// Epic launcher's), so only Epic games started through Legendary get Scarlett's.
        /// </summary>
        private PadRow[] AchievementPopupRows()
        {
            var d = SettingsStore.Data;
            if (d.HidePlayStats) return [];
            var modes = AchievementPopupRule.Modes;
            return
            [
                new() { Label = L10n.Get("AchievementPopups"), Glyph = "\uEA8F", Indent = true,
                    Detail = L10n.Get("AchievementPopupsDescription"),
                    Options = new[] { L10n.Get("Off"), L10n.Get("AchievementPopupsAuto"), L10n.Get("AchievementPopupsAlways") },
                    Selected = () => Array.IndexOf(modes, AchievementPopupRule.ModeFor(d.AchievementPopups)),
                    // The style and position rows below come and go with it.
                    Choose = i => { d.AchievementPopups = modes[i]; Saved(nameof(d.AchievementPopups)); Settings.Rebuild(); } },
                // Style and position only while there are pop-ups to show.
                .. (AchievementPopupRule.ModeFor(d.AchievementPopups) == AchievementPopupRule.Off ? [] : AchievementPopupLookRows()),
            ];
        }

        private PadRow[] AchievementPopupLookRows()
        {
            var d = SettingsStore.Data;
            var styles = AchievementPopupLook.Styles;
            var positions = AchievementPopupLook.Positions;
            return
            [
                new() { Label = L10n.Get("AchievementPopupStyle"), Glyph = "\uE771", Indent = true,
                    Options = new[] { L10n.Get("AchievementPopupCapsule"), L10n.Get("AchievementPopupCard"), L10n.Get("AchievementPopupChip"), L10n.Get("AchievementPopupTile") },
                    Selected = () => Array.IndexOf(styles, AchievementPopupLook.StyleFor(d.AchievementPopupStyle)),
                    Choose = i => { d.AchievementPopupStyle = styles[i]; SettingsStore.Save(); } },
                new() { Label = L10n.Get("AchievementPopupPosition"), Glyph = "\uE8A0", Indent = true,
                    Options = new[] { L10n.Get("TopLeft"), L10n.Get("Top"), L10n.Get("TopRight"), L10n.Get("BottomLeft"), L10n.Get("Bottom"), L10n.Get("BottomRight") },
                    Selected = () => Array.IndexOf(positions, AchievementPopupLook.PositionFor(d.AchievementPopupPosition)),
                    Choose = i => { d.AchievementPopupPosition = positions[i]; SettingsStore.Save(); } },
            ];
        }

        /// <summary>"10 games".</summary>
        private static string HomeSummary() => L10n.Format("GameCount", SettingsStore.Data.RecentCount);

        /// <summary>The Home mock-up for Tile style (Appearance) and Position (Quick Resume), with this layout and theme and the tabs as they are set now.</summary>
        internal static Viewbox HomePreview(string layout, HomeTheme theme)
        {
            var d = SettingsStore.Data;
            return ShellPreview.Home(layout, theme, gamePass: !d.HideGamePass, store: !d.HideStore, friends: !d.HideFriends);
        }
    }
}
