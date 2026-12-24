using System;
using System.Runtime.InteropServices;

namespace Scarlett.Services
{
    /// <summary>
    /// The mouse's and trackpad's own movement, for PointerHider. Raw Input reports what the finger did, also where the
    /// pointer can't follow: parked in a corner of the screen, it can't go right or down. It
    /// reports nothing for a place Scarlett puts the pointer in (SetCursorPos: parking it, and Quicker trackpad next to a
    /// suspended game with anti-cheat, which says so itself) or for a window appearing under the pointer. Movement a
    /// program sends (SendInput: gyro aiming) does arrive and can't be told apart here; PointerRules' quiet time after gyro
    /// deals with that.
    /// Registered without RIDEV_INPUTSINK, so it arrives only while one of Scarlett's windows is in front and never runs
    /// next to a game, and only while <see cref="Listen"/> is on. Raw Input hands a device class to one window per process,
    /// so if something else in Scarlett's process has the mouse already it is left alone. The one that shares it is Quicker
    /// trackpad (TrackpadStartInput): while that has the mouse (<see cref="Lent"/>), it passes on what it hears over
    /// Scarlett (<see cref="Heard"/>). UI thread: its message loop also serves this message-only window.
    /// </summary>
    internal static class RawMouse
    {
        private const string ClassName = "ScarlettRawMouse";
        private const uint WmInput = 0x00FF, RidInput = 0x10000003, RidevRemove = 0x00000001;
        private const ushort MoveAbsolute = 0x0001;
        /// <summary>What Windows puts in the extra information of a mouse event it made from a touch or pen (low byte varies).</summary>
        private const uint TouchMark = 0xFF515700;
        private static readonly uint DeviceSize = (uint)Marshal.SizeOf<RAWINPUTDEVICE>();
        private static readonly uint InputSize = (uint)Marshal.SizeOf<RAWINPUT>();

        private static WndProc? _proc; // kept: Windows calls it for as long as the window exists
        private static IntPtr _window;
        private static bool _failed;
        private static int _errors;
        private static bool _lent;

        /// <summary>Movement in the device's own steps (right and down positive). UI thread.</summary>
        internal static Action<int, int>? Moved;

        /// <summary>Movement arrives here while Scarlett is in front.</summary>
        internal static bool Listening { get; private set; }

        /// <summary>
        /// The last movement came as a place on the screen, not a distance (a virtual machine, a remote desktop): it moves
        /// the pointer out of any corner by itself, and only the pointer's position tells how far.
        /// </summary>
        internal static bool Absolute { get; private set; }

        /// <summary>Start or stop hearing the mouse. Doing it again changes nothing.</summary>
        internal static void Listen(bool on)
        {
            if (on == Listening || (on && _failed)) return;
            if (_lent) { Listening = on; return; }
            if (!on)
            {
                Listening = false;
                // Without a window, as Windows asks for when taking a registration back.
                Register(new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RidevRemove });
                return;
            }
            if (!Ready()) { _failed = true; return; }
            if (!Register(new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, hwndTarget = _window }))
            {
                DebugLogger.Log($"[Pointer] the mouse's own movement can't be heard (error {Marshal.GetLastWin32Error()}); going by the pointer's position");
                _failed = true;
                return;
            }
            Listening = true;
        }

        /// <summary>
        /// Quicker trackpad takes the mouse, or has given it back: listening goes on either way. Lend before it registers;
        /// say it is back once it no longer is registered. UI thread.
        /// </summary>
        internal static void Lent(bool lent)
        {
            if (_lent == lent) return;
            _lent = lent;
            if (lent || !Listening) return;
            Listening = false;
            Listen(true);
        }

        /// <summary>What Quicker trackpad heard over Scarlett since it last said: steps, or that it was a place. UI thread.</summary>
        internal static void Heard(int dx, int dy, bool place)
        {
            if (!_lent || !Listening) return;
            if (place) Absolute = true;
            if (dx == 0 && dy == 0) return;
            Absolute = false;
            Moved?.Invoke(dx, dy);
        }

        /// <summary>Movement Windows made from a touch screen or a pen, by its extra information.</summary>
        internal static bool FromTouch(uint extra) => (extra & 0xFFFFFF00) == TouchMark;

        private static bool Ready()
        {
            if (TakenElsewhere())
            {
                DebugLogger.Log("[Pointer] something else in Scarlett already hears the mouse's own movement; going by the pointer's position");
                return false;
            }
            if (_window != IntPtr.Zero) return true;
            _proc = WindowProc;
            var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = ClassName, hInstance = GetModuleHandle(null) };
            RegisterClassEx(ref wc);
            _window = CreateWindowEx(0, ClassName, "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (_window != IntPtr.Zero) return true;
            DebugLogger.Log($"[Pointer] no window to hear the mouse with (error {Marshal.GetLastWin32Error()}); going by the pointer's position");
            return false;
        }

        /// <summary>Another window of this process is registered for the mouse: registering here would take it away for good.</summary>
        private static bool TakenElsewhere()
        {
            uint count = 0;
            GetRegisteredRawInputDevices(null, ref count, DeviceSize);
            if (count == 0) return false;
            var devices = new RAWINPUTDEVICE[count];
            uint got = GetRegisteredRawInputDevices(devices, ref count, DeviceSize);
            if (got == uint.MaxValue) return false;
            for (int i = 0; i < got; i++)
                if (devices[i].usUsagePage == 0x01 && devices[i].usUsage == 0x02 && devices[i].hwndTarget != _window) return true;
            return false;
        }

        private static bool Register(RAWINPUTDEVICE device) => RegisterRawInputDevices(new[] { device }, 1, DeviceSize);

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WmInput && Listening)
            {
                // An error let out of a window procedure ends the app.
                try { Read(lParam); }
                catch (Exception ex) { if (_errors++ < 3) DebugLogger.Log($"[Pointer] reading the mouse's movement failed: {ex.Message}"); }
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        private static void Read(IntPtr handle)
        {
            uint size = InputSize;
            uint got = GetRawInputData(handle, RidInput, out var input, ref size, (uint)Marshal.SizeOf<RAWINPUTHEADER>());
            if (got == uint.MaxValue || got == 0 || input.Header.dwType != 0 /* RIM_TYPEMOUSE */) return;
            if (FromTouch(input.Mouse.ulExtraInformation)) return;
            if ((input.Mouse.usFlags & MoveAbsolute) != 0) { Absolute = true; return; }
            if (input.Mouse.lLastX == 0 && input.Mouse.lLastY == 0) return; // a button or the wheel
            Absolute = false;
            Moved?.Invoke(input.Mouse.lLastX, input.Mouse.lLastY);
        }

        private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public WndProc lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }
        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        // ulButtons is aligned to 4, so two unused bytes follow usFlags.
        [StructLayout(LayoutKind.Sequential)]
        private struct RAWMOUSE
        {
            public ushort usFlags, padding;
            public uint ulButtons, ulRawButtons;
            public int lLastX, lLastY;
            public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)] private struct RAWINPUT { public RAWINPUTHEADER Header; public RAWMOUSE Mouse; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRegisteredRawInputDevices([In, Out] RAWINPUTDEVICE[]? devices, ref uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetRawInputData(IntPtr handle, uint command, out RAWINPUT data, ref uint size, uint headerSize);
    }
}
