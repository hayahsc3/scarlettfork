using Scarlett.Services;
using System;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ExternalControllerRulesTests
    {
        private static readonly TimeSpan Never = TimeSpan.MaxValue;

        /// <summary>Another controller connected, the setting on, nothing held, nothing going on.</summary>
        private static ExternalControllerFacts Connected() => new(OtherConnected: true, Held: false, Wanted: true, Chosen: false,
            ScreenOff: false, SleepFlow: false, GameFrozen: false, SinceRemoved: Never, SinceWake: Never, SinceQuickResume: Never,
            OffFailed: false, BuiltInBack: false);

        private static BuiltInStep Step(ExternalControllerFacts facts) => ExternalControllerRules.Decide(facts).Step;

        [Fact]
        public void OnlyRealOtherGamepadsCount()
        {
            Assert.True(ExternalControllerRules.IsOtherController(0x045E, 0x0B13, builtIn: false, real360: false)); // Xbox Wireless Controller
            Assert.False(ExternalControllerRules.IsOtherController(0x0B05, 0x1B4C, builtIn: true, real360: false)); // an Ally's own
            Assert.False(ExternalControllerRules.IsOtherController(0x28DE, 0x11FF, builtIn: false, real360: true)); // Steam Input's virtual pad
            Assert.False(ExternalControllerRules.IsOtherController(0x045E, 0x028E, builtIn: false, real360: false)); // emulated Xbox 360 pad
            Assert.True(ExternalControllerRules.IsOtherController(0x045E, 0x028E, builtIn: false, real360: true)); // a real one, or an 8BitDo receiver
        }

        [Fact]
        public void GenericControllersAreToldApart()
        {
            Assert.True(ExternalControllerRules.IsGenericController(0x2DC8, builtIn: false, gamepad: false)); // 8BitDo over Bluetooth, plain HID
            Assert.False(ExternalControllerRules.IsGenericController(0x2DC8, builtIn: false, gamepad: true)); // the same pad in its Xbox mode
            Assert.False(ExternalControllerRules.IsGenericController(0x0B05, builtIn: true, gamepad: false)); // a handheld's own parts
            Assert.False(ExternalControllerRules.IsGenericController(0x054C, builtIn: false, gamepad: false)); // DualSense
            Assert.False(ExternalControllerRules.IsGenericController(0x28DE, builtIn: false, gamepad: false)); // Steam Input
        }

        [Fact]
        public void AnotherControllerTurnsTheBuiltInControlsOffOnce()
        {
            Assert.Equal(BuiltInStep.TurnOff, Step(Connected()));
            Assert.Equal(BuiltInStep.Nothing, Step(Connected() with { Held = true }));
            // Unless the setting is off, or the player turned them on for this connection.
            Assert.Equal(BuiltInStep.Nothing, Step(Connected() with { Wanted = false }));
            Assert.Equal(BuiltInStep.TurnOn, Step(Connected() with { Held = true, Wanted = false, Chosen = true }));
            // A switch-off that failed isn't tried again for the connection.
            Assert.Equal(BuiltInStep.Nothing, Step(Connected() with { OffFailed = true }));
        }

        [Fact]
        public void SwitchingOffWaitsForFrozenGamesAndSleep()
        {
            Assert.Equal(BuiltInStep.Wait, Step(Connected() with { GameFrozen = true }));
            var settling = ExternalControllerRules.Decide(Connected() with { SinceQuickResume = TimeSpan.FromSeconds(1) });
            Assert.Equal(BuiltInStep.Wait, settling.Step);
            Assert.Equal(ExternalControllerRules.ResumeSettle - TimeSpan.FromSeconds(1), settling.After);
            Assert.Equal(BuiltInStep.Wait, Step(Connected() with { SleepFlow = true }));
            Assert.Equal(BuiltInStep.Nothing, Step(Connected() with { ScreenOff = true }));
        }

        [Fact]
        public void TheBuiltInControlsComeBackOnceTheOtherControllerIsGone()
        {
            var gone = Connected() with { OtherConnected = false, Held = true };
            // A Bluetooth blip: wait a moment first.
            var blip = ExternalControllerRules.Decide(gone with { SinceRemoved = TimeSpan.FromSeconds(0.5) });
            Assert.Equal(BuiltInStep.Wait, blip.Step);
            Assert.Equal(TimeSpan.FromSeconds(1), blip.After);
            Assert.Equal(BuiltInStep.TurnOn, Step(gone with { SinceRemoved = TimeSpan.FromSeconds(2) }));
            // Just woken: the other controller gets time to connect again.
            Assert.Equal(BuiltInStep.Wait, Step(gone with { SinceRemoved = TimeSpan.FromSeconds(2), SinceWake = TimeSpan.FromSeconds(1) }));
            // A frozen game doesn't hold them back: no one is left without controls.
            Assert.Equal(BuiltInStep.TurnOn, Step(gone with { GameFrozen = true }));
            // Nothing held: only what was chosen for the connection is forgotten.
            Assert.Equal(BuiltInStep.Forget, Step(gone with { Held = false, Chosen = true }));
            Assert.Equal(BuiltInStep.Nothing, Step(gone with { Held = false }));
        }

        [Fact]
        public void BuiltInGamepadBackWhileHeldIsSwitchedOffAgain()
        {
            var back = Connected() with { Held = true, BuiltInBack = true };
            Assert.Equal(BuiltInStep.TurnOff, Step(back));
            Assert.Equal(BuiltInStep.Wait, Step(back with { GameFrozen = true }));
        }

        // ------------------------------------------------------------------ the pads Windows lists

        private static readonly ListedPad AllyPad = new(0x0B05, 0x1B4C, () => "ASUS ROG Ally"), LegionPad = new(0x17EF, 0x61EB, () => "Legion Controller"),
            Pad360 = new(0x045E, 0x028E, () => "Xbox 360 Controller for Windows"), XboxPad = new(0x045E, 0x0B13, () => "Xbox Wireless Controller");

        private static bool IsHandhelds(ushort vendor, ushort product) => (vendor, product) is (0x0B05, 0x1B4C) or (0x17EF, 0x61EB);

        private static string[] Names(int plugged360, string[] tied, params ListedPad[] pads) =>
            ExternalControllerRules.Others(pads, tied, IsHandhelds, () => plugged360).Select(o => o.Name).ToArray();

        [Fact]
        public void AHandheldsOwnPadNeverCountsAsAnotherController()
        {
            Assert.Empty(Names(0, Array.Empty<string>(), AllyPad));
            Assert.Empty(Names(0, Array.Empty<string>(), LegionPad));
            // 0.2.5: the handheld's own pad, shown as a wired Xbox 360 one, turned the controls off and on for ever.
            Assert.Empty(Names(0, Array.Empty<string>(), Pad360));
            Assert.Equal(new[] { "Xbox Wireless Controller" }, Names(0, Array.Empty<string>(), AllyPad, XboxPad, Pad360));
        }

        [Fact]
        public void OnlyAsManyXbox360PadsCountAsArePluggedIn()
        {
            // The handheld's own or a virtual one is listed beside the one plugged in.
            Assert.Single(Names(1, Array.Empty<string>(), Pad360, Pad360));
            Assert.Equal(2, Names(2, Array.Empty<string>(), Pad360, Pad360).Length);
            Assert.Single(Names(3, Array.Empty<string>(), Pad360));
        }

        [Fact]
        public void TheUsbDevicesAreOnlyLookedAtForAnXbox360PadAndOnce()
        {
            int asked = 0;
            int Count() { asked++; return 1; }
            Assert.Single(ExternalControllerRules.Others(new[] { AllyPad, XboxPad }, Array.Empty<string>(), IsHandhelds, Count));
            Assert.Equal(0, asked);
            Assert.Single(ExternalControllerRules.Others(new[] { Pad360, Pad360, Pad360 }, Array.Empty<string>(), IsHandhelds, Count));
            Assert.Equal(1, asked);
        }

        [Fact]
        public void APadThatDoesntCountIsNeverAskedForItsName()
        {
            // Windows can fail on a name, which ends the look: the controllers listed after it would be missed.
            var unnamed = AllyPad with { Name = () => throw new InvalidOperationException("asked for the handheld's own pad's name") };
            Assert.Equal(new[] { "Xbox Wireless Controller" }, Names(0, Array.Empty<string>(), unnamed, XboxPad));
        }

        [Fact]
        public void APadThatWentWithTheBuiltInControlsDoesntCountAgain()
        {
            Assert.Empty(Names(1, new[] { "045E:028E" }, Pad360));
            var other = Assert.Single(ExternalControllerRules.Others(new[] { Pad360, XboxPad }, new[] { "045E:028E" }, IsHandhelds, () => 1));
            Assert.Equal(("045E:0B13", "Xbox Wireless Controller"), other); // the id as it is kept for the next look
        }

        // ------------------------------------------------------------------ the loop guard

        [Fact]
        public void AControllerGoneRightAfterTheSwitchWasTheBuiltInControls()
        {
            Assert.True(ExternalControllerRules.WentWithBuiltIn(held: true, otherConnected: false, anyCounted: true, sinceOff: TimeSpan.FromSeconds(1)));
            // Unplugged later: a real one, which counts again when it is back.
            Assert.False(ExternalControllerRules.WentWithBuiltIn(held: true, otherConnected: false, anyCounted: true, sinceOff: TimeSpan.FromSeconds(5)));
            Assert.False(ExternalControllerRules.WentWithBuiltIn(held: true, otherConnected: true, anyCounted: true, sinceOff: TimeSpan.FromSeconds(1)));
            Assert.False(ExternalControllerRules.WentWithBuiltIn(held: false, otherConnected: false, anyCounted: true, sinceOff: TimeSpan.FromSeconds(1)));
            Assert.False(ExternalControllerRules.WentWithBuiltIn(held: true, otherConnected: false, anyCounted: false, sinceOff: TimeSpan.FromSeconds(1)));
            Assert.False(ExternalControllerRules.WentWithBuiltIn(held: true, otherConnected: false, anyCounted: true, sinceOff: Never));
        }

        // ------------------------------------------------------------------ which Xbox 360 pads are plugged in from outside

        private static string Judge(bool partOfThisPc, params string[] parents) => ExternalControllerRules.JudgeXbox360(partOfThisPc, parents, IsHandhelds);

        private const string Hub = @"USB\VID_05E3&PID_0610\5&2F3A1B7&0&2", RootHub = @"USB\ROOT_HUB30\4&1A2B3C4D&0&0", HostController = @"PCI\VEN_1022&DEV_15B9\4&2E";

        [Fact]
        public void APadOnAUsbPortOrADocksHubIsFromOutside()
        {
            Assert.Equal("external", Judge(false, RootHub, HostController));
            Assert.Equal("external", Judge(false, Hub, Hub, RootHub, HostController));
        }

        [Fact]
        public void AVirtualPadHangsOffItsDriver()
        {
            string verdict = Judge(false, @"ROOT\SYSTEM\0002", @"HTREE\ROOT\0");
            Assert.StartsWith("virtual", verdict);
            Assert.NotEqual(ExternalControllerRules.External, verdict);
        }

        [Fact]
        public void APadUnderTheHandheldsOwnControllerIsItsOwn()
        {
            Assert.StartsWith("handheld's own", Judge(false, @"USB\VID_0B05&PID_1B4C\0001", RootHub));
            Assert.StartsWith("handheld's own", Judge(false, Hub, @"USB\VID_17EF&PID_61EB&MI_00\7&1", RootHub));
            Assert.StartsWith("handheld's own", Judge(false, @"usb\vid_0b05&pid_1b4c\0001", RootHub));
        }

        [Fact]
        public void ABuiltInDeviceIsPartOfThePc() => Assert.Equal("part of this PC", Judge(true, RootHub));
    }
}
