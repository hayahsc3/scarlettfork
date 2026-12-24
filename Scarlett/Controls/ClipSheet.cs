using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Controls
{
    /// <summary>
    /// A Quick Resume clip as one picture: every frame laid out in a grid (6 across). It's decoded once, ahead of
    /// time, and played by moving an ImageBrush across the grid, so cards show instantly and never flicker
    /// (nothing is reloaded while playing). Without a clip, cards use the game's art.
    /// </summary>
    internal sealed class ClipSheet
    {
        public const int Columns = 6;
        private const int SheetDecodeWidth = 2160; // 360 px a frame: sharp on a 236 x 133 card at 150 % scaling

        public ImageSource Image { get; }
        public int Frames { get; }
        public int Rows => (Frames + Columns - 1) / Columns;

        private ClipSheet(ImageSource image, int frames) { Image = image; Frames = frames; }

        private static readonly Dictionary<string, ClipSheet> _cache = new();
        private static readonly Dictionary<string, Task<ClipSheet?>> _loading = new();
        // Room for every place showing them at once: the in-game menu's thumb and Switch to cards, Quick access's banner,
        // Resume list, 4 recent games and 8 apps. One that goes while it is on screen stays there: its brush holds it.
        private const int ArtKept = 32;
        // By file, decode width and the file's time of last change: a picture replaced under the same name is read again.
        private static readonly RecentCache<(string Path, int Width, long Changed), ImageSource> _art = new(ArtKept);

        /// <summary>A clip's sheet if it's already decoded (null while loading or without a clip).</summary>
        public static ClipSheet? Ready(string? dir) => dir != null && _cache.TryGetValue(dir, out var s) ? s : null;

        /// <summary>Decode (making the sheet file first if needed). Call on the UI thread.</summary>
        public static Task<ClipSheet?> LoadAsync(string? dir)
        {
            if (dir == null || !Directory.Exists(dir)) return Task.FromResult<ClipSheet?>(null);
            if (_cache.TryGetValue(dir, out var s)) return Task.FromResult<ClipSheet?>(s);
            if (!_loading.TryGetValue(dir, out var task)) _loading[dir] = task = LoadCoreAsync(dir);
            return task;
        }

        private static async Task<ClipSheet?> LoadCoreAsync(string dir)
        {
            try
            {
                var (path, frames) = await Task.Run(() => EnsureSheet(dir));
                if (path == null) return null;
                var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                using var stream = await file.OpenReadAsync();
                var bmp = new BitmapImage { DecodePixelWidth = SheetDecodeWidth };
                await bmp.SetSourceAsync(stream); // decoded by the time this returns
                var sheet = new ClipSheet(bmp, frames);
                _cache[dir] = sheet;
                return sheet;
            }
            catch (Exception ex) { DebugLogger.Log("[Clips] sheet failed: " + ex.Message); return null; }
            finally { _loading.Remove(dir); }
        }

        /// <summary>Release decoded sheets for games that are no longer suspended.</summary>
        public static void Trim()
        {
            var live = QuickResume.Games.Select(g => g.Clip).Where(c => c != null).ToHashSet();
            foreach (var key in _cache.Keys.Where(k => !live.Contains(k)).ToList()) _cache.Remove(key); // free closed games
        }

        /// <summary>A card background showing one frame of the sheet (frame 0 = the frozen first frame).</summary>
        public ImageBrush CreateBrush()
        {
            var brush = new ImageBrush { ImageSource = Image, Stretch = Stretch.Fill };
            brush.Transform = new TransformGroup
            {
                Children = { new ScaleTransform { ScaleX = Columns, ScaleY = Rows }, new TranslateTransform() },
            };
            return brush;
        }

        /// <summary>Show frame n on a brush from CreateBrush(), for an element of this size.</summary>
        public void ShowFrame(ImageBrush brush, int n, double width, double height)
        {
            if (brush.Transform is not TransformGroup { Children: [ScaleTransform scale, TranslateTransform move] } || width <= 0 || height <= 0) return;
            n %= Frames;
            // Fill the element without squishing (like UniformToFill): keep the frame's 16:9, crop the overflow,
            // centred sideways and from the top (as the background art does).
            double aspect = (double)ClipRecorder.Width / ClipRecorder.Height;
            double fw = Math.Max(width, height * aspect), fh = fw / aspect;
            scale.ScaleX = Columns * fw / width;
            scale.ScaleY = Rows * fh / height;
            move.X = -(n % Columns) * fw - (fw - width) / 2;
            move.Y = -(n / Columns) * fh;
        }

        /// <summary>Game art as a card background, decoded at card size, the last few kept (fallback when there's no clip).</summary>
        public static Brush? ArtBrush(string? path, int width = 480)
        {
            if (path == null) return null;
            try
            {
                var key = (path, width, File.GetLastWriteTimeUtc(path).Ticks);
                if (!_art.TryGet(key, out var img))
                {
                    // XAML's own cache would give the old picture of a file replaced under the same name.
                    img = new BitmapImage { CreateOptions = BitmapCreateOptions.IgnoreImageCache, DecodePixelWidth = width, UriSource = new Uri(path) };
                    _art.Put(key, img);
                }
                return new ImageBrush { ImageSource = img, Stretch = Stretch.UniformToFill };
            }
            catch { return null; }
        }

        /// <summary>Build sheet_{frames}.jpg from the clip's numbered frames (once).</summary>
        private static (string? Path, int Frames) EnsureSheet(string dir)
        {
            var existing = Directory.GetFiles(dir, "sheet_*.jpg").FirstOrDefault();
            if (existing != null && int.TryParse(Path.GetFileNameWithoutExtension(existing)[6..], out int n)) return (existing, n);
            var frames = Directory.GetFiles(dir, "*.jpg").Where(f => char.IsDigit(Path.GetFileName(f)[0])).OrderBy(f => f).ToList();
            if (frames.Count == 0) return (null, 0);
            int w = ClipRecorder.Width, h = ClipRecorder.Height, rows = (frames.Count + Columns - 1) / Columns;
            var sheet = new byte[Columns * w * rows * h * 4];
            for (int i = 0; i < frames.Count; i++)
            {
                var px = Decode(File.ReadAllBytes(frames[i]), w, h);
                if (px == null) continue;
                int ox = (i % Columns) * w, oy = (i / Columns) * h, stride = Columns * w * 4;
                for (int y = 0; y < h; y++)
                    Buffer.BlockCopy(px, y * w * 4, sheet, (oy + y) * stride + ox * 4, w * 4);
            }
            var path = Path.Combine(dir, $"sheet_{frames.Count}.jpg");
            File.WriteAllBytes(path, Encode(sheet, Columns * w, rows * h));
            return (path, frames.Count);
        }

        private static byte[]? Decode(byte[] jpeg, int w, int h)
        {
            try
            {
                using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
                {
                    writer.WriteBytes(jpeg);
                    writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                }
                var decoder = Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream).AsTask().GetAwaiter().GetResult();
                var transform = new Windows.Graphics.Imaging.BitmapTransform { ScaledWidth = (uint)w, ScaledHeight = (uint)h };
                var data = decoder.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                    transform, Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage)
                    .AsTask().GetAwaiter().GetResult();
                return data.DetachPixelData();
            }
            catch { return null; }
        }

        private static byte[] Encode(byte[] bgra, int w, int h)
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var options = new Windows.Graphics.Imaging.BitmapPropertySet
            {
                ["ImageQuality"] = new Windows.Graphics.Imaging.BitmapTypedValue(0.85f, Windows.Foundation.PropertyType.Single),
            };
            var encoder = Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, stream, options).AsTask().GetAwaiter().GetResult();
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, bgra);
            encoder.FlushAsync().AsTask().GetAwaiter().GetResult();
            var bytes = new byte[stream.Size];
            using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
            reader.LoadAsync((uint)stream.Size).AsTask().GetAwaiter().GetResult();
            reader.ReadBytes(bytes);
            return bytes;
        }
    }

    /// <summary>Plays one card's sheet at a time (10 fps) by moving its brush; stopping shows the first frame again.</summary>
    internal sealed class SheetPlayer
    {
        private readonly DispatcherQueueTimer _timer;
        private (FrameworkElement El, ImageBrush Brush, ClipSheet Sheet)? _now;
        private int _frame;
        private bool _loop;

        public SheetPlayer(DispatcherQueue dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(1000 / ClipRecorder.Fps);
            _timer.Tick += (_, _) =>
            {
                if (_now is not { } n) return;
                _frame++;
                if (!_loop && _frame >= n.Sheet.Frames)
                {
                    _timer.Stop();
                    _frame = 0;
                }
                n.Sheet.ShowFrame(n.Brush, _frame, n.El.ActualWidth, n.El.ActualHeight);
            };
        }

        public void Play(FrameworkElement el, ImageBrush brush, ClipSheet sheet, bool loop = true)
        {
            if (_now is { } cur && cur.El == el) return;
            Stop();
            _now = (el, brush, sheet);
            _loop = loop;
            _frame = 0;
            sheet.ShowFrame(brush, 0, el.ActualWidth, el.ActualHeight);
            _timer.Start();
        }

        public void Stop()
        {
            _timer.Stop();
            if (_now is { } n) n.Sheet.ShowFrame(n.Brush, 0, n.El.ActualWidth, n.El.ActualHeight);
            _now = null;
        }
    }
}
