using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// What is frozen for a sleep Windows started but isn't in Quick Resume yet, in a small file: Windows doesn't undo a
    /// freeze when Scarlett ends, and without the entry nothing would lead back to the game. Written right after freezing,
    /// gone once the games are listed and saved. A file found at start means that Scarlett ended in between
    /// (QuickResume.LetGoLeftFrozen). Free of Windows, so it can be tested.
    /// </summary>
    internal sealed class SuspendCatchNote
    {
        public const string FileName = "windows-sleep-suspended.json";

        /// <summary>A frozen process: when it started (UTC ticks) and the program it runs.</summary>
        internal sealed record Frozen(int Pid, long Start, string? Program);

        private readonly string _path;

        public SuspendCatchNote(string path) => _path = path;

        public void Write(IEnumerable<Frozen> frozen)
        {
            try
            {
                var list = new JsonArray();
                foreach (var p in frozen) list.Add(new JsonObject { ["pid"] = p.Pid, ["start"] = p.Start, ["program"] = p.Program });
                File.WriteAllText(_path, list.ToJsonString());
            }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] couldn't note what is suspended: {ex.Message}"); }
        }

        /// <summary>What was noted; null without a note, empty when it can't be read.</summary>
        public IReadOnlyList<Frozen>? Read()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                var frozen = new List<Frozen>();
                foreach (var p in JsonNode.Parse(File.ReadAllText(_path)) as JsonArray ?? new JsonArray())
                    if (p != null) frozen.Add(new Frozen((int)p["pid"]!, (long)p["start"]!, (string?)p["program"]));
                return frozen;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] the note of what is suspended is unreadable: {ex.Message}");
                return Array.Empty<Frozen>();
            }
        }

        public void Delete()
        {
            try { File.Delete(_path); }
            catch (Exception ex) { DebugLogger.Log($"[Sleep] couldn't remove the note of what is suspended: {ex.Message}"); }
        }

        /// <summary>
        /// The noted processes to let go: those still there, started then and running the same program, so never a later
        /// process that was given the same ID. Not those a suspended game holds: it was listed after all.
        /// </summary>
        /// <param name="startOf">When the process with this ID started (UTC ticks), or 0 when it is gone or can't be read.</param>
        /// <param name="programOf">The program it runs, or null when that can't be read.</param>
        public static List<Frozen> LeftFrozen(IEnumerable<Frozen> noted, IReadOnlySet<int> held, Func<int, long> startOf, Func<int, string?> programOf) =>
            noted.Where(p => p.Start != 0 && !string.IsNullOrEmpty(p.Program) && !held.Contains(p.Pid)
                && QuickResumeRules.SameProcess(startOf(p.Pid), p.Start)
                && string.Equals(programOf(p.Pid), p.Program, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
