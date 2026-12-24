using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Reads PlayStation pads — the DualSense and the DualSense Edge, over USB or Bluetooth — while Scarlett runs,
    /// whatever is in front. Windows hands their input to no app (they are not XInput pads, and Windows.Gaming.Input
    /// doesn't list them), so this listens to the pad's HID reports with Raw Input and decodes them with the HID
    /// parser. This listener is also the process's one and only registration of the gamepad and joystick classes:
    /// Raw Input delivers a class to a single window per process, the last one to register it, so BackgroundGamepad
    /// (Xbox-compatible pads) has no window of its own — every report and every unplug is handed to it from here.
    /// The buttons come out as the Xbox buttons they sit
    /// opposite (Cross is A, Circle is B, Square is X, Triangle is Y, Create is View, Options is Menu), so
    /// ControllerInput drives Scarlett's screens with them like any other controller. The PS button has no Xbox
    /// opposite: it is latched for the menu shortcut, and so is Create + Options, standing in for View + Menu.
    /// </summary>
    internal static class DualSenseInput
    {
        private static readonly object Lock = new();
        private static readonly Dictionary<IntPtr, PadReading> Readings = new();
        private static readonly Dictionary<IntPtr, Device?> Devices = new();
        private static WndProc? _proc;
        private static IntPtr _window;
        private static volatile bool _running;
        // The PS button and the Create + Options chord: latched until asked for (MainWindow's menu shortcut polls).
        private static int _guideSeen;
        private static int _chordSeen;
        private static int _reportErrors;

        /// <summary>Start listening. Once is enough; later calls do nothing.</summary>
        internal static void Start()
        {
            if (_running) return;
            _running = true;
            // A background thread: it ends with the process (Stop is there for a clean close).
            var thread = new Thread(Run) { IsBackground = true, Name = "DualSenseInput" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        /// <summary>Stop listening and forget every pad (Scarlett is closing). The listener thread does the cleanup.</summary>
        internal static void Stop()
        {
            _running = false;
            var window = Interlocked.CompareExchange(ref _window, IntPtr.Zero, IntPtr.Zero);
            if (window != IntPtr.Zero) PostMessage(window, WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        private const GamepadButtons Chord = GamepadButtons.Menu | GamepadButtons.View;

        /// <summary>Every pad's latest state, combined (as BackgroundGamepad.Current does for Xbox pads).</summary>
        internal static PadReading Current
        {
            get
            {
                lock (Lock)
                {
                    GamepadButtons buttons = 0;
                    double x = 0, y = 0, lt = 0, rt = 0, rx = 0, ry = 0;
                    foreach (var r in Readings.Values)
                    {
                        buttons |= r.Buttons;
                        if (Math.Abs(r.X) > Math.Abs(x)) x = r.X;
                        if (Math.Abs(r.Y) > Math.Abs(y)) y = r.Y;
                        if (Math.Abs(r.RightX) > Math.Abs(rx)) rx = r.RightX;
                        if (Math.Abs(r.RightY) > Math.Abs(ry)) ry = r.RightY;
                        lt = Math.Max(lt, r.LeftTrigger);
                        rt = Math.Max(rt, r.RightTrigger);
                    }
                    return new PadReading(buttons, x, y, lt, rt, rx, ry);
                }
            }
        }

        /// <summary>Any button of any pad is down, as ControllerInput.IsAnyButtonDown asks of an Xbox pad. A trigger
        /// pulled all the way counts too: its HID pressed-all-the-way bits (usages 7 / 8) arrive as a trigger reading
        /// of exactly 1.0, the only value the pad reports when pulled.</summary>
        internal static bool AnyButtonDown
        {
            get
            {
                lock (Lock)
                    foreach (var reading in Readings.Values)
                        if (reading.Buttons != 0 || reading.LeftTrigger >= 1.0 || reading.RightTrigger >= 1.0) return true;
                return false;
            }
        }

        /// <summary>The PS button was down since the last call (once per press, however fast the tap).</summary>
        internal static bool TakeGuidePress() => Interlocked.Exchange(ref _guideSeen, 0) != 0;

        /// <summary>
        /// Create and Options were pressed together since the last call, or are: a quick press can start and end
        /// between two polls, so every report that shows the chord is remembered until asked for (as
        /// BackgroundGamepad.TakeMenuChord does for View + Menu).
        /// </summary>
        internal static bool TakeMenuChord()
        {
            bool seen = Interlocked.Exchange(ref _chordSeen, 0) != 0;
            lock (Lock)
            {
                foreach (var reading in Readings.Values)
                    if ((reading.Buttons & Chord) == Chord) return true;
            }
            return seen;
        }

        private const uint WmQuit = 0x0012;

        private static void Run()
        {
            IntPtr hwnd = IntPtr.Zero;
            try
            {
                _proc = WindowProc;
                var wc = new WNDCLASSEX { cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(), lpfnWndProc = _proc, lpszClassName = "ScarlettDualSense", hInstance = GetModuleHandle(null) };
                RegisterClassEx(ref wc);
                hwnd = CreateWindowEx(0, "ScarlettDualSense", "", 0, 0, 0, 0, 0, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero) { DebugLogger.Log($"[Pad] dualsense: the listener's window could not be created ({Marshal.GetLastWin32Error()})"); return; }
                Interlocked.Exchange(ref _window, hwnd);
                if (_running)
                {
                    RegisterDevices(hwnd);
                    RefreshPresence(); // a pad already plugged in at start counts from here, before its first press
                }
                else PostMessage(hwnd, WmQuit, IntPtr.Zero, IntPtr.Zero); // stopped while starting
                using var queue = new MessageQueue();
                PadReportLoop.Run(queue, _rest);
                // Every Xbox pad and PlayStation pad report comes through this loop: if it ends without a Stop,
                // the pads are deaf until the app restarts, so say why it ended.
                if (queue.Error != 0) DebugLogger.Log($"[Pad] dualsense listener ended: GetMessage failed ({queue.Error})");
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Pad] dualsense input failed: {ex.Message}");
            }
            finally
            {
                if (hwnd != IntPtr.Zero)
                {
                    Interlocked.CompareExchange(ref _window, IntPtr.Zero, hwnd);
                    DestroyWindow(hwnd);
                }
                // Only this thread reads the pads' reports, so it is the one to let their descriptions go.
                lock (Lock)
                {
                    foreach (var device in Devices.Values) device?.Release();
                    Devices.Clear();
                    Readings.Clear();
                }
            }
        }

        // Whether the pads are at rest. Only the listener's thread touches it.
        private static readonly PadRest _rest = new(Environment.TickCount64);

        // The controllers unplugged, and when, until a report or an arrival under the same handle. Only the listener's thread.
        private static readonly Dictionary<IntPtr, long> Left = new();

        /// <summary>
        /// A report left over from a controller unplugged a moment ago: a button it shows down would stay down. Only for a
        /// moment, so a controller that comes back under the same handle is heard whatever Windows says about it.
        /// </summary>
        private static bool JustLeft(IntPtr device)
        {
            if (Left.Count == 0 || !Left.TryGetValue(device, out long at)) return false;
            if (Environment.TickCount64 - at < 100) return true;
            Left.Remove(device);
            return false;
        }

        /// <summary>
        /// The listener thread's messages and the timer it waits with. A high-resolution waitable timer: an ordinary one
        /// comes back up to 15.6 ms late unless timeBeginPeriod speeds up Windows' clock for everything, which would cost
        /// more than the waits save.
        /// </summary>
        private sealed class MessageQueue : IPadReportQueue, IDisposable
        {
            private readonly IntPtr _timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess);

            /// <summary>Why GetMessage failed; 0 when it didn't.</summary>
            public int Error { get; private set; }

            public long Now => Environment.TickCount64;

            public bool HandleNext()
            {
                int result = GetMessage(out var msg, IntPtr.Zero, 0, 0);
                if (result < 0) Error = Marshal.GetLastWin32Error();
                if (result <= 0) return false;
                Handle(ref msg);
                return true;
            }

            public bool HandleWaiting()
            {
                while (PeekMessage(out var msg, IntPtr.Zero, 0, 0, 1 /* PM_REMOVE */))
                {
                    if (msg.message == WmQuit) return false;
                    Handle(ref msg);
                }
                return true;
            }

            private static void Handle(ref MSG msg)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            public double Collect()
            {
                long started = Stopwatch.GetTimestamp();
                long due = -PadRest.WaitMs * TimeSpan.TicksPerMillisecond;
                if (_timer == IntPtr.Zero || !SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) return -1;
                WaitForSingleObject(_timer, 16); // never held up by the timer, whatever becomes of it
                return Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }

            public void Dispose()
            {
                if (_timer != IntPtr.Zero) CloseHandle(_timer);
            }
        }

        /// <summary>A device's path, empty when it is gone again. The listener's window procedure asks, so it never throws.</summary>
        private static string DeviceName(IntPtr handle)
        {
            uint length = 0;
            GetRawInputDeviceInfo(handle, RidiDeviceName, IntPtr.Zero, ref length);
            if (length is 0 or > 4096) return "";
            var name = Marshal.AllocHGlobal((int)length * 2 + 2);
            try
            {
                uint got = GetRawInputDeviceInfo(handle, RidiDeviceName, name, ref length);
                return got is 0 or uint.MaxValue ? "" : Marshal.PtrToStringUni(name, (int)got).TrimEnd('\0');
            }
            finally { Marshal.FreeHGlobal(name); }
        }

        private static void RegisterDevices(IntPtr hwnd)
        {
            var devices = new[]
            {
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x05 /* what a DualSense declares */, dwFlags = RidevInputSink | RidevDevNotify, hwndTarget = hwnd },
                new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x04 /* game pad */, dwFlags = RidevInputSink | RidevDevNotify, hwndTarget = hwnd },
            };
            if (!RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                DebugLogger.Log($"[Pad] dualsense registration failed ({Marshal.GetLastWin32Error()})");
        }

        private static IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == 0x00FE /* WM_INPUT_DEVICE_CHANGE */)
            {
                // GIDC_ARRIVAL is 1 and GIDC_REMOVAL is 2. A pad unplugged, or glitched off its USB port for a moment,
                // sends 2, and 1 when it is back: either way it starts afresh. Its last reading has to go with it: Current
                // combines every reading it holds, so one left behind with a button down (the pad's release
                // report never lands) keeps that button down for good, and ControllerInput's priming — which
                // waits for the reading to empty before it lets presses through — never lifts: the pad goes
                // dead in the app while Windows and every other app still see it fine.
                if (wParam.ToInt64() is 1 or 2 /* GIDC_ARRIVAL, GIDC_REMOVAL */)
                {
                    lock (Lock)
                    {
                        Readings.Remove(lParam);
                        if (Devices.Remove(lParam, out var device)) device?.Release();
                    }
                    BackgroundGamepad.Forget(lParam); // it hears the same reports, so it forgets the pad with us
                }
                _rest.Changed(lParam, Environment.TickCount64);
                // Its last reports may still be waiting (this message is handed out before them): not read any more.
                if (wParam.ToInt64() == 2 /* GIDC_REMOVAL */) Left[lParam] = Environment.TickCount64;
                else Left.Remove(lParam);
                RefreshPresence(); // a pad arrived or left: the screens' button faces follow
                if (wParam == (IntPtr)1 /* GIDC_ARRIVAL, by Windows' headers */ && PadArrivals.Current.Arrived(DeviceName(lParam), Environment.TickCount64) is { } arrived)
                    DebugLogger.Log($"[Pad] {arrived}");
            }
            if (msg == 0x00FF /* WM_INPUT */)
            {
                long started = Stopwatch.GetTimestamp();
                // Fetched once, for both readers.
                bool inUse = false;
                if (RawReports.TryRead(Fetch(lParam), out var reports) && !JustLeft(reports.Device))
                {
                    try { inUse = Read(reports); }
                    catch (Exception ex) { if (_reportErrors++ < 3) DebugLogger.Log($"[Pad] dualsense report failed: {ex.Message}"); }
                    var use = BackgroundGamepad.Offer(reports); // Xbox-compatible pads decode their own reports through here
                    _rest.Heard(reports.Device, inUse ? PadUse.Yes : use, Environment.TickCount64);
                }
                CountReport(started);
            }
            return DefWindowProc(hwnd, msg, wParam, lParam);
        }

        // This listener hears every controller for as long as Scarlett runs, a handheld's own pad included and with a
        // game in front. What that costs is written to the log every few minutes, so it can be read off a device.
        private static long _countedSince = Stopwatch.GetTimestamp(), _reportTicks;
        private static int _reportCount;
        private const int CountedMinutes = 5;

        private static void CountReport(long started)
        {
            long now = Stopwatch.GetTimestamp();
            _reportCount++;
            _reportTicks += now - started;
            double seconds = Stopwatch.GetElapsedTime(_countedSince, now).TotalSeconds;
            if (seconds < CountedMinutes * 60) return;
            DebugLogger.Log(FormattableString.Invariant(
                $"[Pad] listener: {_reportCount} reports in {seconds:F0} s ({_reportCount / seconds:F0} a second), {_reportTicks * 1000.0 / Stopwatch.Frequency:F1} ms spent on them; ")
                + FormattableString.Invariant($"at rest: {_rest.Waits} waits of {(_rest.Waits > 0 ? _rest.WaitedMs / _rest.Waits : 0):F1} ms, longest {_rest.LongestMs:F1} ms, given up {_rest.GivenUp} times"));
            _rest.ResetCounts();
            _countedSince = now;
            _reportCount = 0;
            _reportTicks = 0;
        }

        // The message being read. Only the listener's thread touches it.
        private static byte[] _message = new byte[256];

        /// <summary>A raw input message's bytes, in a buffer the next one reuses. Empty when it can't be read.</summary>
        private static ReadOnlySpan<byte> Fetch(IntPtr handle)
        {
            uint size = (uint)_message.Length;
            uint got = GetRawInputData(handle, RidInput, _message, ref size, (uint)RawReports.HeaderSize);
            if (got == uint.MaxValue)
            {
                // Too small for this one: ask how large it is, once.
                size = 0;
                GetRawInputData(handle, RidInput, null, ref size, (uint)RawReports.HeaderSize);
                if (size <= _message.Length) return default;
                _message = new byte[size];
                got = GetRawInputData(handle, RidInput, _message, ref size, (uint)RawReports.HeaderSize);
                if (got == uint.MaxValue) return default;
            }
            return _message.AsSpan(0, (int)got);
        }

        /// <returns>The report shows the pad in use.</returns>
        private static bool Read(RawReports reports)
        {
            if (DeviceFor(reports.Device) is not { } device) return false;
            // The latest report is the last one in the batch.
            var (reading, guide, chord) = device.Decode(reports.Latest.ToArray());
            lock (Lock) Readings[reports.Device] = reading;
            if (guide) Interlocked.Exchange(ref _guideSeen, 1);
            if (chord) Interlocked.Exchange(ref _chordSeen, 1);
            if (reading.InUse) UserActivity.Note();
            return reading.InUse || guide;
        }

        private static Device? DeviceFor(IntPtr handle)
        {
            lock (Lock)
                if (Devices.TryGetValue(handle, out var known)) return known;
            var device = Device.Open(handle);
            lock (Lock) Devices[handle] = device;
            if (device != null) RefreshPresence(); // it started reporting; a Bluetooth pad's path may name no pad
            return device;
        }

        /// <summary>Whether a PlayStation pad is connected, and so whether the screens draw its faces.
        /// A pad counts from the moment it is plugged in or paired — the system's device list names it —
        /// and for as long as it reports, even when its path names no pad (a Bluetooth one's may not).</summary>
        private static void RefreshPresence()
        {
            lock (Lock)
            {
                foreach (var device in Devices.Values)
                    if (device != null) { PadFace.Set(true); return; }
            }
            PadFace.Set(ConnectedPads() > 0);
        }

        /// <summary>How many of the system's raw input devices are a DualSense or a DualSense Edge.</summary>
        private static int ConnectedPads()
        {
            int size = Marshal.SizeOf<RAWINPUTDEVICELIST>();
            uint count = 0;
            GetRawInputDeviceList(null, ref count, size); // how many there are
            if (count == 0) return 0;
            var list = new RAWINPUTDEVICELIST[count];
            uint written = GetRawInputDeviceList(list, ref count, size);
            if (written != count) // a device arrived between the two calls and the list no longer fits: size it again, once
            {
                list = new RAWINPUTDEVICELIST[count];
                written = GetRawInputDeviceList(list, ref count, size);
                if (written != count) return 0;
            }
            int pads = 0;
            for (uint i = 0; i < written; i++)
            {
                if (list[i].dwType != 2 /* RIM_TYPEHID */) continue;
                uint length = 0;
                GetRawInputDeviceInfo(list[i].hDevice, RidiDeviceName, IntPtr.Zero, ref length);
                if (length == 0) continue;
                var name = Marshal.AllocHGlobal((int)length * 2 + 2);
                try
                {
                    if (GetRawInputDeviceInfo(list[i].hDevice, RidiDeviceName, name, ref length) == length &&
                        DualSense.IsDualSensePath(Marshal.PtrToStringUni(name) ?? "")) pads++;
                }
                finally { Marshal.FreeHGlobal(name); }
            }
            return pads;
        }

        /// <summary>One pad: its HID description (preparsed data) and where its axes and hat switch are.</summary>
        private sealed class Device
        {
            private readonly IntPtr _preparsed;
            // Every value control the pad declares, by (usage page, usage): the link collection it sits in and its
            // logical range. (A DualSense puts nothing in link collections, unlike the Xbox pads BackgroundGamepad
            // reads, but the ranges still come from here.)
            private readonly Dictionary<(ushort Page, ushort Usage), (ushort Link, int Min, int Max)> _values = new();
            private readonly ushort[] _usages = new ushort[32];
            private byte[] _report = Array.Empty<byte>();
            private bool _wasMoved, _decodeLogged;
            private int _moveLogged;

            private Device(IntPtr preparsed) => _preparsed = preparsed;

            public void Release() => Marshal.FreeHGlobal(_preparsed);

            public static Device? Open(IntPtr handle)
            {
                uint length = 0;
                GetRawInputDeviceInfo(handle, RidiDeviceName, IntPtr.Zero, ref length);
                var name = Marshal.AllocHGlobal((int)length * 2 + 2);
                string path;
                try
                {
                    GetRawInputDeviceInfo(handle, RidiDeviceName, name, ref length);
                    path = Marshal.PtrToStringUni(name) ?? "";
                }
                finally { Marshal.FreeHGlobal(name); }
                // A USB path names the pad; a Bluetooth one may not, so its attributes are read instead.
                if (!DualSense.IsDualSensePath(path) && !AttributesAreDualSense(path)) return null;

                uint size = 0;
                GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref size);
                if (size == 0) return null;
                var preparsed = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RidiPreparsedData, preparsed, ref size) != size) { Marshal.FreeHGlobal(preparsed); return null; }

                var device = new Device(preparsed);
                ReadValueCaps(device);
                DebugLogger.Log($"[Pad] dualsense: {path}");
                return device;
            }

            /// <summary>
            /// The pad's USB vendor and product IDs, read through the HID driver: a Bluetooth device path may name
            /// neither, the attributes always say. False when the pad can't be opened (something else holds it).
            /// </summary>
            private static bool AttributesAreDualSense(string path)
            {
                // No access wanted: HidD_GetAttributes only reads the device's own description, and a pad another
                // app holds (Steam Input &c.) is still readable this way when it shares.
                IntPtr file = CreateFile(path, 0, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (file == INVALID_HANDLE_VALUE) return false;
                try
                {
                    var attributes = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    return HidD_GetAttributes(file, ref attributes) && DualSense.IsDualSense(attributes.VendorId, attributes.ProductId);
                }
                finally { CloseHandle(file); }
            }

            private static void ReadValueCaps(Device device)
            {
                var caps = new byte[64];
                if (HidP_GetCaps(device._preparsed, caps) != HidpStatusSuccess) return;
                ushort valueCount = BitConverter.ToUInt16(caps, 48);
                var values = new byte[Math.Max(1, (int)valueCount) * 72];
                if (valueCount == 0 || HidP_GetValueCaps(0 /* input */, values, ref valueCount, device._preparsed) != HidpStatusSuccess) return;
                var layout = new List<string>();
                for (int i = 0; i < valueCount; i++)
                {
                    int at = i * 72;
                    ushort page = BitConverter.ToUInt16(values, at), link = BitConverter.ToUInt16(values, at + 6);
                    bool isRange = values[at + 12] != 0;
                    ushort first = BitConverter.ToUInt16(values, at + 56), last = isRange ? BitConverter.ToUInt16(values, at + 58) : first;
                    int min = BitConverter.ToInt32(values, at + 40), max = BitConverter.ToInt32(values, at + 44);
                    int bits = BitConverter.ToUInt16(values, at + 18);
                    if (max < min && bits is > 0 and < 32) max = (int)((1u << bits) - 1); // unsigned ranges declared as signed
                    for (ushort u = first; u <= last && u >= first; u++)
                    {
                        device._values.TryAdd((page, u), (link, min, max));
                        layout.Add($"{page:X2}:{u:X2}@{link} {min}..{max}");
                    }
                }
                DebugLogger.Log($"[Pad] dualsense values: {string.Join(", ", layout)}");
            }

            public (PadReading Reading, bool Guide, bool Chord) Decode(byte[] report)
            {
                _report = report;
                GamepadButtons buttons = 0;
                bool guide = false;
                uint count = (uint)_usages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _usages, ref count, _preparsed, report, (uint)report.Length) == HidpStatusSuccess)
                {
                    for (int i = 0; i < count; i++)
                    {
                        buttons |= PadButtonNumbers.PlayStation(_usages[i]);
                        guide |= _usages[i] == PadButtonNumbers.PlayStationGuide;
                    }
                }
                else if (!_decodeLogged)
                {
                    _decodeLogged = true;
                    DebugLogger.Log($"[Pad] dualsense: a report wouldn't decode (report id {report[0]:X2})");
                }
                bool chord = (buttons & Chord) == Chord;

                // D-pad: a hat switch, as every HID pad's is (0 = up, clockwise in eighths; centered is outside the
                // range — a DualSense's neutral is 8).
                if (Value(0x39) is (int hat, var (min, max)) && HatSwitch.Direction(hat, min, max) is int direction)
                {
                    if (HatSwitch.Covers(direction, HatSwitch.Up)) buttons |= GamepadButtons.DPadUp;
                    if (HatSwitch.Covers(direction, HatSwitch.Right)) buttons |= GamepadButtons.DPadRight;
                    if (HatSwitch.Covers(direction, HatSwitch.Down)) buttons |= GamepadButtons.DPadDown;
                    if (HatSwitch.Covers(direction, HatSwitch.Left)) buttons |= GamepadButtons.DPadLeft;
                }

                // Sticks and triggers, named unusually on a DualSense: the right stick is Z / Rz and the triggers
                // Rx / Ry (0 = released, 255 = pulled). HID's Y grows downward; XInput's grows upward.
                double x = Axis(0x30), y = -Axis(0x31);
                double rx = Axis(0x32), ry = -Axis(0x35);
                double lt = Trigger(0x33), rt = Trigger(0x34);

                bool moved = buttons != 0 || Math.Abs(x) > 0.55 || Math.Abs(y) > 0.55 || lt > 0.5 || rt > 0.5;
                if (moved != _wasMoved && moved && _moveLogged < 16)
                {
                    _moveLogged++;
                    int shown = (int)Math.Min(count, (uint)_usages.Length);
                    DebugLogger.Log($"[Pad] dualsense input: usages [{string.Join(",", _usages[..shown])}] hat {Value(0x39)?.Value} stick {x:0.00},{y:0.00} right stick {rx:0.00},{ry:0.00} triggers {lt:0.00},{rt:0.00} -> {buttons}");
                }
                _wasMoved = moved;
                return (new PadReading(buttons, x, y, lt, rt, rx, ry), guide, chord);
            }

            private (int Value, (int Min, int Max) Range)? Value(ushort usage, ushort page = 0x01)
            {
                if (!_values.TryGetValue((page, usage), out var control)) return null;
                return HidP_GetUsageValue(0, page, control.Link, usage, out uint value, _preparsed, _report, (uint)_report.Length) == HidpStatusSuccess
                    ? ((int)value, (control.Min, control.Max)) : null;
            }

            private double Axis(ushort usage) => Value(usage) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) * 2.0 / (max - min) - 1, -1, 1) : 0;
            private double Trigger(ushort usage) => Value(usage) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) / (double)(max - min), 0, 1) : 0;
        }

        private const uint RidevInputSink = 0x00000100, RidevDevNotify = 0x00002000;
        private const uint RidInput = 0x10000003, RidiDeviceName = 0x20000007, RidiPreparsedData = 0x20000005;
        private const uint FileShareRead = 0x00000001, FileShareWrite = 0x00000002, OpenExisting = 3;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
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
        private struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorId, ProductId, VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }

        [DllImport("user32.dll")] private static extern uint GetRawInputDeviceList(RAWINPUTDEVICELIST[]? devices, ref uint count, int size);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
        [DllImport("user32.dll")] private static extern uint GetRawInputData(IntPtr handle, uint command, [Out] byte[]? data, ref uint size, uint headerSize);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        private const uint CreateWaitableTimerHighResolution = 0x00000002, TimerAllAccess = 0x001F0003;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr argument, bool resume);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("hid.dll")] private static extern bool HidD_GetAttributes(IntPtr handle, ref HIDD_ATTRIBUTES attributes);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort link, ushort[] usages, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);
    }
}