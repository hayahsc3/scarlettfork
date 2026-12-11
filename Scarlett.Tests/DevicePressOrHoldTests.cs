using Scarlett.Services;
using Xunit;
using Kind = Scarlett.Services.DevicePressOrHold.Kind;

namespace Scarlett.Tests
{
    public class DevicePressOrHoldTests
    {
        private const string L = DeviceButtons.CommandCenter, R = DeviceButtons.Library, Y1 = DeviceButtons.Y1;
        private const long HoldMs = ControllerTapShortcut.LongPressMs;

        [Fact]
        public void WithNoHoldSetThePressGoesOnTheWayDown()
        {
            var gestures = new DevicePressOrHold();
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Down, false), gestures.Press(L, 1000, timed: false, layer: false));
            // Held long: still no hold, and the release says only that it came up.
            Assert.Empty(gestures.Tick(1000 + HoldMs * 4));
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Up, false), gestures.Release(L, 1000 + HoldMs * 4));
        }

        [Fact]
        public void ATimedButtonLetGoBeforeTheHoldTimePressesOnRelease()
        {
            var gestures = new DevicePressOrHold();
            Assert.Null(gestures.Press(L, 1000, timed: true, layer: false));
            Assert.Empty(gestures.Tick(1000 + HoldMs - 1));
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Tap, false), gestures.Release(L, 1000 + HoldMs - 1));
            Assert.Empty(gestures.Tick(1000 + HoldMs * 2));
        }

        [Fact]
        public void ATimedButtonHeldPastTheHoldTimeHoldsOnceAndNeverPresses()
        {
            var gestures = new DevicePressOrHold();
            Assert.Null(gestures.Press(R, 1000, timed: true, layer: false));
            Assert.Equal(new[] { new DevicePressOrHold.Gesture(R, Kind.Hold, false) }, gestures.Tick(1000 + HoldMs));
            Assert.Empty(gestures.Tick(1000 + HoldMs + 30));
            Assert.Null(gestures.Release(R, 1000 + HoldMs + 60));
        }

        [Fact]
        public void AReleaseAfterTheHoldTimeWithNoReportBetweenIsTheHold()
        {
            var gestures = new DevicePressOrHold();
            gestures.Press(L, 1000, timed: true, layer: true);
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Hold, true), gestures.Release(L, 1000 + HoldMs));
        }

        [Fact]
        public void TheLayerIsTakenOnTheWayDown()
        {
            var gestures = new DevicePressOrHold();
            gestures.Press(L, 1000, timed: true, layer: true);
            // The layer may be let go before the button; the press still carries it.
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Tap, true), gestures.Release(L, 1100));
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(Y1, Kind.Down, true), gestures.Press(Y1, 1200, timed: false, layer: true));
        }

        [Fact]
        public void CancellingFiresNothingAndKeepsUntimedReleases()
        {
            var gestures = new DevicePressOrHold();
            gestures.Press(L, 1000, timed: true, layer: false);
            gestures.Press(Y1, 1000, timed: false, layer: false);
            gestures.Cancel();
            Assert.Empty(gestures.Tick(1000 + HoldMs * 3));
            Assert.Null(gestures.Release(L, 1100));
            // The back button's keys still go up.
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(Y1, Kind.Up, false), gestures.Release(Y1, 1100));
            // A new press after it counts again.
            Assert.Null(gestures.Press(L, 2000, timed: true, layer: false));
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(L, Kind.Tap, false), gestures.Release(L, 2100));
        }

        [Fact]
        public void ButtonsAreTimedEachOnItsOwn()
        {
            var gestures = new DevicePressOrHold();
            gestures.Press(L, 1000, timed: true, layer: false);
            gestures.Press(R, 1300, timed: true, layer: false);
            Assert.Equal(new[] { new DevicePressOrHold.Gesture(L, Kind.Hold, false) }, gestures.Tick(1000 + HoldMs));
            Assert.Equal<DevicePressOrHold.Gesture?>(new DevicePressOrHold.Gesture(R, Kind.Tap, false), gestures.Release(R, 1000 + HoldMs + 10));
            // A second down without an up in between is the same press.
            Assert.Null(gestures.Press(L, 1000 + HoldMs + 20, timed: false, layer: false));
            Assert.Null(gestures.Release(L, 1000 + HoldMs + 30));
            Assert.Null(gestures.Release(L, 1000 + HoldMs + 40));
        }

        [Fact]
        public void TheLayerIsHeldWhileAnyRoleButtonIsDown()
        {
            var layer = new DeviceLayerHold();
            Assert.False(layer.Held);
            layer.Press(DeviceButtons.Y2, role: false);
            Assert.False(layer.Held);
            layer.Press(DeviceButtons.M3, role: true);
            layer.Press(DeviceButtons.Y3, role: true);
            Assert.True(layer.Held);
            layer.Release(DeviceButtons.M3);
            Assert.True(layer.Held);
            layer.Release(DeviceButtons.Y3);
            Assert.False(layer.Held);
            // A release of a button that never counted changes nothing; Clear lets everything go.
            layer.Press(DeviceButtons.M3, role: true);
            layer.Release(DeviceButtons.Y2);
            Assert.True(layer.Held);
            layer.Clear();
            Assert.False(layer.Held);
        }
    }
}
