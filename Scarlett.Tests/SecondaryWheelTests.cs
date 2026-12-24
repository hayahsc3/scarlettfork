using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.MouseControls;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The mouse wheel as a secondary function: what is stored, where it may turn, and how it turns.</summary>
    public class SecondaryWheelTests
    {
        private const uint LB = 0x0100, RB = 0x0200, LT = 1 << 16, RT = 1 << 17;

        private static readonly Dictionary<GamepadInputId, SecondaryFunction> Wheels = new()
        {
            [GamepadInputId.RT] = new SecondaryFunction { Mouse = MouseLayouts.WheelUp },
            [GamepadInputId.LT] = new SecondaryFunction { Mouse = MouseLayouts.WheelDown },
        };

        private static uint Itself(GamepadInputId id) => id switch
        {
            GamepadInputId.LB => LB, GamepadInputId.RB => RB, GamepadInputId.LT => LT, GamepadInputId.RT => RT, _ => 0,
        };

        private static List<SecondaryLayer.Chord> Chords() => SecondaryLayer.Build(Wheels, Itself, wheel: true);

        /// <summary>The notches of these moments, one after the other.</summary>
        private static int[] Turns(params (double At, bool Layer, uint Pressed)[] moments)
        {
            var wheel = new SecondaryWheel();
            var chords = Chords();
            return moments.Select(m => wheel.Turn(chords, m.Layer, m.Pressed, m.At)).ToArray();
        }

        [Fact]
        public void APressIsOneNotchAtOnceUpOrDown()
        {
            Assert.Equal(new[] { 1, 0, 0 }, Turns((0, true, RT), (0.01, true, RT), (0.02, true, 0)));
            Assert.Equal(new[] { -1, 0 }, Turns((0, true, LT), (0.01, true, LT)));
        }

        [Fact]
        public void HeldItGoesOnAfterAMomentAndStopsWithTheButton()
        {
            Assert.Equal(new[] { 1, 0, 1, 0, 1, 0, 0 }, Turns((0, true, RT), (0.29, true, RT), (0.31, true, RT), (0.35, true, RT),
                (0.41, true, RT), (0.42, true, 0), (1, true, 0)));
        }

        [Fact]
        public void NothingTurnsWithoutThePaddleAndItStopsWhenThePaddleIsLetGo()
        {
            Assert.Equal(new[] { 0, 0 }, Turns((0, false, RT), (1, false, RT)));
            Assert.Equal(new[] { 1, 0, 0 }, Turns((0, true, RT), (0.4, false, RT), (1, false, RT)));
        }

        [Fact]
        public void TheButtonPressedLastTurnsIt()
        {
            // RT stays down under LT: down while LT is held, and RT doesn't start again by itself.
            Assert.Equal(new[] { 1, -1, -1, 0, 0 }, Turns((0, true, RT), (0.1, true, RT | LT), (0.45, true, RT | LT), (0.5, true, RT), (2, true, RT)));
        }

        [Fact]
        public void AButtonGoneForAMomentAsTheControllerSwitchesOverIsTheSamePress()
        {
            Assert.Equal(new[] { 1, 0, 0, 1 }, Turns((0, true, RT), (0.01, true, 0), (0.03, true, RT), (0.32, true, RT)));
            // Let go for longer it is a press of its own.
            Assert.Equal(new[] { 1, 0, 1 }, Turns((0, true, RT), (0.01, true, 0), (0.1, true, RT)));
        }

        [Fact]
        public void HeldSaysAWheelButtonIsDownAndStopForgetsIt()
        {
            var wheel = new SecondaryWheel();
            var chords = Chords();
            wheel.Turn(chords, true, RT, 0);
            Assert.True(wheel.Held);
            wheel.Stop();
            Assert.False(wheel.Held);
            Assert.Equal(1, wheel.Turn(chords, true, RT, 0.01));
            wheel.Turn(chords, true, LB, 1);
            Assert.False(wheel.Held);
        }

        [Fact]
        public void ItTurnsOnlyWithTheFeatureAndNeverInAGameWithAntiCheat()
        {
            Assert.True(SecondaryWheel.Allowed(on: true, inGame: false, null));
            Assert.True(SecondaryWheel.Allowed(on: true, inGame: true, MouseControlsAllowed.Yes));
            Assert.True(SecondaryWheel.Allowed(on: true, inGame: true, MouseControlsAllowed.Unchecked));
            Assert.False(SecondaryWheel.Allowed(on: true, inGame: true, MouseControlsAllowed.AntiCheat));
            Assert.False(SecondaryWheel.Allowed(on: true, inGame: true, null)); // not looked at yet
            Assert.False(SecondaryWheel.Allowed(on: false, inGame: false, null));
            Assert.False(SecondaryWheel.Allowed(on: false, inGame: true, MouseControlsAllowed.Yes));
        }

        [Fact]
        public void ATriggerIsPressedPastHalfAndLetGoWellUnderIt()
        {
            Assert.False(SecondaryWheel.TriggerPressed(0.5, was: false));
            Assert.True(SecondaryWheel.TriggerPressed(0.51, was: false));
            Assert.True(SecondaryWheel.TriggerPressed(0.45, was: true));
            Assert.False(SecondaryWheel.TriggerPressed(0.45, was: false));
            Assert.False(SecondaryWheel.TriggerPressed(0.39, was: true));
        }

        [Fact]
        public void WhereItMayNotTurnItsButtonsAreLeftAlone()
        {
            var secondaries = new Dictionary<GamepadInputId, SecondaryFunction>(Wheels) { [GamepadInputId.RB] = new() { Key = 0x41 } };
            var plain = SecondaryLayer.Build(secondaries, Itself);
            Assert.Equal(new[] { GamepadInputId.RB }, plain.Select(c => c.Button));
            // No chord, so nothing keeps the trigger from the game either.
            Assert.DoesNotContain(GamepadInputId.RT, SecondarySilence.Plan(plain, new[] { GamepadInputId.RT, GamepadInputId.RB }).Keys);
            var turning = SecondaryLayer.Build(secondaries, Itself, wheel: true);
            Assert.Equal(1, turning.Single(c => c.Button == GamepadInputId.RT).Wheel);
            Assert.Equal(-1, turning.Single(c => c.Button == GamepadInputId.LT).Wheel);
            Assert.Equal(0, turning.Single(c => c.Button == GamepadInputId.RB).Wheel);
        }

        [Fact]
        public void AWheelIsKeptAsAFunctionAndNothingElseIs()
        {
            var secondaries = new Dictionary<GamepadInputId, SecondaryFunction>();
            SecondaryLayer.Set(secondaries, GamepadInputId.RT, new SecondaryFunction { Mouse = MouseLayouts.WheelUp });
            Assert.Equal(MouseLayouts.WheelUp, secondaries[GamepadInputId.RT].Mouse);
            Assert.True(SecondaryLayer.IsSet(secondaries[GamepadInputId.RT]));
            Assert.False(SecondaryLayer.IsNothingHere(secondaries[GamepadInputId.RT]));
            // A click isn't one of the choices, and a key goes before a wheel.
            SecondaryLayer.Set(secondaries, GamepadInputId.RT, new SecondaryFunction { Mouse = DesktopMap.LeftClick });
            Assert.Empty(secondaries);
            SecondaryLayer.Set(secondaries, GamepadInputId.RT, new SecondaryFunction { Key = 0x41, Mouse = MouseLayouts.WheelUp });
            Assert.Null(secondaries[GamepadInputId.RT].Mouse);
        }

        [Fact]
        public void AWheelTypesNoKeyAndRunsNoAction()
        {
            uint fired = 0;
            Assert.Empty(SecondaryLayer.ActionsToRun(Chords(), true, RT, ref fired));
            Assert.Empty(SecondaryLayer.Wanted(new Dictionary<uint, IReadOnlyList<ushort>> { [RT] = new ushort[] { 0x41 } },
                new Dictionary<GamepadInputId, IReadOnlyList<ushort>>(), Chords(), true, new HashSet<GamepadInputId> { GamepadInputId.BackLeft }, RT));
        }
    }
}
