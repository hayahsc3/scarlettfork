using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The Legion controllers' lighting and vibration reports, byte for byte, built from the layouts the
    /// Linux hid-lenovo-go / hid-lenovo-go-s drivers, Handheld Daemon, Handheld Companion and LegionGoRemapper document;
    /// the mappings from Scarlett's settings; and how replies are recognized.
    /// </summary>
    public sealed class LegionControllerTests
    {
        /// <summary>A 64-byte report that starts with <paramref name="hex"/> and is zeros after.</summary>
        private static void AssertReport(string hex, byte[] report)
        {
            var body = hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => byte.Parse(b, NumberStyles.HexNumber)).ToArray();
            Assert.Equal(64, report.Length);
            Assert.Equal(LegionControllerReports.Hex(body, body.Length), LegionControllerReports.Hex(report, body.Length));
            Assert.All(report.Skip(body.Length), b => Assert.Equal(0, b));
        }

        private static void AssertCommands(LegionCommand[] commands, params string[] hex)
        {
            Assert.Equal(hex.Length, commands.Length);
            for (int i = 0; i < hex.Length; i++) AssertReport(hex[i], commands[i].Bytes);
        }

        private static StickLighting Lighting(bool on = true, int brightness = 3, string colour = "red", string effect = StickLightingReports.Static) =>
            new() { On = on, Brightness = brightness, Colour = colour, Effect = effect };

        // ── Which protocol ──────────────────────────────────────────────

        [Theory]
        [InlineData(0x17EF, 0x6182, LegionProtocol.GoLegacy)]
        [InlineData(0x17EF, 0x6185, LegionProtocol.GoLegacy)]
        [InlineData(0x17EF, 0x61EB, LegionProtocol.Go2025)]
        [InlineData(0x17EF, 0x61EE, LegionProtocol.Go2025)]
        [InlineData(0x1A86, 0xE310, LegionProtocol.GoS)]
        [InlineData(0x1A86, 0xE311, LegionProtocol.GoS)]
        public void TheProtocolFollowsTheProductId(int vid, int pid, object expected) =>
            Assert.Equal((LegionProtocol)expected, LegionControllerReports.ProtocolFor((ushort)vid, (ushort)pid));

        [Theory]
        [InlineData(0x17EF, 0x6181)]
        [InlineData(0x17EF, 0x6186)]
        [InlineData(0x17EF, 0x61EA)]
        [InlineData(0x1A86, 0xE312)]
        [InlineData(0x0B05, 0x1B4C)]   // an Ally's controller
        public void OtherDevicesHaveNone(int vid, int pid) =>
            Assert.Null(LegionControllerReports.ProtocolFor((ushort)vid, (ushort)pid));

        [Fact]
        public void ReadsIdsAndInterfaceFromADevicePath()
        {
            Assert.Equal<(ushort, ushort, int?)?>(((ushort)0x1A86, (ushort)0xE310, (int?)3),
                LegionControllerReports.ParsePath(@"\\?\hid#vid_1a86&pid_e310&mi_03#8&2b5f9a1e&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
            Assert.Equal<(ushort, ushort, int?)?>(((ushort)0x17EF, (ushort)0x61EB, (int?)null),
                LegionControllerReports.ParsePath(@"\\?\HID#VID_17EF&PID_61EB&Col03#7&1&0002#{4d1e55b2-f16f-11cf-88cb-001111000030}"));
            Assert.Null(LegionControllerReports.ParsePath(@"\\?\hid#something_else"));
            Assert.Null(LegionControllerReports.ParsePath(null));
        }

        // ── Older Go firmware ───────────────────────────────────────────

        [Fact]
        public void OlderFirmwareReportsMatchTheSources()
        {
            // 05 0C 72 01 <dev> <mode> R G B <brightness> <period> <profile> 01 (Handheld Daemon's rgb_set_profile).
            AssertReport("05 0C 72 01 03 01 FF 00 00 3F 20 03 01", LegionControllerReports.LegacyRgbProfile(3, 1, 255, 0, 0, 63, 32, 3));
            AssertReport("05 06 73 02 04 03 01", LegionControllerReports.LegacyRgbLoad(4, 3));
            AssertReport("05 06 70 02 03 00 01", LegionControllerReports.LegacyRgbEnable(3, false));
            AssertReport("05 06 70 02 04 01 01", LegionControllerReports.LegacyRgbEnable(4, true));
            // LegionGoRemapper's create_vibration_command.
            AssertReport("05 06 67 02 04 02 01", LegionControllerReports.LegacyVibration(4, 2));
            AssertReport("05 06 67 02 03 03 01", LegionControllerReports.LegacyVibration(3, 9));
        }

        [Fact]
        public void OlderFirmwareLightsAreSetOnBothControllers()
        {
            var look = LegionControllerReports.LookFor(Lighting(colour: "red", brightness: 3), dark: false);
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.GoLegacy, look).ToArray(),
                "05 0C 72 01 03 01 FF 00 00 3F 20 03 01",
                "05 0C 72 01 04 01 FF 00 00 3F 20 03 01",
                "05 06 73 02 03 03 01",
                "05 06 73 02 04 03 01",
                "05 06 70 02 03 01 01",
                "05 06 70 02 04 01 01");
            Assert.All(LegionControllerReports.LightsCommands(LegionProtocol.GoLegacy, look), c => Assert.False(c.ExpectsReply));
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.GoLegacy, LegionLook.Off).ToArray(),
                "05 06 70 02 03 00 01",
                "05 06 70 02 04 00 01");
        }

        // ── 2025 Go firmware and the Go 2 ───────────────────────────────

        [Fact]
        public void NewerFirmwareLightsFollowTheKernelDriver()
        {
            var look = LegionControllerReports.LookFor(Lighting(colour: "blue", brightness: 2, effect: StickLightingReports.Breathing), dark: false);
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.Go2025, look, setCustomMode: true).ToArray(),
                "05 00 10 02 00 02",                    // SET_RGB_CFG LIGHT_MODE_SEL custom
                "05 00 10 03 00 03",                    // LIGHT_PROFILE_SEL 3
                "05 00 10 06 00 01 00 00 FF 2D 32",     // USR_LIGHT_PROFILE_3: breathe, blue, 45%, speed byte 50
                "05 00 04 08 00 01");                   // SET_FEATURE_STATUS FEATURE_LIGHT_ENABLE true
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.Go2025, look).ToArray(),
                "05 00 10 03 00 03", "05 00 10 06 00 01 00 00 FF 2D 32", "05 00 04 08 00 01");
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.Go2025, LegionLook.Off).ToArray(), "05 00 04 08 00 02");
            Assert.All(LegionControllerReports.LightsCommands(LegionProtocol.Go2025, look), c => Assert.True(c.ExpectsReply));
        }

        [Fact]
        public void NewerFirmwareReadsAndVibration()
        {
            AssertCommands(LegionControllerReports.ReadLightsCommands(LegionProtocol.Go2025).ToArray(),
                "05 00 0F 02 00", "05 00 0F 03 00", "05 00 03 08 00");
            AssertReport("05 00 0F 06 00", LegionControllerReports.ReadProfileCommand(LegionProtocol.Go2025, 3)!.Bytes);
            AssertReport("05 00 03 08 00", LegionControllerReports.ReadLightsOnCommand(LegionProtocol.Go2025)!.Bytes);
            AssertReport("05 00 05 02 00", LegionControllerReports.ReadVibrationCommand(LegionProtocol.Go2025)!.Bytes);
            AssertCommands(LegionControllerReports.VibrationCommands(LegionProtocol.Go2025, LegionVibration.High).ToArray(), "05 00 06 02 00 04");
            AssertCommands(LegionControllerReports.VibrationCommands(LegionProtocol.Go2025, LegionVibration.Off).ToArray(), "05 00 06 02 00 01");
            Assert.Null(LegionControllerReports.ReadProfileCommand(LegionProtocol.Go2025, 0));
        }

        [Fact]
        public void OlderFirmwareVibrationIsSentToBothControllersAndHasNoReads()
        {
            AssertCommands(LegionControllerReports.VibrationCommands(LegionProtocol.GoLegacy, LegionVibration.Medium).ToArray(),
                "05 06 67 02 03 02 01", "05 06 67 02 04 02 01");
            Assert.Empty(LegionControllerReports.ReadLightsCommands(LegionProtocol.GoLegacy));
            Assert.Null(LegionControllerReports.ReadVibrationCommand(LegionProtocol.GoLegacy));
            Assert.Null(LegionControllerReports.ReadLightsOnCommand(LegionProtocol.GoLegacy));
        }

        // ── Touchpad ────────────────────────────────────────────────────

        [Fact]
        public void NewerFirmwareSwitchesTheTouchpadAsAFeature()
        {
            // The kernel's GET/SET_FEATURE_STATUS with FEATURE_TOUCHPAD_ENABLE (7), device byte 0, 1 true / 2 false.
            AssertReport("05 00 03 07 00", LegionControllerReports.ReadTouchpadCommand(LegionProtocol.Go2025)!.Bytes);
            AssertCommands(LegionControllerReports.TouchpadCommands(LegionProtocol.Go2025, true).ToArray(), "05 00 04 07 00 01");
            AssertCommands(LegionControllerReports.TouchpadCommands(LegionProtocol.Go2025, false).ToArray(), "05 00 04 07 00 02");
            Assert.All(LegionControllerReports.TouchpadCommands(LegionProtocol.Go2025, true), c => Assert.True(c.ExpectsReply));
            var read = LegionControllerReports.ReadTouchpadCommand(LegionProtocol.Go2025)!;
            Assert.Equal((byte)0x03, read.ReplyCmd);
            Assert.Equal((byte)0x07, read.ReplySub);
        }

        [Fact]
        public void OlderFirmwareSwitchesTheTouchpadOnTheRightControllerAndCantReadIt()
        {
            // LegionGoRemapper: 05 06 6B 02 04 <1 on, 0 off> 01.
            AssertCommands(LegionControllerReports.TouchpadCommands(LegionProtocol.GoLegacy, true).ToArray(), "05 06 6B 02 04 01 01");
            AssertCommands(LegionControllerReports.TouchpadCommands(LegionProtocol.GoLegacy, false).ToArray(), "05 06 6B 02 04 00 01");
            Assert.All(LegionControllerReports.TouchpadCommands(LegionProtocol.GoLegacy, false), c => Assert.False(c.ExpectsReply));
            Assert.Null(LegionControllerReports.ReadTouchpadCommand(LegionProtocol.GoLegacy));
        }

        [Fact]
        public void TheGoSHasNoTouchpadCommand()
        {
            Assert.Empty(LegionControllerReports.TouchpadCommands(LegionProtocol.GoS, true));
            Assert.Null(LegionControllerReports.ReadTouchpadCommand(LegionProtocol.GoS));
        }

        [Fact]
        public void TouchpadRepliesRead()
        {
            byte[] Reply(params byte[] bytes) { var r = new byte[64]; bytes.CopyTo(r, 0); return r; }
            // A read's answer carries the state in its first data byte.
            var on = Reply(0x04, 0x00, 0x03, 0x07, 0x00, 0x01);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, on, 0x03, 0x07));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, on, 0x03, 0x08)); // not the lights
            Assert.True(LegionControllerReports.TouchpadOnOf(LegionProtocol.Go2025, LegionControllerReports.ReplyData(LegionProtocol.Go2025, on)[0]));
            var off = Reply(0x04, 0x00, 0x03, 0x07, 0x00, 0x02);
            Assert.False(LegionControllerReports.TouchpadOnOf(LegionProtocol.Go2025, LegionControllerReports.ReplyData(LegionProtocol.Go2025, off)[0]));
            Assert.Null(LegionControllerReports.TouchpadOnOf(LegionProtocol.Go2025, 0)); // unknown
            Assert.Null(LegionControllerReports.TouchpadOnOf(LegionProtocol.GoLegacy, 1));
            // A set's answer: first data byte 0 when taken.
            var set = Reply(0x04, 0x00, 0x04, 0x07, 0x00, 0x00);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, set, 0x04, 0x07));
            Assert.True(LegionControllerReports.Taken(LegionControllerReports.ReplyData(LegionProtocol.Go2025, set)));
        }

        // ── Legion Go S ─────────────────────────────────────────────────

        [Fact]
        public void GoSLightsFollowHandheldDaemonsOrder()
        {
            var look = LegionControllerReports.LookFor(Lighting(colour: "green", brightness: 1, effect: StickLightingReports.Rainbow), dark: false);
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.GoS, look, setCustomMode: true).ToArray(),
                "04 06 01",                 // lights on
                "10 01 01",                 // custom mode (kernel)
                "10 02 03",                 // load profile 3
                "10 05 03 00 FF 00 0F 32"); // profile 3: rainbow, green, 15%, speed 50
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.GoS, look).ToArray(),
                "04 06 01", "10 02 03", "10 05 03 00 FF 00 0F 32");
            AssertCommands(LegionControllerReports.LightsCommands(LegionProtocol.GoS, LegionLook.Off).ToArray(), "04 06 00");
        }

        [Fact]
        public void GoSReadsLightsAndHasNoVibration()
        {
            AssertCommands(LegionControllerReports.ReadLightsCommands(LegionProtocol.GoS).ToArray(), "0F 01", "0F 02", "03 06");
            AssertReport("0F 05", LegionControllerReports.ReadProfileCommand(LegionProtocol.GoS, 3)!.Bytes);
            Assert.Empty(LegionControllerReports.VibrationCommands(LegionProtocol.GoS, LegionVibration.Low));
            Assert.Null(LegionControllerReports.ReadVibrationCommand(LegionProtocol.GoS));
        }

        [Theory]
        [InlineData(@"\\?\HID#VID_17EF&PID_61EB&MI_03#8&c1a611f&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", true)] // a Go 2's, as Windows listed it
        [InlineData(@"\\?\HID#VID_17EF&PID_61ED&MI_03#8&c1a611f&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", true)] // the same in another mode
        [InlineData(@"\\?\HID#VID_17EF&PID_61EB&MI_02#8&c1a611f&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", false)] // its settings collection
        [InlineData(@"\\?\HID#VID_0B05&PID_1B4C&MI_03#8&c1a611f&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", false)] // an Ally's
        [InlineData(@"\\?\HID#VID_17EF&PID_60EE&MI_03#8&c1a611f&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", false)] // another Lenovo device
        [InlineData(null, false)]
        public void FindsTheControllersLampArray(string? path, bool own) =>
            Assert.Equal(own, LegionControllerReports.IsControllerLampArray(path));

        // ── Mappings ────────────────────────────────────────────────────

        [Theory]
        [InlineData(StickLightingReports.Static, 1, 0)]
        [InlineData(StickLightingReports.Breathing, 2, 1)]
        [InlineData(StickLightingReports.ColourCycle, 3, 2)]   // dynamic / chroma
        [InlineData(StickLightingReports.Rainbow, 4, 3)]       // spiral / rainbow
        public void EffectsMapOntoEachProtocol(string effect, int legacy, int newer)
        {
            int index = StickLightingReports.EffectIndex(effect);
            Assert.Equal(legacy, LegionControllerReports.EffectByte(LegionProtocol.GoLegacy, index));
            Assert.Equal(newer, LegionControllerReports.EffectByte(LegionProtocol.Go2025, index));
            Assert.Equal(newer, LegionControllerReports.EffectByte(LegionProtocol.GoS, index));
        }

        [Theory]
        [InlineData(1, 9, 15)]
        [InlineData(2, 28, 45)]
        [InlineData(3, 63, 100)]
        public void BrightnessLevelsMapOntoEachRange(int level, int legacy, int newer)
        {
            var look = LegionControllerReports.LookFor(Lighting(brightness: level), dark: false);
            Assert.Equal(legacy, LegionControllerReports.BrightnessByte(LegionProtocol.GoLegacy, look.Percent));
            Assert.Equal(newer, LegionControllerReports.BrightnessByte(LegionProtocol.Go2025, look.Percent));
            Assert.Equal(newer, LegionControllerReports.BrightnessByte(LegionProtocol.GoS, look.Percent));
        }

        [Fact]
        public void LooksCarryTheFullColourAndGoOffWhenDarkOrOff()
        {
            Assert.Equal(new LegionLook(true, 1, 0, 0, 255, 45),
                LegionControllerReports.LookFor(Lighting(colour: "blue", brightness: 2, effect: StickLightingReports.Breathing), dark: false));
            Assert.Equal(LegionLook.Off, LegionControllerReports.LookFor(Lighting(), dark: true));
            Assert.Equal(LegionLook.Off, LegionControllerReports.LookFor(Lighting(on: false), dark: false));
            // An unknown colour and effect: white and static, as on the Ally.
            Assert.Equal(new LegionLook(true, 0, 255, 255, 255, 100), LegionControllerReports.LookFor(Lighting(colour: "??", effect: "??"), dark: false));
        }

        [Theory]
        [InlineData(0, LegionVibration.Off)]
        [InlineData(10, LegionVibration.Low)]
        [InlineData(30, LegionVibration.Low)]
        [InlineData(40, LegionVibration.Medium)]
        [InlineData(70, LegionVibration.Medium)]
        [InlineData(80, LegionVibration.High)]
        [InlineData(90, LegionVibration.High)]
        public void VibrationPercentagesMapOntoLevels(int percent, object expected) =>
            Assert.Equal((LegionVibration)expected, LegionControllerReports.VibrationFor(percent));

        [Fact]
        public void FullVibrationIsTheDevicesOwn() => Assert.Null(LegionControllerReports.VibrationFor(100));

        [Theory]
        [InlineData(LegionVibration.Off, 0, 1)]
        [InlineData(LegionVibration.Low, 1, 2)]
        [InlineData(LegionVibration.Medium, 2, 3)]
        [InlineData(LegionVibration.High, 3, 4)]
        public void VibrationLevelsRoundTrip(object level, int legacy, int newer)
        {
            var strength = (LegionVibration)level;
            Assert.Equal(legacy, LegionControllerReports.VibrationByte(LegionProtocol.GoLegacy, strength));
            Assert.Equal(newer, LegionControllerReports.VibrationByte(LegionProtocol.Go2025, strength));
            Assert.Equal(strength, LegionControllerReports.VibrationOf(LegionProtocol.GoLegacy, (byte)legacy));
            Assert.Equal(strength, LegionControllerReports.VibrationOf(LegionProtocol.Go2025, (byte)newer));
        }

        [Fact]
        public void UnknownVibrationValuesReadAsUnknown()
        {
            Assert.Null(LegionControllerReports.VibrationOf(LegionProtocol.Go2025, 0));
            Assert.Null(LegionControllerReports.VibrationOf(LegionProtocol.Go2025, 5));
            Assert.Null(LegionControllerReports.VibrationOf(LegionProtocol.GoLegacy, 4));
            Assert.Null(LegionControllerReports.VibrationOf(LegionProtocol.GoS, 1));
        }

        [Fact]
        public void LightsOnValuesFollowEachProtocolsBooleans()
        {
            Assert.True(LegionControllerReports.LightsOnOf(LegionProtocol.Go2025, 1));
            Assert.False(LegionControllerReports.LightsOnOf(LegionProtocol.Go2025, 2));
            Assert.Null(LegionControllerReports.LightsOnOf(LegionProtocol.Go2025, 0));
            Assert.True(LegionControllerReports.LightsOnOf(LegionProtocol.GoS, 1));
            Assert.False(LegionControllerReports.LightsOnOf(LegionProtocol.GoS, 0));
            Assert.True(LegionControllerReports.IsCustomMode(LegionProtocol.Go2025, 2));
            Assert.False(LegionControllerReports.IsCustomMode(LegionProtocol.Go2025, 1));
            Assert.True(LegionControllerReports.IsCustomMode(LegionProtocol.GoS, 1));
            Assert.False(LegionControllerReports.IsCustomMode(LegionProtocol.GoS, 0));
        }

        // ── Replies ─────────────────────────────────────────────────────

        [Fact]
        public void GoRepliesAreToldApartFromButtonReports()
        {
            // As a Legion Go 2 answered (2026-12-11): input report 0x04, MCU id 0, command, sub-command, device, data.
            var reply = new byte[64];
            new byte[] { 0x04, 0x00, 0x05, 0x02, 0x00, 0x03 }.CopyTo(reply, 0);       // GET_MOTOR_CFG intensity: medium
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, reply, 0x05, 0x02));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, reply, 0x05, 0x03));
            Assert.Equal(3, LegionControllerReports.ReplyData(LegionProtocol.Go2025, reply)[0]);

            var buttons = new byte[64];
            new byte[] { 0x04, 0x3C, 0x74 }.CopyTo(buttons, 0);                       // the Legion buttons' input report
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, buttons, 0x3C, 0x74));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, new byte[] { 0x05, 0x00, 0x05 }, 0x05, 0x02));

            var go2Status = new byte[64];                                            // the Go 2's own stream
            new byte[] { 0x04, 0x00, 0xA1, 0x64, 0x04, 0x64, 0x04 }.CopyTo(go2Status, 0);
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, go2Status, 0x05, 0x02));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, go2Status, 0x0F, 0x04));
        }

        [Fact]
        public void ReadsTheRepliesAGo2Gave()
        {
            // Each as the controller sent it (2026-12-11), report id first.
            byte[] Reply(params byte[] bytes) { var r = new byte[64]; bytes.CopyTo(r, 0); return r; }
            var version = Reply(0x04, 0x00, 0x02, 0x04, 0x01, 0x02, 0x60, 0x42, 0x2A);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, version, 0x02, 0x04));
            Assert.Equal(new byte[] { 0x02, 0x60, 0x42, 0x2A }, LegionControllerReports.ReplyData(LegionProtocol.Go2025, version)[..4]);

            var mode = LegionControllerReports.ReplyData(LegionProtocol.Go2025, Reply(0x04, 0x00, 0x0F, 0x02, 0x00, 0x02));
            Assert.True(LegionControllerReports.IsCustomMode(LegionProtocol.Go2025, mode[0]));
            var on = LegionControllerReports.ReplyData(LegionProtocol.Go2025, Reply(0x04, 0x00, 0x03, 0x08, 0x00, 0x01));
            Assert.True(LegionControllerReports.LightsOnOf(LegionProtocol.Go2025, on[0]));
            var vibration = LegionControllerReports.ReplyData(LegionProtocol.Go2025, Reply(0x04, 0x00, 0x05, 0x02, 0x00, 0x03));
            Assert.Equal(LegionVibration.Medium, LegionControllerReports.VibrationOf(LegionProtocol.Go2025, vibration[0]));
            // Profile 1: monochrome, colour 3E 8D DD, brightness 80, speed byte 0.
            var profile = Reply(0x04, 0x00, 0x0F, 0x04, 0x00, 0x00, 0x3E, 0x8D, 0xDD, 0x50, 0x00);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, profile, 0x0F, 0x04));
            Assert.Equal(new byte[] { 0x00, 0x3E, 0x8D, 0xDD, 0x50, 0x00 }, LegionControllerReports.ReplyData(LegionProtocol.Go2025, profile)[..6]);
        }

        [Fact]
        public void GoSRepliesCarryWindowsZeroReportId()
        {
            var reply = new byte[65];
            new byte[] { 0x00, 0x03, 0x07, 0x01 }.CopyTo(reply, 0);                   // GET_GAMEPAD_CFG IMU enable: true
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.GoS, reply, 0x03, 0x07));
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.GoS, reply, 0x03, 0x05));
            Assert.Equal(1, LegionControllerReports.ReplyData(LegionProtocol.GoS, reply)[0]);
            reply[0] = 0x01;
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.GoS, reply, 0x03, 0x07));
        }

        [Fact]
        public void ASetIsTakenWhenItsReplySaysZero()
        {
            Assert.True(LegionControllerReports.Taken(new byte[] { 0 }));
            Assert.False(LegionControllerReports.Taken(new byte[] { 1 }));
            Assert.False(LegionControllerReports.Taken(Array.Empty<byte>()));
            Assert.False(LegionControllerReports.Taken(null));
        }

        // ── Back buttons as controller buttons ──────────────────────────

        /// <summary>A remap report: 05 07 6C 02 &lt;controller&gt; &lt;button&gt; &lt;action&gt; 01, then 0xCD to 64 bytes.</summary>
        private static void AssertRemap(string hex, byte[] report)
        {
            var body = hex.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => byte.Parse(b, NumberStyles.HexNumber)).ToArray();
            Assert.Equal(64, report.Length);
            Assert.Equal(LegionControllerReports.Hex(body, body.Length), LegionControllerReports.Hex(report, body.Length));
            Assert.All(report.Skip(body.Length), b => Assert.Equal(LegionControllerReports.RemapFill, b));
        }

        [Fact]
        public void Y1AsAOnTheLeftControllerIsTheReportTriedOnAGo2()
        {
            byte action = LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.A)!.Value;
            AssertRemap("05 07 6C 02 03 1C 12 01", LegionControllerReports.Remap(LegionControllerReports.LegacyLeft, 0x1C, action));
            AssertRemap("05 07 6C 02 03 1C 00 01", LegionControllerReports.Remap(LegionControllerReports.LegacyLeft, 0x1C, LegionControllerReports.RemapAction(null)!.Value));
        }

        [Theory]
        [InlineData(DeviceButtons.Y1, (byte)0x03, (byte)0x1C)]
        [InlineData(DeviceButtons.Y2, (byte)0x03, (byte)0x1D)]
        [InlineData(DeviceButtons.Y3, (byte)0x04, (byte)0x1E)]
        [InlineData(DeviceButtons.M2, (byte)0x04, (byte)0x21)]
        [InlineData(DeviceButtons.M3, (byte)0x04, (byte)0x22)]
        public void EachRemappableButtonGoesToItsControllerAsDisabledAndAsB(string button, byte controller, byte code)
        {
            Assert.Equal(code, DeviceButtons.Extra(button)!.RemapCode);
            Assert.Equal(controller, LegionControllerReports.RemapController(code));
            var disabled = LegionControllerReports.RemapCommand(controller, code, 0x00, "disabled");
            AssertRemap($"05 07 6C 02 {controller:X2} {code:X2} 00 01", disabled.Bytes);
            var b = LegionControllerReports.RemapCommand(controller, code, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.B)!.Value, "B");
            AssertRemap($"05 07 6C 02 {controller:X2} {code:X2} 13 01", b.Bytes);
            Assert.True(b.ExpectsReply);
        }

        [Fact]
        public void EveryOfferedControllerButtonHasAnActionCode()
        {
            var codes = DeviceButtons.ControllerButtons.Select(id => LegionControllerReports.RemapAction(id)).ToList();
            Assert.All(codes, code => Assert.NotNull(code));
            Assert.Equal(codes.Count, codes.Distinct().Count());
            Assert.DoesNotContain((byte?)0x00, codes);
            Assert.Equal((byte)0x00, LegionControllerReports.RemapAction(null));
            // The ones checked against the list: A, View, Menu, the right trigger, the left stick's click.
            Assert.Equal((byte)0x12, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.A));
            Assert.Equal((byte)0x23, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.View));
            Assert.Equal((byte)0x24, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.Menu));
            Assert.Equal((byte)0x19, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.RT));
            Assert.Equal((byte)0x03, LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.LS));
            // Not offered, no code.
            Assert.Null(LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.LStick));
            Assert.Null(LegionControllerReports.RemapAction(Scarlett.Models.GamepadInputId.BackLeft));
        }

        [Fact]
        public void ReadsTheRemapRepliesAGo2Gave()
        {
            byte[] Reply(params byte[] bytes) { var r = new byte[64]; bytes.CopyTo(r, 0); return r; }
            var toLeft = LegionControllerReports.RemapCommand(LegionControllerReports.LegacyLeft, 0x1C, 0x12, "Y1 as A");
            var toRight = LegionControllerReports.RemapCommand(LegionControllerReports.LegacyRight, 0x1C, 0x00, "Y1 disabled");

            // Taken: 04 06 6C 02 03 01 01 (after Y1 → A and after Y1 → disabled, left controller).
            var taken = Reply(0x04, 0x06, 0x6C, 0x02, 0x03, 0x01, 0x01);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, taken, toLeft));
            Assert.True(LegionControllerReports.RemapTaken(LegionControllerReports.ReplyData(LegionProtocol.Go2025, taken)));
            // Not an answer to the command sent to the other controller.
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, taken, toRight));

            // Refused: 04 07 6C 02 04 00 04 01 (Y1 → disabled sent to the right controller).
            var refused = Reply(0x04, 0x07, 0x6C, 0x02, 0x04, 0x00, 0x04, 0x01);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, refused, toRight));
            Assert.False(LegionControllerReports.RemapTaken(LegionControllerReports.ReplyData(LegionProtocol.Go2025, refused)));

            // The same answer on the older firmware's ids, should it answer there.
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.GoLegacy, taken, toLeft));
            // No reply, or one that says something else: unknown.
            Assert.Null(LegionControllerReports.RemapTaken(null));
            Assert.Null(LegionControllerReports.RemapTaken(Array.Empty<byte>()));
            Assert.Null(LegionControllerReports.RemapTaken(new byte[] { 0x07 }));

            // The Go 2's own reports, and the 2025 replies, aren't remap answers.
            var go2Status = Reply(0x04, 0x00, 0xA1, 0x64, 0x04, 0x64, 0x04);
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, go2Status, toLeft));
            var touchpad = Reply(0x04, 0x00, 0x03, 0x07, 0x00, 0x01);
            Assert.False(LegionControllerReports.IsReply(LegionProtocol.Go2025, touchpad, toLeft));
            // A 2025 command still matches its own reply layout through the command overload.
            var read = new LegionCommand("read touchpad", new byte[64], 0x03, 0x07);
            Assert.True(LegionControllerReports.IsReply(LegionProtocol.Go2025, touchpad, read));
        }

        [Fact]
        public void EveryReportIs64Bytes()
        {
            var look = LegionControllerReports.LookFor(Lighting(), dark: false);
            foreach (LegionProtocol protocol in Enum.GetValues<LegionProtocol>())
            {
                foreach (var c in LegionControllerReports.LightsCommands(protocol, look, true)
                             .Concat(LegionControllerReports.LightsCommands(protocol, LegionLook.Off))
                             .Concat(LegionControllerReports.VibrationCommands(protocol, LegionVibration.Low))
                             .Concat(LegionControllerReports.TouchpadCommands(protocol, true))
                             .Concat(LegionControllerReports.TouchpadCommands(protocol, false))
                             .Concat(LegionControllerReports.ReadLightsCommands(protocol)))
                    Assert.Equal(LegionControllerReports.Length, c.Bytes.Length);
            }
            Assert.Equal(LegionControllerReports.Length, LegionControllerReports.Remap(LegionControllerReports.LegacyRight, 0x22, 0x24).Length);
        }
    }
}
