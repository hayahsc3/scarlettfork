using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// Reads Xbox-compatible controllers while another window (the game) is in front. XInput and Windows.Gaming.Input
    /// only deliver input to the foreground app, and the in-game menu deliberately leaves the game in front. Raw Input
    /// with RIDEV_INPUTSINK does reach background windows (the same way <see cref="AllyButtons"/> hears the Command
    /// Center button), so the controller's HID reports are decoded here with the HID parser — but this has no window
    /// of its own: Raw Input hands each device class to a single window per process, the last one to register it, so
    /// <see cref="DualSenseInput"/>'s always-on listener is the process's one registration of the gamepad and joystick
    /// classes and hands every report (and every unplug) here through <see cref="Offer"/> and <see cref="Forget"/>.
    /// A second window registering the same classes would steal the first one's reports for the life of the process,
    /// and unregistering would take them away for good — that is how a PlayStation pad used to go deaf the first time
    /// the app lost focus and desktop controls came on.
    /// Only XInput-compatible HID controllers ("IG_" in the device path) are decoded: their button order is the
    /// standard Xbox one (A, B, X, Y, LB, RB, View, Menu, LS, RS). Other pads (a DualSense) number their buttons
    /// differently; DualSenseInput decodes those.
    /// The right stick is decoded too (Rx / Ry, as XInput-compatible HID pads declare it; 0 on a pad without them), for
    /// desktop controls, which also wait on <see cref="WaitForReport"/> so their thread sleeps while nothing is touched.
    /// </summary>
    internal static class BackgroundGamepad
    {
        private static readonly object Lock = new();
        private static readonly PadReadings Readings = new();
        private static readonly Dictionary<IntPtr, Device?> Devices = new();
        private static volatile bool _active;
        private static volatile bool _menuInput;
        private static bool _shortcutInput;
        // Gyro aiming's hold button: needs the triggers too, as the menu does.
        private static volatile bool _gyroInput;
        // Desktop controls: everything, both sticks included, while an app that isn't a game is in front.
        private static volatile bool _desktopInput;
        // Button keys and secondary functions (GameControllerMapping): the buttons, while any is set up.
        private static volatile bool _mappingInput;
        // Sleep when idle: whether the controller is in use while another window is in front (UserActivity).
        private static volatile bool _idleInput;
        // Scarlett's own screens, in front: read next to Windows.Gaming.Input, to notice (and get past) the times it
        // lists the controller and reads nothing from it (ControllerInput).
        private static volatile bool _frontInput;
        /// <summary>The right stick this far out of its middle is in use: past any stick's drift.</summary>
        private const double RightStickUsed = 0.2;
        // When the right stick and A, B, X, Y were last seen in use (or being let go), Stopwatch milliseconds. Under Lock.
        private static double _stickAt = double.NegativeInfinity, _faceAt = double.NegativeInfinity;
        private static int _stickUses; // how often the right stick left its middle. Under Lock.

        /// <summary>Set when a report shows the controller in use (or just let go): desktop controls' thread waits on it.</summary>
        private static readonly AutoResetEvent Arrived = new(false);
        private static int _logged;

        // Developer: with the raw button log on, every report is looked at for what Scarlett doesn't read from it
        // (Device.Probe), whether or not anything else needs the controller in the background.
        private static volatile bool _probeInput;

        // The Xbox Allys' Xbox button: button 11 of the controller's raw reports, the one place an app can read it
        // (Windows keeps it from XInput and GameInput). Watched while the button is free (a driver keeps it from Windows'
        // shell: MainWindow.UpdateXboxButton).
        private const ushort XboxButtonUsage = 11;
        private static volatile bool _xboxInput;
        private static int _xboxDown, _xboxPressed;

        internal static void SetXboxButtonWatch(bool on)
        {
            _xboxInput = on;
            if (!on)
            {
                Volatile.Write(ref _xboxDown, 0);
                Interlocked.Exchange(ref _xboxPressed, 0);
            }
            UpdateActive();
        }

        /// <summary>
        /// The Xbox button is down, or was pressed and let go since this was last read: a tap shorter than the time
        /// between two reads still counts as one press.
        /// </summary>
        internal static bool ReadXboxButton() => Interlocked.Exchange(ref _xboxPressed, 0) != 0 | Volatile.Read(ref _xboxDown) != 0;

        internal static void SetRawProbe(bool on)
        {
            _probeInput = on;
            UpdateActive();
        }

        internal static void SetActive(bool active)
        {
            _menuInput = active;
            UpdateActive();
        }

        /// <summary>
        /// Scarlett's own screens read the controller while Scarlett is in front (<see cref="ControllerInput"/>): its raw
        /// reports are decoded then too, sticks and triggers included.
        /// </summary>
        internal static void SetFrontWatch(bool active)
        {
            if (_frontInput == active) return;
            _frontInput = active;
            UpdateActive();
        }

        internal static void SetShortcutActive(bool active)
        {
            _shortcutInput = active;
            UpdateActive();
        }

        /// <summary>Gyro aiming watches its hold button (a trigger or bumper) while the game is in front.</summary>
        internal static void SetGyroActive(bool active)
        {
            _gyroInput = active;
            UpdateActive();
        }

        /// <summary>Desktop controls read the whole controller while they are on.</summary>
        internal static void SetDesktopActive(bool active)
        {
            _desktopInput = active;
            UpdateActive();
        }

        /// <summary>Button keys and secondary functions read the buttons while any is set up (GameControllerMapping).</summary>
        internal static void SetMappingActive(bool active)
        {
            _mappingInput = active;
            UpdateActive();
        }

        /// <summary>
        /// Sleep when idle watches the controller while another window (a game) is in front: any use of it counts as
        /// input (UserActivity). XInput and Windows.Gaming.Input don't reach Scarlett then.
        /// </summary>
        internal static void SetIdleWatch(bool active)
        {
            if (_idleInput == active) return;
            DebugLogger.Log($"[Pad] background controller for idle sleep {(active ? "on" : "off")}");
            _idleInput = active;
            UpdateActive();
        }

        /// <summary>
        /// Wait until a report shows the controller in use, or was the first one at rest after it was (sticks past a small
        /// dead zone, a button or a trigger), or until the timeout. Reports of a controller lying still, which some pads
        /// send continuously, don't wake the caller. True when a report arrived.
        /// </summary>
        internal static bool WaitForReport(int milliseconds)
        {
            try { return Arrived.WaitOne(milliseconds); }
            catch (ObjectDisposedException) { return false; }
        }

        /// <summary>Wake a thread waiting in <see cref="WaitForReport"/> (it is stopping).</summary>
        internal static void WakeWaiter() => Arrived.Set();

        private static void UpdateActive()
        {
            bool active = _menuInput || _shortcutInput || _gyroInput || _desktopInput || _mappingInput || _idleInput || _frontInput || _probeInput || _xboxInput;
            if (_active == active) return;
            _active = active;
            if (!active)
                lock (Lock) Readings.Clear();
            // Nothing to start or stop: DualSenseInput's listener hears the pads whatever this says — the flags
            // below only decide whether Offer decodes a report it is handed. Having a window of its own here would
            // steal the gamepad classes' one registration per process away from DualSenseInput (and RIDEV_REMOVE
            // below would take them away for good), leaving a PlayStation pad deaf for the life of the process.
        }

        /// <summary>View and Menu are down together, or were since the last call (<see cref="PadReadings.TakeMenuChord"/>).</summary>
        internal static bool TakeMenuChord()
        {
            lock (Lock) return Readings.TakeMenuChord();
        }

        /// <summary>Every listened-to controller's latest state, combined.</summary>
        public static PadReading Current
        {
            get { lock (Lock) return Readings.Combined; }
        }

        /// <summary>
        /// What the right hand does on the controllers now, and when it last did: what a touch on a trackpad under the right
        /// stick is judged by (PalmRules). Only as true as what is listened to: Scarlett in front, or desktop controls on.
        /// </summary>
        internal static RightHand RightHand
        {
            get
            {
                bool stick = false, face = false;
                lock (Lock)
                {
                    foreach (var reading in Readings.Values)
                    {
                        stick |= UsesRightStick(reading);
                        face |= UsesFace(reading);
                    }
                    return new RightHand(stick, face, _stickAt, _faceAt, _stickUses);
                }
            }
        }

        private static bool UsesRightStick(PadReading r) => Math.Abs(r.RightX) > RightStickUsed || Math.Abs(r.RightY) > RightStickUsed;

        private static bool UsesFace(PadReading r) => (r.Buttons & (GamepadButtons.A | GamepadButtons.B | GamepadButtons.X | GamepadButtons.Y)) != 0;

        /// <summary>
        /// One message of raw reports, handed over by DualSenseInput's listener — the process's one window for the gamepad and
        /// joystick classes, since Raw Input delivers a class to no more than one window per process. Decoded into
        /// <see cref="Readings"/> while any feature has this listening, and dropped otherwise, as before.
        /// </summary>
        /// <returns>Whether the report shows the controller in use; No while nobody listens.</returns>
        internal static PadUse Offer(RawReports reports)
        {
            if (!_active) return PadUse.No;
            try { return Read(reports); }
            catch (Exception ex) { if (_logged++ < 3) DebugLogger.Log($"[Pad] report failed: {ex.Message}"); return PadUse.Maybe; }
        }

        /// <summary>
        /// A controller was unplugged or glitched off its port: its last reading goes with it, the same way
        /// DualSenseInput drops its own — a reading left behind with a button down never sees the release report
        /// and keeps that button down for good.
        /// </summary>
        internal static void Forget(IntPtr handle)
        {
            lock (Lock)
            {
                Readings.Forget(handle);
                if (Devices.Remove(handle, out var device)) device?.Release();
            }
        }

        private static PadUse Read(RawReports reports)
        {
            if (DeviceFor(reports.Device) is not { } device) return PadUse.No;
            // Every report of the batch: a tap can begin and end inside one.
            if (_probeInput)
                for (int i = 0; i < reports.Count; i++) device.Probe(reports[i].ToArray());
            if (_xboxInput && device.HasXboxButton)
            {
                // The last one is read below.
                for (int i = 0; i < reports.Count - 1; i++)
                    if (device.Pressed(reports[i].ToArray(), XboxButtonUsage)) Interlocked.Exchange(ref _xboxPressed, 1);
            }
            // The latest report is the last one in the batch.
            bool full = _menuInput || _gyroInput || _desktopInput || _idleInput || _frontInput;
            var reading = device.Reports.Read(reports.Latest, full);
            if (_xboxInput && device.HasXboxButton)
            {
                bool xbox = device.Pressed(device.Reports.Report, XboxButtonUsage);
                if (xbox) Interlocked.Exchange(ref _xboxPressed, 1);
                Volatile.Write(ref _xboxDown, xbox ? 1 : 0);
            }
            bool wake;
            lock (Lock)
            {
                if (!_active) return PadUse.No;
                bool known = Readings.Last(reports.Device, out var before);
                wake = Readings.Store(reports.Device, reading);
                if (UsesRightStick(reading) && !(known && UsesRightStick(before))) _stickUses++;
                // The report that lets go counts too: from there on the hand is free.
                double now = Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
                if (UsesRightStick(reading) || (known && UsesRightStick(before))) _stickAt = now;
                if (UsesFace(reading) || (known && UsesFace(before))) _faceAt = now;
            }
            if (wake && _desktopInput) Arrived.Set();
            if (reading.InUse) UserActivity.Note();
            if (reading.InUse || Volatile.Read(ref _xboxDown) != 0) return PadUse.Yes;
            return full ? PadUse.No : PadUse.Maybe; // not every watch reads the sticks, triggers and D-pad
        }

        private static Device? DeviceFor(IntPtr handle)
        {
            lock (Lock)
                if (Devices.TryGetValue(handle, out var known)) return known;
            var device = Device.Open(handle);
            lock (Lock) Devices[handle] = device;
            return device;
        }

        /// <summary>One controller: its HID description (preparsed data) and where its axes and hat switch are.</summary>
        private sealed class Device
        {
            private readonly IntPtr _preparsed;
            // Every value control the controller declares, by (usage page, usage): the link collection it sits in
            // (Xbox pads put each stick in its own) and its logical range.
            private readonly Dictionary<(ushort Page, ushort Usage), (ushort Link, int Min, int Max)> _values = new();
            private readonly ushort[] _usages = new ushort[32];

            private Device(IntPtr preparsed)
            {
                _preparsed = preparsed;
                Reports = new RepeatDecoder(Decode);
            }

            /// <summary>Reads this controller's reports, a repeated one without decoding it again.</summary>
            public RepeatDecoder Reports { get; }

            /// <summary>An ASUS controller: where button 11 is known to be the Xbox button.</summary>
            public bool HasXboxButton { get; private set; }

            /// <summary>Whether a report has one button down, by its number.</summary>
            public bool Pressed(byte[] report, ushort button)
            {
                uint count = (uint)_probeUsages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _probeUsages, ref count, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) return false;
                for (int i = 0; i < count; i++) if (_probeUsages[i] == button) return true;
                return false;
            }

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
                if (!path.Contains("IG_", StringComparison.OrdinalIgnoreCase)) return null; // not an Xbox-compatible pad

                uint size = 0;
                GetRawInputDeviceInfo(handle, RidiPreparsedData, IntPtr.Zero, ref size);
                if (size == 0) return null;
                var preparsed = Marshal.AllocHGlobal((int)size);
                if (GetRawInputDeviceInfo(handle, RidiPreparsedData, preparsed, ref size) != size) { Marshal.FreeHGlobal(preparsed); return null; }

                var device = new Device(preparsed) { HasXboxButton = path.Contains("VID_0B05", StringComparison.OrdinalIgnoreCase) };
                var caps = new byte[64];
                if (HidP_GetCaps(preparsed, caps) == HidpStatusSuccess)
                {
                    ushort valueCount = BitConverter.ToUInt16(caps, 48);
                    var values = new byte[Math.Max(1, (int)valueCount) * 72];
                    if (valueCount > 0 && HidP_GetValueCaps(0 /* input */, values, ref valueCount, preparsed) == HidpStatusSuccess)
                    {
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
                        DebugLogger.Log($"[Pad] controller values: {string.Join(", ", layout)}");
                    }
                }
                DebugLogger.Log($"[Pad] background controller: {path}");
                return device;
            }

            private int _logged;
            private bool _wasMoved;

            private PadReading Decode(byte[] report, bool full)
            {
                GamepadButtons buttons = 0;
                uint count = (uint)_usages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _usages, ref count, _preparsed, report, (uint)report.Length) == HidpStatusSuccess)
                {
                    for (int i = 0; i < count; i++) buttons |= PadButtonNumbers.Xbox(_usages[i]);
                }

                if (!full) return new PadReading(buttons, 0, 0, 0, 0);

                // D-pad: a hat switch, 0 = up, going clockwise in eighths; anything outside the range = centered.
                if (Value(0x39) is (int hat, var (min, max)) && HatSwitch.Direction(hat, min, max) is int direction)
                {
                    if (HatSwitch.Covers(direction, HatSwitch.Up)) buttons |= GamepadButtons.DPadUp;
                    if (HatSwitch.Covers(direction, HatSwitch.Right)) buttons |= GamepadButtons.DPadRight;
                    if (HatSwitch.Covers(direction, HatSwitch.Down)) buttons |= GamepadButtons.DPadDown;
                    if (HatSwitch.Covers(direction, HatSwitch.Left)) buttons |= GamepadButtons.DPadLeft;
                }

                double x = Axis(0x30), y = -Axis(0x31); // left stick; HID Y grows downward, XInput's grows upward
                // Right stick: Rx / Ry on XInput-compatible HID pads (read as 0 where the pad doesn't declare them).
                double rx = Axis(0x33), ry = -Axis(0x34);
                var (lt, rt) = Triggers();
                bool moved = buttons != 0 || Math.Abs(x) > 0.55 || Math.Abs(y) > 0.55 || lt > 0.5 || rt > 0.5;
                if (moved != _wasMoved && moved && _logged < 16)
                {
                    _logged++;
                    DebugLogger.Log($"[Pad] background input: usages [{string.Join(",", _usages[..(int)count])}] hat {Value(0x39)?.Value} stick {x:0.00},{y:0.00} right stick {rx:0.00},{ry:0.00} triggers {lt:0.00},{rt:0.00} -> {buttons}");
                }
                _wasMoved = moved;
                return new PadReading(buttons, x, y, lt, rt, rx, ry);
            }

            // ── Raw probe (developer) ───────────────────────────────────
            // What a report carries that Scarlett doesn't read: buttons past the ten it maps, and bytes no declared
            // control covers (some pads put a button there that their description leaves out). Each byte's part is
            // found by turning it over in a copy of a report and seeing which declared control reads differently.
            private byte[]? _probeKinds;       // per byte: 0 read by nothing declared, 1 a stick or trigger, 2 buttons or the d-pad, 3 the report's number
            private byte[]? _probeLast;
            private string _probeHigh = "";
            private int _probeLines;
            private readonly ushort[] _probeUsages = new ushort[32];

            public void Probe(byte[] report)
            {
                if (_probeLines >= 400) return;
                if (_probeKinds == null || _probeKinds.Length != report.Length)
                {
                    _probeKinds = Classify(report);
                    _probeLast = null;
                    string Where(byte kind) { var at = new List<int>(); for (int i = 0; i < _probeKinds.Length; i++) if (_probeKinds[i] == kind) at.Add(i); return at.Count == 0 ? "none" : string.Join(",", at); }
                    _probeLines++;
                    DebugLogger.Log($"[Pad] raw probe on: reports of {report.Length} bytes; report number at {Where(3)}; sticks and triggers at {Where(1)}; buttons and d-pad at {Where(2)}; read by nothing at {Where(0)}");
                }
                if (_probeKinds[0] == 3 && _probeLast != null && report[0] != _probeLast[0])
                {
                    // Another report of the same device: nothing declared is read from it here.
                    _probeLines++;
                    DebugLogger.Log($"[Pad] raw probe: a report with another number: {BitConverter.ToString(report)}");
                    return;
                }
                string high = HighButtons(report);
                bool changed = _probeLast == null || high != _probeHigh;
                for (int i = 0; i < report.Length && !changed; i++)
                    changed = _probeKinds[i] == 0 && _probeLast![i] != report[i];
                _probeLast = report;
                _probeHigh = high;
                if (!changed) return;
                _probeLines++;
                DebugLogger.Log($"[Pad] raw probe: {BitConverter.ToString(report)} | buttons past 10: {(high.Length == 0 ? "none" : high)}");
            }

            private string HighButtons(byte[] report)
            {
                uint count = (uint)_probeUsages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _probeUsages, ref count, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) return "";
                var high = new List<ushort>();
                for (int i = 0; i < count; i++) if (_probeUsages[i] > 10) high.Add(_probeUsages[i]);
                high.Sort();
                return string.Join(",", high);
            }

            // What every declared control reads from a report: sticks and triggers in one text, buttons and the d-pad in another.
            private (string Values, string Buttons)? ReadDeclared(byte[] report)
            {
                var values = new List<string>();
                string hat = "";
                foreach (var ((page, usage), control) in _values)
                {
                    if (HidP_GetUsageValue(0, page, control.Link, usage, out uint value, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) return null;
                    if (page == 0x01 && usage == 0x39) hat = value.ToString();
                    else values.Add($"{page:X}:{usage:X}={value}");
                }
                uint count = (uint)_probeUsages.Length;
                if (HidP_GetUsages(0, 0x09, 0, _probeUsages, ref count, _preparsed, report, (uint)report.Length) != HidpStatusSuccess) return null;
                var pressed = new List<ushort>(_probeUsages[..(int)count]);
                pressed.Sort();
                return (string.Join(";", values), hat + "|" + string.Join(",", pressed));
            }

            private byte[] Classify(byte[] sample)
            {
                var kinds = new byte[sample.Length];
                if (ReadDeclared(sample) is not { } rest) return kinds;
                for (int i = 0; i < sample.Length; i++)
                {
                    var turned = (byte[])sample.Clone();
                    turned[i] ^= 0xFF;
                    if (ReadDeclared(turned) is not { } read) kinds[i] = 3;
                    else if (read.Values != rest.Values) kinds[i] = 1;
                    else if (read.Buttons != rest.Buttons) kinds[i] = 2;
                }
                return kinds;
            }

            private (int Value, (int Min, int Max) Range)? Value(ushort usage, ushort page = 0x01)
            {
                if (!_values.TryGetValue((page, usage), out var control)) return null;
                return HidP_GetUsageValue(0, page, control.Link, usage, out uint value, _preparsed, Reports.Report, (uint)Reports.Report.Length) == HidpStatusSuccess
                    ? ((int)value, (control.Min, control.Max)) : null;
            }

            private bool Has(ushort usage, ushort page = 0x01) => _values.ContainsKey((page, usage));

            private double Axis(ushort usage) => Value(usage) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) * 2.0 / (max - min) - 1, -1, 1) : 0;
            private double Trigger(ushort usage, ushort page = 0x01) => Value(usage, page) is (int v, var (min, max)) && max > min ? Math.Clamp((v - min) / (double)(max - min), 0, 1) : 0;

            // Triggers. The Ally (like Xbox pads under DirectInput) shares one axis, Z, between them: it rests in the
            // middle, the left trigger pushes it up and the right one down. Some pads report them separately instead,
            // as Brake / Accelerator (simulation page) or Z / Rz.
            private (double Left, double Right) Triggers()
            {
                if (Has(0xC5, 0x02) || Has(0xC4, 0x02)) return (Trigger(0xC5, 0x02), Trigger(0xC4, 0x02));
                if (Has(0x35)) return (Trigger(0x32), Trigger(0x35));
                // Both pulled alike read as neither (SeparateTriggers has them apart where the device can tell).
                return SeparateTriggers.FromSharedAxis(Axis(0x32));
            }
        }

        private const uint RidiDeviceName = 0x20000007, RidiPreparsedData = 0x20000005;
        private const int HidpStatusSuccess = 0x00110000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, byte[] caps);
        [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, byte[] caps, ref ushort length, IntPtr preparsed);
        [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort link, ushort[] usages, ref uint length, IntPtr preparsed, byte[] report, uint reportLength);
        [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort link, ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);
    }
}
