using Scarlett.Models;
using Scarlett.Services.Downloads;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Updates
{
    /// <summary>Where a game's update stands: waiting for someone to start it, cut off half-way, or being installed by its store right now.</summary>
    internal enum GameUpdatePhase { Waiting, Interrupted, Working }

    /// <summary>An update a store has for an installed game.</summary>
    /// <param name="Key">The game's key (<see cref="Game.Key"/>).</param>
    /// <param name="Installed">The version installed, as the store names it; null when it doesn't say.</param>
    /// <param name="Available">The version it would become; null when it isn't known yet (Steam learns it late).</param>
    /// <param name="Bytes">How much is still to download; 0 when unknown.</param>
    /// <param name="Needed">The game doesn't start without it. False where Scarlett can't tell (Xbox).</param>
    /// <param name="OnlyAtLaunch">The player told the store to leave it until they start the game (Steam's choice for each game), often to keep mods working.</param>
    internal sealed record GameUpdate(string Key, GameSource Source, string? Installed, string? Available, long Bytes, bool Needed,
        GameUpdatePhase Phase = GameUpdatePhase.Waiting, bool OnlyAtLaunch = false);

    /// <summary>
    /// An update as the settings keep it: one Epic was found to have (Epic is asked once a day, not at every start), or one
    /// the player skipped. Null versions: not known.
    /// </summary>
    public sealed class KeptUpdate
    {
        public string? Installed { get; set; }
        public string? Available { get; set; }
    }

    /// <summary>What Play does with a game that has an update: starts it, says that it is still updating, or asks to finish it.</summary>
    internal enum PlayAnswer { Start, StillUpdating, AskToFinish, AskToContinue }

    /// <summary>The updates' rules, free of WinUI and the stores so they can be tested on their own.</summary>
    internal static class GameUpdateRules
    {
        /// <summary>How long a check of the stores that have to be asked holds.</summary>
        public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);

        /// <summary>
        /// Skipped: the player let this version pass, and neither the installed one nor the one waiting has changed since. A
        /// version that wasn't known when it was skipped (or isn't now) counts as the same. One that was cut off half-way
        /// can't be skipped: the game doesn't run as it is.
        /// </summary>
        public static bool Skipped(GameUpdate update, KeptUpdate? skip) =>
            skip != null && update.Phase != GameUpdatePhase.Interrupted && skip.Installed == update.Installed
            && (skip.Available == null || update.Available == null || skip.Available == update.Available);

        /// <summary>A check on its own is due: the last one is a day old (or in the future: the clock was set back).</summary>
        public static bool CheckDue(long lastUnix, DateTimeOffset now) =>
            (now - DateTimeOffset.FromUnixTimeSeconds(lastUnix)).Duration() >= CheckEvery;

        /// <summary>The updates Update all starts: not the ones the store is busy with, nor those of a game that is open or suspended.</summary>
        public static List<GameUpdate> ForUpdateAll(IEnumerable<GameUpdate> updates, Func<string, bool> open) =>
            updates.Where(u => u.Phase != GameUpdatePhase.Working && !open(u.Key)).ToList();

        /// <summary>How long it has to be quiet (nobody playing, awake) before updates start by themselves.</summary>
        public static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(5);

        /// <summary>Whether updates may run by themselves now.</summary>
        public static bool MayUpdateByItself(bool playing, bool pluggedIn, bool metered, bool batterySaver) =>
            !playing && pluggedIn && !metered && !batterySaver;

        /// <summary>
        /// Whether a game is one of those updated by themselves: the player's own choice for it in Scarlett, else the setting,
        /// but then not a game whose store was told to leave it alone until it is started.
        /// </summary>
        public static bool UpdatesItself(bool? own, bool setting, bool onlyAtLaunch) => own ?? (setting && !onlyAtLaunch);

        /// <summary>
        /// What Play does. While the update is at the game's files, or was cut off among them, some are new and some old: the
        /// game can't start. One that is paused or held goes on only when the player says so, or when an automatic one finds
        /// it quiet again on the charger: Play asks rather than only refusing.
        /// </summary>
        /// <param name="job">The update in the downloads; null for none.</param>
        /// <param name="begun">It has begun with the game's files.</param>
        /// <param name="cutOff">The game doesn't start as it is: an earlier try was cut off, or its store refused.</param>
        public static PlayAnswer WhenPlayed(QueueEntry? job, bool begun, bool cutOff)
        {
            if (job is not { } update) return cutOff ? PlayAnswer.AskToFinish : PlayAnswer.Start;
            if (!begun && !cutOff) return PlayAnswer.Start;
            bool stands = update.State == DownloadState.Paused ? !update.InTurn
                : update.Held && update.State is DownloadState.Queued or DownloadState.WaitingForGame;
            return stands ? PlayAnswer.AskToContinue : PlayAnswer.StillUpdating;
        }

        /// <summary>
        /// The free space an update by itself asks for: the download and 5 GB beside it, or 10 GB when its size isn't known.
        /// </summary>
        public static long RoomNeeded(long bytes) => bytes > 0 ? bytes + (5L << 30) : 10L << 30;

        /// <summary>
        /// Epic's updates from what the last check found, for the games Scarlett installed. An entry whose game has moved to
        /// another version since (or is gone) is over. A game whose update was cut off has a mix of old and new files,
        /// whatever the check said.
        /// </summary>
        /// <param name="installed">Each installed game's ID and version (Legendary's installed.json).</param>
        /// <param name="halfDone">Legendary kept the game's unfinished download.</param>
        public static List<GameUpdate> Epic(IReadOnlyDictionary<string, string?> installed, IReadOnlyDictionary<string, KeptUpdate> found, Func<string, bool> halfDone)
        {
            var updates = new List<GameUpdate>();
            foreach (var (id, version) in installed)
            {
                var known = found.TryGetValue(id, out var kept) && kept.Installed == version ? kept : null;
                bool cut = halfDone(id);
                if (known == null && !cut) continue;
                updates.Add(new("epic:" + id, GameSource.Epic, version, known?.Available, 0, Needed: true,
                    cut ? GameUpdatePhase.Interrupted : GameUpdatePhase.Waiting));
            }
            return updates;
        }
    }
}
