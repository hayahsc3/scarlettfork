using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static Scarlett.Tests.SessionGames;

namespace Scarlett.Tests
{
    /// <summary>
    /// How fast Dynamic answers a falling frame rate and how rarely it causes one, against sessions made from the log of
    /// Black Flag Resynced on a Legion Go 2 (DynamicSession.cs). The figures "before" are the rule of 0.2.8.78 on the same
    /// sessions.
    /// </summary>
    public class DynamicResponseTests
    {
        private static DynamicPower Go2Rule() => new() { ResponseSeconds = DynamicPower.DefaultResponseSeconds };

        /// <summary>30 fps held at a limit from 1 s to 8 s with no room on the GPU, so the rule knows the scene.</summary>
        private static double Held(DynamicPower rule, int limit)
        {
            double t = 1;
            for (; t < 8; t += 0.5) Assert.Equal(limit, rule.Next(t, limit, 30, new DynamicSample(30.0, t < 4 ? 95 : 88, 30.0), 5, 35, 30));
            return t;
        }

        /// <summary>30 fps held at 12 W with the GPU at 68 %, called every half second until the rule tries 11 W. Returns when.</summary>
        private static double UntilTheTrial(DynamicPower rule, double from = 1)
        {
            if (from <= 1) from = Held(rule, 12);
            for (double t = from; t < from + 400; t += 0.5)
                if (rule.Next(t, 12, 30, new DynamicSample(30.0, 68, 30.0), 5, 35, 30) is var next && next != 12)
                {
                    Assert.Equal(11, next);
                    return t;
                }
            Assert.Fail("11 W was never tried");
            return 0;
        }

        [Fact]
        public void AFallAfterAStepDownIsGivenBackAtTheReadingThatShowsIt()
        {
            // The log's readings after 12 → 11 W (20:46:41): 30 for two seconds, then 29.6, 27.4, 26.7. The old rule went
            // back up at 3.6 s, its first look.
            var rule = Go2Rule();
            double at = UntilTheTrial(rule);
            var after = new (double T, double Fps, double Quick)[] { (1.0, 30, 30), (1.5, 30, 30), (2.0, 30, 30), (2.6, 28.6, 27.4) };
            foreach (var (t, fps, quick) in after)
                Assert.Equal(t < 2.6 ? 11 : 12, rule.Next(at + t, 11, 30, new DynamicSample(fps, 99, quick), 5, 35, 30, settled: t >= 2.15));
            Assert.Equal("fell after the step down", rule.Why);
        }

        [Fact]
        public void ALimitThatFailedIsLeftAloneForAMinuteThenLonger()
        {
            var rule = Go2Rule();
            double now = 1;
            var waits = new List<double>();
            for (int i = 0; i < 4; i++)
            {
                double at = UntilTheTrial(rule, now);
                if (i > 0) waits.Add(at - now);
                now = at + 2.5;
                Assert.Equal(12, rule.Next(now, 11, 30, new DynamicSample(27.0, 99, 27.0), 5, 35, 30));
            }
            Assert.True(waits[0] >= 60, $"tried again after {waits[0]} s");
            Assert.True(waits[1] >= 120, $"then after {waits[1]} s");
            Assert.True(waits[2] >= 240, $"then after {waits[2]} s");
        }

        [Fact]
        public void AHitchIsNotAFall()
        {
            // One long frame takes the last second to 27.5 fps, for two readings; the half second without its longest
            // frame still reads 30.
            var rule = Go2Rule();
            double t = Held(rule, 12);
            foreach (double fps in new[] { 27.5, 27.5, 30.0, 30.0 })
            {
                Assert.Equal(12, rule.Next(t, 12, 30, new DynamicSample(fps, 88, 30.0), 5, 35, 30));
                t += 0.5;
            }
        }

