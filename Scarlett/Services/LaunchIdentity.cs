using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>
    /// How Scarlett recognises a title's processes: by install folder, by package family for packaged (Store / Xbox)
    /// titles, and for titles added by hand by the exact programs they run as. Kept free of Windows calls so it can be
    /// tested; <see cref="GameIdentity"/> supplies the shortcut reader and the folders of this PC.
    /// </summary>
    public static class LaunchIdentity
    {
        /// <summary>
        /// The package family of a packaged title, or null. Xbox games keep it as their store id; apps added from
        /// "Store apps" are launched by AppUserModelID ("Family!App"), so it's the part before the '!'.
        /// </summary>
        public static string? PackageFamily(Game game)
        {
            if (game.Source == GameSource.Xbox) return string.IsNullOrEmpty(game.SourceId) ? null : game.SourceId;
            if (game.LaunchKind != LaunchKind.Aumid) return null;
            int bang = game.LaunchTarget.IndexOf('!');
            return bang > 0 ? game.LaunchTarget[..bang] : null;
        }

        /// <summary>True when the launch target is a Windows shortcut, whose own folder says nothing about the program.</summary>
        public static bool IsShortcut(string target) => target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The Steam app a steam://rungameid/ link starts, or null. Shortcuts to non-Steam games use 64-bit ids that no
        /// Steam folder belongs to, so only real app ids (below 2^32) count.
        /// </summary>
        public static string? SteamAppId(Game game)
        {
            const string prefix = "steam://rungameid/";
            if (game.LaunchKind != LaunchKind.Uri || !game.LaunchTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            var id = new string(game.LaunchTarget[prefix.Length..].TakeWhile(char.IsDigit).ToArray());
            return ulong.TryParse(id, out var n) && n > 0 && n <= uint.MaxValue ? n.ToString() : null;
        }

        /// <summary>
        /// The folder the title's processes run from, with a trailing backslash, or null when it isn't known or is too broad
        /// (a drive root, or a folder many programs share such as the desktop). <paramref name="resolveShortcut"/> turns a
        /// .lnk into the program it points at; <paramref name="steamFolder"/> gives the install folder of a Steam app, for
        /// Steam shortcuts added by hand; <paramref name="shared"/> says whether a folder is one many programs share.
        /// </summary>
        public static string? InstallDir(Game game, Func<string, string?>? resolveShortcut = null,
            Func<string, string?>? steamFolder = null, Func<string, bool>? shared = null)
        {
            string? dir = game.InstallDir;
            if (dir == null && game.LaunchKind == LaunchKind.Exe)
            {
                var target = game.LaunchTarget;
                if (IsShortcut(target)) target = resolveShortcut?.Invoke(target) ?? "";
                dir = target.Length > 0 ? Path.GetDirectoryName(target) : null;
            }
            if (dir == null && game.Source == GameSource.Manual && SteamAppId(game) is string app) dir = steamFolder?.Invoke(app);
            if (string.IsNullOrEmpty(dir) || dir.TrimEnd('\\').Length <= 3) return null;
            dir = dir.TrimEnd('\\') + "\\";
            return shared?.Invoke(dir) == true ? null : dir;
        }

        /// <summary>
        /// The exact programs a title runs as: the program it starts (a shortcut followed to its target) and the one
        /// Scarlett saw it run as (<see cref="Game.RunsAs"/>). A store game's launch target counts too, unless it is a
        /// store's tool (<see cref="StartedByStoreTool"/>), and a game a launcher installed outside its store's folder is
        /// known by what it really runs as once Scarlett has seen it.
        /// </summary>
        public static IReadOnlyList<string> Programs(Game game, Func<string, string?>? resolveShortcut = null)
        {
            var programs = new List<string>(2);
            if (game.LaunchKind == LaunchKind.Exe)
            {
                var target = game.LaunchTarget;
                if (IsShortcut(target)) target = resolveShortcut?.Invoke(target) ?? "";
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !StartedByStoreTool(game, target)) programs.Add(target);
            }
            if (!string.IsNullOrEmpty(game.RunsAs) && !programs.Contains(game.RunsAs, StringComparer.OrdinalIgnoreCase))
                programs.Add(game.RunsAs);
            return programs;
        }

        /// <summary>
        /// Whether the program that starts a store game is a tool all of that store's games share, not the game: it is
        /// outside the game's own folder. Epic games installed through Scarlett are started by Legendary, which also
        /// downloads and updates them. Taken for the game, any Epic download made every one of those games look running,
        /// and download mode froze the download itself.
        /// </summary>
        private static bool StartedByStoreTool(Game game, string target) =>
            game.Source is GameSource.Steam or GameSource.Xbox or GameSource.Epic or GameSource.Gog
            && !string.IsNullOrEmpty(game.InstallDir)
            && !target.StartsWith(game.InstallDir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Whether a process (its program path and package family) belongs to the title: its package family, its
        /// exact programs, the program it was seen to run as (<see cref="Game.RunsAs"/>), or anything in its install
        /// folder. Belonging is what a launch follows, what Quick Resume freezes and what closing takes; whether the
        /// title is <em>still running</em> is the narrower question <see cref="IsRunning"/> answers.
        /// </summary>
        /// <param name="exactManual">
        /// For a title added by hand, count only its exact programs, not everything in its folder: the folder is wherever
        /// the player pointed, which can hold other programs. Used where a wrong match does harm (force closing, deciding
        /// which game is in front).
        /// </param>
        public static bool Matches(Game game, string? directory, IReadOnlyList<string> programs, string? path, string? family, bool exactManual = false)
        {
            if (family != null && PackageFamily(game) is string own && own.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
            if (path == null) return false;
            if (Contains(programs, path)) return true;
            if (exactManual && game.Source == GameSource.Manual) return false;
            // A title Scarlett has seen run is known by that program too, wherever it runs from: a game a launcher
            // installed outside its store's folder. The game's current RunsAs is compared, not just the caller's list:
            // a launch freezes its programs before the game is seen and learns what it runs as while it watches — a
            // game that restarts its own process (the Witcher 3's does) is then known by it.
            if (!string.IsNullOrEmpty(game.RunsAs) && path.Equals(game.RunsAs, StringComparison.OrdinalIgnoreCase)) return true;
            return directory != null && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Whether a process is the title itself running — the narrower question <see cref="Matches"/> is not, since it
        /// also takes in the launchers and helpers that belong to the title. Once Scarlett has seen the title run as a
        /// program (<see cref="Game.RunsAs"/>), that program is the title running and folder-mates are not: a launcher
        /// the client left in the folder (Silver Palace's is installed there) must not keep the title running after the
        /// game closed. Otherwise the title is known by its programs and folder, as ever. Asked for Home's running list,
        /// the hand-over's return to Home, and play time.
        /// </summary>
        public static bool IsRunning(Game game, string? directory, IReadOnlyList<string> programs, string? path, string? family, bool exactManual = false)
        {
            if (family != null && PackageFamily(game) is string own && own.Equals(family, StringComparison.OrdinalIgnoreCase)) return true;
            if (path == null) return false;
            if (!string.IsNullOrEmpty(game.RunsAs))
                return path.Equals(game.RunsAs, StringComparison.OrdinalIgnoreCase);
            if (exactManual && game.Source == GameSource.Manual)
                return Contains(programs, path);
            return Contains(programs, path) || (directory != null && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase));
        }

        private static bool Contains(IReadOnlyList<string> programs, string path)
        {
            for (int i = 0; i < programs.Count; i++)
                if (path.Equals(programs[i], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// True when the program a launch started went on to start a process the folder match doesn't know — an
        /// external launcher (The Witcher 3's and Cyberpunk 2077's REDlauncher, installed under %LOCALAPPDATA%) or an
        /// installer. Such a process is kept like the title's folder launcher, but is never taken for the game itself.
        /// A title added by hand has none: there, the processes it starts are how the game is found.
        /// </summary>
        /// <param name="followChildren">Whether the title's started processes are taken for the game (a title added by hand).</param>
        /// <param name="tracked">Whether the launch is following the process (the folder match knows it, or it was started by what it follows).</param>
        /// <param name="matchesGame">Whether the folder match (or an exact program) knows the process as the title itself.</param>
        public static bool IsSidekick(bool followChildren, bool tracked, bool matchesGame) =>
            !followChildren && tracked && !matchesGame;

        /// <summary>
        /// True for a folder many unrelated programs run from: one of <paramref name="sharedFolders"/> itself (the
        /// desktop, Downloads, Program Files...), or anything inside <paramref name="windowsFolder"/>. A game in a folder
        /// of its own inside one of the shared folders is fine.
        /// </summary>
        public static bool IsSharedFolder(string dir, IEnumerable<string> sharedFolders, string? windowsFolder)
        {
            var folder = dir.TrimEnd('\\');
            if (!string.IsNullOrEmpty(windowsFolder))
            {
                var windows = windowsFolder.TrimEnd('\\');
                if (folder.Equals(windows, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return true;
            }
            foreach (var shared in sharedFolders)
                if (shared.Length > 0 && folder.Equals(shared.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// The install folder of a store client, from the folder one of its programs runs from: the client's own helpers
        /// run from there or below — a CEF subprocess deep in its binaries, a shader-cache replay in its root. The walk
        /// up stops below a folder many programs share (Program Files, the user's profile), so the folder is the client's
        /// own tree and not the whole of Program Files. Null when the program's folder is unknown or is itself one many
        /// programs share: there is no tree of its own to tell.
        /// </summary>
        public static string? ClientInstallFolder(string? programDir, Func<string, bool> shared)
        {
            if (string.IsNullOrEmpty(programDir)) return null;
            var dir = programDir.TrimEnd('\\');
            if (dir.Length == 0 || shared(dir)) return null;
            string root = dir;
            while (true)
            {
                var parent = Path.GetDirectoryName(root);
                if (string.IsNullOrEmpty(parent)) break;
                parent = parent.TrimEnd('\\');
                if (parent.Length <= 2 /* a drive root */ || shared(parent)) break;
                root = parent;
                if (root.Length <= 2) break;
            }
            return root.EndsWith("\\", StringComparison.Ordinal) ? root : root + "\\";
        }

        /// <summary>
        /// Whether a process is one of a store client's own helpers — a CEF subprocess deep in the client's binaries, a
        /// shader-cache replay in its root — to be left out of the launch's family: it must be a direct child of a
        /// client, run from the client's own install tree (<see cref="ClientInstallFolder"/>), and not belong to the
        /// title. A game — a Steam title in steamapps\common, one under a publisher's client folder — or an external
        /// launcher the client started, belongs by folder or by what it runs as, and is followed wherever it runs.
        /// </summary>
        public static bool IsClientHelper(string? path, uint parentPid, ISet<uint> clientPids, List<string>? clientFolders, bool belongsToTitle)
        {
            if (belongsToTitle || clientFolders == null || parentPid == 0 || !clientPids.Contains(parentPid)) return false;
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var folder in clientFolders)
                if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
