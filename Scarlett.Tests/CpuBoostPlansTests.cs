using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// CPU boost lent to a launch (Quick launch) over the player's own choice: the choice is never lost, never mistaken for
    /// the launch's, and the power plans are put right after a Scarlett that ended at any moment in between. 0 is boost off,
    /// 1 Enabled, 2 Aggressive, 4 Efficient aggressive (Windows' numbers), plugged in then on battery.
    /// </summary>
    public sealed class CpuBoostPlansTests
    {
        private static readonly Guid Silent = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Turbo = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private sealed class Ended : Exception { }

        /// <summary>A PC: Windows' plans and the settings file outlive Scarlett, the settings in memory don't.</summary>
        private sealed class Pc
        {
            public readonly Dictionary<Guid, (uint, uint)> Windows = new() { [Silent] = (4, 1), [Turbo] = (2, 2) };
            public ScarlettSettingsData Memory = new();
            public bool Refuses; // Windows doesn't take values
            public int EndsAfter = int.MaxValue; // how many more writes, to a plan or the disk, before Scarlett is gone
            private ScarlettSettingsData _disk = new();

            public CpuBoostPlans Boost => new(Memory, plan => Windows.TryGetValue(plan, out var v) ? v : null,
                (plan, ac, dc) => { Step(); if (!Refuses && Windows.ContainsKey(plan)) Windows[plan] = (ac, dc); },
                () => { Step(); _disk = Copy(Memory); });

            private void Step()
            {
                if (EndsAfter-- <= 0) throw new Ended();
            }

            /// <summary>Scarlett is gone and starts again: only what was on disk is known.</summary>
            public void StartAgain()
            {
                EndsAfter = int.MaxValue;
                Memory = Copy(_disk);
                Boost.TakeBack();
            }

            private static ScarlettSettingsData Copy(ScarlettSettingsData d) => new()
            {
                CpuBoostOff = d.CpuBoostOff, CpuBoostBefore = new(d.CpuBoostBefore), CpuBoostLaunch = new(d.CpuBoostLaunch),
            };
        }

        private static Pc WithBoostOff()
        {
            var pc = new Pc();
            pc.Boost.Choose(Turbo, on: false, lent: false);
            pc.Boost.Follow(Silent, lent: false);
            Assert.All(pc.Windows.Values, v => Assert.Equal((0u, 0u), v));
            return pc;
        }

        private static bool ShownOn(Pc pc, Guid plan) => pc.Boost.Chosen(plan) is { } v && v.Ac != 0 && v.Dc != 0;

        [Fact]
        public void ALaunchGetsBoostAndThePlayersOffIsBackAfterIt()
        {
            var pc = WithBoostOff();
            Assert.True(pc.Boost.Lend(Silent));
            Assert.Equal((4u, 1u), pc.Windows[Silent]); // the plan's own values, not a guess
            Assert.True(pc.Boost.TakeBack());
            Assert.Equal((0u, 0u), pc.Windows[Silent]);
            Assert.True(pc.Memory.CpuBoostOff);
            Assert.Empty(pc.Memory.CpuBoostLaunch);
            // And turning it on later still brings back what the plans had before Scarlett.
            pc.Boost.Choose(Silent, on: true, lent: false);
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
            Assert.Equal((2u, 2u), pc.Windows[Turbo]);
        }

        // What the menus show, and what a game preset takes for the normal setting when it comes on during the launch.
        [Fact]
        public void DuringALaunchThePlayersChoiceIsStillWhatIsShown()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            Assert.False(ShownOn(pc, Silent));
        }

        [Fact]
        public void APlanThatBoostsAlreadyIsLeftAlone()
        {
            var pc = new Pc();
            Assert.False(pc.Boost.Lend(Silent));
            Assert.Empty(pc.Memory.CpuBoostLaunch);
            Assert.False(pc.Boost.TakeBack());
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
        }

        [Fact]
        public void APlanTurnedOffInWindowsItselfIsOffAgainAfterTheLaunch()
        {
            var pc = new Pc { Windows = { [Silent] = (2, 0) } };
            Assert.True(pc.Boost.Lend(Silent));
            Assert.Equal((2u, 2u), pc.Windows[Silent]);
            pc.Boost.TakeBack();
            Assert.Equal((2u, 0u), pc.Windows[Silent]);
        }

        // The game's preset comes on in the middle of its launch, or the player presses the switch.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AChoiceMadeDuringALaunchIsTheOneThatStaysAfterIt(bool on)
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.Boost.Choose(Silent, on, lent: true);
            Assert.Equal((4u, 1u), pc.Windows[Silent]); // the launch keeps its boost
            Assert.Equal(on, ShownOn(pc, Silent));
            pc.Boost.TakeBack();
            Assert.Equal(on ? (4u, 1u) : (0u, 0u), pc.Windows[Silent]);
            Assert.Equal(!on, pc.Memory.CpuBoostOff);
        }

        // An Ally changes its power plan with the limit: to Turbo's for the launch, and back.
        [Fact]
        public void ThePlanOfTheHigherLimitGetsBoostTooAndBothAreOffAfterwards()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.Boost.Follow(Turbo, lent: true);
            Assert.Equal((2u, 2u), pc.Windows[Turbo]);
            Assert.Equal((0u, 0u), pc.Windows[Silent]); // left behind: its own again
            pc.Boost.TakeBack();
            pc.Boost.Follow(Silent, lent: false);
            Assert.All(pc.Windows.Values, v => Assert.Equal((0u, 0u), v));
            pc.Boost.Choose(Silent, on: true, lent: false);
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
            Assert.Equal((2u, 2u), pc.Windows[Turbo]);
        }

        [Fact]
        public void ControlHandedBackDuringALaunchLeavesNothingOfScarletts()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            Assert.True(pc.Boost.Release());
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
            Assert.Equal((2u, 2u), pc.Windows[Turbo]);
            Assert.False(pc.Memory.CpuBoostOff);
            Assert.Empty(pc.Memory.CpuBoostBefore);
            Assert.Empty(pc.Memory.CpuBoostLaunch);
        }

        /// <summary>A launch on an Ally with boost off, step by step as Scarlett goes through it.</summary>
        private static void WholeLaunch(Pc pc)
        {
            pc.Boost.Lend(Silent);
            pc.Boost.Follow(Turbo, lent: true);
            pc.Boost.TakeBack();
            pc.Boost.Follow(Silent, lent: false);
        }

        // Ended at every single write of the launch, one after another: whichever it is, the next start has it right.
        [Fact]
        public void WhereverScarlettEndsDuringALaunchBoostIsOffAgainAtTheNextStart()
        {
            int ends = 0;
            for (int after = 0; ; after++)
            {
                var pc = WithBoostOff();
                pc.EndsAfter = after;
                bool ended = false;
                try { WholeLaunch(pc); }
                catch (Ended) { ended = true; }
                if (!ended) break;
                ends++;
                pc.StartAgain();
                Assert.All(pc.Windows.Values, v => Assert.Equal((0u, 0u), v));
                Assert.True(pc.Memory.CpuBoostOff);
                Assert.Empty(pc.Memory.CpuBoostLaunch);
                pc.Boost.Choose(Silent, on: true, lent: false); // and each plan's own values are still known
                Assert.Equal((4u, 1u), pc.Windows[Silent]);
                Assert.Equal((2u, 2u), pc.Windows[Turbo]);
            }
            Assert.True(ends >= 6, $"only {ends} moments tried");
        }

        [Fact]
        public void WhereverScarlettEndsAPlanTurnedOffInWindowsItselfIsRightAtTheNextStart()
        {
            for (int after = 0; ; after++)
            {
                var pc = new Pc { Windows = { [Silent] = (0, 0) } };
                pc.EndsAfter = after;
                bool ended = false;
                try { WholeLaunch(pc); }
                catch (Ended) { ended = true; }
                if (!ended) break;
                pc.StartAgain();
                Assert.Equal((0u, 0u), pc.Windows[Silent]);
                Assert.Equal((2u, 2u), pc.Windows[Turbo]);
                Assert.False(pc.Memory.CpuBoostOff);
            }
        }

        [Fact]
        public void EndedAgainWhilePuttingItRightTheStartAfterDoesIt()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.EndsAfter = 0;
            Assert.Throws<Ended>(() => pc.Boost.TakeBack());
            pc.StartAgain();
            Assert.Equal((0u, 0u), pc.Windows[Silent]);
            pc.StartAgain(); // nothing left to do
            Assert.Equal((0u, 0u), pc.Windows[Silent]);
        }

        [Fact]
        public void ValuesWindowsDoesNotTakeAreTriedAgainAtTheNextStart()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.Refuses = true;
            pc.Boost.TakeBack();
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
            Assert.Single(pc.Memory.CpuBoostLaunch);
            Assert.False(ShownOn(pc, Silent)); // still the player's off, not the launch's on
            pc.Refuses = false;
            pc.StartAgain();
            Assert.Equal((0u, 0u), pc.Windows[Silent]);
            Assert.Empty(pc.Memory.CpuBoostLaunch);
        }

        [Fact]
        public void AChoiceAfterThatIsNotUndoneAtTheNextStart()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.Refuses = true;
            pc.Boost.TakeBack();
            pc.Refuses = false;
            pc.Boost.Choose(Silent, on: true, lent: false);
            pc.StartAgain();
            Assert.Equal((4u, 1u), pc.Windows[Silent]);
        }

        [Fact]
        public void APlanThatIsGoneIsForgotten()
        {
            var pc = WithBoostOff();
            pc.Boost.Lend(Silent);
            pc.Windows.Remove(Silent);
            Assert.False(pc.Boost.TakeBack());
            Assert.Empty(pc.Memory.CpuBoostLaunch);
        }

        [Theory]
        [InlineData("", true, 0)]
        [InlineData("x,y", true, 0)]
        [InlineData("x,y", false, 2)] // the player has boost on: what the plan has now stays
        public void ADamagedEntryFollowsThePlayersChoice(string text, bool off, uint expected)
        {
            var pc = new Pc();
            pc.Memory.CpuBoostOff = off;
            pc.Memory.CpuBoostLaunch = new() { [Turbo.ToString("D")] = text, ["not a plan"] = "0,0" };
            pc.Boost.TakeBack();
            Assert.Equal((expected, expected), pc.Windows[Turbo]);
            Assert.Empty(pc.Memory.CpuBoostLaunch);
        }
    }
}
