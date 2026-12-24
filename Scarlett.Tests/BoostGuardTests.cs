using Scarlett.Services.Power;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>What the boost guard writes once Scarlett is gone, from what Scarlett told it (BoostGuardRules).</summary>
    public sealed class BoostGuardTests
    {
        private static int After(string said) => BoostGuardRules.Listen(new StringReader(said));

        [Theory]
        [InlineData("13\n", 13)]
        [InlineData("13\n17\n", 17)]      // the last limit counts
        [InlineData("13\n0\n", 0)]        // Stop boosting, a level limit, or a normal close: nothing to take off
        [InlineData("", 0)]               // never told anything
        [InlineData("13\r\n", 13)]
        [InlineData("13\nx\n", 13)]       // not watts: the one before stands
        [InlineData("13\n-5\n999\n", 13)]
        public void ScarlettsEndLeavesTheLastLimitWithoutItsBoost(string said, int watts) => Assert.Equal(watts, After(said));

        [Fact]
        public void OnlyALimitThatBoostsIsWorthAWrite()
        {
            Assert.Equal("13", BoostGuardRules.Line(new BoostLimits(13, 19, 23)));
            Assert.Equal("0", BoostGuardRules.Line(BoostLimits.Level(13)));
        }

        [Fact]
        public void OnlyTheFlagStartsIt()
        {
            Assert.True(BoostGuardRules.IsGuardLaunch(new[] { "--boost-guard" }));
            Assert.False(BoostGuardRules.IsGuardLaunch(System.Array.Empty<string>()));
            Assert.False(BoostGuardRules.IsGuardLaunch(new[] { "--safe-mode", "--boost-guard" }));
        }
    }
}
