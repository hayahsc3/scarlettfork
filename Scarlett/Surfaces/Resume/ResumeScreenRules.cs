namespace Scarlett.Surfaces
{
    /// <summary>What a press does while the Quick Resume screen is up (<see cref="ResumeTransition"/>).</summary>
    internal static class ResumeScreenRules
    {
        /// <summary>
        /// Longer than a resume waits for the game's window (30 s, QuickResume.ResumeAsync) and brings it up: past this
        /// something is stuck.
        /// </summary>
        internal const long StuckAfterMs = 40_000;

        /// <summary>
        /// The page under the screen can't be seen, so a press does nothing. True when it takes a screen that has been up
        /// too long away instead, so the player always gets Scarlett back.
        /// </summary>
        internal static bool PressCloses(long upForMs) => upForMs >= StuckAfterMs;

        /// <summary>
        /// A resume that is over takes away its own screen only: after a stuck one was closed by a press and another game
        /// picked, the first game's late end would otherwise take the second one's screen.
        /// </summary>
        /// <param name="shownFor">The game the screen is up for, or null when it isn't up.</param>
        internal static bool EndTakesScreen(string? shownFor, string ended) => shownFor == ended;
    }
}
