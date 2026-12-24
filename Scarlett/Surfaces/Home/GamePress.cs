using Scarlett.Models;
using Scarlett.Services.Library;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>A game as Home's main button and Quick Resume see it.</summary>
    internal enum GameRunState { Closed, Running, Suspended }

    /// <summary>
    /// What pressing A (or a tap) on a game or app does on Home and in the Library, and what the prompt calls it: Settings
    /// → Home → When you press A on a game. It is about closed games only: a running one is returned to and a suspended one
    /// resumed on Home, whatever the setting says, and the Library opens the page of both, where the main button does that.
    /// One that has to be updated first opens its page too: the main button there says so.
    /// </summary>
    internal static class GamePress
    {
        /// <summary>A starts the game; otherwise it opens its page.</summary>
        public static bool Starts(GameRunState state, ScarlettSettingsData settings, bool needsUpdate = false) =>
            state == GameRunState.Closed && settings.StartGamesWithA && !needsUpdate;

        /// <summary>The Library's titles: the copy A starts (the one played last), or null when A opens the title's page.</summary>
        public static Game? Starting(LibraryEntry entry, Func<Game, GameRunState> state, ScarlettSettingsData settings, Func<Game, bool>? needsUpdate = null)
        {
            if (!settings.StartGamesWithA || entry.Primary is not { } primary) return null;
            // Another copy running or suspended counts too: its page has it, rather than a second copy starting beside it.
            foreach (var copy in entry.Games)
                if (state(copy) != GameRunState.Closed) return null;
            return needsUpdate?.Invoke(primary) == true ? null : primary;
        }

        /// <summary>The string for what A does on Home's selected game. An app that is started says Open, as on its page.</summary>
        public static string Label(Game game, GameRunState state, ScarlettSettingsData settings, bool needsUpdate = false) => state switch
        {
            GameRunState.Running => "ReturnToGame",
            GameRunState.Suspended => "Resume",
            _ => Starts(state, settings, needsUpdate) && !game.IsApp ? "Play" : "Open",
        };

        /// <summary>The string for the first row of ≡ Options, which starts the game or resumes a suspended one.</summary>
        public static string OptionsLabel(Game game, GameRunState state) =>
            state == GameRunState.Suspended ? "Resume" : game.IsApp ? "Open" : "Play";
    }
}
