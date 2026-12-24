using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// What <see cref="PalmRules"/> says of the touches, put into lines for the log: at most one a minute, with the touches
    /// one by one, so one evening's play shows which rule was wrong about which, and which only just let one through. How
    /// long and how far, never where, and nothing about what was in front. No Windows calls.
    /// </summary>
    internal sealed class PalmLog
    {
        internal const double EveryMs = 60_000;
        /// <summary>So many touches are listed in a line; the ones that tell nothing are left out first.</summary>
        internal const int Listed = 40;

        private readonly List<PalmTouch> _touches = new();
        private double _since;
        private int _uses;
        private Sum _all;

        /// <summary>A touch ended. A line to log, or null while the minute isn't over.</summary>
        internal string? Add(PalmTouch touch, double now)
        {
            if (_touches.Count == 0) _since = now;
            _touches.Add(touch);
            return Due(now);
        }

        /// <summary>The right stick was used so many times while the trackpad was watched: without that, "no touches with the stick" says nothing.</summary>
        internal void StickUsed(int times) => _uses += times;

        /// <summary>The line, if its minute is over.</summary>
        internal string? Due(double now) => _touches.Count > 0 && now - _since >= EveryMs ? Line() : null;

        /// <summary>What wasn't logged yet, or null.</summary>
        internal string? Rest() => _touches.Count > 0 ? Line() : null;

        /// <summary>Everything since the start, for the end; null when neither the trackpad nor the right stick was used.</summary>
        internal string? Total()
        {
            var all = _all.With(new Sum(0, 0, 0, 0, 0, 0, _uses));
            return all.Touches == 0 && all.Uses == 0 ? null : "in all: " + all;
        }

        private string Line()
        {
            var sum = new Sum(_touches.Count, _touches.Count(t => t.Ignored), _touches.Count(t => t.FreedMs != null), _touches.Count(t => t.Near != PalmReason.None),
                _touches.Count(t => Meanwhile(t.Stick)), _touches.Count(t => Meanwhile(t.Buttons)), _uses);
            _all = _all.With(sum);
            _uses = 0;
            // In the order they came, but the ones that tell nothing are the first to go when there are too many.
            var listed = _touches.Select((touch, index) => (touch, index)).OrderBy(t => Weight(t.touch)).Take(Listed)
                .OrderBy(t => t.index).Select(t => Text(t.touch)).ToArray();
            string line = $"{sum}{By("ignored", t => t.Ignored ? t.Held : PalmReason.None)}{By("nearly", t => t.Near)}: "
                + string.Join("; ", listed) + (_touches.Count > listed.Length ? $"; and {_touches.Count - listed.Length} more" : "")
                + (_all.Touches > sum.Touches ? $" | in all: {_all}" : "");
            _touches.Clear();
            return line;
        }

        private static int Weight(PalmTouch t) => t.Held != PalmReason.None ? 0 : t.Near != PalmReason.None || Meanwhile(t.Stick) || Meanwhile(t.Buttons) ? 1 : 2;

        /// <summary>In use while the finger was down (as it landed counts).</summary>
        private static bool Meanwhile(PalmUse use) => use.Before == 0 || use.From != null;

        /// <summary>", ignored: stick 2, edge 1", or nothing.</summary>
        private string By(string name, Func<PalmTouch, PalmReason> of)
        {
            var by = Reasons.Select(reason => (reason, Count: _touches.Count(t => (of(t) & reason) != 0))).Where(r => r.Count > 0).Select(r => $"{Name(r.reason)} {r.Count}").ToArray();
            return by.Length == 0 ? "" : $", {name}: {string.Join(", ", by)}";
        }

        private readonly record struct Sum(int Touches, int Ignored, int Freed, int Near, int Stick, int Buttons, int Uses)
        {
            internal Sum With(Sum more) => new(Touches + more.Touches, Ignored + more.Ignored, Freed + more.Freed, Near + more.Near, Stick + more.Stick, Buttons + more.Buttons, Uses + more.Uses);

            public override string ToString() => $"{Touches} touches, {Ignored} would have been ignored, {Freed} held at first and let go for moving, {Near} nearly held, "
                + $"{Stick} with the right stick in use (used {Uses} times), {Buttons} with A, B, X or Y";
        }

        /// <summary>"stick 480 ms 0.4 mm (0.2 in 100 ms), stick from 0 for 480 ms", "ok 90 ms 21 mm, stick 240 ms before".</summary>
        private static string Text(PalmTouch t) => $"{Names(t.Held)} {F(t.Ms)} ms {Mm(t.Mm)} mm"
            + ((t.Held & (PalmReason.Stick | PalmReason.Buttons | PalmReason.NotMeant)) != 0 && t.FreedMs == null ? $" ({Mm(t.EarlyMm)} in {F(PalmRules.FreeMs)} ms)" : "")
            + (t.FreedMs is { } freed ? $", free after {F(freed)} ms" : "")
            + Use("stick", t.Stick) + Use("buttons", t.Buttons) + ((t.Near & PalmReason.Edge) != 0 ? ", near the edge" : "")
            + (t.Others ? ", with another finger" : "") + (t.Lost ? ", became a palm" : "") + (t.Misplaced > 0 ? $", {t.Misplaced} impossible places" : "");

        private static string Use(string name, PalmUse use) => (use.Before > 0 ? $", {name} {F(use.Before.Value)} ms before" : "")
            + (use.From is { } from ? $", {name} from {F(from)} for {F(use.For)} ms" : "");

        private static string F(double value) => value.ToString("0", CultureInfo.InvariantCulture);
        private static string Mm(double mm) => mm.ToString(mm < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);

        private static readonly PalmReason[] Reasons = { PalmReason.Stick, PalmReason.Buttons, PalmReason.NotMeant, PalmReason.Edge, PalmReason.Tap };

        private static string Names(PalmReason held) => held == PalmReason.None ? "ok" : string.Join("+", Reasons.Where(r => (held & r) != 0).Select(Name));

        private static string Name(PalmReason reason) => reason switch
        {
            PalmReason.Stick => "stick", PalmReason.Buttons => "buttons", PalmReason.NotMeant => "palm", PalmReason.Edge => "edge", _ => "tap",
        };
    }
}
