using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>A screenshot: a small picture for the media strip and the full one for the viewer.</summary>
    public sealed record MetadataMedia(string Thumb, string Url);

    /// <summary>A trailer: its name, a still for the media strip ("" when none) and a stream the player can play.</summary>
    public sealed record MetadataVideo(string Name, string Thumb, string Url);

    /// <summary>
    /// The player's pick of the store record that describes a game. Source is "steam", "xbox" or "gog", or "none" for
    /// "no match, leave it bare".
    /// </summary>
    public sealed record MetadataMatch(string Source, string Id, string Title);

    /// <summary>One game in a GOG catalog search.</summary>
    public sealed record GogSearchResult(string Id, string Title, string? ImageUrl);

    /// <summary>A game's description and media from one source's record; also what the disk cache keeps per page.</summary>
    public sealed class GameDetails
    {
        /// <summary>"steam", "xbox", "gog" or "launchbox" for a fetched record; "page" for a page's cached details.</summary>
        public string Source { get; set; } = "";
        public string Id { get; set; } = "";
        public string? Title { get; set; }
        public string? Description { get; set; }
        public List<MetadataMedia> Screenshots { get; set; } = new();
        public List<MetadataVideo> Videos { get; set; } = new();
        /// <summary>Developer, year and genres; null when the record has none (or was cached before they were kept).</summary>
        public GameFacts? Facts { get; set; }
        public DateTime Fetched { get; set; }

        [JsonIgnore]
        public bool HasContent => !string.IsNullOrWhiteSpace(Description) || Screenshots.Count > 0;
    }

    /// <summary>
    /// Game details for games Steam's record doesn't cover (Epic, GOG, Xbox, added by hand): parsers for the stores'
    /// public product records, HTML to plain text, and the files that keep the player's picks and the last details
    /// seen. No WinUI here, so the tests compile it.
    /// </summary>
    public static class GameMetadata
    {
        public const string SteamSource = "steam", XboxSource = "xbox", GogSource = "gog", LaunchBoxSource = "launchbox", NoSource = "none";

        // ── Steam ───────────────────────────────────────────────────────

        /// <summary>Steam's appdetails record (store.steampowered.com/api/appdetails?appids=…); null when it has none.</summary>
        public static GameDetails? ParseSteam(string appId, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty(appId, out var root)
                    || root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True
                    || !root.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.Object) return null;
                var details = new GameDetails
                {
                    Source = SteamSource, Id = appId, Title = Str(d, "name"), Fetched = DateTime.UtcNow,
                    Description = HtmlToText(Str(d, "about_the_game")) ?? NonEmpty(WebUtility.HtmlDecode(Str(d, "short_description"))),
                    Facts = SteamFacts(d),
                };
                foreach (var shot in Items(d, "screenshots"))
                    if (NonEmpty(Str(shot, "path_full")) is string full)
                        details.Screenshots.Add(new MetadataMedia(full.Replace(".1920x1080", ".600x338"), full));
                foreach (var movie in Items(d, "movies"))
                {
                    var url = NonEmpty(Str(movie, "hls_h264")) ?? NonEmpty(Str(movie, "dash_h264"))
                              ?? (movie.TryGetProperty("mp4", out var mp4) ? NonEmpty(Str(mp4, "max")) : null);
                    if (url != null) details.Videos.Add(new MetadataVideo(Str(movie, "name") ?? "Trailer", Str(movie, "thumbnail") ?? "", url));
                }
                return details;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        }

        // Genres of Steam's that say how a game is sold, not what it is: Free To Play, Early Access.
        private static readonly string[] SteamSaleGenres = { "37", "70" };

        private static GameFacts? SteamFacts(JsonElement d)
        {
            // The first developer: a list goes on with who ported it ("Feral Interactive (Mac)").
            string? developer = d.TryGetProperty("developers", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).FirstOrDefault() : null;
            int? year = d.TryGetProperty("release_date", out var date) && !(date.ValueKind == JsonValueKind.Object
                && date.TryGetProperty("coming_soon", out var soon) && soon.ValueKind == JsonValueKind.True) ? GameFacts.YearIn(Str(date, "date")) : null;
            return GameFacts.Of(WebUtility.HtmlDecode(developer), year,
                Items(d, "genres").Where(g => !SteamSaleGenres.Contains(IdText(g, "id"))).Select(g => Str(g, "description")));
        }

        // ── Xbox / Microsoft Store ──────────────────────────────────────

        /// <summary>The Microsoft Store product record (displaycatalog.mp.microsoft.com/v7.0/products?bigIds=…).</summary>
        public static GameDetails? ParseXbox(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var products = Items(doc.RootElement, "Products").ToList();
                if (products.Count == 0 || NonEmpty(Str(products[0], "ProductId")) is not string id) return null;
                var localized = Items(products[0], "LocalizedProperties").ToList();
                if (localized.Count == 0) return null;
                var lp = localized[0];
                var details = new GameDetails
                {
                    Source = XboxSource, Id = id, Title = Str(lp, "ProductTitle"), Fetched = DateTime.UtcNow,
                    Description = NonEmpty(Str(lp, "ProductDescription")?.Trim()) ?? NonEmpty(Str(lp, "ShortDescription")?.Trim()),
                    Facts = XboxFacts(products[0], lp),
                };
                foreach (var image in Items(lp, "Images"))
                    if (Str(image, "ImagePurpose") == "Screenshot" && Str(image, "Uri") is string uri && uri.StartsWith("//", StringComparison.Ordinal))
                        details.Screenshots.Add(new MetadataMedia("https:" + uri + "?w=600", "https:" + uri + "?w=1920"));
                foreach (var video in Items(lp, "CMSVideos"))
                {
                    var url = NonEmpty(Str(video, "HLS")) ?? NonEmpty(Str(video, "DASH"));
                    if (url == null) continue;
                    var still = video.TryGetProperty("PreviewImage", out var preview) ? Str(preview, "Uri") : null;
                    details.Videos.Add(new MetadataVideo(NonEmpty(Str(video, "Caption")) ?? "Trailer",
                        still != null && still.StartsWith("//", StringComparison.Ordinal) ? "https:" + still + "?w=600" : "", url));
                }
                return details;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        }

        /// <summary>The category is always in English: GameMetadataService leaves it out in other languages.</summary>
        private static GameFacts? XboxFacts(JsonElement product, JsonElement localized)
        {
            var properties = product.TryGetProperty("Properties", out var p) ? p : default;
            var categories = properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty("Categories", out var all) && all.ValueKind == JsonValueKind.Array
                ? all.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).ToList() : new List<string?>();
            if (categories.Count == 0) categories.Add(Str(properties, "Category"));
            return GameFacts.Of(Str(localized, "DeveloperName"),
                GameFacts.YearIn(Items(product, "MarketProperties").Select(m => Str(m, "OriginalReleaseDate")).FirstOrDefault()), categories);
        }

        // ── GOG ─────────────────────────────────────────────────────────

        /// <summary>GOG's product record (api.gog.com/products/{id}?expand=description,screenshots,videos).</summary>
        public static GameDetails? ParseGog(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || IdText(root, "id") is not string id) return null;
                string? description = null;
                if (root.TryGetProperty("description", out var d))
                    description = HtmlToText(Str(d, "full")) ?? HtmlToText(Str(d, "lead"));
                var details = new GameDetails { Source = GogSource, Id = id, Title = Str(root, "title"), Description = description, Fetched = DateTime.UtcNow,
                    Facts = GameFacts.Of(null, GameFacts.YearIn(Str(root, "release_date"))) };
                foreach (var shot in Items(root, "screenshots"))
                    if (NonEmpty(Str(shot, "formatter_template_url")) is string template)
                        details.Screenshots.Add(new MetadataMedia(GogImage(template, "ggvgm_2x"), GogImage(template, "ggvgl_2x")));
                // GOG's videos are YouTube or Wistia embed pages, not streams: the app's player can't play them, so none are kept.
                return details;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        }

        /// <summary>
        /// Developer, year and genres from GOG's newer record (api.gog.com/v2/games/{id}?locale=…): the one the description
        /// comes from has only the date. The genres are in the locale's language, see <see cref="GogLocale"/>. Null when it
        /// has none, or isn't one.
        /// </summary>
        public static GameFacts? ParseGogFacts(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("_embedded", out var e)) return null;
                var date = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("product", out var product)
                    ? Str(product, "globalReleaseDate") ?? Str(product, "gogReleaseDate") : null;
                return GameFacts.Of(Items(e, "developers").Select(d => Str(d, "name")).FirstOrDefault(), GameFacts.YearIn(date),
                    Items(e, "tags").Select(t => Str(t, "name")));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        }

        /// <summary>
        /// GOG's locale for a display language, or null when GOG doesn't have its genres in that language. GOG answers in
        /// English, and says nothing, for a language it lacks and for a locale in other letters ("es-es").
        /// </summary>
        public static string? GogLocale(string language) => language.ToLowerInvariant().Split('-') switch
        {
            ["en", ..] => "en-US",
            ["es", ..] => "es-ES",
            ["zh"] or ["zh", "cn" or "sg" or "hans", ..] => "zh-Hans",
            _ => null,
        };

        /// <summary>A GOG catalog search (catalog.gog.com/v1/catalog?query=like:…); null when the answer isn't one.</summary>
        public static List<GogSearchResult>? ParseGogSearch(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("products", out var products)
                    || products.ValueKind != JsonValueKind.Array) return null;
                var list = new List<GogSearchResult>();
                foreach (var p in products.EnumerateArray())
                    if (IdText(p, "id") is string id && NonEmpty(Str(p, "title")) is string title)
                        list.Add(new GogSearchResult(id, title, NonEmpty(Str(p, "coverHorizontal"))));
                return list;
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
        }

        /// <summary>GOG image urls carry a "{formatter}" for the size; the .jpg forms are much smaller than the .png.</summary>
        private static string GogImage(string template, string formatter)
        {
            var url = template.Replace("{formatter}", formatter);
            return url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? url[..^4] + ".jpg" : url;
        }

        // ── Text ────────────────────────────────────────────────────────

        /// <summary>
        /// Store HTML as plain text: line breaks kept, list items as bullets, tags (images, links, rules) dropped, and
        /// lines left empty by them (or holding only spaces) folded, so GOG's banner-led descriptions start with text.
        /// </summary>
        public static string? HtmlToText(string? html)
        {
            if (string.IsNullOrWhiteSpace(html)) return null;
            var text = Regex.Replace(html, @"<(br|/p|/h\d|/li)\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<li[^>]*>", "• ", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", "");
            text = WebUtility.HtmlDecode(text).Replace("\r\n", "\n").Replace('\r', '\n');
            text = Regex.Replace(text, @"^[ \t ]+$", "", RegexOptions.Multiline);
            text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
            return text.Length == 0 ? null : text;
        }

        // ── JSON helpers ────────────────────────────────────────────────

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>An id that may come as a number or a string.</summary>
        private static string? IdText(JsonElement e, string name)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
            return v.ValueKind switch
            {
                JsonValueKind.String => NonEmpty(v.GetString()),
                JsonValueKind.Number => v.GetRawText(),
                _ => null,
            };
        }

        private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList()
                : Enumerable.Empty<JsonElement>();

        private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

        /// <summary>Writes through a temporary file, so a crash mid-write never leaves half a file behind.</summary>
        internal static void WriteFile(string path, string text)
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>
    /// The player's choices for game details, kept per game (by <c>Game.Key</c>): which store record describes it, and
    /// a description of their own. Player data, so it lives with art-overrides.json rather than in the cache.
    /// </summary>
    public sealed class MetadataChoices
    {
        private readonly string _path;
        private readonly object _gate = new();
        private MetadataChoicesData? _data;

        public MetadataChoices(string path) => _path = path;

        /// <summary>The pick of the first key that has one (an entry's copies, in order).</summary>
        public MetadataMatch? Match(IEnumerable<string> gameKeys)
        {
            lock (_gate)
            {
                var data = Data;
                foreach (var key in gameKeys)
                    if (data.Matches.TryGetValue(key, out var match)) return match;
                return null;
            }
        }

        /// <summary>The player's own description from the first key that has one.</summary>
        public string? Description(IEnumerable<string> gameKeys)
        {
            lock (_gate)
            {
                var data = Data;
                foreach (var key in gameKeys)
                    if (data.Descriptions.TryGetValue(key, out var text)) return text;
                return null;
            }
        }

        /// <summary>The player turned this game's times to beat off (they were another game's, say), for any of its copies.</summary>
        public bool TimesOff(IEnumerable<string> gameKeys)
        {
            lock (_gate) return gameKeys.Any(Data.TimesOff.Contains);
        }

        public void SetTimesOff(string gameKey, bool off)
        {
            lock (_gate)
                if (off ? Data.TimesOff.Add(gameKey) : Data.TimesOff.Remove(gameKey)) Save();
        }

        /// <summary>Remember a pick; null forgets it.</summary>
        public void SetMatch(string gameKey, MetadataMatch? match)
        {
            lock (_gate)
            {
                if (match == null) Data.Matches.Remove(gameKey);
                else Data.Matches[gameKey] = match;
                Save();
            }
        }

        /// <summary>Remember the player's own description; null or blank forgets it.</summary>
        public void SetDescription(string gameKey, string? text)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(text)) Data.Descriptions.Remove(gameKey);
                else Data.Descriptions[gameKey] = text.Trim();
                Save();
            }
        }

        /// <summary>Back to automatic: forget the pick, the own description and that the times are off.</summary>
        public void Clear(string gameKey)
        {
            lock (_gate)
            {
                bool changed = Data.Matches.Remove(gameKey) | Data.Descriptions.Remove(gameKey) | Data.TimesOff.Remove(gameKey);
                if (changed) Save();
            }
        }

        private MetadataChoicesData Data => _data ??= Load();

        private MetadataChoicesData Load()
        {
            var saved = SafeFile.Read(_path, text => JsonSerializer.Deserialize(text, GameMetadataJsonContext.Default.MetadataChoicesData));
            return new MetadataChoicesData
            {
                Matches = saved?.Matches ?? new(),
                Descriptions = saved?.Descriptions ?? new(),
                TimesOff = saved?.TimesOff ?? new(),
            };
        }

        private void Save()
        {
            try { SafeFile.Write(_path, JsonSerializer.Serialize(Data, GameMetadataJsonContext.Default.MetadataChoicesData)); }
            catch (Exception ex) { DebugLogger.Log($"[Metadata] save choices failed: {ex.Message}"); }
        }
    }

    /// <summary>The choices file's shape.</summary>
    internal sealed class MetadataChoicesData
    {
        public Dictionary<string, MetadataMatch> Matches { get; set; } = new();
        public Dictionary<string, string> Descriptions { get; set; } = new();
        public HashSet<string> TimesOff { get; set; } = new();
    }

    /// <summary>
    /// The last details a library game's page showed, one file per page key: painted at once when the page opens and
    /// kept when the stores can't be reached. No expiry: a successful fetch overwrites it.
    /// </summary>
    public sealed class MetadataCache
    {
        private readonly string _folder;

        public MetadataCache(string folder) => _folder = folder;

        public GameDetails? Load(string pageKey)
        {
            if (PathFor(pageKey) is not string path) return null;
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), GameMetadataJsonContext.Default.GameDetails) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Metadata] read cache {pageKey} failed: {ex.Message}");
                return null;
            }
        }

        public void Save(string pageKey, GameDetails details)
        {
            if (PathFor(pageKey) is not string path) return;
            try { GameMetadata.WriteFile(path, JsonSerializer.Serialize(details, GameMetadataJsonContext.Default.GameDetails)); }
            catch (Exception ex) { DebugLogger.Log($"[Metadata] save cache {pageKey} failed: {ex.Message}"); }
        }

        public void Remove(string pageKey)
        {
            if (PathFor(pageKey) is not string path) return;
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { DebugLogger.Log($"[Metadata] remove cache {pageKey} failed: {ex.Message}"); }
        }

        /// <summary>Null for a key that can't be a plain file name (empty, a path, invalid characters).</summary>
        private string? PathFor(string pageKey)
        {
            if (string.IsNullOrWhiteSpace(pageKey) || pageKey is "." or ".." || pageKey.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || pageKey.Contains('/') || pageKey.Contains('\\')) return null;
            return Path.Combine(_folder, pageKey + ".json");
        }
    }

    [JsonSerializable(typeof(GameDetails))]
    [JsonSerializable(typeof(MetadataChoicesData))]
    internal partial class GameMetadataJsonContext : JsonSerializerContext { }
}
