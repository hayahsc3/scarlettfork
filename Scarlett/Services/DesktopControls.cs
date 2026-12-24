using Scarlett.Models;
using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>
    /// What DesktopControlsService knows about the window in front, gathered on the UI thread and handed to
    /// <see cref="DesktopControls.Decide"/>. Plain values only, so the rules can be tested without Windows.
    /// </summary>
    internal sealed record DesktopFacts
    {
        /// <summary>A sleep is under way (SleepCoordinator.Active).</summary>
        public bool Sleeping { get; init; }
        /// <summary>First-run setup is finished; before that the controller belongs to Scarlett's own pages.</summary>
        public bool OnboardingDone { get; init; } = true;
        /// <summary>The app that has the controller instead of Scarlett (GyroAimService.ControllerHolder), or null.</summary>
        public string? ControllerHolder { get; init; }
        /// <summary>The app that keeps it also in a game the player chose Mouse controls for (GyroAimService.ChosenGameHolder: not Armoury Crate), or null.</summary>
        public string? ChosenGameHolder { get; init; }
        /// <summary>One of Scarlett's own screens is in front (ScarlettScreens); a dialog shown for it, such as the program picker, is not.</summary>
        public bool ScarlettInFront { get; init; }
        /// <summary>Scarlett's in-game menu is open (it leaves the game's window in front).</summary>
        public bool MenuOpen { get; init; }
        /// <summary>
        /// Scarlett's loading screen is showing for a game that is starting (not a launcher's window in its place): its
        /// buttons are the loading screen's, even with the game's window in front under it. Only said while Mouse controls
        /// are on offer.
        /// </summary>
        public bool LoadingScreen { get; init; }
        /// <summary>
        /// Game Bar is on screen over what is in front (CommandCenterBridge.GameBarOnScreen). In Xbox mode it never
        /// becomes the window in front, so the program in front says nothing about it.
        /// </summary>
        public bool GameBarOnScreen { get; init; }
        /// <summary>The name of the game in Scarlett's library that the process in front belongs to, or null.</summary>
        public string? KnownGame { get; init; }
        /// <summary>That game's key (Game.Key), which <see cref="DesktopControlsSettings.OnGames"/> keeps.</summary>
        public string? KnownGameKey { get; init; }
        /// <summary>Mouse controls are on offer (ExperimentalFeature.MouseControls).</summary>
        public bool MouseControlsOffered { get; init; }
        /// <summary>Mouse controls are chosen for that game (GameControlsService.Chosen): on whatever the switch in Settings says.</summary>
        public bool MouseControls { get; init; }
        /// <summary>Why they may not run in it (anti-cheat, or not checked for it yet), for the log; null when they may.</summary>
        public string? KnownGameRefused { get; init; }
        /// <summary>The process that owns the window in front (for a Store app, the app's own process rather than its frame host).</summary>
        public int ProcessId { get; init; }
        /// <summary>That process's program, or null when it can't be read.</summary>
        public string? ProgramPath { get; init; }
        /// <summary>The class name of the top-level window in front.</summary>
        public string? WindowClass { get; init; }
        /// <summary>The window in front covers its monitor exactly and has no caption (see <see cref="DesktopControls.CoversMonitor"/>).</summary>
        public bool FullScreen { get; init; }
        /// <summary>
        /// Scarlett opened Task View and this is the window that came up for it (<see cref="XboxTaskViewMark"/>): in Xbox
        /// mode the window class alone can't tell Task View from ShellHost's other screens.
        /// </summary>
        public bool OpenedTaskView { get; init; }
        /// <summary>The player turned desktop controls on with the toggle, for as long as automatic switching is off (<see cref="DesktopControlsSettings.SwitchAutomatically"/>).</summary>
        public bool TurnedOnByHand { get; init; }
        /// <summary>The app they were turned on in then, where they run even if the rules or the off list would keep them off; null without one.</summary>
        public string? TurnedOnIn { get; init; }
        /// <summary>Desktop controls were on in the app or on the desktop that was in front before one of Windows' own surfaces came up (<see cref="DesktopControls.WindowsSurface"/>).</summary>
        public bool OnBehind { get; init; }
    }

    /// <summary>
    /// Which ShellHost frame is Task View. In Xbox mode ShellHost draws Task View, Quick settings and its other screens in
    /// one full-screen frame (the same window, <see cref="DesktopControls.XboxTaskViewClass"/>, no title, nothing UI
    /// Automation can read), so the window can't say which screen it shows. What can: Scarlett itself just opened Task
    /// View (Win + Tab, from a hold shortcut, the View button or a widget button). That frame counts as Task View from the
    /// moment it comes to front, within <see cref="WindowMs"/> of the press, until something else is in front. The others
    /// keep Windows' own controller navigation. Task View opened some other way isn't known, and keeps that too.
    /// Pure: times and windows are given, so it can be tested.
    /// </summary>
    internal sealed class XboxTaskViewMark
    {
        /// <summary>How long after Scarlett's Win + Tab the frame may take to come to front.</summary>
        public const long WindowMs = 2500;

        /// <summary>How long something else, or nothing, may be in front without the frame losing its mark: closing a window from Task View can move the focus for a moment.</summary>
        public const long GapMs = 1000;

        private long _sentAt = long.MinValue, _gapSince = long.MinValue;
        private IntPtr _window;
        private bool _closing;

        /// <summary>
        /// Scarlett sent Win + Tab at <paramref name="now"/> (Environment.TickCount64). With Task View already up that
        /// closes it, so the frame coming to front next is some other screen.
        /// </summary>
        public void Sent(long now)
        {
            if (_window != IntPtr.Zero && _gapSince == long.MinValue) { _closing = true; return; }
            _window = IntPtr.Zero;
            _sentAt = now;
        }

        /// <summary>
        /// The window in front now (and whether it is the ShellHost frame): true while it is the frame that came up for
        /// Scarlett's Task View. Anything else in front for longer than <see cref="GapMs"/> forgets it, so the frame
        /// showing another screen later isn't it.
        /// </summary>
        public bool Update(IntPtr window, bool shellFrame, long now)
        {
            if (window == IntPtr.Zero || !shellFrame)
            {
                if (_closing) { _window = IntPtr.Zero; _closing = false; }
                if (_gapSince == long.MinValue) _gapSince = now;
                return false;
            }
            if (_gapSince != long.MinValue && now - _gapSince > GapMs) _window = IntPtr.Zero;
            _gapSince = long.MinValue;
            if (_sentAt != long.MinValue && now - _sentAt >= 0 && now - _sentAt <= WindowMs)
            {
                _window = window;
                _sentAt = long.MinValue;
            }
            return _window == window;
        }
    }

    /// <summary>
    /// Whether desktop controls are on for what is in front, and why (for the log). <see cref="App"/> is the app's name as
    /// the off and on lists keep it, or null when nothing app-like is in front. <see cref="CountsAsGame"/>: the rules
    /// alone (a known game, an app that takes the controller itself, or an unknown program full screen) keep it off, so
    /// turning it on by hand puts it on an on list. <see cref="CanToggle"/>: it may be turned on or off by hand (not
    /// Scarlett, Game Bar or nothing). <see cref="GameKey"/>: the key of the library game in front, which is turned on or off
    /// in <see cref="DesktopControlsSettings.OnGames"/> instead of the app lists; null for anything else.
    /// <see cref="PointerOnly"/>: on, but only the pointer and the mouse buttons (<see cref="DesktopControls.PointerOnlySettings"/>),
    /// over Windows' own surfaces that the controller drives itself (Start, Search, the notification centre, Quick settings).
    /// <see cref="TaskView"/>: desktop controls are off, but Scarlett presses Task View's own keys for the controller
    /// (<see cref="DesktopControls.TaskViewSettings"/>).
    /// </summary>
    internal readonly record struct DesktopDecision(bool On, string Reason, string? App, bool CountsAsGame, bool CanToggle, string? GameKey = null,
        bool PointerOnly = false, bool TaskView = false);

    /// <summary>
    /// What the desktop controls toggle acts on: an app by its name, or a library game by its key (<see cref="GameKey"/> and
    /// <see cref="GameName"/> are set only for a game). See <see cref="DesktopControls.ToggleTarget"/>.
    /// </summary>
    internal readonly record struct DesktopTarget(string App, string? Path, bool CountsAsGame, string? GameKey, string? GameName);

    /// <summary>Which arrow keys a stick in arrow-keys mode holds.</summary>
    [Flags]
    internal enum StickArrows { None = 0, Up = 1, Down = 2, Left = 4, Right = 8 }

    /// <summary>What View and Menu did this tick (see <see cref="ViewMenuPresses"/>).</summary>
    [Flags]
    internal enum ViewMenuEvents { None = 0, TapView = 1, TapMenu = 2, HoldMenu = 4 }

    /// <summary>
    /// The rules of desktop controls: the controller works as mouse and keyboard while an app that isn't a game is in
    /// front, or a game of the library they were turned on for (a browser added to the Games tab). DesktopControlsService gathers the facts and runs the output; everything decided here is free of Windows
    /// calls so it can be tested.
    /// </summary>
    internal static class DesktopControls
    {
        /// <summary>
        /// Window classes of apps that read the controller themselves. Scarlett can't hide the controller from the app in
        /// front, so in an app that already moves its focus with the stick or the D-pad every press would act twice.
        /// "ApplicationFrameWindow" and "Windows.UI.Core.CoreWindow" are UWP and XAML apps (Windows Settings, Microsoft
        /// Store, the Xbox app, the Start menu and search, which all navigate with a controller); WinUI 3 desktop apps use
        /// "WinUIDesktopWin32WindowClass" and get controller focus navigation from XAML the same way.
        /// </summary>
        public static readonly IReadOnlySet<string> ControllerNativeClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "ApplicationFrameWindow", "Windows.UI.Core.CoreWindow", "WinUIDesktopWin32WindowClass",
        };

        /// <summary>
        /// Windows' own switchers, which belong to explorer.exe and so would count as the desktop: Task View, Alt + Tab
        /// and the snap layouts share the first window class; the other two are Task View and Alt + Tab as older Windows
        /// versions show them. They move their focus with the D-pad and choose with A
        /// themselves, so with desktop controls on every press acted twice there (an arrow key as well, a click as well).
        /// Off whatever the app lists say: those are about File Explorer and the desktop.
        /// </summary>
        public static readonly IReadOnlySet<string> SwitcherClasses = new HashSet<string>(StringComparer.Ordinal)
        {
            "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd",
        };

        /// <summary>
        /// Task View as Xbox mode shows it (the Xbox full screen experience): a full-screen window of ShellHost with this
        /// class and no title, not the switcher class above. Read on a Legion Go 2 with Task View open. ShellHost shows
        /// its other Xbox mode screens (Quick settings among them) in the same frame, so the class only counts with
        /// <see cref="DesktopFacts.OpenedTaskView"/> (<see cref="XboxTaskViewMark"/>).
        /// It is a controller screen: desktop controls are never on over it. Whether Windows drives it with the controller
        /// isn't certain (on 2026-12-16 nothing moved in it on that Go 2, even with Scarlett closed), so Scarlett presses
        /// the keys Task View itself understands (<see cref="TaskViewSettings"/>) and holds Windows' controller keys back
        /// meanwhile: whichever way Windows has it, a press does one thing.
        /// </summary>
        public const string XboxTaskViewClass = "ShellUXFrameWindowClass";

        /// <summary>The program that draws <see cref="XboxTaskViewClass"/>.</summary>
        public const string ShellHost = "shellhost.exe";

        /// <summary>
        /// Controller-first programs by file name, for the same reason: the Xbox app, Playnite's full-screen mode, Kodi
        /// and Moonlight. Steam's Big Picture is steamwebhelper.exe shown full screen (the ordinary Steam window is the
        /// same program, which stays a desktop app); see <see cref="ControllerNative"/>.
        /// </summary>
        public static readonly IReadOnlySet<string> ControllerNativePrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "xboxpcapp.exe", "xboxpcappce.exe", "playnite.fullscreenapp.exe", "kodi.exe", "moonlight.exe",
        };

        /// <summary>Steam's browser process, which draws Big Picture as well as the ordinary Steam window.</summary>
        public const string SteamWebHelper = "steamwebhelper.exe";

        /// <summary>
        /// Programs that are known desktop apps even when they fill the screen (a video full screen in a browser or a
        /// player, File Explorer and the desktop itself, whose window covers the monitor), so the full-screen rule doesn't
        /// take them for an unknown game.
        /// </summary>
        public static readonly IReadOnlySet<string> DesktopPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "msedge.exe", "chrome.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "arc.exe",
            "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe",
            "explorer.exe",
        };

        /// <summary>
        /// Game Bar and its widgets (Scarlett's Command Center among them): an overlay over whatever was in front, which
        /// navigates with the controller itself. Toggling while it is open acts on the app behind it.
        /// </summary>
        public static readonly IReadOnlySet<string> GameBarPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "gamebar.exe", "gamebarftserver.exe", "gamebarpresencewriter.exe", "xboxgamebarwidgets.exe", "scarlettwidget.exe",
        };

        /// <summary>
        /// Windows' own surfaces that come and go over an app and that Windows drives with the controller itself: Start,
        /// Search and the notification centre (with its calendar), whose windows are <c>Windows.UI.Core.CoreWindow</c>, and
        /// Quick settings (<see cref="QuickSettingsClass"/>). Desktop controls never switch on for them. Where they were on
        /// already (Start opened from the desktop with the pointer) they keep only the pointer and the mouse buttons
        /// (<see cref="PointerOnlySettings"/>), so the pointer doesn't freeze. Windows' controller keys are not held back
        /// either way: the D-pad, A, B and the left stick work as Windows has them, without acting twice.
        /// </summary>
        public static readonly IReadOnlySet<string> PointerOnlyPrograms = new HashSet<string>(StringComparer.Ordinal)
        {
            "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe", "shellexperiencehost.exe", "shellhost.exe",
        };

        /// <summary>The window classes of those surfaces: Quick settings' own, and everything else's.</summary>
        public const string CoreWindowClass = "Windows.UI.Core.CoreWindow", QuickSettingsClass = "ControlCenterWindow";

        /// <summary>The lock screen's program (the secure desktop shows no foreground window at all: process 0).</summary>
        public const string LockScreen = "lockapp.exe";

        /// <summary>The rules, in order; the first that applies decides. The reason is for the log ("off (reason)").</summary>
        public static DesktopDecision Decide(DesktopControlsSettings settings, DesktopFacts facts)
        {
            string? app = DesktopMap.AppName(facts.ProgramPath);
            // Windows' own surfaces aren't apps to turn desktop controls on or off for: the toggle acts on what was in
            // front before them.
            bool appLike = app != null && facts.ProcessId > 4 && !facts.ScarlettInFront
                && !GameBarPrograms.Contains(app) && app != LockScreen && app != ShellHost && !WindowsSurface(app, facts);
            // A known game is turned on or off by its key; one without a key can't be (nothing to keep it under).
            string? game = appLike && facts.KnownGame != null ? facts.KnownGameKey : null;
            bool canToggle = appLike && (facts.KnownGame == null || game != null);
            bool countsAsGame = app != null && (facts.KnownGame != null || RulesKeepOff(app, facts));
            DesktopDecision Off(string why) => new(false, why, canToggle ? app : null, countsAsGame, canToggle, game);

            // Not desktop controls, so whatever their settings say: without this the controller may do nothing there.
            if (app != null && XboxTaskView(app, facts) && !facts.Sleeping && facts.OnboardingDone && facts.ControllerHolder == null
                && !facts.ScarlettInFront && !facts.MenuOpen && !facts.GameBarOnScreen)
                return new(false, "Task View in Xbox mode", null, false, false, TaskView: true);

            bool mouse = game != null && facts.MouseControls;
            // The switch in Settings is about apps and the desktop: Mouse controls are a game's own choice, and Start or
            // another of Windows' surfaces over that game keeps the pointer.
            bool overMouse = facts.MouseControlsOffered && facts.OnBehind && app != null && WindowsSurface(app, facts);
            if (!settings.Enabled && !mouse && !overMouse) return Off("turned off in Settings");
            if (facts.Sleeping) return Off("sleep");
            if (!facts.OnboardingDone) return Off("setup isn't finished");
            // Armoury Crate has the controller on an Ally unless Scarlett is in control, but not in a game the player chose these for.
            if ((mouse ? facts.ChosenGameHolder : facts.ControllerHolder) is { } holder) return Off($"{holder} has the controller");
            if (facts.ScarlettInFront) return Off("Scarlett is in front");
            if (facts.MenuOpen) return Off("menu open");
            // Game Bar navigates with the controller itself, over an app or a game alike. The toggle still acts on
            // what is behind it.
            if (facts.GameBarOnScreen) return Off("Game Bar is on screen");
            // A game keeps its own controls unless desktop controls were turned on for it; the app lists don't count
            // for it (its program may be a browser that is on or off as an app elsewhere).
            if (facts.KnownGame != null)
                return !mouse && !(game != null && Contains(settings.OnGames, game)) ? Off($"{facts.KnownGame} is a game")
                    : facts.KnownGameRefused is { } refused ? Off(refused)
                    : facts.LoadingScreen ? Off("the loading screen is up")
                    : new(true, $"turned on in {facts.KnownGame}", app, true, true, game);
            if (facts.ProcessId <= 4 || app == null) return Off("nothing readable in front");
            if (app == LockScreen) return Off("lock screen");
            if (GameBarPrograms.Contains(app)) return Off("Game Bar");
            if (facts.WindowClass != null && SwitcherClasses.Contains(facts.WindowClass)) return Off("Task View");
            // ShellHost's other windows: Quick settings and the rest of Xbox mode's screens, which Windows drives with the
            // controller. They share one window, so nothing on an app list can be meant for one of them.
            if (app == ShellHost && !WindowsSurface(app, facts)) return Off("one of Windows' own screens");
            // A surface over a game that has them keeps the pointer all the same.
            if (!settings.SwitchAutomatically && !facts.TurnedOnByHand && !(facts.OnBehind && WindowsSurface(app, facts))) return Off("automatic switching is off and they weren't turned on by hand");
            if (!settings.SwitchAutomatically && facts.TurnedOnByHand && facts.TurnedOnIn == app && canToggle)
                return new(true, $"turned on by hand in {app}", app, countsAsGame, true);
            if (Contains(settings.OffApps, app)) return Off($"turned off in {app}");
            if (Contains(settings.OnApps, app)) return new(true, $"turned on in {app}", app, countsAsGame, canToggle);
            if (WindowsSurface(app, facts))
                return facts.OnBehind
                    ? new(true, $"{app}: pointer only, Windows drives the rest", app, false, false, PointerOnly: true)
                    : Off($"{app}: Windows drives it with the controller");
            if (ControllerNative(app, facts)) return Off($"{app} takes the controller itself");
            if (LikelyGame(app, facts)) return Off($"{app} is full screen, probably a game");
            return new(true, app, app, countsAsGame, true);
        }

        /// <summary>
        /// What the toggle acts on now: the app or game in front (a game also while the in-game menu is open over it);
        /// nothing for a game that can't be kept; <paramref name="last"/>, the one before, otherwise (Scarlett, Game Bar,
        /// the lock screen or nothing in front). The same while desktop controls are switched off in Settings, since the
        /// toggle can switch them on there.
        /// </summary>
        public static DesktopTarget? ToggleTarget(DesktopDecision decision, DesktopFacts facts, DesktopTarget? last)
        {
            if (decision.CanToggle && decision.App != null)
                return new DesktopTarget(decision.App, facts.ProgramPath, decision.CountsAsGame, decision.GameKey, decision.GameKey != null ? facts.KnownGame : null);
            return facts.KnownGame != null ? null : last;
        }

        /// <summary>
        /// Whether desktop controls are set to be on in an app, by the settings alone (the switch, the off and on lists, and
        /// whether the rules count it as a game): what the toggle and the Command Center show for it. With automatic
        /// switching off it is one switch for every app, <paramref name="byHand"/>.
        /// </summary>
        public static bool OnFor(DesktopControlsSettings settings, string app, bool countsAsGame, bool byHand = false) =>
            settings.Enabled && (settings.SwitchAutomatically
                ? !Contains(settings.OffApps, app) && (Contains(settings.OnApps, app) || !countsAsGame)
                : byHand);

        /// <summary>Whether desktop controls are set to be on in a library game (by its key), by the settings alone.</summary>
        public static bool OnInGame(DesktopControlsSettings settings, string gameKey) =>
            settings.Enabled && Contains(settings.OnGames, gameKey);

        /// <summary>
        /// The toggle pressed over an app or a library game (its key), or with neither known (both null): the settings to
        /// save, whether desktop controls now count as turned on by hand, and whether this turned them on. Null when there
        /// is nothing to turn on or off.
        /// A game is turned on or off by its key, whatever the switches say. An app goes on the off or on list
        /// while they switch automatically. With automatic switching off the toggle is one switch for all apps: on lasts
        /// until the toggle turns it off (or Scarlett closes), so going from one window to the next doesn't need it
        /// again, and the rules still keep games, Scarlett and controller apps out of it (but not the app it was turned on
        /// in: <see cref="DesktopFacts.TurnedOnIn"/>). The app lists stay as they are.
        /// </summary>
        public static (DesktopControlsSettings Settings, bool ByHand, bool On)? Toggle(DesktopControlsSettings settings, string? app,
            string? gameKey, bool countsAsGame, bool byHand)
        {
            bool on;
            DesktopControlsSettings next;
            if (gameKey != null)
            {
                on = !OnInGame(settings, gameKey);
                next = DesktopMap.WithGame(settings, gameKey, on);
            }
            else if (settings.SwitchAutomatically)
            {
                if (app == null) return null;
                on = !OnFor(settings, app, countsAsGame);
                next = DesktopMap.WithApp(settings, app, on, countsAsGame);
            }
            else
            {
                on = !(settings.Enabled && byHand);
                next = settings.Copy();
                byHand = on;
            }
            if (on) next.Enabled = true;
            return (next, byHand, on);
        }

        /// <summary>The last two rules of <see cref="Decide"/>: the app takes the controller itself, or looks like an unknown game.</summary>
        public static bool RulesKeepOff(string app, DesktopFacts facts) =>
            !WindowsSurface(app, facts) && (ControllerNative(app, facts) || LikelyGame(app, facts));

        /// <summary>Task View in Xbox mode (<see cref="XboxTaskViewClass"/>, opened by Scarlett), which gets <see cref="TaskViewSettings"/>.</summary>
        public static bool XboxTaskView(string app, DesktopFacts facts) =>
            facts.OpenedTaskView && app == ShellHost && facts.WindowClass == XboxTaskViewClass;

        /// <summary>One of Windows' own surfaces that keep at most the pointer (<see cref="PointerOnlyPrograms"/>).</summary>
        public static bool WindowsSurface(string app, DesktopFacts facts) =>
            facts.WindowClass is CoreWindowClass or QuickSettingsClass && PointerOnlyPrograms.Contains(app);

        /// <summary>
        /// Whether desktop controls count as on behind a surface that comes up next (<see cref="DesktopFacts.OnBehind"/>):
        /// what was decided for the window before it, once they had really switched on there (<paramref name="running"/>;
        /// the taskbar in front for an instant while Start opens isn't the desktop). A surface, Game Bar, the menu and
        /// nothing in front leave it as it was.
        /// </summary>
        public static bool OnBehindNext(bool before, DesktopFacts facts, DesktopDecision decision, bool running)
        {
            if (facts.GameBarOnScreen || facts.MenuOpen) return before;
            if (facts.ScarlettInFront) return false;
            if (DesktopMap.AppName(facts.ProgramPath) is not { } app || facts.ProcessId <= 4 || WindowsSurface(app, facts)) return before;
            return decision.On && running;
        }

        private const int VkEnter = 0x0D, VkEscape = 0x1B, VkDelete = 0x2E;

        /// <summary>
        /// What the controller presses in Xbox mode's Task View, whatever the Desktop map says: the D-pad and the left
        /// stick are the arrow keys, A Enter (open), B Escape (leave) and X Delete (close the selected window), the keys
        /// Windows documents for Task View. No pointer, no clicks, and nothing on the other buttons.
        /// </summary>
        public static DesktopControlsSettings TaskViewSettings()
        {
            var s = new DesktopControlsSettings { LeftStick = DesktopMap.StickArrows, RightStick = DesktopMap.StickNothing, AimAssistStrength = 0 };
            foreach (var id in DesktopMap.Buttons)
                if (!IsDPad(id)) s.Map[id] = DesktopMap.Nothing;
            s.Map[GamepadInputId.A] = DesktopMap.Key(VkEnter);
            s.Map[GamepadInputId.B] = DesktopMap.Key(VkEscape);
            s.Map[GamepadInputId.X] = DesktopMap.Key(VkDelete);
            return s;

            static bool IsDPad(GamepadInputId id) =>
                id is GamepadInputId.DPadUp or GamepadInputId.DPadDown or GamepadInputId.DPadLeft or GamepadInputId.DPadRight;
        }

        /// <summary>Only moving repeats while held in Task View: X held must close one window, not one after another.</summary>
        public static bool RepeatsInTaskView(int key) => key is >= 0x25 and <= 0x28;

        /// <summary>A or B in Task View: it is about to go (its window stays in front for a moment after).</summary>
        public static bool LeavesTaskView(int key) => key is VkEnter or VkEscape;

        /// <summary>How many seconds after A or B X closes nothing: the window chosen may already be the one that would get it.</summary>
        public const double TaskViewLeavingSeconds = 1;

        /// <summary>Whether a key may be pressed in Task View, <paramref name="sinceLeaving"/> seconds after A or B (NaN: neither yet).</summary>
        public static bool AllowedInTaskView(int key, double sinceLeaving) =>
            key != VkDelete || !(sinceLeaving < TaskViewLeavingSeconds);

        /// <summary>
        /// The settings as they run over a pointer-only surface: every button that isn't a mouse function does nothing
        /// (keys, Windows actions, View and Menu), and a stick that isn't the pointer does nothing (scrolling or arrow keys
        /// would act on top of Windows' own stick and D-pad navigation). The pointer, its speed, aim assist and the mouse
        /// buttons stay as set.
        /// </summary>
        public static DesktopControlsSettings PointerOnlySettings(DesktopControlsSettings settings)
        {
            var copy = settings.Copy();
            foreach (var id in DesktopMap.Buttons)
                if (DesktopMap.KindOf(DesktopMap.Get(settings, id)) != DesktopFunctionKind.Mouse) copy.Map[id] = DesktopMap.Nothing;
            if (DesktopMap.StickMode(settings, left: true) != DesktopMap.StickPointer) copy.LeftStick = DesktopMap.StickNothing;
            if (DesktopMap.StickMode(settings, left: false) != DesktopMap.StickPointer) copy.RightStick = DesktopMap.StickNothing;
            return copy;
        }

        public static bool ControllerNative(string app, DesktopFacts facts) =>
            (facts.WindowClass != null && ControllerNativeClasses.Contains(facts.WindowClass))
            || ControllerNativePrograms.Contains(app)
            || (app == SteamWebHelper && facts.FullScreen);

        public static bool LikelyGame(string app, DesktopFacts facts) => facts.FullScreen && !DesktopPrograms.Contains(app);

        /// <summary>
        /// A window counts as full screen when its rectangle is exactly its monitor's and it has no caption (a maximized
        /// window with a title bar is an ordinary app; a borderless window over the whole screen is how games show).
        /// </summary>
        public static bool CoversMonitor(int left, int top, int right, int bottom, int monitorLeft, int monitorTop, int monitorRight, int monitorBottom, bool hasCaption) =>
            !hasCaption && left == monitorLeft && top == monitorTop && right == monitorRight && bottom == monitorBottom;

        private static bool Contains(List<string>? apps, string app) => apps != null && apps.Contains(app);

        /// <summary>
        /// Whether a button's function is held back while the touch keyboard is showing: keys and Windows actions are (the
        /// keyboard may take the controller itself, and the same press would type twice), mouse functions are not. The
        /// sticks always keep working.
        /// </summary>
        public static bool HeldBackByKeyboard(DesktopFunctionKind kind) => kind is DesktopFunctionKind.Key or DesktopFunctionKind.Action;

        /// <summary>How far a trigger must be pulled to count as pressed, as a button.</summary>
        public const double TriggerPressed = 0.5;

        /// <summary>XInput's buttons plus the trigger bits (<see cref="GyroAim"/>'s values) for triggers past half travel.</summary>
        public static uint PressedMask(ushort buttons, double leftTrigger, double rightTrigger) =>
            buttons
            | (leftTrigger >= TriggerPressed ? 1u << 16 : 0)
            | (rightTrigger >= TriggerPressed ? 1u << 17 : 0);
    }

    /// <summary>
    /// View and Menu in the Desktop map. Their functions run as a tap when the button is let go, not when it goes down,
    /// because both have other uses: pressed together they are the menu shortcut (MainWindow), so a press during which the
    /// other one was down too runs nothing; a long press runs nothing either; and holding Menu for
    /// <see cref="CardHold"/> opens the layout card. Times are seconds on one clock. Not thread-safe: one thread owns it.
    /// </summary>
    internal sealed class ViewMenuPresses
    {
        /// <summary>A press this long or longer is not a tap.</summary>
        public const double LongPress = 0.5;
        /// <summary>Holding Menu this long opens the layout card (once per press).</summary>
        public const double CardHold = 0.6;

        private double _viewAt = double.NaN, _menuAt = double.NaN;
        private bool _chord, _cardOpened;

        /// <summary>Forget any press under way (desktop controls turned off, the card closed).</summary>
        public void Reset()
        {
            _viewAt = _menuAt = double.NaN;
            _chord = _cardOpened = false;
        }

        /// <summary>The buttons' state now; what to do about it.</summary>
        public ViewMenuEvents Update(bool view, bool menu, double now)
        {
            var events = ViewMenuEvents.None;
            if (view && menu) _chord = true;

            if (view && double.IsNaN(_viewAt)) _viewAt = now;
            if (menu && double.IsNaN(_menuAt)) { _menuAt = now; _cardOpened = false; }

            if (menu && !_chord && !_cardOpened && now - _menuAt >= CardHold)
            {
                _cardOpened = true;
                events |= ViewMenuEvents.HoldMenu;
            }

            if (!view && !double.IsNaN(_viewAt))
            {
                if (!_chord && now - _viewAt < LongPress) events |= ViewMenuEvents.TapView;
                _viewAt = double.NaN;
            }
            if (!menu && !double.IsNaN(_menuAt))
            {
                if (!_chord && !_cardOpened && now - _menuAt < LongPress) events |= ViewMenuEvents.TapMenu;
                _menuAt = double.NaN;
                _cardOpened = false;
            }
            // The chord lasts until both are up, so letting go of one first doesn't make the other a tap.
            if (!view && !menu) _chord = false;
            return events;
        }
    }

    /// <summary>
    /// Which of Windows' own controller keys desktop controls hold back. Windows turns the controller into key presses
    /// of its own for the window in front (VK_GAMEPAD_A to VK_GAMEPAD_RIGHT_THUMBSTICK_LEFT), and File Explorer and
    /// other apps move the selection by them, on top of what the Desktop map sends: one press of the D-pad moved twice.
    /// While desktop controls are on for the window in front those keys are swallowed (GamepadKeyMute), and only the
    /// Desktop map's input arrives. Game Bar is steered by the same keys without ever being the window in front, so
    /// they are only held back while Scarlett can tell when it comes up (DesktopFacts.GameBarOnScreen turns desktop
    /// controls off then). A key's release is treated as its press was, so no app ever sees half a press:
    /// a release whose press was held back is held back too, wherever the focus has gone since, and a release whose
    /// press went through goes through. Free of Windows calls so it can be tested; used from one thread.
    /// </summary>
    internal sealed class GamepadKeyBlock
    {
        /// <summary>VK_GAMEPAD_A and VK_GAMEPAD_RIGHT_THUMBSTICK_LEFT: the buttons, the triggers, the D-pad and both sticks' directions lie between.</summary>
        internal const int First = 0xC3, Last = 0xDA;

        private uint _heldBack;

        /// <summary>One of the keys Windows sends for the controller.</summary>
        internal static bool IsGamepadKey(int key) => key is >= First and <= Last;

        /// <summary>
        /// Whether this key event is to be swallowed. <paramref name="down"/> is a press (or its repeat), otherwise a
        /// release; <paramref name="inFront"/> says the window desktop controls are on for is the one in front now.
        /// </summary>
        internal bool Swallows(int key, bool down, bool inFront)
        {
            if (!IsGamepadKey(key)) return false;
            uint bit = 1u << (key - First);
            if (down)
            {
                if (inFront) _heldBack |= bit;
                else _heldBack &= ~bit;
                return inFront;
            }
            bool was = (_heldBack & bit) != 0;
            _heldBack &= ~bit;
            return was;
        }

        /// <summary>Forget every press under way.</summary>
        internal void Reset() => _heldBack = 0;
    }
}
