using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class PadArrivalsTests
    {
        private const string Go2 = @"\\?\HID#VID_17EF&PID_61EB&IG_04#a&2f0c1d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";

        [Fact]
        public void The_number_and_model_are_read_from_the_device_path()
        {
            Assert.Equal(("17EF:61EB", "IG_04"), PadArrivals.Parse(Go2));
            Assert.Equal(("045E:028E", "IG_0A"), PadArrivals.Parse(@"\\?\hid#vid_045e&pid_028e&ig_0a#7&1"));
            Assert.Null(PadArrivals.Parse(@"\\?\HID#VID_054C&PID_0CE6&MI_03#8&1"));
            Assert.Null(PadArrivals.Parse(""));
        }

        [Fact]
        public void Nothing_of_the_device_path_but_the_model_and_number_is_logged()
        {
            Assert.DoesNotContain("2f0c1d", new PadArrivals().Arrived(Go2, 0));
        }

        [Fact]
        public void Each_arrival_says_what_came_before_it()
        {
            var pads = new PadArrivals();
            Assert.Equal("no Xbox-compatible controller seen", pads.Describe(0));
            Assert.Contains("there when Scarlett started", pads.Arrived(Go2, 1_000));
            pads.Woke(100_000);
            Assert.Contains("arrived as IG_05, number 2 since Scarlett started: 4 s after a wake", pads.Arrived(Go2.Replace("IG_04", "IG_05"), 104_000));
            Assert.Contains("no wake or mode change", pads.Arrived(Go2, 160_000));
            Assert.Contains("(17EF:61EB before)", pads.Arrived(Go2.Replace("61EB", "61ED"), 161_000));
            Assert.Contains("17EF:61ED as IG_04, arrived 4 time(s) since Scarlett started, last 2.0 min ago", pads.Describe(281_000));
        }

        [Fact]
        public void Other_devices_do_not_count()
        {
            var pads = new PadArrivals();
            Assert.Null(pads.Arrived(@"\\?\HID#VID_17EF&PID_61EB&MI_01&Col03#a", 0));
            Assert.Equal("no Xbox-compatible controller seen", pads.Describe(10));
        }
    }
}
