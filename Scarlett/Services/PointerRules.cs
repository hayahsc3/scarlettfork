using System;

namespace Scarlett.Services
{
    /// <summary>
    /// When the mouse pointer is hidden over Scarlett's windows (PointerHider applies it): hidden once the last thing that
    /// happened was controller input or Scarlett's own gyro mouse movement, shown again once a real mouse moves or clicks.
    /// Gyro aiming sends mouse movement, which Windows can't tell from a mouse: any mouse movement up to
    /// <see cref="GyroQuietMs"/> after the last gyro movement is taken as gyro's (the last movements can land just as
    /// Scarlett's menu opens, and gyro can keep moving under Scarlett's loading screen over a game). A move counts only once
    /// the pointer has really travelled <see cref="MoveThreshold"/> pixels from where it was first seen after hiding:
    /// Windows sends a mouse move without movement whenever a window appears under the pointer, and mice jitter.
    /// While hidden, PointerHider parks the pointer on a corner pixel of Scarlett's screen (<see cref="ParkingSpot"/>); the
    /// mouse move that Scarlett's own parking produces reports the parked position and is never taken for a mouse, and the
    /// parked position is the starting point a real mouse has to travel from.
    /// A parked pointer can't show most movement, as the corner stops it: while Scarlett is in front the mouse's or trackpad's
    /// own movement counts instead (<see cref="MovedBy"/>, from RawMouse), added up in every direction, so a flick and a slow
    /// drag both show the pointer after <see cref="StepThreshold"/> steps. It then comes back where it was before it was
    /// hidden, moved on by what the finger did meanwhile (<see cref="ReturnSpot"/>).
    /// A press in the middle of a stroke doesn't take the pointer away: on a handheld the index finger presses LB or RB while
    /// the thumb is on the trackpad. The next press after the finger has been still for <see cref="StrokeMs"/> does.
    /// WinUI-free; times are milliseconds on one clock (Environment.TickCount64), positions screen pixels.
    /// </summary>
    internal sealed class PointerRules
    {
        internal const long GyroQuietMs = 400;
        internal const int MoveThreshold = 8;
        /// <summary>Steps of the device's own movement, in one direction on balance, that show the pointer: a jitter there and back stays under it.</summary>
        internal const int StepThreshold = 4;
        /// <summary>Movement this long after the last starts from nothing: single steps minutes apart are no finger.</summary>
        internal const long StepPauseMs = 500;
        /// <summary>A controller press this long after real movement of the mouse or trackpad still falls into the stroke.</summary>
        internal const long StrokeMs = 300;
        /// <summary>A pointer brought back stays this far from the screen's edges, where only its tip would show and a flick outwards does nothing.</summary>
        internal const int ReturnMargin = 100;
        /// <summary>A pointer this near the parking corner was left there by the parking, not by the player.</summary>
        internal const int CornerPixels = 64;

        private long _gyroAt = long.MinValue;
        private long _shownAt = long.MinValue;
        private bool _anchored;
        private int _anchorX, _anchorY;
        private bool _parked;
        private int _parkedX, _parkedY;
        private int _stepsX, _stepsY;
        private long _stepAt = long.MinValue;
        /// <summary>The last time the mouse or trackpad really moved with the pointer shown, or showed it.</summary>
        private long _strokeAt = long.MinValue;

        /// <summary>Where Scarlett parked the pointer, as far as the rules know (gyro and showing it forget the place).</summary>
        internal (int X, int Y)? ParkedAt => _parked ? (_parkedX, _parkedY) : null;

        /// <summary>Whether the pointer should be hidden over Scarlett's windows now. Shown at start.</summary>
        internal bool Hidden { get; private set; }

        /// <summary>
        /// A controller press or stick push reached Scarlett. True when this changed <see cref="Hidden"/>. In the middle of a
        /// stroke (<see cref="InStroke"/>) it changes nothing.
        /// </summary>
        internal bool Controller(long now) => !InStroke(now) && Hide();

        /// <summary>The pointer is shown, and a moment ago the mouse or trackpad moved or showed it.</summary>
        internal bool InStroke(long now) => !Hidden && _strokeAt != long.MinValue && now - _strokeAt < StrokeMs;

