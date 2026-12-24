using Scarlett.Extensions;
using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DesktopModeRulesTests
    {
        private static readonly IntPtr Game = new(0x1234), Shell = new(0x10010), Nothing = IntPtr.Zero;
        private const int OwnPid = 4242, GamePid = 777;

        [Fact]
        public void TheBackgroundStateNeedsSetupDoneAndAnXboxModeHome()
        {
            Assert.True(DesktopModeRules.MayRunInBackground(onboarded: true, updateShowing: false, setupShowing: false, livingRoom: false, devMode: false));
            Assert.False(DesktopModeRules.MayRunInBackground(onboarded: false, updateShowing: false, setupShowing: false, livingRoom: false, devMode: false));
            Assert.False(DesktopModeRules.MayRunInBackground(onboarded: true, updateShowing: true, setupShowing: false, livingRoom: false, devMode: false));
            Assert.False(DesktopModeRules.MayRunInBackground(onboarded: true, updateShowing: false, setupShowing: true, livingRoom: false, devMode: false));
            Assert.False(DesktopModeRules.MayRunInBackground(onboarded: true, updateShowing: false, setupShowing: false, livingRoom: true, devMode: false));
            Assert.False(DesktopModeRules.MayRunInBackground(onboarded: true, updateShowing: false, setupShowing: false, livingRoom: false, devMode: true));
        }

        [Fact]
        public void SwitchToDesktopStaysInTheBackgroundOnlyWhereItMayAndXboxModeIsOn()
        {
            Assert.Equal(DesktopSwitch.Background, DesktopModeRules.ForSwitch(mayRunInBackground: true, xboxModeOn: true));
            // A device without Xbox mode, or Xbox mode already off: closing, as before.
            Assert.Equal(DesktopSwitch.Quit, DesktopModeRules.ForSwitch(mayRunInBackground: true, xboxModeOn: false));
            // A living-room PC, the dev modes, setup: closing, as before.
            Assert.Equal(DesktopSwitch.Quit, DesktopModeRules.ForSwitch(mayRunInBackground: false, xboxModeOn: true));
            Assert.Equal(DesktopSwitch.Quit, DesktopModeRules.ForSwitch(mayRunInBackground: false, xboxModeOn: false));
        }

        [Fact]
        public void XboxModeTurnedOffOutsideScarlettPutsItInTheBackground()
        {
            Assert.Equal(DesktopChange.EnterBackground,
                DesktopModeRules.ForXboxModeChange(wasOn: true, xboxModeOn: false, active: false, switching: false, mayRunInBackground: true));
            // Not where Scarlett may not stay in the background (it stays as it is).
            Assert.Equal(DesktopChange.Nothing,
                DesktopModeRules.ForXboxModeChange(wasOn: true, xboxModeOn: false, active: false, switching: false, mayRunInBackground: false));
            // Not twice, and not on a repeated "off" (a Scarlett shown on the desktop isn't hidden).
            Assert.Equal(DesktopChange.Nothing,
                DesktopModeRules.ForXboxModeChange(wasOn: true, xboxModeOn: false, active: true, switching: false, mayRunInBackground: true));
            Assert.Equal(DesktopChange.Nothing,
                DesktopModeRules.ForXboxModeChange(wasOn: false, xboxModeOn: false, active: false, switching: false, mayRunInBackground: true));
        }

        [Fact]
        public void XboxModeTurnedOnOutsideScarlettBringsItBack()
        {
            Assert.Equal(DesktopChange.LeaveBackground,
                DesktopModeRules.ForXboxModeChange(wasOn: false, xboxModeOn: true, active: true, switching: false, mayRunInBackground: true));
            // Already up: nothing to do.
            Assert.Equal(DesktopChange.Nothing,
                DesktopModeRules.ForXboxModeChange(wasOn: false, xboxModeOn: true, active: false, switching: false, mayRunInBackground: true));
        }

        [Fact]
        public void ScarlettsOwnSwitchIsLeftToFinishItself()
        {
            foreach (bool on in new[] { true, false })
                foreach (bool active in new[] { true, false })
                    Assert.Equal(DesktopChange.Nothing,
                        DesktopModeRules.ForXboxModeChange(wasOn: !on, xboxModeOn: on, active: active, switching: true, mayRunInBackground: true));
        }

        [Fact]
        public void RedirectsInTheBackgroundGoBackToScarlettOnce()
        {
            Assert.Equal(DesktopRedirect.Show, DesktopModeRules.ForRedirect(active: false, returning: false, justReturned: false, plainHome: true));
            Assert.Equal(DesktopRedirect.Show, DesktopModeRules.ForRedirect(active: false, returning: false, justReturned: false, plainHome: false));
            Assert.Equal(DesktopRedirect.Return, DesktopModeRules.ForRedirect(active: true, returning: false, justReturned: false, plainHome: false));
            Assert.Equal(DesktopRedirect.Return, DesktopModeRules.ForRedirect(active: true, returning: false, justReturned: true, plainHome: true));
            // While one is under way (Windows relaunching the home app, the Library button's second try): left to it.
            Assert.Equal(DesktopRedirect.Ignore, DesktopModeRules.ForRedirect(active: true, returning: true, justReturned: false, plainHome: true));
            Assert.Equal(DesktopRedirect.Ignore, DesktopModeRules.ForRedirect(active: false, returning: true, justReturned: false, plainHome: true));
        }

        [Fact]
        public void JustBackAPlainLaunchOnlyBringsTheWindowForward()
        {
            Assert.Equal(DesktopRedirect.FrontOnly, DesktopModeRules.ForRedirect(active: false, returning: false, justReturned: true, plainHome: true));
            // A tab asked for (the Library button) or a link is shown as always.
            Assert.Equal(DesktopRedirect.Show, DesktopModeRules.ForRedirect(active: false, returning: false, justReturned: true, plainHome: false));
            Assert.True(DesktopModeRules.ReturnGrace > TimeSpan.Zero);
        }

        [Fact]
        public void InDesktopModeWhatNeedsScarlettsWindowGoesBackFirst()
        {
            var routes = new (DesktopCardAction Action, DesktopCardRoute Route)[]
            {
                (DesktopCardAction.SwitchToRunning, DesktopCardRoute.Here),
                (DesktopCardAction.CloseProgram, DesktopCardRoute.Here),
                (DesktopCardAction.ResumeSuspended, DesktopCardRoute.BackToScarlettFirst),
                (DesktopCardAction.StartRecent, DesktopCardRoute.BackToScarlettFirst),
                (DesktopCardAction.OpenScarlettPage, DesktopCardRoute.BackToScarlettFirst),
                (DesktopCardAction.Suspend, DesktopCardRoute.BackToScarlettFirst),
            };
            Assert.Equal(Enum.GetValues<DesktopCardAction>().Length, routes.Length);
            foreach (var (action, route) in routes)
            {
                Assert.Equal(route, DesktopModeRules.ForCardAction(active: true, action));
                // Outside desktop mode everything runs where it is.
                Assert.Equal(DesktopCardRoute.Here, DesktopModeRules.ForCardAction(active: false, action));
            }
        }

        [Fact]
        public void TheFullMenuWaitsForXboxMode()
        {
            Assert.True(DesktopModeRules.FullMenuAllowed(active: false));
            Assert.False(DesktopModeRules.FullMenuAllowed(active: true));
        }

        [Fact]
        public void OutsideDesktopModeQuickAccessOpensOverTheWindowInFrontAsBefore()
        {
            Assert.Equal(Game, DesktopModeRules.QuickMenuTarget(active: false, Game, GamePid, OwnPid, Shell));
            // Nothing in front, or Scarlett's own window: the widget (zero), whatever the shell has.
            Assert.Equal(Nothing, DesktopModeRules.QuickMenuTarget(active: false, Nothing, 0, OwnPid, Shell));
            Assert.Equal(Nothing, DesktopModeRules.QuickMenuTarget(active: false, Game, OwnPid, OwnPid, Shell));
        }

        [Fact]
        public void InDesktopModeTheDesktopStandsInForNothingInFront()
        {
            Assert.Equal(Game, DesktopModeRules.QuickMenuTarget(active: true, Game, GamePid, OwnPid, Shell));
            Assert.Equal(Shell, DesktopModeRules.QuickMenuTarget(active: true, Nothing, 0, OwnPid, Shell));
            Assert.Equal(Shell, DesktopModeRules.QuickMenuTarget(active: true, Game, 0, OwnPid, Shell));
            Assert.Equal(Shell, DesktopModeRules.QuickMenuTarget(active: true, Game, OwnPid, OwnPid, Shell));
            // No shell (explorer not running): the widget, as before.
            Assert.Equal(Nothing, DesktopModeRules.QuickMenuTarget(active: true, Nothing, 0, OwnPid, Nothing));
        }

        [Fact]
        public void AFailedCardTriesTheDesktopOnceInDesktopMode()
        {
            Assert.Equal(Shell, DesktopModeRules.FallbackTarget(active: true, failedOver: Game, Shell));
            // Failed over the desktop already, no shell, or not in desktop mode: the widget.
            Assert.Equal(Nothing, DesktopModeRules.FallbackTarget(active: true, failedOver: Shell, Shell));
            Assert.Equal(Nothing, DesktopModeRules.FallbackTarget(active: true, failedOver: Game, Nothing));
            Assert.Equal(Nothing, DesktopModeRules.FallbackTarget(active: false, failedOver: Game, Shell));
        }

        [Theory]
        [InlineData("windows.gaming:///home", "home")]
        [InlineData("windows.gaming:///library", "library")]
        [InlineData("WINDOWS.GAMING:///Home/", "home")]
        [InlineData("windows.gaming:///store", null)]
        [InlineData("scarlett://home", null)]
        public void GameBarsButtonsNameTheirTab(string link, string? tab) =>
            Assert.Equal(tab, StartArguments.GameBarTab(new Uri(link)));

        [Theory]
        [InlineData("windows.gaming:///home")]
        [InlineData("windows.gaming:///library")]
        public void StartedByAGameBarButtonScarlettComesToTheFront(string link) =>
            Assert.True(DesktopModeRules.StartsInFront(fromLink: false, StartArguments.GameBarTab(new Uri(link)), livingRoom: false));

        [Fact]
        public void APlainStartLeavesTheFrontToWindows()
        {
            // Also the restart after a crash, which may come behind the game being played.
            Assert.False(DesktopModeRules.StartsInFront(fromLink: false, gameBarTab: null, livingRoom: false));
            // As before: a link or an opened file, and any start on a living-room PC.
            Assert.True(DesktopModeRules.StartsInFront(fromLink: true, gameBarTab: null, livingRoom: false));
            Assert.True(DesktopModeRules.StartsInFront(fromLink: false, gameBarTab: null, livingRoom: true));
        }

        [Theory]
        [InlineData("Progman", true)]
        [InlineData("WorkerW", true)]
        [InlineData("Shell_TrayWnd", true)]
        [InlineData("Shell_SecondaryTrayWnd", true)]
        [InlineData("CabinetWClass", false)] // a File Explorer window is a program
        [InlineData("Chrome_WidgetWin_1", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void TheBareDesktopIsExplorersDesktopAndTaskbars(string? windowClass, bool bare) =>
            Assert.Equal(bare, DesktopModeRules.IsBareDesktop(windowClass));

        [Fact]
        public void TheHeaderSaysDesktopOverTheBareDesktop()
        {
            Assert.True(DesktopModeRules.HeaderIsDesktop(libraryItem: false, bareDesktopWindow: true, active: true, hasProgramName: true));
            Assert.True(DesktopModeRules.HeaderIsDesktop(libraryItem: false, bareDesktopWindow: true, active: false, hasProgramName: true));
            // In desktop mode a window with no program name to show is the desktop too; outside it, "not a game" as before.
            Assert.True(DesktopModeRules.HeaderIsDesktop(libraryItem: false, bareDesktopWindow: false, active: true, hasProgramName: false));
            Assert.False(DesktopModeRules.HeaderIsDesktop(libraryItem: false, bareDesktopWindow: false, active: false, hasProgramName: false));
            // A named program, or anything from the library, keeps its name.
            Assert.False(DesktopModeRules.HeaderIsDesktop(libraryItem: false, bareDesktopWindow: false, active: true, hasProgramName: true));
            Assert.False(DesktopModeRules.HeaderIsDesktop(libraryItem: true, bareDesktopWindow: true, active: true, hasProgramName: false));
        }

        [Fact]
        public void ThePowerCardNamesWhatTheRowDoes()
        {
            Assert.Equal(DesktopPowerRow.BackAndClose, DesktopModeRules.PowerRow(active: true, mayRunInBackground: false));
            Assert.Equal(DesktopPowerRow.BackAndClose, DesktopModeRules.PowerRow(active: true, mayRunInBackground: true));
            Assert.Equal(DesktopPowerRow.SwitchToDesktop, DesktopModeRules.PowerRow(active: false, mayRunInBackground: true));
            // A living-room PC, the dev modes: the row only ever closed Scarlett.
            Assert.Equal(DesktopPowerRow.CloseOnly, DesktopModeRules.PowerRow(active: false, mayRunInBackground: false));
        }
    }
}
