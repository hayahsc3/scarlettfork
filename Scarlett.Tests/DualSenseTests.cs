using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class HatSwitchTests
    {
        [Fact]
        public void TheEighthsGoClockwiseFromUp()
        {
            // A pad declaring 0..7: up, then each eighth clockwise.
            for (int hat = 0; hat <= 7; hat++)
                Assert.Equal(hat, HatSwitch.Direction(hat, 0, 7));
        }

        [Fact]
        public void AValueOutsideTheRangeIsTheCenteredPosition()
        {
            // A DualSense's neutral is 8, outside the 0..7 it declares.
            Assert.Null(HatSwitch.Direction(8, 0, 7));
            Assert.Null(HatSwitch.Direction(-1, 0, 7));
        }

        [Fact]
        public void ARangeThatDoesNotStartAtZeroStillReadsTheEighths()
        {
            Assert.Equal(0, HatSwitch.Direction(1, 1, 8));
            Assert.Equal(4, HatSwitch.Direction(5, 1, 8));
            Assert.Equal(7, HatSwitch.Direction(8, 1, 8));
            Assert.Null(HatSwitch.Direction(9, 1, 8));
        }

        [Fact]
        public void AStraightDirectionCoversItselfOnly()
        {
            Assert.True(HatSwitch.Covers(HatSwitch.Up, HatSwitch.Up));
            Assert.False(HatSwitch.Covers(HatSwitch.Up, HatSwitch.Right));
            Assert.False(HatSwitch.Covers(HatSwitch.Up, HatSwitch.Down));
            Assert.False(HatSwitch.Covers(HatSwitch.Up, HatSwitch.Left));
        }

        [Fact]
        public void ADiagonalCoversTheTwoSidesBesideIt()
        {
            // Up-right counts for up and for right, but not for down or left.
            Assert.True(HatSwitch.Covers(1, HatSwitch.Up));
            Assert.True(HatSwitch.Covers(1, HatSwitch.Right));
            Assert.False(HatSwitch.Covers(1, HatSwitch.Down));
            Assert.False(HatSwitch.Covers(1, HatSwitch.Left));
        }

        [Fact]
        public void TheWrapAroundIsCovered()
        {
            // Up-left (7) counts for up and for left.
            Assert.True(HatSwitch.Covers(7, HatSwitch.Up));
            Assert.True(HatSwitch.Covers(7, HatSwitch.Left));
            Assert.False(HatSwitch.Covers(7, HatSwitch.Right));
            Assert.False(HatSwitch.Covers(7, HatSwitch.Down));
        }
    }

    public class DualSenseTests
    {
        [Fact]
        public void TheDualSenseAndTheEdgeArePlayStationPads()
        {
            Assert.True(DualSense.IsDualSense(0x054C, 0x0CE6));
            Assert.True(DualSense.IsDualSense(0x054C, 0x0DF2)); // DualSense Edge
        }

        [Fact]
        public void OtherPadsAreNot()
        {
            Assert.False(DualSense.IsDualSense(0x054C, 0x09CC)); // DualShock 4
            Assert.False(DualSense.IsDualSense(0x045E, 0x0B12)); // an Xbox pad
            Assert.False(DualSense.IsDualSense(0x0ACE, 0x0CE6)); // another vendor, the same product id
        }

        [Fact]
        public void AUsbDevicePathNamesThePad()
        {
            Assert.True(DualSense.IsDualSensePath(@"\\?\hid#vid_054c&pid_0ce6#5&2b2c1a2&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
            Assert.True(DualSense.IsDualSensePath(@"\\?\hid#vid_054c&pid_0df2#8&1f3d4e5&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}")); // the Edge
            // Whatever case the path comes in.
            Assert.True(DualSense.IsDualSensePath(@"\\?\USB#VID_054C&PID_0CE6#5&2B2C1A2&0&0000"));
        }

        [Fact]
        public void ABluetoothPathSaysNothingAndIsLeftToTheAttributes()
        {
            Assert.False(DualSense.IsDualSensePath(@"\\?\BTHENUM\DEV_5C497Dxxxxx_LVCMDS\7&1234&0&BLUETOOTHDEVICE#{00001801-0000-1000-8000-00805f9b34fb}"));
        }
    }
}