using System;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>How many steps Quicker trackpad sends for one of Windows' own (TrackpadStartSpeed).</summary>
    public sealed class TrackpadStartSpeedTests
    {
        [Theory]
        [InlineData(5)]
        [InlineData(10)] // Windows' own values
        [InlineData(20)]
        public void EqualSpeedsNeedNoFactor(int speed) => Assert.Equal(1, TrackpadStartSpeed.Factor(speed, speed, enhanced: true));

        [Theory]
        [InlineData(20, 10, 1.56)]
        [InlineData(10, 20, 0.64)]
        [InlineData(15, 5, 2.02)]
        public void AFasterTouchpadSendsMoreAndAFasterMouseLess(int touchpad, int mouse, double factor) =>
            Assert.Equal(factor, TrackpadStartSpeed.Factor(touchpad, mouse, enhanced: true)!.Value, 2);

        [Theory]
        [InlineData(4, 5)]
        [InlineData(5, 4)]
        [InlineData(21, 20)]
        [InlineData(20, 21)]
        [InlineData(5, 20)] // measured, but the pointer went too far
        public void SpeedsItDoesNotFitSendNothing(int touchpad, int mouse) => Assert.Null(TrackpadStartSpeed.Factor(touchpad, mouse, enhanced: true));

        [Fact]
        public void WithoutPointerPrecisionNothingIsSent() => Assert.Null(TrackpadStartSpeed.Factor(touchpad: 10, mouse: 10, enhanced: false));

        [Fact]
        public void TheFactorChangesHowFarTheSameFingerGoes()
        {
            var rules = new TrackpadStartRules { Speed = 2 };
            int sent = 0;
            for (int i = 0; i <= 10; i++) sent += rules.Report([new PadFinger(1, true, true, 2 + i, 14)], 1000 + 4 * i, false).X;
            sent += rules.Report([], 1044, false).X;
            Assert.InRange(sent, 265, 267); // 10 mm at 26.66 steps
        }
    }
}
