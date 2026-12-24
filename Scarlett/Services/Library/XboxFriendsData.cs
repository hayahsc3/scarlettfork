using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    internal sealed record XboxFriend(string Xuid, string Gamertag, string? Picture, bool Online, string? Playing,
        string? LastGame, DateTimeOffset? LastSeen);

    /// <summary>
    /// Xbox Live's friends list (peoplehub.xboxlive.com) read into friends. A field that is missing or of another type
    /// leaves that field out, not the friend; only an entry without an id is nobody. No WinRT here, so the tests can run it.
    /// </summary>
    internal static class XboxFriendsData
    {
        /// <summary>
        /// The friends, and how many people the answer had: it can list some the player doesn't follow. Null when the answer
        /// has no list at all, which is a failure and not "no friends".
        /// </summary>
        public static (List<XboxFriend> Friends, int People)? Parse(string json, DateTimeOffset now)
        {
            using var doc = XboxSignInAnswers.TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root
                || !root.TryGetProperty("people", out var people) || people.ValueKind != JsonValueKind.Array) return null;
            var friends = new List<XboxFriend>();
            foreach (var p in people.EnumerateArray())
            {
                if (p.ValueKind != JsonValueKind.Object || Id(p) is not string xuid) continue;
                if (Is(p, "isFollowedByCaller", JsonValueKind.False) && !Is(p, "isFriend", JsonValueKind.True)) continue;
                friends.Add(Read(p, xuid, now));
            }
            return (friends, people.GetArrayLength());
        }

        private static XboxFriend Read(JsonElement p, string xuid, DateTimeOffset now)
        {
            string name = Str(p, "modernGamertag") ?? Str(p, "gamertag") ?? Str(p, "displayName") ?? "Xbox player";
            bool online = Str(p, "presenceState") == "Online";
            string? playing = null, lastGame = null;
            DateTimeOffset? lastSeen = null;
            if (p.TryGetProperty("presenceDetails", out var details) && details.ValueKind == JsonValueKind.Array)
                foreach (var d in details.EnumerateArray())
                {
                    string? title = Str(d, "TitleName");
                    if (title == null || IsShell(title)) continue;
                    if (online && Is(d, "IsGame", JsonValueKind.True) && Str(d, "State") == "Active") playing ??= title;
                    lastGame ??= title;
                }
            // "Last seen 3h ago: Forza Horizon 6" when they're offline.
            if (Str(p, "presenceText") is string text && text.StartsWith("Last seen", StringComparison.OrdinalIgnoreCase))
            {
                int colon = text.IndexOf(':');
                if (colon > 0 && text[(colon + 1)..].Trim() is { Length: > 0 } t && !IsShell(t)) lastGame ??= t;
                lastSeen = ParseAgo(colon > 0 ? text[..colon] : text, now);
            }
            if (DateTimeOffset.TryParse(Str(p, "lastSeenDateTimeUtc"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var seen)) lastSeen = seen;
            return new XboxFriend(xuid, name, Str(p, "displayPicRaw"), online, playing, lastGame ?? playing, lastSeen);
        }

        /// <summary>The dashboard and Xbox app, not games.</summary>
        private static bool IsShell(string title) =>
            title is "Home" or "Online" or "Away" or "Xbox App" or "Xbox" or "Xbox 360 Dashboard" || title.StartsWith("Last seen", StringComparison.OrdinalIgnoreCase);

        private static DateTimeOffset? ParseAgo(string text, DateTimeOffset now)
        {
            // "Last seen 5m ago", "Last seen 3h ago", "Last seen 2d ago"
            var m = Regex.Match(text, @"(\d{1,5})\s*([mhd])");
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return now - (m.Groups[2].Value switch { "m" => TimeSpan.FromMinutes(n), "h" => TimeSpan.FromHours(n), _ => TimeSpan.FromDays(n) });
        }

        private static bool Is(JsonElement e, string name, JsonValueKind kind) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == kind;

        private static string? Id(JsonElement p) =>
            Str(p, "xuid") ?? (Is(p, "xuid", JsonValueKind.Number) ? p.GetProperty("xuid").GetRawText() : null);

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }
}
