using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static Scarlett.Tests.SessionGames;

namespace Scarlett.Tests
{
    /// <summary>
    /// Dynamic after a game is resumed (Quick Resume, sleep): no raise while the game wakes up and the GPU has room, and a
    /// start from the last limit that held the target. From the log of Black Flag Resynced on a Legion Go 2 (0.2.8.79,
    /// 2026-12-23 from 22:43:58, target 30).
    /// </summary>
    public class DynamicResumeTests
    {
        private const double Waking = 10;

        /// <summary>The session's rule with the game waking up for the first ten seconds, as DynamicPowerControl tells it.</summary>
        private static DynamicSession.Rule Resumed(SessionDevice device, List<double>? heldBack = null)
        {
            var rule = new DynamicPower { ResponseSeconds = device.Response };
            return (now, limit, target, sample, floor, ceiling, cap, settled) =>
            {
                int next = rule.Next(now, limit, target, sample, floor, ceiling, cap, settled, waking: now < Waking);
                if (rule.HeldBack) heldBack?.Add(now);
                return next;
            };
        }

        /// <summary>
        /// The log's first 65 seconds: stutters at 4 and 8 s with the GPU at 71 and 66 %, a scene that needs 13 W from 33 s
        /// on, and two stutters of the game's own at 45 and 55 s (the GPU at 48 % in the second).
        /// </summary>
        private static SessionGame LoggedResume() => new()
        {
            Free = (t, w) => Stutter(t) ?? BlackFlag(w, t < 33 ? 0 : 1),
            Gpu = (t, shown, could) => Stutter(t) != null ? (t > 50 ? 48 : 68) : t < 33 ? 69 : Math.Min(99, 100 * shown / could),
            Cap = 30,
        };

        private static double? Stutter(double t) => t switch
        {
            >= 3.8 and < 4.8 => 21,
            >= 7.8 and < 8.8 => 20,
            >= 45.0 and < 45.4 => 5,
            >= 54.6 and < 55.6 => 12,
            _ => null,
        };

        [Fact]
        public void TheLoggedResumeIsNotRaisedWhileTheGameWakesUp()
        {
            foreach (int start in new[] { 24, 13 })
                for (ulong seed = 1; seed <= 12; seed++)
                {
                    var held = new List<double>();
                    var woke = DynamicSession.Play(LoggedResume(), SessionDevice.Go2, Resumed(SessionDevice.Go2, held), 30, start, 65, seed);
                    string moves = string.Join(", ", woke.Changes.Select(c => $"{c.T:F1} s {c.From} → {c.To}"));
                    Assert.True(held.Count > 0, "no reading was held back");
                    // 22:44:31: the first raise the log needed.
                    Assert.DoesNotContain(woke.Changes, c => c.T < 33 && c.To > start);
                    Assert.True(woke.Changes.Where(c => c.T < Waking).All(c => c.To < c.From), $"from {start} W, seed {seed}: {moves}");
                    // The heavier scene still gets what it needs.
                    int then = woke.Changes.LastOrDefault(c => c.T < 44, (0, start, start, 0)).To;
                    Assert.True(then >= 13, $"from {start} W, seed {seed}: {moves}");

                    // Told nothing of the resume, the rule raises for the stutters, as in the log (24 → 26 → 29 W).
                    var asBefore = DynamicSession.Play(LoggedResume(), SessionDevice.Go2, DynamicSession.Of(new DynamicPower(), SessionDevice.Go2), 30, start, 65, seed);
                    Assert.Contains(asBefore.Changes, c => c.T < Waking && c.To > c.From);
                }
        }

        [Fact]
        public void TheLogsReadingsAreHeldBackAndTheTimeIsNoLonger()
        {
            // 23.1 fps at 71 %, as at 22:44:03.
            var rule = new DynamicPower { ResponseSeconds = DynamicPower.DefaultResponseSeconds };
            double t = 2;
            for (; t < Waking; t += 0.5)
            {
                Assert.Equal(24, rule.Next(t, 24, 30, new DynamicSample(23.1, 71, 23.1), 5, 35, 30, waking: true));
                Assert.True(rule.HeldBack);
            }
            // Still short when the ten seconds are over: raised for as ever, at once.
            Assert.True(rule.Next(t, 24, 30, new DynamicSample(23.1, 71, 23.1), 5, 35, 30) > 24);
            Assert.False(rule.HeldBack);
        }

        [Theory]
        [InlineData(99.0)]
        [InlineData(85.0)]
        [InlineData(null)]
        public void AGpuWithoutRoomOrWithoutAReadingIsRaisedForAsEver(double? gpu)
        {
            var woke = new DynamicPower { ResponseSeconds = DynamicPower.DefaultResponseSeconds };
            var before = new DynamicPower { ResponseSeconds = DynamicPower.DefaultResponseSeconds };
            int a = 13, b = 13, most = 13;
            for (double t = 2; t < Waking; t += 0.5)
            {
                a = woke.Next(t, a, 30, new DynamicSample(22, gpu, 22), 5, 35, 30, waking: true);
                b = before.Next(t, b, 30, new DynamicSample(22, gpu, 22), 5, 35, 30);
                Assert.Equal(b, a);
                most = Math.Max(most, a);
            }
            // (Taken back later: these readings stay at 22 whatever the watts.)
            Assert.True(most > 13, "never raised");
        }

