using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Updates;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    // Library → Updates: the installed games with an update (GameUpdates), in Downloads' place and drawn like it.
    internal sealed partial class LibrarySurface
    {
        private int _upRow;   // -1 = "Update all / Check now", 0.. = games
        private int _upCol;   // 0 = update, 1 = skip
        private sealed record UpdateRow(Game Game, Border Frame, TextBlock Status, ProgressBar Bar, Border Update, TextBlock UpdateText, FontIcon UpdateIcon, Border Skip);
        private readonly List<UpdateRow> _upRows = new();
        private Border? _updateAll, _checkNow;
        private TextBlock? _checkedText;

        private bool InUpdates => _host.IsShowing(this) && _model.Section == LibraryViewModel.Updates;

        /// <summary>A list of rows (Updates or Downloads) is in the grid's place.</summary>
        private bool InList => InDownloads || InUpdates;

        private Game? FocusedUpdate => _upRow >= 0 && _upRow < _upRows.Count ? _upRows[_upRow].Game : null;

        /// <summary>An update was found, skipped or installed: the list, the rail's count and the covers' marks follow.</summary>
        public void UpdatesChanged()
        {
            foreach (var item in _keptItems.Values.Concat(_grid.Items)) item.HasUpdate = HasUpdate(item.Tag);
            if (_model.Section == LibraryViewModel.Updates)
            {
                if (!_host.LauncherIsActive || !_host.IsShowing(this)) _dirty = true;
                else Build();
            }
            else UpdateRailCount(LibraryViewModel.Updates);
        }

        /// <summary>A cover has the mark when an installed copy of its game has an update the player hasn't skipped.</summary>
        private static bool HasUpdate(object? tag) => tag switch
        {
            LibraryEntry entry => entry.Games.Any(g => GameUpdates.For(g) != null),
            Game game => GameUpdates.For(game) != null,
            _ => false,
        };

        /// <summary>"Update all / Check now" on top, then a row for each game.</summary>
        private void BuildUpdates()
        {
            GameUpdates.CheckIfDue();
            var listed = GameUpdates.Listed();
            if (FocusedUpdate is { } focused && listed.FindIndex(l => l.Game.Key == focused.Key) is >= 0 and int at) _upRow = at;
            _upRow = Math.Clamp(_upRow, -1, listed.Count - 1);
            _downloadsList.Children.Clear();
            _upRows.Clear();
            SetText(_count, listed.Count == 0 ? "" : listed.Count == 1 ? L10n.Get("OneUpdate") : L10n.Format("0Updates", listed.Count));

            _updateAll = ActionButton("\uE896", L10n.Get("UpdateAll"), out _, out _, () => { _upRow = -1; _upCol = 0; UpdateInput(PadButton.A); });
            _checkNow = ActionButton("\uE72C", L10n.Get("CheckNow"), out _, out _, () => { _upRow = -1; _upCol = 1; UpdateInput(PadButton.A); });
            _checkedText = new TextBlock { FontSize = TypeRamp.BodySmall, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            _downloadsList.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 6), Children = { _updateAll, _checkNow, _checkedText },
            });
            if (GameUpdates.EpicNotChecked) _downloadsList.Children.Add(Note(L10n.Get("EpicUpdatesNotChecked"), TypeRamp.Body));
            if (listed.Count == 0) _downloadsList.Children.Add(Note(L10n.Get("NoGameUpdates"), TypeRamp.Subtitle));

            for (int i = 0; i < listed.Count; i++) _downloadsList.Children.Add(UpdateRowFor(listed[i].Game, i));
            _downloadsList.Children.Add(Note(L10n.Get("UpdatesInOtherLaunchers"), TypeRamp.BodySmall));
            RefreshUpdateRows();
        }

        private static TextBlock Note(string text, double size) =>
            new() { Text = text, FontSize = size, Opacity = 0.75, TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(4, 12, 0, 6) };

        private Border UpdateRowFor(Game game, int row)
        {
            var art = new Image { Stretch = Stretch.UniformToFill };
            var artBox = new Grid { Width = 128, Height = 72, CornerRadius = Shape.CornerMedium, Background = new SolidColorBrush(Palette.ArtPlaceholder), Children = { art } };
            ShowWideArt(game, art, 256);
            var status = new TextBlock { FontSize = TypeRamp.BodySmall, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis };
            var bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 1, Foreground = new SolidColorBrush(Palette.OverlayLight), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)) };
            var info = new StackPanel
            {
                Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = StoreName(game.Source), FontSize = TypeRamp.Label, Opacity = 0.6 },
                    new TextBlock { Text = game.Name, FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                    status, bar,
                },
            };
            var update = ActionButton("\uE896", "", out var updateText, out var updateIcon, () => { _upRow = row; _upCol = 0; UpdateInput(PadButton.A); });
            var skip = ActionButton("\uE893", L10n.Get("SkipUpdate"), out _, out _, () => { _upRow = row; _upCol = 1; UpdateInput(PadButton.A); });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { update, skip } };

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
                Child = grid, CornerRadius = Shape.CornerXL, BorderThickness = Shape.FocusRingThickness, Background = new SolidColorBrush(Palette.LightAt(0x0D)),
            };
            _upRows.Add(new(game, frame, status, bar, update, updateText, updateIcon, skip));
            return frame;
        }

        /// <summary>An installed game's own wide art, or its cover.</summary>
        private void ShowWideArt(Game game, Image image, int width) =>
            _ = Task.Run(async () => await ArtworkService.GetAsync(game, ArtKind.Hero) ?? await LibraryFeed.CoverArtAsync(game))
                .ContinueWith(t => _view.DispatcherQueue.TryEnqueue(() =>
                {
                    if (t.IsCompletedSuccessfully && t.Result != null) image.Source = new BitmapImage { UriSource = new Uri(t.Result), DecodePixelWidth = width };
                }), TaskScheduler.Default);

        /// <summary>The rows' words, buttons and focus rings, in place (also on every step of a download).</summary>
        private void RefreshUpdateRows()
        {
            bool content = _host.HasFocus(this) && InUpdates;
            if (_updateAll != null)
            {
                _updateAll.Opacity = GameUpdates.Startable().Count > 0 ? 1 : 0.4;
                _updateAll.BorderBrush = content && _upRow == -1 && _upCol == 0 ? Palette.FocusRingBrush : NoRing;
            }
            if (_checkNow != null) _checkNow.BorderBrush = content && _upRow == -1 && _upCol == 1 ? Palette.FocusRingBrush : NoRing;
            if (_checkedText != null)
                SetText(_checkedText, GameUpdates.Checking ? L10n.Get("CheckingForUpdates")
                    : GameUpdates.CheckedAt is long at ? L10n.Format("LastCheck0", RelativeTime.Ago(at)) : L10n.Get("NotCheckedYet"));

            for (int i = 0; i < _upRows.Count; i++)
            {
                var r = _upRows[i];
                if (GameUpdates.For(r.Game) is not { } update) continue; // over: the list is built again in a moment
                var job = GameUpdates.Job(r.Game);
                SetText(r.Status, job?.Status ?? UpdateText.Status(r.Game, update));
                SetText(r.UpdateText, job != null ? L10n.Get("StopUpdate") : UpdateText.Button(r.Game, update));
                r.UpdateIcon.Glyph = job != null ? "\uE711" : "\uE896";
                r.Bar.Visibility = job != null ? Visibility.Visible : Visibility.Collapsed;
                r.Bar.Value = job?.Progress ?? 0;
                r.Bar.IsIndeterminate = job?.State is DownloadState.Starting or DownloadState.Installing;
                r.Skip.Opacity = CanSkip(r.Game, update) ? 1 : 0.35;
                r.Frame.BorderBrush = content && i == _upRow ? new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)) : NoRing;
                r.Update.BorderBrush = content && i == _upRow && _upCol == 0 ? Palette.FocusRingBrush : NoRing;
                r.Skip.BorderBrush = content && i == _upRow && _upCol == 1 ? Palette.FocusRingBrush : NoRing;
            }
            if (content && FocusedUpdate != null)
                _upRows[_upRow].Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.3 });
            if (_host.IsShowing(this)) _host.UpdateFooter();
        }

        /// <summary>Not one that is cut off or already going.</summary>
        private static bool CanSkip(Game game, GameUpdate update) => update.Phase != GameUpdatePhase.Interrupted && GameUpdates.Job(game) == null;

        /// <summary>Returns false when focus should leave the list (left edge / top).</summary>
        private bool UpdateInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.Up when _upRow > -1: _upRow--; break;
                case PadButton.Up: return false;
                case PadButton.Down when _upRow < _upRows.Count - 1: _upRow++; break;
                case PadButton.Left when _upCol > 0: _upCol--; break;
                case PadButton.Left: return false;
                case PadButton.Right when _upCol < 1: _upCol++; break;
                case PadButton.A when _upRow == -1 && _upCol == 0: UpdateAll(); return true;
                case PadButton.A when _upRow == -1: _ = CheckNowAsync(); return true;
                case PadButton.A when FocusedUpdate is { } game && _upCol == 0: _host.UpdateGame(game); return true;
                case PadButton.A or PadButton.X when FocusedUpdate is { } game: _host.SkipUpdate(game); return true;
                default: return true;
            }
            UiSound.Play(ElementSoundKind.Focus);
            RefreshUpdateRows();
            return true;
        }

        private static void UpdateAll()
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            DownloadManager.AskedForAll(); // those already running by themselves are among them
            foreach (var game in GameUpdates.Startable()) GameUpdates.Start(game, together: true);
        }

        private async Task CheckNowAsync()
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (!await GameUpdates.CheckAsync(byPlayer: true)) _host.ShowToast(L10n.Get("UpdatesNotCheckedDuringAGame"));
        }

        private void AddUpdateHints(List<(string Glyph, string Label)> hints)
        {
            hints.Add(("A", L10n.Get("Select")));
            if (FocusedUpdate is { } game && GameUpdates.For(game) is { } update && CanSkip(game, update)) hints.Add(("X", L10n.Get("SkipUpdate")));
            hints.Add(("B", L10n.Get("Home")));
        }
    }
}
