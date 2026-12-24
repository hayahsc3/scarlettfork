using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>Why a touch on the trackpad would be ignored. Several can hold at once.</summary>
    [Flags]
    internal enum PalmReason
    {
        None = 0,
        /// <summary>The right stick was out of its middle as the finger landed, or a moment before.</summary>
        Stick = 1,
        /// <summary>The same for A, B, X or Y.</summary>
        Buttons = 2,
        /// <summary>The pad itself takes it for a palm (HID confidence).</summary>
        NotMeant = 4,
        /// <summary>Landed at the pad's edge and hardly moved.</summary>
        Edge = 8,
        /// <summary>A tap around a use of the right stick or A, B, X, Y: a brush, not a click.</summary>
        Tap = 16,
    }

    /// <summary>What the right hand does on the controller: now, and when it last did (ms, the reports' clock).</summary>
    /// <param name="StickUses">How often the right stick has left its middle since Scarlett started.</param>
    internal readonly record struct RightHand(bool Stick, bool Buttons, double StickAt, double ButtonsAt, int StickUses = 0)
    {
        internal static readonly RightHand Free = new(false, false, double.NegativeInfinity, double.NegativeInfinity);
    }

    /// <summary>A touch that ended. How long and how far, never where.</summary>
    /// <param name="Held">What would have held it as it landed (or, <see cref="PalmReason.Tap"/>, dropped its click).</param>
    /// <param name="FreedMs">When it would have been let go again because it moved; null: it wasn't.</param>
    /// <param name="Others">Another finger was on the pad at some time.</param>
    /// <param name="Lost">The pad stopped taking it for a finger after it landed.</param>
    /// <param name="Misplaced">Reports with an impossible place (a Go 2 fault at some lifts).</param>
    /// <param name="Near">What nearly held a touch that was let through: stick, buttons or edge.</param>
    /// <param name="Stick">The right stick around the touch. <paramref name="Buttons"/>: A, B, X, Y.</param>
    /// <param name="EarlyMm">How far it went within <see cref="PalmRules.FreeMs"/>: what the way out goes by.</param>
    internal readonly record struct PalmTouch(double Ms, double Mm, PalmReason Held, double? FreedMs, bool Others, bool Lost, int Misplaced,
        PalmReason Near = PalmReason.None, PalmUse Stick = default, PalmUse Buttons = default, double EarlyMm = 0)
    {
        internal bool Ignored => Held != PalmReason.None && FreedMs == null;
    }

    /// <summary>A stick's or some buttons' use around a touch.</summary>
    /// <param name="Before">Last used so long before the finger landed (ms, up to <see cref="PalmRules.LookBackMs"/>; 0: in use as it landed); null: not.</param>
    /// <param name="From">Used from so long after the landing on; null: not while the finger was down.</param>
    /// <param name="For">For how long meanwhile.</param>
    internal readonly record struct PalmUse(double? Before, double? From, double For);

    /// <summary>
    /// Scarlett's own palm rejection for a trackpad under the right stick (Legion Go 2). This version only says what it would
    /// have done with each touch; nothing is held back (PalmWatch logs it). The right thumb either steers or strokes, so
    /// what counts is what the right hand was doing as the finger landed. A touch let through stays let through.
    /// No Windows calls; millimetres on the pad, milliseconds on one clock. One thread.
    /// </summary>
    internal sealed class PalmRules(double width, double height)
    {
        /// <summary>The right hand still counts as busy this long after it let go.</summary>
        internal const double BusyMs = 100;
        /// <summary>A resting finger that goes this far this soon was a flick after all.</summary>
        internal const double FreeMm = 3, FreeMs = 100;
        internal const double EdgeMm = 2, EdgeFreeMm = 1;
        /// <summary>A tap: short, and hardly moved (Windows still clicks at 2.5 mm).</summary>
        internal const double TapMs = 350, TapMm = 2.5;
        internal const double TapBusyMs = 150;
        /// <summary>Not enough for a rule, but near: the hand let go so long before, or was used so soon after the landing.</summary>
        internal const double NearBeforeMs = 400, NearAfterMs = 150;
        internal const double NearEdgeMm = 4;
        /// <summary>A use of the stick or the buttons longer ago than this has nothing to do with a touch.</summary>
        internal const double LookBackMs = 1000;

        private sealed class Finger
        {
            internal int Id;
            internal double LandedAt, X, Y, Far, Early, BusyAt, SeenAt;
            internal double? StickBefore, StickFrom, ButtonsBefore, ButtonsFrom;
            internal double StickFor, ButtonsFor;
            internal bool NearEdge;
            internal double? FreedMs;
            internal bool Placed, Others, Lost, Seen;
            internal int Misplaced;
            internal PalmReason Held;
        }

        private readonly List<Finger> _down = new();

        /// <summary>A report: every finger on the pad now. Touches that ended with it are added to <paramref name="ended"/>.</summary>
        internal void Report(ReadOnlySpan<PadFinger> fingers, double now, RightHand hand, List<PalmTouch> ended)
        {
            foreach (var finger in _down) finger.Seen = false;
            foreach (var at in fingers)
            {
                var finger = _down.Find(f => f.Id == at.Id);
                if (finger == null) _down.Add(finger = Land(at, now, hand));
                finger.Seen = true;
                Move(finger, at, now, hand);
            }
            if (_down.Count > 1)
                foreach (var finger in _down) finger.Others = true;
            for (int i = _down.Count - 1; i >= 0; i--)
                if (!_down[i].Seen)
                {
                    ended.Add(End(_down[i], now));
                    _down.RemoveAt(i);
                }
        }

        /// <summary>Forget the touches under way (reading stops): what became of them isn't known.</summary>
        internal void Reset() => _down.Clear();

        private static Finger Land(PadFinger at, double now, RightHand hand)
        {
            var held = PalmReason.None;
            if (hand.Stick || now - hand.StickAt <= BusyMs) held |= PalmReason.Stick;
            if (hand.Buttons || now - hand.ButtonsAt <= BusyMs) held |= PalmReason.Buttons;
            if (!at.Meant) held |= PalmReason.NotMeant;
            return new Finger
            {
                Id = at.Id, LandedAt = now, SeenAt = now, Held = held, BusyAt = double.NegativeInfinity,
                StickBefore = Before(hand.Stick, hand.StickAt, now), ButtonsBefore = Before(hand.Buttons, hand.ButtonsAt, now),
            };
        }

        private static double? Before(bool used, double at, double now) => used ? 0 : now - at <= LookBackMs ? now - at : null;

        /// <summary>A use while the finger is down, also one that came and went between two reports.</summary>
        private static double? From(double? known, bool used, double at, Finger finger, double now) =>
            known ?? (used ? now - finger.LandedAt : at > finger.LandedAt ? at - finger.LandedAt : null);

        private void Move(Finger finger, PadFinger at, double now, RightHand hand)
        {
            if (hand.Stick || hand.Buttons) finger.BusyAt = now;
            else finger.BusyAt = Math.Max(finger.BusyAt, Math.Max(hand.StickAt, hand.ButtonsAt));
            finger.StickFrom = From(finger.StickFrom, hand.Stick, hand.StickAt, finger, now);
            finger.ButtonsFrom = From(finger.ButtonsFrom, hand.Buttons, hand.ButtonsAt, finger, now);
            if (hand.Stick) finger.StickFor += now - finger.SeenAt;
            if (hand.Buttons) finger.ButtonsFor += now - finger.SeenAt;
            finger.SeenAt = now;
            if (!at.Meant) finger.Lost = true;
            if (!at.Placed) { finger.Misplaced++; return; }
            if (!finger.Placed)
            {
                (finger.X, finger.Y, finger.Placed) = (at.X, at.Y, true);
                if (Within(EdgeMm, at)) finger.Held |= PalmReason.Edge;
                finger.NearEdge = Within(NearEdgeMm, at);
                return;
            }
            double dx = at.X - finger.X, dy = at.Y - finger.Y;
            finger.Far = Math.Max(finger.Far, Math.Sqrt(dx * dx + dy * dy));
            double ms = now - finger.LandedAt;
            if (ms <= FreeMs) finger.Early = finger.Far;
            if (finger.Held == PalmReason.None || finger.FreedMs != null) return;
            // The edge alone lets go at the first millimetre, whenever it comes. Anything else wants a flick, at once.
            if (finger.Held == PalmReason.Edge ? finger.Far >= EdgeFreeMm : finger.Far >= FreeMm && ms <= FreeMs) finger.FreedMs = ms;
        }

        private bool Within(double mm, PadFinger at) => at.X < mm || at.Y < mm || at.X > width - mm || at.Y > height - mm;

        private static PalmTouch End(Finger finger, double now)
        {
            double ms = now - finger.LandedAt;
            var held = finger.Held;
            if (held == PalmReason.None && ms <= TapMs && finger.Far <= TapMm && finger.LandedAt - finger.BusyAt <= TapBusyMs) held = PalmReason.Tap;
            var near = PalmReason.None;
            if (held == PalmReason.None)
            {
                if (Near(finger.StickBefore, finger.StickFrom)) near |= PalmReason.Stick;
                if (Near(finger.ButtonsBefore, finger.ButtonsFrom)) near |= PalmReason.Buttons;
                if (finger.NearEdge) near |= PalmReason.Edge;
            }
            return new PalmTouch(ms, finger.Far, held, finger.FreedMs, finger.Others, finger.Lost && (finger.Held & PalmReason.NotMeant) == 0, finger.Misplaced,
                near, new PalmUse(finger.StickBefore, finger.StickFrom, finger.StickFor), new PalmUse(finger.ButtonsBefore, finger.ButtonsFrom, finger.ButtonsFor), finger.Early);
        }

        private static bool Near(double? before, double? from) => before <= NearBeforeMs || from <= NearAfterMs;
    }
}
