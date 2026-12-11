using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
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
    /// The game page's elements in ShellPage.xaml (<see cref="GamePageOverlay"/> and what's in it, arranged from its layout), and the media viewer's
    /// (<see cref="MediaViewer"/>). The loading screen's stages and prompts, inside <see cref="GpLaunch"/>, are <see cref="LaunchSurface"/>'s.
    /// </summary>
    internal sealed class GamePageParts
    {
        public required Grid GamePageOverlay, GpArtHost;
        public required Image GpArt, GpLogo;
        public required Border GpBack;
        public required TextBlock GpBackText, GpTitle, GpStatus;
        public required StackPanel GpChips, GpActions;
        public required Border GpPrimary, GpPrimaryGlyph;
        public required TextBlock GpPrimaryGlyphText, GpPrimaryText;
        public required Border GpStore;
        public required Image GpStoreIcon;
        public required TextBlock GpStoreText;
        public required Border GpMore;
        public required StackPanel GpDownload;
        public required TextBlock GpDlTitle, GpDlDetail;
        public required ProgressBar GpDlBar;
        public required Border GpDlPause;
        public required TextBlock GpDlPauseText;
        public required Border GpDlCancel;
        public required Grid GpLaunch;
        public required StackPanel GpAbout, GpMediaBlock;
        public required Border GpDescFrame;
        public required ScrollViewer GpDescScroll;
        public required TextBlock GpDesc, GpMediaLabel;
        public required StackPanel GpMedia, GpHints;
        public required Grid MediaViewer;
        public required Image MediaImage;
        public required Grid MediaVideoHost;
    }

    /// <summary>
    /// The game page: one page for every game, opened from Home, Library, Game Pass, the Store or Friends, over the tab on
    /// the surface stack. Same layout in every case (art, title, what you own, one main button, store picker, about, media);
    /// only the main button follows the selected copy: Play / Install / Install with Game Pass / Buy. A download shows
    /// inline. The view for <see cref="GamePageViewModel"/>; its screenshots and trailers open in <see cref="Viewer"/>, an
    /// overlay of its own above it. Pressing Play turns the page into the loading screen, <see cref="LaunchSurface"/>'s (it
    /// hands the screen over to the game). ≡ Options, the panels and the View all grid the page may have been opened from
    /// are the shell's. Both are reached through <see cref="IShellHost"/>.
    /// </summary>
    internal sealed class GamePageSurface : ISurface
    {
        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);
        private static readonly SolidColorBrush XboxGreen = new(Palette.XboxGreen);
        private static readonly SolidColorBrush PlayWhite = new(Palette.ButtonPrimary);
        private static readonly SolidColorBrush Ink = new(Palette.Background);

        private readonly IShellHost _host;
        private readonly ContributionRegistry _registry;
        private readonly LibraryFeed _library;
        private readonly StoreFeed _store;
        private readonly GamePageViewModel _model;
        private readonly GamePageParts _ui;
        private string _pageKey = "";
        private (StoreGame? Product, Task Load) _detailsLoad = (null, Task.CompletedTask); // the newest details load
        /// <summary>The media's frames on the page, in <see cref="GamePageViewModel.Media"/>'s order.</summary>
        private readonly List<Border> _mediaFrames = new();

        /// <param name="registry">Where the page's buttons after the main one are registered; the built-ins are added here.</param>
        /// <param name="layout">The plan the page was arranged from (Scarlett Default's <c>game-page.json</c>, or its last resort), whose regions the cursor moves between.</param>
        public GamePageSurface(IShellHost host, ContributionRegistry registry, LibraryFeed library, StoreFeed store, GamePageParts ui, LayoutPlan layout)
        {
            _host = host;
            _registry = registry;
            _library = library;
            _store = store;
            _ui = ui;
            GameMetadataService.LaunchBoxChanged += RetryBareDetails;
            GamePageViewModel.AddBuiltInButtons(registry, ShellContributions.GamePageActions,
                new GamePageAction<Border>(ui.GpStore, OpenCopyPicker),
                new GamePageAction<Border>(ui.GpMore, () => _host.OpenOptions()),
                new GamePageAction<Border>(ui.GpDlPause, TogglePageDownload),
                new GamePageAction<Border>(ui.GpDlCancel, () => { if (CurrentJob is DownloadJob j) CancelPageDownload(j); }));
            _model = new GamePageViewModel(() => library.Entries, g => QuickResume.IsSuspended(g.Key),
                item => DownloadManager.Find(item) is { Active: true }, () => host.Launching, PagePrimary,
                GamePageViewModel.Buttons(registry, ShellContributions.GamePageActions), layout);
            Viewer = new MediaViewerSurface(host, _model, ui);

            GamePageOverlay.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            GamePageOverlay.SizeChanged += (_, _) => FitArt();
            GpLogo.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
            GpBack.Tapped += GpBack_Tapped;
            GpPrimary.Tapped += GpPrimary_Tapped;
            GpStore.Tapped += GpStore_Tapped;
            GpMore.Tapped += GpMore_Tapped;
            GpDlPause.Tapped += GpDlPause_Tapped;
            GpDlCancel.Tapped += GpDlCancel_Tapped;
            // The page covers the shell's footer and shows its own prompts: they follow the pad last
            // touched like every other one (Services\PadFace.cs), so redraw them when the face flips.
            PadFace.Changed += OnPadFaceChanged;
        }

        /// <summary>The pad's faces flipped: redraw the page's own prompts. The listener thread may have
        /// raised it; the page is drawn on the UI thread's.</summary>
        private void OnPadFaceChanged()
        {
            if (!_model.IsOpen) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_model.IsOpen) return;
                ApplyPrimaryFace();
                RebuildHints();
            });
        }

        // ShellPage.xaml's elements, by their names there.
        private Grid GamePageOverlay => _ui.GamePageOverlay;
        private Grid GpArtHost => _ui.GpArtHost;
        private Image GpArt => _ui.GpArt;
        private Image GpLogo => _ui.GpLogo;
        private Border GpBack => _ui.GpBack;
        private TextBlock GpBackText => _ui.GpBackText;
        private TextBlock GpTitle => _ui.GpTitle;
        private TextBlock GpStatus => _ui.GpStatus;
        private StackPanel GpChips => _ui.GpChips;
        private StackPanel GpActions => _ui.GpActions;
        private Border GpPrimary => _ui.GpPrimary;
        private Border GpPrimaryGlyph => _ui.GpPrimaryGlyph;
        private TextBlock GpPrimaryGlyphText => _ui.GpPrimaryGlyphText;
        private TextBlock GpPrimaryText => _ui.GpPrimaryText;
        private Border GpStore => _ui.GpStore;
        private Image GpStoreIcon => _ui.GpStoreIcon;
        private TextBlock GpStoreText => _ui.GpStoreText;
        private Border GpMore => _ui.GpMore;
        private StackPanel GpDownload => _ui.GpDownload;
        private TextBlock GpDlTitle => _ui.GpDlTitle;
        private TextBlock GpDlDetail => _ui.GpDlDetail;
        private ProgressBar GpDlBar => _ui.GpDlBar;
        private Border GpDlPause => _ui.GpDlPause;
        private TextBlock GpDlPauseText => _ui.GpDlPauseText;
        private Border GpDlCancel => _ui.GpDlCancel;
        private Grid GpLaunch => _ui.GpLaunch;
        private StackPanel GpAbout => _ui.GpAbout;
        private StackPanel GpMediaBlock => _ui.GpMediaBlock;
        private Border GpDescFrame => _ui.GpDescFrame;
        private ScrollViewer GpDescScroll => _ui.GpDescScroll;
        private TextBlock GpDesc => _ui.GpDesc;
        private TextBlock GpMediaLabel => _ui.GpMediaLabel;
        private StackPanel GpMedia => _ui.GpMedia;
        private StackPanel GpHints => _ui.GpHints;
        private DispatcherQueue DispatcherQueue => _ui.GamePageOverlay.DispatcherQueue;

        public string Id => "game-page";
        public FrameworkElement View => GamePageOverlay;
        public string? FocusId => _model.FocusId;

        /// <summary>The screenshot and trailer viewer, which opens over the page.</summary>
        public MediaViewerSurface Viewer { get; }

        public bool IsOpen => _model.IsOpen;

        /// <summary>The installed copy that Play would start (null when the page is closed).</summary>
        public Game? LaunchGame => _model.LaunchGame;

        /// <summary>The store copy picked, for ≡ Options (null when the page is closed).</summary>
        public StoreItem? VersionItem => _model.VersionItem;

        /// <summary>The Store's data for the game: offers, description, media (null when the page is closed).</summary>
        public StoreGame? Product => _model.Product;

        private GameCopy? CurrentCopy => _model.Current;
        private DownloadJob? CurrentJob => CurrentCopy?.Item is StoreItem i && DownloadManager.Find(i) is { Active: true } j ? j : null;

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton button)
        {
            GamePageInput(button);
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            bool downloading = CurrentJob != null && !_host.Launching;
            if (_host.Launching) hints.Add(("B", L10n.Get("Cancel")));
            else if (downloading) { hints.Add(("A", GpDlPauseText.Text)); hints.Add(("X", L10n.Get("Cancel"))); hints.Add(("B", L10n.Get("Back"))); }
            else
            {
                hints.Add(("A", GpPrimaryText.Text.Split(" ·")[0]));
                if (_model.Copies.Count > 1) hints.Add(("Y", L10n.Get("ChooseStore")));
                hints.Add(("≡", L10n.Get("Options")));
                hints.Add(("B", L10n.Get("Back")));
            }
        }

        public void RefreshFocus() => UpdatePageFocus();

        // ── Opening ─────────────────────────────────────────────────────

        /// <summary>A game's or app's page, with that copy picked.</summary>
        public void OpenGame(Game g) => OpenEntry(_library.EntryFor(g), g);

        /// <summary>A title's page, with its copies on every store.</summary>
        public void OpenEntry(LibraryEntry e, Game? preferred = null) => Open(e, null, preferred);

        /// <summary>A Store game's page, with every store's offer (and your copies, when the title is in your library).</summary>
        public void OpenStoreProduct(StoreGame g)
        {
            var entry = _library.EntryForTitle(g.Title);
            Open(entry, g, null);
        }

        private void Open(LibraryEntry? entry, StoreGame? store, Game? preferred)
        {
            // Its Play button says Play, Resume or Return to game: what ended outside Scarlett since is dropped first.
            HomeFeed.ConfirmOpen();
            var title = entry?.Name ?? store?.Title ?? "";
            var match = entry?.MatchName is { Length: > 0 } m ? m : store?.Title ?? title; // store data and art follow the store's title
            _pageKey = UnifiedStore.Key(match);
            var product = store ?? (_store.Games.TryGetValue(_pageKey, out var known) ? known : NewStoreGame(entry));
            if (entry != null && product != null) GameMetadataService.ApplyCached(product, _pageKey);
            _model.Open(entry, product, preferred);
            _host.OpenOverlay(this);
            _host.RefreshPresentation();

            GpTitle.Text = title;
            GpTitle.Visibility = Visibility.Visible;
            GpLogo.Visibility = Visibility.Collapsed;
            GpLogo.Source = null;
            GpArt.Source = null;
            FitArt();
            GpDesc.Text = PageDescription("LoadingDetails");
            GpDescScroll.ChangeView(null, 0, null, true);
            GpBackText.Text = _host.BackLabel;
            GpActions.Visibility = Visibility.Visible;
            ShowDetails(true);
            GpLaunch.Visibility = Visibility.Collapsed;
            BuildMedia();
            Refresh();

            GamePageOverlay.IsHitTestVisible = true;
            GamePageOverlay.Opacity = 1;
            UiSound.Play(ElementSoundKind.Show);

            LoadPageArt(entry?.Primary, store, match);
            if (product != null && !product.Enriched) _ = LoadPageDetailsAsync(product, entry, _pageKey);
        }

        /// <summary>The About text: the player's own description always wins over the store's.</summary>
        private string PageDescription(string fallbackKey) =>
            GameMetadataService.Choices.Description(_model.Entry?.Games.Select(g => g.Key) ?? Enumerable.Empty<string>())
            ?? _model.Product?.Description ?? L10n.Get(fallbackKey);

        /// <summary>
        /// Where the details come from (the player's pick, a Steam match, the Xbox / GOG record), then every store's
        /// offer and Steam's record; a library game's result is kept on disk for next time.
        /// </summary>
        private async Task LoadPageDetailsAsync(StoreGame p, LibraryEntry? entry, string pageKey, bool reset = false)
        {
            // One load at a time per product: a reload (the player changed a pick) waits for the one still running, then
            // clears what it loaded, so two loads never fill the same lists at once.
            var earlier = _detailsLoad.Product == p ? _detailsLoad.Load : Task.CompletedTask;
            var load = Task.Run(async () =>
            {
                await earlier;
                if (reset) GameMetadataService.Reset(p);
                await GameMetadataService.ResolveAsync(p, entry);
                await UnifiedStore.EnrichAsync(p);
                if (entry != null) GameMetadataService.Remember(p, pageKey);
            });
            // Never faulted, so the next load can await it safely.
            _detailsLoad = (p, load.ContinueWith(t =>
            {
                if (t.Exception != null) DebugLogger.Log($"[Metadata] page details failed: {t.Exception.GetBaseException().Message}");
            }, TaskScheduler.Default));
            await _detailsLoad.Load;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_model.IsOpen || _model.Product != p) return;
                GpDesc.Text = PageDescription("NoDescriptionAvailable");
                BuildMedia();
                _model.Rebuild(_model.LaunchGame);
                Refresh();
                _store.RefreshPrices();
            });
        }

        /// <summary>
        /// LaunchBox was turned on or its database updated: a game whose page found no details this session looks again the
        /// next time it opens (an open page at once). A page with details, or the player's own "No match", stays as it is.
        /// </summary>
        private void RetryBareDetails()
        {
            foreach (var p in _store.Games.Values)
                if (!p.OwnDetails && string.IsNullOrWhiteSpace(p.Description) && p.Screenshots.Count == 0) p.Enriched = false;
            if (_model.IsOpen && _model.Product is { Enriched: false } open && _model.Entry is LibraryEntry entry)
                _ = LoadPageDetailsAsync(open, entry, _pageKey);
        }

        /// <summary>
        /// The player changed how a game's details are found (≡ Options → Game details): forget what was loaded (and
        /// cached) and load them again, at once when its page is open, otherwise the next time it opens.
        /// </summary>
        public void ReloadDetails(Game g)
        {
            if (_model.IsOpen && _model.Entry is LibraryEntry entry && entry.Games.Contains(g) && _model.Product is StoreGame p)
            {
                GameMetadataService.Cache.Remove(_pageKey);
                GpDesc.Text = GameMetadataService.Choices.Description(entry.Games.Select(x => x.Key)) ?? L10n.Get("LoadingDetails");
                BuildMedia(empty: true);
                Refresh();
                _ = LoadPageDetailsAsync(p, entry, _pageKey, reset: true);
                return;
            }
            var e = _library.EntryFor(g);
            var key = UnifiedStore.Key(e.MatchName is { Length: > 0 } m ? m : e.Name);
            GameMetadataService.Cache.Remove(key);
            if (_store.Games.TryGetValue(key, out var known)) GameMetadataService.Reset(known);
        }

        /// <summary>The player wrote (or cleared) their own description for a game: an open page of it shows it at once.</summary>
        public void OwnDescriptionChanged(Game g)
        {
            if (_model.IsOpen && _model.Entry != null && _model.Entry.Games.Contains(g))
                GpDesc.Text = PageDescription(_model.Product?.Enriched == true ? "NoDescriptionAvailable" : "LoadingDetails");
        }

        /// <summary>Store data for a library game (description, media) when the Store hasn't loaded it yet.</summary>
        private static StoreGame? NewStoreGame(LibraryEntry? e)
        {
            if (e == null) return null;
            var steam = e.Games.FirstOrDefault(g => g.Source == GameSource.Steam)?.SourceId
                        ?? e.Owned.FirstOrDefault(o => o.Source == GameSource.Steam)?.Id;
            var title = e.MatchName is { Length: > 0 } m ? m : e.Name;
            return new StoreGame { Key = UnifiedStore.Key(title), Title = title, SteamAppId = steam };
        }

        /// <summary>
        /// The banner sits across the top of the page as it does on Home, at the same size, instead of being stretched
        /// over the whole page (which showed only its middle, zoomed in). The loading screen is this page too.
        /// </summary>
        private void FitArt()
        {
            double width = GamePageOverlay.ActualWidth, height = GamePageOverlay.ActualHeight;
            if (width > 0 && height > 0) GpArtHost.Height = BannerFit.Height(width, height);
        }

        private void LoadPageArt(Game? game, StoreGame? store, string title)
        {
            _ = Task.Run(async () =>
            {
                string? hero = null, logo = null;
                if (game != null)
                {
                    hero = await ArtworkService.GetAsync(game, ArtKind.Hero) ?? await ArtworkService.GetAsync(game, ArtKind.Landscape);
                    logo = await ArtworkService.GetAsync(game, ArtKind.Logo);
                }
                var url = store?.HeroUrl ?? store?.WideUrl ?? store?.CoverUrl ?? _model.Entry?.Owned.FirstOrDefault()?.HeroUrl;
                hero ??= await ArtworkService.StoreArtAsync(url, title, ArtKind.Hero, $"store_u_{UnifiedStore.Key(title)}_hero");
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_model.IsOpen || _pageKey != UnifiedStore.Key(title)) return;
                    if (hero != null) GpArt.Source = new BitmapImage { UriSource = new Uri(hero), DecodePixelWidth = 1920 };
                    if (logo != null)
                    {
                        GpLogo.Source = new BitmapImage { UriSource = new Uri(logo), DecodePixelHeight = 260 };
                        GpLogo.Visibility = Visibility.Visible;
                        GpTitle.Visibility = Visibility.Collapsed;
                    }
                });
            });
        }

        /// <summary>A title was renamed: an open page of it takes the new name.</summary>
        public void Renamed(List<Game> copies)
        {
            if (_model.IsOpen && _model.Entry != null && _model.Entry.Games.Intersect(copies).Any())
            {
                _model.Renamed(_library.EntryFor(copies[0]));
                GpTitle.Text = _model.Entry.Name;
            }
        }

        // ── Rendering the current state ─────────────────────────────────

        /// <summary>
        /// Main button, store picker, chips, status, download panel and hints for the selected copy. Called again when
        /// downloads, the library, Quick Resume or play stats change while the page is open.
        /// </summary>
        public void Refresh()
        {
            if (!_model.IsOpen) return;
            if (!_host.Launching) _model.RefreshEntry(); // an install finished, or the library changed
            var c = CurrentCopy;
            var copies = _model.Copies;
            var job = CurrentJob;
            bool downloading = job != null && !_host.Launching;

            // Chips: what you have, and where
            GpChips.Children.Clear();
            foreach (var copy in copies.Where(x => x.State != CopyState.NotOwned))
                GpChips.Children.Add(Chip((copy.Game is { Source: GameSource.Emulated } emulated ? EmuPlatforms.Get(emulated.Platform).Name : StoreName(copy.Source)) + " · " + copy.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibrary"),
                    _ => L10n.Get("GamePass"),
                }, StoreColor(copy.Source)));
            var cheapest = copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            if (cheapest?.Offer is StoreOffer co && co.RegularText != null && co.RegularText != co.PriceText)
                GpChips.Children.Insert(0, Chip(L10n.Format("OnSaleOn0", StoreName(co.Source)), Palette.Callout));
            if (c?.Game is Game ag && !ag.IsApp && !SettingsStore.Data.HidePlayStats && PlayStats.AchievementSummary(ag) is { } earned)
                GpChips.Children.Add(Chip(L10n.Get("Achievements") + " · " + L10n.Format("AchievementsCount", earned.Unlocked, earned.Total), Palette.Callout));
            if (c?.Game is Game pg && PowerService.Supported && !pg.IsApp)
                GpChips.Children.Add(Chip(PowerService.ScarlettControl
                        ? L10n.Get("Performance") + " · " + PowerService.Describe(PowerService.EffectiveWatts(pg, PowerService.Source)) + " " + PowerService.SourceName(PowerService.Source)
                        : L10n.Get("Performance") + " · " + PowerService.OemSoftware,
                    Palette.Callout));

            // Status line
            GpStatus.Text = downloading ? L10n.Format("InstallingFrom0YouCanLeaveThisPage", StoreName(c!.Source))
                : c?.State switch
                {
                    CopyState.Installed when QuickResume.IsSuspended(c.Game!.Key) => L10n.Get("SuspendedWithQuickResumePicksUpWhereYouLeft"),
                    CopyState.Installed => (c.Game!.LastPlayed > 0 ? L10n.Get("LastPlayed2") + RelativeTime.Ago(c.Game.LastPlayed) : L10n.Get("InstalledNotPlayedYet"))
                                           + (!SettingsStore.Data.HidePlayStats && PlayStats.Describe(c.Game) is string played ? L10n.Format("0Played", played) : ""),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithYourGamePassMembership"),
                    CopyState.NotOwned => cheapest?.Offer is StoreOffer lo && lo.PriceText != null
                        ? L10n.Format("LowestPrice0On1", lo.PriceText, StoreName(lo.Source)) + (lo.RegularText != null && lo.RegularText != lo.PriceText ? L10n.Format("Was0", lo.RegularText) : "")
                        : L10n.Format("AvailableOn0", string.Join(", ", copies.Select(x => StoreName(x.Source)).Distinct())),
                    _ => L10n.Get("NotAvailableOnYourStores"),
                };

            // Main button
            GpActions.Visibility = downloading || _host.Launching ? Visibility.Collapsed : Visibility.Visible;
            GpDownload.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            bool play = c?.State == CopyState.Installed;
            GpPrimary.Background = play ? PlayWhite : XboxGreen;
            GpPrimaryText.Foreground = play ? Ink : new SolidColorBrush(Palette.Text);
            GpPrimaryGlyphText.Foreground = play ? Ink : new SolidColorBrush(Palette.Text);
            GpPrimaryGlyph.BorderBrush = play ? Ink : new SolidColorBrush(Palette.Text);
            ApplyPrimaryFace();
            GpPrimaryText.Text = _model.MainButton switch
            {
                GamePageButton.Resume => "Resume",
                GamePageButton.Open => L10n.Get("Open"),
                GamePageButton.Play => L10n.Get("Play"),
                GamePageButton.Install => L10n.Get("Install"),
                GamePageButton.InstallWithGamePass => L10n.Get("InstallWithGamePass"),
                GamePageButton.GetForFree => L10n.Get("GetForFree"),
                GamePageButton.Buy => L10n.Get("Buy") + (c?.Offer?.PriceText is string price ? " · " + price : ""),
                _ => L10n.Get("NotAvailable"),
            };

            // Store picker (which copy)
            GpStore.Visibility = c != null ? Visibility.Visible : Visibility.Collapsed;
            if (c != null)
            {
                GpStoreText.Text = StoreName(c.Source) + (c == cheapest && copies.Count(x => x.State == CopyState.NotOwned) > 1 ? L10n.Get("Lowest") : "")
                                   + (copies.Count > 1 ? L10n.Format("0Options", copies.Count) : "");
                GpStoreIcon.Source = null;
                if (LibraryFeed.StoreIconUrls.TryGetValue(c.Source, out var url))
                    _ = ArtworkService.GetUrlAsync(url, $"storeicon_{c.Source}").ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                    {
                        if (t.Result != null && CurrentCopy == c) GpStoreIcon.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 32 };
                    }), TaskScheduler.Default);
            }

            // Download panel
            if (downloading)
            {
                // Waiting for a game to close isn't downloading: say so, and keep the bar still and empty.
                GpDlTitle.Text = job!.State == DownloadState.WaitingForGame ? L10n.Get("WaitingToStart")
                    : L10n.Get(job.State == DownloadState.Paused ? "PausedStatus" : job.State == DownloadState.Installing ? "InstallingStatus" : "DownloadingStatus") + $"{job.Progress:P0}";
                GpDlDetail.Text = job.State == DownloadState.Downloading
                    ? (job.BytesPerSecond > 0 ? DownloadJob.Size(job.BytesPerSecond) + "/s" : "") + (job.Remaining is TimeSpan left ? " · " + DownloadJob.Eta(left) : "")
                    : job.Status;
                GpDlBar.Value = job.Progress;
                GpDlBar.IsIndeterminate = job.State is DownloadState.Starting or DownloadState.Installing;
                GpDlPauseText.Text = job.State == DownloadState.Paused ? L10n.Get("Resume") : L10n.Get("Pause");
                GpDlPause.Opacity = job.CanPause || job.State == DownloadState.Paused ? 1 : 0.4;
            }

            // Hints: the page covers the frame's footer, so it shows its own.
            RebuildHints();
            UpdatePageFocus();
        }

        /// <summary>The main button's keycap follows the pad like every other prompt: the pad's cross in the
        /// button's own ink — dark on the white Play button, light on green — the letter when not.</summary>
        private void ApplyPrimaryFace()
        {
            bool play = CurrentCopy?.State == CopyState.Installed;
            GpPrimaryGlyph.Child = PadFace.PlayStation ? PlayStationGlyphs.Face("A", 16, dark: play)! : GpPrimaryGlyphText;
        }

        /// <summary>The page's own hint bar, drawn for the pad whose faces are showing; rebuilt as the hints
        /// change and whenever the pad's faces flip.</summary>
        private void RebuildHints()
        {
            var hints = new List<(string Glyph, string Label)>();
            AddHints(hints);
            GpHints.Children.Clear();
            foreach (var (g, l) in hints)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
                sp.Children.Add(PadPanel.Glyph(g));
                sp.Children.Add(new TextBlock { Text = l, FontSize = TypeRamp.Label, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center });
                GpHints.Children.Add(sp);
            }
        }

        private static string StoreName(GameSource s) => UnifiedStore.StoreName(s);

        private static Windows.UI.Color StoreColor(GameSource s) => s switch
        {
            GameSource.Steam => Palette.Store.Steam,
            GameSource.Xbox => Palette.Store.Xbox,
            GameSource.Epic => Palette.Store.Epic,
            GameSource.Gog => Palette.Store.Gog,
            _ => Palette.TextTertiary,
        };

        private static Border Chip(string text, Windows.UI.Color dot) => new()
        {
            Height = 26, Padding = new Thickness(10, 0, 10, 0), CornerRadius = Shape.PillCorner(26),
            Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Pill)),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(dot), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = text, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Foreground = new SolidColorBrush(Palette.TextStrong) },
                },
            },
        };

        // ── Media ───────────────────────────────────────────────────────

        /// <param name="empty">Show no media: the product's are about to be loaded again.</param>
        private void BuildMedia(bool empty = false)
        {
            GpMedia.Children.Clear();
            _mediaFrames.Clear();
            _model.BuildMedia(empty);
            foreach (var media in _model.Media) AddMedia(media.Video, media.Thumb);
            GpMediaLabel.Visibility = _model.Media.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddMedia(bool video, string thumb)
        {
            var img = new Image { Stretch = Stretch.UniformToFill };
            var inner = new Grid { Width = 176, Height = 99, CornerRadius = Shape.CornerSmall, Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { img } };
            if (video) inner.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.TitleLarge });
            var frame = new Border { Child = inner, BorderThickness = Shape.FocusRingThicknessLarge, CornerRadius = Shape.CornerLarge, BorderBrush = NoRing };
            int index = _mediaFrames.Count;
            frame.Tapped += (_, _) => { _model.Run(GamePageViewModel.SelectMedia, index); Viewer.Open(); };
            _mediaFrames.Add(frame);
            GpMedia.Children.Add(frame);
            if (thumb.Length > 0)
                _ = ArtworkService.GetUrlAsync(thumb, "media_" + thumb.GetHashCode().ToString("X8")).ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.Result != null) img.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = 352 };
                }), TaskScheduler.Default);
        }

        // ── Focus and input ─────────────────────────────────────────────

        /// <summary>A button's element on the page: the main button's, or the one registered with that ID.</summary>
        private Border? ButtonFor(string action) => action == GamePageViewModel.Primary
            ? GpPrimary : _registry.Find(ShellContributions.GamePageActions, action)?.Value.Element;

        private void UpdatePageFocus()
        {
            _model.KeepColumnInRange();
            var focused = _model.Zone == GamePageZone.Actions && !_host.Launching && _model.Column < _model.Actions.Count
                ? ButtonFor(_model.Actions[_model.Column]) : null;
            GpPrimary.BorderBrush = GpPrimary == focused ? RingBrush : NoRing;
            foreach (var button in _registry.All(ShellContributions.GamePageActions))
                button.Value.Element.BorderBrush = button.Value.Element == focused ? RingBrush : NoRing;
            GpDescFrame.BorderBrush = _model.Zone == GamePageZone.About ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
            for (int i = 0; i < _mediaFrames.Count; i++)
                _mediaFrames[i].BorderBrush = _model.Zone == GamePageZone.Media && i == _model.MediaIndex ? RingBrush : NoRing;
            if (_model.Zone == GamePageZone.Media && _model.MediaIndex < _mediaFrames.Count)
                _mediaFrames[_model.MediaIndex].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, HorizontalAlignmentRatio = 0.3 });
        }

        private void GamePageInput(PadButton b)
        {
            if (_host.Launching) { _host.LoadingScreenInput(b); return; }
            switch (_model.Zone, b)
            {
                case (_, PadButton.B): Close(returnToCatalog: true); return;
                case (_, PadButton.Menu): _host.OpenOptions(); return;
                case (_, PadButton.Y) when _model.Copies.Count > 1: OpenCopyPicker(); return;
                case (_, PadButton.X) when CurrentJob is DownloadJob xj: CancelPageDownload(xj); return;
                case (GamePageZone.Actions, PadButton.A): _model.Run(GamePageViewModel.Activate); return;
                case (GamePageZone.Media, PadButton.A): Viewer.Open(); return;
                case (GamePageZone.About, PadButton.Up) when GpDescScroll.VerticalOffset > 1:
                    GpDescScroll.ChangeView(null, Math.Max(0, GpDescScroll.VerticalOffset - 110), null); return;
                case (GamePageZone.About, PadButton.Down): GpDescScroll.ChangeView(null, GpDescScroll.VerticalOffset + 110, null); return;
                case (_, PadButton.Left) when _model.Run(GamePageViewModel.Previous): break;
                case (_, PadButton.Right) when _model.Run(GamePageViewModel.Next): break;
                case (_, PadButton.Up) when _model.Run(GamePageViewModel.Up): break;
                case (_, PadButton.Down) when _model.Run(GamePageViewModel.Down): break;
                default: return;
            }
            UiSound.Play(ElementSoundKind.Focus);
            UpdatePageFocus();
        }

        private void GpBack_Tapped(object sender, TappedRoutedEventArgs e) { if (_host.Launching) _host.LoadingScreenInput(PadButton.B); else Close(returnToCatalog: true); }
        private void GpPrimary_Tapped(object sender, TappedRoutedEventArgs e) => PagePrimary();
        private void GpStore_Tapped(object sender, TappedRoutedEventArgs e) => OpenCopyPicker();
        private void GpMore_Tapped(object sender, TappedRoutedEventArgs e) => _host.OpenOptions();
        private void GpDlPause_Tapped(object sender, TappedRoutedEventArgs e) => TogglePageDownload();
        private void GpDlCancel_Tapped(object sender, TappedRoutedEventArgs e) { if (CurrentJob is DownloadJob j) CancelPageDownload(j); }

        /// <summary>A: Play (installed) · Install (owned / Game Pass, downloads right here) · Buy (store checkout).</summary>
        private async void PagePrimary()
        {
            // async void: an error escaping here would end the app. Log it and stay up.
            try { await PagePrimaryAsync(); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] game page action: {ex}"); }
        }

        private async Task PagePrimaryAsync()
        {
            var c = CurrentCopy;
            if (c == null) return;
            switch (c.State)
            {
                case CopyState.Installed when c.Game != null && QuickResume.IsSuspended(c.Game.Key):
                    await _host.ResumeSuspendedAsync(c.Game);
                    break;
                case CopyState.Installed:
                    _host.Launch();
                    break;
                case CopyState.Owned or CopyState.GamePass when c.Item != null:
                    await _host.GetStoreItemAsync(c.Item);
                    Refresh();
                    break;
                case CopyState.NotOwned when c.Offer?.CheckoutUri != null:
                    if (DeviceProfile.IsLivingRoom) { _host.OpenPhoneCheckout(c.Offer.CheckoutUri); break; }
                    // Buying is the one hand-off to a store: its checkout. Come back and the game shows as owned.
                    _host.ShowToast(L10n.Format("OpeningCheckoutOn0", StoreName(c.Source)));
                    _host.OpenUri(c.Offer.CheckoutUri);
                    break;
            }
        }

        private void TogglePageDownload()
        {
            if (CurrentJob is not DownloadJob j) return;
            if (j.State == DownloadState.Paused) DownloadManager.Resume(j);
            else if (j.CanPause) DownloadManager.Pause(j);
            else _host.ShowToast(L10n.Get("SteamDownloadsCanTBePausedFromScarlettYet"));
            Refresh();
        }

        private void CancelPageDownload(DownloadJob j) =>
            _host.Confirm(PanelSide.Right, L10n.Format("CancelDownloading0", j.Title), L10n.Get("CancelDownload"), () => { DownloadManager.Cancel(j); Refresh(); });

        /// <summary>The store picker: every copy (play / install from a store, or buy), cheapest first for buying.</summary>
        private void OpenCopyPicker()
        {
            var copies = _model.Copies;
            if (copies.Count == 0) return;
            bool buying = copies.All(c => c.State == CopyState.NotOwned || c.State == CopyState.GamePass);
            var cheapest = copies.Where(x => x.State == CopyState.NotOwned && x.Offer?.Price != null).OrderBy(x => x.Offer!.Price).FirstOrDefault();
            var rows = copies.Select((c, i) => new PadRow
            {
                Label = StoreName(c.Source),
                Detail = c.State switch
                {
                    CopyState.Installed => L10n.Get("Installed"),
                    CopyState.Owned => L10n.Get("InYourLibraryNotInstalled"),
                    CopyState.GamePass => L10n.Get("IncludedWithGamePass"),
                    _ => c == cheapest ? L10n.Get("LowestPrice") : null,
                },
                Value = () => (i == _model.CopyIndex ? "✓  " : "") + (c.State == CopyState.NotOwned ? c.Offer?.PriceText ?? "" : ""),
                Glyph = "",
                Invoke = () => { _model.Run(GamePageViewModel.SelectCopy, i); _host.ClosePanel(); Refresh(); },
            }).ToList();
            var p = new PadPanel(PanelSide.Right, L10n.Get(buying ? "BuyFrom" : "PlayOrInstallFrom"), GpTitle.Text, 440);
            p.List.SetRows(rows, _model.CopyIndex);
            _host.OpenPanel(p);
        }

        // ── Loading screen ──────────────────────────────────────────────

        /// <summary>Play: the page's own parts step aside for the loading screen, which <see cref="LaunchSurface"/> fills in.</summary>
        public void ShowLoadingScreen()
        {
            GpActions.Visibility = Visibility.Collapsed;
            GpDownload.Visibility = Visibility.Collapsed;
            ShowDetails(false);
            GpLaunch.Visibility = Visibility.Visible;
            GpStatus.Text = "";
        }

        /// <summary>The loading screen gave up or was cancelled: back to the page.</summary>
        public void ShowPageAgain()
        {
            GpLaunch.Visibility = Visibility.Collapsed;
            ShowDetails(true);
            Refresh();
        }

        /// <summary>The description and the media show on the page, and step aside for the loading screen.</summary>
        private void ShowDetails(bool show)
        {
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            GpAbout.Visibility = visibility;
            GpMediaBlock.Visibility = visibility;
        }

        // ── Closing ─────────────────────────────────────────────────────

        /// <summary>
        /// Closes the page; the screen below gets the cursor back. <paramref name="returnToCatalog"/>: with B, so the View all
        /// grid it was opened from comes back.
        /// </summary>
        public void Close(bool returnToCatalog = false)
        {
            if (!_model.IsOpen) return;
            _model.Close();
            _host.CloseOverlay(this);
            _host.RefreshPresentation();
            GamePageOverlay.Opacity = 0;
            GamePageOverlay.IsHitTestVisible = false;
            _host.PageClosed(returnToCatalog);
            UiSound.Play(ElementSoundKind.Hide);
        }
    }
}
