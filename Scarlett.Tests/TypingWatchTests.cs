using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class TypingWatchTests
    {
        private static TypingWatch.Look Look(bool up, string front = "Scarlett", string mute = "pass", bool read = false, bool reported = false) =>
            new(up, front, mute, "off", read, reported);

        [Fact]
        public void A_line_is_given_only_when_something_changed()
        {
            var watch = new TypingWatch();
            Assert.Contains("not up", watch.Step(Look(false), 0));
            Assert.Null(watch.Step(Look(false), 50));
            Assert.Contains("keyboard up", watch.Step(Look(true), 100));
            Assert.Null(watch.Step(Look(true, reported: true), 150));
            Assert.Contains("in front: notepad.exe", watch.Step(Look(true, front: "notepad.exe"), 200));
            Assert.Contains("held back", watch.Step(Look(true, mute: "held back"), 250));
        }

        [Fact]
        public void A_state_that_keeps_changing_does_not_fill_the_log()
        {
            var watch = new TypingWatch();
            int lines = 0;
            for (int i = 0; i < 100; i++) if (watch.Step(Look(i % 2 == 0), i * 50) != null) lines++;
            Assert.Equal(TypingWatch.MaxLines, lines);
        }

        [Fact]
        public void Presses_count_once_each_and_only_while_the_keyboard_is_up()
        {
            var watch = new TypingWatch();
            watch.Step(Look(false, read: true, reported: true), 0); // Y, which opened it
            watch.Step(Look(false), 50);
            watch.Step(Look(true), 100);
            watch.Step(Look(true, reported: true), 150);
            watch.Step(Look(true, reported: true), 200); // still held
            watch.Step(Look(true), 250);
            watch.Step(Look(true, read: true, reported: true), 300);
            watch.Step(Look(false), 350);
            watch.Step(Look(false, read: true, reported: true), 400);
            Assert.Equal(1, watch.Reads);
            Assert.Equal(2, watch.Reports);
            Assert.Equal(250, watch.UpMs);
        }

        [Fact]
        public void Characters_are_counted_while_the_keyboard_is_up_and_apart_when_A_typed_them()
        {
            var watch = new TypingWatch();
            watch.Step(new(false, "Scarlett", "pass", "off", false, false), 0);
            watch.Typed(3, 10); // the keyboard isn't up yet
            watch.Step(new(true, "Scarlett", "pass", "off", false, false, Opener: "Scarlett's toggle"), 100);
            watch.Typed(1, 120); // touch: no A press
            watch.Step(new(true, "Scarlett", "pass", "off", false, true, A: true), 1_000);
            watch.Typed(1, 1_000);
            watch.Typed(1, 1_500);
            watch.Typed(1, 1_501); // too late to be that press
            watch.Typed(-2, 1_600); // characters deleted
            Assert.Equal((1, 4, 2), (watch.APresses, watch.Characters, watch.AfterA));
            Assert.Contains("1 of A; characters meanwhile: 4, 2 right after A", watch.Summary(1));
        }

        [Fact]
        public void The_line_says_who_opened_the_keyboard()
        {
            var watch = new TypingWatch();
            Assert.DoesNotContain("opened by", watch.Step(new(false, "Scarlett", "pass", "off", false, false, Opener: "Windows"), 0));
            Assert.Contains("up (opened by Scarlett's toggle)", watch.Step(new(true, "Scarlett", "pass", "off", false, false, Opener: "Scarlett's toggle"), 50));
        }

        [Fact]
        public void A_button_held_since_before_the_keyboard_came_up_is_no_press()
        {
            var watch = new TypingWatch();
            watch.Step(Look(false, read: true, reported: true), 0);
            watch.Step(Look(true, read: true, reported: true), 50);
            watch.Step(Look(true, read: true, reported: true), 100);
            Assert.Equal(0, watch.Reads);
            Assert.Equal(0, watch.Reports);
        }
    }
}
