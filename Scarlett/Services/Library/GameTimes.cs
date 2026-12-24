using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>What a time to beat covers: the story, the story with some extras, or everything there is.</summary>
    public enum GameTimeKind { Story, Extras, Everything }

    /// <summary>
    /// How long a game takes, in minutes, as players told IGDB (0: not known), and how many told it. Made by
    /// <see cref="Of"/>, which holds the rules for what is worth showing.
    /// </summary>
    public sealed record GameTimes
    {
        /// <summary>Fewer players than this and a time is one person's evening, not a game's length.</summary>
        public const int FewestPlayers = 3;

        public int Story { get; }
        public int Extras { get; }
        public int Everything { get; }
        public int Players { get; }

        private GameTimes(int story, int extras, int everything, int players) =>
            (Story, Extras, Everything, Players) = (story, extras, everything, players);

        /// <summary>
        /// The times, or null when they aren't to be shown: none known, too few players, or times that don't rise from
        /// the story to everything (some players answered another question, as with games that never end).
        /// </summary>
        public static GameTimes? Of(int story, int extras, int everything, int players)
        {
            if (players < FewestPlayers) return null;
            int last = 0;
            foreach (int minutes in new[] { story, extras, everything })
            {
                if (minutes < 0) return null;
                if (minutes == 0) continue;
                if (minutes < last) return null;
                last = minutes;
            }
            return last == 0 ? null : new GameTimes(story, extras, everything, players);
        }

        /// <summary>The known times, shortest first.</summary>
        public IReadOnlyList<(GameTimeKind Kind, int Minutes)> Known() =>
            new[] { (GameTimeKind.Story, Story), (GameTimeKind.Extras, Extras), (GameTimeKind.Everything, Everything) }
                .Where(time => time.Item2 > 0).ToList();

        /// <summary>
        /// The one time that stands for the game where there is room for one: with some extras, as most people play, else
        /// the story. Null when only everything is known, which would make the game look longer than it is.
        /// </summary>
        public int? Usual => Extras > 0 ? Extras : Story > 0 ? Story : null;

        /// <summary>
        /// How full each known time's bar is, 0 to 1, for a player with this much time in the game: the bars are one line
        /// cut at the times, so each fills from the time before it to its own. It compares hours, not progress.
        /// </summary>
        public IReadOnlyList<double> Filled(long secondsPlayed)
        {
            var filled = new List<double>();
            double from = 0, played = secondsPlayed / 60.0;
            foreach (var (_, minutes) in Known())
            {
                filled.Add(minutes > from ? Math.Clamp((played - from) / (minutes - from), 0, 1) : played >= minutes ? 1 : 0);
                from = minutes;
            }
            return filled;
        }

        /// <summary>Hours as people say them: whole from 10 ("115"), to the half below ("5½"), and never less than "½".</summary>
        public static string Hours(int minutes)
        {
            int halves = (int)Math.Round(minutes / 30.0, MidpointRounding.AwayFromZero);
            if (halves >= 20) return ((int)Math.Round(minutes / 60.0, MidpointRounding.AwayFromZero)).ToString(CultureInfo.CurrentCulture);
            halves = Math.Max(1, halves);
            return (halves >= 2 ? (halves / 2).ToString(CultureInfo.CurrentCulture) : "") + (halves % 2 == 1 ? "½" : "");
        }
    }

    /// <summary>
    /// Every game's times, from the one file Scarlett downloads (docs/time-to-beat.md): looked up on the device, by a
    /// store's ID, or by name and system for emulated games, which have no store ID. An ID or a name that two games in the
    /// file share finds nothing: a guess would show one game's times on the other's page. No WinUI, so the tests compile it.
    /// </summary>
    internal sealed class GameTimesFile
    {
        /// <summary>The shape this Scarlett reads. A file of another is left alone, so a later shape can't be misread.</summary>
        public const int Format = 1;

        // One table for both: "steam:620", and "@snes:supermarioworld" for a name on a system. Null: shared, so no answer.
        private readonly Dictionary<string, GameTimes?> _times;

        private GameTimesFile(Dictionary<string, GameTimes?> times, int count) => (_times, Count) = (times, count);

        /// <summary>How many games it has times for. None: the file is there to say that there are none any more.</summary>
        public int Count { get; }

        /// <summary>The file, or null when these bytes aren't one. A game in it that is damaged is left out.</summary>
        public static GameTimesFile? Parse(ReadOnlyMemory<byte> bytes)
        {
            try
            {
                using var doc = JsonDocument.Parse(bytes);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || Number(root, "format") != Format
                    || !root.TryGetProperty("games", out var games) || games.ValueKind != JsonValueKind.Array) return null;
                var times = new Dictionary<string, GameTimes?>(StringComparer.Ordinal);
                int count = 0;
                foreach (var game in games.EnumerateArray())
                {
                    if (game.ValueKind != JsonValueKind.Object) continue;
                    // One not worth showing still takes its IDs and names: another game that shares them stays unsure.
                    var its = TimesOf(game);
                    if (its != null) count++;
                    foreach (var store in Stores)
                        foreach (var id in Texts(game, store))
                            Add(times, StoreKey(store, id), its);
                    if (game.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && NameKey(name.GetString()) is { Length: > 0 } key)
                        foreach (var system in Texts(game, "systems"))
                            Add(times, SystemKey(system, key), its);
                }
                return new GameTimesFile(times, count);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }

        /// <summary>
        /// A game's times: by the player's own pick of its record when there is one, whatever that finds; else an emulated
        /// game's by its name on its own system; else by the IDs of the player's own copies, Steam's first, and only then by those
        /// the page matched by title, which can be a remake's or another edition's. Null when nothing matches.
        /// </summary>
        public GameTimes? Find(GameTimesQuery query)
        {
            if (query.Pick is { } pick)
                return pick.Source switch
                {
                    GameMetadata.NoSource => null,
                    // LaunchBox's IDs are its own: its name for the game, on the game's own system.
                    GameMetadata.LaunchBoxSource => ByName(query.System, WithoutPlatform(pick.Title)),
                    _ => ById(pick.Source, pick.Id),
                };
            if (query.System != null) return ByName(query.System, query.Name);
            return ById(GameMetadata.SteamSource, query.SteamId) ?? ById(GameMetadata.XboxSource, query.XboxId) ?? ById(GameMetadata.GogSource, query.GogId)
                ?? ById(GameMetadata.SteamSource, query.TitleSteamId) ?? ById(GameMetadata.XboxSource, query.TitleXboxId);
        }

        private GameTimes? ById(string store, string? id) =>
            string.IsNullOrWhiteSpace(id) ? null : _times.GetValueOrDefault(StoreKey(store, id));

        private GameTimes? ByName(string? system, string? name) =>
            system != null && NameKey(name) is { Length: > 0 } key ? _times.GetValueOrDefault(SystemKey(system, key)) : null;

        private static readonly string[] Stores = { GameMetadata.SteamSource, GameMetadata.XboxSource, GameMetadata.GogSource };

        private static void Add(Dictionary<string, GameTimes?> times, string key, GameTimes? its)
        {
            // The same game naming an ID twice isn't two games.
            if (!times.TryAdd(key, its) && !Equals(its, times[key])) times[key] = null;
        }

        private static string StoreKey(string store, string id) => store + ":" + id.Trim().ToUpperInvariant();
        private static string SystemKey(string system, string nameKey) => "@" + system + ":" + nameKey;
        private static string NameKey(string? name) => LaunchBoxMetadataIndex.NormalizeKey(name);

        /// <summary>A LaunchBox pick is kept as "Name (System)", as the search showed it.</summary>
        private static string WithoutPlatform(string title) => Regex.Replace(title, @"\s*\([^()]*\)\s*$", "");

        private static GameTimes? TimesOf(JsonElement game)
        {
            if (!game.TryGetProperty("times", out var t) || t.ValueKind != JsonValueKind.Array || t.GetArrayLength() != 3) return null;
            var minutes = new int[3];
            for (int i = 0; i < 3; i++)
                if (t[i].ValueKind != JsonValueKind.Number || !t[i].TryGetInt32(out minutes[i])) return null;
            return GameTimes.Of(minutes[0], minutes[1], minutes[2], Number(game, "players") ?? 0);
        }

        private static int? Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : null;

        private static IEnumerable<string> Texts(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) yield break;
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)) yield return text;
        }
    }

    /// <summary>
    /// What a game is looked up by. <paramref name="System"/> is an emulated game's (EmuPlatforms' ID), null for any other:
    /// a PC game is never matched by its name here, as the page has already matched it to a store's record by it
    /// (<paramref name="TitleSteamId"/>, <paramref name="TitleXboxId"/>). The other IDs are the player's own copies'.
    /// </summary>
    internal sealed record GameTimesQuery(string Name, MetadataMatch? Pick = null, string? System = null,
        string? SteamId = null, string? XboxId = null, string? GogId = null, string? TitleSteamId = null, string? TitleXboxId = null);
}
