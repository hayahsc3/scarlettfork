using System;
using System.Collections.Generic;
using System.IO;

namespace Scarlett.Services
{
    /// <summary>What a start found (<see cref="SafeStartRecord.Begin"/>): the program in front and what was decided.</summary>
    /// <param name="Program">The program in front (its path), null when the run before ended well or none could be read.</param>
    /// <param name="Pid">Its process, 0 for none.</param>
    /// <param name="Game">The key it is counted under (SafeStartRules.GameKey), "" for no game.</param>
    internal readonly record struct SafeStartFound(string? Program, int Pid, string Game, SafeStartDecision Decision)
    {
        /// <summary>The run before ended well (or for an update): nothing was counted.</summary>
        public static readonly SafeStartFound Nothing = new(null, 0, "", default);
    }

    /// <summary>
    /// SafeStart's two files in Scarlett's state folder: the marker each run leaves until its clean exit, and the list
    /// of unclean starts. No Windows calls, so whole runs of crashes and restarts are tested on it.
    /// </summary>
    internal sealed class SafeStartRecord
    {
        internal const string MarkerName = "run-marker", ListName = "unclean-starts.json";

        private readonly string _folder;

        public SafeStartRecord(string folder) => _folder = folder;

        /// <summary>What <see cref="Begin"/> found so far: still the program in front when the list then couldn't be written (nothing decided).</summary>
        public SafeStartFound Found { get; private set; } = SafeStartFound.Nothing;

        /// <summary>
        /// A run starts: its marker goes down first (so a run ended from here on is caught), then the run before is looked
        /// at. <paramref name="inFront"/> is only asked after an unclean exit. File errors are the caller's.
        /// </summary>
        public SafeStartFound Begin(int pid, string version, Func<DateTime> utcNow, Func<(string? Program, int Pid)> inFront,
            string ownProgram, string windowsFolder)
        {
            string marker = Path.Combine(_folder, MarkerName);
            bool unclean = File.Exists(marker);
            var left = unclean ? SafeStartRules.ReadMarker(ReadText(marker)) : null;
            File.WriteAllText(marker, SafeStartRules.WriteMarker(new RunMarker(pid, utcNow(), version)));
            if (!unclean) return SafeStartFound.Nothing;
            string list = Path.Combine(_folder, ListName);
            if (SafeStartRules.EndedForUpdate(left, version))
            {
                DebugLogger.Log($"[SafeStart] the last run ({left?.Version}) ended for an update to {version}; not counted");
                File.Delete(list);
                return SafeStartFound.Nothing;
            }

            var (program, front) = inFront();
            string game = SafeStartRules.GameKey(program, ownProgram, windowsFolder);
            Found = new SafeStartFound(program, front, game, default);
            var now = utcNow();
            var starts = SafeStartRules.Add(SafeStartRules.ReadList(ReadText(list)), new UncleanStart(now, game));
            File.WriteAllText(list, SafeStartRules.WriteList(starts));
            var decision = SafeStartRules.Decide(starts, now, game);
            Found = Found with { Decision = decision };
            // A safe start says what it holds once the device is known (SafeStart.LogHeld); anything less is said here.
            if (!decision.On)
                DebugLogger.Log($"[SafeStart] last run ended uncleanly (game in front: {(game.Length > 0 ? game : "none")}); "
                    + $"{SafeStartRules.Recent(starts, now)} in the last {SafeStartRules.Window.TotalMinutes:0} min");
            return Found;
        }

        /// <summary>A clean exit: the marker goes, and with it the list of unclean starts. File errors are the caller's.</summary>
        public void End()
        {
            File.Delete(Path.Combine(_folder, MarkerName));
            File.Delete(Path.Combine(_folder, ListName));
        }

        private static string? ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
