using System;

namespace Scarlett.Services
{
    /// <summary>What a touch has turned out to be (EdgeSwipe.Feed).</summary>
    internal enum SwipeKind
    {
        None,
        /// <summary>In from the left edge: Quick access opens.</summary>
        InFromLeft,
        /// <summary>Back towards the left: Quick access closes.</summary>
        BackLeft,
    }

    /// <summary>
    /// Tells two swipes from every other touch, out of the touch screen's own reports (TouchScreenInput feeds it).
    /// In from the left edge: one finger that lands at the very edge and moves right, far enough and soon enough,
    /// more across than up or down. It is the gesture Windows opens Game Bar with in Xbox mode.
    /// Back to the left: one finger moving left as far and as soon, that either began well to the right of where
    /// the card stands or runs out at the left edge, as a thumb pushing the card back does. A slider dragged down
    /// on the card does neither, so it is not taken for one.
    /// Free of Windows calls so it can be tested; positions are fractions of the screen, 0,0 at its top left.
    /// </summary>
    internal sealed class EdgeSwipe
    {
        /// <summary>How close to the left edge the finger must land, as a fraction of the screen's width.</summary>
        public const double EdgeStart = 0.025;
        /// <summary>How far right it must then move, as a fraction of the width.</summary>
        public const double Travel = 0.06;
        /// <summary>How long it has for that, from landing.</summary>
        public const int WithinMs = 700;
        /// <summary>How far left a swipe back must move, as a fraction of the width.</summary>
        public const double BackTravel = 0.08;
        /// <summary>A swipe back that begins right of this (a fraction of the width) began off the card.</summary>
        public const double OffCard = 0.40;
        /// <summary>Reports stop while a finger rests still on some screens, and a lift can go unreported: after this long without one the finger counts as lifted.</summary>
        public const int GapMs = 300;

        /// <summary>The screen's width over its height: the fractions are of different lengths across and down.</summary>
        public double Aspect { get; set; } = 16.0 / 9;

        private bool _touching, _single, _fired;
        private double _x0, _y0, _x, _y;
        private long _start, _last;

        /// <summary>The touch under way landed at the left edge with one finger (it may still become a swipe, or has).</summary>
        public bool AtEdge { get; private set; }
        /// <summary>The touch under way has been recognised as a swipe.</summary>
        public bool Fired => _fired;
        /// <summary>How far the touch under way has moved across and down (fractions), and for how long.</summary>
        public (double Across, double Down, long Ms) Moved => (_x - _x0, _y - _y0, _last - _start);

        /// <summary>
        /// One report: how many fingers are down and where the first is. A swipe is named once per touch, at the
        /// moment the touch becomes one. A touch begins when a finger lands on a screen nothing was touching.
        /// </summary>
        public SwipeKind Feed(int down, double x, double y, long ms)
        {
            if (_touching && ms - _last > GapMs) End();
            _last = ms;
            if (down <= 0)
            {
                End();
                return SwipeKind.None;
            }
            if (!_touching)
            {
                _touching = true;
                _fired = false;
                _single = down == 1;
                AtEdge = _single && x <= EdgeStart;
                _x0 = _x = x;
                _y0 = _y = y;
                _start = ms;
                return SwipeKind.None;
            }
            if (!_single || _fired) return SwipeKind.None;
            // A second finger, or too slow: an ordinary touch from here on.
            if (down > 1 || ms - _start > WithinMs)
            {
                _single = false;
                AtEdge = false;
                return SwipeKind.None;
            }
            _x = x;
            _y = y;
            double across = x - _x0, down2 = Math.Abs(y - _y0);
            if (AtEdge)
            {
                if (across < Travel || down2 > across * Aspect) return SwipeKind.None;
                _fired = true;
                return SwipeKind.InFromLeft;
            }
            if (-across < BackTravel || down2 > -across * Aspect) return SwipeKind.None;
            if (_x0 < OffCard && x > EdgeStart) return SwipeKind.None; // on the card and not out at the edge: a slider, perhaps
            _fired = true;
            return SwipeKind.BackLeft;
        }

        private void End()
        {
            _touching = false;
            _single = false;
            AtEdge = false;
        }
    }
}
