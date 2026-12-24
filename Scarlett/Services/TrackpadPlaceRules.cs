using Scarlett.Services.FrameLimiter;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>A program running at one moment. The threads are counted only for a game Quick Resume holds; 0 elsewhere.</summary>
    /// <param name="Name">Without ".exe".</param>
    /// <param name="Suspended">How many of its threads are suspended.</param>
    internal readonly record struct SeenProgram(int Pid, string Name, int Threads = 0, int Suspended = 0);

    /// <summary>What <see cref="TrackpadPlaceRules.May"/> goes by, read right before the pointer is moved.</summary>
    /// <param name="Leave">Quicker trackpad may place the pointer (TrackpadStartGate), and no suspended game was let go since.</param>
    /// <param name="ConfirmedAgo">Milliseconds since the last look that found every game with anti-cheat suspended; null: none yet.</param>
    /// <param name="ScreenInFront">The window in front is one of Scarlett's own screens.</param>
    /// <param name="OverScreen">The pointer is over that screen, and so is the place it is to go to.</param>
    internal readonly record struct TrackpadPlaceFacts(bool Leave, double? ConfirmedAgo, bool ScreenInFront, bool OverScreen);

    /// <summary>
    /// Quicker trackpad while a game with anti-cheat is suspended by Quick Resume: Scarlett then sends no mouse movement at
    /// all, and puts the pointer in its new place itself, over its own screens only. No program sees an event for that. This
    /// says when it may; any doubt counts as no. No Windows calls.
    /// </summary>
    internal static class TrackpadPlaceRules
    {
        /// <summary>
        /// How long a look that found the games suspended counts. Each touch has a look of its own, and Windows moves the
        /// pointer itself a tenth of a second into one. A game Scarlett lets go doesn't wait for this: that takes the leave
        /// away at once.
        /// </summary>
        internal const double FreshMs = 500;

        /// <summary>Whether the pointer may be moved now.</summary>
        internal static bool May(TrackpadPlaceFacts facts) =>
            facts.Leave && Fresh(facts.ConfirmedAgo) && facts.ScreenInFront && facts.OverScreen;

        internal static bool Fresh(double? confirmedAgo) => confirmedAgo is >= 0 and <= FreshMs;

        /// <summary>
        /// A process is suspended when at least half its threads are. All of them would never do: Windows shows a thread
        /// that was suspended in the middle of a call as waiting for that call, it can start threads of its own in a suspended
        /// process, and Forza Horizon 6 keeps seven of a hundred running. One that was let go has none, or next to none.
        /// </summary>
        internal static bool Suspended(int threads, int suspended) => threads > 0 && suspended * 2 >= threads;

        /// <summary>
        /// There is anti-cheat among the programs, and all of it belongs to games that Quick Resume holds and that are seen
        /// to be suspended. False without any, with a running game that has anti-cheat or can't be told, with an anti-cheat
        /// program that runs by itself (its service), and when one process of the suspended game isn't.
        /// </summary>
        /// <param name="running">The library's games running now, without the suspended ones.</param>
        /// <param name="held">For each game Quick Resume holds, its processes still there.</param>
        internal static bool OnlySuspended(IReadOnlyCollection<AntiCheatFacts> running, IEnumerable<IReadOnlyCollection<int>> held,
            IReadOnlyCollection<SeenProgram> programs)
        {
            if (!TrackpadStartGate.AntiCheatNear([], Names(programs))) return false;
            var byId = new Dictionary<int, SeenProgram>();
            foreach (var program in programs) byId[program.Pid] = program;
            var suspended = held.Where(game => game.Count > 0 && game.All(pid => byId.TryGetValue(pid, out var seen) && Suspended(seen.Threads, seen.Suspended)))
                .SelectMany(game => game).ToHashSet();
            return !TrackpadStartGate.AntiCheatNear(running, Names(programs.Where(program => !suspended.Contains(program.Pid))));
        }

        private static HashSet<string> Names(IEnumerable<SeenProgram> programs) =>
            programs.Select(program => program.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>Where the pointer goes: on by <paramref name="by"/>, kept on the screen (left and top inclusive, right and bottom exclusive).</summary>
        internal static (int X, int Y) Target((int X, int Y) from, (int X, int Y) by, int left, int top, int right, int bottom) =>
            right <= left || bottom <= top ? from
            : (Math.Clamp(from.X + by.X, left, right - 1), Math.Clamp(from.Y + by.Y, top, bottom - 1));
    }

    /// <summary>
    /// How many pixels the steps of <see cref="TrackpadStartRules"/> are when Scarlett places the pointer itself: Windows'
    /// speed for a trackpad's movement doesn't apply to that, so this does what it does. The faster the finger, the further a
    /// step goes; the finger's speed is taken from its landing on. No Windows calls; times are milliseconds. One thread.
    /// </summary>
    internal sealed class TrackpadPlaceCurve
    {
        /// <summary>
        /// Windows' own pixels for a step, measured in a virtual machine at touchpad speed 10 with strokes of 24 mm in 48 to
        /// 800 ms. At other touchpad speeds they went as far in proportion.
        /// </summary>
        private static readonly (double MmPerMs, double Pixels)[] Measured =
        {
            (0.03, 0.606), (0.06, 0.723), (0.10, 0.854), (0.16, 1.019), (0.24, 1.114), (0.333, 1.500), (0.50, 1.836),
        };
        private const double MeasuredAt = 10;

        private double _landedAt, _seenAt = double.NegativeInfinity;
        private double _way;                  // steps so far
        private double _owedX, _owedY;        // less than a pixel, for later

        /// <summary>Settings → Touchpad → Cursor speed (1 to 20).</summary>
        internal int TouchpadSpeed { get; set; } = (int)MeasuredAt;

        /// <summary>A finger landed. One that goes on where a broken stroke left off (<see cref="TrackpadStartRules.JoinMs"/>) keeps its speed.</summary>
        internal void Land(double now)
        {
            if (now - _seenAt <= TrackpadStartRules.JoinMs) return;
            _landedAt = _seenAt = now;
            _way = _owedX = _owedY = 0;
        }

        /// <summary>The steps for a report, 0 as well: how many pixels to move the pointer.</summary>
        internal (int X, int Y) Pixels(int x, int y, double now)
        {
            // The rules stay one report behind: these steps were made by the report before.
            double took = _seenAt - _landedAt;
            _seenAt = now;
            if (x == 0 && y == 0) return default;
            _way += Math.Sqrt((double)x * x + (double)y * y);
            double each = PerStep(_way / TrackpadStartRules.StepsPerMm / Math.Max(took, 1)) * TouchpadSpeed / MeasuredAt;
            _owedX += x * each;
            _owedY += y * each;
            var whole = ((int)_owedX, (int)_owedY);
            _owedX -= whole.Item1;
            _owedY -= whole.Item2;
            return whole;
        }

        internal static double PerStep(double mmPerMs)
        {
            if (mmPerMs <= Measured[0].MmPerMs) return Measured[0].Pixels;
            for (int i = 1; i < Measured.Length; i++)
            {
                var (low, high) = (Measured[i - 1], Measured[i]);
                if (mmPerMs <= high.MmPerMs)
                    return low.Pixels + (high.Pixels - low.Pixels) * (mmPerMs - low.MmPerMs) / (high.MmPerMs - low.MmPerMs);
            }
            return Measured[^1].Pixels;
        }
    }
}
