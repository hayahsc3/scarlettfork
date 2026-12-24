using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// Reads and writes the small files that hold what the player made (settings, games added by hand, time played, picked
    /// art) so that a power cut or a kill in the middle of a save never costs them. A save goes to <c>&lt;file&gt;.tmp</c>,
    /// is flushed to the disk and then takes the file's place; the version before stays as <c>&lt;file&gt;.bak</c>. A read
    /// that finds the file damaged moves it to <c>&lt;file&gt;.damaged</c> and uses the .bak. Whatever deletes such a file
    /// to start over must delete its .bak too. No WinUI: linked into the tests.
    /// </summary>
    internal static class SafeFile
    {
        public const string BackupSuffix = ".bak", DamagedSuffix = ".damaged", UnreadSuffix = ".unread", TemporarySuffix = ".tmp";

        // Antivirus and backup programs hold a file for a moment; one second is longer than that takes.
        private const int Tries = 20, TryAgainMs = 50;

        // One file operation at a time. Taken before QueueGate, never the other way round.
        private static readonly object FileGate = new();

        // Files that are there but couldn't be read, with no backup to use instead: never written over in this run.
        private static readonly HashSet<string> Unread = new(StringComparer.OrdinalIgnoreCase);

        // Files that couldn't be read while their backup could: the older version is in use, so the first save moves the
        // file to <file>.unread instead of writing over it.
        private static readonly HashSet<string> Newer = new(StringComparer.OrdinalIgnoreCase);

        // Damaged files that couldn't be set aside: never made the backup, which is the good version.
        private static readonly HashSet<string> DamagedInPlace = new(StringComparer.OrdinalIgnoreCase);

        // Saves wait here and a pool thread writes them, so a caller on the UI thread never waits for the disk. Only the
        // newest text of a file is kept: holding a button on a row saves on every step.
        private static readonly object QueueGate = new();
        private static readonly Dictionary<string, string> Pending = new(StringComparer.OrdinalIgnoreCase);
        private static bool _draining;

        static SafeFile()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();
        }

        /// <summary>
        /// What the file holds, else what its backup holds, else null: there is no such file yet, or nothing of it can be
        /// used. <paramref name="parse"/> throws or gives null for text that isn't whole.
        /// </summary>
        public static T? Read<T>(string path, Func<string, T?> parse) where T : class
        {
            Flush();
            lock (FileGate)
            {
                Unread.Remove(path);
                Newer.Remove(path);
                DamagedInPlace.Remove(path);
                var state = Load(path, parse, out var value);
                if (state == State.Good) return value;
                if (state == State.Damaged && !SetAside(path)) DamagedInPlace.Add(path);

                var backup = Load(path + BackupSuffix, parse, out value);
                if (backup == State.Good)
                {
                    if (state == State.Locked) Newer.Add(path);
                    DebugLogger.Log($"[Files] {Path.GetFileName(path)} is {state.ToString().ToLowerInvariant()}: using the version saved before it");
                    return value;
                }
                if (state == State.Locked || backup == State.Locked)
                {
                    Unread.Add(path);
                    DebugLogger.Log($"[Files] {Path.GetFileName(path)} can't be opened: left as it is, nothing is saved to it until Scarlett starts again");
                }
                return null;
            }
        }

        /// <summary>
        /// Saves <paramref name="text"/> as the file, very soon and off this thread. Written by the time
        /// <see cref="Flush"/> returns and when the process ends normally.
        /// </summary>
        public static void Write(string path, string text)
        {
            lock (QueueGate)
            {
                Pending[path] = text;
                if (_draining) return;
                _draining = true;
            }
            ThreadPool.UnsafeQueueUserWorkItem(_ => Flush(), null);
        }

        /// <summary>
        /// Saves <paramref name="text"/> before returning, as the backup too: for a save that takes something out of the
        /// file that must not stay on the disk.
        /// </summary>
        public static void WriteWithBackup(string path, string text)
        {
            Flush();
            lock (FileGate)
            {
                WriteNow(path, text);
                WriteThrough(path + TemporarySuffix, File.ReadAllBytes(path));
                Retry(() => File.Move(path + TemporarySuffix, path + BackupSuffix, overwrite: true));
            }
        }

        /// <summary>Writes everything saved so far before returning.</summary>
        public static void Flush()
        {
            lock (FileGate)
            {
                while (true)
                {
                    string path, text;
                    lock (QueueGate)
                    {
                        if (Pending.Count == 0) { _draining = false; return; }
                        (path, text) = Pending.First();
                        Pending.Remove(path);
                    }
                    try { WriteNow(path, text); }
                    catch (Exception ex) { DebugLogger.Log($"[Files] {Path.GetFileName(path)} not saved: {ex.Message}"); }
                }
            }
        }

        private static void WriteNow(string path, string text)
        {
            if (Unread.Contains(path)) throw new IOException("it couldn't be read, so it isn't written over");
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            string temporary = path + TemporarySuffix;
            // Fails with the old file untouched (a full disk).
            Retry(() => WriteThrough(temporary, bytes));

            // The file holds a newer version than the one in use: out of the way first, and no save when that fails.
            if (Newer.Contains(path))
            {
                if (File.Exists(path)) Retry(() => File.Move(path, path + UnreadSuffix, overwrite: true));
                Newer.Remove(path);
            }
            // Try once more to set a damaged file aside; while it stays, it must not take the backup's place.
            if (DamagedInPlace.Contains(path) && SetAside(path)) DamagedInPlace.Remove(path);
            bool keepOld = !DamagedInPlace.Contains(path);
            try
            {
                Retry(() =>
                {
                    if (keepOld && File.Exists(path)) File.Replace(temporary, path, path + BackupSuffix, ignoreMetadataErrors: true);
                    else File.Move(temporary, path, overwrite: true);
                });
                DamagedInPlace.Remove(path);
                return;
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                DebugLogger.Log($"[Files] {Path.GetFileName(path)} couldn't be replaced: {ex.Message}");
            }
            // The backup alone may be what is held: the new file can still take the old one's place whole.
            try
            {
                File.Move(temporary, path, overwrite: true);
                DamagedInPlace.Remove(path);
                return;
            }
            catch (Exception ex) when (IsFileError(ex)) { }
            // Another program keeps the file open but lets it be written: write it in place, with a copy made first. No
            // copy, no save: a write in place that is cut short would leave nothing.
            if (keepOld && File.Exists(path)) WriteThrough(path + BackupSuffix, File.ReadAllBytes(path));
            DamagedInPlace.Add(path); // until it is whole
            WriteThrough(path, bytes);
            DamagedInPlace.Remove(path);
            DebugLogger.Log($"[Files] {Path.GetFileName(path)} written in place");
            try { File.Delete(temporary); } catch (Exception ex) when (IsFileError(ex)) { }
        }

        private static void WriteThrough(string path, byte[] bytes)
        {
            using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }

        private enum State { Good, Missing, Damaged, Locked }

        private static State Load<T>(string path, Func<string, T?> parse, out T? value) where T : class
        {
            value = null;
            string text = "";
            try
            {
                Retry(() =>
                {
                    using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    text = reader.ReadToEnd();
                });
            }
            catch (Exception ex) when (IsMissing(ex)) { return State.Missing; }
            catch (Exception ex) when (IsFileError(ex))
            {
                DebugLogger.Log($"[Files] can't open {Path.GetFileName(path)}: {ex.Message}");
                return State.Locked;
            }
            try { value = parse(text); }
            catch (Exception ex) { DebugLogger.Log($"[Files] {Path.GetFileName(path)} is damaged ({text.Length} characters): {ex.Message}"); }
            // Empty or full of zeros, as a power cut leaves a file, isn't JSON either.
            return value != null ? State.Good : State.Damaged;
        }

        /// <summary>True when the damaged file is out of the way.</summary>
        private static bool SetAside(string path)
        {
            try { Retry(() => File.Move(path, path + DamagedSuffix, overwrite: true)); return true; }
            catch (Exception ex) when (IsMissing(ex)) { return true; }
            catch (Exception ex) when (IsFileError(ex))
            {
                DebugLogger.Log($"[Files] can't set {Path.GetFileName(path)} aside: {ex.Message}");
                return false;
            }
        }

        private static void Retry(Action action)
        {
            for (int left = Tries; ; left--)
            {
                try { action(); return; }
                catch (Exception ex) when (left > 1 && IsHeld(ex)) { Thread.Sleep(TryAgainMs); }
            }
        }

        private static bool IsMissing(Exception ex) => ex is FileNotFoundException or DirectoryNotFoundException;
        private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

        /// <summary>
        /// Another program has the file: worth trying again, unlike a full disk. Access denied, a sharing or lock
        /// violation (32, 33), or File.Replace's own words for one of its files being held (1175 to 1177).
        /// </summary>
        internal static bool IsHeld(Exception ex) => ex is UnauthorizedAccessException
            || (ex is IOException && (uint)ex.HResult is 0x80070020 or 0x80070021 or (>= 0x80070497 and <= 0x80070499));
    }
}
