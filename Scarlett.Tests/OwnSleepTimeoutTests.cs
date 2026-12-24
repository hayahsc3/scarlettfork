using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Which hibernate timeout Windows has at each moment of a sleep. Windows counts it down by itself while Scarlett is
    /// frozen, so the wrong one there drains the battery in a bag, and the short one left behind hibernates a device in use.
    /// </summary>
    public sealed class OwnSleepTimeoutTests
    {
        // Standard: 60 s for a sleep Scarlett starts, plugged in too; 5 min on battery for one Windows starts.
        private static readonly HibernatePlan Standard = new(300, 60, true, ""), Adaptive = new(2400, 60, false, "");
        private static readonly HibernateTimes Everyday = new(300, null), Asleep = new(60, 60);

        private readonly OwnSleepTimeout _own = new();
        private HibernateTimes? _windows;
        private long _lastInput;

        // Hibernation decides nothing of this itself, but it does pass the results on (looking again as "awake" when a sleep
        // is over or someone is back, writing what it is told to): that part is played here, and not tested.

        /// <summary>The beat (null), "sleep", "wake", "awake" or "setting" looks at the plans.</summary>
        private void Look(string? why, HibernatePlan plan, bool onBattery = true)
        {
            if (_own.Look(why, onBattery, () => plan).Want is { } want) _windows = want;
        }

        private void Sleep(HibernatePlan plan, bool onBattery = true)
        {
            _own.Begin();
            Look("sleep", plan, onBattery);
        }

        private bool InputSince(long at) => _lastInput > at;

        private void Over(long sleptAt, HibernatePlan plan, bool onBattery = true)
        {
            if (_own.FlowOver(sleptAt, enabled: () => true, InputSince) is OwnSleepTimeout.Over.NeverSlept or OwnSleepTimeout.Over.UserBack)
                Look("awake", plan, onBattery);
        }

        private void Used(HibernatePlan plan, bool onBattery = true)
        {
            if (_own.CheckHeld(InputSince)) Look("awake", plan, onBattery);
        }

        [Fact]
        public void ASleepHasItsOwnTimeoutAndUsingTheDeviceGivesTheEverydayOneBack()
        {
            Look(null, Standard);
            Assert.Equal(Everyday, _windows);
            Sleep(Standard);
            Assert.Equal(Asleep, _windows);
            Look(null, Standard); // a beat gets through while it sleeps
            Assert.Equal(Asleep, _windows);
            _lastInput = 1200; // the press that woke it
            Over(1000, Standard);
            Assert.Equal(Everyday, _windows);
        }

        [Fact]
        public void AWakeNobodyAskedForKeepsTheTimeoutForTheSleepAfterIt()
        {
            _lastInput = 900; // before the sleep
            Sleep(Standard);
            Over(1000, Standard);
            Look("wake", Standard);
            Look(null, Standard);
            Assert.Equal(Asleep, _windows); // Windows goes back to sleep by itself with it
            _lastInput = 5000;
            Used(Standard);
            Assert.Equal(Everyday, _windows);
            Used(Standard); // once
            Assert.False(_own.InForce);
        }

        [Fact]
        public void AChangedSettingIsTakenEvenWhileASleepIsHeld()
        {
            Sleep(Standard);
            Over(1000, Standard);
            Look("setting", new HibernatePlan(2400, 900, false, "")); // a bigger budget, on battery
            Assert.Equal(new HibernateTimes(900, 900), _windows);
        }

        [Theory]
        [InlineData("wake")]
        [InlineData(null)]
        public void ALookDuringASleepNeverChangesTheTimeoutWindowsIsCounting(string? why)
        {
            var asItBegan = new HibernatePlan(1800, 1800, false, "");
            Sleep(asItBegan);
            Over(1000, asItBegan);
            Look(why, Standard); // the plan would be another one by now
            Assert.Equal(new HibernateTimes(1800, 1800), _windows);
        }

        [Fact]
        public void PluggingInDuringASleepThatBeganOnBatteryStillHibernates()
        {
            Sleep(Adaptive, onBattery: true);
            Assert.Equal(new HibernateTimes(60, 60), _windows);
            Look("setting", Adaptive, onBattery: false); // looked at again with the charger in
            Assert.Equal(new HibernateTimes(60, 60), _windows);
            // The next one begins on the charger: plugged in, Adaptive leaves Windows' own value.
            Sleep(Adaptive, onBattery: false);
            Assert.Equal(new HibernateTimes(60, null), _windows);
        }

        [Fact]
        public void ASleepThatNeverHappenedGivesItsTimeoutBackAtOnce()
        {
            Sleep(Standard);
            Over(0, Standard); // download mode was left, or the screen never went off
            Assert.Equal(Everyday, _windows);
        }

        [Fact]
        public void ASecondSleepReplacesOneStillHeld()
        {
            Sleep(Standard);
            Over(1000, Standard);
            Sleep(Standard);
            _lastInput = 1500; // the press that started this second sleep: not someone back from it
            Used(Standard);
            Assert.Equal(Asleep, _windows);
            Assert.False(_own.UserBack());
            Over(2000, Standard);
            Assert.Equal(Asleep, _windows);
        }

        [Fact]
        public void TheFlowEndingTwiceOrWithTheSettingOffHoldsNothing()
        {
            Assert.Equal(OwnSleepTimeout.Over.Nothing, _own.FlowOver(1000, enabled: () => true, InputSince)); // no sleep of Scarlett's
            _own.Begin();
            Assert.Equal(OwnSleepTimeout.Over.Held, _own.FlowOver(1000, enabled: () => true, InputSince));
            Assert.Equal(OwnSleepTimeout.Over.Nothing, _own.FlowOver(0, enabled: () => true, InputSince));
            Assert.True(_own.InForce, "the second end let the held sleep go");
            _own.Clear(); // Hibernate switched off
            Assert.False(_own.InForce);
            Assert.False(_own.CheckHeld(_ => true));
            _own.Begin();
            Assert.Equal(OwnSleepTimeout.Over.NeverSlept, _own.FlowOver(1000, enabled: () => false, InputSince));
            Assert.False(_own.InForce);
        }

        [Fact]
        public void WithoutAPlanNothingIsWrittenAndDuringASleepNoneIsMade()
        {
            Assert.Equal((false, null), Asked(_own.Look(null, onBattery: true, () => null)));
            _own.Begin();
            Assert.Equal((true, null), Asked(_own.Look(null, onBattery: true, () => throw new InvalidOperationException("planned during the sleep"))));
            static (bool, HibernateTimes?) Asked((bool LeaveAlone, HibernatePlan Plan, HibernateTimes? Want) look) => (look.LeaveAlone, look.Want);
        }

        [Fact]
        public void TheSettingIsOnlyAskedForASleepThatHappened()
        {
            Assert.Equal(OwnSleepTimeout.Over.Nothing, _own.FlowOver(1000, () => throw new InvalidOperationException("asked"), InputSince));
            _own.Begin();
            Assert.Equal(OwnSleepTimeout.Over.NeverSlept, _own.FlowOver(0, () => throw new InvalidOperationException("asked"), InputSince));
        }

        // ── What a finished sleep is remembered as ──────────────────

        private static readonly DateTime Start = new(2026, 12, 13, 22, 0, 0);

        private static SleepRecord Remember(double minutes, bool onBattery, HibernateTimes? applied, bool? logged = null) =>
            SleepEvidence.Record(Start, minutes, onBattery, 80, wokeOnBattery: false, 78, applied, logged);

        [Theory]
        [InlineData(true, 1800)]
        [InlineData(false, 60)]
        public void TheTimeoutThatCountedIsTheOneForThePowerSourceTheSleepBeganOn(bool onBattery, int seconds)
        {
            var record = Remember(10, onBattery, new HibernateTimes(1800, 60));
            Assert.Equal(seconds, record.TimeoutSeconds);
            Assert.Equal((onBattery, false, 80.0, 78.0, 10.0), (record.OnBattery, record.WokeOnBattery, record.StartPercent, record.EndPercent, record.Minutes));
            Assert.Equal(Start, record.Start);
        }

        [Fact]
        public void WindowsOwnRecordDecidesAndTheTimeOnlyWithoutIt()
        {
            var half = new HibernateTimes(1800, null);
            Assert.False(Remember(29.9, true, half).Hibernated);
            Assert.True(Remember(30, true, half).Hibernated);
            Assert.False(Remember(300, true, half, logged: false).Hibernated); // it stayed in standby all the same
            Assert.True(Remember(5, true, half, logged: true).Hibernated);
            // No timeout of Scarlett's (plugged in, or nothing written): never guessed.
            Assert.False(Remember(600, false, half).Hibernated);
            Assert.False(Remember(600, true, null).Hibernated);
            Assert.Equal(0, Remember(600, true, null).TimeoutSeconds);
        }

        [Fact]
        public void AWrongGuessWouldChangeWhatAdaptiveLearns()
        {
            // Three hours of standby on battery at 1 %/h, with a 30 min timeout Windows didn't act on.
            var history = new List<SleepRecord>
            {
                SleepEvidence.Record(Start, 180, true, 80, true, 77, new HibernateTimes(1800, null), hibernated: false),
            };
            Assert.Equal(1.0, HibernatePlanner.DrainPerHour(history));
        }
    }
}
