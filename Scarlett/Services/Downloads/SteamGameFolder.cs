using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Whether a Steam game's folder may be deleted with everything in it. Its path is made from the "installdir" in Steam's
    /// record of the game, and a record without one gives steamapps\common itself, which holds every game of that library
    /// ("..", or a full path, gives any folder at all).
    /// </summary>
    internal static class SteamGameFolder
    {
        /// <summary>True only for a folder inside one of the libraries' steamapps\common, never for common itself or anything outside it.</summary>
        /// <param name="folder">The game's folder, as the library has it.</param>
        /// <param name="steamApps">Every Steam library's steamapps folder.</param>
        public static bool MayDelete(string? folder, IEnumerable<string> steamApps)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                // The full path as Windows will use it: "..", "." and dots or spaces at the end are worked out first.
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                foreach (var apps in steamApps)
                {
                    string common = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(apps, "common"))) + Path.DirectorySeparatorChar;
                    if (full.Length > common.Length && full.StartsWith(common, StringComparison.OrdinalIgnoreCase)
                        && full[common.Length..].Trim('.', ' ', Path.DirectorySeparatorChar).Length > 0) return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { } // not a path at all
            return false;
        }

        /// <summary>
        /// The folder a game's manifest names, when it may be deleted (<see cref="MayDelete"/>) and no other app of any library
        /// uses it: two apps can share one "installdir", or one's can lie inside the other's. Null when it may not, or when
        /// that can't be told because a manifest can't be read.
        /// </summary>
        /// <param name="manifest">The game's own appmanifest_*.acf.</param>
        /// <param name="steamApps">Every Steam library's steamapps folder.</param>
        /// <param name="why">For the log: what stands in the way.</param>
        public static string? Own(string manifest, IReadOnlyList<string> steamApps, out string why)
        {
            string reading = manifest;
            try
            {
                if (Folder(manifest) is not string folder || !MayDelete(folder, steamApps))
                {
                    why = $"{manifest} names no folder of the game's own";
                    return null;
                }
                foreach (var apps in steamApps)
                {
                    if (!Directory.Exists(apps)) continue;
                    foreach (var other in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                    {
                        // By app, not by path: a library can be listed twice, spelled differently.
                        if (string.Equals(Path.GetFileName(other), Path.GetFileName(manifest), StringComparison.OrdinalIgnoreCase)) continue;
                        reading = other;
                        if (Folder(other) is not string taken || Overlap(folder, taken))
                        {
                            why = $"{other} may use {folder} too";
                            return null;
                        }
                    }
                }
                why = "";
                return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                why = $"{reading} can't be read: {ex.Message}";
                return null;
            }
        }

        /// <summary>The full path of the folder a manifest names (common itself when it names none), or null when it isn't one.</summary>
        private static string? Folder(string manifest)
        {
            if (VdfNode.Parse(File.ReadAllText(manifest)).Child("AppState") is not { } app) return null;
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(manifest)!, "common", app.Get("installdir") ?? ""));
        }

        /// <summary>One folder is the other, or lies inside it.</summary>
        private static bool Overlap(string a, string b)
        {
            a = Path.TrimEndingDirectorySeparator(a) + Path.DirectorySeparatorChar;
            b = Path.TrimEndingDirectorySeparator(b) + Path.DirectorySeparatorChar;
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Deletes the folder with everything in it, read-only files too. A link in it goes, not what it points to.</summary>
        public static void Delete(string folder)
        {
            var root = new DirectoryInfo(folder);
            if (!root.Exists) return;
            Unlock(root);
            root.Delete(recursive: true);
        }

        private static void Unlock(DirectoryInfo folder)
        {
            Unlock((FileSystemInfo)folder);
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return;
            foreach (var entry in folder.EnumerateFileSystemInfos())
                if (entry is DirectoryInfo inner) Unlock(inner);
                else Unlock(entry);
        }

        private static void Unlock(FileSystemInfo entry)
        {
            if ((entry.Attributes & FileAttributes.ReadOnly) != 0) entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }
}
