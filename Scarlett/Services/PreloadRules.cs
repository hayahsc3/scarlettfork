using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services
{
    /// <summary>What <see cref="PreloadRules.WaitsFor"/> judges, as it is now.</summary>
    /// <param name="Plugged">On the charger.</param>
    /// <param name="LeftAlone">Scarlett is in front and nobody pressed anything for <see cref="PreloadRules.Quiet"/>.</param>
    /// <param name="Busy">A game runs or starts, Scarlett downloads, or the device goes to sleep.</param>
    /// <param name="FreeMemory">Memory not in use (bytes).</param>
    /// <param name="RoomForFrozen">With games in Quick Resume: what is left to promise above the reserve kept for the next game (bytes); null without any.</param>
    internal readonly record struct PreloadFacts(bool Plugged, bool LeftAlone, bool Busy, long FreeMemory, long? RoomForFrozen);

    /// <summary>
    /// Preload game launchers: which ones, and when the next may start. Free of Windows calls so it can be tested;
    /// <see cref="PreloadLaunchers"/> asks.
    /// </summary>
    internal static class PreloadRules
    {
        /// <summary>After Scarlett starts: the rest of the start goes first.</summary>
        internal static readonly TimeSpan First = TimeSpan.FromSeconds(15);
        /// <summary>Between two launchers, so they don't load on top of each other.</summary>
        internal static readonly TimeSpan Apart = TimeSpan.FromSeconds(20);
        /// <summary>How long nobody has to have pressed anything.</summary>
        internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(3);

        private const long GB = 1L << 30;
        /// <summary>A launcher takes up to 1.3 GB (Steam on a Legion Go 2, 2026-12-23); less free than this and it stays off.</summary>
        internal const long LowestFree = 4 * GB;
        /// <summary>With frozen games: a launcher mustn't use up what would have one of them closed at the next launch.</summary>
        internal const long LowestRoom = 4 * GB;

        /// <summary>
        /// What the next launcher waits for (for the log), or null: it may start. On the charger only: what a launcher costs
        /// on battery while nothing is played isn't measured yet.
        /// </summary>
        internal static string? WaitsFor(PreloadFacts now) =>
            !now.Plugged ? "the charger"
            : now.Busy ? "a game, a download or sleep"
            : now.FreeMemory < LowestFree ? "free memory"
            : now.RoomForFrozen < LowestRoom ? "room beside the games in Quick Resume"
            : !now.LeftAlone ? "a quiet moment"
            : null;

        /// <summary>
        /// The launchers to start: every one installed, less those the player took out and those that opened a window last
        /// time and wait to be opened by hand once.
        /// </summary>
        internal static List<string> Chosen(IEnumerable<string> installed, ICollection<string> leftOut, ICollection<string> needsYou) =>
            installed.Where(id => !leftOut.Contains(id) && !needsYou.Contains(id)).ToList();
    }

    /// <summary>One command of Windows' start-up list, or of a kind of link.</summary>
    internal static class StartUpEntry
    {
        /// <summary>
        /// The arguments of <paramref name="command"/> when it starts a program in the same folder as <paramref name="exe"/>
        /// with the same name, else null. Empty when it starts it plainly.
        /// </summary>
        internal static string? Arguments(string command, string exe) =>
            Split(command) is { } parts && string.Equals(parts.Program.Replace('/', '\\'), exe.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)
                ? parts.Arguments : null;

        /// <summary>The program a command starts, or null when it can't be told.</summary>
        internal static string? Program(string command) => Split(command)?.Program;

        private static (string Program, string Arguments)? Split(string command)
        {
            command = command.Trim();
            string program, rest;
            if (command.StartsWith('"'))
            {
                int end = command.IndexOf('"', 1);
                if (end < 0) return null;
                (program, rest) = (command[1..end], command[(end + 1)..]);
            }
            else
            {
                // Without quotes a path with spaces can only be told by its ".exe".
                int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (end < 0) return null;
                (program, rest) = (command[..(end + 4)], command[(end + 4)..]);
            }
            if (rest.Length > 0 && !char.IsWhiteSpace(rest[0])) return null;
            return (program, rest.Trim());
        }
    }

    /// <summary>What to do about a launcher that was just started.</summary>
    internal enum PreloadLook
    {
        Nothing,
        /// <summary>It opened a window: put that behind Scarlett, and take the front back. Asked once.</summary>
        PutBehind,
        /// <summary>Its window stays, or Windows asks for permission: it wants the player, and isn't started ahead again until they opened it.</summary>
        NeedsYou,
        /// <summary>It came up quietly: nothing more to watch.</summary>
        Quiet,
    }

    /// <summary>
    /// A launcher after its quiet start, watched for a minute. One that shows a window for a moment (Steam updating itself)
    /// is quiet; one whose window stays (a sign-in, or it doesn't know a quiet start) wants the player.
    /// </summary>
    internal sealed class PreloadWatch
    {
        internal static readonly TimeSpan Lasts = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan Stays = TimeSpan.FromSeconds(10);

        private TimeSpan? _window;
        private bool _behind;

        /// <param name="at">Since it was started.</param>
        /// <param name="window">It has a window on screen.</param>
        /// <param name="permission">Windows asks for administrator permission.</param>
        internal PreloadLook Look(TimeSpan at, bool window, bool permission)
        {
            if (permission) return PreloadLook.NeedsYou;
            if (!window) _window = null;
            else if (_window is not TimeSpan since) _window = at;
            else if (at - since >= Stays) return PreloadLook.NeedsYou;
            if (window && !_behind)
            {
                _behind = true;
                return PreloadLook.PutBehind;
            }
            return !window && at >= Lasts ? PreloadLook.Quiet : PreloadLook.Nothing;
        }
    }
}