        /// <summary>Gyro aiming sent mouse movement at this time. True when this changed <see cref="Hidden"/>.</summary>
        internal bool Gyro(long at)
        {
            GyroSeen(at);
            return Hide();
        }

        /// <summary>The latest gyro movement's time, without hiding (read before judging a mouse event).</summary>
        internal void GyroSeen(long at)
        {
            if (at > _gyroAt) _gyroAt = at;
        }

        /// <summary>
        /// Scarlett came back to the front, given the latest gyro movement's time. When the last pointer movement since a
        /// mouse showed the pointer was gyro's, it is hidden: gyro aiming is not the player reaching for a mouse. True when
        /// this changed <see cref="Hidden"/>.
        /// </summary>
        internal bool CameToFront(long gyroAt)
        {
            GyroSeen(gyroAt);
            return !Hidden && _gyroAt != long.MinValue && _gyroAt > _shownAt && Hide();
        }

        /// <summary>
        /// PointerHider moved the pointer to (x, y) to park it. Mouse moves reporting that position are Scarlett's own, and a
        /// real mouse has to travel <see cref="MoveThreshold"/> pixels from it to show the pointer.
        /// </summary>
        internal void Parked(int x, int y)
        {
            _parked = true;
            (_parkedX, _parkedY) = (x, y);
            ResetAnchor();
        }

        /// <summary>Whether the pointer was parked at (x, y) and not seen anywhere else since.</summary>
        internal bool IsParkedAt(int x, int y) => _parked && x == _parkedX && y == _parkedY;

        /// <summary>The mouse pointer is at (x, y) after a mouse move over Scarlett. True when this showed the pointer.</summary>
        internal bool MouseMoved(int x, int y, long now)
        {
            if (!Hidden) return false;
            if (IsParkedAt(x, y)) return false; // Scarlett's own parking move, or a window appearing over the parked pointer
            if (InGyroTail(now))
            {
                // Gyro's own movement: wherever it leaves the pointer is the new starting point.
                _parked = false;
                _anchored = false;
                return false;
            }
            if (!_anchored)
            {
                _anchored = true;
                (_anchorX, _anchorY) = (x, y);
                return false;
            }
            if (Math.Abs(x - _anchorX) + Math.Abs(y - _anchorY) < MoveThreshold) return false;
            return Show(now);
        }

        /// <summary>
        /// The mouse or trackpad itself moved by this much, whatever the pointer could follow of it. True when this showed the
        /// pointer; <paramref name="moved"/> is then all the movement since the finger started, to be made up for. While the
        /// pointer shows, the same amount of movement only marks a stroke, so a thumb's jitter doesn't.
        /// </summary>
        internal bool MovedBy(int dx, int dy, long now, out (int X, int Y) moved)
        {
            moved = default;
            if (InGyroTail(now))
            {
                ForgetSteps();
                return false;
            }
            if (_stepAt != long.MinValue && now - _stepAt >= StepPauseMs) ForgetSteps();
            _stepAt = now;
            _stepsX += dx;
            _stepsY += dy;
            if (Math.Abs(_stepsX) + Math.Abs(_stepsY) < StepThreshold) return false;
            if (!Hidden)
            {
                ForgetSteps();
                _strokeAt = now;
                return false;
            }
            moved = (_stepsX, _stepsY);
            return Show(now);
        }

        /// <summary>Mouse movement now would be taken as gyro's.</summary>
        internal bool GyroRecent(long now) => InGyroTail(now);

        /// <summary>Whether (x, y) is so near the parking corner that the pointer wasn't put there by the player.</summary>
        internal static bool NearCorner(int x, int y, (int X, int Y) corner) =>
            Math.Abs(x - corner.X) <= CornerPixels && Math.Abs(y - corner.Y) <= CornerPixels;

