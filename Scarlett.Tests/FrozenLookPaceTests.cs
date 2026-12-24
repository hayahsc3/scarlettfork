using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class FrozenLookPaceTests
    {
        private const long Tick = 3000;

        // How many of the three-second ticks look, from one time to another.
        private static int Looks(FrozenLookPace pace, long from, long to)
        {
            int looks = 0;
            for (long now = from; now < to; now += Tick) if (pace.Due(now)) looks++;
            return looks;
        }

        [Fact]
        public void Every_tick_looks_after_a_start_then_every_half_minute()
        {
            var pace = new FrozenLookPace();
            Assert.Equal(40, Looks(pace, 0, 120_000));
            Assert.Equal(20, Looks(pace, 120_000, 720_000));
        }

        [Fact]
        public void Something_happening_brings_the_close_look_back_at_once()
        {
            var pace = new FrozenLookPace();
            Looks(pace, 0, 600_000);
            pace.Happened(600_000);
            Assert.Equal(40, Looks(pace, 600_000, 720_000));
        }

        [Fact]
        public void A_long_sleep_does_not_hold_the_next_look_back()
        {
            var pace = new FrozenLookPace();
            Looks(pace, 0, 600_000);
            Assert.True(pace.Due(600_000 + 8 * 3_600_000));
        }
    }
}
