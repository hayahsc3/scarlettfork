using Scarlett.Controls;
using Scarlett.Services.Library;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace Scarlett.Services
{
    /// <summary>Colours sampled from one piece of art.</summary>
    internal sealed record ArtTone(Windows.UI.Color Glow, double Strength);

    /// <summary>One piece of art blurred into the wash behind a page (AmbientBackdrop): BGRA pixels.</summary>
    internal sealed record ArtBackdrop(byte[] Pixels, int Width, int Height);

    internal static class ArtTones
    {
        // Art is decoded straight to this width; plenty for a glow colour and a heavily blurred wash.
        private const uint SampleWidth = 96;
        private const uint MinSampleHeight = 16, MaxSampleHeight = 128;

        // Past this many entries the cache starts over rather than tracking what is least used.
        private const int MaxCached = 400;

        private static readonly ConcurrentDictionary<string, Lazy<Task<ArtTone?>>> Tones = new(StringComparer.OrdinalIgnoreCase);

        // The washes are up to 49 KB each and only the focused game's is shown, so a few are kept, not one for every glow:
        // the last ones made (every card's glow makes one) and, apart from those, the last ones the backdrop showed, so a
        // page of many cards doesn't push out the game just focused. By file and ArtworkService.FilesChanged: once art files
        // change none is found again, and the old ones age out. Locked: used on pool threads.
        private const int BackdropsKept = 24;
        private static readonly RecentCache<(string Path, int FilesChanged), ArtBackdrop> Made = new(BackdropsKept), Shown = new(BackdropsKept);

        /// <summary>A wash's key: the file (the same in any case, as for the tones) and the art files' state it was made in.</summary>
        private static (string, int) Key(string path, int filesChanged) => (path.ToUpperInvariant(), filesChanged);

        // A page full of cards would otherwise decode every piece of art at once.
        private static readonly SemaphoreSlim Gate = new(2);

        private static int _filesChanged;

        /// <summary>Everything goes when an art file is replaced or deleted: the same name may then hold another picture.</summary>
        private static void Fresh()
        {
            int changed = Library.ArtworkService.FilesChanged;
            if (Volatile.Read(ref _filesChanged) == changed) return;
            Tones.Clear();
            Volatile.Write(ref _filesChanged, changed);
        }

        /// <summary>Sampled once per file, off the UI thread. Null when there is no file or it cannot be decoded. Never throws.</summary>
        internal static Task<ArtTone?> GetAsync(string? path)
        {
            if (string.IsNullOrEmpty(path))
                return Task.FromResult<ArtTone?>(null);
            Fresh();
            if (Tones.TryGetValue(path, out var known))
                return known.Value;
            // A file that isn't there yet may still be downloading, so don't remember the miss.
            if (!File.Exists(path))
                return Task.FromResult<ArtTone?>(null);

            if (Tones.Count >= MaxCached)
                Tones.Clear();
            return Tones.GetOrAdd(path, key => new Lazy<Task<ArtTone?>>(() => Task.Run(async () =>
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                try { return (await SampleAsync(key).ConfigureAwait(false))?.Tone; }
                finally { Gate.Release(); }
            }))).Value;
        }

        /// <summary>
        /// The art's wash, made with its tone the first time. One no longer kept is made again from the file, off the UI
        /// thread and without waiting behind the cards' glows. Null as <see cref="GetAsync"/>. Never throws.
        /// </summary>
        internal static async Task<ArtBackdrop?> BackdropAsync(string? path)
        {
            if (path == null || await GetAsync(path) == null)
                return null;
            var key = Key(path, ArtworkService.FilesChanged);
            lock (Made)
            {
                if (Shown.TryGet(key, out var shown))
                    return shown;
                if (Made.TryGet(key, out var made))
                {
                    Shown.Put(key, made);
                    return made;
                }
            }
            var backdrop = (await Task.Run(() => SampleAsync(path)))?.Backdrop;
            if (backdrop != null)
                lock (Made) Shown.Put(key, backdrop);
            return backdrop;
        }

        /// <summary>The tone if it has already been sampled, without starting any work.</summary>
        internal static ArtTone? Cached(string? path)
        {
            Fresh();
            if (string.IsNullOrEmpty(path) || !Tones.TryGetValue(path, out var lazy) || !lazy.IsValueCreated)
                return null;
            var task = lazy.Value;
            return task.IsCompletedSuccessfully ? task.Result : null;
        }

        private static async Task<(ArtTone Tone, ArtBackdrop Backdrop)?> SampleAsync(string path)
        {
            int filesChanged = ArtworkService.FilesChanged; // before reading: a file replaced meanwhile isn't kept as the new one
            try
            {
                using var file = File.OpenRead(path);
                using var stream = file.AsRandomAccessStream();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0)
                    return null;

                uint height = (uint)Math.Clamp(Math.Round(SampleWidth * (double)decoder.PixelHeight / decoder.PixelWidth),
                    MinSampleHeight, MaxSampleHeight);
                var transform = new BitmapTransform
                {
                    ScaledWidth = SampleWidth,
                    ScaledHeight = height,
                    InterpolationMode = BitmapInterpolationMode.Fant,
                };
                var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                byte[] pixels = data.DetachPixelData();

                int width = (int)SampleWidth, rows = (int)height;
                var (r, g, b, strength) = ArtToneMath.Glow(pixels, width, rows);
                var backdrop = new ArtBackdrop(ArtToneMath.Backdrop(pixels, width, rows), width, rows);
                lock (Made) Made.Put(Key(path, filesChanged), backdrop);
                return (new ArtTone(Windows.UI.Color.FromArgb(255, r, g, b), strength), backdrop); // tokens: local (colour sampled from the game's art)
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Art] tone failed for {path}: {ex.Message}");
                return null;
            }
        }
    }
}
