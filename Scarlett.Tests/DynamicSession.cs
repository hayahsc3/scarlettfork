using Scarlett.Services.Power;
using System;
using System.Collections.Generic;

namespace Scarlett.Tests
{
    /// <summary>
    /// A game played on a device, in steps of a tenth of a second, for the dips a player sees between two decisions
    /// (DynamicReplay's half-second slots are too coarse for them). Free is what each limit could give at a time; the
    /// game is held at Cap (0: not held).
    /// </summary>
    internal sealed class SessionGame
    {
        internal required Func<double, int, double> Free { get; init; }
        internal double Cap { get; init; }
        /// <summary>The GPU reading at a time, for what is shown and what could be (null: by load, 100 × shown ÷ could).</summary>
        internal Func<double, double, double, double>? Gpu { get; init; }
        /// <summary>Nothing is presented at these times (a loading screen).</summary>
        internal Func<double, bool>? Dark { get; init; }
        /// <summary>One reading's own wobble, a share of the rate, while the cap does not hold it.</summary>
        internal double Noise { get; init; } = 0.02;
    }

    /// <summary>
    /// How a device answers: a write is in force Force seconds after the call, a higher limit shows in the frame rate Up
    /// seconds later and a lower one Down seconds later (the chip's averaging lets it run on for a while).
    /// </summary>
    internal readonly record struct SessionDevice(double Force, double Up, double Down, double Response)
    {
        /// <summary>
        /// Legion Go 2, from the log of 2026-12-23: in force after 0.8–1.2 s. 10 to 14 W read 18.6, 20.8, 25.3 and 30.7 fps
        /// at half-second steps (one-second means: a step at about 1 s). 12 to 11 W held 30 for 2 s, then 29.6, 27.4, 26.7.
        /// </summary>
        internal static readonly SessionDevice Go2 = new(0.9, 0.1, 1.1, DynamicPower.DefaultResponseSeconds);
        /// <summary>An Ally: a write takes milliseconds. How long its chip runs on after a lowering was not measured; half a second is assumed.</summary>
        internal static readonly SessionDevice Ally = new(0.05, 0.1, 0.5, 1.25);
    }

    /// <summary>What a session was like.</summary>
    internal sealed class SessionResult
    {
        internal double Seconds;
        /// <summary>Share of the time (%) with the frame rate over a second under the target − 1 fps, and under 90 % of it.</summary>
        internal double Under, FarUnder;
        /// <summary>The lowest frame rate over a second.</summary>
        internal double Lowest = double.PositiveInfinity;
        internal double PerMinute, Watts;
        /// <summary>The mean of the lowest limit that gives the target at each moment (or the most the game can do), known in advance.</summary>
        internal double BestWatts;
        internal int Dips;
        internal readonly List<(double T, int From, int To, double Fps)> Changes = new();
        internal int End;
    }

    internal static class DynamicSession
    {
        /// <summary>The rule: now, the limit, the target, the sample, floor, ceiling, frame limit, whether the reading is settled → the next limit.</summary>
        internal delegate int Rule(double now, int limit, int target, DynamicSample sample, int floor, int ceiling, int frameLimit, bool settled);

        internal static Rule Of(DynamicPower rule, SessionDevice device)
        {
            rule.ResponseSeconds = device.Response;
            return (now, limit, target, sample, floor, ceiling, cap, settled) => rule.Next(now, limit, target, sample, floor, ceiling, cap, settled);
        }

