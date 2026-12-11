using System;

namespace Scarlett.Services
{
    /// <summary>What a notification says, which sets how it looks and how long it stays.</summary>
    internal enum NoticeKind
    {
        /// <summary>Something happened or needs knowing ("Added Hades to Games", "Steam downloads can't be paused yet").</summary>
        Info,
        /// <summary>Work in progress, with a spinner ("Connecting to …"): stays until the work ends.</summary>
        Working,
        /// <summary>Something failed or was refused ("Couldn't …", "… failed"): drawn red, stays a little longer.</summary>
        Error,
    }

    /// <summary>
    /// How long a notification stays, free of Windows so it can be tested on its own. Callers pick a kind, never a time:
    /// short for information, a little longer for errors, longer again when the text runs past one line. Work in
    /// progress stays until its caller replaces it with the result or hides it; <see cref="WorkingLimit"/> is only a
    /// safety net for a caller that forgets.
    /// </summary>
    internal static class NoticeRules
    {
        public static readonly TimeSpan Info = TimeSpan.FromSeconds(3), Error = TimeSpan.FromSeconds(5),
            LongExtra = TimeSpan.FromSeconds(1.5), WorkingLimit = TimeSpan.FromMinutes(15);

        /// <summary>Past this many characters the text takes a second line on the card (roughly; the card wraps it).</summary>
        public const int OneLine = 48;

        /// <summary>How long a notification of this kind and text stays on screen.</summary>
        public static TimeSpan Duration(NoticeKind kind, string? text)
        {
            if (kind == NoticeKind.Working) return WorkingLimit;
            var stay = kind == NoticeKind.Error ? Error : Info;
            return (text?.Length ?? 0) > OneLine ? stay + LongExtra : stay;
        }
    }
}
