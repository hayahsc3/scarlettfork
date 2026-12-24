using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Services.Updates;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // What ≡ Options' rows open for the game itself: uninstalling, its name, hiding it and launch options.
    internal sealed partial class GameOptionsPanels
    {
        /// <summary>The game being uninstalled now, if any.</summary>
        private Game? _uninstalling;

        /// <summary>
        /// Uninstall a game once it was confirmed: from its options (≡) and from Settings → Storage. A toast with a spinner
        /// while it runs, then one saying how it went. Settings, when open, is built again afterwards so Storage's games,
        /// sizes and drives follow (the library's own change notice doesn't reach an open Settings view). One at a time:
        /// Storage keeps its list in view, and a second uninstall beside a running one would close Steam under it; asking
        /// for another meanwhile only says which one is still going.
        /// </summary>
        internal async void UninstallGame(Game g)
        {
            if (ThemePreview.Holds(PreviewGate.Uninstall)) return;
            if (_uninstalling is { } running)
            {
                _host.ShowToast(L10n.Format("Uninstalling0", running.Name), NoticeKind.Working);
                return;
            }
            if (!DownloadManager.LetGoForUninstall(g))
            {
                _host.ShowToast(L10n.Format("0IsStillUpdating", g.Name), NoticeKind.Error);
                return;
            }
            _uninstalling = g;
            _gamePage.Close();
            _host.ShowToast(L10n.Format("Uninstalling0", g.Name), NoticeKind.Working);
            try
            {
                await Uninstaller.UninstallAsync(g);
                _host.ShowToast(L10n.Format("Text0WasUninstalled", g.Name));
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Uninstall] {g.Key} failed: {ex}");
                _host.ShowToast(L10n.Format("CouldnTUninstall01", g.Name, ex.Message), NoticeKind.Error);
            }
            finally { _uninstalling = null; }
            StorageService.ForgetDrives();
            _settings.Active?.Rebuild();
        }

        /// <summary>
        /// Rename a game (every installed copy of it). Kept across library refreshes. Store games keep their art, which is
        /// found by the store's name or ID; a game you added yourself looks for art under its new name.
        /// </summary>
        private void OpenRename(Game g)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var copies = _libraryFeed.EntryFor(g).Games.ToList();
            if (!copies.Contains(g)) copies.Add(g);
            var storeName = g.StoreName ?? g.Name;
            var box = new TextBox
            {
                Text = g.Name,
                PlaceholderText = storeName,
                FontSize = TypeRamp.TitleSmall,
                MaxLength = 120,
                Margin = new Thickness(0, 0, 0, 16),
                IsSpellCheckEnabled = false,
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Enter || e.KeyStatus.WasKeyDown) return; // not the Enter still held from opening this
                e.Handled = true;
                SaveRename(copies, box.Text);
            };
            var p = new PadPanel(PanelSide.Right, L10n.Get("Rename"), g.Name, 440) { Extra = box.StartsTyping() };
            p.Closed += OnScreenKeyboard.Hide;
            var rows = new List<PadRow>
            {
                new PadRow { Label = L10n.Get("TypeAName"), Detail = L10n.Get("TapTheBoxToBringUpTheTouchKeyboard"), Glyph = "\uE765", Invoke = () => { box.Focus(FocusState.Programmatic); box.SelectAll(); OnScreenKeyboard.Show(); } },
                new PadRow { Label = L10n.Get("Save"), Glyph = "\uE74E", Invoke = () => SaveRename(copies, box.Text) },
            };
            if (copies.Any(GameNames.IsRenamed))
                rows.Add(new PadRow { Label = L10n.Get("ResetToDefault"), Detail = storeName, Glyph = "\uE777", Invoke = () => SaveRename(copies, null) });
            rows.Add(new PadRow { Label = L10n.Get("Cancel"), Glyph = "\uE711", Invoke = () => p.Back?.Invoke() });
            p.List.SetRows(rows);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>Hide a game (every installed copy of it) or an app, or show it again.</summary>
        private void SetHidden(Game g, bool hidden)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var copies = g.IsApp ? new List<Game> { g } : _libraryFeed.EntryFor(g).Games.ToList();
            if (!copies.Contains(g)) copies.Add(g);
            if (hidden) _gamePage.Close();
            _host.CloseAllPanels();
            LibraryService.SetHidden(copies, hidden);
            _homeSurface.ForgetHeroArt();
            _host.Rebuild();
            _host.ShowToast(hidden ? L10n.Format("Hid0FindItUnderLibraryHidden", g.Name) : L10n.Format("0IsBackInYourLibrary", g.Name));
        }

        private void SaveRename(List<Game> copies, string? name)
        {
            name = name?.Trim();
            var before = copies[0].Name;
            LibraryService.Rename(copies, string.IsNullOrEmpty(name) ? null : name);
            foreach (var c in copies.Where(c => c.Source is GameSource.Manual or GameSource.Emulated)) ArtworkService.Forget(c); // its art follows its name
            _host.CloseAllPanels();
            _homeSurface.ForgetHeroArt();
            _host.Rebuild();
            _gamePage.Renamed(copies);
            var after = copies[0].Name;
            _host.ShowToast(after == before ? L10n.Get("NameUnchanged") : GameNames.IsRenamed(copies[0]) ? L10n.Format("RenamedTo0", after) : L10n.Format("BackTo0", after));
        }

        /// <summary>The account a Steam game starts with, as ≡ Options shows it: its name, or "Any account".</summary>
        private static string SteamAccountName(Game g) =>
            SteamAccountSwitch.ChosenFor(g) is string id
                ? SteamAccountSwitch.Accounts().FirstOrDefault(a => a.SteamId == id)?.Shown ?? L10n.Get("SteamAccountForgottenShort")
                : L10n.Get("SteamAccountAny");

        /// <summary>
        /// The Steam account a game starts with: any (whichever Steam is signed in to), or one Steam remembers. One not
        /// saved with Remember me can't be picked, and says why. Steam switches as the game starts (SteamAccountSwitch).
        /// </summary>
        private void OpenSteamAccount(Game g)
        {
            var options = (PadPanel)_host.TopPanel!;
            var chosen = SteamAccountSwitch.ChosenFor(g);
            var p = new PadPanel(PanelSide.Right, L10n.Get("SteamAccount"), g.Name, 440);
            void Pick(string? id)
            {
                if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                SteamAccountSwitch.Choose(g, id);
                p.Back?.Invoke();
                options.List.RefreshValues();
            }
            const string Ticked = "\uE73E";
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("SteamAccountAny"), Detail = L10n.Get("SteamAccountAnyDescription"),
                    Glyph = chosen == null ? Ticked : "\uE716", Invoke = () => Pick(null) },
            };
            var accounts = SteamAccountSwitch.Accounts();
            foreach (var account in accounts)
            {
                bool usable = account.Remembered;
                rows.Add(new PadRow
                {
                    Label = account.Shown,
                    Detail = usable ? account.AccountName : L10n.Get("SteamAccountNotRemembered"),
                    Glyph = account.SteamId == chosen ? Ticked : "\uE77B",
                    Enabled = usable,
                    Invoke = () => Pick(account.SteamId),
                });
            }
            int selected = chosen == null ? 0 : Math.Max(0, accounts.ToList().FindIndex(a => a.SteamId == chosen) + 1);
            p.List.SetRows(rows, selected);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        private static string BehindScarlettName(BehindScarlettChoice choice) => choice switch
        {
            BehindScarlettChoice.Freeze => L10n.Get("BehindScarlettFreeze"),
            BehindScarlettChoice.PressEsc => L10n.Get("BehindScarlettEsc"),
            BehindScarlettChoice.KeepRunning => L10n.Get("BehindScarlettRun"),
            _ => L10n.Get("BehindScarlettNormal"),
        };

        /// <summary>
        /// What the game does while the menu or Scarlett is in front of it (BehindScarlettRules). Freeze says why when the
        /// game can't be frozen (anti-cheat): it then does as Use normal.
        /// </summary>
        private void OpenBehindScarlett(Game g)
        {
            var options = (PadPanel)_host.TopPanel!;
            var chosen = BehindScarlett.For(g);
            var p = new PadPanel(PanelSide.Right, L10n.Get("WhenScarlettIsOpen"), g.Name, 440);
            PadRow Row(BehindScarlettChoice choice, string glyph, string detail) => new()
            {
                Label = BehindScarlettName(choice),
                Detail = detail,
                Glyph = choice == chosen ? "\uE73E" : glyph,
                Invoke = () =>
                {
                    if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                    BehindScarlett.Choose(g, choice);
                    p.Back?.Invoke();
                    options.List.RefreshValues();
                },
            };
            var rows = new[]
            {
                Row(BehindScarlettChoice.Normal, "\uE713", L10n.Format("BehindScarlettNormalDetail0", L10n.Get("PauseWhenTheMenuOpens"))),
                Row(BehindScarlettChoice.Freeze, "\uE769", QuickResume.Blocker(g) is { } blocker
                    ? L10n.Format("BehindScarlettFreezeBlocked0", blocker) : L10n.Get("BehindScarlettFreezeDetail")),
                Row(BehindScarlettChoice.PressEsc, "\uE765", L10n.Get("BehindScarlettEscDetail")),
                Row(BehindScarlettChoice.KeepRunning, "\uE768", BehindScarlett.IsStreaming(g)
                    ? L10n.Get("BehindScarlettRunStreamingDetail") : L10n.Get("BehindScarlettRunDetail")),
            };
            p.List.SetRows(rows, (int)chosen);
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        /// <summary>The game's own choice about updates by themselves, in words.</summary>
        private static string AutoUpdateName(bool? own) =>
            L10n.Get(own switch { true => "AutoUpdateAlways", false => "AutoUpdateNever", _ => "GamePresetUseNormal" });

        /// <summary>≡ Options → Automatic updates: as Settings says, always or never.</summary>
        private void OpenAutoUpdate(Game g)
        {
            var options = (PadPanel)_host.TopPanel!;
            bool? chosen = GameUpdates.OwnChoice(g);
            var p = new PadPanel(PanelSide.Right, L10n.Get("AutomaticUpdates"), g.Name, 440);
            PadRow Row(bool? own, string glyph, string detail) => new()
            {
                Label = AutoUpdateName(own),
                Detail = L10n.Get(detail),
                Glyph = own == chosen ? "\uE73E" : glyph,
                Invoke = () =>
                {
                    if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                    GameUpdates.Choose(g, own);
                    p.Back?.Invoke();
                    options.List.RefreshValues();
                },
            };
            p.List.SetRows(new[]
            {
                Row(null, "\uE713", !SettingsStore.Data.AutomaticGameUpdates ? "AutoUpdateNormalOff" : g.Source == GameSource.Steam ? "AutoUpdateNormalOnSteam" : "AutoUpdateNormalOn"),
                Row(true, "\uE896", "AutoUpdateAlwaysDetail"),
                Row(false, "\uE711", g.Source == GameSource.Steam ? "AutoUpdateNeverSteamDetail" : "AutoUpdateNeverDetail"),
            }, chosen switch { null => 0, true => 1, false => 2 });
            p.SetHints(("A", L10n.Get("Select")), ("B", L10n.Get("Back")));
            _host.OpenPanel(p);
        }

        private void EditLaunchOptions(Game game)
        {
            var panel = (PadPanel)_host.TopPanel!;
            _textEntry.Edit(L10n.Get("LaunchOptions"), L10n.Get("LaunchOptionsHint"), GameLaunchOptions.Get(game), value =>
            {
                GameLaunchOptions.Set(game, value);
                panel.List.RefreshValues();
            });
        }
    }
}
