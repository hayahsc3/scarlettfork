using System;

namespace Scarlett.Services
{
    /// <summary>
    /// The maths of desktop controls' sticks: dead zone, response curve and speeds for the pointer and for scrolling, the
    /// arrow-keys stick mode, and key repeat. Time-based throughout: every step takes the seconds since the last one, so
    /// the result doesn't depend on how often DesktopControlsService ticks. Stick values are XInput's direction (up and
    /// right positive), -1 to 1. Free of Windows calls so it can be tested.
    /// </summary>
    internal static class DesktopPointer
    {
        /// <summary>Radial dead zone, as a share of the stick's travel: sticks at rest on handhelds wander about 0.1.</summary>
        public const double DeadZone = 0.15;

        /// <summary>
        /// The curve's linear share; the rest is cubic. A light push is slow enough to land on a small button, a full push
        /// still fast enough to cross the screen.
        /// </summary>
        public const double Linear = 0.3;

        /// <summary>At pointer speed 50, a full push crosses the screen's height in this many seconds (before acceleration).</summary>
        public const double CrossSeconds = 0.75;

        /// <summary>Held at full push, the pointer speeds up to this many times its speed...</summary>
        public const double MaxBoost = 1.6;
        /// <summary>...over this many seconds.</summary>
        public const double BoostRamp = 0.5;
        /// <summary>A push at least this far counts as full for the acceleration; it is kept while above <see cref="FullRelease"/>.</summary>
        public const double FullPush = 0.95, FullRelease = 0.9;

        /// <summary>The pointer's speed while a "slow pointer" button is held.</summary>
        public const double SlowFactor = 0.3;

        /// <summary>At scroll speed 50, a full push scrolls this many wheel notches a second.</summary>
        public const double NotchesPerSecond = 12;
        /// <summary>Windows' wheel units in one notch (WHEEL_DELTA).</summary>
        public const int Notch = 120;
        /// <summary>A held wheel button: one notch at once, then after this many seconds one every <see cref="WheelInterval"/>.</summary>
        public const double WheelDelay = 0.3, WheelInterval = 0.09;

        /// <summary>A step longer than this (the thread was asleep while nothing moved) counts as this long, so the first step after a wait doesn't jump.</summary>
        public const double MaxStep = 0.05;

        /// <summary>
        /// The stick with the radial dead zone taken out: (0, 0) inside it, and the travel outside it stretched back to
        /// 0–1 so movement starts from nothing just past the edge. The direction is kept; the length is at most 1.
        /// </summary>
        public static (double X, double Y) ApplyDeadZone(double x, double y)
        {
            double length = Math.Sqrt(x * x + y * y);
            if (length <= DeadZone || double.IsNaN(length)) return (0, 0);
            double scaled = Math.Min(1, (length - DeadZone) / (1 - DeadZone));
            return (x / length * scaled, y / length * scaled);
        }

        /// <summary>The response curve for a push of 0–1 (after the dead zone): a blend of linear and cubic, rising from 0 to 1.</summary>
        public static double Curve(double push)
        {
            push = Math.Clamp(push, 0, 1);
            return Linear * push + (1 - Linear) * push * push * push;
        }

        /// <summary>
        /// A speed setting (10–100, 50 the middle) as a factor, geometric on both sides of 50: 10 is about 0.4 times, 100
        /// twice, and each step multiplies by the same amount on its side.
        /// </summary>
        public static double SpeedFactor(int percent)
        {
            percent = Math.Clamp(percent, 10, 100);
            return percent >= 50 ? Math.Pow(2, (percent - 50) / 50.0) : Math.Pow(0.4, (50 - percent) / 40.0);
        }

        /// <summary>Pixels a second at a full push before acceleration, for a monitor this many pixels high.</summary>
        public static double FullSpeed(double screenHeight, int percent) => Math.Max(1, screenHeight) / CrossSeconds * SpeedFactor(percent);

        /// <summary>Wheel units a second at a full push.</summary>
        public static double FullScroll(int percent) => NotchesPerSecond * Notch * SpeedFactor(percent);

        /// <summary>
        /// The acceleration for a full push held <paramref name="heldFor"/> seconds: from 1 up to <see cref="MaxBoost"/>
        /// along a straight ramp of <see cref="BoostRamp"/> seconds.
        /// </summary>
        public static double Boost(double heldFor) => 1 + (MaxBoost - 1) * Math.Clamp(heldFor / BoostRamp, 0, 1);

        /// <summary>Key repeat timing from Windows' keyboard settings (SPI_GETKEYBOARDDELAY 0–3, SPI_GETKEYBOARDSPEED 0–31), in seconds.</summary>
        public static (double Delay, double Interval) RepeatTiming(int delaySetting, int speedSetting)
        {
            double delay = 0.25 * (Math.Clamp(delaySetting, 0, 3) + 1);
            double perSecond = 2.5 + (30 - 2.5) * Math.Clamp(speedSetting, 0, 31) / 31.0;
            return (delay, 1 / perSecond);
        }

        /// <summary>The repeat timing used when Windows' settings can't be read.</summary>
        public const double DefaultRepeatDelay = 0.4, DefaultRepeatInterval = 0.033;

        /// <summary>
        /// Whether a held key function repeats: not when its key is a modifier (Ctrl, Shift, Alt, Win, with or without
        /// other modifiers), which a real keyboard doesn't repeat either in any way an app would notice.
        /// </summary>
        public static bool Repeats(int keyCombo)
        {
            int key = KeyCombo.Key(keyCombo);
            return key != 0 && KeyCombo.FlagOf(key) == null;
        }
    }

