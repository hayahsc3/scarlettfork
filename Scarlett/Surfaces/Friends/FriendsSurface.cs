using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Controls;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Friends tab: the list on the left (LT/RT filters by service), the selected friend's current or last game
    /// filling the right side. The view for <see cref="FriendsViewModel"/>; the friends come from <see cref="FriendsFeed"/>.
    /// Its three parts (the chips, the list and the panel beside it) are arranged from Scarlett Default's
    /// <c>friends.json</c> the first time the page is built, and filled again on every build after.
    /// </summary>
    internal sealed class FriendsSurface : ISurface, IWarmSurface, IFocusSurface, ILayoutSurface
    {
        /// <summary>The list, as the tab's layout names it: the one region, where the cursor starts.</summary>
        public FocusGraph Focus { get; }

        /// <summary>The regions a theme's Friends layout draws itself (a list of friends, a button), once it is drawn; null under Scarlett Default.</summary>
        private DrawnRegions? _drawn;

        public RenderedLayout? Drawn => _drawn?.Layout;

        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);

        private readonly IShellHost _host;
        private readonly FriendsFeed _feed;
        private readonly Grid _view;
        private readonly FriendsViewModel _model;
        private readonly SurfaceLayoutResult _layout;

        private readonly List<Border> _rows = new();
        private ScrollViewer? _scroll;
        // The parts, made and arranged the first time the page is built: the chips, the list's place (it holds the list's
        // scroll, which is made again on every build, as before) and the panel beside it.
        private StackPanel? _filters;
        private Grid? _list;
        private Grid? _spotlight;
        private string? _builtKey;

        /// <param name="view">The tab's page (ShellPage.xaml), arranged from its layout when the page is first built.</param>
        /// <param name="layouts">Where the shell's screens take their layouts from at start-up (the start's theme and Scarlett Default), which the tab's layout is resolved from.</param>
        public FriendsSurface(IShellHost host, FriendsFeed feed, Grid view, LayoutSources layouts)
        {
            _host = host;
            _feed = feed;
            _view = view;
            _model = new FriendsViewModel(() => feed.People, host.OpenTitle, host.OpenUri);
            // Resolved now, as the cursor needs the regions before the tab is first shown; drawn when the page is first built.
            _layout = layouts.Resolve(FriendsLayout.Surface, FriendsLayout.Resolve);
            var plan = _layout.Plan ?? FriendsLayout.LastResort();
            Focus = DrawnRegions.HasGeneric(plan) ? DrawnRegions.Focus(plan, _model, () => _drawn) : FriendsLayout.Focus(plan);
            feed.Changed += () =>
            {
                if (_host.IsShowing(this)) Build();
                else _host.WarmSoon(this);
            };
        }

        public string Id => "friends";
        public FrameworkElement View => _view;
        public string? FocusId => _model.SelectedKey;

        public void Activate()
        {
            if (!_feed.Loaded) _feed.RefreshSoon();
            // Rebuilding the page (rows, avatars) on every visit cost 100+ ms at low power: only when what it shows changed.
            if (_builtKey != _model.ContentKey(RelativeTime.AgoLower)) Build();
            _ = _feed.RefreshAsync();
        }

        public void Deactivate() { }

        // With the friends Scarlett already has: the lists themselves are only asked for when the tab is opened.
        public void Warm()
        {
            if (_builtKey != _model.ContentKey(RelativeTime.AgoLower)) Build();
        }

        public bool HandleInput(PadButton button)
        {
            if (_drawn != null && _drawn.Input(_host, this, button)) return true;
            switch (button)
            {
                case PadButton.LT: if (_model.Run(FriendsViewModel.FilterPrevious)) Filtered(); return true;
                case PadButton.RT: if (_model.Run(FriendsViewModel.FilterNext)) Filtered(); return true;
                case PadButton.B: _host.GoHome(); return true;
                case PadButton.Up when _model.Run(FriendsViewModel.SelectPrevious): break;
                case PadButton.Up: _host.Leave(button); return true;
                case PadButton.Down when _model.Run(FriendsViewModel.SelectNext): break;
                case PadButton.Down: return true;
                case PadButton.A: _model.Run(FriendsViewModel.Play); return true;
                case PadButton.Y: _model.Run(FriendsViewModel.Profile); return true;
                default: return false;
            }
            UiSound.Play(ElementSoundKind.Focus);
            ShowSpotlight();
            RefreshFocus();
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            if (_model.Selected is Person p)
            {
                if (p.ShownGame is string game) hints.Add(("A", L10n.Get(_host.EntryForTitle(game)?.Installed == true ? "Play" : "Open") + " " + game));
                hints.Add(("Y", L10n.Get("Profile")));
            }
            if (_model.FilterOptions().Count > 1) hints.Add(("LT RT", L10n.Get("Filter")));
            hints.Add(("B", L10n.Get("Home")));
        }

        public void RefreshFocus()
        {
            bool content = _host.HasFocus(this);
            for (int i = 0; i < _rows.Count; i++)
            {
                bool selected = i == _model.Index;
                _rows[i].BorderBrush = selected && content ? Palette.FocusRingBrush : NoRing;
                _rows[i].Background = selected ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)) : null;
            }
            if (_model.Index < _rows.Count && _scroll is { } scroll)
            {
                var row = _rows[_model.Index];
                void Follow()
                {
                    if (scroll.Content is not UIElement list || scroll.ViewportHeight <= 0) return;
                    double y = row.TransformToVisual(list).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    // Keep the selected friend about a third of the way down the list.
                    scroll.ChangeView(null, Math.Max(0, y - scroll.ViewportHeight * 0.35), null, false);
                }
                if (scroll.ViewportHeight > 0) Follow();
                else scroll.Loaded += (_, _) => Follow();
            }
            _drawn?.ShowCursor(_host, this);
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        private void Filtered()
        {
            Build();
            UiSound.Play(ElementSoundKind.MoveNext);
        }

        // ── Page ────────────────────────────────────────────────────────

        private void Build()
        {
            _model.Refresh();
            if (_spotlight == null) Arrange();

            _filters!.Children.Clear();
            if (_feed.People.Count > 0) FilterChips(_filters);

            _rows.Clear();
            var list = new StackPanel { Spacing = 2, Padding = new Thickness(0, 0, 8, 8) };
            void Section(string title, IReadOnlyList<Person> group, bool green = false)
            {
                if (group.Count == 0) return;
                list.Children.Add(new TextBlock
                {
                    Text = $"{title} · {group.Count}", FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Margin = new Thickness(12, 10, 0, 4),
                    Foreground = green ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary),
                });
                foreach (var p in group) list.Children.Add(FriendRow(p));
            }
            Section(L10n.Get("PlayingNow"), _model.Playing, green: true);
            Section(L10n.Get("Online"), _model.Online);
            Section(L10n.Get("Offline"), _model.Offline);
            _scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled };
            _list!.Children.Clear();
            _list.Children.Add(_scroll);

            ShowSpotlight();
            RefreshFocus();
            _builtKey = _model.ContentKey(RelativeTime.AgoLower);
        }

        /// <summary>
        /// Makes the three parts and moves them where the tab's layout puts them in the view, once, the first time the page
        /// is built (nothing is made before then, as before). Logged as "[Layout] friends: … ms"; the resolve was done
        /// when the tab was made, so it shows as 0.
        /// </summary>
        private void Arrange()
        {
            _filters = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _list = new Grid();
            _spotlight = new Grid { CornerRadius = Theming.Shape.CornerXXL, Background = new SolidColorBrush(Palette.Surface) };
            var drawn = SurfaceArrangement.Draw(FriendsLayout.Surface, _layout, FriendsLayout.LastResort, _view,
                new SurfaceBinding
                {
                    Model = _model,
                    Items = Items,
                    Parts = new Dictionary<string, FrameworkElement>
                    {
                        [FriendsLayout.Filters] = _filters, [FriendsLayout.List] = _list, [FriendsLayout.Spotlight] = _spotlight,
                    },
                    Dispatcher = _view.DispatcherQueue,
                });
            _drawn = DrawnRegions.Of(drawn);
        }

        private Border FriendRow(Person p)
        {
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(10, 7, 10, 7) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var face = Avatar(p, 40);
            if (!p.Online) face.Opacity = 0.7;
            row.Children.Add(face);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Name, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = StatusLine(p), FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var badge = new Border
            {
                BorderBrush = new SolidColorBrush(Palette.Border), BorderThickness = new Thickness(1),
                CornerRadius = Theming.Shape.CornerLarge, Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = p.ServiceName, FontSize = TypeRamp.Caption, Foreground = new SolidColorBrush(Palette.TextSecondary) },
            };
            Grid.SetColumn(badge, 2);
            row.Children.Add(badge);
            var view = new Border { CornerRadius = Theming.Shape.CornerLarge, BorderThickness = Theming.Shape.FocusRingThickness, BorderBrush = NoRing, Child = row, Tag = p };
            int index = _rows.Count;
            view.Tapped += (_, _) =>
            {
                _model.Run(FriendsViewModel.SelectAt, index);
                ShowSpotlight();
                RefreshFocus();
            };
            _rows.Add(view);
            return view;
        }

        /// <summary>A friend's fields (<c>friends.people</c> and the groups, <c>friends.selected</c>) for a layout's templates, in the tab's own words.</summary>
        public static readonly IItemProjection Items = new FriendProjection(StatusLine);

        private static string StatusLine(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            if (p.LastGame != null) return p.LastSeen is DateTimeOffset s ? $"{p.LastGame} · {RelativeTime.AgoLower(s)}" : L10n.Format("LastPlayed0", p.LastGame);
            return p.LastSeen is DateTimeOffset seen ? L10n.Format("LastOnline0", RelativeTime.AgoLower(seen)) : L10n.Get("Offline");
        }

        private void ShowSpotlight()
        {
            if (_spotlight is not { } host) return;
            host.Children.Clear();
            if (_model.Selected is not Person p)
            {
                string message = !_feed.Loaded ? L10n.Get("CheckingYourFriends")
                    : _feed.AnyLinked ? L10n.Get("NoFriendsToShowYet")
                    : L10n.Get("LinkSteamEpicOrXboxInSettings");
                host.Children.Add(new TextBlock
                {
                    Text = message, FontSize = TypeRamp.Subtitle, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40),
                });
                return;
            }

            if (p.ShownGame is string game)
            {
                // A faint copy of the game's background fills the panel; the game itself is shown as square art.
                var backdrop = new Image { Stretch = Stretch.UniformToFill, Opacity = 0 };
                backdrop.OpacityTransition = new ScalarTransition { Duration = Motion.Normal };
                host.Children.Add(backdrop);
                string key = UnifiedStore.Key(game);
                var dispatcher = _view.DispatcherQueue;
                _ = Task.Run(async () =>
                {
                    var path = await ArtworkService.StoreArtAsync(null, game, ArtKind.Hero, $"store_u_{key}_hero");
                    if (path != null) dispatcher.TryEnqueue(() =>
                    {
                        if (_model.SelectedKey != p.Key) return;
                        backdrop.Source = new BitmapImage { UriSource = new Uri(path), DecodePixelWidth = 960 };
                        backdrop.Opacity = 0.18;
                    });
                });
            }

            var layout = new Grid { Padding = new Thickness(32), RowSpacing = 24 };
            layout.RowDefinitions.Add(new RowDefinition());
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            if (p.ShownGame is string shown)
            {
                var entry = _host.EntryForTitle(shown);
                var gameRow = new Grid { ColumnSpacing = 28, VerticalAlignment = VerticalAlignment.Top };
                gameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                gameRow.ColumnDefinitions.Add(new ColumnDefinition());
                var tile = new Grid
                {
                    Width = 300, Height = 300, CornerRadius = Theming.Shape.CornerXL,
                    Background = new SolidColorBrush(Palette.SurfaceRaised),
                };
                // Home's square tiles: SteamGridDB's square art, or the game's background with its logo on top.
                var probe = entry?.Primary ?? new Game { Name = shown, Source = GameSource.Manual, Key = "friend:" + UnifiedStore.Key(shown) };
                _ = _host.LoadSquareArtAsync(probe, tile);
                gameRow.Children.Add(tile);

                var about = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                about.Children.Add(new TextBlock
                {
                    Text = L10n.Get(p.Game != null ? "PlayingNowUpper" : "LastPlayedUpper"), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, CharacterSpacing = TypeRamp.OverlineSpacing,
                    Foreground = p.Game != null ? Palette.AccentBrush : new SolidColorBrush(Palette.TextSecondary),
                });
                about.Children.Add(new TextBlock { Text = shown, FontSize = TypeRamp.Headline, FontWeight = TypeRamp.Bold, TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis });
                about.Children.Add(new TextBlock
                {
                    Text = entry == null ? L10n.Get("NotInYourLibrary") : entry.Installed ? L10n.Get("Installed") : L10n.Get("YouOwnIt"),
                    FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Palette.TextSecondary),
                });
                Grid.SetColumn(about, 1);
                gameRow.Children.Add(about);
                layout.Children.Add(gameRow);
            }

            var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, VerticalAlignment = VerticalAlignment.Bottom };
            var face = Avatar(p, 72);
            who.Children.Add(new Border
            {
                CornerRadius = Theming.Shape.PillCorner(78), Padding = new Thickness(3), Child = face,
                BorderThickness = new Thickness(3), BorderBrush = p.Online ? Palette.AccentBrush : NoRing,
            });
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            name.Children.Add(new TextBlock { Text = p.Name, FontSize = TypeRamp.Headline, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis });
            name.Children.Add(new TextBlock { Text = p.ServiceName + " · " + SpotlightStatus(p), FontSize = TypeRamp.BodyLarge, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap });
            who.Children.Add(name);
            Grid.SetRow(who, 1);
            layout.Children.Add(who);
            host.Children.Add(layout);
            _host.UpdateFooter();
        }

        private static string SpotlightStatus(Person p)
        {
            if (p.Game != null) return L10n.Format("Playing0", p.Game);
            if (p.Online) return L10n.Get("Online");
            string when = p.LastSeen is DateTimeOffset s ? RelativeTime.AgoLower(s) : "";
            if (p.LastGame != null) return when.Length > 0 ? L10n.Format("LastPlayed0On1", p.LastGame, when) : L10n.Format("LastPlayed0", p.LastGame);
            return when.Length > 0 ? L10n.Format("LastOnline0", when) : L10n.Get("Offline");
        }

        /// <summary>LT, a chip per filter with how many friends it shows, and RT, into the chips' part.</summary>
        private void FilterChips(StackPanel chips)
        {
            chips.Children.Add(PadPanel.Glyph("LT"));
            foreach (var (filter, count) in _model.FilterOptions())
            {
                bool on = filter == _model.Filter;
                var chip = new Border
                {
                    CornerRadius = Theming.Shape.CornerXXL, Padding = new Thickness(14, 6, 14, 6),
                    Background = new SolidColorBrush(on ? Palette.Selection : Palette.LightAt(Theming.Opacity.Fill)),
                    Child = new TextBlock
                    {
                        Text = filter is FriendService s ? $"{s} {count}" : L10n.Format("All0", count),
                        FontSize = TypeRamp.BodySmall, FontWeight = on ? TypeRamp.SemiBold : TypeRamp.Regular,
                        Foreground = new SolidColorBrush(on ? Palette.TextOnLight : Palette.TextSecondary),
                    },
                };
                chip.Tapped += (_, _) => { if (_model.Run(FriendsViewModel.FilterSet, filter)) Filtered(); };
                chips.Children.Add(chip);
            }
            chips.Children.Add(PadPanel.Glyph("RT"));
        }

        /// <summary>The friend's picture over a coloured initial (shown while it loads, or when there's no picture).</summary>
        private static Grid Avatar(Person p, double size)
        {
            var face = new Grid { Width = size, Height = size };
            int hash = 0;
            foreach (char c in p.Key) hash = unchecked(hash * 31 + c);
            face.Children.Add(new Ellipse { Fill = new SolidColorBrush(Palette.Avatars[(hash & int.MaxValue) % Palette.Avatars.Length]) });
            var initial = p.Name.FirstOrDefault(char.IsLetterOrDigit);
            face.Children.Add(new TextBlock
            {
                Text = initial == default ? "?" : char.ToUpperInvariant(initial).ToString(), FontSize = size * 0.38, FontWeight = TypeRamp.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            if (p.Avatar is string url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
                face.Children.Add(new Ellipse
                {
                    Fill = new ImageBrush { ImageSource = new BitmapImage(uri) { DecodePixelWidth = (int)(size * 2) }, Stretch = Stretch.UniformToFill },
                });
            if (p.Online && size < 60)
                face.Children.Add(new Ellipse
                {
                    Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -1, -1),
                    Fill = Palette.AccentBrush, Stroke = new SolidColorBrush(Palette.TextOnLight), StrokeThickness = 2,
                });
            return face;
        }
    }
}
