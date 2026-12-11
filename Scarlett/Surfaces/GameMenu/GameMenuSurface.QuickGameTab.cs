using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The card's Game tab (Quick access, beside a game or app and over Home): beside a game, the full menu's Game tab laid
    /// out for a narrow column, doing what it does with the same commands, questions and messages (MenuGoHome's Quick
    /// access form, MenuSuspend, MenuAskClose, MenuSwitchTo, AskKillSuspended); everywhere, what is open and what was
    /// played lately. Its sections are the model's (GameMenuEntries.Sections), each drawn by a part built on its own and
    /// knowing nothing of the others' insides (as docs/layout-renderer.md cuts a screen into parts): the header (what it
    /// is over), the actions (the Resume bar, then a tile for each other button the model offers), the Resume list (running and
    /// suspended games and apps, with the memory the suspended ones hold), Recent, and over Home a line while both lists
    /// are empty; the two lists share a heading part and a row part. Built only while the tab shows, with no timer of its
    /// own: the header's status line is the menu's, kept current by its state, and the lists are read from what Scarlett
    /// already knows (PowerService's scan, Quick Resume, the library).
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        /// <summary>A Game tab button's icon and name, by its ID: the full menu's tiles and Quick access's draw it the same.</summary>
        private static (string Glyph, string Label) GameActionLook(string id) => id switch
        {
            GameMenuViewModel.Home => ("", L10n.Get("Home")),
            GameMenuViewModel.BackToScarlett => ("", L10n.Get("BackToScarlett")), // Home's icon: it stands where Home does
            GameMenuViewModel.Suspend => ("", L10n.Get("Suspend")),
            GameMenuViewModel.CloseGame => ("", L10n.Get("CloseGame")),
            _ => ("", L10n.Get("Resume")),
        };

        /// <summary>The library app Quick access is over, when it is over one rather than a library game (OpenQuickMenu).</summary>
        private Game? _menuApp;
        /// <summary>The name of the program Quick access is over when it is in neither list (null: not known).</summary>
        private string? _menuProgramName;
        /// <summary>Games and apps closed from the Resume list while the card is open: left out until their processes are seen gone.</summary>
        private readonly HashSet<string> _quickClosed = new();
        /// <summary>The words of the Resume heading's "X  …" hint, which say what X does on the row with the cursor.</summary>
        private TextBlock? _menuCloseHintLabel;

        /// <summary>The library games and apps running now, for the model's Resume list (GameMenuViewModel.OpenNow).</summary>
        private IEnumerable<QuickRow> QuickRunningRows() =>
            PowerService.RunningGames().Concat(PowerService.RunningApps())
                .Where(g => !_quickClosed.Contains(g.Key))
                .Select(g => new QuickRow(g.Key, g.Name, g.IsApp ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.Running, null));

        /// <summary>
        /// The library's games and apps that have been played, with when, for the model's Recent list
        /// (GameMenuViewModel.Recent). Home's Jump back in (LibraryService.Recent, games only) is left as it is.
        /// </summary>
        private static IEnumerable<QuickRow> QuickPlayedRows() =>
            LibraryService.Games.Concat(LibraryService.Apps)
                .Where(g => g.LastPlayed > 0)
                .Select(g => new QuickRow(g.Key, g.Name, g.IsApp ? QuickRowKind.App : QuickRowKind.Game, QuickRowState.None,
                    DateTimeOffset.FromUnixTimeSeconds(g.LastPlayed).LocalDateTime));

        /// <summary>The library app <paramref name="window"/> belongs to, if it is one (not a game: GameForForegroundProcess has said no).</summary>
        private static Game? QuickMenuAppIn(IntPtr window) =>
            PowerService.GameOrAppForForegroundProcess(DesktopControlsService.WindowProcessId(window)) is { IsApp: true } app ? app : null;

        /// <summary>
        /// The Game tab on the card: the sections the model lists (GameMenuEntries.Sections: header, actions, the Resume list,
        /// Recent; over Home the lists alone, or the empty line), one under the other across the card's list width, each
        /// drawn by its part, scrolling when they don't fit. The cursor starts on the first thing: Resume beside a game,
        /// the first row of the first list with one over Home. Down goes through the action tiles, the Resume list's rows,
        /// Recent's rows, then the Full menu row.
        /// </summary>
        private void BuildQuickGameTab()
        {
            var column = new StackPanel
            {
                Spacing = BoardCardGap, Width = MenuListWidth, HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0, SettingsTopPad, 0, SidebarInset),
            };
            _menuList = column; // follows the sidebar's width (FitMenuList)
            _menuCloseHintLabel = null;
            // Each row's game or app, by key, looked up once for the tab.
            var library = new Dictionary<string, Game>();
            foreach (var g in LibraryService.Games.Concat(LibraryService.Apps)) library.TryAdd(g.Key, g);
            // The lists, read once for the tab (each asks which library games and apps run), after what ended outside
            // Scarlett since it last looked is dropped (no timer: checked here, as the tab is built).
            HomeFeed.ConfirmOpen();
            var lists = new QuickLists(_model.OpenNowRows());
            lists = lists with { Recent = _model.RecentRows(lists.Open), Apps = _model.AppRows(lists.Open) };
            foreach (var section in _model.SectionsWith(lists.Empty))
                if (QuickGameSection(section, lists, library) is { } part) column.Children.Add(part);
            _menuBody!.Children.Add(new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        }

        /// <summary>The Game tab's lists as the model gives them, read once for one build of the tab.</summary>
        private sealed record QuickLists(List<QuickRow> Open)
        {
            public List<QuickRow> Recent { get; init; } = new();
            public List<QuickRow> Apps { get; init; } = new();
            public bool Empty => Open.Count == 0 && Recent.Count == 0 && Apps.Count == 0;
        }

        /// <summary>A section of the Game tab, by its ID; null for one with nothing to show (an empty list) or not known here.</summary>
        private FrameworkElement? QuickGameSection(string id, QuickLists lists, IReadOnlyDictionary<string, Game> library) => id switch
        {
            GameMenuViewModel.HeaderSection => QuickGameHeader(),
            GameMenuViewModel.ActionsSection => QuickGameActions(),
            GameMenuViewModel.OpenNowSection => QuickOpenNowList(lists.Open, library),
            GameMenuViewModel.RecentSection => QuickRecentList(lists.Recent, library),
            GameMenuViewModel.AppsSection => QuickAppsRow(lists.Apps, library),
            GameMenuViewModel.EmptySection => QuickListsEmpty(),
            _ => null,
        };

        /// <summary>
        /// The empty part over Home, while nothing is open and nothing was played lately: one muted line saying the lists
        /// fill up. It takes no cursor.
        /// </summary>
        private static FrameworkElement QuickListsEmpty() => new TextBlock
        {
            Text = L10n.Get("QuickAccessListsEmpty"), FontSize = TypeRamp.Body, Foreground = Paint(MenuMuted), TextWrapping = TextWrapping.WrapWholeWords,
            Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0),
        };

        /// <summary>
        /// The header part: the art of the game or library app in front across the sidebar with its name and status line
        /// over the art's darkened foot (QuickGameBanner), or just the two lines where there is no art to show (what is
        /// in front isn't in the library, or its art isn't on disk); outside the library the title is the program's name
        /// ("Not a game in your library" when it has none), and "Desktop" over the bare desktop (GameMenuSurface.DesktopMode.cs). The status line, running · playing for · FPS, is kept current
        /// by ApplyMenuState.
        /// </summary>
        private FrameworkElement QuickGameHeader()
        {
            var front = _menuGame ?? _menuApp;
            string? art = front is { } game ? game.LocalHero ?? game.LocalLandscape ?? game.LocalCover : null;
            bool banner = art != null && ClipSheet.ArtBrush(art, QuickBannerPixels) != null;
            var title = new TextBlock
            {
                Text = front?.Name ?? (_menuDesktopHeader ? L10n.Get("QuickAccessDesktop") : _menuProgramName ?? L10n.Get("QuickAccessNoGame")), FontSize = banner ? TypeRamp.Title : TypeRamp.TitleLarge, FontWeight = TypeRamp.DisplayWeight,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.WrapWholeWords,
            };
            var status = new TextBlock { FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextBody), Text = MenuStatusLine(), TextTrimming = TextTrimming.CharacterEllipsis };
            _menuLiveStatus = status;
            var words = new StackPanel { Spacing = Shape.RingGap, Children = { title, status } };
            if (banner) return QuickGameBanner(art!, words);
            words.Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0);
            return words;
        }

        // The banner's art is decoded for the sidebar at its widest, at twice the units for a sharp picture on a dense screen.
        private static int QuickBannerPixels => (int)(SidebarMaxWidth * 2);

        /// <summary>
        /// The banner part: <paramref name="art"/> filling a rounded card, darkened towards its foot so
        /// <paramref name="words"/> read over any picture, with the tiles' hairline edge.
        /// </summary>
        private static Border QuickGameBanner(string art, FrameworkElement words)
        {
            var shade = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(0), Offset = 0 });
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(Theming.Opacity.Half), Offset = 0.6 });
            shade.GradientStops.Add(new GradientStop { Color = Palette.ShadeAt(Theming.Opacity.Badge), Offset = 1 });
            words.VerticalAlignment = VerticalAlignment.Bottom;
            return new Border
            {
                Height = Metrics.GameMenu.QuickBannerHeight, CornerRadius = Shape.CornerXL, Background = ClipSheet.ArtBrush(art, QuickBannerPixels),
                BorderBrush = Paint(MenuTileEdge), BorderThickness = new Thickness(1),
                // The shade is a child with the card's corners, so it stays inside them.
                Child = new Border { CornerRadius = Shape.CornerXL, Background = shade, Padding = new Thickness(CardPadX, 0, CardPadX, Shape.RadiusMedium), Child = words },
            };
        }

        /// <summary>
        /// The actions part: Resume across the top (A closes the sidebar and the game is in front again), then the model's
        /// other buttons as tiles side by side (Home, Suspend and Close game over a library game; Home and Close over a
        /// library app; Home alone otherwise).
        /// </summary>
        private FrameworkElement QuickGameActions()
        {
            var actions = _model.Actions;
            var tiles = actions.Where(id => id != GameMenuViewModel.Resume).ToList();
            var grid = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < Math.Max(1, tiles.Count); c++) grid.ColumnDefinitions.Add(new ColumnDefinition());

            if (actions.Contains(GameMenuViewModel.Resume))
            {
                var dark = Paint(Palette.TextOnAccent);
                var resume = new Border
                {
                    Height = ResumeHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(CardPadX, 0, CardPadX, 0), Background = Palette.AccentBrush,
                    Child = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = QuickTileGap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            // A PlayStation pad's cross comes as a picture: the black one where this button's ink is dark.
                            KeyGlyph("A", dark, dark: Palette.TextOnAccent.R + Palette.TextOnAccent.G + Palette.TextOnAccent.B < 384),
                            new TextBlock { Text = L10n.Get("Resume"), FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, Foreground = dark, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                };
                Grid.SetColumnSpan(resume, Math.Max(1, tiles.Count));
                grid.Children.Add(resume);
                AddItem(resume, 0, 0, () => _model.Run(GameMenuViewModel.Resume));
            }

            for (int i = 0; i < tiles.Count; i++)
            {
                var id = tiles[i];
                var (glyph, label) = GameActionLook(id);
                if (id == GameMenuViewModel.CloseGame && _menuGame == null) label = L10n.Get("Close"); // over a library app
                var tile = new Border
                {
                    Height = QuickTileHeight, CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusMedium), Background = TileFill,
                    Child = new StackPanel
                    {
                        Spacing = Shape.RadiusSmall, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = glyph, FontSize = TypeRamp.Title, HorizontalAlignment = HorizontalAlignment.Center },
                            new TextBlock { Text = label, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                };
                Grid.SetRow(tile, 1);
                Grid.SetColumn(tile, i);
                grid.Children.Add(tile);
                AddItem(tile, 1, i, () => _model.Run(id)).Idle = Paint(MenuTileEdge);
            }
            return grid;
        }

        /// <summary>
        /// A list's heading part ("OPEN NOW", "RECENT"), in the cards' heading style, with an "X  …" hint at its right
        /// when <paramref name="closeHint"/> (shown while the cursor is on a row X closes, saying what X does there).
        /// </summary>
        private FrameworkElement QuickListHeading(string title, bool closeHint)
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing,
                Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!closeHint) return head;
            var label = new TextBlock { Text = L10n.Get("CloseSuspendedGame"), FontSize = TypeRamp.Label, Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Center };
            var hint = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = Shape.RadiusSmall, Visibility = Visibility.Collapsed,
                Children = { PadPanel.Glyph("X"), label },
            };
            Grid.SetColumn(hint, 1);
            head.Children.Add(hint);
            _menuCloseHint = hint;
            _menuCloseHintLabel = label;
            return head;
        }

        /// <summary>
        /// The Resume list part: its heading, a row for each library game or app open now besides the one in front (every one
        /// over Home; the model's order: running ones by name, then suspended ones, latest first), and the memory the
        /// suspended games hold. A on a running row brings it to the front (QuickSwitchToRunning); on a suspended one it is
        /// resumed as the full menu's Switch to does, behind the resume screen (MenuSwitchTo); either way the game in front
        /// (over Home: the one running behind Home) is suspended first when the setting says so. X closes it after a
        /// question: a suspended game with the full menu's (AskKillSuspended), a running one with Close game's
        /// (AskCloseRunning). Y is Full menu beside a game. Nothing when nothing else is open.
        /// </summary>
        private FrameworkElement? QuickOpenNowList(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var list = new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(L10n.Get("Resume"), closeHint: true) } };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var game);
                var el = QuickListRow(row, game, compact: false);
                list.Children.Add(el);
                var key = row.Id;
                MenuItem item;
                if (row.State == QuickRowState.Suspended)
                {
                    item = AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.SwitchTo, key));
                    if (QuickResume.Games.FirstOrDefault(x => x.Key == key) is { } frozen)
                    {
                        item.X = () => AskKillSuspended(frozen);
                        item.XLabel = L10n.Get("CloseSuspendedGame");
                    }
                }
                else
                {
                    item = AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.SwitchToRunning, key));
                    if (game != null)
                    {
                        item.X = () => AskCloseRunning(game);
                        item.XLabel = L10n.Get(game.IsApp ? "Close" : "CloseGame");
                    }
                }
                item.Idle = Paint(MenuTileEdge);
            }

            long held = QuickResume.Games.Sum(x => x.CommitBytes);
            if (held > 0 && rows.Any(r => r.State == QuickRowState.Suspended))
                list.Children.Add(new TextBlock
                {
                    Text = L10n.Format("Text000GBHeldBySuspendedGames", held / 1073741824.0),
                    FontSize = TypeRamp.BodySmall, Foreground = Paint(MenuMuted), Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0),
                });
            return list;
        }

        /// <summary>
        /// The Recent part: its heading and a compact row for each library game or app played lately that isn't open
        /// (the model's: newest first, at most GameMenuViewModel.RecentCap, none hidden in the library). A starts it
        /// (QuickStartRecent). No X. Nothing when there is nothing to list.
        /// </summary>
        private FrameworkElement? QuickRecentList(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var list = new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(L10n.Get("QuickAccessRecent"), closeHint: false) } };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var game);
                var el = QuickListRow(row, game, compact: true);
                list.Children.Add(el);
                var key = row.Id;
                AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.StartRecent, key)).Idle = Paint(MenuTileEdge);
            }
            return list;
        }

        /// <summary>
        /// The Apps row part: the library's apps used lately that aren't open, side by side under their heading, the
        /// latest first, scrolling sideways when they don't fit. A starts one at once, as a Recent row does. Null with
        /// no rows.
        /// </summary>
        private FrameworkElement? QuickAppsRow(List<QuickRow> rows, IReadOnlyDictionary<string, Game> library)
        {
            if (rows.Count == 0) return null;
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = QuickTileGap };
            foreach (var row in rows)
            {
                library.TryGetValue(row.Id, out var app);
                var el = QuickAppTile(row, app);
                strip.Children.Add(el);
                var key = row.Id;
                // No outline at rest: the icon stands on its own; the focus ring still comes with the cursor.
                AddItem(el, _menuItems.Count, 0, () => _model.Run(GameMenuViewModel.StartRecent, key));
            }
            var scroller = new ScrollViewer
            {
                Content = strip, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            return new StackPanel { Spacing = QuickTileGap, Children = { QuickListHeading(L10n.Get("Apps"), closeHint: false), scroller } };
        }

        /// <summary>
        /// A tile of the Apps row: the app's bare icon (QuickAppIcon) with its name under it on one line, on no fill of its
        /// own (clear, so all of it takes a tap). No "Last played" line: it is an app.
        /// </summary>
        private Border QuickAppTile(QuickRow row, Game? app)
        {
            var icon = QuickAppIcon(app, Metrics.GameMenu.QuickAppIconSize, TypeRamp.Title);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            var name = new TextBlock
            {
                Text = row.Name, FontSize = TypeRamp.Label, Width = Metrics.GameMenu.QuickAppTileWidth, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            return new Border
            {
                CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusSmall), Background = Paint(Palette.Clear),
                Child = new StackPanel { Spacing = Shape.RingGap, Children = { icon, name } },
            };
        }

        /// <summary>
        /// An app's bare icon part, <paramref name="size"/> units square: the app mark (<paramref name="markSize"/>) until
        /// the icon is there, read from Scarlett's copy (ArtworkService, ArtKind.Icon) without holding up the card, or for
        /// good when the app has none. No plate behind either.
        /// </summary>
        private static Grid QuickAppIcon(Game? app, double size, double markSize)
        {
            var mark = new FontIcon { Glyph = "\uECAA" /* AppIconDefault */, FontSize = markSize, Foreground = Paint(MenuMuted) };
            var picture = new Border { Width = size, Height = size };
            if (app != null) _ = FillAppIconAsync(picture, mark, app);
            return new Grid { Width = size, Height = size, Children = { mark, picture } };
        }

        // An app's icon is decoded at twice its largest size on the card, for a sharp picture on a dense screen.
        private static int QuickAppIconPixels => (int)Math.Ceiling(Metrics.GameMenu.QuickAppIconSize * 2);

        /// <summary>Puts the app's icon on <paramref name="picture"/> once it is read, in place of <paramref name="mark"/>.</summary>
        private static async Task FillAppIconAsync(Border picture, UIElement mark, Game app)
        {
            try
            {
                var path = await ArtworkService.GetAsync(app, ArtKind.Icon);
                if (path == null || ClipSheet.ArtBrush(path, QuickAppIconPixels) is not { } brush) return;
                picture.Background = brush;
                mark.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { DebugLogger.Log("[GameMenu] app icon failed: " + ex.Message); }
        }

        /// <summary>The width of a row's picture part: 16:9 at <paramref name="height"/>.</summary>
        private static double QuickPictureWidth(double height) => Math.Round(height * 16 / 9);

        /// <summary>
        /// A row's picture part: the game's art at <paramref name="height"/> (16:9) over a placeholder with the game mark,
        /// which shows while there is no art (it is fetched when the library has none on disk). An app's is its bare icon
        /// (QuickAppIcon) centred in the same width, so the rows' words line up.
        /// </summary>
        private Grid QuickRowPicture(Game? game, double height, CornerRadius corners, double markSize)
        {
            if (game is { IsApp: true })
            {
                var icon = QuickAppIcon(game, Math.Min(height, Metrics.GameMenu.QuickAppIconSize), markSize);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                return new Grid { Width = QuickPictureWidth(height), Height = height, Children = { icon } };
            }
            string? art = game?.LocalLandscape ?? game?.LocalHero ?? game?.LocalCover;
            var thumb = new Border
            {
                Height = height, Width = QuickPictureWidth(height), CornerRadius = corners,
                Background = art != null ? ClipSheet.ArtBrush(art) : null,
            };
            if (art == null && game != null) _ = FillCardArtAsync(thumb, game);
            return new Grid
            {
                Children =
                {
                    new Border
                    {
                        CornerRadius = corners, Background = Paint(Palette.LightAt(Theming.Opacity.Subtle)),
                        Child = new FontIcon { Glyph = "\uE7FC" /* Game */, FontSize = markSize, Foreground = Paint(MenuMuted) },
                    },
                    thumb,
                },
            };
        }

        /// <summary>
        /// One game or app in Quick access's lists: its picture (the art on disk, or Scarlett's copy, as the shelf's cards
        /// get it; a game mark under it until there is one), its name and a line under it ("Running", "Suspended 5 min
        /// ago", "Last played …"), and on a Resume list row a round mark at its end, in the colours Home marks a running and
        /// a suspended game with. <paramref name="compact"/> (Recent): a smaller picture, the name in regular weight, no
        /// mark and less padding. No gameplay clips: a still picture, so nothing plays beside the game.
        /// </summary>
        private Border QuickListRow(QuickRow row, Game? game, bool compact)
        {
            var picture = QuickRowPicture(game, compact ? Metrics.GameMenu.QuickRecentThumbHeight : ResumeHeight,
                compact ? Shape.CornerMedium : Shape.CornerLarge, compact ? TypeRamp.Body : TypeRamp.Title);

            string line = row.State switch
            {
                QuickRowState.Running => L10n.Get("Running"),
                QuickRowState.Suspended => L10n.Format("Suspended0Ago", Duration(DateTime.Now - (row.At ?? DateTime.Now))),
                _ => row.At is DateTime at ? L10n.Get("LastPlayed2") + RelativeTime.Ago(new DateTimeOffset(at).ToUnixTimeSeconds()) : "",
            };
            var words = new StackPanel
            {
                Spacing = compact ? 0 : Shape.RingGap, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock
                    {
                        Text = row.Name, FontSize = compact ? TypeRamp.Body : TypeRamp.BodyLarge, FontWeight = compact ? TypeRamp.Regular : TypeRamp.Bold,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                    new TextBlock { Text = line, FontSize = TypeRamp.Label, Foreground = Paint(MenuMuted), TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            var g = new Grid { ColumnSpacing = QuickTileGap };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(picture);
            Grid.SetColumn(words, 1);
            g.Children.Add(words);
            if (!compact && row.State != QuickRowState.None)
            {
                // Home's marks: its running game's line is in the accent, a suspended one's in the secondary text colour.
                var mark = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = Metrics.GameMenu.QuickStateMarkSize, Height = Metrics.GameMenu.QuickStateMarkSize, VerticalAlignment = VerticalAlignment.Center,
                    Fill = row.State == QuickRowState.Running ? Palette.AccentBrush : Paint(Palette.TextSecondary),
                    Margin = new Thickness(0, 0, Shape.RadiusSmall, 0),
                };
                Grid.SetColumn(mark, 2);
                g.Children.Add(mark);
            }
            return new Border
            {
                CornerRadius = Shape.CornerXL, Padding = new Thickness(compact ? Shape.RadiusSmall : Shape.RadiusMedium), Background = TileFill, Child = g,
            };
        }

        /// <summary>
        /// X on a running row of the Resume list: Close game's question (Close &lt;name&gt;?, it closes at once and unsaved work is
        /// lost), then the game or app is force closed as Close game closes the one in front (GameSession.ForceClose,
        /// every process of it), the list is drawn again without it, and the card stays open.
        /// </summary>
        private void AskCloseRunning(Game g) =>
            AskInMenu(L10n.Format("Close0", g.Name), L10n.Get(g.IsApp ? "QuickAccessAppClosesRightAway" : "TheGameClosesRightAwayAnythingSince"),
                L10n.Get(g.IsApp ? "Close" : "CloseGame"), () =>
                {
                    GameSession.ForceClose(g);
                    _quickClosed.Add(g.Key); // the scan sees it gone only later
                    ShowToast(L10n.Format("0Closed", g.Name));
                    if (_menuOpen && _menuCard) FillMenuBody();
                }, Palette.Danger);

        /// <summary>
        /// A on a running row of the Resume list: the game in front is suspended first when Settings say so (as Switch to
        /// does), the focus is handed from the card's window to the other game's window while that still has it, the
        /// card closes, and the other game or app is brought to the front as Home's Return to game does
        /// (HomeFeed.ReturnToRunning). Over Home the menu closes and Home's Return to game does the rest. With no window to
        /// bring up (it closed since the list was drawn), it starts as a Recent row does (OpenNowRules.SwitchTo).
        /// </summary>
        private void QuickSwitchToRunning(string key)
        {
            if (!_menuOpen || !_menuCard || LibraryService.Games.Concat(LibraryService.Apps).FirstOrDefault(x => x.Key == key) is not { } next) return;
            if (!SuspendMenuGameForSwitch()) return;
            var window = GameSession.MainWindow(next);
            if (!OpenNowRules.SwitchTo(window != IntPtr.Zero))
            {
                // The game in front is suspended already (when Settings say so): starting it asks nothing more of it.
                DebugLogger.Log($"[QuickMenu] {next.Name} has no window any more: starting it");
                QuickStartRecent(key);
                return;
            }
            DebugLogger.Log($"[QuickMenu] switching to {next.Name}, running (window 0x{window.ToInt64():X}, over Home={_menuHome})");
            HandFocusFromMenuWindow(window);
            HideGameMenu();
            _homeFeed.ReturnToRunning(next);
        }

        /// <summary>
        /// A on a Recent row: the game in front is suspended first when Settings say so (otherwise it keeps running), the
        /// card closes at once (beside a game it hands the focus to Scarlett first, which comes to the front at Home), and
        /// the game or app starts with the normal launch flow, its page as the loading screen (IShellHost.StartGame,
        /// LaunchSurface.Launch, which suspends a game running behind Home first when the setting says so).
        /// </summary>
        private void QuickStartRecent(string key)
        {
            if (!_menuOpen || !_menuCard || LibraryService.Games.Concat(LibraryService.Apps).FirstOrDefault(x => x.Key == key) is not { } next) return;
            // The loading screen is Scarlett's: in desktop mode, Back to Scarlett first, and the game starts there.
            if (BackToScarlettFirst(DesktopCardAction.StartRecent, () => _host.StartGame(next))) return;
            if (!SuspendMenuGameForSwitch()) return;
            DebugLogger.Log($"[QuickMenu] starting {next.Name} from Recent (over Home={_menuHome})");
            LeaveCardForScarlett();
            _host.StartGame(next);
        }

        /// <summary>
        /// The card closes for one of Scarlett's own screens: over Home at once, where Scarlett is in front already (and
        /// nothing of the menu is left under a loading screen); beside a game or app as Home does from the menu (the focus
        /// handed to Scarlett while the card's window has it, Scarlett at Home in front).
        /// </summary>
        private void LeaveCardForScarlett()
        {
            if (_menuHome) HideGameMenu();
            else ReturnHomeFromGameMenu();
        }
    }
}
