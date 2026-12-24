using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Brings an Ally's triggers back when Scarlett ends while they type stand-in keys (<see cref="AllyTriggerHold"/>),
    /// however it ends. Two things see to it. This executable once more with <see cref="AllyTriggerGuardRules.Flag"/>, no
    /// window and no WinUI, asleep on its input until that ends, as the boost guard (Power.BoostGuard): it writes the
    /// triggers back at once. And a note in LocalState, from the first hold of a run until its clean end, for when that
    /// process went too (the battery ran out, Windows ended the whole app): the next start writes them back. Without
    /// both, the triggers aren't held.
    /// </summary>
    internal static class AllyTriggerReturn
    {
        private const string FileName = "triggers-held";
        private static readonly object Gate = new();
        private static string? _folder;
        private static Process? _guard;
        private static StreamWriter? _tell;
        private static bool _failed, _noted;

        private static string NoteFile => Path.Combine(_folder ??= Windows.Storage.ApplicationData.Current.LocalFolder.Path, FileName);

        /// <summary>A run before this one held the triggers and didn't end cleanly.</summary>
        internal static bool LeftBehind
        {
            get
            {
                try { return File.Exists(NoteFile); }
                catch (Exception ex) { DebugLogger.Log("[Ally] triggers: no look at the note: " + ex.Message); return false; }
            }
        }

        /// <summary>Have both ready before the first hold, which shouldn't wait for a process to start. Any thread but the UI's.</summary>
        internal static void Prepare()
        {
            lock (Gate) _ = Start();
        }

        /// <summary>The triggers are about to be held. False when nobody could bring them back: then they must not be.</summary>
        internal static bool Promise()
        {
            lock (Gate)
            {
                // The second time for a guard that ended since: started again.
                for (int i = 0; i < 2; i++)
                {
                    if (!Start()) return false;
                    if (!Note()) return false;
                    if (Tell(AllyTriggerGuardRules.Held)) return true;
                }
                return false;
            }
        }

        /// <summary>The triggers are themselves again.</summary>
        internal static void Returned()
        {
            lock (Gate)
            {
                if (_guard != null) Tell(AllyTriggerGuardRules.Back);
                // The note stays for the run's next hold. One left by a run before has done its work.
                if (!_noted) Forget();
            }
        }

        /// <summary>Scarlett closes. back: the triggers are themselves, so nothing is left to do for anyone.</summary>
        internal static void Close(bool back)
        {
            lock (Gate)
            {
                if (back && _noted) Forget();
                Drop();
                _failed = true;
            }
        }

        private static bool Start()
        {
            if (_guard is { HasExited: false }) return true;
            Drop();
            if (_failed || Environment.ProcessPath is not { } exe) return false;
            try
            {
                var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false) };
                start.ArgumentList.Add(AllyTriggerGuardRules.Flag);
                start.ArgumentList.Add(Path.GetDirectoryName(NoteFile)!);
                _guard = Process.Start(start) ?? throw new InvalidOperationException("Windows didn't start it");
                _tell = _guard.StandardInput;
                _tell.AutoFlush = true;
                DebugLogger.Log($"[Ally] triggers: guard started ({_guard.Id})");
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Drop();
                DebugLogger.Log($"[Ally] triggers: guard not started: {ex.Message}. They aren't kept from games until Scarlett starts again");
                return false;
            }
        }

        private static bool Tell(string line)
        {
            try
            {
                _tell!.WriteLine(line);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Ally] triggers: guard not told: " + ex.Message);
                Drop();
                return false;
            }
        }

        private static bool Note()
        {
            if (_noted) return true;
            try
            {
                File.WriteAllText(NoteFile, "The triggers may be typing keys: Scarlett puts them back at its next start.");
                return _noted = true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Ally] triggers: no note could be left, so they aren't kept from games: " + ex.Message);
                return false;
            }
        }

        private static void Forget()
        {
            try { File.Delete(NoteFile); _noted = false; }
            catch (Exception ex) { DebugLogger.Log("[Ally] triggers: the note stays: " + ex.Message); }
        }

        private static void Drop()
        {
            try { _tell?.Dispose(); } catch { }
            try { _guard?.Dispose(); } catch { }
            _tell = null;
            _guard = null;
        }

        /// <summary>The guard's own process (Program.Main): waits for Scarlett's end, then puts the triggers back if they were held.</summary>
        internal static int Run(string[] args)
        {
            _folder = args[1];
            _failed = true; // it starts no guard of its own
            using (var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
                if (!AllyTriggerGuardRules.HeldAtTheEnd(input)) return 0;
            AllyController.TriggersFoundAway();
            // The chip may be coming up again just now (Scarlett ended around a sleep): asked for ten seconds.
            bool back = AllyController.ReturnTriggers(tries: 30);
            DebugLogger.Log($"[Ally] Scarlett is gone with the triggers held: {(back ? "put back" : "NOT put back, its next start tries again")}");
            DebugLogger.Flush();
            return back ? 0 : 1;
        }
    }
}
