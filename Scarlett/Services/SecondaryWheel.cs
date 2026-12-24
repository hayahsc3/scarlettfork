using Scarlett.Services.MouseControls;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// The mouse wheel as a secondary function: while the layer is held, a button given Wheel up or Wheel down turns the
    /// wheel one notch as it goes down, and on while it is held, at the pace of a wheel button in Mouse controls. The
    /// button pressed last turns it; it stops when that button or the paddle is let go. GameControllerMapping polls it
    /// and sends the notches. One instance per listener, used on its thread. Free of Windows calls so it can be tested.
    /// </summary>
    internal sealed class SecondaryWheel
    {
        /// <summary>
        /// A button that comes back within this many seconds was never let go. As the paddle goes down the controller is
        /// told to keep the button from the game, and a button already pressed is gone for a moment while it changes from
        /// one to the other: that must not turn the wheel twice.
        /// </summary>
        internal const double SamePress = 0.05;

        /// <summary>A trigger counts as pressed past half its travel, and as let go only under <see cref="TriggerUp"/>: one resting near half doesn't press over and over.</summary>
        internal const double TriggerDown = 0.5, TriggerUp = 0.4;

        private readonly KeyRepeat _repeat = new() { Delay = DesktopPointer.WheelDelay, Interval = DesktopPointer.WheelInterval };
        private uint _down, _turning, _lastUp;
        private int _way;
        private double _lastUpAt = double.NegativeInfinity;

        /// <summary>
        /// Whether the wheel may turn in the place in front: only with the feature on (<paramref name="on"/>), and in a
        /// game only once it was looked at (<paramref name="game"/>, null until then) and has no anti-cheat. A game that
        /// couldn't be checked is no refusal, as for Mouse controls.
        /// </summary>
        internal static bool Allowed(bool on, bool inGame, MouseControlsAllowed? game) =>
            on && (!inGame || game is MouseControlsAllowed.Yes or MouseControlsAllowed.Unchecked);

        /// <summary>Whether a trigger pulled this far (0 to 1) is pressed. was: it was at the last look.</summary>
        internal static bool TriggerPressed(double pull, bool was) => pull > TriggerDown || (was && pull >= TriggerUp);

        /// <summary>A wheel button is held with the layer.</summary>
        internal bool Held => _down != 0;

        /// <summary>
        /// The notch to turn now: 1 up, -1 down, 0 none. pressed: the XInput bits of the buttons down. now: seconds on one
        /// clock.
        /// </summary>
        internal int Turn(IReadOnlyList<SecondaryLayer.Chord> chords, bool layerHeld, uint pressed, double now)
        {
            uint down = 0;
            int notch = 0;
            if (layerHeld)
                foreach (var chord in chords)
                    if (chord.Wheel != 0 && (chord.Mask & pressed) != 0) down |= chord.Mask;
            uint before = _down;
            _down = down;
            if (_turning != 0 && (down & _turning) == 0)
            {
                // Its repeat waits where it was, in case it is back at once.
                _lastUp = layerHeld ? _turning : 0;
                _lastUpAt = now;
                _turning = 0;
            }
            foreach (var chord in chords)
            {
                if (chord.Wheel == 0 || (chord.Mask & down & ~before) == 0) continue;
                _turning = chord.Mask;
                _way = chord.Wheel;
                if (chord.Mask == _lastUp && now - _lastUpAt <= SamePress) continue;
                _repeat.Start(now);
                notch = _way;
            }
            if (notch != 0) return notch;
            return _turning != 0 && _repeat.Due(now) ? _way : 0;
        }

        /// <summary>Forget what is held: the map in front changed.</summary>
        internal void Stop()
        {
            _down = _turning = _lastUp = 0;
            _repeat.Stop();
        }
    }
}
