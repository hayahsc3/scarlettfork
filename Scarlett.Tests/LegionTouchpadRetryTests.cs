using Scarlett.Services.Devices;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LegionTouchpadRetryTests
    {
        [Fact]
        public void ARefusedTouchpadSettingIsTriedSoonAndThenForMoreThanAMinute()
        {
            Assert.True(LegionTouchpadRetry.After(1) <= TimeSpan.FromSeconds(1));
            var all = TimeSpan.Zero;
            int tries = 1;
            for (; LegionTouchpadRetry.After(tries) is { } wait; tries++) all += wait;
            Assert.True(all >= TimeSpan.FromMinutes(1));
            Assert.True(tries <= 10); // it ends: a controller that is off isn't asked for ever
        }
    }
}
