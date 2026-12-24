using System;
using System.Collections.Generic;
using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>A controller's state: X / Y are the left stick, RightX / RightY the right one (up positive, as XInput).</summary>
    internal readonly record struct PadReading(GamepadButtons Buttons, double X, double Y, double LeftTrigger, double RightTrigger,
        double RightX = 0, double RightY = 0)
    {
        /// <summary>The controller is in use: a button, a trigger or a stick past a small dead zone.</summary>
        public bool InUse =>
            Buttons != 0 || LeftTrigger > 0.3 || RightTrigger > 0.3
            || Math.Abs(X) > 0.12 || Math.Abs(Y) > 0.12 || Math.Abs(RightX) > 0.12 || Math.Abs(RightY) > 0.12;
    }

    /// <summary>
    /// The latest reading of every controller BackgroundGamepad hears, and the View + Menu chord. Every report counts here,
    /// one that repeats the last too: a held button stays input. Free of Windows calls, so the tests can check it. Used
    /// under its owner's lock.
    /// </summary>
    internal sealed class PadReadings
    {
        private const GamepadButtons MenuChord = GamepadButtons.Menu | GamepadButtons.View;

        private readonly Dictionary<IntPtr, PadReading> _readings = new();
        private bool _chordSeen;

        /// <summary>A report's reading. True when the controller is in use, or this is the first report after it was.</summary>
        public bool Store(IntPtr device, PadReading reading)
        {
            bool wake = reading.InUse || (_readings.TryGetValue(device, out var before) && (before.InUse || before.Buttons != reading.Buttons));
            _readings[device] = reading;
            if ((reading.Buttons & MenuChord) == MenuChord) _chordSeen = true;
            return wake;
        }

        /// <summary>
        /// View and Menu are down together, or were since the last call: a quick press can start and end between two
        /// polls, so every report that shows it is remembered until asked for.
        /// </summary>
        public bool TakeMenuChord()
        {
            bool seen = _chordSeen;
            _chordSeen = false;
            foreach (var reading in _readings.Values)
                if ((reading.Buttons & MenuChord) == MenuChord) return true;
            return seen;
        }

        /// <summary>Every controller's latest state.</summary>
        public IReadOnlyCollection<PadReading> Values => _readings.Values;

        /// <summary>What a controller last showed. False before its first report.</summary>
        public bool Last(IntPtr device, out PadReading reading) => _readings.TryGetValue(device, out reading);

        /// <summary>A controller is gone: nothing it last showed stays down.</summary>
        public void Forget(IntPtr device) => _readings.Remove(device);

        /// <summary>Nobody listens any more.</summary>
        public void Clear()
        {
            _readings.Clear();
            _chordSeen = false;
        }

        /// <summary>Every controller's latest state, combined.</summary>
        public PadReading Combined
        {
            get
            {
                GamepadButtons buttons = 0;
                double x = 0, y = 0, lt = 0, rt = 0, rx = 0, ry = 0;
                foreach (var r in _readings.Values)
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

    /// <summary>
    /// Reads one controller's reports, decoding only those that differ from the last. A controller lying still sends the
    /// same report over and over (a Legion Go 2's, 484 a second), and the same bytes read the same. One thread.
    /// </summary>
    internal sealed class RepeatDecoder
    {
        private readonly Func<byte[], bool, PadReading> _decode;
        private PadReading? _reading;
        private bool _full;

        /// <param name="decode">What a report reads; the flag asks for the sticks, triggers and D-pad too.</param>
        public RepeatDecoder(Func<byte[], bool, PadReading> decode) => _decode = decode;

        /// <summary>The last report, in an array of its own length (the HID parser wants one). Overwritten by the next that differs.</summary>
        public byte[] Report { get; private set; } = Array.Empty<byte>();

        public PadReading Read(ReadOnlySpan<byte> report, bool full)
        {
            if (_reading is { } known && full == _full && report.SequenceEqual(Report)) return known;
            _reading = null; // nothing is kept if decoding fails
            if (Report.Length != report.Length) Report = new byte[report.Length];
            report.CopyTo(Report);
            var reading = _decode(Report, full);
            _reading = reading;
            _full = full;
            return reading;
        }
    }
}