    /// <summary>
    /// One stick as the pointer: turns its position and the time since the last step into whole pixels to move,
    /// keeping the fractions for the next step so slow movement is smooth and nothing is lost to rounding. Not
    /// thread-safe: one thread owns it.
    /// </summary>
    internal sealed class PointerMotion
    {
        private double _accX, _accY, _fullFor;
        private bool _full;

        public void Reset()
        {
            _accX = _accY = _fullFor = 0;
            _full = false;
        }

        /// <param name="x">The stick, right positive.</param>
        /// <param name="y">The stick, up positive (the screen's y grows downward, so up moves the pointer up).</param>
        /// <param name="elapsed">Seconds since the last step.</param>
        /// <param name="screenHeight">The monitor's height in pixels.</param>
        /// <param name="speedPercent">The pointer speed setting.</param>
        /// <param name="slow">A "slow pointer" button is held.</param>
        public (int Dx, int Dy) Step(double x, double y, double elapsed, double screenHeight, int speedPercent, bool slow)
        {
            var (sx, sy) = DesktopPointer.ApplyDeadZone(x, y);
            double push = Math.Sqrt(sx * sx + sy * sy);
            if (push <= 0)
            {
                Reset();
                return (0, 0);
            }
            elapsed = Math.Clamp(elapsed, 0, DesktopPointer.MaxStep);

            // Acceleration at full push, averaged over the step so the distance doesn't depend on the step size.
            if (push >= DesktopPointer.FullPush) _full = true;
            else if (push < DesktopPointer.FullRelease) { _full = false; _fullFor = 0; }
            double boost = 1;
            if (_full)
            {
                double before = DesktopPointer.Boost(_fullFor);
                _fullFor += elapsed;
                boost = (before + DesktopPointer.Boost(_fullFor)) / 2;
            }

            double speed = DesktopPointer.Curve(push) * DesktopPointer.FullSpeed(screenHeight, speedPercent) * boost
                * (slow ? DesktopPointer.SlowFactor : 1);
            _accX += sx / push * speed * elapsed;
            _accY += -sy / push * speed * elapsed;
            int dx = (int)_accX, dy = (int)_accY; // towards zero; the rest stays for the next step
            _accX -= dx;
            _accY -= dy;
            return (dx, dy);
        }
    }

    /// <summary>
    /// One stick as the wheel: turns its position into wheel units (both directions), sent every step as small whole
    /// amounts for smooth scrolling, keeping the fractions. Stick up scrolls up (a positive wheel delta), stick right
    /// scrolls right (a positive horizontal delta). Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class ScrollMotion
    {
        private double _accV, _accH;

        public void Reset() => _accV = _accH = 0;

        public (int Vertical, int Horizontal) Step(double x, double y, double elapsed, int speedPercent)
        {
            var (sx, sy) = DesktopPointer.ApplyDeadZone(x, y);
            double push = Math.Sqrt(sx * sx + sy * sy);
            if (push <= 0)
            {
                Reset();
                return (0, 0);
            }
            elapsed = Math.Clamp(elapsed, 0, DesktopPointer.MaxStep);
            double speed = DesktopPointer.Curve(push) * DesktopPointer.FullScroll(speedPercent);
            _accV += sy / push * speed * elapsed;
            _accH += sx / push * speed * elapsed;
            int v = (int)_accV, h = (int)_accH;
            _accV -= v;
            _accH -= h;
            return (v, h);
        }
    }

    /// <summary>
    /// One stick as the arrow keys: a direction is held once the stick is pushed past <see cref="Press"/> along it, and
    /// let go once it falls back under <see cref="Release"/>, so a stick held near the edge doesn't flicker the key.
    /// Each axis is on its own, so diagonals hold two keys. Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class ArrowStick
    {
        public const double Press = 0.6, Release = 0.45;

        public StickArrows Held { get; private set; }

        public void Reset() => Held = StickArrows.None;

        public StickArrows Step(double x, double y)
        {
            var held = StickArrows.None;
            held |= Axis(y, StickArrows.Up, StickArrows.Down);
            held |= Axis(x, StickArrows.Right, StickArrows.Left);
            Held = held;
            return held;
        }

        private StickArrows Axis(double value, StickArrows positive, StickArrows negative)
        {
            if (value >= Press || (value >= Release && (Held & positive) != 0)) return positive;
            if (value <= -Press || (value <= -Release && (Held & negative) != 0)) return negative;
            return StickArrows.None;
        }
    }

    /// <summary>
    /// Key repeat for a held key function. Keys Scarlett sends don't repeat by themselves (Windows repeats only real
    /// keyboards), so a held key is sent down again after <see cref="Delay"/> and then every <see cref="Interval"/>, as a
    /// keyboard does. Times are seconds on one clock. Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class KeyRepeat
    {
        public double Delay { get; set; } = DesktopPointer.DefaultRepeatDelay;
        public double Interval { get; set; } = DesktopPointer.DefaultRepeatInterval;

        private double _next = double.NaN;

        /// <summary>The key went down now: the first repeat is due after the delay.</summary>
        public void Start(double now) => _next = now + Delay;

        public void Stop() => _next = double.NaN;

        public bool Running => !double.IsNaN(_next);

        /// <summary>Whether a repeat is due now (at most one per call; a late call doesn't send a burst).</summary>
        public bool Due(double now)
        {
            if (double.IsNaN(_next) || now < _next) return false;
            _next = Math.Max(_next + Interval, now + Interval / 2);
            return true;
        }
    }
}