        /// <summary>As DynamicPowerControl asks the rule: a sample every half second, not while a write is on its way.</summary>
        internal static SessionResult Play(SessionGame game, SessionDevice device, Rule rule, int target, int start, double seconds, ulong seed,
            int floor = 5, int ceiling = 35, bool quick = true)
        {
            const double Step = 0.1;
            var noise = new DynamicReplayNoise(seed);
            var result = new SessionResult { Seconds = seconds };
            int chosen = start, felt = start;
            double wroteAt = -10;
            var answers = new Queue<(double At, int Limit)>();
            var last = new List<double>();
            double gpu = 99, gpuAt = -1;
            double watts = 0, best = 0;
            int under = 0, far = 0, counted = 0, total = (int)Math.Round(seconds / Step);
            bool dipping = false;
            for (int k = 0; k < total; k++)
            {
                double t = k * Step;
                while (answers.Count > 0 && t >= answers.Peek().At - 1e-9) felt = answers.Dequeue().Limit;
                bool dark = game.Dark?.Invoke(t) == true;
                double could = game.Free(t, felt);
                bool held = game.Cap > 0 && could >= game.Cap;
                double shown = held ? game.Cap + noise.Between(0.1) : could * (1 + noise.Between(game.Noise * 3));
                last.Add(dark ? 0 : shown);
                if (last.Count > 10) last.RemoveAt(0);
                // The GPU reading is up to 0.8 s old.
                if (t - gpuAt >= 0.8 - 1e-9)
                {
                    gpuAt = t;
                    gpu = dark ? 10 : Math.Clamp(game.Gpu?.Invoke(t, shown, could) ?? 100 * Math.Min(1, shown / could) + noise.Between(2), 0, 100);
                }
                double second = Mean(last, 10);
                watts += chosen;
                double most = game.Free(t, ceiling);
                double want = Math.Min(target, most);
                int lowest = floor;
                while (lowest < ceiling && game.Free(t, lowest) < want - 0.5) lowest++;
                best += lowest;
                if (!dark && !last.Contains(0) && t >= 10)
                {
                    counted++;
                    bool now = second < want - 1;
                    if (now) under++;
                    if (second < want * 0.9) far++;
                    if (now && !dipping) result.Dips++;
                    dipping = now;
                    result.Lowest = Math.Min(result.Lowest, second);
                }
                if (k % 5 != 4 || t < 1 || t - wroteAt < device.Force - 1e-9) continue;
                bool quiet = last.Contains(0);
                var sample = new DynamicSample(quiet ? null : second, gpu, quiet || !quick ? null : Mean(last, 5));
                bool settled = t - wroteAt >= device.Force + 1.25 - 1e-9;
                int next = rule(t, chosen, target, sample, floor, ceiling, (int)game.Cap, settled);
                if (next == chosen) continue;
                result.Changes.Add((t, chosen, next, second));
                answers.Enqueue((t + device.Force + (next > chosen ? device.Up : device.Down), next));
                chosen = next;
                wroteAt = t;
            }
            result.Under = 100.0 * under / Math.Max(1, counted);
            result.FarUnder = 100.0 * far / Math.Max(1, counted);
            result.PerMinute = result.Changes.Count * 60.0 / seconds;
            result.Watts = watts / total;
            result.BestWatts = best / total;
            result.End = chosen;
            return result;
        }

        private static double Mean(List<double> values, int n)
        {
            double sum = 0;
            int from = Math.Max(0, values.Count - n);
            for (int i = from; i < values.Count; i++) sum += values[i];
            return sum / (values.Count - from);
        }
    }

    /// <summary>Games for the sessions, from the log of Black Flag Resynced on a Legion Go 2 (2026-12-23, target 30, held at 30).</summary>
    internal static class SessionGames
    {
        /// <summary>
        /// Fps at 5..18 W in the lighter scene (20:46:20–20:47:49): 11 W gave 26.7–27.2; 12, 13 and 14 W held 30 with the GPU
        /// at 68, 69 and 66 %. Past 14 W is not in the log: a gentle slope.
        /// </summary>
        private static readonly double[] Light = { 3, 4, 6, 9, 14, 20, 27, 43.5, 44, 45.5, 47, 49, 51, 53 };
        /// <summary>
        /// And in the heavier one (20:45:51–20:46:11): 10 W gave 18.3, 11 W 26, 12 W 27.5–28.7, 13 W 30 at 99 %, 14 W 30 at 89 %.
        /// </summary>
        private static readonly double[] Heavy = { 3, 4, 6, 9, 13, 18.5, 26, 28.2, 30.4, 33.7, 36, 38, 40, 42 };

        private static double At(double[] curve, int w, double past) => w <= 18 ? curve[Math.Max(w, 5) - 5] : curve[^1] + past * (w - 18);

