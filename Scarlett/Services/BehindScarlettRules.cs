using System;
using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>What a game does while Scarlett's menu is open over it or Scarlett is in front of it (≡ Options → When Scarlett is open).</summary>
    internal enum BehindScarlettChoice
    {
        /// <summary>As Settings → In game → the pause setting says.</summary>
        Normal,
        /// <summary>Frozen where it is, with the pause setting off too.</summary>
        Freeze,
        /// <summary>Esc as the menu opens and again on Resume; it keeps running behind Scarlett.</summary>
        PressEsc,
        /// <summary>Left alone: no freeze, no Esc, and not suspended when another game starts.</summary>
        KeepRunning,
    }

    /// <summary>What opening the in-game menu does to the game (<see cref="BehindScarlettRules.OnMenu"/>).</summary>
    internal enum MenuPause { None, Freeze, Esc }

    /// <summary>
    /// The decisions behind ≡ Options → When Scarlett is open, in one place for all that ask: the in-game menu as it
    /// opens (MainWindow), a game left running behind Scarlett (HomeGameHold), and the automatic suspension when another
    /// game starts (QuickResumeSwitch). Sleep does not ask: a game awake through sleep would drain the battery.
    /// <see cref="BehindScarlett"/> reads the settings for them.
    /// </summary>
    internal static class BehindScarlettRules
    {
        /// <summary>
        /// Programs that show a game running somewhere else: frozen, they lose the connection. They keep running unless
        /// told otherwise. File names only, each taken from the app's own source or documentation: Moonlight
        /// (moonlight-qt's installer), chiaki-ng (its installer), PXPlay (its launcher integration guide).
        /// </summary>
        private static readonly HashSet<string> Streaming = new(StringComparer.OrdinalIgnoreCase)
        {
            "Moonlight.exe", "chiaki.exe", "PXPlay.exe",
        };

        /// <summary>One of the programs the title runs as is a streaming app's, by its exact file name.</summary>
        internal static bool IsStreaming(IEnumerable<string> programs)
        {
            foreach (var program in programs)
                if (Streaming.Contains(program[(program.LastIndexOfAny(new[] { '\\', '/' }) + 1)..])) return true;
            return false;
        }

        /// <summary>What a game nothing was chosen for does.</summary>
        internal static BehindScarlettChoice Default(bool streaming) =>
            streaming ? BehindScarlettChoice.KeepRunning : BehindScarlettChoice.Normal;

        /// <summary>The choice in effect: the one saved, or the default (also for a text this version doesn't know).</summary>
        internal static BehindScarlettChoice Read(string? saved, bool streaming) => saved switch
        {
            "normal" => BehindScarlettChoice.Normal,
            "freeze" => BehindScarlettChoice.Freeze,
            "esc" => BehindScarlettChoice.PressEsc,
            "run" => BehindScarlettChoice.KeepRunning,
            _ => Default(streaming),
        };

        /// <summary>
        /// What is saved for a choice made by hand. Every one is saved, the default too: whether a title is a streaming app
        /// can change (its program is first seen at launch, or Change program picks another), and a choice made stays as it was.
        /// </summary>
        internal static string Write(BehindScarlettChoice choice) => choice switch
        {
            BehindScarlettChoice.Freeze => "freeze",
            BehindScarlettChoice.PressEsc => "esc",
            BehindScarlettChoice.KeepRunning => "run",
            _ => "normal",
        };

        /// <summary>What the in-game menu does to the game as it opens.</summary>
        /// <param name="pauseOn">Settings → In game → the pause setting.</param>
        /// <param name="canFreeze">Quick Resume can freeze the game (QuickResume.Blocker). One it can't, with Freeze chosen, is treated as normal.</param>
        /// <param name="keepsEscBack">
        /// The game is played with Mouse controls on the Desktop map (a browser; GameControlsRules.KeepsEscBack): it has no
        /// pause, and Esc would leave full screen. Esc chosen for it is pressed all the same.
        /// </param>
        internal static MenuPause OnMenu(BehindScarlettChoice choice, bool pauseOn, bool canFreeze, bool keepsEscBack)
        {
            if (choice == BehindScarlettChoice.KeepRunning) return MenuPause.None;
            if (choice == BehindScarlettChoice.PressEsc) return MenuPause.Esc;
            if (canFreeze && (pauseOn || choice == BehindScarlettChoice.Freeze)) return MenuPause.Freeze;
            return pauseOn && !keepsEscBack ? MenuPause.Esc : MenuPause.None;
        }

        /// <summary>The game is held while Scarlett is in front of it (HomeHoldRules.MayHold's and StaysHeld's pause setting).</summary>
        internal static bool Holds(BehindScarlettChoice choice, bool pauseOn) =>
            choice == BehindScarlettChoice.Freeze || (choice == BehindScarlettChoice.Normal && pauseOn);

        /// <summary>The game goes into Quick Resume by itself when another starts, if Settings say so. Suspending it by hand always works.</summary>
        internal static bool SuspendsOnSwitch(BehindScarlettChoice choice) => choice != BehindScarlettChoice.KeepRunning;
    }
}
