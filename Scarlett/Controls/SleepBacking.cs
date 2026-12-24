using Scarlett.Services;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics;

namespace Scarlett.Controls
{
    /// <summary>
    /// A plain black window right behind the sleep screen, there once the animation has covered the game and gone before
    /// the picture comes back. The sleep screen's own window can be see-through, so to Windows the game under it may still
    /// show and it keeps being composed, or put on the display by the graphics chip itself, next to the black above it: a
    /// strip of it stayed visible at the right edge on an Ally and a Legion Go 2 while the sleep screen's window measured
    /// exactly the display. This one is painted by Windows and solid, so nothing behind it is drawn at all.
    /// UI thread, except <see cref="LookAtEdge"/>.
    /// </summary>
    internal sealed class SleepBacking
    {
        private const string ClassName = "ScarlettSleepBacking";
        private const uint Popup = 0x80000000, Topmost = 0x00000008, ToolWindow = 0x00000080, NoActivate = 0x08000000;
        private const uint NoActivateFlag = 0x0010, ShowWindowFlag = 0x0040;
        private static readonly WindowProc Procedure = OnMessage;
        private static bool _registered;
        private readonly IntPtr _hwnd;

        public SleepBacking()
        {
            var instance = GetModuleHandle(null);
            if (!_registered)
            {
                var windowClass = new WindowClass
                {
                    Procedure = Procedure, Instance = instance, Cursor = LoadCursor(IntPtr.Zero, new IntPtr(32512)),
                    Background = GetStockObject(4 /* BLACK_BRUSH */), Name = ClassName,
                };
                if (RegisterClass(ref windowClass) == 0) throw new Win32Exception();
                _registered = true;
            }
            _hwnd = CreateWindowEx(NoActivate | ToolWindow | Topmost, ClassName, "Scarlett sleep screen", Popup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero) throw new Win32Exception();
            int on = 1, square = 1;
            DwmSetWindowAttribute(_hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
            DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref square /* DWMWCP_DONOTROUND */, sizeof(int));
        }

        public bool Showing { get; private set; }

        /// <summary>Show it (or fit it again) directly behind <paramref name="screen"/>, over <paramref name="bounds"/>.</summary>
        public void ShowBehind(IntPtr screen, RectInt32 bounds)
        {
            SetWindowPos(_hwnd, screen, bounds.X, bounds.Y, bounds.Width, bounds.Height, NoActivateFlag | ShowWindowFlag);
            Showing = true;
        }

        public void Hide()
        {
            if (!Showing) return;
            ShowWindow(_hwnd, 0 /* SW_HIDE */);
            Showing = false;
        }

        /// <summary>
        /// For the log: how light the last columns at the right edge of <paramref name="bounds"/> are as Windows composes them
        /// (0 is black), and which windows lie over the sleep screen there. Black here with a strip still seen on the display
        /// means the graphics chip shows it, not a window. Takes a few milliseconds; not on the UI thread.
        /// </summary>
        public static string LookAtEdge(IntPtr screen, RectInt32 bounds)
        {
            const int Columns = 12;
            var text = new StringBuilder("right edge, lightest of each column: ");
            IntPtr desktop = GetDC(IntPtr.Zero), memory = CreateCompatibleDC(desktop), bitmap = CreateCompatibleBitmap(desktop, Columns, bounds.Height);
            try
            {
                var before = SelectObject(memory, bitmap);
                bool copied = BitBlt(memory, 0, 0, Columns, bounds.Height, desktop, bounds.X + bounds.Width - Columns, bounds.Y, 0x00CC0020 /* SRCCOPY */);
                SelectObject(memory, before);
                var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = Columns, Height = -bounds.Height, Planes = 1, Bits = 32 };
                var pixels = new int[Columns * bounds.Height];
                if (!copied || GetDIBits(memory, bitmap, 0, (uint)bounds.Height, pixels, ref header, 0) == 0) text.Append("not readable");
                else
                    for (int x = 0; x < Columns; x++)
                    {
                        int lightest = 0;
                        // Below the power button's light and hint.
                        for (int y = bounds.Height / 8; y < bounds.Height; y++)
                        {
                            int p = pixels[y * Columns + x];
                            lightest = Math.Max(lightest, Math.Max(p & 255, Math.Max((p >> 8) & 255, (p >> 16) & 255)));
                        }
                        text.Append(x == 0 ? "" : ",").Append(lightest);
                    }
            }
            finally
            {
                DeleteObject(bitmap);
                DeleteDC(memory);
                ReleaseDC(IntPtr.Zero, desktop);
            }
            int over = 0;
            // Above the sleep screen in the stack of windows, and reaching the right edge.
            for (var window = GetWindow(screen, 3 /* GW_HWNDPREV */); window != IntPtr.Zero && over < 6; window = GetWindow(window, 3))
            {
                if (!IsWindowVisible(window) || LaunchMonitor.IsCloaked(window) || !GetWindowRect(window, out var r)) continue;
                if (r.Right <= bounds.X + bounds.Width - 200 || r.Left >= bounds.X + bounds.Width || r.Bottom <= bounds.Y || r.Top >= bounds.Y + bounds.Height || r.Right <= r.Left) continue;
                var name = new StringBuilder(128);
                GetClassName(window, name, name.Capacity);
                GetWindowThreadProcessId(window, out uint process);
                text.Append(over++ == 0 ? "; over it there: " : ", ").Append($"[{name}] pid {process} {r.Right - r.Left}x{r.Bottom - r.Top} at {r.Left},{r.Top}");
            }
            return text.Append(over == 0 ? "; no window over it there" : "").ToString();
        }

        // Never activated by a click or touch, as the sleep screen.
        private static IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam) =>
            message is 0x0021 /* WM_MOUSEACTIVATE */ or 0x024B /* WM_POINTERACTIVATE */ ? new IntPtr(3) : DefWindowProc(hwnd, message, wParam, lParam);

        private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClass
        {
            public uint Style;
            public WindowProc Procedure;
            public int ClassExtra, WindowExtra;
            public IntPtr Instance, Icon, Cursor, Background;
            public string? Menu, Name;
        }

        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public int Size, Width, Height;
            public short Planes, Bits;
            public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClass(ref WindowClass windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int size);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr handle);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int width, int height, IntPtr from, int fromX, int fromY, uint operation);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, [Out] int[] pixels, ref BitmapHeader header, uint usage);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