        /// <summary>
        /// What a limit gives in a scene: 0 the lighter one of the log, 1 the heavier, between them a mix; under 0 lighter
        /// still and over 1 heavier still (a quarter more or less a point).
        /// </summary>
        internal static double BlackFlag(int w, double scene)
        {
            double s = Math.Clamp(scene, 0, 1);
            double f = At(Light, w, 1.2) * (1 - s) + At(Heavy, w, 1.0) * s;
            return scene > 1 ? f / (1 + 0.25 * (scene - 1)) : scene < 0 ? f * (1 - 0.25 * scene) : f;
        }

        /// <summary>The scenes of the logged two minutes, over again: heavy to 25 s, light to 118 s, between them to the end.</summary>
        internal static double LoggedScene(double t)
        {
            t %= 150;
            return t < 25 ? 1 : t < 30 ? 1 - (t - 25) / 5 : t < 118 ? 0 : t < 124 ? (t - 118) / 6 * 0.6 : 0.6;
        }

        /// <summary>
        /// How light the scene was each half second from 20:44:17 to 20:45:52 of the same log: what the game gave (held at 30:
        /// 30 over the GPU load) over what the heavier curve gives at the limit then felt. A dip to a third, a light walk with
        /// the limit going from 13 to 8 W, and at 80 s a scene that gets half as heavy again in ten seconds, where raises were
        /// taken back at 26.7 and 24.3 fps.
        /// </summary>
        private static readonly double[] Lightness =
        {
            2.60, 2.60, 2.60, 1.82, 2.02, 1.81, 1.26, 1.53, 1.76, 1.61, 1.33, 1.26, 1.49, 1.39, 1.69, 1.80, 1.66, 1.71, 1.82,
            1.88, 0.97, 1.05, 1.11, 1.12, 1.10, 1.14, 1.17, 0.76, 0.82, 0.86, 0.86, 0.86, 0.89, 0.98, 1.10, 0.86, 0.86, 1.07,
            1.07, 1.07, 1.07, 1.07, 1.07, 1.07, 1.07, 1.07, 0.94, 0.90, 0.89, 1.16, 1.16, 1.16, 0.98, 0.98, 0.98, 1.30, 1.30,
            1.30, 1.30, 1.30, 1.30, 1.30, 1.30, 1.30, 1.31, 1.31, 1.31, 1.31, 1.31, 1.31, 1.31, 1.31, 0.87, 0.93, 0.95, 1.39,
            0.95, 0.89, 0.93, 1.39, 1.05, 1.03, 1.01, 1.01, 1.03, 1.10, 1.02, 1.02, 0.89, 0.90, 1.62, 1.62, 1.62, 1.62, 1.62,
            1.62, 1.62, 1.79, 1.93, 1.93, 1.93, 1.93, 1.93, 1.93, 1.87, 2.02, 2.02, 2.02, 2.02, 2.02, 2.02, 2.02, 2.60, 2.60,
            2.60, 2.60, 2.60, 2.60, 1.67, 2.38, 2.28, 2.24, 2.21, 2.08, 1.84, 1.74, 2.52, 2.40, 2.23, 2.30, 2.60, 2.60, 2.15,
            2.25, 2.14, 2.09, 2.13, 2.12, 2.11, 2.10, 2.14, 2.26, 2.38, 1.67, 1.67, 1.67, 1.67, 1.67, 1.67, 1.67, 2.03, 2.03,
            2.03, 2.03, 2.03, 2.03, 2.03, 1.40, 1.40, 1.33, 1.35, 1.41, 1.08, 1.09, 1.08, 1.05, 0.98, 0.97, 0.99, 0.96, 0.93,
            1.28, 1.25, 1.19, 1.14, 1.23, 0.89, 0.91, 0.91, 0.89, 0.86, 0.86, 0.89, 0.85, 0.77, 1.13, 1.10, 0.99, 0.99, 0.99,
        };

        /// <summary>Those 95 seconds over and over.</summary>
        internal static SessionGame LoggedBefore() => new()
        {
            Free = (t, w) => At(Heavy, w, 1.0) * Lightness[(int)(t % 95 * 2 + 1e-6)],
            Cap = 30,
        };

        internal static SessionGame Logged(double cap = 30) => new() { Free = (t, w) => BlackFlag(w, LoggedScene(t)), Cap = cap };