        [Fact]
        public void ARaiseTheSceneOutranIsNotTakenBack()
        {
            // 30 at 10 W, then the scene gets heavier: 27, and 24.3 whatever the next watts give. Judged against the ten
            // seconds before it the raise seems to have cost frames. The old rule took it back at 24.3 fps, under the
            // target, as in the log (12 → 10 W at 20:45:47), and the rate fell to 18.3.
            foreach (bool quick in new[] { true, false })
            {
                var rule = Go2Rule();
                int limit = 10;
                double t = Held(rule, limit);
                for (int i = 0; i < 20; i++, t += 0.5)
                {
                    double fps = i < 3 ? 27.0 : 24.3;
                    int next = rule.Next(t, limit, 30, new DynamicSample(fps, 99, quick ? fps : null), 5, 35, 30);
                    Assert.True(next >= limit, $"{limit} → {next} W at {fps} fps");
                    limit = next;
                }
                Assert.True(limit >= 12, $"ends at {limit} W");
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheLoggedRaisesOf204537AreNotTakenBack(bool quick)
        {
            // The log's readings from 20:45:31 on, half a second apart: 30 at 10 W, then a scene getting heavier. The old
            // rule went 10 → 11 → 10 → 12 → 10 W ("more watts don't raise it past 28 fps") and the rate fell to 18.3;
            // 14 W held 30 a few seconds later. The readings are played whatever the rule does, so its extra watts show
            // nothing here: even then it may not go down.
            var readings = new (double Fps, double Gpu)[]
            {
                (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95), (30.0, 95),
                (25.9, 80), (24.1, 80), (25.4, 99), (26.4, 99), (28.6, 99), (28.1, 99), (28.1, 99), (26.7, 99),
                (24.6, 99), (25.5, 100), (26.1, 100), (24.3, 100), (23.9, 100), (23.3, 100), (22.9, 100),
                (20.9, 100), (21.2, 96), (24.6, 96), (25.4, 96), (25.8, 96), (25.3, 96), (24.3, 96),
            };
            var rule = Go2Rule();
            int limit = 10;
            double t = 1, moved = -10;
            foreach (var (fps, gpu) in readings)
            {
                t += 0.5;
                // Not asked while a write is on its way.
                if (t - moved < 1) continue;
                int next = rule.Next(t, limit, 30, new DynamicSample(fps, gpu, quick ? fps : null), 5, 35, 30, settled: t - moved >= 2.15);
                Assert.True(next >= limit, $"{limit} → {next} W at {fps} fps, {t - 1:F1} s in: {rule.Why}");
                if (next != limit) moved = t;
                limit = next;
            }
            Assert.True(limit >= 14, $"ends at {limit} W");
        }

        [Fact]
        public void AFullGpuAtTheTargetIsNoRoom()
        {
            // 20:45:14–20:45:18: 30 fps at 9 W with the GPU at 57 %, then 29.3 at 100 %. The old rule went on down to 8 W, and
            // the rate fell to 20.4.
            var rule = Go2Rule();
            double t = Held(rule, 9);
            for (int i = 0; i < 4; i++, t += 0.5) rule.Next(t, 9, 30, new DynamicSample(30.0, 70, 30.0), 5, 35, 30);
            foreach (double fps in new[] { 30.0, 30.0, 29.3, 29.3, 29.3 })
            {
                Assert.True(rule.Next(t, 9, 30, new DynamicSample(fps, 100, fps), 5, 35, 30) >= 9);
                t += 0.5;
            }
        }

        [Fact]
        public void AFallInASteadySceneIsRaisedForOnOneReading()
        {
            var rule = Go2Rule();
            double t = Held(rule, 12);
            int next = rule.Next(t, 12, 30, new DynamicSample(28.4, 99, 26.8), 5, 35, 30);
            Assert.True(next >= 14, $"to {next} W");
            Assert.Equal("falling", rule.Why);
        }

        // ---- whole sessions: ten minutes each, 24 of them ----

        private const double Session = 600;

        private static SessionResult[] Sessions(Func<ulong, SessionGame> game, SessionDevice device, int target, int start)
        {
            var results = new SessionResult[24];
            for (int i = 0; i < results.Length; i++)
            {
                ulong seed = (ulong)i + 1;
                results[i] = DynamicSession.Play(game(seed), device, DynamicSession.Of(new DynamicPower(), device), target, start, Session, seed);
            }
            return results;
        }

        /// <summary>Time under the target (%), limit changes a minute, and watts over the lowest that would do.</summary>
        private static void Within(SessionResult[] results, double under, double perMinute, double wattsOver)
        {
            double u = results.Average(r => r.Under), c = results.Average(r => r.PerMinute), w = results.Average(r => r.Watts - r.BestWatts);
            Assert.True(u <= under && c <= perMinute && w <= wattsOver, $"under target {u:F1} %, {c:F2} changes a minute, {w:F2} W over the best");
        }

        [Fact]
        public void TheLoggedSessionStaysNearItsTarget()
        {
            // Before: 5.3 % of the time under 29 fps, down to 8.9 fps.
            var results = Sessions(_ => Logged(), SessionDevice.Go2, 30, 14);
            Within(results, 3, 2.2, 0.5);
            Assert.True(results.Min(r => r.Lowest) >= 25, $"down to {results.Min(r => r.Lowest):F1} fps");
        }

        [Fact]
        public void TheLoggedMinuteBeforeStaysNearerItsTarget() =>
            // Before: 33.7 % under, with raises taken back at 26.5 and 24.7 fps as in the log. The scene itself swings to a
            // third and back within seconds here, so some of it stays.
            Within(Sessions(_ => LoggedBefore(), SessionDevice.Go2, 30, 9), 17, 10, 1.8);

        [Fact]
        public void PlayingOnStaysNearTheTarget() =>
            // Before: 19.9 % under, 6.9 changes a minute.
            Within(Sessions(s => Roam(s, Session), SessionDevice.Go2, 30, 15), 7, 4.5, 0.6);

        [Fact]
        public void HeavierAndHeavierScenesAreFollowed() =>
            // Before: 39.2 % under, 9.1 changes a minute.
            Within(Sessions(_ => IntoHeavier(), SessionDevice.Go2, 30, 14), 17, 8.5, 0.9);

        [Fact]
        public void LoadingScreensAndMenusDoNotSendItUpAndDown() =>
            // Before: 20.6 % under, 9.7 changes a minute.
            Within(Sessions(s => LoadingAndMenus(s, Session), SessionDevice.Go2, 30, 15), 9, 7.5, 1.3);

        [Fact]
        public void AGameThatCannotReachItsTargetIsNotKeptAtTheHighestLimit() =>
            // The best here is the lowest limit that gives all the game has. Out of reach the rule goes on as before:
            // 37.3 % under, 9.6 changes a minute, 0.8 W over the best.
            Within(Sessions(s => OutOfReach(s, Session), SessionDevice.Go2, 60, 20), 42, 10.5, 1.0);

        [Fact]
        public void TheAllyIsHeldToo() =>
            // Before: 34.8 % under, 8.1 changes a minute.
            Within(Sessions(s => Ally(s, Session, false), SessionDevice.Ally, 50, 25), 13, 7.9, 1.6);
    }
}
