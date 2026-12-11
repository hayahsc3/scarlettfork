using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Game Pass tab: shelves (recommended, curated lists, genres) under a featured block, the full list, and a
    /// search bar that filters the catalog as you type. A game opens its page (install with Game Pass, or play if
    /// installed). The view for <see cref="GamePassViewModel"/>; the catalog comes from <see cref="GamePassFeed"/>.
    /// </summary>
    internal sealed class GamePassSurface : ISurface, ISearchable, IShelfSurface, IOptionsSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>
        /// Its shelves (where the cursor stays while the search results show in their place) and its search bar above
        /// them, which always shows, as its layout names them.
        /// </summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Game Pass layout draws itself (a list or carousel of its games); null under Scarlett Default.</summary>
        private readonly DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private readonly IShellHost _host;
        private readonly GamePassFeed _feed;
        private readonly StoreFeed _store;
        private readonly GamePassViewModel _model;
        private readonly Grid _view;
        private readonly TextBlock _count;
        private readonly CatalogSearchBar _search;
        private readonly ShelfView _shelves;
        private readonly CoverGrid _results;
        private readonly FrameworkElement _loading;
        private readonly ProgressRing _loadingSpinner;
        private readonly FrontBlock _front = new();

        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout: its header, search bar, shelves and search results.</param>
        /// <param name="store">The Store's games, which a Game Pass game joins when its page opens.</param>
        /// <param name="allGames">The header's All games button.</param>
        /// <param name="arrange">
        /// Arranges the view from Game Pass's layout (the start's theme's own, or Scarlett Default's <c>game-pass.json</c>,
        /// or its last resort) with Game Pass's model and, when the layout reads an item's field, its games' fields;
        /// returns the drawing, whose regions the cursor moves between. Called once the model is made, before anything
        /// else uses the view's pieces.
        /// </param>
        public GamePassSurface(IShellHost host, GamePassFeed feed, StoreFeed store, Grid view, TextBlock count, UIElement allGames,
            CatalogSearchBar search, ShelfView shelves, CoverGrid results, FrameworkElement loading, ProgressRing loadingSpinner,
            Func<SurfaceModel, Func<IItemProjection>, RenderedLayout?> arrange)
        {
            _host = host;
            _feed = feed;
            _store = store;
            _view = view;
            _count = count;
            _search = search;
            _shelves = shelves;
            _results = results;
            _loading = loading;
            _loadingSpinner = loadingSpinner;
            _model = new GamePassViewModel(() => feed.Catalog, () => feed.Extras, () => feed.Lists,
                StoreCatalog.GamePassLists.Select(list => list.Title).ToArray(), () => feed.Loading, () => feed.Ready,
                () => LibraryService.Games, UnifiedStore.Key, OpenGamePassItem, OpenGamePassGrid);
            var drawn = arrange(_model, () => Items);
            var layout = drawn?.Plan ?? GamePassLayout.LastResort();
            _drawn = DrawnRegions.Of(drawn);
            Focus = _drawn != null ? DrawnRegions.Focus(layout, _model, () => _drawn) : GamePassLayout.Focus(layout);
            feed.Changed += () =>
            {
                _model.CatalogChanged();
                // Loading: the front and the count step aside and the spinner shows. Loaded: the shelves fill in.
                if (_feed.Loading)
                {
                    _shelves.ShowHeader(false);
                    UpdateLoading();
                    _count.Text = "";
                    return;
                }
                ShowGamePass();
                UpdateLoading();
            };
            feed.BadgesChanged += () =>
            {
                var installed = GamePassFeed.InstalledIds();
                _shelves.UpdateBadges(item => Badge(item, installed));
                RefreshFront(installed);
            };

            shelves.SetHeader(_front);
            shelves.SelectedWithPointer += host.SelectContentWithPointer;
            shelves.Activated += tile => _model.Run(GamePassViewModel.Open, tile);
            shelves.CurrentArtChanged += host.UpdateAmbient;
            results.Activated += item => { if (item.Tag is StoreItem game) _model.Run(GamePassViewModel.Open, game); };
            allGames.Tapped += (_, _) => _model.Run(GamePassViewModel.OpenAll);
            search.Placeholder = L10n.Get("SearchPCGamePass");
            search.QueryChanged += () =>
            {
                _model.Run(GamePassViewModel.Search, _search.Query);
                if (_search.Query.Length == 0) ShowGamePass(); else ShowGamePassResults();
            };
            search.ExitRequested += up => host.LeaveSearch(up);
            search.FocusChanged += host.RefreshFocus;
        }

        public string Id => "game-pass";
        public FrameworkElement View => _view;
        public string? FocusId => (_search.Query.Length > 0 ? _results.Current?.Tag as StoreItem : _shelves.Current)?.Id;

        /// <summary>The game under the cursor on the shelves, for ≡ Options.</summary>
        public object? OptionsItem => _shelves.Current is StoreItem item && !GamePassViewModel.IsViewAll(item.Id) ? item : null;

        public void Activate()
        {
            // Revisiting keeps the laid-out shelves; only the featured block's picks may have changed (installs, downloads).
            if (_feed.Requested && _feed.Ready && _search.Query.Length == 0) RefreshFront();
            _feed.Load();
        }

        public void Deactivate() { }

        public bool HandleInput(PadButton b)
        {
            if (_drawn != null && _drawn.Input(_host, this, b)) return true;
            bool searching = _search.Query.Length > 0;
            switch (b)
            {
                case PadButton.Y: _host.BeginSearch(); break;
                case PadButton.X: _model.Run(GamePassViewModel.OpenAll); break;
                case PadButton.B when searching: _search.Clear(); break;
                case PadButton.B: _host.GoHome(); break;
                default:
                    // Up from the top reaches the search bar.
                    if (!(searching ? _results.Handle(b) : _shelves.Handle(b))) _host.Leave(b);
                    break;
            }
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            hints.Add(("A", L10n.Get("PlayInstall"))); hints.Add(("X", L10n.Get("AllGames"))); hints.Add(("Y", L10n.Get("Search")));
            hints.Add(("B", L10n.Get(_search.Query.Length > 0 ? "ClearSearch" : "Home")));
        }

        public void RefreshFocus()
        {
            // One cursor: while the search bar has it, the shelves' and results' ring steps aside.
            _search.Selected = _host.SearchHasCursor(this);
            _shelves.SetRingVisible(_host.CursorInContent);
            _results.SetRingVisible(_host.CursorInContent);
            _drawn?.ShowCursor(_host, this);
        }

        // ── Shelves ─────────────────────────────────────────────────────

        public string? AmbientArt => _shelves.CurrentArtPath;

        public void Present(bool browsing, bool launcher)
        {
            _shelves.SetActive(browsing && _shelves.Visibility == Visibility.Visible, keepArtwork: launcher);
            _results.SetActive(browsing && _results.Visibility == Visibility.Visible, keepArtwork: launcher);
            UpdateLoading();
        }

        private static string Label(GamePassShelf shelf) => shelf.Kind switch
        {
            GamePassShelfKind.Recommended => L10n.Get("RecommendedForYou"),
            GamePassShelfKind.BecauseYouPlayed => L10n.Format("BecauseYouPlayed0", shelf.Name),
            GamePassShelfKind.All => L10n.Get("AllGames"),
            _ => UnifiedStore.ShelfLabel(shelf.Name),
        };

        private void ShowGamePass()
        {
            if (_search.Query.Length > 0) { ShowGamePassResults(); return; }
            _results.Visibility = Visibility.Collapsed;
            _shelves.Visibility = Visibility.Visible;
            _host.RefreshPresentation();
            var installed = GamePassFeed.InstalledIds();
            _model.Build(installed);
            RefreshFront(installed);
            _shelves.ShowHeader(_feed.Ready);

            var shelves = _model.Shelves;
            var view = new List<Shelf>();
            for (int n = 0; n < shelves.Count; n++)
            {
                var shelf = shelves[n];
                var tiles = shelf.Shown.ToList();
                if (shelf.ViewAll) tiles.Add(ViewAllTile(n, shelf.Games.Count));
                view.Add(new Shelf(Label(shelf), tiles, RankedCovers: shelf.Ranked));
            }
            _shelves.SetShelves(view, L10n.Get("CouldntLoadTheGamePassCatalog"), item => Badge(item, installed));
        }

        private static StoreItem ViewAllTile(int index, int count) =>
            new() { Id = GamePassViewModel.ViewAllId(index), Title = L10n.Format("ViewAll0", count), OpensList = true };

        private void RefreshFront(HashSet<string>? installed = null)
        {
            installed ??= GamePassFeed.InstalledIds();
            var today = DateOnly.FromDateTime(DateTime.Today);
            FrontCard? feature = null;
            FrontPanel? leaving = null, coming = null;
            if (_model.Front is { } picks)
            {
                if (picks.Feature is { } pick)
                {
                    string label = pick.Shelf == "RecommendedForYou" ? L10n.Get("RecommendedForYou") : UnifiedStore.ShelfLabel(pick.Shelf);
                    string detail = L10n.Get("IncludedWithGamePass");
                    if (pick.Game.Categories?.FirstOrDefault() is string category)
                        detail += " · " + UnifiedStore.ShelfLabel(category);
                    feature = new FrontCard(pick.Game, Label: label, Detail: detail, Dot: true);
                }

                FrontPanel? Panel(int index, List<StoreItem> rows, bool showDates)
                {
                    if (index < 0 || rows.Count == 0) return null;
                    var shelf = _model.Shelves[index];
                    var cards = rows.Select(item => new FrontCard(item,
                        Detail: DownloadBadge(item) ?? (!showDates && installed.Contains(item.Id) ? L10n.Get("Installed")
                            : item.Categories?.FirstOrDefault() is string category ? UnifiedStore.ShelfLabel(category) : null),
                        Date: showDates ? FrontPicks.UpcomingDate(item.ReleaseDate, today) : null)).ToList();
                    return new FrontPanel(Label(shelf), ViewAllTile(index, shelf.Games.Count), cards);
                }

                leaving = Panel(_model.LeavingIndex, picks.Leaving, false);
                coming = Panel(_model.ComingIndex, picks.Coming, true);
            }
            _front.Update(new(feature, Middle: leaving, Right: coming));
            if (_search.Query.Length == 0 && _feed.Ready)
            {
                var catalog = _feed.Catalog;
                int count = catalog.Count(item => installed.Contains(item.Id));
                _count.Text = catalog.Count == 0 ? "" : count == 0 ? L10n.Format("GameCount", catalog.Count)
                    : L10n.Format("GamePassCountInstalled", catalog.Count, count);
            }
        }

        private static string? DownloadBadge(StoreItem item) =>
            DownloadManager.Find(item) is { Active: true } job ? job.Badge : null;

        private string? Badge(StoreItem s) => Badge(s, GamePassFeed.InstalledIds());

        private StoreProjection? _items;

        /// <summary>
        /// The fields of Game Pass's games (<c>gamepass.front</c>, <c>gamepass.games</c>, <c>gamepass.search.results</c>)
        /// for a layout's templates: the price the catalog gives, the badge as the game's tile shows it, and whether it is
        /// installed. Made when first asked for; each field is worked out only when a template reads it.
        /// </summary>
        public IItemProjection Items => _items ??= new StoreProjection(
            price: item => (item as StoreItem)?.Price ?? "",
            badge: item => item is StoreItem s ? Badge(s) : null,
            installed: item => item is StoreItem s && LibraryService.Games.Any(g => string.Equals(g.StoreId, s.Id, StringComparison.OrdinalIgnoreCase)));

        private string? Badge(StoreItem s, HashSet<string> installed)
        {
            if (GamePassViewModel.IsViewAll(s.Id)) return null;
            if (DownloadBadge(s) is string badge) return badge;
            if (installed.Contains(s.Id)) return L10n.Get("Installed");
            if (_feed.Lists.TryGetValue("Coming soon", out var soon) && soon.Contains(s.Id)) return L10n.Get("ComingSoon");
            if (_feed.Lists.TryGetValue("Leaving soon", out var leaving) && leaving.Contains(s.Id)) return L10n.Get("LeavingSoon");
            return null;
        }

        /// <summary>The game page for a Game Pass game (install with Game Pass, or play if installed).</summary>
        private void OpenGamePassItem(StoreItem s)
        {
            var key = UnifiedStore.Key(s.Title);
            bool inCatalog = _feed.Catalog.Any(i => i.Id == s.Id);
            if (!_store.Games.TryGetValue(key, out var g))
            {
                g = new StoreGame { Key = key, Title = s.Title, CoverUrl = s.CoverUrl, HeroUrl = s.HeroUrl, WideUrl = s.WideUrl, Description = s.Description };
                _store.Games[key] = g;
            }
            if (inCatalog && !g.Offers.Any(o => o.GamePass))
                g.Offers.Add(new StoreOffer { Source = GameSource.Xbox, GamePass = true, PriceText = "Game Pass", Item = s });
            g.Description ??= s.Description;
            _host.OpenStoreProduct(g);
        }

        /// <summary>A full grid of Game Pass games (a shelf's "View all", or every game).</summary>
        private void OpenGamePassGrid(GamePassShelf shelf)
        {
            var installed = GamePassFeed.InstalledIds();
            var items = shelf.Games.Select(item => StoreCover(item, Badge(item, installed) ?? ""));
            _host.OpenCatalogGrid<StoreItem>(L10n.Get("GamePass"), L10n.Format("Text01Games", Label(shelf), shelf.Games.Count), items, OpenGamePassItem);
        }

        private static CoverItem StoreCover(StoreItem s, string badge) => new()
        {
            Title = s.Title, Tag = s, Badge = badge,
            Artwork = () => ArtworkService.StoreArtAsync(s.CoverUrl, s.Title, ArtKind.Cover, $"store_{s.Source}_{s.Id}_cover"),
        };

        // ── Search: the bar filters the catalog as you type ─────────────

        public bool SearchEditing => _search.IsEditing;

        public void BeginTyping() => _search.Begin();

        // The results follow every keystroke: there's nothing left to search for.
        public void SubmitSearch() { }

        private void ShowGamePassResults()
        {
            string query = _search.Query;
            var matches = _model.Matches(query);
            _shelves.Visibility = Visibility.Collapsed;
            _results.Visibility = Visibility.Visible;
            _host.RefreshPresentation();
            _results.SetColumns(6, 150, 232);
            // One look at what's installed for the whole list, not one per result on every keystroke.
            var installed = GamePassFeed.InstalledIds();
            _results.SetItems(matches.Select(game => StoreCover(game, Badge(game, installed) ?? "")).ToList(),
                _feed.Ready ? L10n.Format("NoMatchesFor0", query) : L10n.Get("LoadingGamePass"), _results.Current?.Tag);
            _count.Text = L10n.Format(matches.Count == 1 ? "OneResult" : "ResultCount", matches.Count);
            _host.UpdateFooter();
        }

        // ── Loading screen ──────────────────────────────────────────────

        private void UpdateLoading()
        {
            bool loading = _host.LauncherIsActive && _host.IsShowing(this) && _feed.Loading;
            _loading.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
            _loadingSpinner.IsActive = loading;
        }
    }
}
