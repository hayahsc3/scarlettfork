using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The parts of sleep that keep looking or listening, when the looks come late or a press isn't an ordinary one.</summary>
    public sealed class SleepWatchersTests
    {
        [Fact]
        public void AHungHelperIsFoundByAWatcherThatRunsSlowly()
        {
            // Every look nearly three times as late as asked, as on a busy device: that is slow, not a sleep in between.
            var watch = new LivenessWatch(TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(1), 0);
            Assert.False(watch.Check(2900));
            Assert.False(watch.Check(5800));
            Assert.True(watch.Check(8700), "the power button would stay with a helper that no longer answers");
        }

        [Fact]
        public void ScarlettStillRestsWhenItsLooksComeLate()
        {
            // The game takes the processor, so the once-a-second look comes every four: still one stay in the game.
            var game = new RestMoment(ScarlettInFront: false, GameInFront: true, DrawnOverGame: false, Asleep: false, Held: false);
            var rules = new RestRules();
            for (long now = 0; now <= 28_000; now += 4_000) Assert.False(rules.Look(now, game));
            Assert.True(rules.Look(32_000, game));
        }

        [Fact]
        public void ALateLookIsNotAWake()
        {
            var look = TimeSpan.FromSeconds(5);
            // Counted as a wake, every hiccup would start the idle time over and the device would never sleep.
            Assert.False(IdleSleepRules.IsWake(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(12), look));
            Assert.True(IdleSleepRules.IsWake(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(25), look));
        }

        [Fact]
        public void WindowsScreenOffIsNamedWhenItComesBeforeWindowsSleep() =>
            Assert.Equal((WindowsTimer.ScreenOff, 300u), IdleSleepRules.WindowsFirst(30, screenOffSeconds: 300, sleepSeconds: 900));

        [Fact]
        public void AfterALongFirstPressTheNextPressIsWhole()
        {
            static List<OwnershipCommand> Commands(IReadOnlyList<OwnershipAction> actions) =>
                actions.Where(a => a.Command != OwnershipCommand.Log).Select(a => a.Command).ToList();

            var owner = new PowerButtonOwnership(trusted: false, ignoreHid: false, PowerButtonSource.None);
            owner.Start(0);
            owner.TraceStarted(10);
            // The press that proves the button can be heard was still Windows' own; the player held it for five seconds.
            Assert.Contains(OwnershipCommand.TakePlans, Commands(owner.Hid(PowerButtonOwnership.HidEdge.Down, 0, false, 1_000)));
            Assert.Empty(Commands(owner.Hid(PowerButtonOwnership.HidEdge.LongHold, 5_000, false, 6_000)));
            // Its end is over and done with: the next press has both its halves, or the device wouldn't sleep.
            Assert.Equal(new[] { OwnershipCommand.ForwardDown }, Commands(owner.Hid(PowerButtonOwnership.HidEdge.Down, 0, false, 20_000)));
            Assert.Equal(new[] { OwnershipCommand.ForwardRelease }, Commands(owner.Hid(PowerButtonOwnership.HidEdge.Up, 100, false, 20_100)));
        }
    }
}
