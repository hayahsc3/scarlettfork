using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Keeps the last few seconds of the game on screen (10 frames a second, 480 x 270 JPEGs in memory) so Quick
    /// Resume can show a short clip of where you left a suspended game. Records only while a game is in front, and
    /// only when the "Gameplay clips" setting is on. About 1-3 MB of memory; a few milliseconds of CPU per frame.
    /// </summary>
    internal static class ClipRecorder
    {
        public const int Fps = 10, Width = 480, Height = 270, ClipSeconds = 3;

        private sealed record Frame(DateTime At, byte[] Jpeg);

        private static readonly LinkedList<Frame> _frames = new();
        private static readonly object _lock = new();
        private static Thread? _thread;
        private static int _pid, _checkedPid;
        private static bool _checkedIsGame;
        private static DateTime _checkedAt;

        public static void Start()
        {
            if (_thread != null) return;
            _thread = new Thread(Run) { IsBackground = true, Name = "Scarlett clips", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        private static void Run()
        {
            Thread.Sleep(5000); // let Scarlett finish starting first
            while (true)
            {
                var started = DateTime.UtcNow;
                try { Step(); }
                catch (Exception ex) { DebugLogger.Log("[Clips] " + ex.Message); Thread.Sleep(2000); }
                int wait = 1000 / Fps - (int)(DateTime.UtcNow - started).TotalMilliseconds;
                Thread.Sleep(Math.Max(10, wait));
            }
        }

        /// <summary>Scarlett is drawing over the game (in-game menu, loading screen): don't record that.</summary>
        public static volatile bool MenuOver, LoadingOver;

        private static void Step()
        {
            var settings = SettingsStore.Data;
            if (MenuOver || LoadingOver) { Thread.Sleep(100); return; } // keep what we have
            if (!settings.ClipsRecord) { Clear(); Release(); Thread.Sleep(1000); return; }
            // The window really in front: while the quick menu's sidebar has the focus that is Scarlett, so recording
            // holds (the sidebar is drawn over the game) and picks up again once it closes.
            int pid = GameSession.ActualForegroundProcessId;
            if (pid != _checkedPid || DateTime.UtcNow - _checkedAt > TimeSpan.FromSeconds(3))
            {
                _checkedPid = pid; _checkedAt = DateTime.UtcNow;
                _checkedIsGame = pid != 0 && pid != Environment.ProcessId && Power.PowerService.GameForForegroundProcess(pid) != null;
            }
            if (!_checkedIsGame)
            {
                Release();
                Thread.Sleep(400); // Scarlett or the desktop is in front: keep what we have, don't record
                return;
            }
            if (pid != _pid) { Clear(); _pid = pid; } // another game: start over

            var jpeg = Grab();
            if (jpeg == null) return;
            var keep = TimeSpan.FromSeconds(settings.QuickResumeClipOffset + ClipSeconds + 1);
            lock (_lock)
            {
                _frames.AddLast(new Frame(DateTime.UtcNow, jpeg));
                while (_frames.First != null && DateTime.UtcNow - _frames.First.Value.At > keep) _frames.RemoveFirst();
            }
        }

        private static void Clear() { lock (_lock) _frames.Clear(); _pid = 0; }

        /// <summary>Reuse the last unobstructed frame recorded for the game.</summary>
        private static byte[]? _lastPixels;
        private static DateTime _lastPixelsAt;
        private static int _lastPixelsPid;

        /// <summary>
        /// The game's last frame (480 x 270 BGRA, from just before Scarlett drew over it), blurred: for behind the
        /// in-game menu. Null if there's no recent frame of this game.
        /// </summary>
        public static byte[]? LatestBlurred(IReadOnlyCollection<int> pids, int radius = 5)
        {
            byte[] px;
            lock (_lock)
            {
                if (_lastPixels == null || !pids.Contains(_lastPixelsPid) || DateTime.UtcNow - _lastPixelsAt > TimeSpan.FromMinutes(2)) return null;
                px = (byte[])_lastPixels.Clone();
            }
            var tmp = new byte[px.Length];
            for (int pass = 0; pass < 3; pass++) // three box blurs ≈ a Gaussian blur
            {
                BoxBlur(px, tmp, Width, Height, radius, horizontal: true);
                BoxBlur(tmp, px, Width, Height, radius, horizontal: false);
            }
            return px;
        }

        /// <summary>
        /// One box blur pass over BGRA pixels, along rows or columns (alpha comes out opaque). Also MenuBackdrop's, which
        /// asks for every core (<paramref name="parallel"/>): the menu is opening and the player is waiting for it. The
        /// recorder blurs beside a running game and keeps to its one thread.
        /// </summary>
        internal static void BoxBlur(byte[] src, byte[] dst, int w, int h, int r, bool horizontal, bool parallel = false)
        {
            int lines = horizontal ? h : w, len = horizontal ? w : h;
            int step = horizontal ? 4 : w * 4, lineStep = horizontal ? w * 4 : 4;
            int window = 2 * r + 1;
            // Each line reads and writes only its own pixels.
            if (parallel) System.Threading.Tasks.Parallel.For(0, lines, Line);
            else for (int line = 0; line < lines; line++) Line(line);

            void Line(int line)
            {
                int start = line * lineStep;
                for (int c = 0; c < 3; c++)
                {
                    int sum = 0;
                    for (int i = -r; i <= r; i++) sum += src[start + Math.Clamp(i, 0, len - 1) * step + c];
                    for (int i = 0; i < len; i++)
                    {
                        dst[start + i * step + c] = (byte)(sum / window);
                        sum += src[start + Math.Min(i + r + 1, len - 1) * step + c] - src[start + Math.Max(i - r, 0) * step + c];
                    }
                }
                for (int i = 0; i < len; i++) dst[start + i * step + 3] = 255;
            }
        }

        public static byte[]? LatestFrame(IReadOnlyCollection<int> pids)
        {
            lock (_lock)
                return pids.Contains(_pid) && _frames.Last is { Value: var frame } &&
                    DateTime.UtcNow - frame.At < TimeSpan.FromMinutes(2) ? frame.Jpeg : null;
        }

        /// <summary>
        /// Save the clip for a game being suspended: the 3 seconds that end the configured offset before the last
        /// recorded frame (the moment you left the game). Returns the folder of numbered JPEGs, or null.
        /// </summary>
        public static string? SaveClip(string key)
        {
            List<Frame> frames;
            lock (_lock) frames = _frames.ToList();
            if (frames.Count < Fps) return null;
            var last = frames[^1].At;
            var end = last - TimeSpan.FromSeconds(SettingsStore.Data.QuickResumeClipOffset);
            var start = end - TimeSpan.FromSeconds(ClipSeconds);
            if (start < frames[0].At) { start = frames[0].At; end = start + TimeSpan.FromSeconds(ClipSeconds); } // played less than that: earliest 3 s
            var pick = frames.Where(f => f.At >= start && f.At <= end).ToList();
            if (pick.Count < Fps) return null;
            try
            {
                var dir = Path.Combine(Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path, "quickresume",
                    string.Concat(key.Select(c => char.IsLetterOrDigit(c) ? c : '_')) + "-clip");
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
                for (int i = 0; i < pick.Count; i++) File.WriteAllBytes(Path.Combine(dir, $"{i:000}.jpg"), pick[i].Jpeg);
                Clear();
                return dir;
            }
            catch (Exception ex) { DebugLogger.Log("[Clips] save failed: " + ex.Message); return null; }
        }

        /// <summary>The frames of a saved clip, in order.</summary>
        public static List<string> Frames(string? dir) =>
            dir != null && Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jpg").OrderBy(f => f).ToList() : new List<string>();

        // What a grab works with, kept from frame to frame while recording. The clips thread only: Release lets go of it
        // whenever recording stops, when the screen's size changes and after a failed copy.
        private static Canvas? _half, _small;
        private static byte[]? _spare;
        private static MemoryStream? _jpeg;
        private static (int W, int H) _screen;

        private static void Release()
        {
            _half?.Dispose(); _small?.Dispose();
            _half = _small = null;
            _spare = null;
            _jpeg = null;
        }

        private static byte[]? Grab()
        {
            int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
            if (_screen != (sw, sh)) { Release(); _screen = (sw, sh); }
            var pixels = _spare ?? new byte[Width * Height * 4];
            _spare = null;
            IntPtr screen = GetDC(IntPtr.Zero);
            bool ok;
            try
            {
                _small ??= new Canvas(screen, Width, Height);
                // Averaging the whole screen is most of a frame's cost. On a big one, take every so many pixels down to
                // twice the clip's size first, and average only those: at the clip's size only the smallest text comes out rougher.
                if (sw >= Width * 4 && sh >= Height * 4)
                {
                    _half ??= new Canvas(screen, Width * 2, Height * 2);
                    ok = _half.Copy(screen, sw, sh, 3 /*COLORONCOLOR*/) && _small.Copy(_half.Dc, _half.Width, _half.Height, 4 /*HALFTONE*/);
                }
                else ok = _small.Copy(screen, sw, sh, 4 /*HALFTONE*/);
                ok = ok && _small.Read(pixels);
            }
            finally { ReleaseDC(IntPtr.Zero, screen); }
            if (!ok) { Release(); return null; }
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha at 0
            // The two buffers change places: readers copy the last one under the lock, so the other is free to draw in.
            lock (_lock) { _spare = _lastPixels; _lastPixels = pixels; _lastPixelsAt = DateTime.UtcNow; _lastPixelsPid = _pid; }
            return EncodeJpeg(pixels);
        }

        private static byte[] EncodeJpeg(byte[] bgra)
        {
            _jpeg ??= new MemoryStream(64 * 1024);
            _jpeg.SetLength(0);
            var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                using var bitmap = new Bitmap(Width, Height, Width * 4, PixelFormat.Format32bppRgb, pin.AddrOfPinnedObject());
                bitmap.SetResolution(96, 96);
                bitmap.Save(_jpeg, Jpeg.Encoder, Jpeg.Quality);
            }
            finally { pin.Free(); }
            return _jpeg.ToArray();
        }

        /// <summary>Windows' JPEG encoder at quality 70 (a class of its own: looked up at the first frame, not when Scarlett starts).</summary>
        private static class Jpeg
        {
            public static readonly ImageCodecInfo Encoder = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
            public static readonly EncoderParameters Quality = new(1) { Param = { [0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L) } };
        }

        /// <summary>A bitmap in memory to shrink a picture into, with its device context. One thread.</summary>
        private sealed class Canvas : IDisposable
        {
            public readonly IntPtr Dc;
            public readonly int Width, Height;
            private readonly IntPtr _bitmap, _old;

            public Canvas(IntPtr like, int width, int height)
            {
                (Width, Height) = (width, height);
                Dc = CreateCompatibleDC(like);
                _bitmap = CreateCompatibleBitmap(like, width, height);
                _old = SelectObject(Dc, _bitmap);
            }

            public bool Copy(IntPtr from, int width, int height, int mode)
            {
                SetStretchBltMode(Dc, mode);
                SetBrushOrgEx(Dc, 0, 0, IntPtr.Zero);
                return _bitmap != IntPtr.Zero && StretchBlt(Dc, 0, 0, Width, Height, from, 0, 0, width, height, 0x00CC0020 /*SRCCOPY*/);
            }

            public bool Read(byte[] pixels)
            {
                SelectObject(Dc, _old); // Windows reads a bitmap's pixels only while it isn't selected
                var info = new BITMAPINFOHEADER { biSize = 40, biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32 };
                bool ok = GetDIBits(Dc, _bitmap, 0, Height, pixels, ref info, 0) != 0;
                SelectObject(Dc, _bitmap);
                return ok;
            }

            public void Dispose()
            {
                SelectObject(Dc, _old);
                DeleteObject(_bitmap);
                DeleteDC(Dc);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bmp, int start, int lines, byte[] bits, ref BITMAPINFOHEADER info, int usage);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    }
}