        /// <summary>
        /// Playing on: a new scene every 8–40 s, between a quarter lighter than the log's light one and a third heavier than
        /// its heavy one, reached within 0.5–6 s.
        /// </summary>
        internal static double[] Roaming(ulong seed, double seconds)
        {
            var noise = new DynamicReplayNoise(seed ^ 0x9E37UL);
            var scene = new double[(int)(seconds * 10) + 1];
            double at = noise.NextDouble(), aim = at, rate = 0;
            double next = 0;
            for (int i = 0; i < scene.Length; i++)
            {
                if (i * 0.1 >= next)
                {
                    aim = -1 + 3.2 * noise.NextDouble();
                    rate = Math.Abs(aim - at) / (0.5 + 5.5 * noise.NextDouble()) * 0.1;
                    next = i * 0.1 + 8 + 32 * noise.NextDouble();
                }
                at = at < aim ? Math.Min(aim, at + rate) : Math.Max(aim, at - rate);
                scene[i] = at;
            }
            return scene;
        }

        internal static SessionGame Roam(ulong seed, double seconds, double cap = 30)
        {
            var scene = Roaming(seed, seconds);
            return new SessionGame { Free = (t, w) => BlackFlag(w, scene[Math.Min((int)(t * 10), scene.Length - 1)]), Cap = cap };
        }

        /// <summary>
        /// Walking into heavier and heavier scenes and back out: 15 s light, 12 s getting heavier, 20 s there, 8 s back. A
        /// raise made on the way in is outrun by the scene, as before the log's 12 → 10 W at 24.3 fps.
        /// </summary>
        internal static SessionGame IntoHeavier(double most = 2) => new()
        {
            Free = (t, w) => BlackFlag(w, (t % 55) is var at && at < 15 ? 0 : at < 27 ? most * (at - 15) / 12 : at < 47 ? most : most * (55 - at) / 8),
            Cap = 30,
        };

        /// <summary>
        /// Every two minutes: 80 s of roaming, 12 s of loading (nothing presented for 5 s, then a black screen with a
        /// spinner), 28 s of a menu with next to nothing to draw.
        /// </summary>
        internal static SessionGame LoadingAndMenus(ulong seed, double seconds)
        {
            var scene = Roaming(seed, seconds);
            return new SessionGame
            {
                Free = (t, w) => t % 120 is var at && at >= 80 ? 25.0 * Math.Max(1, w - 3) : BlackFlag(w, scene[Math.Min((int)(t * 10), scene.Length - 1)]),
                Dark = t => t % 120 is >= 80 and < 85,
                Cap = 30,
            };
        }

        /// <summary>The same scenes asked for more than they give at any limit.</summary>
        internal static SessionGame OutOfReach(ulong seed, double seconds)
        {
            var scene = Roaming(seed, seconds);
            return new SessionGame { Free = (t, w) => Math.Min(BlackFlag(w, scene[Math.Min((int)(t * 10), scene.Length - 1)]), 42), Cap = 60 };
        }

        /// <summary>Held back by the CPU at 26 fps from 10 W up, the GPU a quarter busy (Schedule I on the Go 2).</summary>
        internal static SessionGame CpuBound(ulong seed, double seconds)
        {
            var scene = Roaming(seed, seconds);
            return new SessionGame
            {
                Free = (t, w) => (w >= 10 ? 26 : 26 - 3.5 * (10 - w)) * (1 - 0.04 * scene[Math.Min((int)(t * 10), scene.Length - 1)]),
                Gpu = (_, _, _) => 27,
                Cap = 30,
            };
        }

        /// <summary>
        /// An Ally at 60 held at 60 (Forza's curve of DynamicReplay, 10 % lighter to 15 % heavier), the GPU busy whatever the
        /// watts, as its log had it.
        /// </summary>
        internal static SessionGame Ally(ulong seed, double seconds, bool gpuTells)
        {
            var scene = Roaming(seed, seconds);
            return new SessionGame
            {
                Free = (t, w) => (DynamicReplayPlants.AllyCan(w) + Math.Max(0, w - 25)) * (1.02 - 0.08 * scene[Math.Min((int)(t * 10), scene.Length - 1)]),
                Gpu = gpuTells ? null : (_, _, _) => 98,
                Cap = 50,
            };
        }
    }
}
