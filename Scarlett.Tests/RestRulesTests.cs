using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class RestRulesTests
    {
        private static readonly RestMoment Game = new(ScarlettInFront: false, GameInFront: true, DrawnOverGame: false, Asleep: false, Held: false);
        private static readonly RestMoment InScarlett = Game with { ScarlettInFront = true, GameInFront = false };

        /// <summary>Looks once a second from <paramref name="from"/> to <paramref name="to"/> (ms) at <paramref name="m"/>; how many said rest.</summary>
        private static int Run(RestRules rules, long from, long to, RestMoment m)
        {
            int rests = 0;
            for (long t = from; t <= to; t += RestRules.LookEveryMs)
                if (rules.Look(t, m)) rests++;
            return rests;
        }

        [Theory]
        [InlineData(true, UpdateChannel.Experimental, true)]
        [InlineData(false, UpdateChannel.Experimental, false)]
        [InlineData(true, UpdateChannel.Stable, false)] // chosen on Experimental before: kept, but nothing rests
        [InlineData(false, UpdateChannel.Stable, false)]
        public void ScarlettRestsOnTheExperimentalChannelOnly(bool chosen, UpdateChannel channel, bool rests) =>
            Assert.Equal(rests, RestRules.On(chosen, channel));

        [Fact]
        public void ScarlettRestsOnceTheGameHasBeenInFrontThirtySeconds()
        {
            var rules = new RestRules();
            Assert.Equal(0, Run(rules, 0, RestRules.AfterMs - RestRules.LookEveryMs, Game));
            Assert.True(rules.Counting);
            Assert.True(rules.Look(RestRules.AfterMs, Game));
            Assert.False(rules.Counting); // nothing more to look for this stay
        }

        [Fact]
        public void OnlyOncePerStay()
        {
            var rules = new RestRules();
            Assert.Equal(1, Run(rules, 0, 120_000, Game));
            // A menu over the game and back to it: still the same stay.
            rules.Look(121_000, Game with { DrawnOverGame = true });
            Assert.Equal(0, Run(rules, 122_000, 200_000, Game));
        }

        [Fact]
        public void ScarlettInFrontEndsTheStay()
        {
            var rules = new RestRules();
            Assert.Equal(1, Run(rules, 0, 40_000, Game));
            int stay = rules.Stay;
            Assert.False(rules.Look(41_000, InScarlett));
            Assert.Equal(stay + 1, rules.Stay);
            Assert.Equal(0, Run(rules, 42_000, 42_000 + RestRules.AfterMs - RestRules.LookEveryMs, Game));
            Assert.True(rules.Look(42_000 + RestRules.AfterMs, Game));
        }

        [Fact]
        public void ABriefVisitToScarlettStartsTheCountAgain()
        {
            var rules = new RestRules();
            Run(rules, 0, 20_000, Game);
            rules.Look(21_000, InScarlett);
            Assert.Equal(0, Run(rules, 22_000, 22_000 + RestRules.AfterMs - RestRules.LookEveryMs, Game));
        }

        [Theory]
        [InlineData(true, false, false, false)]  // the game isn't in front (another app, the desktop)
        [InlineData(false, true, false, false)]  // the in-game menu, Quick access or the loading screen
        [InlineData(false, false, true, false)]  // asleep, or the screen off
        [InlineData(false, false, false, true)]  // a theme preview or a safe start
        public void NothingWhileTheGameIsntAloneInFront(bool notGame, bool drawnOver, bool asleep, bool held)
        {
            var rules = new RestRules();
            var m = Game with { GameInFront = !notGame, DrawnOverGame = drawnOver, Asleep = asleep, Held = held };
            Assert.Equal(0, Run(rules, 0, 120_000, m));
            Assert.False(rules.Counting);
        }

        [Fact]
        public void ABreakStartsTheCountAgain()
        {
            var rules = new RestRules();
            Run(rules, 0, 25_000, Game);
            rules.Look(26_000, Game with { DrawnOverGame = true }); // Quick access, opened and closed
            Assert.Equal(0, Run(rules, 27_000, 27_000 + RestRules.AfterMs - RestRules.LookEveryMs, Game));
            Assert.True(rules.Look(27_000 + RestRules.AfterMs, Game));
        }

        [Fact]
        public void TimeAsleepDoesntCount()
        {
            var rules = new RestRules();
            Run(rules, 0, 10_000, Game);
            // No look for an hour (the device slept with the game in front), then the game in front again.
            Assert.False(rules.Look(3_610_000, Game));
            Assert.Equal(0, Run(rules, 3_611_000, 3_610_000 + RestRules.AfterMs - RestRules.LookEveryMs, Game));
            Assert.True(rules.Look(3_610_000 + RestRules.AfterMs, Game));
        }

        [Fact]
        public void ABrokenCountIsStillWatchedUntilScarlettRestsOrComesBack()
        {
            var rules = new RestRules();
            Assert.False(rules.Watching); // Scarlett's own screens, as it starts
            Run(rules, 0, 10_000, Game);
            rules.Look(11_000, Game with { Asleep = true }); // the screen went off 11 s in
            Assert.False(rules.Counting);
            Assert.True(rules.Watching); // so the shell keeps looking and the count starts again on waking
            Assert.Equal(1, Run(rules, 12_000, 12_000 + RestRules.AfterMs, Game));
            Assert.False(rules.Watching); // rested: nothing more to look for
            rules.Look(50_000, InScarlett);
            Assert.False(rules.Watching);
        }

        [Fact]
        public void TurningTheSettingOffEndsTheStay()
        {
            var rules = new RestRules();
            Assert.Equal(1, Run(rules, 0, 40_000, Game));
            int stay = rules.Stay;
            rules.Forget();
            Assert.Equal(stay + 1, rules.Stay);
            Assert.False(rules.Watching);
            // On again with the game still in front: a new stay, which rests once more.
            Assert.Equal(1, Run(rules, 41_000, 41_000 + RestRules.AfterMs, Game));
        }

        [Fact]
        public void AStayWithoutAGameIsNoStayToEnd()
        {
            var rules = new RestRules();
            rules.Look(0, Game with { GameInFront = false });
            rules.Look(1_000, InScarlett);
            Assert.Equal(0, rules.Stay);
        }
    }
}
