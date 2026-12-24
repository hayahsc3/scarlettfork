using Scarlett.Services.Sleep;
using System;
using Xunit;
using R = Scarlett.Services.Sleep.IdleSleepRules;

namespace Scarlett.Tests
{
    public sealed class IdleSleepTests
    {
        private static readonly TimeSpan Look = TimeSpan.FromSeconds(5);

        // ── The setting ──

        [Fact]
        public void NothingSavedIsTenMinutesOnBatteryAndThirtyPluggedIn()
        {
            Assert.Equal(10, R.MinutesFor(null, battery: true));
            Assert.Equal(30, R.MinutesFor(null, battery: false));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(-5, 0)]
        [InlineData(5, 5)]
        [InlineData(10, 10)]
        [InlineData(15, 15)]
        [InlineData(30, 30)]
        [InlineData(60, 60)]
        public void SavedChoicesStay(int saved, int expected) =>
            Assert.Equal(expected, R.MinutesFor(saved, battery: true));

        [Theory]
        [InlineData(1, 5)]
        [InlineData(7, 5)]
        [InlineData(8, 10)]
        [InlineData(20, 15)]
        [InlineData(25, 30)]
        [InlineData(45, 30)]
        [InlineData(50, 60)]
        [InlineData(600, 60)]
        public void UnknownValuesSnapToTheNearestTime(int saved, int expected) =>
            Assert.Equal(expected, R.MinutesFor(saved, battery: false));

        [Fact]
        public void OffOrEnhancedSleepOffHasNoLimit()
        {
            Assert.Null(R.Limit(enhancedSleep: true, minutes: 0));
            Assert.Null(R.Limit(enhancedSleep: false, minutes: 10));
            Assert.Equal(TimeSpan.FromMinutes(10), R.Limit(enhancedSleep: true, minutes: 10));
        }

        // ── When the notice starts ──

        [Fact]
        public void NoticeStartsThirtySecondsBeforeTheLimit()
        {
            var limit = R.Limit(true, 10);
            Assert.Equal(IdleSleepStep.Wait, R.Decide(limit, TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(29), false, false));
            Assert.Equal(IdleSleepStep.Warn, R.Decide(limit, TimeSpan.FromMinutes(9) + TimeSpan.FromSeconds(30), false, false));
        }

        [Fact]
        public void ALateLookStillWarnsFirst() =>
            Assert.Equal(IdleSleepStep.Warn, R.Decide(R.Limit(true, 5), TimeSpan.FromMinutes(20), false, false));

        [Fact]
        public void NothingWhileOff() =>
            Assert.Equal(IdleSleepStep.Wait, R.Decide(R.Limit(true, 0), TimeSpan.FromHours(3), false, false));

        [Fact]
        public void NothingWhileASleepFlowRuns() =>
            Assert.Equal(IdleSleepStep.Wait, R.Decide(R.Limit(true, 5), TimeSpan.FromHours(1), flowActive: true, displayHolds: false));

        [Fact]
        public void AScreenRequestHoldsItOff() =>
            Assert.Equal(IdleSleepStep.Held, R.Decide(R.Limit(true, 5), TimeSpan.FromHours(1), false, displayHolds: true));

        [Fact]
        public void LimitsDifferByPowerSource()
        {
            var idle = TimeSpan.FromMinutes(12);
            Assert.Equal(IdleSleepStep.Warn, R.Decide(R.Limit(true, R.MinutesFor(null, battery: true)), idle, false, false));
            Assert.Equal(IdleSleepStep.Wait, R.Decide(R.Limit(true, R.MinutesFor(null, battery: false)), idle, false, false));
        }

        // ── What keeps the device awake ──

        [Fact]
        public void AVideoKeepsItAwakeWithoutAGame() =>
            Assert.True(R.DisplayRequestHolds(displayRequired: true, gameRunning: false, scarlettHoldsOne: false));

