using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Media.Core;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The game page's screenshot and trailer viewer: full screen, over the page on the surface stack. It shows the page's
    /// media and moves the page's pick (<see cref="GamePageViewModel.MediaIndex"/>), so the page's ring is on the last one
    /// shown when the viewer closes. It stays open if the page closes under it (a game closing sends Scarlett Home).
    /// </summary>
    internal sealed class MediaViewerSurface : ISurface
    {
        private readonly IShellHost _host;
        private readonly GamePageViewModel _model;
        private readonly Grid _viewer;
        private readonly Image _image;
        private readonly Grid _videoHost;
        private MediaPlayerElement? _video;
        private IReadOnlyList<GamePageMedia>? _homeMedia;
        private int _homeMediaIndex;
        private Action<int>? _homeMediaChanged, _homeMediaClosed;

        public MediaViewerSurface(IShellHost host, GamePageViewModel model, GamePageParts ui)
        {
            _host = host;
            _model = model;
            _viewer = ui.MediaViewer;
            _image = ui.MediaImage;
            _videoHost = ui.MediaVideoHost;
            // The hints are the viewer's buttons for a mouse or a finger. On the arrows, and on "Previous / next" beside them,
            // the left half goes back and the right half on.
            foreach (var part in ui.MediaStepHint.Children.OfType<FrameworkElement>())
                part.Tapped += (_, e) =>
                {
                    e.Handled = true;
                    HandleInput(e.GetPosition(part).X < part.ActualWidth / 2 ? PadButton.Left : PadButton.Right);
                };
            ui.MediaCloseHint.Tapped += (_, e) => { e.Handled = true; HandleInput(PadButton.B); };
        }

        public string Id => "media-viewer";
        public FrameworkElement View => _viewer;
        private IReadOnlyList<GamePageMedia> Media => _homeMedia ?? _model.Media;
        private int MediaIndex => _homeMedia == null ? _model.MediaIndex : _homeMediaIndex;

        public string? FocusId => IsOpen ? GamePageViewModel.MediaFocusPrefix + MediaIndex : null;

        public bool IsOpen { get; private set; }

        public void Activate() { }

        public void Deactivate() { }

        public bool HandleInput(PadButton b)
        {
            switch (b)
            {
                case PadButton.B: Close(); break;
                case PadButton.Left or PadButton.LB when StepMedia(-1): break;
                case PadButton.Right or PadButton.RB when StepMedia(1): break;
                case PadButton.A when MediaIndex < Media.Count && Media[MediaIndex].Video && _video?.MediaPlayer is { } player:
                    if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause(); else player.Play();
                    break;
            }
            return true;
        }

        /// <summary>Its hints (◂ ▸ Previous / next, B Close) are part of its view in ShellPage.xaml.</summary>
        public void AddHints(List<(string Glyph, string Label)> hints) { }

        public void RefreshFocus() { }

        /// <summary>Trailer player, created only when first needed (it pulls in Windows media components).</summary>
        private MediaPlayerElement? Video()
        {
            if (_video != null) return _video;
            try
            {
                _video = new MediaPlayerElement { AreTransportControlsEnabled = true, AutoPlay = true, Stretch = Stretch.Uniform };
                _videoHost.Children.Add(_video);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Media] video player unavailable: {ex.Message}");
                _video = null;
            }
            return _video;
        }

        /// <summary>Shows the page's picked screenshot or trailer.</summary>
        public void Open()
        {
            _homeMedia = null;
            _homeMediaChanged = _homeMediaClosed = null;
            OpenCurrent();
        }

        /// <summary>Opens the same viewer for Home's media strip; closing returns the current pick to that strip.</summary>
        public void OpenHome(IReadOnlyList<GamePageMedia> media, int index, Action<int> changed, Action<int> closed)
        {
            if (index < 0 || index >= media.Count) return;
            _homeMedia = media;
            _homeMediaIndex = index;
            _homeMediaChanged = changed;
            _homeMediaClosed = closed;
            OpenCurrent();
        }

        private void OpenCurrent()
        {
            if (MediaIndex >= Media.Count) return;
            IsOpen = true;
            _host.OpenOverlay(this);
            ShowMediaItem();
            _viewer.IsHitTestVisible = true;
            _viewer.Opacity = 1;
        }

        private void ShowMediaItem()
        {
            var m = Media[MediaIndex];
            if (m.Video && Video() is MediaPlayerElement video)
            {
                _image.Source = null;
                video.Visibility = Visibility.Visible;
                try { video.Source = MediaSource.CreateFromUri(new Uri(m.Url)); }
                catch (Exception ex) { DebugLogger.Log($"[Media] can't play trailer: {ex.Message}"); _host.ShowToast(L10n.Get("ThisTrailerCanTBePlayed"), NoticeKind.Error); }
            }
            else
            {
                StopVideo();
                if (_video != null) _video.Visibility = Visibility.Collapsed;
                _image.Source = new BitmapImage { UriSource = new Uri(m.Video ? m.Thumb : m.Url) };
            }
        }

        private bool StepMedia(int delta)
        {
            int next = MediaIndex + delta;
            if (next < 0 || next >= Media.Count) return false;
            if (_homeMedia == null)
            {
                if (!_model.Run(delta < 0 ? GamePageViewModel.PreviousMedia : GamePageViewModel.NextMedia)) return false;
            }
            else
            {
                _homeMediaIndex = next;
                _homeMediaChanged?.Invoke(next);
            }
            ShowMediaItem();
            return true;
        }

        private void StopVideo()
        {
            if (_video == null) return;
            try { _video.MediaPlayer?.Pause(); } catch { }
            _video.Source = null;
        }

        /// <summary>Closes the viewer; the page below puts its ring on the last one shown.</summary>
        internal void Close()
        {
            int index = MediaIndex;
            var closed = _homeMediaClosed;
            IsOpen = false;
            StopVideo();
            _viewer.Opacity = 0;
            _image.Source = null; // hidden at once (no fade), so the screenshot needn't stay decoded until the next one
            _viewer.IsHitTestVisible = false;
            _homeMedia = null;
            _homeMediaChanged = _homeMediaClosed = null;
            _host.CloseOverlay(this);
            closed?.Invoke(index);
        }
    }
}
