using Scarlett.Models;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The Desktop map: the default layout, changing and resetting buttons, the off and on lists, and app names.</summary>
    public sealed class DesktopMapTests
    {
        [Fact]
        public void TheDefaultLayoutIsWhatTheCardShows()
        {
            var s = new DesktopControlsSettings();
            Assert.Equal(0x0D, DesktopMap.Get(s, GamepadInputId.A).Key);
            Assert.Equal(0x1B, DesktopMap.Get(s, GamepadInputId.B).Key);
            Assert.Equal(HoldShortcuts.Keyboard, DesktopMap.Get(s, GamepadInputId.X).Action);
            Assert.Equal(0x20, DesktopMap.Get(s, GamepadInputId.Y).Key);
            Assert.Equal(KeyCombo.Pack(0x25, alt: true), DesktopMap.Get(s, GamepadInputId.LB).Key);
            Assert.Equal(KeyCombo.Pack(0x27, alt: true), DesktopMap.Get(s, GamepadInputId.RB).Key);
            Assert.Equal(DesktopMap.RightClick, DesktopMap.Get(s, GamepadInputId.LT).Mouse);
            Assert.Equal(DesktopMap.LeftClick, DesktopMap.Get(s, GamepadInputId.RT).Mouse);
            Assert.Equal(DesktopMap.MiddleClick, DesktopMap.Get(s, GamepadInputId.RS).Mouse);
            Assert.Equal(0x26, DesktopMap.Get(s, GamepadInputId.DPadUp).Key);
            Assert.Equal(0x28, DesktopMap.Get(s, GamepadInputId.DPadDown).Key);
            Assert.Equal(0x25, DesktopMap.Get(s, GamepadInputId.DPadLeft).Key);
            Assert.Equal(0x27, DesktopMap.Get(s, GamepadInputId.DPadRight).Key);
            Assert.Equal(HoldShortcuts.TaskView, DesktopMap.Get(s, GamepadInputId.View).Action);
            Assert.Equal(0x09, DesktopMap.Get(s, GamepadInputId.Menu).Key);
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Get(s, GamepadInputId.LS)));
            Assert.Equal(DesktopMap.StickScroll, DesktopMap.StickMode(s, left: true));
            Assert.Equal(DesktopMap.StickPointer, DesktopMap.StickMode(s, left: false));
            Assert.Equal(0, DesktopMap.ChangeCount(s));
        }

        [Fact]
        public void ChangingAButtonReturnsACopyAndCountsAsAChange()
        {
            var s = new DesktopControlsSettings();
            var changed = DesktopMap.With(s, GamepadInputId.A, DesktopMap.Mouse(DesktopMap.LeftClick));
            Assert.NotSame(s, changed);
            Assert.Empty(s.Map);
            Assert.Equal(DesktopMap.LeftClick, DesktopMap.Get(changed, GamepadInputId.A).Mouse);
            Assert.False(DesktopMap.IsDefault(changed, GamepadInputId.A));
            Assert.Equal(1, DesktopMap.ChangeCount(changed));
        }

        [Fact]
        public void SettingTheDefaultsOwnFunctionRemovesTheEntry()
        {
            var changed = DesktopMap.With(new DesktopControlsSettings(), GamepadInputId.A, DesktopMap.Key(0x20));
            var back = DesktopMap.With(changed, GamepadInputId.A, DesktopMap.Key(0x0D));
            Assert.Empty(back.Map);
            Assert.True(DesktopMap.IsDefault(back, GamepadInputId.A));
            Assert.Empty(DesktopMap.With(changed, GamepadInputId.A, null).Map);
        }

        [Fact]
        public void NothingIsAChangeForAButtonThatDoesSomething()
        {
            var s = DesktopMap.With(new DesktopControlsSettings(), GamepadInputId.Y, DesktopMap.Nothing);
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Get(s, GamepadInputId.Y)));
            Assert.Equal(1, DesktopMap.ChangeCount(s));
        }

        [Fact]
        public void ResetPutsEveryButtonBack()
        {
            var s = DesktopMap.With(DesktopMap.With(new DesktopControlsSettings(), GamepadInputId.A, DesktopMap.Nothing), GamepadInputId.B, DesktopMap.Key(0x41));
            Assert.Equal(2, DesktopMap.ChangeCount(s));
            var reset = DesktopMap.Reset(s);
            Assert.Equal(0, DesktopMap.ChangeCount(reset));
            Assert.Equal(2, DesktopMap.ChangeCount(s));
        }

        [Fact]
        public void AFunctionThisVersionCantRunDoesNothing()
        {
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(new DesktopFunction { Mouse = "laser" }));
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(new DesktopFunction { Action = "launch-rockets" }));
            // The switch for desktop controls itself would turn off the button that turns them back on.
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Action(HoldShortcuts.DesktopControls)));
            Assert.DoesNotContain(HoldShortcuts.DesktopControls, DesktopMap.Actions);
        }

        [Fact]
        public void AnUnknownStickModeFallsBackToItsDefault()
        {
            var s = new DesktopControlsSettings { LeftStick = "spin", RightStick = DesktopMap.StickArrows };
            Assert.Equal(DesktopMap.StickScroll, DesktopMap.StickMode(s, left: true));
            Assert.Equal(DesktopMap.StickArrows, DesktopMap.StickMode(s, left: false));
        }

        [Fact]
        public void AppNamesAreLowerCaseFileNames()
        {
            Assert.Equal("msedge.exe", DesktopMap.AppName(@"C:\Program Files (x86)\Microsoft\Edge\Application\MSEDGE.EXE"));
            Assert.Equal("app.exe", DesktopMap.AppName("/tmp/App.exe"));
            Assert.Null(DesktopMap.AppName(null));
            Assert.Null(DesktopMap.AppName("  "));
            Assert.Null(DesktopMap.AppName(@"C:\folder\"));
        }

        [Fact]
        public void TurningAnAppOffAndOnAgainUsesTheLists()
        {
            var s = new DesktopControlsSettings();
            var off = DesktopMap.WithApp(s, "msedge.exe", on: false, countsAsGame: false);
            Assert.Equal(new[] { "msedge.exe" }, off.OffApps);
            Assert.Empty(s.OffApps);
            var on = DesktopMap.WithApp(off, "msedge.exe", on: true, countsAsGame: false);
            Assert.Empty(on.OffApps);
            Assert.Empty(on.OnApps);
            // An app the rules count as a game goes on the on list when turned on by hand, and off it when turned off.
            var game = DesktopMap.WithApp(s, "mygame.exe", on: true, countsAsGame: true);
            Assert.Equal(new[] { "mygame.exe" }, game.OnApps);
            var gameOff = DesktopMap.WithApp(game, "mygame.exe", on: false, countsAsGame: true);
            Assert.Empty(gameOff.OnApps);
            Assert.Equal(new[] { "mygame.exe" }, gameOff.OffApps);
        }

        [Fact]
        public void TurningAGameOnAndOffUsesItsKeyOnly()
        {
            var s = new DesktopControlsSettings();
            var on = DesktopMap.WithGame(s, "manual:chrome", on: true);
            Assert.Equal(new[] { "manual:chrome" }, on.OnGames);
            Assert.Empty(s.OnGames);
            Assert.Equal(new[] { "manual:chrome" }, DesktopMap.WithGame(on, "manual:chrome", on: true).OnGames);
            var off = DesktopMap.WithGame(on, "manual:chrome", on: false);
            Assert.Empty(off.OnGames);
            Assert.Empty(off.OffApps);
            Assert.Empty(off.OnApps);
        }

        [Fact]
        public void SpeedsSnapToTheirSteps()
        {
            Assert.Equal(50, DesktopMap.Speed(52));
            Assert.Equal(10, DesktopMap.Speed(-5));
            Assert.Equal(100, DesktopMap.Speed(400));
            Assert.Equal(60, DesktopMap.StepSpeed(50, +1));
            Assert.Equal(100, DesktopMap.StepSpeed(100, +1));
            Assert.Equal(10, DesktopMap.StepSpeed(10, -1));
        }

        [Fact]
        public void EveryTenPercentOfASpeedOrTheAimStrengthCanBePicked()
        {
            for (int percent = 10; percent <= 100; percent += 10)
            {
                Assert.Equal(percent, DesktopMap.Speed(percent)); // a saved speed stays what was picked
                Assert.Equal(percent, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssistStrength = percent }));
                if (percent == 100) break;
                Assert.Equal(percent + 10, DesktopMap.StepSpeed(percent, +1));
                Assert.Equal(percent + 10, DesktopMap.StepAim(percent, +1));
            }
        }

        [Fact]
        public void AimStrengthSnapsToItsStepsAndStartsOff()
        {
            Assert.Equal(0, DesktopMap.AimStrength(new DesktopControlsSettings()));
            Assert.Equal(50, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssistStrength = 52 }));
            Assert.Equal(0, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssistStrength = -5 }));
            Assert.Equal(100, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssistStrength = 400 }));
            Assert.Equal(10, DesktopMap.StepAim(0, +1));
            Assert.Equal(0, DesktopMap.StepAim(10, -1));
            Assert.Equal(0, DesktopMap.StepAim(0, -1));
            Assert.Equal(100, DesktopMap.StepAim(100, +1));
        }

        [Theory]
        [InlineData("off", 0)]
        [InlineData("low", 10)]
        [InlineData("medium", 20)]
        [InlineData("high", 30)]
        [InlineData("unknown", 0)]
        [InlineData(null, 0)]
        public void OldAimLevelsBecomeStrengthsAtTheLowEnd(string? level, int strength)
        {
            Assert.Equal(strength, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssist = level }));
            // A strength once saved wins over the old level.
            Assert.Equal(60, DesktopMap.AimStrength(new DesktopControlsSettings { AimAssist = level, AimAssistStrength = 60 }));
        }

        [Fact]
        public void CopyKeepsTheAimStrength()
        {
            var copy = new DesktopControlsSettings { AimAssistStrength = 40, AimAssist = "high" }.Copy();
            Assert.Equal(40, copy.AimAssistStrength);
            Assert.Equal("high", copy.AimAssist);
        }
    }
}
