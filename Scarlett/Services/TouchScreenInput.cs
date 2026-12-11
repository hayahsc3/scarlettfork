using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Reads the touch screen's own reports in the background (raw input, as the controllers are read), whatever
    /// window is in front, and raises <see cref="Swiped"/> for a swipe in from the left edge or back to it (EdgeSwipe). No
    /// window of Scarlett's has to be under the finger, so it works over a game, and nothing is taken from the game:
    /// it still gets the touch. A touch screen reports only while it is touched, so this costs nothing at rest.
    /// It runs where there is a built-in touch screen Scarlett can read (<see cref="Usable"/>).
    /// </summary>
    internal static class TouchScreenInput
    {
        /// <summary>A finger came in from the left edge, or swiped back to the left. Raised on the listener's thread.</summary>
        internal static event Action<SwipeKind>? Swiped;

        private static volatile bool _running;
        private static IntPtr _window;
        private static WndProc? _proc; // kept alive for as long as the window lives
        private static readonly Dictionary<IntPtr, Device?> Devices = new(); // the listener's thread only
        private static int _reportErrors;

        /// <summary>
        /// Whether there is a touch screen whose swipes Scarlett can read: a built-in one that is ready, on a display
        /// that is not turned (a turned panel reports along its own sides, which Scarlett does not map yet). Where
        /// this is false Windows keeps its own swipe from the left edge.
        /// </summary>
        internal static bool Usable()
        {
            const int Digitizer = 94 /* SM_DIGITIZER */, IntegratedTouch = 0x01, Ready = 0x80;
            try { return (GetSystemMetrics(Digitizer) & (IntegratedTouch | Ready)) == (IntegratedTouch | Ready) && !Device.Turned(); }
            catch { return false; }
        }

        internal static void Start()
        {
            if (_running) return;
            _running = true;
            // A background thread: it ends with the process (Stop is there for a clean close).
            var thread = new Thread(Run) { IsBackground = true, Name = "TouchScreenInput" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        internal static void Stop()
        {
            _running = false;
            var window = Interlocked.CompareExchange(ref _window, IntPtr.Zero, IntPtr.Zero);
            if (window != IntPtr.Zero) PostMessage(window, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        private const uint WmQuit = 0x0012;

        private static void Run()
        {
            IntPtr hwnd = IntPtr.Zero;
            try
            {
                _proc = WindowProc;
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettTouch", hInstance = GetModuleHandle(null) };
                RegisterClassEx(ref wc);
                hwnd = CreateWindowEx(0, "ScarlettTouch", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) { DebugLogger.Log($"[Touch] the listener's window could not be created ({Marshal.GetLastWin32Error()})"); return; }
                Interlocked.Exchange(ref _window, hwnd);
                if (_running)
                {
                    var touch = new RAWINPUTDEVICE { usUsagePage = 0x0D, usUsage = 0x04 /* touch screen */, dwFlags = RidevInputSink | RidevDevNotify, hwndTarget = hwnd };
                    bool ok = RegisterRawInputDevices(new[] { touch }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                    DebugLogger.Log(ok ? "[Touch] listening to the touch screen for a swipe from the left edge"
                        : $"[Touch] registration failed ({Marshal.GetLastWin32Error()})");
                }
                else PostMessage(hwnd, WmQuit, IntPtr.Zero, IntPtr.Zero); // stopped while starting
                int result;
                while ((result = GetMessage(out var msg, IntPtr.Zero, 0, 0)) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
                if (result < 0) DebugLogger.Log($"[Touch] listener ended: GetMessage failed ({Marshal.GetLastWin32Error()})");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Touch] listener failed: {ex.Message}");
            }
            finally
            {
                if (hwnd != IntPtr.Zero)
                {
                    Interlocked.CompareExchange(ref _window, IntPtr.Zero, hwnd);
                    DestroyWindow(hwnd);
                }
                foreach (var device in Devices.Values) device?.Release();
                Devices.Clear();
            }
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FE /* WM_INPUT_DEVICE_CHANGE */ && wParam.ToInt64() is 1 or 2 /* removal */)
            {
                if (Devices.Remove(lParam, out var gone)) gone?.Release();
            }
            if (msg == 0x00FF /* WM_INPUT */)
            {
                try { Read(lParam); }
                catch (Exception ex) { if (_reportErrors++ < 3) DebugLogger.Log($"[Touch] report failed: {ex.Message}"); }
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void Read(IntPtr handle)
        {
            uint size = 0, header = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
            GetRawInputData(handle, RidInput, IntPtr.Zero, ref size, header);
            if (size == 0) return;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(handle, RidInput, buffer, ref size, header) != size) return;
                var head = Marshal.PtrToStructure<RAWINPUTHEADER>(buffer);
                if (head.dwType != 2 /* RIM_TYPEHID */) return;
                if (!Devices.TryGetValue(head.hDevice, out var device)) Devices[head.hDevice] = device = Device.Open(head.hDevice);
                if (device == null) return;
                int sizeHid = Marshal.ReadInt32(buffer, (int)header);
                int count = Marshal.ReadInt32(buffer, (int)header + 4);
                if (sizeHid <= 0 || count <= 0 || header + 8 + (long)sizeHid * count > size) return;
                for (int i = 0; i < count; i++)
                {
                    var report = device.Buffer(sizeHid);
                    Marshal.Copy(buffer + (int)header + 8 + sizeHid * i, report, 0, sizeHid);
                    if (device.Feed(report) is var kind and not SwipeKind.None) Swiped?.Invoke(kind);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        /// <summary>One touch screen: where its reports keep each finger, and the touch under way.</summary>
        private sealed class Device
        {
            private readonly IntPtr _preparsed;
            // Each finger a report can carry is a collection of its own (its link), with its tip switch and position.
            private readonly List<ushort> _fingers = new();
            private (int Min, int Max) _x, _y;
            private ushort _countLink;
            private bool _hasCount;
            private readonly ushort[] _usages = new ushort[16];
            private readonly EdgeSwipe _swipe = new();
            private byte[] _report = Array.Empty<byte>();
            private bool _touching, _turned, _loggedFirst, _loggedTurned;

            private Device(IntPtr preparsed) => _preparsed = preparsed;

            public void Release() => Marshal.FreeHGlobal(_preparsed);

            public byte[] Buffer(int size) => _report.Length == size ? _report : _report = new byte[size];

            public static Device? Open(IntPtr handle)
            {
                uint size = 0;
                GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref size);
                if (size == 0) return null;
                var preparsed = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RidiPreparsedData, preparsed, ref size) != size) { Marshal.FreeHGlobal(preparsed); return null; }
                var device = new Device(preparsed);
                if (!device.ReadLayout())
                {
                    device.Release();
                    return null;
                }
                return device;
            }

            private bool ReadLayout()
            {
                var caps = new byte[64];
                if (HidP_GetCaps(_preparsed, caps) != HidpStatusSuccess) return false;
                ushort valueCount = BitConverter.ToUInt16(caps, 48);
                if (valueCount == 0) return false;
                var values = new byte[valueCount * 72];
                if (HidP_GetValueCaps(0 /* input */, values, ref valueCount, _preparsed) != HidpStatusSuccess) return false;
                var withX = new SortedSet<ushort>();
                var withY = new HashSet<ushort>();
                for (int i = 0; i < valueCount; i++)
                {
                    int at = i * 72;
                    ushort page = BitConverter.ToUInt16(values, at), link = BitConverter.ToUInt16(values, at + 6);
                    bool isRange = values[at + 12] != 0;
                    ushort first = BitConverter.ToUInt16(values, at + 56), last = isRange ? BitConverter.ToUInt16(values, at + 58) : first;
                    int min = BitConverter.ToInt32(values, at + 40), max = BitConverter.ToInt32(values, at + 44);
                    int bits = BitConverter.ToUInt16(values, at + 18);
                    if (max <= min && bits is > 0 and < 32) { min = 0; max = (int)((1u << bits) - 1); } // unsigned ranges declared as signed
                    for (ushort u = first; u <= last && u >= first; u++)
                    {
                        if (page == 0x01 && u == 0x30) { withX.Add(link); _x = (min, max); }
                        else if (page == 0x01 && u == 0x31) { withY.Add(link); _y = (min, max); }
                        else if (page == 0x0D && u == 0x54) { _hasCount = true; _countLink = link; }
                        if (u == ushort.MaxValue) break;
                    }
                }
                foreach (ushort link in withX)
                    if (withY.Contains(link)) _fingers.Add(link);
                int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
                if (width > 0 && height > 0) _swipe.Aspect = (double)width / height;
                DebugLogger.Log($"[Touch] touch screen: {_fingers.Count} fingers a report, x {_x.Min}..{_x.Max}, y {_y.Min}..{_y.Max}, "
                    + $"contact count {(_hasCount ? "reported" : "not reported")}, screen {width}x{height}");
                return _fingers.Count > 0 && _x.Max > _x.Min && _y.Max > _y.Min;
            }

            /// <summary>One report, and the swipe it made of the touch under way, if any.</summary>
            public SwipeKind Feed(byte[] report)
            {
                int limit = _fingers.Count;
                bool padding = false;
                if (_hasCount && HidP_GetUsageValue(0, 0x0D, _countLink, 0x54, out uint contacts, _preparsed, report, (uint)report.Length) == HidpStatusSuccess)
                {
                    // The fingers down fill the first places. A count of none is a further report of the same
                    // frame (a screen with more fingers than fit one report), or says nothing.
                    if (contacts == 0) padding = true;
                    else if (contacts < limit) limit = (int)contacts;
                }
                int down = 0;
                bool read = false;
                double x = 0, y = 0;
                uint rawX = 0, rawY = 0;
                for (int i = 0; i < limit; i++)
                {
                    ushort link = _fingers[i];
                    uint count = (uint)_usages.Length;
                    if (HidP_GetUsages(0, 0x0D, link, _usages, ref count, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) continue;
                    read = true;
                    bool tip = false;
                    for (int u = 0; u < count && u < _usages.Length; u++)
                        if (_usages[u] == 0x42 /* tip switch */) { tip = true; break; }
                    if (!tip) continue;
                    if (HidP_GetUsageValue(0, 0x01, link, 0x30, out uint vx, _preparsed, report, (uint)report.Length) != HidpStatusSuccess
                        || HidP_GetUsageValue(0, 0x01, link, 0x31, out uint vy, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) continue;
                    if (down++ > 0) continue;
                    rawX = vx;
                    rawY = vy;
                    x = Math.Clamp(((int)vx - _x.Min) / (double)(_x.Max - _x.Min), 0, 1);
                    y = Math.Clamp(((int)vy - _y.Min) / (double)(_y.Max - _y.Min), 0, 1);
                }
                if (!read) return SwipeKind.None;              // another of the screen's reports (its settings, a pen)
                if (down == 0 && padding) return SwipeKind.None;

                bool wasTouching = _touching, wasAtEdge = _swipe.AtEdge, wasFired = _swipe.Fired;
                var moved = _swipe.Moved;
                // The screen reports in the panel's own orientation: only read where Windows shows it unturned.
                // Looked up as a touch begins, not at every report of it.
                if (down > 0 && !wasTouching) _turned = Turned();
                _touching = down > 0;
                if (_turned)
                {
                    if (!_loggedTurned) DebugLogger.Log("[Touch] the display is turned from the panel's own orientation: the left swipe is not read here yet");
                    _loggedTurned = true;
                    return SwipeKind.None;
                }
                var kind = _swipe.Feed(down, x, y, Environment.TickCount64);
                bool fired = kind != SwipeKind.None;
                if (_touching && !wasTouching)
                {
                    if (!_loggedFirst) DebugLogger.Log(FormattableString.Invariant($"[Touch] first touch read: {x:0.000},{y:0.000} of the screen (raw {rawX},{rawY})"));
                    _loggedFirst = true;
                    if (_swipe.AtEdge) DebugLogger.Log(FormattableString.Invariant($"[Touch] a finger landed at the left edge ({x:0.000},{y:0.000})"));
                }
                else if (fired)
                {
                    var now = _swipe.Moved;
                    DebugLogger.Log(FormattableString.Invariant($"[Touch] swipe {kind}: {now.Across:0.000} across, {now.Down:0.000} down in {now.Ms} ms"));
                }
                else if (wasAtEdge && !wasFired && !_swipe.AtEdge)
                    DebugLogger.Log(FormattableString.Invariant($"[Touch] the edge touch was no swipe: {moved.Across:0.000} across, {moved.Down:0.000} down in {moved.Ms} ms, {down} fingers now"));
                return kind;
            }

            internal static bool Turned()
            {
                var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                return EnumDisplaySettings(null, -1 /* ENUM_CURRENT_SETTINGS */, ref mode) && mode.dmDisplayOrientation != 0;
            }
        }

        private const uint RidevInputSink = 0x00000100, RidevDevNotify = 0x00002000;
        private const uint RidInput = 0x10000003, RidiPreparsedData = 0x20000005;
        private const int HidpStatusSuccess = 0x00110000;

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProc lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        // The display form of DEVMODE, up to the fields read here and padded to its full size.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public uint dmFields;
            public int dmPositionX, dmPositionY;
            public uint dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? device, int mode, ref DEVMODE devMode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, IntPtr data, ref uint size, uint headerSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort link, ushort[] usages, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);
    }
}
