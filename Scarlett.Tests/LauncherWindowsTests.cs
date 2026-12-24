using Scarlett.Services;
using System;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LauncherWindowsTests
    {
        private static readonly DateTime Start = new(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc);
        private static readonly IntPtr Main = new(1), Question = new(2), Other = new(3);

        private static LauncherWindow Window(IntPtr hwnd, double seen, uint pid = 10, double wait = 15) =>
            new(hwnd, pid, Start.AddSeconds(seen), TimeSpan.FromSeconds(wait));

        private static IntPtr? At(double seconds, params LauncherWindow[] windows) => LauncherWindows.ToOffer(windows, Start.AddSeconds(seconds));

        [Fact]
        public void ALaunchersWindowIsOfferedOnceItHasBeenUpAWhile()
        {
            Assert.Null(At(15));
            Assert.Null(At(15, Window(Main, 0)));
            Assert.Equal(Main, At(15.1, Window(Main, 0)));
        }

        [Fact]
        public void TheQuestionIsOfferedRatherThanTheMainWindowThatWasUpBeforeIt()
        {
            // Steam's main window from the start, "Play anyway" six seconds in: Y shows the question as soon as anything is offered.
            Assert.Equal(Question, At(15.1, Window(Main, 0), Window(Question, 6)));
            Assert.Equal(Question, At(15.1, Window(Question, 6), Window(Main, 0)));
            Assert.Equal(Question, At(40, Window(Main, 0), Window(Question, 6)));
        }

        [Fact]
        public void OfWindowsOpenBeforeTheLaunchTheTopmostIsOffered()
        {
            Assert.Equal(Question, At(15.1, Window(Question, 0), Window(Main, 0)));
            Assert.Equal(Main, At(15.1, Window(Main, 0), Window(Question, 0)));
        }

        [Fact]
        public void AWindowThatJustOpenedWaitsAMoment()
        {
            Assert.Equal(Main, At(16, Window(Main, 0), Window(Question, 14)));
            Assert.Equal(Question, At(17.1, Window(Main, 0), Window(Question, 14)));
        }

        [Fact]
        public void AnotherProgramsNewerWindowStillHasToWaitItsOwnTime()
        {
            Assert.Equal(Main, At(16, Window(Main, 0), Window(Other, 6, pid: 11)));
            // Two store clients were up from the start: the one that asks is offered, whichever was counted last.
            Assert.Equal(Question, At(15.1, Window(Main, 0), Window(Other, 0.01, pid: 11), Window(Question, 6)));
            Assert.Equal(Other, At(21.1, Window(Main, 0), Window(Other, 6, pid: 11)));
            // The game's own launcher is offered sooner than a store client.
            Assert.Equal(Other, At(5, Window(Main, 0), Window(Other, 1, pid: 11, wait: 3)));
        }

        private static bool Went(params LaunchFront[] fronts)
        {
            var at = new LauncherSwitch();
            bool went = false;
            foreach (var front in fronts) went = at.Went(front);
            return went;
        }

        [Fact]
        public void PickingTheLauncherInASwitcherIsThePlayerGoingThere()
        {
            Assert.True(Went(LaunchFront.Other, LaunchFront.Switcher, LaunchFront.Launcher));
            Assert.True(Went(LaunchFront.Other, LaunchFront.Switcher, LaunchFront.Nothing, LaunchFront.Launcher)); // between two windows
            Assert.True(Went(LaunchFront.Launcher, LaunchFront.Switcher, LaunchFront.Launcher)); // behind the loading screen it had the front already
        }

        [Fact]
        public void ItIsToldOnceEachTime()
        {
            Assert.False(Went(LaunchFront.Switcher, LaunchFront.Launcher, LaunchFront.Launcher));
            Assert.True(Went(LaunchFront.Switcher, LaunchFront.Launcher, LaunchFront.Other, LaunchFront.Switcher, LaunchFront.Launcher));
        }

        [Fact]
        public void ALauncherThatTakesTheFrontItselfIsStillCovered()
        {
            Assert.False(Went(LaunchFront.Launcher));
            Assert.False(Went(LaunchFront.Other, LaunchFront.Launcher));
            Assert.False(Went(LaunchFront.Other, LaunchFront.Nothing, LaunchFront.Launcher));
            // The switcher closed on Scarlett or another program, and the launcher opened a window later.
            Assert.False(Went(LaunchFront.Switcher, LaunchFront.Other, LaunchFront.Launcher));
        }

        [Fact]
        public void WindowsSwitchersAreKnownByTheirWindow()
        {
            Assert.True(LauncherSwitch.IsSwitcher("XamlExplorerHostIslandWindow"));
            Assert.True(LauncherSwitch.IsSwitcher("ShellUXFrameWindowClass")); // Task View in Xbox mode
            Assert.True(LauncherSwitch.IsSwitcher("TaskManagerWindow"));
            foreach (var other in new[] { "", "SDL_app", "WinUIDesktopWin32WindowClass", "ScarlettGameSurface", "Progman" })
                Assert.False(LauncherSwitch.IsSwitcher(other), other);
        }
    }
}
