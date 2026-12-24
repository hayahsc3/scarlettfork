using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Scarlett.Services.Power;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class BrightnessHoldTests
    {
        private static readonly Guid Silent = Guid.NewGuid(), Turbo = Guid.NewGuid();

        /// <summary>A screen, and plans whose brightness Windows applies as one becomes active (<see cref="Applies"/>).</summary>
        private sealed class Screen : IPlanBrightnessDevice
        {
            public int? Now = 80;
            public bool Applies = true, Refuses;
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Plans = new() { [Silent] = (80, 80), [Turbo] = (40, 35) };
            public readonly List<string> Said = new();
            public readonly List<int> Set = new();
            public int Reads;
            /// <summary>Happens once, while the screen is being read or set (both block on a real one).</summary>
            public Action? WhileReading, WhileSetting;

            public int? Level()
            {
                Reads++;
                Once(ref WhileReading);
                return Now;
            }
            public void SetLevel(int percent)
            {
                Now = percent;
                Changes++;
                Set.Add(percent);
                Once(ref WhileSetting);
            }
            private static void Once(ref Action? meanwhile)
            {
                var happens = meanwhile;
                meanwhile = null;
                happens?.Invoke();
            }
            public int Changes { get; set; }
            public bool Dark { get; set; }
            public (uint Ac, uint Dc)? Stored(Guid plan) => Plans.TryGetValue(plan, out var stored) ? stored : null;
            public bool Store(Guid plan, uint percent)
            {
                if (Refuses) return false;
                Plans[plan] = (percent, percent);
                return true;
            }
            public void Log(string message) => Said.Add(message);

            public void Activate(Guid plan)
            {
                if (Applies && Plans.TryGetValue(plan, out var stored)) Now = (int)stored.Dc;
            }
        }

        private static BrightnessHold Hold(Screen screen, Action<int>? beforeCheck = null)
        {
            int check = 0;
            return new BrightnessHold(screen, _ => { beforeCheck?.Invoke(check++); return Task.CompletedTask; });
        }

        [Fact]
        public async Task ThePlanTakesTheBrightnessInUse()
        {
            var screen = new Screen();
            await Hold(screen).Keep(Turbo, () => screen.Activate(Turbo));
            Assert.Equal(80, screen.Now);
            Assert.Equal((80u, 80u), screen.Plans[Turbo]);
            Assert.Empty(screen.Set); // it never moved, so nothing had to be put back
            Assert.Contains("had 40% plugged in, 35% on battery", Assert.Single(screen.Said));
        }

        [Fact]
        public async Task ABrightnessThatMovedAnywayIsPutBack()
        {
            var screen = new Screen { Refuses = true };
            await Hold(screen).Keep(Turbo, () => screen.Activate(Turbo));
            Assert.Equal(80, screen.Now);
            Assert.Equal(new[] { 80 }, screen.Set);
            Assert.Contains("went to 35%; put back to 80%", screen.Said.Last());
        }

        [Fact]
        public async Task ALateMoveIsPutBackToo()
        {
            var screen = new Screen { Applies = false };
            await Hold(screen, check => { if (check > 0) screen.Now = 35; }).Keep(Turbo, () => { });
            Assert.Equal(80, screen.Now);
            Assert.Equal(new[] { 80, 80 }, screen.Set);
        }

        [Fact]
        public async Task ADisplaysRoundingIsNotAMove()
        {
            var screen = new Screen { Applies = false };
            await Hold(screen, _ => screen.Now = 80 - BrightnessHold.Tolerance).Keep(Turbo, () => { });
            Assert.Empty(screen.Set);
        }

        [Fact]
        public async Task ABrightnessPickedMeanwhileWins()
        {
            var screen = new Screen { Applies = false };
            await Hold(screen, check => { if (check == 0) screen.SetLevel(60); }).Keep(Turbo, () => { });
            Assert.Equal(60, screen.Now);
            Assert.Equal(new[] { 60 }, screen.Set);
        }

        [Fact]
        public async Task ABrightnessPickedWhileOneIsPutBackWins()
        {
            var screen = new Screen { Refuses = true };
            screen.WhileSetting = () => screen.SetLevel(60);
            await Hold(screen).Keep(Turbo, () => screen.Activate(Turbo));
            Assert.Equal(60, screen.Now);
            Assert.Equal(new[] { 80, 60 }, screen.Set);
        }

        [Fact]
        public async Task GoingDarkWhileTheBrightnessIsReadKeepsItOutOfThePlan()
        {
            var screen = new Screen();
            screen.WhileReading = () => { screen.Dark = true; screen.Now = 0; };
            bool activated = false;
            await Hold(screen).Keep(Turbo, () => activated = true);
            Assert.True(activated);
            Assert.Equal((40u, 35u), screen.Plans[Turbo]);
            Assert.Empty(screen.Set);
        }

        [Fact]
        public async Task TheDarkScreenOfDownloadModeIsNeverKept()
        {
            var screen = new Screen { Now = 0, Dark = true };
            bool activated = false;
            await Hold(screen).Keep(Turbo, () => activated = true);
            Assert.True(activated);
            Assert.Equal((40u, 35u), screen.Plans[Turbo]);
            Assert.Empty(screen.Set);
        }

        [Fact]
        public async Task GoingDarkMeanwhileEndsTheWatch()
        {
            var screen = new Screen { Applies = false };
            await Hold(screen, _ => { screen.Dark = true; screen.Now = 0; }).Keep(Turbo, () => { });
            Assert.Equal(0, screen.Now);
            Assert.Empty(screen.Set);
        }

        [Fact]
        public async Task ADisplayWithoutABrightnessOnlySwitches()
        {
            var screen = new Screen { Now = null };
            bool activated = false;
            await Hold(screen).Keep(Turbo, () => activated = true);
            Assert.True(activated);
            Assert.Equal(1, screen.Reads);
            Assert.Equal((40u, 35u), screen.Plans[Turbo]);
        }

        [Fact]
        public async Task ASwitchRightAfterAnotherKeepsTheFirstOnesBrightness()
        {
            var screen = new Screen { Refuses = true };
            var pause = new TaskCompletionSource();
            var hold = new BrightnessHold(screen, _ => pause.Task);
            var first = hold.Keep(Turbo, () => screen.Activate(Turbo));
            Assert.Equal(35, screen.Now); // the screen has jumped, and the first look is still to come
            var second = hold.Keep(Silent, () => { });
            pause.SetResult();
            await Task.WhenAll(first, second);
            Assert.Equal(80, screen.Now);
        }

        [Fact]
        public async Task AFailedReadNeverStopsTheSwitch()
        {
            bool activated = false;
            await new BrightnessHold(new Broken(), _ => Task.CompletedTask).Keep(Turbo, () => activated = true);
            Assert.True(activated);
        }

        [Fact]
        public void ItIsWatchedForTwoSeconds() =>
            Assert.Equal(TimeSpan.FromSeconds(2), BrightnessHold.Checks.Aggregate(TimeSpan.Zero, (sum, x) => sum + x));

        private sealed class Broken : IPlanBrightnessDevice
        {
            public int? Level() => throw new InvalidOperationException("no display");
            public void SetLevel(int percent) { }
            public int Changes => 0;
            public bool Dark => false;
            public (uint Ac, uint Dc)? Stored(Guid plan) => null;
            public bool Store(Guid plan, uint percent) => false;
            public void Log(string message) { }
        }
    }
}
