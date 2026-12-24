using System;
using Scarlett.Services;
using Windows.Gaming.Input;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>BackgroundGamepad's reading of reports, with repeated ones not decoded again: byte 0 of a report here is its buttons, byte 1 the stick.</summary>
    public class PadReadingsTests
    {
        private static readonly IntPtr Pad = 1, Other = 2;
        private const byte View = 1, Menu = 2, A = 4;

        private int _decoded;
        private readonly PadReadings _readings = new();
        private readonly RepeatDecoder _reports;

        public PadReadingsTests() => _reports = NewPad();

        private RepeatDecoder NewPad() => new((report, full) =>
        {
            _decoded++;
            GamepadButtons buttons = 0;
            if ((report[0] & View) != 0) buttons |= GamepadButtons.View;
            if ((report[0] & Menu) != 0) buttons |= GamepadButtons.Menu;
            if ((report[0] & A) != 0) buttons |= GamepadButtons.A;
            return new PadReading(buttons, full ? report[1] / 100.0 : 0, 0, 0, 0);
        });

        private PadReading Report(byte buttons, byte stick = 0, bool full = true)
        {
            var reading = _reports.Read(new[] { buttons, stick }, full);
            _readings.Store(Pad, reading);
            return reading;
        }

        [Fact]
        public void A_pad_at_rest_is_decoded_once()
        {
            for (int i = 0; i < 500; i++) Assert.False(Report(0).InUse);
            Assert.Equal(1, _decoded);
        }

        [Fact]
        public void A_held_button_is_input_in_every_report()
        {
            for (int i = 0; i < 500; i++)
            {
                var reading = Report(A);
                Assert.True(reading.InUse);
                Assert.True(_readings.Store(Pad, reading)); // desktop controls stay awake
            }
            Assert.Equal(GamepadButtons.A, _readings.Combined.Buttons);
            Assert.Equal(1, _decoded);
        }

        [Fact]
        public void A_tap_between_equal_reports_is_seen_down_and_up()
        {
            Report(0);
            Assert.Equal(GamepadButtons.A, Report(A).Buttons);
            Assert.Equal((GamepadButtons)0, Report(0).Buttons);
            Assert.Equal((GamepadButtons)0, _readings.Combined.Buttons);
        }

        [Fact]
        public void The_first_report_at_rest_still_wakes_the_waiter_and_the_next_does_not()
        {
            Report(A);
            var rest = _reports.Read(new byte[] { 0, 0 }, true);
            Assert.True(_readings.Store(Pad, rest));
            Assert.False(_readings.Store(Pad, _reports.Read(new byte[] { 0, 0 }, true)));
        }

        [Fact]
        public void A_chord_let_go_before_the_poll_is_remembered_once()
        {
            Report(View | Menu);
            Report(0);
            Report(0);
            Assert.True(_readings.TakeMenuChord());
            Assert.False(_readings.TakeMenuChord());
        }

        [Fact]
        public void A_chord_held_shows_at_every_poll()
        {
            for (int i = 0; i < 5; i++)
            {
                Report(View | Menu);
                Assert.True(_readings.TakeMenuChord());
            }
            Report(View);
            _readings.TakeMenuChord();
            Report(View);
            Assert.False(_readings.TakeMenuChord());
        }

        [Fact]
        public void A_pad_unplugged_with_a_button_down_leaves_nothing_down()
        {
            Report(A);
            _readings.Store(Other, default);
            _readings.Forget(Pad);
            Assert.Equal((GamepadButtons)0, _readings.Combined.Buttons);
        }

        [Fact]
        public void A_pad_back_with_the_same_report_reads_again()
        {
            Report(A);
            _readings.Forget(Pad);
            _readings.Store(Pad, NewPad().Read(new byte[] { A, 0 }, true));
            Assert.Equal(GamepadButtons.A, _readings.Combined.Buttons);
        }

        [Fact]
        public void Listening_again_reads_a_button_held_all_along()
        {
            Report(View | Menu);
            _readings.Clear();
            Assert.False(_readings.TakeMenuChord());
            Assert.Equal((GamepadButtons)0, _readings.Combined.Buttons);
            Report(View | Menu);
            Assert.True(_readings.TakeMenuChord());
        }

        [Fact]
        public void The_same_report_is_decoded_again_when_the_sticks_are_wanted_too()
        {
            Assert.Equal(0, Report(A, 50, full: false).X);
            Assert.Equal(0.5, Report(A, 50, full: true).X);
            Assert.Equal(0, Report(A, 50, full: false).X);
            Assert.Equal(3, _decoded);
        }

        [Fact]
        public void A_report_of_another_length_is_read_whole()
        {
            Report(A, 50);
            _reports.Read(new byte[] { A, 50, 0 }, true);
            Assert.Equal(new byte[] { A, 50, 0 }, _reports.Report);
            Assert.Equal(2, _decoded);
        }

        [Fact]
        public void The_kept_report_does_not_follow_the_buffer_it_came_from()
        {
            var buffer = new byte[] { 0, 0 };
            _reports.Read(buffer, true);
            buffer[0] = A;
            Assert.Equal(GamepadButtons.A, _reports.Read(buffer, true).Buttons);
        }

        [Fact]
        public void A_report_that_failed_to_decode_is_tried_again()
        {
            int calls = 0;
            var pad = new RepeatDecoder((_, _) => ++calls == 2 ? throw new InvalidOperationException() : new PadReading(calls == 1 ? 0 : GamepadButtons.A, 0, 0, 0, 0));
            pad.Read(new byte[] { 0 }, true);
            Assert.Throws<InvalidOperationException>(() => pad.Read(new byte[] { 1 }, true));
            Assert.Equal(GamepadButtons.A, pad.Read(new byte[] { 1 }, true).Buttons);
        }
    }
}
