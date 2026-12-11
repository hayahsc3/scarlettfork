using System;

namespace Scarlett.Services
{
    /// <summary>What asking for the quick menu does now (QuickMenu.ForRequest, QuickMenu.Presentation, QuickMenu.Fallback).</summary>
    internal enum QuickMenuStep
    {
        /// <summary>Nothing: the full in-game menu is open and holds the screen.</summary>
        Ignore,
        /// <summary>The quick menu is open: it closes, and what it opened over has the focus again.</summary>
        Close,
        /// <summary>The sidebar opens over whatever is in front, which keeps running and drawing beside it.</summary>
        Sidebar,
        /// <summary>Scarlett's own window is in front: the menu over Home instead.</summary>
        HomeMenu,
        /// <summary>The full in-game menu over the game, which pauses or freezes it as it always has.</summary>
        FullMenu,
        /// <summary>The Command Center widget in Game Bar, as before the quick menu.</summary>
        Widget,
        /// <summary>Game Bar is on screen: the press closes it.</summary>
        CloseGameBar,
        /// <summary>No window is in front at this moment: look once more shortly.</summary>
        LookAgain,
    }

    /// <summary>
    /// The quick menu, shown as "Quick access": a sidebar over a running game or app, which keeps running and drawing
    /// beside it, unlike the full in-game menu. It replaces Game Bar and its Command Center widget where Scarlett opened
    /// those before. Its own window takes the focus (as Game Bar does) so the game stops reading the controller while it
    /// is open. These are its decisions, free of Windows calls so they can be tested; its tabs, the Game tab's buttons
    /// and the Command Center tiles are the menu's entries (Surfaces.GameMenuEntries). GameMenuSurface.QuickMenu.cs draws
    /// it and MainWindow opens it.
    /// </summary>
    internal static class QuickMenu
    {
        /// <summary>
        /// The tab it opens on, every time: the Game tab, with the cursor on Resume, so A is back in the game and Home,
        /// Suspend, Close game and Switch to are a press away; Command Center is one tab to the right. The one place to change it (a context without it opens on its first tab: GameMenuViewModel.TabToOpen).
        /// </summary>
        public const MenuTab Opening = MenuTab.Game;

        /// <summary>
        /// The quick menu as a Windows action (a hold, a device button's function, a secondary function, a Desktop map
        /// button): an open quick menu closes; the full in-game menu, open over a game, keeps the screen; Scarlett in
        /// front gets the menu over Home (the quick menu is for over games and apps); anything else gets the sidebar.
        /// </summary>
        public static QuickMenuStep ForAction(bool quickMenuOpen, bool fullMenuOpen, bool scarlettInFront)
        {
            if (quickMenuOpen) return QuickMenuStep.Close;
            if (fullMenuOpen) return QuickMenuStep.Ignore;
            return scarlettInFront ? QuickMenuStep.HomeMenu : QuickMenuStep.Sidebar;
        }

        /// <summary>How long after a press that found no window in front it looks again (<see cref="OverFront"/>).</summary>
        public const int LookAgainMs = 350;

        /// <summary>
        /// What a press for the sidebar does with what is in front, before anything opens.
        /// Game Bar on screen: the press closes it, as the button that opens it does, rather than opening the sidebar
        /// under it.
        /// Game Bar's frame in front with Game Bar closed: in Xbox mode Game Bar hands the focus back to whatever had it
        /// when it opened, and when that was nothing (or its own frame) the hidden frame keeps it. Windows gives the
        /// sidebar no focus over that frame, so it would show, fail its check and fall back to Game Bar, at every press
        /// (seen on an Xbox Ally X with 0.2.4). Scarlett's own window is what shows behind it: the menu over Home.
        /// No window in front (one is closing or on its way, as while a game comes back from Quick Resume): look once
        /// more after <see cref="LookAgainMs"/>. Still none then: the Command Center widget as before the quick menu,
        /// unless Quick access replaces Game Bar (Settings → In game), when nothing opens: Game Bar opened over nothing
        /// is how its frame comes to keep the focus.
        /// </summary>
        public static QuickMenuStep OverFront(bool gameBarOnScreen, bool gameBarFrameInFront, bool somethingToOpenOver, bool lookedAgain, bool replacesGameBar)
        {
            if (gameBarOnScreen) return QuickMenuStep.CloseGameBar;
            if (gameBarFrameInFront) return QuickMenuStep.HomeMenu;
            if (somethingToOpenOver) return QuickMenuStep.Sidebar;
            if (!lookedAgain) return QuickMenuStep.LookAgain;
            return replacesGameBar ? QuickMenuStep.Ignore : QuickMenuStep.Widget;
        }

