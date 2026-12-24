using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;

namespace Scarlett.Surfaces
{
    // The game page's times to beat (docs/time-to-beat.md): a strip beside the buttons, one column for each time that is
    // known, with a bar over it that fills with the player's own hours. Nothing on it takes the cursor. A layout without
    // the part (gamepage.times) has a chip by the title instead. It gives way: narrower when the buttons or the status line
    // need the room, and not there at all when there isn't enough, or while the page downloads or starts the game.
    internal sealed partial class GamePageSurface
    {
        /// <summary>The layout places the strip.</summary>
        private bool _placesTimes;
        /// <summary>What the strip was last built from, so a refresh with the same leaves it.</summary>
        private string? _timesFrom;
        /// <summary>The strip's and the buttons' tops as the layout gave them: when the page moves its buttons, the strip goes along.</summary>
        private double _timesTop, _timesButtonsTop;
        private bool _timesFitQueued;
        /// <summary>How far the shade behind the strip reaches past its text.</summary>
        private const double TimesShadeX = 14, TimesShadeY = 10;

        private void PrepareTimes(LayoutPlan layout)
        {
            _host.Lifetime.On(() => GameTimesService.Changed += OnTimesChanged, () => GameTimesService.Changed -= OnTimesChanged, "GameTimesService.Changed");
            _placesTimes = GamePageLayout.PlacesTimes(layout);
            GpTimes.Visibility = Visibility.Collapsed;
            if (!_placesTimes) return;
            GpTimes.Height = Metrics.GamePage.TimesHeight;
            // Without a width of its own the place would be as narrow as what is in it.
            if (double.IsNaN(GpTimes.Width) && GpTimes.HorizontalAlignment != HorizontalAlignment.Stretch) GpTimes.Width = Metrics.GamePage.TimesMaxWidth;
            GpTimes.SizeChanged += (_, _) => FitTimes();
            GpActions.SizeChanged += (_, _) => FitTimes();
            // The logo comes in later than the name, and moves the status line.
            if (GpStatus.Parent is FrameworkElement title) title.SizeChanged += (_, _) => QueueTimesFit();
            GamePageOverlay.SizeChanged += (_, _) => QueueTimesFit();
            if (GpTimes.VerticalAlignment != VerticalAlignment.Top || GpActions.VerticalAlignment != VerticalAlignment.Top
                || !ReferenceEquals(GpTimes.Parent, GpActions.Parent)
                || !GameTimesFit.GoesWithButtons(GpTimes.Margin.Top, GpTimes.Height, GpActions.Margin.Top, GpPrimary.Height)) return;
            (_timesTop, _timesButtonsTop) = (GpTimes.Margin.Top, GpActions.Margin.Top);
            GpActions.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, (_, _) =>
            {
                var margin = GpTimes.Margin;
                margin.Top = _timesTop + GpActions.Margin.Top - _timesButtonsTop;
                GpTimes.Margin = margin;
                QueueTimesFit();
            });
        }

        private void OnTimesChanged() => DispatcherQueue.TryEnqueue(Refresh);

        /// <summary>A game's times whatever is turned off, for its options: with its page open, by all that the page knows of it.</summary>
        public GameTimes? TimesOf(Game g)
        {
            if (_model.IsOpen && _model.Entry is { } open && open.Games.Contains(g)) return GameTimesService.Of(_model.Product, open);
            // With its page closed, what the page last found of it.
            var entry = _library.EntryFor(g);
            var key = UnifiedStore.Key(entry.MatchName is { Length: > 0 } name ? name : entry.Name);
            var product = _libraryProducts.TryGet(key, out var kept) ? kept.Product : _store.Games.GetValueOrDefault(key);
            return GameTimesService.Of(product, entry);
        }

        /// <summary>The keys of every copy of a game that is installed, its own among them.</summary>
        public IReadOnlyList<string> CopiesOf(Game g) =>
            _library.EntryFor(g).Games.Select(copy => copy.Key).Append(g.Key).Distinct().ToList();

        /// <summary>The time a layout without the strip says in its chips, or null.</summary>
        private static string? TimesChip(GameTimes? times) =>
            times?.Usual is int minutes ? L10n.Format("GamePageTimesChip0", HoursText(minutes)) : null;

        private static string HoursText(int minutes) => L10n.Format("PlaytimeHours", GameTimes.Hours(minutes));

        private static string TimesLabel(GameTimeKind kind) => L10n.Get(kind switch
        {
            GameTimeKind.Story => "GamePageTimesStory",
            GameTimeKind.Extras => "GamePageTimesExtras",
            _ => "GamePageTimesEverything",
        });

        /// <summary>The strip for the copy picked: its times, and the bars when the player has played it and shows time played.</summary>
        private void RefreshTimes(GameTimes? times, Game? game, bool buttonsShow)
        {
            if (!_placesTimes) return;
            if (times == null || !buttonsShow)
            {
                HideTimes();
                return;
            }
            long played = game != null && !SettingsStore.Data.HidePlayStats ? PlayStats.SecondsPlayed(game) ?? 0 : 0;
            string? own = played > 0 ? PlayStats.Describe(game!) : null;
            var from = string.Join("\n", times, played, own, Palette.OverlayLight, Palette.TextStrong, Palette.ShadeAt(Theming.Opacity.Pill));
            GpTimes.Visibility = Visibility.Visible;
            if (from != _timesFrom)
            {
                _timesFrom = from;
                GpTimes.Children.Clear();
                GpTimes.Children.Add(TimesStrip(times, played, own));
            }
            QueueTimesFit(); // the status line beside it may have changed
        }

