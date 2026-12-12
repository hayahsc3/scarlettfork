using Scarlett.Services;
using System;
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
        public void AControllerThatShowsUpRightAfterAWakeWaitsForTheDeviceToSettle()
        {
            var justWoke = Connected() with { SinceWake = TimeSpan.FromSeconds(2) };
            Assert.Equal(BuiltInStep.Wait, Step(justWoke));
            Assert.Equal(ExternalControllerRules.WakeSettle - TimeSpan.FromSeconds(2), ExternalControllerRules.Decide(justWoke).After);
            Assert.Equal(BuiltInStep.TurnOff, Step(Connected() with { SinceWake = ExternalControllerRules.WakeSettle }));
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
    }
}
