using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Library tab: a rail of collections (games, emulated games, apps, hidden) with Achievements and Downloads among
    /// them, beside a grid of tiles with a search bar and Sort and filter above it, or Downloads' list of downloads. The view for
    /// <see cref="LibraryViewModel"/>; the titles come from <see cref="LibraryFeed"/>. The game page, panels and the
    /// achievements a tile opens are the shell's, reached through <see cref="IShellHost"/>.
    /// </summary>
    internal sealed class LibrarySurface : ISurface, ISearchable, IArtSurface, IRailSurface, IOptionsSurface, IWarmSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>Its grid, the search bar above it (hidden in Downloads) and the rail of sections on its left, as its layout names them.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Library layout draws itself (a list or carousel of its tiles); null under Scarlett Default.</summary>
        private readonly DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private static double RailRow => Metrics.LibraryRail.Row;
        private static double RailGap => Metrics.LibraryRail.Gap;
        private static double RailHeader => Metrics.LibraryRail.Header;

        private readonly IShellHost _host;
        private readonly LibraryFeed _feed;
        private readonly LibraryViewModel _model;
        private readonly Grid _view;
        private readonly StackPanel _rail;
        private readonly Border _railIndicator;
        private readonly TextBlock _count;
        private readonly CatalogSearchBar _search;
        private readonly FrameworkElement _sortHint;
        private readonly TextBlock _sortText;
        private readonly CoverGrid _grid;
        private readonly FrameworkElement _downloadsScroll;
        private readonly StackPanel _downloadsList;
        private readonly Dictionary<GameSource, StoreIcon> _storeIcons = new();
        private List<FrameworkElement> _railRows = new();
        private bool _dirty = true;
        /// <summary>The cells the grid is laid out in now (CoverGrid.xaml starts with cover cells).</summary>
        private GridCells _cells = GridCells.Covers;

        /// <summary>The grid's cells: covers, squares (Emulated's cartridges and cases), or icon tiles (a collection drawn as icons).</summary>
        private enum GridCells { Covers, Squares, Icons }

        /// <param name="registry">Where the built-in collections are registered (library.collection) and the rail is read from.</param>
        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout: the rail on the left and the grid or Downloads on the right.</param>
        /// <param name="rail">The rail's rows; <paramref name="railIndicator"/> glides to the picked one.</param>
        /// <param name="count">The line above the grid: how many games, and the store they're narrowed to.</param>
        /// <param name="sortHint">X Sort and filter, with <paramref name="sortText"/> saying how the games are sorted.</param>
        /// <param name="downloadsScroll">Downloads' list, shown in the grid's place, with its rows in <paramref name="downloadsList"/>.</param>
        /// <param name="arrange">
        /// Arranges the view from the Library's layout (the start's theme's own, or Scarlett Default's <c>library.json</c>,
        /// or its last resort) with the Library's model; returns the drawing, whose regions the cursor moves between.
        /// Called once the model is made, before anything else uses the view's pieces.
        /// </param>
        public LibrarySurface(IShellHost host, LibraryFeed feed, ContributionRegistry registry, Grid view, StackPanel rail, Border railIndicator, TextBlock count,
            CatalogSearchBar search, FrameworkElement sortHint, TextBlock sortText, CoverGrid grid, FrameworkElement downloadsScroll,
            StackPanel downloadsList, Func<SurfaceModel, RenderedLayout?> arrange)
        {
            _host = host;
            _feed = feed;
            _view = view;
            _rail = rail;
            _railIndicator = railIndicator;
            _count = count;
            _search = search;
            _sortHint = sortHint;
            _sortText = sortText;
            _grid = grid;
            _grid.LogName = "library";
            _downloadsScroll = downloadsScroll;
            _downloadsList = downloadsList;
            LibraryCollections.Register(registry, ShellContributions.LibraryCollections, () => feed.Entries,
                () => LibraryService.Apps.Where(a => !LibraryService.IsHidden(a)), () => LibraryService.Hidden, PlayStats.SecondsPlayed,
                L10n.Get);
            _model = new LibraryViewModel(registry, ShellContributions.LibraryCollections, () => feed.Entries, () => LibraryService.Hidden,
                () => SettingsStore.Data.HidePlayStats ? null : AchievementGamesInLibrary(), () => DownloadManager.Jobs.Count,
                host.OpenEntry, host.OpenGame, host.OpenAchievements, host.OpenRecentUnlocks, host.OpenAddProgram, host.OpenAddEmulated);
            var drawn = arrange(_model);
            var layout = drawn?.Plan ?? LibraryLayout.LastResort();
            _drawn = DrawnRegions.Of(drawn);
            Focus = _drawn != null
                ? DrawnRegions.Focus(layout, _model, () => _drawn, id => id != ScreenRegions.Search || _search.Visibility == Visibility.Visible)
                : LibraryLayout.Focus(layout, () => _search.Visibility == Visibility.Visible);
            feed.OwnedChanged += Build;
            // Time played and achievements, turned on or off in Settings: the tiles and the Achievements section follow.
            HostEvents.Bus.Subscribe<SettingChanged>(e => { if (e.Setting == nameof(ScarlettSettingsData.HidePlayStats)) Build(); });

            railIndicator.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
            grid.Activated += item => _model.Run(LibraryViewModel.Open, item.Tag);
            search.Placeholder = L10n.Get("SearchLibrary");
            search.QueryChanged += () =>
            {
                _model.Run(LibraryViewModel.Search, _search.Query);
                Build();
            };
            search.ExitRequested += up => host.LeaveSearch(up);
            search.FocusChanged += host.RefreshFocus;
            sortHint.Tapped += (_, _) => { if (_model.HasSort) OpenSortAndFilter(); };
        }

        public string Id => "library";
        public FrameworkElement View => _view;

        public string? FocusId => InDownloads ? FocusedJob?.Item.Id : LibraryViewModel.TileKey(_grid.Current?.Tag);

        /// <summary>What's under the cursor, for ≡ Options: a game, an owned store copy, or a download's game.</summary>
        public object? OptionsItem => InDownloads ? FocusedJob?.Item : _grid.Current?.Tag is LibraryEntry le ? (object?)le.Primary ?? le.Owned.FirstOrDefault()
            : _grid.Current?.Tag is AchievementTile tile ? tile.Game : _grid.Current?.Tag;

        private bool InDownloads => _host.IsShowing(this) && _model.Section == LibraryViewModel.Downloads;

        /// <summary>Library → Achievements is in view (its tiles open a game's achievements rather than the game).</summary>
        private bool InAchievements => _host.IsShowing(this) && _model.Section == LibraryViewModel.Achievements;

        public void Activate() { }

        public void Deactivate() { }

        public void Warm()
        {
            if (!_dirty || !_host.LauncherIsActive || _host.IsShowing(this)) return;
            _dirty = false;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
            // Not on screen: as for a tab you have switched away from, what was decoded for it stays.
            _grid.SetActive(false, keepArtwork: true);
        }

        public bool HandleInput(PadButton b)
        {
            if (_drawn != null && _drawn.Input(_host, this, b)) return true;
            switch (b)
            {
                case PadButton.LT: StepSection(LibraryViewModel.PreviousSection); break;
                case PadButton.RT: StepSection(LibraryViewModel.NextSection); break;
                case PadButton.X when !InDownloads && _model.HasSort: OpenSortAndFilter(); break;
                case PadButton.Y when !InDownloads: _host.BeginSearch(); break;
                case PadButton.B when !InDownloads && _search.Query.Length > 0: _search.Clear(); break;
                case PadButton.B: _host.GoHome(); break;
                default:
                    // Up from the top reaches the search bar (the header in Downloads, where it hides); Left reaches the rail.
                    if (InDownloads) { if (!DownloadInput(b)) _host.Leave(b); }
                    else if (!_grid.Handle(b)) _host.Leave(b);
                    break;
            }
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (InDownloads)
            {
                hints.Add(("A", L10n.Get("PauseResume"))); hints.Add(("X", L10n.Get("Cancel")));
                hints.Add(("Y", FocusedJob is { } focusedJob && NeedsSpace(focusedJob) ? L10n.Get("FreeUpSpace") : L10n.Get("MoveUp")));
                hints.Add(("B", L10n.Get("Home")));
                return;
            }
            hints.Add(("A", L10n.Get(InAchievements ? "Select" : "Play")));
            if (_model.HasSort) hints.Add(("X", L10n.Get("SortAndFilter")));
            hints.Add(("Y", L10n.Get("Search"))); hints.Add(("B", L10n.Get(_search.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        public void RefreshFocus()
        {
            bool rail = _host.RailHasCursor(this);
            for (int i = 0; i < _railRows.Count; i++)
                SetRing(_railRows[i], rail && i == _model.Index);
            // One cursor: while the search bar has it, the grid's ring steps aside.
            _search.Selected = _host.SearchHasCursor(this);
            _grid.SetRingVisible(_host.CursorInContent);
            if (InDownloads) UpdateDownloadRows();
            _drawn?.ShowCursor(_host, this);
        }

        private static void SetRing(FrameworkElement el, bool on)
        {
            if (el is Grid g) g.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
            else if (el is Border b) b.BorderBrush = on ? Palette.FocusRingBrush : NoRing;
        }

        public void Present(bool browsing, bool launcher)
        {
            _grid.SetActive(browsing && !InDownloads, keepArtwork: launcher);
            if (browsing && _dirty) Build();
        }

        // ── Asked for by the shell ──────────────────────────────────────

        /// <summary>Lays the page out again now if it's in view, otherwise the next time it is.</summary>
        public void Build()
        {
            _dirty = true;
            if (!_host.IsShowing(this)) _host.WarmSoon(this);
            if (!_host.IsShowing(this) || !_host.LauncherIsActive || _host.PageOrMenuOpen) return;
            _dirty = false;
            try { BuildCore(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH/library] {ex}"); }
        }

        /// <summary>New unlocks in the record: Library → Achievements, if it's in view, shows them.</summary>
        public void RefreshAchievements()
        {
            if (InAchievements) Build();
        }

        /// <summary>The next time the page is laid out it shows this rail entry, by its ID (where something just added landed).</summary>
        public void ShowNext(string id)
        {
            _model.ShowNext(id);
            _dirty = true;
        }

        /// <summary>Back to the games when Downloads is in view (the Library button goes to the games).</summary>
        public void LeaveDownloads()
        {
            if (!InDownloads) return;
            _model.Run(LibraryViewModel.SelectSection, 0);
            _dirty = true;
        }

        /// <summary>A download started, moved on or finished: Downloads' rows or the rail's count follow.</summary>
        public void DownloadsChanged()
        {
            if (!_host.LauncherIsActive || !_host.IsShowing(this)) _dirty = true;
            else if (InDownloads)
            {
                if (_dlRows.Count == DownloadManager.Jobs.Count && _dlRows.All(r => DownloadManager.Jobs.Contains(r.Job))) UpdateDownloadRows();
                else Build();
            }
            else BuildRail();
        }

        // ── Rail ────────────────────────────────────────────────────────

        public int RailIndex => _model.Index;

        public int RailCount => _model.Sections.Count;

        public void SelectRail(int index)
        {
            _model.Run(LibraryViewModel.SelectSection, index);
            Build();
        }

        private void StepSection(string action)
        {
            _model.Run(action);
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        /// <summary>The rail's name for an entry: a collection's own label, the fixed pages' names.</summary>
        private string Label(string id)
        {
            switch (id)
            {
                case LibraryViewModel.Achievements: return L10n.Get("Achievements");
                case LibraryViewModel.Downloads: return L10n.Get("Downloads");
            }
            try { return _model.Collection(id)?.Label() ?? id; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] collection {id}'s label failed: {ex.Message}");
                return id;
            }
        }

        private void BuildRail()
        {
            var rows = new List<(string, string?, bool)> { (L10n.Get("Games"), null, true) };
            foreach (var id in _model.Sections)
            {
                if (id == LibraryViewModel.Apps) rows.Add((L10n.Get("Apps"), null, true));
                if (id == LibraryViewModel.Downloads) rows.Add((L10n.Get("Manage"), null, true));
                int count = _model.Count(id);
                rows.Add((Label(id), id == LibraryViewModel.Downloads && count == 0 ? null : count.ToString(), false));
            }
            _railRows = BuildRail(_rail, _railIndicator, rows, _model.Index, i => { _model.Run(LibraryViewModel.SelectSection, i); Build(); });
            _host.RefreshFocus();
        }

        /// <summary>Draws a rail of sections; the indicator glides to the selected (non-header) row. Returns the selectable rows.</summary>
        private static List<FrameworkElement> BuildRail(StackPanel rail, Border indicator, List<(string Label, string? Count, bool Header)> rows, int selected, Action<int> tapped)
        {
            var result = new List<FrameworkElement>();
            rail.Children.Clear();
            int entry = -1;
            double y = 0, selectedY = 0;
            foreach (var (label, count, header) in rows)
            {
                if (header)
                {
                    rail.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Opacity = 0.55, Height = RailHeader, Padding = new Thickness(14, 12, 0, 0) });
                    y += RailHeader;
                    continue;
                }
                int index = ++entry;
                if (index == selected) selectedY = y;
                var row = new Grid
                {
                    Height = RailRow,
                    Margin = new Thickness(0, 0, 0, RailGap),
                    Padding = new Thickness(14, 0, 14, 0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderThickness = Shape.FocusRingThickness,
                    BorderBrush = new SolidColorBrush(Colors.Transparent),
                    CornerRadius = Shape.CornerMedium,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    }
                };
                result.Add(row);
                if (count != null)
                    row.Children.Add(new TextBlock { Text = count, FontSize = TypeRamp.BodyLarge, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
                row.Tapped += (_, _) => tapped(index);
                rail.Children.Add(row);
                y += RailRow + RailGap;
            }
            indicator.Translation = new Vector3(0, (float)selectedY, 0);
            return result;
        }

        // ── Grid ────────────────────────────────────────────────────────

        private void BuildCore()
        {
            _model.LayOut();
            // What the view does specially goes by the entry's ID; a collection it doesn't know is drawn as Installed is.
            var section = _model.Section ?? LibraryViewModel.Installed;
            BuildRail();

            bool downloads = section == LibraryViewModel.Downloads;
            _grid.SetActive(!downloads);
            _grid.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _downloadsScroll.Visibility = downloads ? Visibility.Visible : Visibility.Collapsed;
            _sortHint.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _search.Visibility = downloads ? Visibility.Collapsed : Visibility.Visible;
            _host.UpdateFooter();
            if (downloads) { BuildDownloads(); return; }

            string? focusKey = LibraryViewModel.TileKey(_grid.Current?.Tag);
            string query = _model.Query;
            var listing = _model.List();
            bool icons = listing.Shape == LibraryTileShape.Icon;
            // Cartridges and cases come wide and tall: the Emulated list uses square cells so both fit.
            LayOutCells(icons ? GridCells.Icons
                : section == LibraryViewModel.Emulated && !SettingsStore.Data.HideEmulatedCartridges ? GridCells.Squares : GridCells.Covers);
            var items = listing.Tiles.Select(tile => icons ? IconItem(section, tile) : Cover(section, tile)).ToList();
            // The titles may be new objects (a change to the library groups them again): the cursor stays on the same one by its key.
            object? focusTag = listing.Find(focusKey)?.Tag;
            int count = listing.Count;
            _count.Text = section switch
            {
                LibraryViewModel.Hidden => (count == 1 ? L10n.Format("OneHidden", count) : L10n.Format("HiddenCount", count)) + L10n.Get("ShowInLibraryHint"),
                LibraryViewModel.Apps => L10n.Format(count == 1 ? "OneApp" : "AppCount", count),
                LibraryViewModel.Achievements => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Achievements"),
                LibraryViewModel.Emulated => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + L10n.Get("Emulated"),
                _ => L10n.Format(count == 1 ? "OneGame" : "GameCount", count) + "  ·  " + (_model.StoreFilter is GameSource sf ? StoreName(sf) : L10n.Get("AllStores")),
            };
            _grid.SetItems(items, query.Length > 0 ? L10n.Format("NoMatchesFor0", query) :
                section == LibraryViewModel.Apps ? L10n.Get("NoAppsYet") : section == LibraryViewModel.Hidden ? L10n.Get("NothingHidden") : L10n.Get("NoGamesHereYet"), focusTag);
            // X Sort and filter shows where X opens it.
            _sortHint.Visibility = _model.HasSort ? Visibility.Visible : Visibility.Collapsed;
            _sortText.Text = SortName(_model.Sort) + (_model.StoreFilter is GameSource sfx && section != LibraryViewModel.Emulated ? "  ·  " + StoreName(sfx) : "");
        }

        /// <summary>Lays the grid out in these cells, when it isn't already: six across for covers and icon tiles, five for squares.</summary>
        private void LayOutCells(GridCells cells)
        {
            if (cells == _cells) return;
            _cells = cells;
            switch (cells)
            {
                case GridCells.Squares: _grid.SetAspectColumns(5, 1); break;
                case GridCells.Icons: _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, Metrics.CoverGrid.IconTileHeight); break;
                default: _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, 232); break;
            }
        }

        // An icon tile's art is decoded at twice the icon's size, for a sharp picture on a dense screen.
        private static int IconPixels => (int)Math.Ceiling(Metrics.CoverGrid.IconSize * 2);

        /// <summary>
        /// A tile of a collection drawn as icons (Apps): what its cover would be (its name, what it opens, an extra's glyph),
        /// drawn as an icon with the name under it. A game or app shows its own icon (ArtKind.Icon), with the app mark in
        /// its place until it is there (and for good where there is none: a game has no bare icon).
        /// </summary>
        private CoverItem IconItem(string section, LibraryTile tile)
        {
            var cover = Cover(section, tile);
            var game = tile.Tag switch { Game g => g, LibraryEntry e => e.Primary, AchievementTile a => a.Game, _ => null };
            return new CoverItem
            {
                Shape = CoverTileShape.Icon, Title = cover.Title, Tag = cover.Tag, Opacity = cover.Opacity,
                Icon = cover.Icon.Length > 0 ? cover.Icon : "\uECAA" /* AppIconDefault */, DecodeWidth = IconPixels,
                Artwork = game != null ? () => LibraryFeed.IconArtAsync(game) : null,
            };
        }

        /// <summary>A tile of the grid: a game or app (hidden ones dimmed), a title with its stores, a game's achievements, or an extra.</summary>
        private CoverItem Cover(string section, LibraryTile tile) => tile.Tag switch
        {
            Game g when section == LibraryViewModel.Hidden => new CoverItem
            {
                Title = g.Name, Tag = g, Badge = L10n.Get("Hidden"), Opacity = 0.7, Cartridge = LibraryFeed.CartridgeFor(g), Artwork = () => LibraryFeed.TileArtAsync(g),
            },
            Game g => new CoverItem { Title = g.Name, Tag = g, Artwork = () => LibraryFeed.CoverArtAsync(g) },
            AchievementTile a => new CoverItem
            {
                Title = a.Game.Name, Tag = a,
                Badge = tile.Achievements is not { } s ? "" : s.Total > 0 ? L10n.Format("AchievementsCount", s.Unlocked, s.Total) : L10n.Format("Unlocked0", s.Unlocked),
                Artwork = () => LibraryFeed.CoverArtAsync(a.Game),
            },
            LibraryEntry e when section == LibraryViewModel.Emulated => new CoverItem
            {
                Title = e.Name, Tag = e, Cartridge = LibraryFeed.CartridgeFor(e.Primary), DecodeWidth = 360, Artwork = () => LibraryFeed.TileArtAsync(e.Primary!),
            },
            LibraryEntry e => new CoverItem
            {
                Title = e.Name, Tag = e, Opacity = e.Installed ? 1 : 0.45, Badge = e.Installed ? "" : L10n.Get("NotInstalled"),
                StoreIcons = e.Sources.Where(LibraryFeed.StoreIconUrls.ContainsKey).Select(MakeStoreIcon).ToList(),
                Artwork = e.Primary is Game game ? () => LibraryFeed.CoverArtAsync(game) : e.Owned.FirstOrDefault() is StoreItem owned
                    ? () => ArtworkService.StoreArtAsync(owned.CoverUrl, e.MatchName, ArtKind.Cover, $"store_{owned.Source}_{owned.Id}_cover") : null,
            },
            LibraryViewModel.RecentUnlocksTag => new CoverItem { Title = L10n.Get("RecentUnlocks"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddAppTag => new CoverItem { Title = L10n.Get("AddAnApp"), Icon = "", Tag = tile.Tag },
            LibraryViewModel.AddEmulatedTag => new CoverItem { Title = L10n.Get("AddEmulatedGames"), Icon = "", Tag = tile.Tag },
            _ => new CoverItem { Title = L10n.Get("AddAGame"), Icon = "", Tag = tile.Tag },
        };

        private StoreIcon MakeStoreIcon(GameSource source)
        {
            if (_storeIcons.TryGetValue(source, out var cached)) return cached;
            var icon = new StoreIcon();
            if (LibraryFeed.StoreIconUrls.TryGetValue(source, out var url))
                _ = ArtworkService.GetUrlAsync(url, $"storeicon_{source}").ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) icon.Image = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                }), TaskScheduler.Default);
            return _storeIcons[source] = icon;
        }

        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        /// <summary>The record's games that are in the library (for their art and their achievement list), the latest first.</summary>
        private static List<(Game Game, AchievementGameSummary Summary)> AchievementGamesInLibrary()
        {
            var byKey = new Dictionary<string, Game>();
            foreach (var g in LibraryService.Games)
                if (PlayStats.AchievementKey(g) is string key) byKey.TryAdd(key, g);
            var shown = new List<(Game, AchievementGameSummary)>();
            var seen = new HashSet<string>();
            foreach (var s in PlayStats.AchievementGames())
                if (byKey.TryGetValue(s.GameKey, out var g) && seen.Add(s.GameKey)) shown.Add((g, s));
            return shown;
        }

        // ── Sort and filter ─────────────────────────────────────────────

        private static string SortName(LibrarySort mode) => mode switch
        {
            LibrarySort.Alphabetical => L10n.Get("AZ"),
            LibrarySort.MostPlayed => L10n.Get("MostPlayed"),
            _ => L10n.Get("RecentlyPlayed"),
        };

        /// <summary>
        /// X in the Library: how the games are sorted and which store they're from. A applies a choice straight away
        /// (the list updates behind the panel); B closes it.
        /// </summary>
        private void OpenSortAndFilter()
        {
            var panel = new PadPanel(PanelSide.Right, L10n.Get("Library"), L10n.Get("SortAndFilter"));
            void Fill(int focus)
            {
                var rows = new List<PadRow> { PadRow.Section(L10n.Get("SortBy")) };
                foreach (var mode in LibraryViewModel.Sorts)
                    rows.Add(new PadRow
                    {
                        Label = SortName(mode), Glyph = _model.Sort == mode ? "" : "",
                        Detail = mode == LibrarySort.MostPlayed ? L10n.Get("ByTimePlayedFromYourLaunchersAndScarlett") : null,
                        Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.SortBy, mode); Build(); _host.UpdateFooter(); Fill(at); },
                    });
                rows.Add(PadRow.Section(L10n.Get("Store")));
                foreach (var store in _model.Stores())
                    rows.Add(new PadRow
                    {
                        Label = store is GameSource s ? StoreName(s) : L10n.Get("AllStores"), Glyph = _model.StoreFilter == store ? "" : "",
                        Invoke = () => { int at = panel.List.Index; _model.Run(LibraryViewModel.FilterStore, store); Build(); _host.UpdateFooter(); Fill(at); },
                    });
                panel.List.SetRows(rows, focus);
            }
            Fill(1 + Array.IndexOf(LibraryViewModel.Sorts, _model.Sort));
            panel.SetHints(("A", L10n.Get("Choose")), ("B", L10n.Get("Done")));
            _host.OpenPanel(panel);
        }

        // ── Search: the bar filters the list as you type ────────────────

        public bool SearchEditing => _search.IsEditing;

        public void BeginTyping() => _search.Begin();

        // The grid follows every keystroke: there's nothing left to search for.
        public void SubmitSearch() { }

        // ── Downloads ───────────────────────────────────────────────────

        private int _dlRow;   // -1 = "Pause all / Cancel all" bar, 0.. = downloads
        private int _dlCol;   // 0 = pause/resume, 1 = cancel
        private readonly List<(DownloadJob Job, Border Frame, TextBlock Status, ProgressBar Bar, Border Pause, TextBlock PauseText, FontIcon PauseIcon, Border Cancel, Border FreeSpace)> _dlRows = new();
        private Border? _pauseAll, _cancelAll;
        private TextBlock? _pauseAllText;

        /// <summary>A download that failed for lack of disk space: Y (and a button on its row) opens Settings → Storage.</summary>
        private static bool NeedsSpace(DownloadJob job) => job.State == DownloadState.Failed && job.Failure == DownloadFailure.DiskSpace;

        private static Border ActionButton(string glyph, string label, out TextBlock text, out FontIcon icon, Action tapped)
        {
            icon = new FontIcon { Glyph = glyph, FontSize = TypeRamp.Body };
            text = new TextBlock { Text = label, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var b = new Border
            {
                Height = 40, Padding = new Thickness(14, 0, 16, 0), CornerRadius = Shape.PillCorner(40),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                BorderThickness = Shape.FocusRingThickness, BorderBrush = new SolidColorBrush(Colors.Transparent),
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { icon, text } },
            };
            b.Tapped += (_, e) => { e.Handled = true; tapped(); };
            return b;
        }

        /// <summary>"Pause all / Cancel all" on top, the active download as a large card, then the queue.</summary>
        private void BuildDownloads()
        {
            var jobs = DownloadManager.Jobs
                .OrderBy(j => j.State is DownloadState.Downloading or DownloadState.Installing or DownloadState.Starting ? 0 : 1)
                .ToList();
            _dlRow = Math.Clamp(_dlRow, -1, jobs.Count - 1);
            _downloadsList.Children.Clear();
            _dlRows.Clear();
            int active = jobs.Count(j => j.Active);
            _count.Text = jobs.Count == 0 ? "" : L10n.Format(active == 1 ? "OneDownload" : "DownloadCount", active);

            _pauseAll = ActionButton("", L10n.Get("PauseAll"), out _pauseAllText, out _, () => { _dlRow = -1; _dlCol = 0; DownloadInput(PadButton.A); });
            _cancelAll = ActionButton("", L10n.Get("CancelAll"), out _, out _, () => { _dlRow = -1; _dlCol = 1; DownloadInput(PadButton.A); });
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { _pauseAll, _cancelAll } };
            _downloadsList.Children.Add(bar);

            if (jobs.Count == 0)
            {
                bar.Opacity = 0.4;
                _downloadsList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("NothingDownloadingPickGameGamePass"),
                    FontSize = TypeRamp.Subtitle, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(0, 30, 0, 0),
                });
                UpdateDownloadRows();
                return;
            }

            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                bool big = i == 0;
                if (i == 1) _downloadsList.Children.Add(new TextBlock { Text = L10n.Get("UpNext"), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 12, 0, 0) });

                var art = new Image { Stretch = Stretch.UniformToFill };
                var artBox = new Grid
                {
                    Width = big ? 320 : 128, Height = big ? 180 : 72, CornerRadius = Shape.CornerMedium,
                    Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { art },
                };
                var url = job.Item.HeroUrl ?? job.Item.CoverUrl;
                if (url != null)
                    _ = ArtworkService.GetUrlAsync(url, $"store_{job.Source}_{job.Item.Id}_{(job.Item.HeroUrl != null ? "hero" : "cover")}")
                        .ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() => { if (t.Result != null) art.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = big ? 640 : 256 }; }), TaskScheduler.Default);

                var status = new TextBlock { FontSize = big ? TypeRamp.BodyLarge : TypeRamp.BodySmall, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
                var progress = new ProgressBar { Height = big ? 6 : 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Palette.OverlayLight), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) };
                var info = new StackPanel { Spacing = big ? 10 : 6, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock { Text = job.Item.Source == GameSource.Xbox ? "Xbox" : job.Item.Source.ToString(), FontSize = TypeRamp.Label, Opacity = 0.6 });
                info.Children.Add(new TextBlock { Text = job.Title, FontSize = big ? TypeRamp.TitleLarge : TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
                info.Children.Add(status);
                info.Children.Add(progress);

                int row = i;
                var pause = ActionButton("", L10n.Get("Pause"), out var pauseText, out var pauseIcon, () => { _dlRow = row; _dlCol = 0; DownloadInput(PadButton.A); });
                var cancel = ActionButton("", L10n.Get("Cancel"), out _, out _, () => { _dlRow = row; _dlCol = 1; DownloadInput(PadButton.A); });
                // Touch only: on the controller it is Y, so it stays out of the ←/→ columns.
                var freeSpace = ActionButton("", L10n.Get("FreeUpSpace"), out _, out _, _host.OpenStorageToFreeSpace);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { pause, cancel, freeSpace } };

                var grid = new Grid { ColumnSpacing = 20, Padding = new Thickness(10) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(artBox);
                Grid.SetColumn(info, 1);
                grid.Children.Add(info);
                Grid.SetColumn(buttons, 2);
                grid.Children.Add(buttons);

                var frame = new Border
                {
                    Child = grid, CornerRadius = Shape.CornerXL, BorderThickness = Shape.FocusRingThickness,
                    Background = new SolidColorBrush(big ? Palette.LightAt(Theming.Opacity.Hairline) : Palette.LightAt(0x0D)),
                };
                _downloadsList.Children.Add(frame);
                _dlRows.Add((job, frame, status, progress, pause, pauseText, pauseIcon, cancel, freeSpace));
            }
            UpdateDownloadRows();
        }

        /// <summary>Refresh progress, button labels and focus rings in place (called on every download update).</summary>
        private void UpdateDownloadRows()
        {
            bool content = _host.HasFocus(this) && InDownloads;
            bool anyRunning = _dlRows.Any(r => r.Job.State is DownloadState.Downloading or DownloadState.Starting or DownloadState.Queued);
            if (_pauseAllText != null) _pauseAllText.Text = anyRunning || _dlRows.Count == 0 ? L10n.Get("PauseAll") : L10n.Get("ResumeAll");
            if (_pauseAll != null) _pauseAll.BorderBrush = content && _dlRow == -1 && _dlCol == 0 ? Palette.FocusRingBrush : NoRing;
            if (_cancelAll != null) _cancelAll.BorderBrush = content && _dlRow == -1 && _dlCol == 1 ? Palette.FocusRingBrush : NoRing;

            for (int i = 0; i < _dlRows.Count; i++)
            {
                var (job, frame, status, bar, pause, pauseText, pauseIcon, cancel, freeSpace) = _dlRows[i];
                var text = job.Status;
                if (job.State == DownloadState.Downloading && job.Remaining is TimeSpan left) text += " · " + DownloadJob.Eta(left);
                status.Text = text;
                bar.Value = job.Progress;
                bar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                bar.Opacity = job.State == DownloadState.Queued ? 0.4 : 1;

                bool paused = job.State == DownloadState.Paused, failed = job.State == DownloadState.Failed, queued = !job.Started && job.State == DownloadState.Queued;
                pauseText.Text = failed ? L10n.Get("Retry") : queued ? L10n.Get("DownloadNow") : paused ? L10n.Get("Resume") : L10n.Get("Pause");
                pauseIcon.Glyph = failed ? "" : queued ? "" : paused ? "" : "";
                pause.Opacity = job.CanPause || failed || paused || queued ? 1 : 0.35;
                freeSpace.Visibility = NeedsSpace(job) ? Visibility.Visible : Visibility.Collapsed;

                frame.BorderBrush = content && i == _dlRow ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
                pause.BorderBrush = content && i == _dlRow && _dlCol == 0 ? Palette.FocusRingBrush : NoRing;
                cancel.BorderBrush = content && i == _dlRow && _dlCol == 1 ? Palette.FocusRingBrush : NoRing;
            }
            if (_dlRow >= 0 && _dlRow < _dlRows.Count)
                _dlRows[_dlRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            // Y's hint follows the focused job (Free up space for one that ran out of room).
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        private DownloadJob? FocusedJob => _dlRow >= 0 && _dlRow < _dlRows.Count ? _dlRows[_dlRow].Job : null;

        /// <summary>Returns false when focus should leave the list (left edge / top).</summary>
        private bool DownloadInput(PadButton b)
        {
            var job = FocusedJob;
            switch (b)
            {
                case PadButton.Up when _dlRow > -1: _dlRow--; break;
                case PadButton.Up: return false;
                case PadButton.Down when _dlRow < _dlRows.Count - 1: _dlRow++; break;
                case PadButton.Left when _dlCol > 0: _dlCol--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _dlCol < 1: _dlCol++; break;
                case PadButton.A when _dlRow == -1:
                    if (_dlCol == 0)
                    {
                        bool anyRunning = DownloadManager.Jobs.Any(j => j.State is DownloadState.Downloading or DownloadState.Starting);
                        foreach (var j in DownloadManager.Jobs.ToList())
                            if (anyRunning) DownloadManager.Pause(j); else DownloadManager.Resume(j);
                    }
                    else if (DownloadManager.Jobs.Any(j => j.Active))
                        _host.Confirm(PanelSide.Right, L10n.Get("CancelAllDownloads"), L10n.Get("CancelAll"), () => { foreach (var j in DownloadManager.Jobs.ToList()) DownloadManager.Cancel(j); });
                    return true;
                case PadButton.A when job != null && _dlCol == 0:
                    if (!job.Started && job.State == DownloadState.Queued) DownloadManager.StartNow(job);
                    else if (job.State == DownloadState.Paused) DownloadManager.Resume(job);
                    else if (job.State == DownloadState.Failed) DownloadManager.Retry(job);
                    else if (job.CanPause) DownloadManager.Pause(job);
                    else _host.ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
                    return true;
                case PadButton.A or PadButton.X when job != null:
                    if (!job.Active) DownloadManager.Remove(job);
                    else _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", job.Title), L10n.Get("CancelDownload"), () => DownloadManager.Cancel(job));
                    return true;
                // Before "move up": a job that failed for space may never have started.
                case PadButton.Y when job != null && NeedsSpace(job): _host.OpenStorageToFreeSpace(); return true;
                case PadButton.Y when job != null && !job.Started: DownloadManager.MoveToFront(job); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdateDownloadRows();
            return true;
        }
    }
}
