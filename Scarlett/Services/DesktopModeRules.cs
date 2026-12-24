using System;

namespace Scarlett.Services
{
    /// <summary>What a press of "Switch to desktop mode" does (<see cref="DesktopModeRules.ForSwitch"/>).</summary>
    internal enum DesktopSwitch
    {
        /// <summary>Leave Xbox mode and stay running with no window, for Quick access on the desktop.</summary>
        Background,
        /// <summary>The old way: leave Xbox mode if it is on, then close Scarlett.</summary>
        Quit,
    }

    /// <summary>What Scarlett does when Windows says Xbox mode turned on or off (<see cref="DesktopModeRules.ForXboxModeChange"/>).</summary>
    internal enum DesktopChange
    {
        /// <summary>Nothing: Scarlett's own switch is under way, or the state already matches.</summary>
        Nothing,
        /// <summary>Xbox mode went off with Scarlett up: hide the window and keep running in the background.</summary>
        EnterBackground,
        /// <summary>Xbox mode came back on while in the background: show Scarlett again.</summary>
        LeaveBackground,
    }

    /// <summary>What a redirect (Scarlett started again, a link, Game Bar's or the device's Library button) does (<see cref="DesktopModeRules.ForRedirect"/>).</summary>
    internal enum DesktopRedirect
    {
        /// <summary>As always: Scarlett's window on the tab asked for.</summary>
        Show,
        /// <summary>In the background: Back to Scarlett first (Windows asks), then that tab.</summary>
        Return,
        /// <summary>A Back to Scarlett is under way already: it carries on with what it was asked for.</summary>
        Ignore,
        /// <summary>
        /// Just back from the desktop: Windows starting the home app again (the plain launch it makes on entering Xbox
        /// mode) only brings the window forward, so it doesn't close what the return just opened.
        /// </summary>
        FrontOnly,
    }

    /// <summary>A Quick access action, as far as desktop mode cares (<see cref="DesktopModeRules.ForCardAction"/>).</summary>
    internal enum DesktopCardAction
    {
        /// <summary>A Resume list row that is running: it comes to the front.</summary>
        SwitchToRunning,
        /// <summary>Closing a game or app (Close game, X on a running row): it closes where it is.</summary>
        CloseProgram,
        /// <summary>A Resume list row that is suspended: the resume screen is Scarlett's.</summary>
        ResumeSuspended,
        /// <summary>A Recent row: the loading screen is Scarlett's.</summary>
        StartRecent,
        /// <summary>One of Scarlett's pages (Settings, a controller map, Home).</summary>
        OpenScarlettPage,
        /// <summary>Suspend: the game goes into Quick Resume, which lives on Scarlett's Home.</summary>
        Suspend,
    }

    /// <summary>Where a Quick access action runs (<see cref="DesktopModeRules.ForCardAction"/>).</summary>
    internal enum DesktopCardRoute
    {
        /// <summary>Where it is, as everywhere else.</summary>
        Here,
        /// <summary>Back to Scarlett first, the action waiting until Scarlett's window is back (nothing if the user stays on the desktop).</summary>
        BackToScarlettFirst,
    }

    /// <summary>What the System tab's Power card offers in place of the plain desktop mode row (<see cref="DesktopModeRules.PowerRow"/>).</summary>
    internal enum DesktopPowerRow
    {
        /// <summary>"Switch to desktop mode": Scarlett stays in the background.</summary>
        SwitchToDesktop,
        /// <summary>In desktop mode: "Back to Scarlett", then "Close Scarlett".</summary>
        BackAndClose,
        /// <summary>Where the background state doesn't apply (a living-room PC, the dev modes): the row only closes Scarlett, and says so.</summary>
        CloseOnly,
    }

    /// <summary>
    /// Desktop mode's decisions, free of Windows calls so they can be tested: whether Scarlett may stay in the background
    /// when Xbox mode is left, what a change of Xbox mode, a redirect, a Quick access press or a menu request does while
    /// it is there, and what Quick access opens over on the bare desktop. DesktopMode holds the state and does the work.
    /// </summary>
    internal static class DesktopModeRules
    {
        /// <summary>How long after Back to Scarlett a plain launch only brings the window forward (<see cref="DesktopRedirect.FrontOnly"/>).</summary>
        public static readonly TimeSpan ReturnGrace = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Whether Scarlett may stay running with no window once Xbox mode is left: only after first-run setup, not while
        /// the update page or Xbox mode setup is showing, not on a living-room PC (a normal app there, with Xbox mode off),
        /// and not in the development modes that skip Xbox mode. A device without Xbox mode never gets that far: it is
        /// never on there (<see cref="ForSwitch"/>, <see cref="ForXboxModeChange"/>).
        /// </summary>
        public static bool MayRunInBackground(bool onboarded, bool updateShowing, bool setupShowing, bool livingRoom, bool devMode) =>
            onboarded && !updateShowing && !setupShowing && !livingRoom && !devMode;

        /// <summary>"Switch to desktop mode": the background state where it may be had and Xbox mode is on; otherwise the old way, closing.</summary>
        public static DesktopSwitch ForSwitch(bool mayRunInBackground, bool xboxModeOn) =>
            mayRunInBackground && xboxModeOn ? DesktopSwitch.Background : DesktopSwitch.Quit;

