using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>Whose window is in front, as far as going Home after a title started from Scarlett ends.</summary>
    internal enum TitleFront
    {
        /// <summary>The title's own window.</summary>
        Title,
        /// <summary>Another game of the library.</summary>
        OtherGame,
        /// <summary>An app of the library.</summary>
        OtherApp,
        /// <summary>Scarlett itself, not the in-game menu.</summary>
        Scarlett,
        /// <summary>
        /// Says nothing about what the player is in: the desktop, a launcher, the in-game menu or Quick access, Game Bar,
        /// a program Scarlett doesn't know, or no window for a moment.
        /// </summary>
        Unclear,
    }

    /// <summary>
    /// When a title started from Scarlett ends, Scarlett comes up at Home only if that title was what the player was in:
    /// not over another game, and not over what they are doing in Scarlett (LaunchSurface.ReturnHomeWhenClosed).
    /// </summary>
    internal static class ReturnHomeRules
    {
        // Launchers a player may have in the library that don't have "launcher" in their program's name (HYP is HoYoPlay).
        private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
        {
            "HYP", "HoYoPlay", "Heroic", "Playnite.DesktopApp", "Playnite.FullscreenApp", "itch",
        };

        /// <summary>
        /// A launcher by its program's name, without ".exe": what a game leaves on screen as it ends, not another game being
        /// played, also when it is in the library (<see cref="TitleFront.Unclear"/>).
        /// </summary>
        internal static bool IsLauncher(string process) =>
            process.Contains("Launcher", StringComparison.OrdinalIgnoreCase) || Launchers.Contains(process);

        /// <summary>Whether the player is still in the title, after another look at what is in front.</summary>
        /// <param name="was">What the look before said; a title just handed over is what the player is in.</param>
        /// <param name="held">
        /// The title is still there to go back to: it has a window, or is in Quick Resume. Without that, Scarlett or an app
        /// in front is only what Windows showed under a title on its way out: its window goes before its process does.
        /// </param>
        internal static bool StillIn(bool was, TitleFront front, bool held) => front switch
        {
            TitleFront.Title => true,
            TitleFront.OtherGame => false,
            TitleFront.OtherApp or TitleFront.Scarlett => was && !held,
            _ => was,
        };

        /// <summary>The title has ended: Scarlett comes up at Home.</summary>
        /// <param name="usedScarlett">Something was pressed in Scarlett since the title was last seen in front.</param>
        internal static bool GoHome(bool wasIn, TitleFront front, bool usedScarlett) =>
            wasIn && front != TitleFront.OtherGame && !(front == TitleFront.Scarlett && usedScarlett);
    }
}
