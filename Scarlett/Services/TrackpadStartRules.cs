using System;

namespace Scarlett.Services
{
    /// <summary>One finger in a report of the trackpad, in millimetres on the pad.</summary>
    /// <param name="Meant">The pad takes it for a finger, not a palm (HID confidence).</param>
    /// <param name="Placed">The place lies on the pad: the Go 2's sends an impossible one at some lifts.</param>
    internal readonly record struct PadFinger(int Id, bool Meant, bool Placed, double X, double Y);

    /// <summary>
    /// Quicker trackpad: the start of a stroke that Windows leaves out. Windows holds back the first part of every touch on
    /// a precision touchpad (about 50 ms by the pad's own clock, about 105 ms on a Legion Go 2) and never makes up for it,
    /// so a flick shorter than that moves nothing. While one finger is on the pad and Windows hasn't moved the pointer for
    /// this touch yet, this says how far to move it; from Windows' first movement on it is silent for the rest of the touch.
    /// - It stays one report behind, so nothing Windows is just about to move with is sent as well.
    /// - Nothing before the finger has gone <see cref="StartMm"/>: Windows still takes 2.5 mm for a tap, 2.75 mm no more.
    /// - Nothing once a second finger is down, for a touch the pad calls a palm, with a mouse button down, or right after a
    ///   tap (a tap and a drag, a double tap): such a touch stays Windows' until the pad is empty.
    /// - The Go 2 breaks some flicks into pieces, and Windows starts its wait again at each: a finger landing within
    ///   <see cref="JoinMs"/> of the last one's lift goes on where that left off.
    /// No Windows calls; times are milliseconds on one clock. One thread.
    /// </summary>
    internal sealed class TrackpadStartRules
    {
        internal const double StartMm = 3;
        /// <summary>Windows' own movement for a finger's way, measured (its raw steps, before any pointer speed).</summary>
        internal const double StepsPerMm = 13.33;
        /// <summary>Further than a finger goes between two reports (4 ms apart, or as much more as they are apart): a wrong place, not a movement.</summary>
        internal const double JumpMm = 6, JumpMmPerMs = 1.5;
        internal const double JoinMs = 20;
        /// <summary>Windows' last movement for a piece can come just after the next piece landed.</summary>
        internal const double LateMs = 12;
        /// <summary>A finger that stayed longer than this rested; it didn't tap.</summary>
        internal const double TapMs = 350;
        internal const double AfterTapMs = 500;

        private enum Touch { None, Counting, Windows, Left }

        private Touch _touch;
        private int _id;
        private bool _placed, _passed, _joined;
        private double _x, _y;                // where the finger was last
        private double _wayX, _wayY;          // from the landing, up to the report before
        private double _lateX, _lateY;        // the newest report's part, held back until the next
        private double _owedX, _owedY;        // not sent yet
        private double _landedAt, _seenAt, _liftedAt = double.NegativeInfinity, _tapAt = double.NegativeInfinity;
        private bool _joinable, _windowsBefore;

        /// <summary>How many steps to send for one of Windows' own, so that the pointer goes as far (<see cref="TrackpadStartSpeed"/>).</summary>
        internal double Speed { get; set; } = 1;

        /// <summary>Movement may be sent for the next report: the caller looks at the mouse buttons only then.</summary>
        internal bool AsksForButtons => _touch is Touch.None or Touch.Counting;

        /// <summary>
        /// A report: the fingers on the pad now. How many steps to move the pointer, already without the parts Windows
        /// makes. <paramref name="held"/>: a mouse button is down.
        /// </summary>
        internal (int X, int Y) Report(ReadOnlySpan<PadFinger> fingers, double now, bool held)
        {
            if (fingers.Length == 0) return Lift(now);
            var sent = (0, 0);
            var finger = fingers[0];
            // Another finger alone: the pad broke the stroke into pieces without an empty report between. (What is left of
            // two fingers isn't one: that touch stays Windows'.)
            if (_touch is Touch.Counting or Touch.Windows && fingers.Length == 1 && finger.Id != _id) sent = Lift(now);
            if (_touch == Touch.None) Land(finger, now);
            if (fingers.Length > 1 || !finger.Meant || held) _touch = Touch.Left;
            if (_touch is Touch.Left or Touch.Windows || !finger.Placed) return sent;

            if (_placed)
            {
                double dx = finger.X - _x, dy = finger.Y - _y;
                Ready();
                if (Math.Sqrt(dx * dx + dy * dy) <= Math.Max(JumpMm, JumpMmPerMs * (now - _seenAt))) (_lateX, _lateY) = (dx, dy);
            }
            (_x, _y, _placed, _seenAt) = (finger.X, finger.Y, true, now);
            var more = Take();
            return (sent.Item1 + more.X, sent.Item2 + more.Y);
        }

        /// <summary>Windows moved the pointer itself (its movement for a trackpad: no device, not sent by Scarlett).</summary>
        internal void WindowsMoved(double now)
        {
            if (_touch != Touch.Counting) return;
            if (_joined && _windowsBefore && now - _landedAt < LateMs) return;
            _touch = Touch.Windows;
        }

        /// <summary>Forget the touch under way. A finger already down when listening starts again counts as just landed.</summary>
        internal void Reset()
        {
            _touch = Touch.None;
            _liftedAt = _tapAt = double.NegativeInfinity;
            _joinable = false;
        }

        private void Land(PadFinger finger, double now)
        {
            bool soon = now - _liftedAt <= JoinMs;
            _joined = soon && _joinable;
            _id = finger.Id;
            _landedAt = now;
            _placed = false;
            _lateX = _lateY = 0;
            if (!_joined)
            {
                _passed = false;
                _wayX = _wayY = _owedX = _owedY = 0;
                _windowsBefore = false;
            }
            // A piece of a touch that was left to Windows is left to it too.
            _touch = !_joined && (soon || now - _tapAt <= AfterTapMs) ? Touch.Left : Touch.Counting;
        }

        private (int X, int Y) Lift(double now)
        {
            if (_touch == Touch.None) return default;
            var ended = _touch;
            (int X, int Y) sent = default;
            if (ended == Touch.Counting)
            {
                Ready();
                sent = Take();
            }
            _touch = Touch.None;
            _liftedAt = now;
            _joinable = ended != Touch.Left;
            _windowsBefore = ended == Touch.Windows;
            if (ended == Touch.Windows)
            {
                // Windows moved with all of it: the next piece owes nothing, and needn't go 3 mm first.
                _passed = true;
                _owedX = _owedY = 0;
            }
            // A tap, or one half of a broken flick; the next landing within JoinMs tells.
            _tapAt = ended == Touch.Counting && !_passed && now - _landedAt <= TapMs ? now : double.NegativeInfinity;
            return sent;
        }

        /// <summary>The report before is old enough: Windows would have moved with it by now.</summary>
        private void Ready()
        {
            _wayX += _lateX;
            _wayY += _lateY;
            _owedX += _lateX;
            _owedY += _lateY;
            _lateX = _lateY = 0;
            if (!_passed && Math.Sqrt(_wayX * _wayX + _wayY * _wayY) >= StartMm - 1e-9) _passed = true;
        }

        private (int X, int Y) Take()
        {
            if (!_passed) return default;
            double steps = StepsPerMm * Speed;
            int x = (int)(_owedX * steps), y = (int)(_owedY * steps);
            _owedX -= x / steps;
            _owedY -= y / steps;
            return (x, y);
        }
    }
}