        [Fact]
        public void AResumeIntoASceneThatIsTooHeavyRecoversAsFast()
        {
            // The limit that held was for a lighter scene: 13 W gives 24 fps here, the GPU full.
            var heavy = new SessionGame { Free = (t, w) => BlackFlag(w, 2), Gpu = (_, _, _) => 99, Cap = 30 };
            for (ulong seed = 1; seed <= 12; seed++)
            {
                var woke = DynamicSession.Play(heavy, SessionDevice.Go2, Resumed(SessionDevice.Go2), 30, 13, 60, seed);
                var before = DynamicSession.Play(heavy, SessionDevice.Go2, DynamicSession.Of(new DynamicPower(), SessionDevice.Go2), 30, 13, 60, seed);
                Assert.Equal(before.Changes, woke.Changes);
                Assert.True(woke.Changes[0].T < 5 && woke.Changes[0].To > 13);
            }
        }

        [Fact]
        public void PlayingOnAfterAResumeIsAsGoodAsEver()
        {
            // As DynamicResponseTests.PlayingOnStaysNearTheTarget, which allows the same.
            var results = Enumerable.Range(1, 24).Select(i =>
                DynamicSession.Play(Roam((ulong)i, 600), SessionDevice.Go2, Resumed(SessionDevice.Go2), 30, 15, 600, (ulong)i)).ToArray();
            double under = results.Average(r => r.Under), moves = results.Average(r => r.PerMinute), over = results.Average(r => r.Watts - r.BestWatts);
            Assert.True(under <= 7 && moves <= 4.5 && over <= 0.6, $"under target {under:F1} %, {moves:F2} changes a minute, {over:F2} W over the best");
        }

        // ---- the limit it starts from (ResumeStart) ----

        private const string Game = "steam:1", OnBattery = Game + "|battery", PluggedIn = Game + "|plugged";
        private static readonly DateTime T0 = new(2026, 12, 23, 22, 0, 0, DateTimeKind.Utc);
        private static DateTime At(double seconds) => T0.AddSeconds(seconds);

        /// <summary>A reading every half second at one limit; every <paramref name="lowEvery"/>th is low (0: none).</summary>
        private static double Stand(ResumeStart start, int limit, double from, double seconds, int lowEvery = 0, string game = Game, int target = 30, bool met = true)
        {
            int n = 0;
            double t = from;
            for (; t <= from + seconds + 1e-9; t += 0.5)
            {
                bool low = lowEvery > 0 && ++n % lowEvery == 0;
                start.Sample(game, game + "|battery", target, 24, limit, low, met && !low, At(t));
            }
            return t;
        }

        private static int Resume(ResumeStart start, double at, string game = Game, string profile = OnBattery, int target = 30, int watts = 24)
        {
            start.Resumed(game, At(at));
            var (from, resumed) = start.Begin(game, profile, target, watts, At(at + 0.6));
            Assert.True(resumed);
            return from;
        }

        [Fact]
        public void AResumedGameStartsFromTheLastLimitThatHeld()
        {
            var start = new ResumeStart();
            Assert.Equal((24, false), start.Begin(Game, OnBattery, 30, 24, At(0)));
            Assert.Equal(24, Resume(start, 5)); // nothing held yet
            double t = Stand(start, 13, 10, 35, lowEvery: 4);
            // 14 W for a few seconds, then frozen: 13 is the last that held for half a minute.
            Stand(start, 14, t, 20);
            Assert.Equal(13, Resume(start, 6000));
            // And again after the next freeze, with nothing new learned.
            Assert.Equal(13, Resume(start, 9000));
        }

        [Fact]
        public void ALimitThatDidNotHoldIsNotRemembered()
        {
            var start = new ResumeStart();
            Stand(start, 12, 0, 29);
            Stand(start, 35, 100, 60, lowEvery: 2); // short half of the time
            Stand(start, 35, 200, 60, met: false);
            // A menu in the middle: twenty seconds on either side of it are not half a minute.
            Stand(start, 13, 300, 20);
            Stand(start, 13, 330, 20);
            Assert.Equal(24, Resume(start, 400));
        }

        [Fact]
        public void WhatHeldCountsOnlyForTheSameGameProfileTargetAndSavedLimit()
        {
            var start = new ResumeStart();
            Stand(start, 13, 0, 40);
            Stand(start, 9, 50, 40, game: "steam:2");
            Assert.Equal(24, Resume(start, 100, profile: PluggedIn));
            Assert.Equal(24, Resume(start, 110, target: 40));
            Assert.Equal(20, Resume(start, 120, watts: 20)); // the player set another limit meanwhile
            Assert.Equal(13, Resume(start, 130));
            Assert.Equal(9, Resume(start, 140, game: "steam:2", profile: "steam:2|battery"));
        }

        [Fact]
        public void AGameStartedAnewStartsFromItsOwnLimit()
        {
            var start = new ResumeStart();
            Stand(start, 13, 0, 40);
            Assert.Equal((24, false), start.Begin(Game, OnBattery, 30, 24, At(100)));
            Assert.False(start.Waking(At(102), At(100)));
            // And what held is forgotten with it.
            Assert.Equal(24, Resume(start, 200));
            // Resumed, but in front only minutes later: a start like any other.
            Stand(start, 13, 300, 40);
            start.Resumed(Game, At(400));
            Assert.Equal((24, false), start.Begin(Game, OnBattery, 30, 24, At(500)));
        }

        [Fact]
        public void AGameWakesUpForTenSecondsOnce()
        {
            var start = new ResumeStart();
            Resume(start, 0);
            Assert.True(start.Waking(At(2.5), At(1)));
            Assert.True(start.Waking(At(10.9), At(1)));
            Assert.False(start.Waking(At(11), At(1)));
            // Back from a menu: not again.
            Assert.False(start.Waking(At(21.5), At(20)));
            // A menu opened while it wakes up does not start the time over either.
            Resume(start, 100);
            Assert.True(start.Waking(At(102), At(101)));
            Assert.True(start.Waking(At(110), At(108)));
            Assert.False(start.Waking(At(112), At(108)));
        }
    }
}
