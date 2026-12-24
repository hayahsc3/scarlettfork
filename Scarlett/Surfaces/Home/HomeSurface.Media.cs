using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Home's strip of screenshots and trailers (<c>home.hero.media</c>), for themes whose layout places it. Without the
    /// part <see cref="_homeMediaPart"/> is null and nothing here does any work.
    /// </summary>
    internal sealed partial class HomeSurface
    {
        /// <summary>How long the hero stays on a game before its media are looked up, in milliseconds: passing a game on the way along the row loads nothing.</summary>
        private const int MediaSettleDelay = 400;

        private readonly HomeMediaStripState<GamePageMedia> _homeMedia = new();
        private readonly List<Border> _homeMediaFrames = new();
        /// <summary>The layout's media part with its options, read once when the layout is applied; null without one.</summary>
        private PlanNode? _homeMediaPart;
        /// <summary>Counts what the strip was asked to show: only the newest lookup and its thumbnails are shown.</summary>
        private int _homeMediaRequest;
        /// <summary>The game the strip shows or is looking up.</summary>
        private string? _homeMediaGameKey;

        /// <summary>A layout was applied: takes its media part and that part's options.</summary>
        private void UseMediaPart(LayoutPlan plan)
        {
            _homeMediaPart = _regions.Media == null ? null : HomeLayout.MediaPart(plan);
            DropHomeMedia();
            if (_homeMediaPart != null) HomeMediaLabel.Visibility = _homeMediaPart.ShowLabel ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>The hero was brought up to date: the strip follows once it shows another game.</summary>
        private void UpdateHomeMedia()
        {
            if (_homeMediaPart == null) return;
            var game = HeroGame;
            if (game?.Key == _homeMediaGameKey) return;
            DropHomeMedia();
            _homeMediaGameKey = game?.Key;
            int request = _homeMediaRequest;
            if (_regions.IsMedia(_host.Cursor(this).Region) && _regions.Main is string main) _host.MoveCursor(main);
            if (game != null) _ = LoadHomeMediaAsync(game, request);
        }

        private bool IsCurrentHomeMedia(int request) => request == _homeMediaRequest && _homePresenting;

        private async Task LoadHomeMediaAsync(Game game, int request)
        {
            try
            {
                await Task.Delay(MediaSettleDelay);
                if (!IsCurrentHomeMedia(request)) return;
                var media = await _mediaSource.KeptAsync(game);
                if (!IsCurrentHomeMedia(request) || _homeMediaPart is not { } part) return;

                _homeMedia.SetItems(media, part.MediaLimit ?? HomeLayout.DefaultMediaLimit);
                if (!_homeMedia.IsVisible) return;
                var slot = HomeMediaSlot.ForPartHeight(part.Placement.Height, part.ShowLabel, TypeRamp.Label);
                foreach (var item in _homeMedia.Items) AddHomeMediaThumbnail(item, request, slot);
                HomeMediaPart.Visibility = Visibility.Visible;
                RefreshHomeMediaFocus();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Home] media load failed for {game.Key}: {ex.Message}");
                if (request == _homeMediaRequest) DropHomeMedia();
            }
        }

        /// <summary>Empties and hides the strip, and drops a lookup still on its way.</summary>
        private void DropHomeMedia()
        {
            _homeMediaRequest++;
            _homeMediaGameKey = null;
            if (!_homeMedia.IsVisible) return;
            _homeMedia.SetItems(Array.Empty<GamePageMedia>());
            _homeMediaFrames.Clear();
            HomeMediaItems.Children.Clear();
            HomeMediaScroll.ChangeView(0, null, null, true);
            HomeMediaPart.Visibility = Visibility.Collapsed;
        }

        /// <summary>Home is covered: a game without media is looked up again on the way back, as its page may have found some.</summary>
        private void LookForHomeMediaAgain()
        {
            if (!_homeMedia.IsVisible) _homeMediaGameKey = null;
        }

        private void AddHomeMediaThumbnail(GamePageMedia media, int request, (double Width, double Height) slot)
        {
            var picture = new Image { Stretch = Stretch.UniformToFill };
            var area = new Grid
            {
                Width = slot.Width,
                Height = slot.Height,
                CornerRadius = Shape.CornerLarge,
                Background = new SolidColorBrush(Palette.ArtPlaceholder),
                Children = { picture },
            };
            if (media.Video) area.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = TypeRamp.TitleLarge });
            var frame = new Border
            {
                Child = area,
                BorderThickness = Shape.FocusRingThicknessLarge,
                CornerRadius = Shape.CornerLarge,
                BorderBrush = NoRing,
            };
            int index = _homeMediaFrames.Count;
            frame.Tapped += (_, _) =>
            {
                if (_regions.Media is not string region || !_homeMedia.Select(index)) return;
                _host.MoveCursor(region, index);
                OpenHomeMediaAt(index);
            };
            _homeMediaFrames.Add(frame);
            HomeMediaItems.Children.Add(frame);
            if (media.Thumb.Length > 0)
                _ = GameMediaSource.LoadThumbnailAsync(picture, media.Thumb, slot.Width, HomeMediaPicture, () => request == _homeMediaRequest);
        }

        /// <summary>A picture for the strip alone: it goes with its thumbnail when the hero moves on.</summary>
        private static BitmapImage HomeMediaPicture(string path, int width, int height)
        {
            var image = new BitmapImage();
            if (width > 0) image.DecodePixelWidth = width;
            else image.DecodePixelHeight = height;
            image.UriSource = new Uri(path);
            return image;
        }

        private void RefreshHomeMediaFocus()
        {
            if (!_homeMedia.IsVisible) return;
            var (region, place) = _host.Cursor(this);
            bool focused = _regions.IsMedia(region);
            if (focused) _homeMedia.Select(place);
            for (int i = 0; i < _homeMediaFrames.Count; i++)
            {
                var frame = _homeMediaFrames[i];
                bool on = focused && i == _homeMedia.SelectedIndex;
                frame.BorderBrush = on ? RingBrush : NoRing;
                if (on) frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, HorizontalAlignmentRatio = 0.3 });
            }
        }

        private bool StepHomeMedia(int delta)
        {
            if (_regions.Media is not string region || !_homeMedia.Step(delta)) return false;
            _host.MoveCursor(region, _homeMedia.SelectedIndex);
            return true;
        }

        private bool OpenHomeMediaAt(int index)
        {
            if (_regions.Media == null || !_homeMedia.Select(index)) return false;
            _openMedia(_homeMedia.Items, index,
                selected => _homeMedia.Select(selected),
                selected =>
                {
                    if (_homeMedia.Select(selected) && _regions.Media is string region) _host.MoveCursor(region, selected);
                });
            return true;
        }

        /// <summary>A press while the cursor is on the strip: along it, open, or off it by the layout's moves; X, Y and ≡ are the hero's game's, as on its buttons.</summary>
        private bool HomeMediaInput(PadButton button)
        {
            if (_homeMediaPart == null) return false;
            var (region, _) = _host.Cursor(this);
            if (!_regions.IsMedia(region)) return false;

            switch (HomeMediaSteps.For(_regions, region!, button))
            {
                case string action when _model.Run(action): break;
                default:
                    if (FocusManager.MoveOf(button) is not null) _host.Leave(button);
                    else if (button == PadButton.X && HeroGame is Game closing) CloseGameWithWarning(closing);
                    else if (button == PadButton.Y && HeroGame is Game suspending) SuspendFromHome(suspending);
                    else if (button == PadButton.Menu) _host.OpenOptions();
                    break;
            }
            return true;
        }
    }
}
