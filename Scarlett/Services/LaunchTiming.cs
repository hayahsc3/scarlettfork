using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>How a launch ended, for <see cref="LaunchTiming"/>.</summary>
    internal enum LaunchEnd { Up, Left, Failed, NoWindow }

    /// <summary>
    /// Where the time of a launch went, as one line for the log: when the game and each launcher first showed, when the
    /// window came, and the power limits it ran at. Fed by the loading screen's own looks, so it costs no look of its own.
    /// Times are seconds since Play. Names of programs only: no paths, no accounts.
    /// </summary>
    internal sealed class LaunchTiming
    {
        /// <summary>A game that keeps restarting doesn't fill the line.</summary>
        private const int MaxMarks = 12;

        private readonly List<string> _marks = new();
        private readonly HashSet<string> _launchers = new();
        private readonly List<(int Watts, double Seconds)> _limits = new();
        private bool _seen, _running;
        private int _watts;
        private double _at;

        /// <param name="watts">The power limit at Play; 0 when none is set, or none can be.</param>
        internal LaunchTiming(int watts) => _watts = Math.Max(0, watts);

        /// <summary>One look at the launch.</summary>
        /// <param name="running">The game has a process now.</param>
        /// <param name="launchers">The launchers this launch started that run now.</param>
        /// <param name="watts">The power limit now; below 0 while one is being written: the last one counts on.</param>
        internal void Look(double at, bool running, IEnumerable<string> launchers, int watts)
        {
            Spend(at);
            if (watts >= 0) _watts = watts;
            if (running != _running)
            {
                Mark(!running ? "game gone" : _seen ? "game again" : "game first seen", at);
                _running = running;
                _seen |= running;
            }
            foreach (var launcher in launchers)
                if (_launchers.Add(launcher)) Mark(launcher, at);
        }

        /// <summary>The whole launch in one line.</summary>
        /// <param name="window">When the game's window came, if it did.</param>
        internal string Summary(double at, LaunchEnd end, double? window)
        {
            Spend(at);
            string ended = end switch
            {
                LaunchEnd.Up => "up after",
                LaunchEnd.Left => "left by the player after",
                LaunchEnd.Failed => "failed after",
                _ => "no game window after",
            };
            var marks = window is double w ? _marks.Append($"window {Seconds(w)}") : _marks;
            string stages = string.Join(", ", marks);
            string limits = _limits.All(l => l.Watts == 0) ? "no power limit set"
                : string.Join(", ", _limits.Select(l => (l.Watts == 0 ? "no limit" : $"{l.Watts} W") + $" for {Math.Round(l.Seconds):0} s"));
            return $"{ended} {Seconds(at)} s: {(stages.Length > 0 ? stages : "nothing seen")}; {limits}";
        }

        private void Mark(string what, double at)
        {
            if (_marks.Count < MaxMarks) _marks.Add($"{what} {Seconds(at)}");
        }

        /// <summary>The time since the last look went by at the limit seen then.</summary>
        private void Spend(double at)
        {
            double seconds = Math.Max(0, at - _at);
            _at = Math.Max(_at, at);
            int i = _limits.FindIndex(l => l.Watts == _watts);
            if (i < 0) _limits.Add((_watts, seconds));
            else _limits[i] = (_watts, _limits[i].Seconds + seconds);
        }

        private static string Seconds(double at) => at.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    }
}
