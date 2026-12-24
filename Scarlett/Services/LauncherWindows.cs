using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>A launcher's own window while a game starts: its program, when it was first seen, and how long it must be up before it may be offered.</summary>
    internal readonly record struct LauncherWindow(IntPtr Hwnd, uint Pid, DateTime Seen, TimeSpan Wait);

    /// <summary>Which of the launchers' windows the loading screen offers to show (Y).</summary>
    internal static class LauncherWindows
    {
        /// <summary>A window up for less than this may be one that comes and goes by itself.</summary>
        internal static readonly TimeSpan Settled = TimeSpan.FromSeconds(3);

        /// <summary>
        /// The window to offer, null for none yet. A program is offered once a window of its has been up long enough; what
        /// is shown is the newest window of those programs: a question one asks in a window of its own (Steam's "Play
        /// anyway" when it can't sync) opens after the main windows, and Y must not show a main window over it.
        /// Of windows first seen together, those already open when the launch began, the topmost is taken.
        /// </summary>
        /// <param name="windows">In Windows' order, the topmost first.</param>
        public static IntPtr? ToOffer(IReadOnlyList<LauncherWindow> windows, DateTime now)
        {
            var programs = windows.Where(w => now - w.Seen > w.Wait).Select(w => w.Pid).ToHashSet();
            if (programs.Count == 0) return null;
            return windows.Where(w => programs.Contains(w.Pid) && now - w.Seen > Settled)
                .OrderByDescending(w => w.Seen).First().Hwnd;
        }
    }

    /// <summary>What is in front while a game starts, as far as <see cref="LauncherSwitch"/> needs to know.</summary>
    internal enum LaunchFront
    {
        /// <summary>Nothing, for a moment: Windows is between two windows.</summary>
        Nothing,
        /// <summary>Windows' own way to go to another window: Task View, Alt+Tab, the taskbar, Task Manager.</summary>
        Switcher,
        /// <summary>A launcher's window, or the window the loading screen offers.</summary>
        Launcher,
        /// <summary>Anything else: Scarlett, the game, another program.</summary>
        Other,
    }

    /// <summary>
    /// Tells the player going to a launcher themselves from a launcher that took the front: the loading screen
    /// covers the launcher again after the second, not after the first. The player comes from one of Windows' switchers;
    /// a launcher takes the front straight from Scarlett or from another program. An Alt+Tab over before the next look (350
    /// ms) isn't seen, and a launcher that takes the front straight from a switcher counts as gone to.
    /// </summary>
    internal sealed class LauncherSwitch
    {
        private static readonly string[] Switchers =
        {
            "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd", // Task View and Alt+Tab
            DesktopControls.XboxTaskViewClass, "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "TaskManagerWindow",
        };

        private bool _fromSwitcher;

        public static bool IsSwitcher(string windowClass) => Switchers.Contains(windowClass, StringComparer.Ordinal);

        /// <summary>One look, at every poll. True when the player has just gone to the launcher from a switcher.</summary>
        public bool Went(LaunchFront front)
        {
            if (front == LaunchFront.Nothing) return false;
            bool went = _fromSwitcher && front == LaunchFront.Launcher;
            _fromSwitcher = front == LaunchFront.Switcher;
            return went;
        }
    }
}
