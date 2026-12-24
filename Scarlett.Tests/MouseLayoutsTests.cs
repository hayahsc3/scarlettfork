using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.MouseControls;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Mouse controls' starting layouts, a game's changes over them, and the settings they run as.</summary>
    public sealed class MouseLayoutsTests
    {
        private static readonly DesktopControlsSettings Desktop = new();
        private static GameMouseControls On(string layout) => new() { Layout = layout };

        [Fact]
        public void LayoutsHaveTheirOwnIdsAndOnlyKnownFunctions()
        {
            Assert.Equal(new[] { "city", "topdown", "desktop" }, MouseLayouts.All.Select(l => l.Id));
            foreach (var layout in MouseLayouts.All.Where(l => l.Map != null))
            {
                Assert.True(MouseLayouts.IsStickMode(layout.LeftStick));
                Assert.True(MouseLayouts.IsStickMode(layout.RightStick));
                foreach (var (id, function) in layout.Map!)
                {
                    Assert.Contains(id, DesktopMap.Buttons);
                    Assert.True(DesktopMap.KindOf(function) != DesktopFunctionKind.Nothing
                        || function.Mouse is MouseLayouts.WheelUp or MouseLayouts.WheelDown, $"{layout.Id} {id}");
                }
            }
        }

        [Fact]
        public void EveryGameLayoutClicksRightClicksAndLeaves()
        {
            foreach (var layout in MouseLayouts.All.Where(l => l.Map != null))
            {
                var game = On(layout.Id);
                Assert.Equal("left", MouseLayouts.Get(game, Desktop, GamepadInputId.RT).Mouse);
                Assert.Equal("right", MouseLayouts.Get(game, Desktop, GamepadInputId.LT).Mouse);
                Assert.Equal(0x1B, MouseLayouts.Get(game, Desktop, GamepadInputId.B).Key);
            }
        }

        [Fact]
        public void TheCityBuilderMovesTheMapPointsAndZooms()
        {
            var game = On(MouseLayouts.CityBuilder);
            Assert.Equal("wasd", MouseLayouts.Stick(game, Desktop, left: true));
            Assert.Equal("pointer", MouseLayouts.Stick(game, Desktop, left: false));
            Assert.Equal("wheeldown", MouseLayouts.Get(game, Desktop, GamepadInputId.LB).Mouse);
            Assert.Equal("wheelup", MouseLayouts.Get(game, Desktop, GamepadInputId.RB).Mouse);
        }

        [Fact]
        public void TopDownWalksAndAims()
        {
            var game = On(MouseLayouts.TopDown);
            Assert.Equal("wasd", MouseLayouts.Stick(game, Desktop, left: true));
            Assert.Equal("aim", MouseLayouts.Stick(game, Desktop, left: false));
        }

        [Fact]
        public void AGameWithoutAnEntryRunsAsTheDesktopDoes()
        {
            var desktop = DesktopMap.With(new DesktopControlsSettings { LeftStick = "arrows", PointerSpeed = 70, AimAssistStrength = 40 },
                GamepadInputId.X, DesktopMap.Key('Z'));
            foreach (var game in new[] { null, new GameMouseControls(), On("from a later version") })
            {
                var run = MouseLayouts.Resolve(game, desktop);
                foreach (var id in DesktopMap.Buttons)
                    Assert.True(DesktopMap.Same(DesktopMap.Get(desktop, id), DesktopMap.Get(run, id)), id.ToString());
                Assert.Equal(("arrows", "pointer", 70, 40), (run.LeftStick, run.RightStick, run.PointerSpeed, DesktopMap.AimStrength(run)));
            }
        }

        [Fact]
        public void AButtonALayoutLeavesOutDoesNothingRatherThanTheDesktopsDefault()
        {
            var run = MouseLayouts.Resolve(On(MouseLayouts.CityBuilder), Desktop);
            Assert.Equal(DesktopMap.Buttons.Length, run.Map.Count);
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Get(run, GamepadInputId.LS)));
        }

        [Fact]
        public void AimAssistIsOffInGameLayouts()
        {
            foreach (var desktop in new[] { new DesktopControlsSettings { AimAssistStrength = 100 }, new DesktopControlsSettings { AimAssist = "high" } })
            {
                var run = MouseLayouts.Resolve(On(MouseLayouts.TopDown), desktop);
                Assert.Equal(0, DesktopMap.AimStrength(run));
                Assert.False(run.AimAssistOutline);
            }
        }

        [Fact]
        public void ResolvingChangesNeitherSideAndKeepsTheLists()
        {
            var desktop = new DesktopControlsSettings { OnGames = new() { "steam:255710" }, OffApps = new() { "vlc.exe" } };
            var game = MouseLayouts.With(On(MouseLayouts.CityBuilder), desktop, GamepadInputId.A, DesktopMap.Key('P'));
            var run = MouseLayouts.Resolve(game, desktop);
            Assert.Equal(new[] { "steam:255710" }, run.OnGames);
            Assert.Equal(new[] { "vlc.exe" }, run.OffApps);
            Assert.Empty(desktop.Map);
            run.Map[GamepadInputId.A].Key = 1;
            Assert.Equal('P', game.Map[GamepadInputId.A].Key);
        }

        [Fact]
        public void OwnChangesLieOverTheLayoutAndAreCounted()
        {
            var game = On(MouseLayouts.CityBuilder);
            Assert.Equal(0, MouseLayouts.ChangeCount(game, Desktop));
            var changed = MouseLayouts.With(game, Desktop, GamepadInputId.LB, DesktopMap.Mouse(MouseLayouts.WheelUp));
            changed.LeftStick = "arrows";
            Assert.Empty(game.Map);
            Assert.Equal(2, MouseLayouts.ChangeCount(changed, Desktop));
            Assert.Equal("arrows", MouseLayouts.Resolve(changed, Desktop).LeftStick);
            // What the layout has anyway is no change.
            changed = MouseLayouts.With(changed, Desktop, GamepadInputId.LB, DesktopMap.Mouse(MouseLayouts.WheelDown));
            Assert.Empty(changed.Map);
            // A mode this version doesn't know is the layout's.
            changed.LeftStick = "from a later version";
            Assert.Equal(0, MouseLayouts.ChangeCount(changed, Desktop));
            // Nothing is a function of its own, not "back to the layout".
            changed = MouseLayouts.With(changed, Desktop, GamepadInputId.A, DesktopMap.Nothing);
            Assert.Equal(1, MouseLayouts.ChangeCount(changed, Desktop));
            Assert.Empty(MouseLayouts.With(changed, Desktop, GamepadInputId.A, null).Map);
        }

        [Fact]
        public void AnotherLayoutDropsTheChangesAndKeepsSpeedsAndAim()
        {
            var game = MouseLayouts.With(On(MouseLayouts.CityBuilder), Desktop, GamepadInputId.A, DesktopMap.Key('P'));
            game.PointerSpeed = 80;
            game.AimReach = 40;
            Assert.Single(MouseLayouts.WithLayout(game, MouseLayouts.CityBuilder).Map);
            var next = MouseLayouts.WithLayout(game, MouseLayouts.TopDown);
            Assert.Empty(next.Map);
            Assert.Equal("topdown", next.Layout);
            Assert.Equal(40, next.AimReach);
            Assert.Equal(80, MouseLayouts.Resolve(next, Desktop).PointerSpeed);
            Assert.Single(game.Map);
        }

        [Fact]
        public void AGamesSettingsSurviveSavingAndCopying()
        {
            var game = MouseLayouts.With(On(MouseLayouts.TopDown), Desktop, GamepadInputId.A, DesktopMap.Key('P'));
            game.On = true;
            game.RightStick = "pointer";
            game.ScrollSpeed = 30;
            game.AimCenterX = -5;
            game.AimCenterY = 10;
            game.AimReturns = true;
            string saved = JsonSerializer.Serialize(game);
            Assert.Equal(saved, JsonSerializer.Serialize(JsonSerializer.Deserialize<GameMouseControls>(saved)));
            Assert.Equal(saved, JsonSerializer.Serialize(game.Copy()));
        }

        [Fact]
        public void WasdGoesByPlaceOnTheKeyboard()
        {
            Assert.Equal(new ushort[] { 0x11, 0x1E, 0x1F, 0x20 },
                new[] { StickArrows.Up, StickArrows.Left, StickArrows.Down, StickArrows.Right }.Select(MouseLayouts.WasdScanCode));
            Assert.Equal(0, MouseLayouts.WasdScanCode(StickArrows.None));
            Assert.Equal(0, MouseLayouts.WasdScanCode(StickArrows.Up | StickArrows.Left));
        }

        [Fact]
        public void TheDesktopMapRunsAGamesFunctionsButDoesNotOfferThem()
        {
            Assert.Equal(DesktopFunctionKind.Mouse, DesktopMap.KindOf(DesktopMap.Mouse(MouseLayouts.WheelUp)));
            Assert.Equal(DesktopFunctionKind.Nothing, DesktopMap.KindOf(DesktopMap.Mouse("sideways")));
            var settings = new DesktopControlsSettings { LeftStick = MouseLayouts.StickWasd, RightStick = MouseLayouts.StickAimMode };
            Assert.Equal(MouseLayouts.StickWasd, DesktopMap.StickMode(settings, left: true));
            Assert.Equal(MouseLayouts.StickAimMode, DesktopMap.StickMode(settings, left: false));
            Assert.DoesNotContain(MouseLayouts.WheelUp, DesktopMap.MouseFunctions);
            Assert.DoesNotContain(MouseLayouts.StickWasd, DesktopMap.StickModes);
            foreach (var function in MouseLayouts.MouseFunctions) Assert.Equal(DesktopFunctionKind.Mouse, DesktopMap.KindOf(DesktopMap.Mouse(function)));
            foreach (var mode in MouseLayouts.StickModes) Assert.True(MouseLayouts.IsStickMode(mode));
        }
    }
}
