using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Services
{
    /// <summary>
    /// Scarlett's own palm rejection, counting only: every touch on the trackpad is put to <see cref="PalmRules"/> with what
    /// the right hand was doing, and the log says which it would have ignored and why. Nothing is held back.
    /// Called on the trackpad listener's thread (<see cref="TrackpadStartInput"/>).
    /// </summary>
    internal static class PalmWatch
    {
        private static readonly PalmLog Log = new();
        private static readonly List<PalmTouch> Ended = new();
        private static PalmRules? _rules;
        private static (double Width, double Height) _size;
        private static int? _uses; // the right stick's uses counted so far; null while not listening

        internal static void Report(ReadOnlySpan<PadFinger> fingers, double width, double height, double now)
        {
            if (_rules == null || _size != (width, height)) (_rules, _size) = (new PalmRules(width, height), (width, height));
            var hand = BackgroundGamepad.RightHand;
            Used(hand);
            _rules.Report(fingers, now, hand, Ended);
            foreach (var touch in Ended) Say(Log.Add(touch, now));
            Ended.Clear();
        }

        /// <summary>Listening from now on, or not for now: then a touch under way is given up.</summary>
        internal static void Listen(bool on)
        {
            if (on == (_uses != null)) return;
            var hand = BackgroundGamepad.RightHand;
            if (on)
            {
                _uses = hand.StickUses;
                return;
            }
            Used(hand);
            _uses = null;
            _rules?.Reset();
            Say(Log.Due(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency));
        }

        private static void Used(RightHand hand)
        {
            if (_uses is { } known && hand.StickUses != known) Log.StickUsed(hand.StickUses - known);
            _uses = hand.StickUses;
        }

        /// <summary>Scarlett is closing.</summary>
        internal static void Close()
        {
            Listen(false);
            Say(Log.Rest());
            Say(Log.Total());
        }

        private static void Say(string? line)
        {
            if (line != null) DebugLogger.Log("[Palm] " + line);
        }
    }
}