        [Fact]
        public void WhileAGameRunsOnlyInputCounts() =>
            Assert.False(R.DisplayRequestHolds(displayRequired: true, gameRunning: true, scarlettHoldsOne: false));

        [Fact]
        public void ScarlettsOwnRequestDoesntCount() =>
            Assert.False(R.DisplayRequestHolds(displayRequired: true, gameRunning: false, scarlettHoldsOne: true));

        [Fact]
        public void NoRequestNothingHeld() =>
            Assert.False(R.DisplayRequestHolds(displayRequired: false, gameRunning: false, scarlettHoldsOne: false));

        [Theory]
        [InlineData(false, true, true)]
        [InlineData(false, false, false)] // nothing to download, or all of it paused
        [InlineData(true, true, false)]   // an Ally or a Legion Go: download mode looks after it
        public void AWorkingDownloadKeepsItAwakeWhereThereIsNoDownloadMode(bool ownsButton, bool working, bool holds) =>
            Assert.Equal(holds, R.DownloadsHold(ownsButton, working));

        // ── Wakes ──

        [Fact]
        public void AnOrdinaryLookIsNoWake() =>
            Assert.False(R.IsWake(TimeSpan.FromSeconds(5.2), TimeSpan.FromSeconds(5.1), Look));

        [Fact]
        public void AJumpInWallTimeIsAWake() =>
            Assert.True(R.IsWake(TimeSpan.FromMinutes(40), TimeSpan.FromSeconds(5), Look));

        [Fact]
        public void AJumpInTheStopwatchIsAWake() =>
            Assert.True(R.IsWake(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(40), Look));

        [Fact]
        public void TheIdleTimeCountsFromTheWakeNotFromTheLastInput()
        {
            long lastInput = 1_000, wokeAt = 50_000;
            Assert.Equal(wokeAt, R.CountFrom(lastInput, wokeAt));
            Assert.Equal(60_000, R.CountFrom(60_000, wokeAt));
            Assert.Equal(wokeAt, R.CountFrom(0, wokeAt));
        }

        [Fact]
        public void RightAfterAWakeNothingHappens()
        {
            // The last input was an hour before the sleep; the device woke 10 s ago.
            var idleSinceWake = TimeSpan.FromSeconds(10);
            Assert.Equal(IdleSleepStep.Wait, R.Decide(R.Limit(true, 5), idleSinceWake, false, false));
        }

        // ── The countdown ──

        [Theory]
        [InlineData(0, 30)]
        [InlineData(0.2, 30)]
        [InlineData(1, 29)]
        [InlineData(29.5, 1)]
        [InlineData(30, 0)]
        [InlineData(45, 0)]
        public void TheNoticeCountsDown(double seconds, int shown) =>
            Assert.Equal(shown, R.SecondsLeft(TimeSpan.FromSeconds(seconds)));

        // ── Windows' own timers ──

        [Fact]
        public void WindowsScreenOffFirstIsNoted() =>
            Assert.Equal((WindowsTimer.ScreenOff, 900u), R.WindowsFirst(30, screenOffSeconds: 900, sleepSeconds: 0));

        [Fact]
        public void WindowsSleepFirstIsNoted() =>
            Assert.Equal((WindowsTimer.Sleep, 600u), R.WindowsFirst(30, screenOffSeconds: 0, sleepSeconds: 600));

        [Fact]
        public void TheEarlierWindowsTimerIsNoted() =>
            Assert.Equal((WindowsTimer.Sleep, 300u), R.WindowsFirst(30, screenOffSeconds: 900, sleepSeconds: 300));

        [Fact]
        public void NeverOrLaterWindowsTimersArentNoted()
        {
            Assert.Equal(WindowsTimer.None, R.WindowsFirst(10, 0, 0).Timer);
            Assert.Equal(WindowsTimer.None, R.WindowsFirst(10, 600, 1800).Timer);
            Assert.Equal(WindowsTimer.None, R.WindowsFirst(0, 60, 60).Timer);
        }
    }
}