        private void HideTimes()
        {
            GpTimes.Visibility = Visibility.Collapsed;
            GpTimes.Children.Clear();
            _timesFrom = null;
        }

        private static StackPanel TimesStrip(GameTimes times, long played, string? own)
        {
            static TextBlock Text(string text, double size, Windows.UI.Color colour) => new()
            {
                Text = text, FontSize = size, Foreground = new SolidColorBrush(colour), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var heading = new Grid { ColumnSpacing = 12 };
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = Text(L10n.Get("GamePageTimesHeading"), TypeRamp.Label, Palette.TextTertiary);
            title.FontWeight = TypeRamp.SemiBold;
            title.CharacterSpacing = TypeRamp.OverlineSpacing;
            heading.Children.Add(title);
            if (own != null)
            {
                var mine = Text(L10n.Format("GamePageTimesPlayed0", own), TypeRamp.Label, Palette.TextStrong);
                Grid.SetColumn(mine, 1);
                heading.Children.Add(mine);
            }

            var columns = new Grid { ColumnSpacing = Metrics.GamePage.TimesGap };
            var known = times.Known();
            var filled = times.Filled(played);
            for (int i = 0; i < known.Count; i++)
            {
                columns.ColumnDefinitions.Add(new ColumnDefinition());
                var column = new StackPanel();
                if (own != null) column.Children.Add(TimesBar(filled[i]));
                var hours = Text(HoursText(known[i].Minutes), TypeRamp.TitleSmall, Palette.Text);
                hours.FontWeight = TypeRamp.Bold;
                hours.TextTrimming = TextTrimming.None;
                column.Children.Add(hours);
                column.Children.Add(Text(TimesLabel(known[i].Kind), TypeRamp.Label, Palette.TextSecondary));
                Grid.SetColumn(column, i);
                columns.Children.Add(column);
            }
            // Its foot is level with the buttons', with or without bars. The chips' shade is behind it, reaching out of its
            // place on every side, as the art can be white here. Out of sight until it is known to fit.
            return new StackPanel
            {
                Padding = new Thickness(TimesShadeX, TimesShadeY, TimesShadeX, TimesShadeY), Margin = new Thickness(-TimesShadeX, -TimesShadeY, -TimesShadeX, -TimesShadeY),
                Background = new SolidColorBrush(Palette.ShadeAt(Theming.Opacity.Pill)), CornerRadius = Shape.CornerLarge,
                Spacing = own != null ? 7 : 4, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
                Opacity = 0, Children = { heading, columns },
            };
        }

        private static Grid TimesBar(double filled)
        {
            const double height = 4;
            var bar = new Grid { Height = height, Margin = new Thickness(0, 0, 0, 4) };
            bar.Children.Add(new Border { CornerRadius = Shape.PillCorner(height), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) });
            if (filled <= 0) return bar;
            var fill = new Grid();
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(filled, GridUnitType.Star) });
            fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - filled, GridUnitType.Star) });
            // However little was played, it can be seen.
            fill.Children.Add(new Border { CornerRadius = Shape.PillCorner(height), Background = new SolidColorBrush(Palette.OverlayLight), MinWidth = height });
            bar.Children.Add(fill);
            return bar;
        }

        /// <summary>Fits the strip once the page has been laid out as it now is.</summary>
        private void QueueTimesFit()
        {
            if (!_placesTimes || _timesFitQueued || GpTimes.Visibility != Visibility.Visible) return;
            _timesFitQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                _timesFitQueued = false;
                GamePageOverlay.UpdateLayout(); // nothing promises that it has been laid out by now
                FitTimes();
            });
        }

        /// <summary>
        /// The strip as wide as its place and its widest let it be, but clear of the buttons and of the title and status line
        /// where they reach as far down; not shown when that leaves its columns too narrow to read.
        /// </summary>
        private void FitTimes()
        {
            if (GpTimes.Visibility != Visibility.Visible || GpTimes.ActualWidth <= 0 || GpTimes.Children.FirstOrDefault() is not StackPanel strip) return;
            GameTimesFit.Box Place(FrameworkElement e)
            {
                var its = e.TransformToVisual(GamePageOverlay)
                    .TransformBounds(new Rect(0, 0, e is TextBlock ? Math.Min(e.ActualWidth, e.DesiredSize.Width) : e.ActualWidth, e.ActualHeight));
                return new(its.Left, its.Top, its.Right, its.Bottom);
            }
            var others = new FrameworkElement[] { GpActions, GpStatus, GpTitle, GpLogo }.Where(e => e.Visibility == Visibility.Visible).Select(Place);
            var width = GameTimesFit.Width(Place(GpTimes), others, ((Grid)strip.Children[1]).ColumnDefinitions.Count,
                Metrics.GamePage.TimesMaxWidth, Metrics.GamePage.TimesClear, Metrics.GamePage.TimesLeastColumn);
            strip.Opacity = width != null ? 1 : 0;
            if (width is double fits) strip.Width = fits + 2 * TimesShadeX;
        }
    }
}
