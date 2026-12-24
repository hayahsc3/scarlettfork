using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class PlaytimeRulesTests
    {
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

        [Theory]
        [InlineData(30, 30)]
        [InlineData(12, 12)]
        [InlineData(8 * 3600, 45)]   // a night asleep
        [InlineData(-3600, 0)]       // the clock was set back an hour: this took an hour away
        [InlineData(0, 0)]
        public void ALookAddsTheTimeSinceTheLastOne(int since, int added) =>
            Assert.Equal(TimeSpan.FromSeconds(added), PlaytimeRules.Elapsed(TimeSpan.FromSeconds(since), Tick));

        [Fact]
        public void ALauncherThatCouldNotBeReadKeepsItsTotals()
        {
            var known = new Dictionary<string, long> { ["steam:1"] = 100, ["steam:2"] = 200, ["epic:A"] = 300 };
            var fresh = new Dictionary<string, long> { ["epic:A"] = 360 };
            PlaytimeRules.Keep(fresh, known, "steam:");
            Assert.Equal(new Dictionary<string, long> { ["steam:1"] = 100, ["steam:2"] = 200, ["epic:A"] = 360 }, fresh);
        }

        [Fact]
        public void WhatWasReadBeforeItFailedStands()
        {
            var fresh = new Dictionary<string, long> { ["steam:1"] = 160 };
            PlaytimeRules.Keep(fresh, new Dictionary<string, long> { ["steam:1"] = 100, ["epic:A"] = 300 }, "steam:");
            Assert.Equal(new Dictionary<string, long> { ["steam:1"] = 160 }, fresh);
        }
    }
}
