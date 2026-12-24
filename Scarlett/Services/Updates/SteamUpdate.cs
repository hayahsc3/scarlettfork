using Scarlett.Models;
using System;
using System.Globalization;

namespace Scarlett.Services.Updates
{
    /// <summary>
    /// What a Steam game's manifest (appmanifest_*.acf) says of an update. Steam writes it only when it has noticed one, which
    /// can be days after it came out, so no update here means "Steam reports none", never "up to date".
    /// </summary>
    internal static class SteamUpdate
    {
        // The manifest's StateFlags.
        private const int Required = 2, Installed = 4, Running = 256, Paused = 512, Started = 1024;

        /// <summary>Validating, adding files, preallocating, downloading, staging, committing: Steam is at it.</summary>
        private const int AtWork = 0x20000 | 0x40000 | 0x80000 | 0x100000 | 0x200000 | 0x400000;

        /// <summary>The installed game has an update coming, waiting or running.</summary>
        public static bool Due(int flags) => (flags & Installed) != 0 && (flags & (Required | Running | Started | AtWork)) != 0;

        /// <summary>Installed, with nothing left to do.</summary>
        public static bool Finished(int flags) => (flags & Installed) != 0 && !Due(flags);

        /// <summary>Steam has begun with it and didn't stop (a paused one waits for someone to set it going again).</summary>
        public static bool Working(int flags) => Due(flags) && (flags & Paused) == 0 && (flags & (Running | Started | AtWork)) != 0;

        public static int Flags(string? value) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int flags) ? flags : 0;

        /// <summary>The game's update, or null for none.</summary>
        /// <param name="field">The manifest's fields by name.</param>
        /// <param name="steamRunning">Without Steam nothing is at work, whatever the manifest was left saying.</param>
        public static GameUpdate? Read(string appId, Func<string, string?> field, bool steamRunning)
        {
            int flags = Flags(field("StateFlags"));
            if (!Due(flags)) return null;
            string? build = Known(field("buildid")), target = Known(field("TargetBuildID"));
            long left = Math.Max(0, Bytes(field("BytesToDownload")) - Bytes(field("BytesDownloaded")));
            return new("steam:" + appId, GameSource.Steam, build, target == build ? null : target, left, Needed: true,
                steamRunning && Working(flags) ? GameUpdatePhase.Working : GameUpdatePhase.Waiting, OnlyAtLaunch(field));
        }

        /// <summary>
        /// Steam was told to update the game only when it is launched. 0 is Steam's normal way and 2 "at once", 1 is this; Valve
        /// documents none of them, so a value not known here counts as this too: better one update too few than broken mods.
        /// </summary>
        public static bool OnlyAtLaunch(Func<string, string?> field) => field("AutoUpdateBehavior") is not (null or "" or "0" or "2");

        /// <summary>
        /// What Steam will write for an update it is at (else 0, and when it doesn't say): its size, and how much of that was
        /// there already. Steam's log tells the size too, but only of an update that has just begun.
        /// </summary>
        public static (long Total, long Done) Size(Func<string, string?> field)
        {
            if (!Working(Flags(field("StateFlags")))) return (0, 0);
            long stage = Bytes(field("BytesToStage"));
            return stage > 0 ? (stage, Math.Min(stage, Bytes(field("BytesStaged"))))
                : (Bytes(field("BytesToDownload")), Math.Min(Bytes(field("BytesToDownload")), Bytes(field("BytesDownloaded"))));
        }

        /// <summary>A build ID; Steam writes 0 (or nothing) while it doesn't know it.</summary>
        private static string? Known(string? build) => string.IsNullOrEmpty(build) || build == "0" ? null : build;

        private static long Bytes(string? value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) ? bytes : 0;
    }

    /// <summary>
    /// Whether Steam has let an update lie: nothing in the game's manifest, in Steam's own figures or in what Steam reads and
    /// writes has moved for a while. Waiting on would keep the downloads behind it from ever starting.
    /// </summary>
    /// <param name="after">How long is too long.</param>
    internal sealed class SteamStall(TimeSpan after)
    {
        /// <summary>Given up after <see cref="GivenUp"/>; with a game open, taken to be held back for it after <see cref="HeldBack"/>.</summary>
        public static readonly TimeSpan GivenUp = TimeSpan.FromMinutes(5), HeldBack = TimeSpan.FromSeconds(45);
        /// <summary>A longer gap between two looks: the device slept.</summary>
        private static readonly TimeSpan Slept = TimeSpan.FromSeconds(30);
        /// <summary>Steam reads and writes a little all the time; from this much between two looks on it is at work.</summary>
        public const long AtWork = 1L << 20;

        private DateTime? _since;
        private DateTime _looked;
        private (string Manifest, ulong Downloaded) _seen;
        private long _traffic;

        /// <summary>Something else holds it back just now: that doesn't count.</summary>
        public void Rest() => _since = null;

        public bool Stuck(DateTime now, string manifest, ulong downloaded, long traffic)
        {
            bool moved = _since == null || (now - _looked).Duration() > Slept || _seen != (manifest, downloaded) || Math.Abs(traffic - _traffic) >= AtWork;
            (_looked, _seen, _traffic) = (now, (manifest, downloaded), traffic);
            if (moved) _since = now;
            return now - _since > after;
        }
    }
}
