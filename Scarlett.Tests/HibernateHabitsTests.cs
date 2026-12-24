using Scarlett.Services.Sleep;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// What Adaptive hibernate learns from past sleeps, at the edges: how many alike make a habit, which hours count as
    /// "around this time", and which sleeps may say how thirsty standby is. The everyday cases are in HibernatePlannerTests.
    /// </summary>
    public sealed class HibernateHabitsTests
    {
        private static readonly DateTime Now = new(2026, 12, 6, 21, 0, 0, DateTimeKind.Local);

        /// <summary>One sleep a day at this time of day, the oldest first, as the history file keeps them.</summary>
        private static SleepRecord[] Nightly(params double[] minutes) =>
            minutes.Select((m, i) => new SleepRecord { Start = Now.AddDays(i - minutes.Length), Minutes = m, OnBattery = true, WokeOnBattery = true }).ToArray();

        /// <summary>A sleep on battery from one charge to another, in the morning so it says nothing about the evening.</summary>
        private static SleepRecord Drained(int daysAgo, double minutes, double from, double to) => new()
        {
            Start = Now.AddDays(-daysAgo).AddHours(-10), Minutes = minutes, OnBattery = true, WokeOnBattery = true, StartPercent = from, EndPercent = to,
        };

        // ── Habits ──

        [Fact]
        public void ThreeOfFourQuickReturnsAreAHabit()
        {
            // One long night among short breaks: the player still gets the instant wake.
            Assert.Equal(HibernatePlanner.SleepHabit.QuickReturn, HibernatePlanner.Habit(Nightly(10, 10, 480, 10), Now));
            Assert.Equal(HibernatePlanner.SleepHabit.Mixed, HibernatePlanner.Habit(Nightly(10, 480, 480, 10), Now));
        }

        [Fact]
        public void ThreeOfFiveLongSleepsAreAHabit()
        {
            Assert.Equal(HibernatePlanner.SleepHabit.LongAway, HibernatePlanner.Habit(Nightly(480, 10, 480, 10, 480), Now));
            Assert.Equal(HibernatePlanner.SleepHabit.Mixed, HibernatePlanner.Habit(Nightly(480, 10, 480, 10, 45), Now));
        }

        [Theory]
        [InlineData(29.9, "QuickReturn")]
        [InlineData(30.0, "Mixed")]
        [InlineData(59.9, "Mixed")]
        [InlineData(60.0, "LongAway")]
        public void HalfAnHourIsNoLongerQuickAndAnHourIsLong(double minutes, string habit) =>
            Assert.Equal(habit, HibernatePlanner.Habit(Nightly(minutes, minutes, minutes, minutes, minutes), Now).ToString());

        [Theory]
        [InlineData(-90, "LongAway")]
        [InlineData(90, "LongAway")]
        [InlineData(-91, "Unknown")]
        [InlineData(91, "Unknown")]
        public void AnHourAndAHalfEitherWayIsAroundThisTime(int minutesApart, string habit)
        {
            var sleeps = Nightly(480, 480, 480, 480).Select(s => s with { Start = s.Start.AddMinutes(minutesApart) }).ToArray();
            Assert.Equal(habit, HibernatePlanner.Habit(sleeps, Now).ToString());
        }

        // ── Standby's drain ──

        [Fact]
        public void TheDrainFollowsTheLatestSleepsNotTheOldOnes()
        {
            // 5%/h until an update cured it, then 1%/h: hibernate mustn't come early for the old habit's sake.
            var before = Enumerable.Range(0, 25).Select(i => Drained(60 - i, 120, from: 90, to: 80));
            var after = Enumerable.Range(0, 20).Select(i => Drained(25 - i, 120, from: 90, to: 88));
            Assert.Equal(1.0, HibernatePlanner.DrainPerHour(before.Concat(after).ToArray())!.Value, 3);
        }

        [Fact]
        public void ShortNapsDoNotMeasureTheDrain()
        {
            // The battery reports whole percents: a quarter of an hour that shows 1% would read as 4%/h, twelve times over.
            var naps = Enumerable.Range(0, 12).Select(i => Drained(20 - i, 15, from: 80, to: 79)).ToArray();
            Assert.Null(HibernatePlanner.DrainPerHour(naps));
        }

        [Fact]
        public void ABatteryThatReadsHigherAfterASleepDoesNotHideTheDrain()
        {
            var sleeps = new[] { Drained(2, 120, from: 80, to: 78), Drained(1, 120, from: 80, to: 83) };
            Assert.Equal(0.5, HibernatePlanner.DrainPerHour(sleeps)!.Value, 3);
        }

        [Fact]
        public void AThirstyDeviceStillGetsTenMinutesOfStandby()
        {
            // 10%/h: the 1% budget lasts six minutes, so every trip to the kitchen would end in a slow start.
            var thirsty = new[] { Drained(1, 120, from: 90, to: 70) };
            Assert.Equal(10 * 60, HibernatePlanner.Plan("adaptive", Now, true, 80, thirsty)!.Value.TimeoutSeconds);
            // Low on battery it gets half of that.
            Assert.Equal(5 * 60, HibernatePlanner.Plan("adaptive", Now, true, 25, thirsty)!.Value.TimeoutSeconds);
        }
    }
}