        /// <summary>
        /// Windows says Xbox mode changed (by any route: Scarlett's own switch, Windows' own, a shortcut).
        /// <paramref name="switching"/>: Scarlett's own Leave or Enter is under way, which finishes the job itself, so the
        /// change is left to it and nothing happens twice. Otherwise: from on to off (<paramref name="wasOn"/>) while
        /// Scarlett is up and may stay in the background → the background; on while in the background → Scarlett shows
        /// again. Anything else already matches (a repeated "off" never hides a Scarlett that was shown on the desktop).
        /// </summary>
        public static DesktopChange ForXboxModeChange(bool wasOn, bool xboxModeOn, bool active, bool switching, bool mayRunInBackground)
        {
            if (switching) return DesktopChange.Nothing;
            if (xboxModeOn) return active ? DesktopChange.LeaveBackground : DesktopChange.Nothing;
            return wasOn && !active && mayRunInBackground ? DesktopChange.EnterBackground : DesktopChange.Nothing;
        }

        /// <summary>
        /// Quick access's header names the bare desktop "Desktop": over explorer's desktop or a taskbar
        /// (<paramref name="bareDesktopWindow"/>), or in desktop mode over a window whose program has no name to show.
        /// Over a library game or app (<paramref name="libraryItem"/>) its name, as always.
        /// </summary>
        public static bool HeaderIsDesktop(bool libraryItem, bool bareDesktopWindow, bool active, bool hasProgramName) =>
            !libraryItem && (bareDesktopWindow || (active && !hasProgramName));

        /// <summary>
        /// A redirect to the running Scarlett. Not in the background: as always. In the background: Back to Scarlett
        /// first, unless one is under way (<paramref name="returning"/>, it carries on with its own tab). Just back
        /// (<paramref name="justReturned"/>, within <see cref="ReturnGrace"/>): a plain launch to Home
        /// (<paramref name="plainHome"/>, as Windows makes when it starts the home app) only brings the window forward.
        /// </summary>
        public static DesktopRedirect ForRedirect(bool active, bool returning, bool justReturned, bool plainHome)
        {
            if (active) return returning ? DesktopRedirect.Ignore : DesktopRedirect.Return;
            if (returning) return DesktopRedirect.Ignore;
            return justReturned && plainHome ? DesktopRedirect.FrontOnly : DesktopRedirect.Show;
        }

        /// <summary>
        /// Whether a Scarlett that has just started asks Windows for the front: opened by a link or a file
        /// (<paramref name="fromLink"/>), by Game Bar's Home or Library button (<paramref name="gameBarTab"/>, the tab it
        /// asks for), as those bring a running Scarlett forward too, or on a living-room PC. Any other start leaves it to
        /// Windows: the restart after a crash is a plain one, and may come behind the game being played.
        /// </summary>
        public static bool StartsInFront(bool fromLink, string? gameBarTab, bool livingRoom) =>
            fromLink || gameBarTab != null || livingRoom;

        /// <summary>
        /// Where a Quick access action runs. Outside desktop mode always where it is. In desktop mode, switching to a
        /// running game or app, or closing one, stays on the desktop; anything that needs Scarlett's window (the resume
        /// screen, the loading screen, one of its pages, Quick Resume) goes Back to Scarlett first.
        /// </summary>
        public static DesktopCardRoute ForCardAction(bool active, DesktopCardAction action)
        {
            if (!active) return DesktopCardRoute.Here;
            return action is DesktopCardAction.SwitchToRunning or DesktopCardAction.CloseProgram
                ? DesktopCardRoute.Here : DesktopCardRoute.BackToScarlettFirst;
        }

        /// <summary>
        /// The full in-game menu (and Quick access's Full menu row) may open: not in desktop mode, where its Home, Suspend,
        /// Switch to and in-Scarlett presentation would all need Scarlett's hidden window. The card opens instead.
        /// </summary>
        public static bool FullMenuAllowed(bool active) => !active;

        /// <summary>
        /// What Quick access opens over. Outside desktop mode the window in front, or nothing (zero: the Command Center
        /// widget) when there is none or it is Scarlett's own, as before. In desktop mode the shell's desktop window
        /// stands in for nothing in front, so the card opens on the desktop's display (zero again when there is no shell).
        /// </summary>
        public static IntPtr QuickMenuTarget(bool active, IntPtr foreground, int foregroundPid, int ownPid, IntPtr shellWindow)
        {
            bool nothing = foreground == IntPtr.Zero || foregroundPid == ownPid;
            if (!active) return nothing ? IntPtr.Zero : foreground;
            return nothing || foregroundPid == 0 ? shellWindow : foreground;
        }

        /// <summary>
        /// Quick access couldn't take the focus over <paramref name="failedOver"/>: in desktop mode it tries once more over
        /// the shell's desktop window (zero: the widget, as before; also when that is where it just failed).
        /// </summary>
        public static IntPtr FallbackTarget(bool active, IntPtr failedOver, IntPtr shellWindow) =>
            active && shellWindow != IntPtr.Zero && failedOver != shellWindow ? shellWindow : IntPtr.Zero;

        /// <summary>
        /// A window of the bare desktop, by its class: explorer's desktop (Progman, WorkerW) or a taskbar. Quick access's
        /// header names it "Desktop" rather than the program (explorer) it belongs to.
        /// </summary>
        public static bool IsBareDesktop(string? windowClass) =>
            windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

        /// <summary>
        /// The Power card's desktop mode row: in desktop mode Back to Scarlett and Close Scarlett; where Scarlett may stay
        /// in the background, Switch to desktop mode; elsewhere (a living-room PC, the dev modes) it only ever closed
        /// Scarlett, and is named for that.
        /// </summary>
        public static DesktopPowerRow PowerRow(bool active, bool mayRunInBackground) =>
            active ? DesktopPowerRow.BackAndClose : mayRunInBackground ? DesktopPowerRow.SwitchToDesktop : DesktopPowerRow.CloseOnly;
    }
}
