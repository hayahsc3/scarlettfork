using Scarlett.Services;
using System;
using Windows.Gaming.Input;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Which button a pad's report means (PadButtonNumbers). In a game this reading is the only one Scarlett gets, so a
    /// wrong number here is a mapped key on the wrong button, or the menu's A closing it.
    /// </summary>
    public sealed class PadButtonNumbersTests
    {
        [Theory]
        [InlineData(1, "A")]
        [InlineData(2, "B")]
        [InlineData(3, "X")]
        [InlineData(4, "Y")]
        [InlineData(5, "LeftShoulder")]
        [InlineData(6, "RightShoulder")]
        [InlineData(7, "View")]
        [InlineData(8, "Menu")]
        [InlineData(9, "LeftThumbstick")]
        [InlineData(10, "RightThumbstick")]
        [InlineData(11, "None")] // the Xbox button on an Xbox Ally, read on its own
        [InlineData(0, "None")]
        public void AnXboxPadsButtonsAreInXboxOrder(int number, string button) =>
            Assert.Equal(button, PadButtonNumbers.Xbox((ushort)number).ToString());

        [Theory]
        [InlineData(1, "X")]     // Square
        [InlineData(2, "A")]     // Cross
        [InlineData(3, "B")]     // Circle
        [InlineData(4, "Y")]     // Triangle
        [InlineData(5, "LeftShoulder")]
        [InlineData(6, "RightShoulder")]
        [InlineData(7, "None")]  // L2 and R2 are read as triggers
        [InlineData(8, "None")]
        [InlineData(9, "View")]  // Create
        [InlineData(10, "Menu")] // Options
        [InlineData(11, "LeftThumbstick")]
        [InlineData(12, "RightThumbstick")]
        [InlineData(13, "None")] // PS, read on its own
        [InlineData(14, "None")] // the touch pad's click
        public void APlayStationPadsButtonsAreTheXboxOnesOpposite(int number, string button) =>
            Assert.Equal(button, PadButtonNumbers.PlayStation((ushort)number).ToString());

        [Fact]
        public void ThePsButtonIsNumberThirteen() => Assert.Equal(13, PadButtonNumbers.PlayStationGuide);

        [Theory]
        [InlineData("DPadUp", 0x0001)]
        [InlineData("DPadDown", 0x0002)]
        [InlineData("DPadLeft", 0x0004)]
        [InlineData("DPadRight", 0x0008)]
        [InlineData("Menu", 0x0010)]
        [InlineData("View", 0x0020)]
        [InlineData("LeftThumbstick", 0x0040)]
        [InlineData("RightThumbstick", 0x0080)]
        [InlineData("LeftShoulder", 0x0100)]
        [InlineData("RightShoulder", 0x0200)]
        [InlineData("A", 0x1000)]
        [InlineData("B", 0x2000)]
        [InlineData("X", 0x4000)]
        [InlineData("Y", 0x8000)]
        public void EveryButtonHasItsXInputBitBothWays(string name, int bit)
        {
            var button = Enum.Parse<GamepadButtons>(name);
            Assert.Equal(bit, PadButtonNumbers.ToXInput(button));
            // No menu uses the stick clicks, so XInput's are left out there.
            Assert.Equal(name.EndsWith("Thumbstick") ? GamepadButtons.None : button, PadButtonNumbers.FromXInput((ushort)bit));
        }

        [Fact]
        public void ButtonsHeldTogetherAllCount()
        {
            Assert.Equal(0x1101, PadButtonNumbers.ToXInput(GamepadButtons.A | GamepadButtons.LeftShoulder | GamepadButtons.DPadUp));
            Assert.Equal(GamepadButtons.View | GamepadButtons.Menu | GamepadButtons.Y, PadButtonNumbers.FromXInput(0x8030));
        }
    }

    /// <summary>
    /// The controller's own reports standing in where Windows lists the controller and reads nothing from it (a Legion Go
    /// 2 after a sleep): without this no press reaches Scarlett's screens.
    /// </summary>
    public sealed class RawReportsStandInTests
    {
        private const long T = 1_000_000;
        private const GamepadButtons NoButton = GamepadButtons.None, A = GamepadButtons.A;

        private static RawReportsStandIn Started()
        {
            var raw = new RawReportsStandIn();
            raw.Start();
            raw.Look(pressed: false, NoButton, pressing: false, T - 16);
            return raw;
        }

        [Fact]
        public void APressWindowsNeverShowsHandsTheReadingToTheReports()
        {
            var raw = Started();
            Assert.Equal(RawReportsStandIn.Turn.Began, raw.Look(false, A, false, T));
            Assert.False(raw.StandIn);
            Assert.Equal(RawReportsStandIn.Turn.None, raw.Look(false, A, false, T + 48));
            Assert.Equal(RawReportsStandIn.Turn.Took, raw.Look(false, A, false, T + 64));
            Assert.True(raw.StandIn, "the press never reached Windows' reading and the controller stays dead in Scarlett");
        }

        [Fact]
        public void AStickPushedCountsAsAPressToo()
        {
            var raw = Started();
            raw.Look(false, NoButton, pressing: true, T);
            raw.Look(false, NoButton, pressing: true, T + 64);
            Assert.True(raw.StandIn);
        }

        [Fact]
        public void AQuickTapAlreadyOverCounts()
        {
            var raw = Started();
            raw.Look(false, A, false, T);
            raw.Look(false, NoButton, false, T + 16);
            raw.Look(false, NoButton, false, T + 64);
            Assert.True(raw.StandIn);
        }

        [Fact]
        public void APressWindowsShowsAMomentLaterChangesNothing()
        {
            var raw = Started();
            raw.Look(false, A, false, T);
            Assert.Equal(RawReportsStandIn.Turn.None, raw.Look(pressed: true, A, false, T + 32));
            // Let go: the wait begun before doesn't go on.
            raw.Look(false, NoButton, false, T + 80);
            raw.Look(false, NoButton, false, T + 200);
            Assert.False(raw.StandIn, "both readings would count the same press");
        }

        [Fact]
        public void WindowsReadingTheControllerAgainTakesOver()
        {
            var raw = Started();
            raw.Look(false, A, false, T);
            raw.Look(false, A, false, T + 64);
            Assert.Equal(RawReportsStandIn.Turn.None, raw.Look(false, NoButton, false, T + 500));
            Assert.True(raw.StandIn); // kept between presses
            Assert.Equal(RawReportsStandIn.Turn.GaveBack, raw.Look(pressed: true, A, false, T + 600));
            Assert.False(raw.StandIn);
        }

        [Fact]
        public void ASwitchLeftOnNeverCounts()
        {
            // A flight stick's switch, down before the reader's first look and for ever after.
            var raw = new RawReportsStandIn();
            raw.Start();
            for (int i = 0; i < 20; i++) raw.Look(false, GamepadButtons.Y, pressing: true, T + i * 16);
            Assert.False(raw.StandIn);
        }

        [Fact]
        public void StoppingForgetsIt()
        {
            var raw = Started();
            raw.Look(false, A, false, T);
            raw.Look(false, A, false, T + 64);
            raw.Stop();
            Assert.False(raw.StandIn);
            // Started again with the button still down: that is no new press.
            raw.Start();
            raw.Look(false, A, false, T + 1000);
            raw.Look(false, A, false, T + 1100);
            Assert.False(raw.StandIn);
        }
    }
}
