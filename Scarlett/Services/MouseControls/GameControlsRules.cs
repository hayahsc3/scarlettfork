using Scarlett.Models;
using Scarlett.Services.FrameLimiter;

namespace Scarlett.Services.MouseControls
{
    /// <summary>Who has the controller in a game: the game or Scarlett.</summary>
    internal enum GameControls
    {
        /// <summary>The game itself, with its controller map.</summary>
        Own,
        /// <summary>Scarlett, as mouse and keyboard.</summary>
        Mouse,
    }

    /// <summary>Whether Mouse controls may run in a game.</summary>
    internal enum MouseControlsAllowed
    {
        Yes,
        /// <summary>Allowed, but the game couldn't be checked for anti-cheat: say so.</summary>
        Unchecked,
        /// <summary>The game has anti-cheat. Input sent by a program can be taken for cheating there.</summary>
        AntiCheat,
    }

    /// <summary>
    /// Which Controls choices a game has, and when Mouse controls are offered. Free of Windows calls and of the settings
    /// store so it can be tested.
    /// </summary>
    internal static class GameControlsRules
    {
        /// <summary>
        /// Mouse controls in this game. Refused with any anti-cheat <see cref="AntiCheatCheck"/> finds, and in games Steam
        /// lists with VAC, which leaves nothing in the folder. The player's "can't suspend" mark says nothing about
        /// anti-cheat and doesn't count. A folder that can't be read or isn't known is no refusal, unlike for the frame
        /// limiter, since nothing is loaded into the game; but it ends that check early, so the programs running are looked
        /// at here as well.
        /// </summary>
        public static MouseControlsAllowed ForMouse(AntiCheatFacts facts, bool vac)
        {
            if (vac) return MouseControlsAllowed.AntiCheat;
            var verdict = AntiCheatCheck.Decide(facts with { PlayerMark = false });
            if (!verdict.Refuse) return MouseControlsAllowed.Yes;
            if (verdict.Fact is not (AntiCheatFact.FolderUnreadable or AntiCheatFact.FolderUnknown)) return MouseControlsAllowed.AntiCheat;
            bool riot = AntiCheatCheck.IsRiotGame(facts);
            if (riot) return MouseControlsAllowed.AntiCheat;
            foreach (var process in facts.Processes)
                if (AntiCheatCheck.MatchProcess(process, riot) != null) return MouseControlsAllowed.AntiCheat;
            return MouseControlsAllowed.Unchecked;
        }

        /// <summary>
        /// Offer Mouse controls for this game: once, only where Steam lists no controller support, only while nothing was
        /// chosen, and only where they may run and the game could be checked. They never come on by themselves.
        /// </summary>
        public static bool ShouldOffer(ControllerSupport support, bool chosen, bool offeredBefore, MouseControlsAllowed allowed) =>
            support == ControllerSupport.NotListed && !chosen && !offeredBefore && allowed == MouseControlsAllowed.Yes;

        /// <summary>
        /// Mouse controls would act twice: the game takes the controller itself (fully or partly), so it needs a warning.
        /// </summary>
        public static bool MayActTwice(ControllerSupport support) => support is ControllerSupport.Partial or ControllerSupport.Full;

        /// <summary>
        /// The choice for a game. One with desktop controls turned on (the switch from before Mouse controls, which only
        /// counts while desktop controls are on in Settings) has Mouse controls with the layout saved for it, or the Desktop
        /// map. Where Mouse controls aren't offered (the Stable channel) that switch is all there is.
        /// </summary>
        public static GameControls Chosen(bool offered, bool mouse, bool desktopInGame) =>
            desktopInGame || (offered && mouse) ? GameControls.Mouse : GameControls.Own;

        /// <summary>
        /// Esc is no pause in this game, so the in-game menu and Quick Resume don't press it: Mouse controls with the Desktop
        /// map, which is how a browser in the Games tab runs (Esc leaves its full screen or stops a page loading). In a game
        /// with a layout made for games Esc pauses, as in any other.
        /// </summary>
        public static bool KeepsEscBack(GameControls inUse, string? layout) =>
            inUse == GameControls.Mouse && MouseLayouts.Get(layout).Id == MouseLayouts.SameAsDesktop;

        /// <summary>The choice in use: Mouse controls that may no longer run (an update brought anti-cheat) leave the game its own controls.</summary>
        public static GameControls InUse(GameControls chosen, MouseControlsAllowed allowed) =>
            chosen == GameControls.Mouse && allowed != MouseControlsAllowed.AntiCheat ? GameControls.Mouse : GameControls.Own;
    }
}
