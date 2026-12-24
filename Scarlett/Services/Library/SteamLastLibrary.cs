using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The last list of owned games Steam gave for an account, kept in a file per account. Steam only gives the list to a
    /// signed-in session, and at start, offline or once the sign-in has expired there is none: the list kept is used then,
    /// so the games you own don't leave the Library until Steam can be asked again. No WinUI here.
    /// </summary>
    internal static class SteamLastLibrary
    {
        /// <param name="Games">App id and name.</param>
        /// <param name="ReadAt">When Steam gave the list, or null when it never has.</param>
        /// <param name="Stale">The list is the one kept, not one Steam gave just now.</param>
        internal sealed record Answer(IReadOnlyList<(string AppId, string Name)> Games, DateTimeOffset? ReadAt, bool Stale);

        /// <summary>
        /// The list to show: what Steam gave now (kept for the next time), or else the last one kept for this account. An
        /// empty answer doesn't replace a list: Steam also gives none when it doesn't show the account's games.
        /// </summary>
        public static Answer Settle(string folder, string userId, IReadOnlyList<(string AppId, string Name)>? given, DateTimeOffset now)
        {
            if (given is not { Count: > 0 }) return Load(folder, userId) ?? new(Array.Empty<(string, string)>(), null, true);
            Save(folder, userId, given, now);
            return new(given, now, false);
        }

        private static string FileFor(string folder, string userId) => Path.Combine(folder, $"steam-library-{userId}.json");

        private static Answer? Load(string folder, string userId)
        {
            var file = FileFor(folder, userId);
            if (!File.Exists(file)) return null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                var games = new List<(string, string)>();
                foreach (var game in doc.RootElement.GetProperty("games").EnumerateObject())
                    if (game.Value.GetString() is { Length: > 0 } name) games.Add((game.Name, name));
                return new(games, doc.RootElement.GetProperty("readAt").GetDateTimeOffset(), true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException
                or InvalidOperationException or FormatException)
            {
                DebugLogger.Log($"[Steam] the last library kept is unreadable: {ex.GetType().Name}");
                return null;
            }
        }

        // Written beside the file first and moved over it, so a failed write leaves the list kept before.
        private static void Save(string folder, string userId, IReadOnlyList<(string AppId, string Name)> games, DateTimeOffset now)
        {
            var file = FileFor(folder, userId);
            var part = file + ".part";
            try
            {
                Directory.CreateDirectory(folder);
                using (var stream = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    json.WriteString("readAt", now.ToString("O", CultureInfo.InvariantCulture));
                    json.WriteStartObject("games");
                    foreach (var (id, name) in games) json.WriteString(id, name);
                    json.WriteEndObject();
                    json.WriteEndObject();
                }
                File.Move(part, file, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DebugLogger.Log($"[Steam] the library couldn't be kept: {ex.GetType().Name}");
            }
        }
    }
}