        /// <summary>
        /// How the quick menu shows over what is in front. A recognised game in exclusive full screen hides every window
        /// drawn over it, so with the in-game menu on it gets the full menu instead (which comes to Scarlett's window).
        /// Everything else gets the sidebar.
        /// </summary>
        public static QuickMenuStep Presentation(bool exclusiveFullScreen, bool gameInFront, bool inGameMenu) =>
            exclusiveFullScreen && gameInFront && inGameMenu ? QuickMenuStep.FullMenu : QuickMenuStep.Sidebar;

        /// <summary>
        /// The sidebar could not take the focus (Windows refused it): the full menu over a recognised game while the in-game
        /// menu is on, otherwise the Command Center widget as before.
        /// </summary>
        public static QuickMenuStep Fallback(bool gameInFront, bool inGameMenu) =>
            gameInFront && inGameMenu ? QuickMenuStep.FullMenu : QuickMenuStep.Widget;

        /// <summary>The "Full menu" row (and Y): only over a recognised library game, and only while the in-game menu is on.</summary>
        public static bool OffersFullMenu(bool gameUnder, bool inGameMenu) => gameUnder && inGameMenu;

        /// <summary>
        /// The sidebar's width in Scarlett's design units: about a third of the screen <paramref name="room"/> units
        /// across, within <paramref name="min"/> and <paramref name="max"/>. The same rule over Home and over a game.
        /// </summary>
        public static double SidebarWidth(double room, double min, double max)
        {
            if (double.IsNaN(room) || room <= 0) room = InterfaceScale.DesignWidth;
            return Math.Clamp(room / 3, min, Math.Max(min, max));
        }

        /// <summary>
        /// The sidebar's width in physical pixels: <paramref name="width"/> design units at <paramref name="pixelsPerUnit"/>,
        /// never wider than the display.
        /// </summary>
        public static int SidebarPixels(double width, double pixelsPerUnit, int displayWidth) =>
            Math.Clamp((int)Math.Round(width * Math.Max(0, pixelsPerUnit)), 0, Math.Max(0, displayWidth));

        /// <summary>
        /// Where the performance overlay goes across the screen while the sidebar covers the left <paramref name="sidebar"/>
        /// pixels of it: its usual place (<paramref name="x"/>), or just right of the sidebar when that place is under it.
        /// <paramref name="left"/> is the left edge of the area the overlay is placed in, <paramref name="margin"/> its gap
        /// from an edge. No sidebar: the usual place.
        /// </summary>
        public static int OverlayX(int x, int left, int margin, int sidebar) =>
            sidebar > 0 ? Math.Max(x, left + sidebar + margin) : x;

        /// <summary>How often a waiting hand-back of the focus looks at the controller (<see cref="HandBackNow"/>).</summary>
        public const int HandBackPollMs = 15;

        /// <summary>
        /// How long a hand-back waits for the controller's buttons at most: a button held on purpose (or a stuck reading)
        /// must not keep the game from its focus for long.
        /// </summary>
        public const int HandBackGiveUpMs = 1000;

        /// <summary>
        /// What closing the quick menu does with the focus. Not given back (it went elsewhere, or the sidebar never had
        /// it): nothing. Given back with a controller button still down (the B, A or menu button that closed it): it
        /// waits, or the game would read that button as pressed the moment it is in front, or see it let go. Its window
        /// hidden at once (the full menu, sleep): no window is left to keep the focus meanwhile, so at once.
        /// </summary>
        public static QuickFocusBack FocusBack(bool giveBack, bool buttonDown, bool hiddenAtOnce)
        {
            if (!giveBack) return QuickFocusBack.None;
            return buttonDown && !hiddenAtOnce ? QuickFocusBack.Wait : QuickFocusBack.Now;
        }

        /// <summary>
        /// A waiting hand-back goes ahead once no button is down, or once it has waited <see cref="HandBackGiveUpMs"/>
        /// (<paramref name="waitedMs"/>) whatever is held.
        /// </summary>
        public static bool HandBackNow(bool buttonDown, long waitedMs) => !buttonDown || waitedMs >= HandBackGiveUpMs;
    }

    /// <summary>What closing the quick menu does with the focus (<see cref="QuickMenu.FocusBack"/>).</summary>
    internal enum QuickFocusBack
    {
        /// <summary>It stays where it is.</summary>
        None,
        /// <summary>Back to what the menu was over, now.</summary>
        Now,
        /// <summary>Back to what the menu was over once the controller's buttons are let go; the sidebar's window keeps it meanwhile.</summary>
        Wait,
    }
}