        /// <summary>
        /// Where a parked pointer comes back on a screen (left and top inclusive, right and bottom exclusive): where it was
        /// before it was parked but at least <see cref="ReturnMargin"/> from the edges, or the middle when that isn't known or
        /// isn't on this screen, moved on by <paramref name="moved"/> and kept on the screen.
        /// </summary>
        internal static (int X, int Y) ReturnSpot((int X, int Y)? before, (int X, int Y) moved, int left, int top, int right, int bottom)
        {
            var from = before is { } b && b.X >= left && b.X < right && b.Y >= top && b.Y < bottom
                ? (X: Inside(b.X, left, right), Y: Inside(b.Y, top, bottom)) : (X: left + (right - left) / 2, Y: top + (bottom - top) / 2);
            return (Math.Clamp(from.X + moved.X, left, right - 1), Math.Clamp(from.Y + moved.Y, top, bottom - 1));
        }

        private static int Inside(int at, int from, int to) =>
            to - from <= 2 * ReturnMargin ? from + (to - from) / 2 : Math.Clamp(at, from + ReturnMargin, to - 1 - ReturnMargin);

        /// <summary>
        /// Windows can apply the very movement that showed the pointer after Scarlett has put it back, from where it was
        /// parked: it is in the corner again. True when the pointer, now at <paramref name="at"/>, is nearer to
        /// <paramref name="corner"/> than to <paramref name="home"/>, where it was before it was parked; <paramref name="again"/>
        /// is that place moved on by how far it is from the corner, which is all the finger did.
        /// </summary>
        internal static bool PulledBack((int X, int Y) at, (int X, int Y) corner, (int X, int Y) home, out (int X, int Y) again)
        {
            again = (home.X + at.X - corner.X, home.Y + at.Y - corner.Y);
            return Distance(at, corner) < Distance(at, home);
        }

        private static int Distance((int X, int Y) a, (int X, int Y) b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

        /// <summary>A mouse button or wheel over Scarlett. True when this showed the pointer.</summary>
        internal bool MouseButton(long now) => Hidden && !InGyroTail(now) && Show(now);

        /// <summary>
        /// Where to park the pointer on a monitor (left and top inclusive, right and bottom exclusive): a corner pixel where
        /// the arrow, drawn down and right of its tip, is off the screen but for that pixel, and where no other monitor
        /// borders the corner (a docked TV would show the rest of the arrow, and the pointer would sit on its edge).
        /// Bottom-right first (only the tip shows), then bottom-left (only the arrow's top row: its tip), then top-right
        /// (the arrow's left edge shows); bottom-right anyway when every corner borders another monitor.
        /// <paramref name="onAnyMonitor"/> tells whether a screen point is on any monitor.
        /// </summary>
        internal static (int X, int Y) ParkingSpot(int left, int top, int right, int bottom, Func<int, int, bool> onAnyMonitor)
        {
            if (Free(right - 1, bottom - 1, 1, 1, onAnyMonitor)) return (right - 1, bottom - 1);
            if (Free(left, bottom - 1, -1, 1, onAnyMonitor)) return (left, bottom - 1);
            if (Free(right - 1, top, 1, -1, onAnyMonitor)) return (right - 1, top);
            return (right - 1, bottom - 1);
        }

        private static bool Free(int x, int y, int outX, int outY, Func<int, int, bool> onAnyMonitor) =>
            !onAnyMonitor(x + outX, y) && !onAnyMonitor(x, y + outY) && !onAnyMonitor(x + outX, y + outY);

        private bool InGyroTail(long now) => _gyroAt != long.MinValue && now - _gyroAt < GyroQuietMs;

        /// <summary>A real mouse starts from the parked position when the pointer is parked, else from where it is next seen.</summary>
        private void ResetAnchor()
        {
            _anchored = _parked;
            if (_parked) (_anchorX, _anchorY) = (_parkedX, _parkedY);
        }

        private void ForgetSteps()
        {
            _stepsX = _stepsY = 0;
            _stepAt = long.MinValue;
        }

        private bool Hide()
        {
            ResetAnchor();
            ForgetSteps();
            if (Hidden) return false;
            Hidden = true;
            return true;
        }

        private bool Show(long now)
        {
            _anchored = false;
            _parked = false;
            ForgetSteps();
            _shownAt = now;
            _strokeAt = now;
            Hidden = false;
            return true;
        }
    }
}
