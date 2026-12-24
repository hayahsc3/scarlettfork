using Scarlett.Services.Power;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The slow and fast limits that go with a steady one (PowerBoost), and Armoury Crate's own (MakerLimits).</summary>
    public sealed class PowerBoostTests
    {
        private const PowerSource Battery = PowerSource.Battery, Plugged = PowerSource.Plugged;

        /// <summary>A Legion Go 2's own table, as read on one on battery (2026-12-11).</summary>
        private static readonly BoostTable Go2 = new(LimitBasis.Read, new(7, 15, 20), new(15, 25, 30), new(20, 32, 35), new(35, 37, 45));

        public static IEnumerable<object[]> EveryTable() =>
            from model in AllyModel.Models
            from source in new[] { Battery, Plugged }
            where MakerLimits.Ally(model.BoardPrefix, source) != null
            select new object[] { model.BoardPrefix, (int)source };

        private static BoostTable Table(string board, PowerSource source) => MakerLimits.Ally(board, source)!;

        // ── The maker's own modes ───────────────────────────────────────

        [Theory]
        [InlineData("RC73X", (int)Battery, 13, 19, 23)]
        [InlineData("RC73X", (int)Battery, 17, 24, 30)]
        [InlineData("RC73X", (int)Battery, 25, 30, 35)]
        [InlineData("RC73X", (int)Plugged, 13, 19, 23)]
        [InlineData("RC73X", (int)Plugged, 35, 45, 55)]
        [InlineData("RC72L", (int)Battery, 17, 24, 29)]
        [InlineData("RC72L", (int)Plugged, 30, 43, 53)]
        [InlineData("RC71L", (int)Battery, 10, 14, 17)]
        [InlineData("RC71L", (int)Battery, 15, 20, 25)]
        [InlineData("RC71L", (int)Plugged, 30, 43, 53)]
        public void AtArmouryCratesWattsTheLimitsAreItsOwn(string board, int source, int steady, int slow, int fast) =>
            Assert.Equal(new BoostLimits(steady, slow, fast), PowerBoost.For(steady, Table(board, (PowerSource)source)));

        [Theory]
        [InlineData(7, 15, 20)]
        [InlineData(15, 25, 30)]
        [InlineData(20, 32, 35)]
        [InlineData(35, 37, 45)]
        public void AtLenovosWattsTheLimitsAreItsOwn(int steady, int slow, int fast) =>
            Assert.Equal(new BoostLimits(steady, slow, fast), PowerBoost.For(steady, Go2));

        // ── Watts set by hand ───────────────────────────────────────────

        [Theory]
        [InlineData(5, 11, 14)]
        [InlineData(12, 21, 26)]
        [InlineData(18, 29, 33)]
        [InlineData(25, 34, 38)]
        public void WattsBetweenLenovosModesGetLimitsInBetween(int steady, int slow, int fast) =>
            Assert.Equal(new BoostLimits(steady, slow, fast), PowerBoost.For(steady, Go2));

        [Theory]
        [InlineData(5, 9, 14)]
        [InlineData(7, 13, 19)]
        [InlineData(12, 18, 22)]
        [InlineData(18, 25, 31)]
        [InlineData(30, 38, 45)]
        public void WattsBetweenArmouryCratesModesGetLimitsInBetween(int steady, int slow, int fast) =>
            Assert.Equal(new BoostLimits(steady, slow, fast), PowerBoost.For(steady, Table("RC73X", Battery)));

        [Fact]
        public void ALimitPastTheMakersMostKeepsItsBoostThere()
        {
            // An original Ally on battery takes 30 W in Scarlett; Armoury Crate goes to 25 / 30 / 35 W there.
            Assert.Equal(new BoostLimits(30, 30, 35), PowerBoost.For(30, Table("RC71L", Battery)));
            Assert.Equal(new BoostLimits(35, 35, 35), PowerBoost.For(35, Table("RC72L", Battery)));
        }

        [Theory]
        [MemberData(nameof(EveryTable))]
        public void MoreWattsNeverMeanLessBoostAndNothingPassesTheMost(string board, int source)
        {
            var table = Table(board, (PowerSource)source);
            var before = BoostLimits.Level(0);
            for (int watts = 1; watts <= 60; watts++)
            {
                var now = PowerBoost.For(watts, table);
                Assert.Equal(watts, now.Steady);
                Assert.True(now.Slow >= now.Steady && now.Fast >= now.Slow, $"{watts} W: {now}");
                Assert.True(now.Slow >= before.Slow && now.Fast >= before.Fast, $"{before} then {now}");
                Assert.True(now.Slow <= System.Math.Max(watts, table.Highest.Slow) && now.Fast <= System.Math.Max(watts, table.Highest.Fast), $"{watts} W: {now}");
                before = now;
            }
        }

        // ── Where nothing may boost ─────────────────────────────────────

        [Fact]
        public void StoppedIsLevel() => Assert.Equal(BoostLimits.Level(13), PowerBoost.For(13, Table("RC73X", Battery), stopped: true));

        [Fact]
        public void WithoutTheMakersLimitsThereIsNoBoost()
        {
            Assert.Equal(BoostLimits.Level(13), PowerBoost.For(13, null));
            Assert.False(PowerBoost.For(13, null).Boosts);
        }

        [Theory]
        [InlineData(0)]  // Windows decides
        [InlineData(-1)]
        public void NoLimitStaysNoLimit(int watts) => Assert.Equal(BoostLimits.Level(watts), PowerBoost.For(watts, Go2));

        [Fact]
        public void WhatWasNotReadIsLeftOut()
        {
            // Only its steady watts are known, and ASUS says it settles at the slow limit.
            Assert.Null(MakerLimits.Ally("RC73Y", Battery));
            Assert.Null(MakerLimits.Ally("RC73Y", Plugged));
            Assert.Null(MakerLimits.Ally("RC75XA", Battery)); // an Ally Scarlett doesn't know yet
            // The X20's slow limits and the Ally X's Silent.
            Assert.Equal(new BoostLimits(13, 13, 23), PowerBoost.For(13, Table("RC74X", Battery)));
            Assert.Equal(BoostLimits.Level(13), PowerBoost.For(13, Table("RC72L", Battery)));
            Assert.Equal(BoostLimits.Level(8), PowerBoost.For(8, Table("RC72L", Battery)));
        }

        // ── The player's own ────────────────────────────────────────────

        [Fact]
        public void ThePlayersOwnLimitsReplaceTheLevelsAndTheWattsAroundFollow()
        {
            var own = new BoostLimits?[] { null, new(17, 20, 30), null };
            var table = Table("RC73X", Battery);
            Assert.Equal(new BoostLimits(17, 20, 30), PowerBoost.For(17, table, own));
            Assert.Equal(new BoostLimits(13, 19, 23), PowerBoost.For(13, table, own));
            Assert.Equal(new BoostLimits(15, 20, 27), PowerBoost.For(15, table, own)); // 22 with Armoury Crate's
        }

        [Fact]
        public void ALevelMovedWithItsOwnBoostTakesItAlong()
        {
            // Silent set to 10 W with its own boost: Armoury Crate's 13 / 19 / 23 no longer counts.
            var own = new BoostLimits?[] { new(10, 12, 14), null, null };
            Assert.Equal(new BoostLimits(10, 12, 14), PowerBoost.For(10, Table("RC73X", Battery), own));
            Assert.Equal(new BoostLimits(13, 17, 21), PowerBoost.For(13, Table("RC73X", Battery), own));
        }

        [Fact]
        public void ThePlayersOwnLimitsStayInsideTheMakersMost()
        {
            var own = new BoostLimits?[] { new(13, 80, 90), null, null };
            Assert.Equal(new BoostLimits(13, 45, 55), PowerBoost.For(13, Table("RC73X", Battery), own));
            var crossed = new BoostLimits?[] { new(13, 25, 9), null, null }; // a damaged file
            Assert.Equal(BoostLimits.Level(13), PowerBoost.For(13, Table("RC73X", Battery), crossed));
        }

        // ── What an Ally writes ─────────────────────────────────────────

        [Fact]
        public void AnAllyNeverWritesABoostPastWhatArmouryCrateAllows()
        {
            var original = AllyModel.Models.Single(m => m.BoardPrefix == "RC71L");
            Assert.Equal(new BoostLimits(10, 14, 17), original.PowerLimits(new BoostLimits(10, 14, 17)));
            Assert.Equal(new BoostLimits(25, 43, 53), original.PowerLimits(new BoostLimits(25, 90, 90)));
            Assert.Equal(BoostLimits.Level(10), original.PowerLimits(new BoostLimits(10, 3, 3)));
            // Past the model's range without boost: the range's end, not a boost up to what was asked.
            Assert.Equal(BoostLimits.Level(30), original.PowerLimits(BoostLimits.Level(50)));
            // A model whose limits aren't known stays level whatever it is handed.
            var xbox = AllyModel.Models.Single(m => m.BoardPrefix == "RC73Y");
            Assert.Equal(BoostLimits.Level(15), xbox.PowerLimits(new BoostLimits(15, 25, 30)));
        }
    }
}
