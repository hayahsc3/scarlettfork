using System;
using System.Collections.Generic;
using System.Linq;
using Scarlett.Services;
using Windows.Gaming.Input;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The listener's loop on a clock of the test's own: a controller reports every 2 ms, and what it shows goes through
    /// the same readings as BackgroundGamepad's.
    /// </summary>
    public class PadReportLoopTests
    {
        private const GamepadButtons Chord = GamepadButtons.View | GamepadButtons.Menu;

        private sealed class Queue : IPadReportQueue
        {
            // What arrives, and when: a report (its buttons), or any other message (an action).
            public readonly SortedDictionary<double, object> Arrivals = new();
            public readonly PadReadings Readings = new();
            public readonly PadRest Rest = new(0);
            public readonly List<(double Arrived, double Read, GamepadButtons Buttons)> Read = new();
            public double Clock;
            public int Wakes, Collects;
            public double WaitTakes = PadRest.WaitMs;
            public bool GuideSeen;

            public long Now => (long)Clock;

            public void Report(double from, double to, GamepadButtons buttons = 0)
            {
                for (double at = from; at < to; at += 2) Arrivals[at] = buttons;
            }

            public bool HandleNext()
            {
                if (Arrivals.Count == 0) return false;
                Clock = Math.Max(Clock, Arrivals.First().Key);
                Wakes++;
                return HandleOne();
            }

            public bool HandleWaiting()
            {
                while (Arrivals.Count > 0 && Arrivals.First().Key <= Clock)
                    if (!HandleOne()) return false;
                return true;
            }

            private bool HandleOne()
            {
                var (at, what) = Arrivals.First();
                Arrivals.Remove(at);
                if (what is Func<bool> message) return message();
                var buttons = (GamepadButtons)what;
                Read.Add((at, Clock, buttons));
                var reading = new PadReading(buttons, 0, 0, 0, 0);
                Readings.Store(1, reading);
                GuideSeen |= (buttons & GamepadButtons.X) != 0; // X stands for a button latched per report (the PS and Xbox buttons)
                Rest.Heard(1, reading.InUse ? PadUse.Yes : PadUse.No, Now);
                return true;
            }

            public double Collect()
            {
                Collects++;
                if (WaitTakes < 0) return -1;
                Clock += WaitTakes;
                return WaitTakes;
            }

            public void Run() => PadReportLoop.Run(this, Rest);
            public double LatestBy => Read.Max(r => r.Read - r.Arrived);
        }

        [Fact]
        public void At_rest_the_thread_wakes_for_batches_and_reads_every_report_in_order()
        {
            var queue = new Queue();
            queue.Report(0, 11_000);
            queue.Run();
            Assert.Equal(5500, queue.Read.Count);
            Assert.Equal(queue.Read.OrderBy(r => r.Arrived), queue.Read);
            Assert.True(queue.Wakes <= 502, $"{queue.Wakes} wakes one by one"); // the first second
            Assert.True(queue.Collects <= 2502, $"{queue.Collects} waits");
            Assert.True(queue.LatestBy <= PadRest.WaitMs);
        }

        [Fact]
        public void The_first_press_after_a_pause_comes_at_most_one_wait_later_and_the_rest_at_once()
        {
            var queue = new Queue();
            queue.Report(0, 5001);
            queue.Report(5001, 5101, GamepadButtons.A);
            queue.Report(5101, 5301);                      // a pause inside a double press
            queue.Report(5301, 5401, GamepadButtons.A);
            queue.Run();
            var presses = queue.Read.Where(r => r.Buttons != 0).ToList();
            Assert.InRange(presses[0].Read - presses[0].Arrived, 0, PadRest.WaitMs);
            double inUse = presses[0].Read;
            Assert.All(queue.Read.Where(r => r.Arrived > inUse), r => Assert.Equal(r.Arrived, r.Read));
        }

        [Fact]
        public void A_chord_pressed_and_let_go_inside_one_batch_is_remembered()
        {
            var queue = new Queue();
            queue.Report(0, 5000);
            queue.Arrivals[5000.5] = Chord;
            queue.Arrivals[5001] = (GamepadButtons)0;
            queue.Report(5002, 5010);
            queue.Run();
            var chord = Assert.Single(queue.Read, r => r.Buttons == Chord);
            var after = queue.Read.First(r => r.Arrived > chord.Arrived);
            Assert.Equal(chord.Read, after.Read); // one batch held both
            Assert.True(queue.Readings.TakeMenuChord());
            Assert.False(queue.Readings.TakeMenuChord());
        }

        [Fact]
        public void A_latched_button_pressed_and_let_go_inside_one_batch_is_seen()
        {
            var queue = new Queue();
            queue.Report(0, 5000);
            queue.Arrivals[5000.5] = GamepadButtons.X;
            queue.Arrivals[5001] = (GamepadButtons)0;
            queue.Run();
            Assert.True(queue.GuideSeen);
            Assert.Equal((GamepadButtons)0, queue.Readings.Combined.Buttons);
        }

        [Fact]
        public void A_controller_that_goes_silent_during_a_wait_costs_one_more_wait_and_the_next_report_is_read()
        {
            var queue = new Queue();
            queue.Report(0, 5000);
            queue.Arrivals[60_000] = GamepadButtons.A;
            queue.Run();
            Assert.InRange(queue.Collects, 1, 1002);
            Assert.Equal((60_000d, 60_000d, GamepadButtons.A), queue.Read[^1]); // at once: the thread was waiting for it
        }

        [Fact]
        public void A_controller_unplugged_during_a_wait_is_forgotten_and_reports_are_read_at_once_after_it()
        {
            var queue = new Queue();
            queue.Report(0, 5000);
            queue.Arrivals[5001] = new Func<bool>(() => { queue.Readings.Forget(1); queue.Rest.Changed(1, queue.Now); return true; });
            queue.Run();
            Assert.Equal((GamepadButtons)0, queue.Readings.Combined.Buttons);
            Assert.False(queue.Rest.MayCollect(queue.Now + PadRest.RestAfterMs - 1));
            Assert.True(queue.Rest.MayCollect(queue.Now + PadRest.RestAfterMs));
        }

        [Fact]
        public void A_controller_that_only_reports_changes_keeps_the_waits_off_while_a_button_is_held()
        {
            var rest = new PadRest(0);
            rest.Heard(2, PadUse.Yes, 5000);                       // held, and silent since
            for (long now = 5000; now < 20_000; now += 2)
            {
                rest.Heard(1, PadUse.No, now);                   // another one, lying still
                Assert.False(rest.MayCollect(now));
            }
            rest.Heard(2, PadUse.No, 20_000);
            Assert.False(rest.MayCollect(20_000 + PadRest.RestAfterMs - 1));
            Assert.True(rest.MayCollect(20_000 + PadRest.RestAfterMs));
        }

        [Fact]
        public void A_report_not_read_in_full_holds_the_waits_off_for_a_second_only()
        {
            var rest = new PadRest(0);
            rest.Heard(2, PadUse.Maybe, 5000);               // put down after this, and silent since
            Assert.False(rest.MayCollect(5000 + PadRest.RestAfterMs - 1));
            Assert.True(rest.MayCollect(5000 + PadRest.RestAfterMs));
        }

        [Fact]
        public void A_controller_unplugged_with_a_button_held_does_not_keep_the_waits_off()
        {
            var rest = new PadRest(0);
            rest.Heard(2, PadUse.Yes, 5000);
            rest.Changed(2, 6000);
            Assert.True(rest.MayCollect(6000 + PadRest.RestAfterMs));
        }

        [Fact]
        public void A_controller_that_reports_seldom_is_read_as_it_comes()
        {
            var queue = new Queue();
            for (double at = 0; at < 50_000; at += 8) queue.Arrivals[at] = (GamepadButtons)0;
            queue.Run();
            Assert.Equal(PadRest.ThinInARow, queue.Collects);
        }

        [Fact]
        public void The_end_is_heard_during_a_wait()
        {
            var queue = new Queue();
            queue.Report(0, 5000);
            queue.Arrivals[5000.5] = new Func<bool>(() => false);
            queue.Report(5002, 6000);
            queue.Run();
            Assert.True(queue.Clock <= 5000.5 + PadRest.WaitMs);
            Assert.NotEmpty(queue.Arrivals);
        }

        [Fact]
        public void One_long_wait_across_a_sleep_changes_nothing()
        {
            var rest = new PadRest(0);
            rest.Collected(8 * 3_600_000, 2, 30_000_000);
            Assert.True(rest.MayCollect(30_000_000));
            Assert.Equal(0, rest.LongestMs);
        }

        [Fact]
        public void Waits_that_come_back_late_are_given_up_for_a_minute()
        {
            var queue = new Queue { WaitTakes = 16 };
            queue.Report(0, 40_000);
            queue.Run();
            Assert.Equal(3, queue.Collects);
            Assert.False(queue.Rest.MayCollect(queue.Now));
            Assert.True(queue.Rest.MayCollect(queue.Now + PadRest.GiveUpForMs));
        }

        [Theory]
        [InlineData(20, true)]    // one in twenty late
        [InlineData(500, false)]  // one in five hundred
        public void Late_waits_among_good_ones_count_too(int oneIn, bool givenUp)
        {
            var rest = new PadRest(0);
            for (int i = 1; i <= 5000; i++) rest.Collected(i % oneIn == 0 ? 12 : 4.4, 2, 2000);
            Assert.Equal(givenUp, rest.GivenUp > 0);
        }

        [Fact]
        public void Without_a_timer_every_report_is_read_as_it_comes()
        {
            var queue = new Queue { WaitTakes = -1 };
            queue.Report(0, 10_000);
            queue.Run();
            Assert.Equal(1, queue.Collects);
            Assert.Equal(0, queue.LatestBy);
        }
    }
}
