using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Shows a list of media in the viewer (<see cref="MediaViewerSurface"/>), starting at <paramref name="index"/>:
    /// <paramref name="changed"/> hears each one stepped to and <paramref name="closed"/> the one it closed on.
    /// </summary>
    internal delegate void OpenMediaViewer(IReadOnlyList<GamePageMedia> media, int index, Action<int> changed, Action<int> closed);

    /// <summary>Games' screenshots and trailers for the screens that show them: the game page and Home's strip.</summary>
    internal sealed class GameMediaSource
    {
        private readonly LibraryFeed _library;
        private readonly StoreFeed _store;

        public GameMediaSource(LibraryFeed library, StoreFeed store)
        {
            _library = library;
            _store = store;
        }

        /// <summary>
        /// The media Scarlett already has for a game: from the Store's record, or what the game's page kept on disk the last
        /// time it was opened (read off the UI thread). Never asks a store: a game whose page hasn't been opened may have none.
        /// </summary>
        public async Task<IReadOnlyList<GamePageMedia>> KeptAsync(Game game)
        {
            var entry = _library.EntryFor(game);
            string pageKey = UnifiedStore.Key(entry.MatchName is { Length: > 0 } match ? match : entry.Name);
            if (_store.Games.TryGetValue(pageKey, out var listed) && GamePageViewModel.MediaFor(listed) is { Count: > 0 } known) return known;
            return await Task.Run(() => GameMetadataService.Cache.Load(pageKey) is { } kept
                ? GamePageViewModel.MediaFor(kept.Videos, kept.Screenshots) : Array.Empty<GamePageMedia>());
        }

        /// <summary>
        /// A thumbnail's picture: fetched (or found on disk) and its pixel size read off the UI thread, then decoded at the
        /// size it is drawn at (it fills its slot, so <see cref="ArtDecode.Fill"/>; at twice the slot's width when the size
        /// can't be read).
        /// </summary>
        /// <param name="slotWidth">The slot's width in view pixels.</param>
        /// <param name="picture">Gives the picture of a file decoded at a width (or, when 0, a height) in screen pixels.</param>
        /// <param name="wanted">Whether the thumbnail is still shown once its file is here; null for always.</param>
        public static async Task LoadThumbnailAsync(Image img, string thumb, double slotWidth, Func<string, int, int, BitmapImage> picture, Func<bool>? wanted = null)
        {
            var queue = img.DispatcherQueue;
            try
            {
                var path = await ArtworkService.GetUrlAsync(thumb, ArtCacheNames.ForUrl(thumb)).ConfigureAwait(false);
                if (path == null) return;
                if (!ArtPixelSizes.TryGet(path, out _)) await ArtPixelSizes.LoadAsync(path).ConfigureAwait(false);
                queue.TryEnqueue(() =>
                {
                    if (wanted != null && !wanted()) return;
                    long t = FrameProbe.Stamp();
                    // The slot is the frame's picture area, as drawn; before it is laid out, twice its width.
                    var slot = img.Parent is FrameworkElement area ? CardArtwork.Slot(area) : null;
                    var exact = slot is (double width, double height, double scale) && ArtPixelSizes.TryGet(path, out var size)
                        && size is (int pixelWidth, int pixelHeight) ? ArtDecode.Fill(width, height, scale, pixelWidth, pixelHeight) : null;
                    var (w, h) = exact ?? ((int)(slotWidth * 2), 0);
                    img.Source = picture(path, w, h);
                    FrameProbe.AddWorkSince("page:thumb", t);
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[Media] thumbnail failed: {ex.Message}"); }
        }
    }
}
