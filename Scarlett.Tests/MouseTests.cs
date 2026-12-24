using Scarlett.Services;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class MouseTests
    {
        [Theory]
        [InlineData("A", PadButton.A, PadButton.A)]
        [InlineData("← / B", PadButton.B, PadButton.B)]
        [InlineData("A / B", PadButton.A, PadButton.A)]
        [InlineData("≡", PadButton.Menu, PadButton.Menu)]
        [InlineData("⧉", PadButton.View, PadButton.View)]
        [InlineData("LB / RB", PadButton.LB, PadButton.RB)]
        [InlineData("←→", PadButton.Left, PadButton.Right)]
        public void A_click_on_a_hint_is_its_button(string glyph, PadButton left, PadButton right) =>
            Assert.Equal((left, right), HintPress.Of(glyph));

        [Theory]
        [InlineData("↑↓")]
        [InlineData("↑↓←→")]
        public void Moving_around_is_no_click(string glyph) => Assert.Null(HintPress.Of(glyph));

        [Theory]
        [InlineData(0.52, 50)]
        [InlineData(0.53, 55)]
        [InlineData(0, 0)]
        [InlineData(1.4, 100)]
        [InlineData(-3, 0)]
        public void A_drag_goes_to_the_nearest_step(double to, int expected)
        {
            int value = 25;
            new SliderDrag().To(to, () => value / 100.0, dir => value = Math.Clamp(value + dir * 5, 0, 100));
            Assert.Equal(expected, value);
        }

        [Fact]
        public void A_pointer_resting_between_two_steps_changes_nothing_more()
        {
            int value = 0, steps = 0;
            var drag = new SliderDrag();
            void Step(int dir) { value += dir * 10; steps++; }
            drag.To(0.34, () => value / 100.0, Step);
            Assert.Equal(30, value);
            int before = steps;
            Assert.False(drag.To(0.34, () => value / 100.0, Step));
            Assert.Equal(before, steps);
        }

        [Fact]
        public void Uneven_steps_and_a_value_that_is_held_back_end()
        {
            var speeds = new List<double> { 0, 0.1, 0.4, 1 };
            int at = 0;
            new SliderDrag().To(0.9, () => speeds[at], dir => at = Math.Clamp(at + dir, 0, 3));
            Assert.Equal(3, at);
            Assert.False(new SliderDrag().To(0.9, () => 0.2, _ => { }));
        }
    }
}
