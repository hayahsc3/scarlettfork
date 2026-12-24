using Windows.Gaming.Input;

namespace Scarlett.Services
{
    /// <summary>
    /// When the controller's own raw reports stand in for Windows.Gaming.Input on Scarlett's screens (ControllerInput).
    /// Windows.Gaming.Input has listed a controller and read nothing from it while the controller's own reports showed
    /// presses (a Legion Go 2, after a sleep): the raw reports are watched next to it, and stand in for it from the moment
    /// they show a press it doesn't, until it reads the controller again. Free of Windows calls, so the tests can check it.
    /// </summary>
    internal sealed class RawReportsStandIn
    {
        /// <summary>A press only the raw reports show for this long is one Windows.Gaming.Input isn't going to deliver.</summary>
        internal const long AloneMs = 60;

        /// <summary>What a look came to, for the log.</summary>
        internal enum Turn
        {
            None,
            /// <summary>A press began in the reports that Windows.Gaming.Input doesn't show (yet).</summary>
            Began,
            /// <summary>It never did: the reports stand in from now on.</summary>
            Took,
            /// <summary>Windows.Gaming.Input reads the controller again.</summary>
            GaveBack,
        }

        private long _aloneSince;
        // The reports at the last look, so a press is told from a button that was down all along.
        private bool _seen, _pressing;
        private GamepadButtons _buttons;

        /// <summary>The raw reports are read now.</summary>
        internal bool StandIn { get; private set; }

        /// <summary>The reader starts: what the reports show at its first look is no press.</summary>
        internal void Start()
        {
            _aloneSince = 0;
            _seen = false;
        }

        /// <summary>The reader stops.</summary>
        internal void Stop()
        {
            if (!StandIn) return;
            StandIn = false;
            _aloneSince = 0;
        }

        /// <summary>
        /// One look. <paramref name="pressed"/>: Windows.Gaming.Input shows a press. <paramref name="buttons"/> and
        /// <paramref name="pressing"/> (a stick or trigger pushed past a press): the reports' latest. Only a press that
        /// begins while this watches counts: a switch left on (a wheel, a flight stick) never does.
        /// </summary>
        internal Turn Look(bool pressed, GamepadButtons buttons, bool pressing, long tick)
        {
            bool began = _seen && ((buttons & ~_buttons) != 0 || (pressing && !_pressing));
            _seen = true;
            _buttons = buttons;
            _pressing = pressing;
            if (pressed)
            {
                _aloneSince = 0;
                if (!StandIn) return Turn.None;
                StandIn = false;
                return Turn.GaveBack;
            }
            if (StandIn) return Turn.None;
            if (_aloneSince == 0 && began)
            {
                _aloneSince = tick;
                return Turn.Began;
            }
            if (_aloneSince == 0 || tick - _aloneSince < AloneMs) return Turn.None;
            // A tap already over counts too: Windows.Gaming.Input had its time to show it.
            StandIn = true;
            _aloneSince = 0;
            return Turn.Took;
        }
    }
}
