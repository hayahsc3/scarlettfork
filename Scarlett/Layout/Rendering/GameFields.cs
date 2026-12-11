using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// A game's fields as the player reads them, in Home's own words: the store as Home's source pill names it, the
    /// state line and "last played" line as Home's hero writes them, time played as the hero's pill shows it, and the
    /// Quick Resume badge. Each uses the same translated strings and helpers as Home (L10n, RelativeTime, PlayStats,
    /// HomeFeed); nothing here is worded anew.
    /// </summary>
    internal static class GameFields
    {
        /// <param name="pausedKey">The game Scarlett paused before going Home (HomeFeed.PausedKey), for the state line's "paused".</param>
        public static GameProjection Create(Func<string?> pausedKey) => new(
            store: L10n.SourceLabel,
            subtitle: g => HomeFeed.RunState(g) switch
            {
                GameRunState.Suspended => L10n.Get("SuspendedResumesRightWhereYouLeftOff"),
                GameRunState.Running => L10n.Get("RunningInTheBackground") + (pausedKey() == g.Key ? L10n.Get("Paused2") : ""),
                _ => LastPlayed(g),
            },
            lastPlayed: LastPlayed,
            playTime: PlayStats.Describe,
            badge: g => HomeFeed.RunState(g) switch
            {
                GameRunState.Running => L10n.Get("Running"),
                GameRunState.Suspended => L10n.Get("Suspended"),
                _ => null,
            });

        /// <summary>
        /// The Library's tiles (<c>library.tiles</c>) as games: a game's fields as <see cref="Create"/> gives them, and the
        /// extra tiles' titles as the grid names them.
        /// </summary>
        public static LibraryTileProjection ForLibrary(Func<string?> pausedKey) => new(Create(pausedKey), tag => tag switch
        {
            LibraryViewModel.RecentUnlocksTag => L10n.Get("RecentUnlocks"),
            LibraryViewModel.AddAppTag => L10n.Get("AddAnApp"),
            LibraryViewModel.AddEmulatedTag => L10n.Get("AddEmulatedGames"),
            _ => L10n.Get("AddAGame"),
        });

        private static string LastPlayed(Game g) =>
            g.LastPlayed > 0 ? L10n.Get("LastPlayed2") + RelativeTime.Ago(g.LastPlayed) : L10n.Get("NotPlayedYet");
    }
}
