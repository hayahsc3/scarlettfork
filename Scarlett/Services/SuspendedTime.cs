using System;

namespace Scarlett.Services
{
    /// <summary>
    /// How long a game has been suspended, for "Suspended {0} ago": minutes, then hours and minutes, then whole days from two
    /// days on ("17 days", not "409 h 12").
    /// </summary>
    internal static class SuspendedTime
    {
        /// <summary>From here on in days. Two, so a language needs only its word for several days.</summary>
        internal static readonly TimeSpan InDays = TimeSpan.FromHours(48);

        /// <summary>The text's name and its values, for L10n.Format. Never less than a minute.</summary>
        internal static (string Key, object[] Values) Length(TimeSpan time) =>
            time >= InDays ? ("DurationDays", [(int)time.TotalDays])
            : time.TotalHours >= 1 ? ("DurationHoursMinutes", [(int)time.TotalHours, time.Minutes])
            : ("DurationMinutes", [Math.Max(1, time.Minutes)]);
    }
}
