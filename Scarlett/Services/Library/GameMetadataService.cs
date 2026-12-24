using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// One game in the "Look up details" search, from Steam, Xbox, GOG or LaunchBox. <paramref name="ExactTitle"/>: named
    /// exactly like the query, where the title shown isn't the bare name (LaunchBox's carries its platform).
    /// </summary>
    internal sealed record MetadataSearchResult(string Source, string Id, string Title, string? ImageUrl, bool ExactTitle = false);

    /// <summary>
    /// Where a game page's description and media come from when Steam's record doesn't cover the game: the player's
    /// pick, an exact Steam title match, or the Xbox / GOG store's own record. Also keeps the last details per page on
    /// disk, so a library game's page paints at once and offline.
    /// </summary>
    internal static class GameMetadataService
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        public static MetadataChoices Choices { get; } =
            new(Path.Combine(ApplicationData.Current.LocalFolder.Path, "metadata-choices.json"));

        public static MetadataCache Cache { get; } =
            new(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "metadata"));

        /// <summary>
        /// The local LaunchBox index (LaunchBoxMetadataIndex), built from LaunchBox's public games database when the player
        /// downloads it from Settings → Library; the archive is kept only while the index is built.
        /// </summary>
        public static string LaunchBoxFolder { get; } = Path.Combine(ApplicationData.Current.LocalFolder.Path, "LaunchBox");
        private static string LaunchBoxArchivePath { get; } =
            Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "LaunchBox", "Metadata.zip");

        /// <summary>
        /// LaunchBox was turned on or its database updated (raised on the UI thread): pages that found no details may find
        /// some now.
        /// </summary>
        public static event Action? LaunchBoxChanged;

        public static void NotifyLaunchBoxChanged() => LaunchBoxChanged?.Invoke();

        static GameMetadataService() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0 (personal handheld game launcher)");

        private static string Language => CultureInfo.CurrentUICulture.Name.ToLowerInvariant() is { Length: > 0 } l ? l : "en-us";

        /// <summary>A source's name for people, from a pick's source ("steam", "xbox", "gog", "launchbox").</summary>
        public static string StoreName(string source) => source switch
        {
            GameMetadata.SteamSource => UnifiedStore.StoreName(GameSource.Steam),
            GameMetadata.XboxSource => UnifiedStore.StoreName(GameSource.Xbox),
            GameMetadata.GogSource => UnifiedStore.StoreName(GameSource.Gog),
            GameMetadata.LaunchBoxSource => "LaunchBox",
            _ => source,
        };

        /// <summary>A cache name for a search result's picture that stays the same between runs.</summary>
        public static string ImageCacheKey(string url) => ArtCacheNames.ForUrl(url);

        // ── Fetching ────────────────────────────────────────────────────

        /// <summary>One source's record for a game; null when it can't be had (logged), or LaunchBox's while it is off.</summary>
        public static async Task<GameDetails?> FetchAsync(string source, string id)
        {
            try
            {
                if (source == GameMetadata.LaunchBoxSource && !SettingsStore.Data.LaunchBoxMetadataEnabled) return null;
                var escaped = Uri.EscapeDataString(id);
                switch (source)
                {
                    case GameMetadata.SteamSource:
                        return GameMetadata.ParseSteam(id, await Http.GetStringAsync(
                            $"https://store.steampowered.com/api/appdetails?appids={escaped}&cc={UnifiedStore.Country}&l={GameDisplayName.StoreCode()}"));
                    case GameMetadata.XboxSource:
                        var xbox = GameMetadata.ParseXbox(await Http.GetStringAsync(
                            $"https://displaycatalog.mp.microsoft.com/v7.0/products?bigIds={escaped}&market={UnifiedStore.Country}&languages={Language},en-us&MS-CV=DGU1mcuYo0WMMp+F.1"));
                        // Its categories come in English whatever language is asked for.
                        if (xbox?.Facts is { } facts && !Language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                            xbox.Facts = GameFacts.Of(facts.Developer, facts.Year);
                        return xbox;
                    case GameMetadata.GogSource:
                        var more = GogFactsAsync(escaped);
                        var gog = GameMetadata.ParseGog(await Http.GetStringAsync(
                            $"https://api.gog.com/products/{escaped}?expand=description,screenshots,videos"));
                        if (gog != null && await more is { } its)
                            gog.Facts = GameFacts.Of(its.Developer, its.Year ?? gog.Facts?.Year, its.Genres);
                        return gog;
                    case GameMetadata.LaunchBoxSource:
                        return await Task.Run(() => LaunchBoxMetadataIndex.Fetch(LaunchBoxFolder, id));
                    default:
                        return null;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Metadata] {source} {id} failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// The developer and genres GOG's main record leaves out, the genres only in the player's language. Null when they
        /// can't be had soon: the description waits for them. Never throws.
        /// </summary>
        private static async Task<GameFacts?> GogFactsAsync(string escapedId)
        {
            try
            {
                using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var locale = GameMetadata.GogLocale(Language);
                var facts = GameMetadata.ParseGogFacts(await Http.GetStringAsync($"https://api.gog.com/v2/games/{escapedId}?locale={locale ?? "en-US"}", soon.Token));
                return locale == null && facts != null ? GameFacts.Of(facts.Developer, facts.Year) : facts;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Metadata] gog {escapedId} facts failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Steam, Xbox, GOG and (when it is on) the local LaunchBox index searched at once, each in its own order; results
        /// named exactly like the query come first. A source that fails counts as no results.
        /// </summary>
        public static async Task<List<MetadataSearchResult>> SearchAsync(string query)
        {
            var steam = Safe("Steam", async () => (await StoreBrowse.SteamSearchAsync(query))
                .Select(i => new MetadataSearchResult(GameMetadata.SteamSource, i.Id, i.Title, i.WideUrl)).ToList());
            var xbox = Safe("Xbox", async () => (await StoreBrowse.XboxSearchAsync(query))
                .Select(i => new MetadataSearchResult(GameMetadata.XboxSource, i.Id, i.Title, i.WideUrl)).ToList());
            var gog = Safe("GOG", async () =>
            {
                var json = await Http.GetStringAsync(
                    $"https://catalog.gog.com/v1/catalog?limit=10&query=like:{Uri.EscapeDataString(query)}&order=desc:score&productType=in:game,pack");
                return (GameMetadata.ParseGogSearch(json) ?? new List<GogSearchResult>())
                    .Select(r => new MetadataSearchResult(GameMetadata.GogSource, r.Id, r.Title, r.ImageUrl)).ToList();
            });
            var launchBox = Safe("LaunchBox", () => Task.FromResult(!SettingsStore.Data.LaunchBoxMetadataEnabled
                ? new List<MetadataSearchResult>()
                : LaunchBoxMetadataIndex.Search(LaunchBoxFolder, query)
                    .Select(r => new MetadataSearchResult(GameMetadata.LaunchBoxSource, r.Id, $"{r.Title} ({r.Platform})", r.ImageUrl,
                        UnifiedStore.Key(r.Title) == UnifiedStore.Key(query))).ToList()));
            var all = (await steam).Concat(await xbox).Concat(await gog).Concat(await launchBox).ToList();
            var wanted = UnifiedStore.Key(query);
            return all.OrderBy(r => r.ExactTitle || UnifiedStore.Key(r.Title) == wanted ? 0 : 1).ToList(); // stable: each source keeps its order

            static async Task<List<MetadataSearchResult>> Safe(string store, Func<Task<List<MetadataSearchResult>>> search)
            {
                try { return await Task.Run(search); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Metadata] {store} search failed: {ex.Message}");
                    return new List<MetadataSearchResult>();
                }
            }
        }

        /// <summary>Downloads LaunchBox's games database and builds the local index from it; the number of games.</summary>
        public static Task<long> UpdateLaunchBoxIndexAsync() =>
            Task.Run(() => LaunchBoxMetadataIndex.DownloadAndBuildAsync(LaunchBoxFolder, LaunchBoxArchivePath));

        /// <summary>
        /// Downloads the database and builds the index (a few minutes), saying so through <paramref name="show"/> while it
        /// runs and when it ends; open pages without details try again once it is done. Settings' update and setup's
        /// LaunchBox switch both go through here. Never throws.
        /// </summary>
        public static async Task UpdateLaunchBoxWithNoticesAsync(Action<string, NoticeKind> show)
        {
            show(L10n.Get("UpdatingLaunchBoxMetadata"), NoticeKind.Working);
            try
            {
                long games = await UpdateLaunchBoxIndexAsync();
                show(L10n.Format("LaunchBoxMetadataUpdated0", games), NoticeKind.Info);
                NotifyLaunchBoxChanged();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Metadata] LaunchBox database update failed: {ex.Message}");
                show(L10n.Get("LaunchBoxMetadataUpdateFailed"), NoticeKind.Error);
            }
        }

        // ── Deciding a page's source ────────────────────────────────────

        /// <summary>
        /// Before the store enrich: the player's pick if there is one, else an exact Steam match (which the enrich then
        /// fills), else the Xbox or GOG copy's own record. With LaunchBox on, an emulated game takes LaunchBox's exact
        /// match first, and any other game without a Steam match takes it before the Xbox or GOG record. Never throws.
        /// </summary>
        public static async Task ResolveAsync(StoreGame product, LibraryEntry? entry)
        {
            try
            {
                var keys = entry?.Games.Select(g => g.Key).ToList() ?? new List<string>();
                if (Choices.Match(keys) is MetadataMatch pick)
                {
                    switch (pick.Source)
                    {
                        case GameMetadata.NoSource:
                            product.OwnDetails = true;
                            product.Description = null;
                            product.Screenshots.Clear();
                            product.Videos.Clear();
                            product.Facts = null;
                            break;
                        case GameMetadata.SteamSource:
                            if (!HasSteamCopy(entry)) { product.SteamAppId = pick.Id; product.SteamIdMatched = true; }
                            break;
                        default:
                            if (await FetchAsync(pick.Source, pick.Id) is { HasContent: true } picked)
                            {
                                Apply(product, picked);
                                product.OwnDetails = true;
                            }
                            break;
                    }
                    return;
                }

                if (entry?.Primary is Game { Source: GameSource.Emulated } emulated && await LaunchBoxMatchAsync(product, emulated))
                    return;

                if (product.SteamAppId == null && await SteamMatchAsync(product, entry) is string steam)
                {
                    product.SteamAppId = steam;
                    product.SteamIdMatched = true;
                    return;
                }
                if (product.SteamAppId != null) return;

                if (entry?.Primary is Game { IsApp: false } game && await LaunchBoxMatchAsync(product, game)) return;

                // Not set OwnDetails here: if a Steam id turns up later (CheapShark), Steam's fuller record may replace it.
                if (StoreRecord(product, entry) is { } copy && await FetchAsync(copy.Source, copy.Id) is { HasContent: true } found)
                    Apply(product, found);
            }
            catch (Exception ex) { DebugLogger.Log($"[Metadata] resolving {product.Title} failed: {ex.Message}"); }
        }

        /// <summary>
        /// LaunchBox's game named exactly like this one (on the emulated game's own system, else preferring the PC version),
        /// applied as the page's own details; false when LaunchBox is off, has no such game, or it has no details.
        /// </summary>
        private static async Task<bool> LaunchBoxMatchAsync(StoreGame product, Game game)
        {
            if (!SettingsStore.Data.LaunchBoxMetadataEnabled) return false;
            var match = await Task.Run(() => LaunchBoxMetadataIndex.FindExact(LaunchBoxFolder, game.MatchName, LaunchBoxPlatform(game.Platform)));
            if (match == null || await FetchAsync(GameMetadata.LaunchBoxSource, match.Id) is not { HasContent: true } details) return false;
            Apply(product, details);
            product.OwnDetails = true;
            DebugLogger.Log($"[Metadata] {product.Title} matched LaunchBox's {match.Title} ({match.Platform}) by its exact title");
            return true;
        }

        /// <summary>LaunchBox's name for an emulated system (EmuPlatforms' id), or null (no preference beyond the PC).</summary>
        private static string? LaunchBoxPlatform(string? platform) => platform switch
        {
            "nes" => "Nintendo Entertainment System",
            "snes" => "Super Nintendo Entertainment System",
            "n64" => "Nintendo 64",
            "gb" => "Nintendo Game Boy",
            "gbc" => "Nintendo Game Boy Color",
            "gba" => "Nintendo Game Boy Advance",
            "nds" => "Nintendo DS",
            "n3ds" => "Nintendo 3DS",
            "gc" => "Nintendo GameCube",
            "wii" => "Nintendo Wii",
            "wiiu" => "Nintendo Wii U",
            "switch" => "Nintendo Switch",
            "virtualboy" => "Nintendo Virtual Boy",
            "psx" => "Sony Playstation",
            "ps2" => "Sony Playstation 2",
            "ps3" => "Sony Playstation 3",
            "psp" => "Sony PSP",
            "genesis" => "Sega Genesis",
            "mastersystem" => "Sega Master System",
            "gamegear" => "Sega Game Gear",
            "sega32x" => "Sega 32X",
            "segacd" => "Sega CD",
            "saturn" => "Sega Saturn",
            "dreamcast" => "Sega Dreamcast",
            "xbox" => "Microsoft Xbox",
            "xbox360" => "Microsoft Xbox 360",
            "arcade" => "Arcade",
            "neogeo" => "SNK Neo Geo AES",
            "ngp" => "SNK Neo Geo Pocket Color",
            "pcengine" => "NEC TurboGrafx-16",
            "pcenginecd" => "NEC TurboGrafx-CD",
            "atari2600" => "Atari 2600",
            "atari7800" => "Atari 7800",
            "atarilynx" => "Atari Lynx",
            "wonderswan" => "WonderSwan",
            "3do" => "3DO Interactive Multiplayer",
            _ => null,
        };

        /// <summary>
        /// The same exact-title matcher artwork uses. Apps have no store page, and ROM names match the wrong PC game too
        /// easily, so emulated games are only looked up by hand.
        /// </summary>
        private static async Task<string?> SteamMatchAsync(StoreGame product, LibraryEntry? entry)
        {
            if (entry?.Primary is Game game)
            {
                if (game.IsApp || game.Source == GameSource.Emulated) return null;
                return await ArtworkService.SteamAppIdAsync(game);
            }
            return await ArtworkService.SteamTitleAppIdAsync(product.Title);
        }

        /// <summary>The Xbox product id, else the GOG product id, of a copy the page knows about.</summary>
        private static (string Source, string Id)? StoreRecord(StoreGame product, LibraryEntry? entry)
        {
            if (XboxId(product, entry) is string xbox) return (GameMetadata.XboxSource, xbox);
            if (GogId(entry) is string gog) return (GameMetadata.GogSource, gog);
            return null;
        }

        /// <summary>The Xbox product ID of a copy the page knows about.</summary>
        internal static string? XboxId(StoreGame? product, LibraryEntry? entry) =>
            (entry?.Games.FirstOrDefault(g => g.Source == GameSource.Xbox && !string.IsNullOrWhiteSpace(g.StoreId))?.StoreId
             ?? entry?.Owned.FirstOrDefault(o => o.Source == GameSource.Xbox && o.Id.Length > 0)?.Id
             ?? product?.Offers.FirstOrDefault(o => o.Source == GameSource.Xbox && o.Item is { Id.Length: > 0 })?.Item?.Id)?.Trim().ToUpperInvariant();

        /// <summary>The GOG product ID of a copy the page knows about.</summary>
        internal static string? GogId(LibraryEntry? entry) =>
            entry?.Games.FirstOrDefault(g => g.Source == GameSource.Gog && IsNumber(g.SourceId))?.SourceId
            ?? entry?.Owned.FirstOrDefault(o => o.Source == GameSource.Gog && IsNumber(o.Id))?.Id;

        private static bool IsNumber(string s) => s.Length > 0 && s.All(char.IsAsciiDigit);

        private static bool HasSteamCopy(LibraryEntry? entry) =>
            entry != null && (entry.Games.Any(g => g.Source == GameSource.Steam) || entry.Owned.Any(o => o.Source == GameSource.Steam));

        private static void Apply(StoreGame product, GameDetails details)
        {
            product.Description = details.Description ?? product.Description;
            product.Screenshots.Clear();
            product.Screenshots.AddRange(details.Screenshots);
            product.Videos.Clear();
            product.Videos.AddRange(details.Videos);
            product.Facts = details.Facts;
        }

        // ── Cache and reset ─────────────────────────────────────────────

        /// <summary>
        /// First paint from the last details seen, until this session's load is in. A store shelf's one-line blurb
        /// doesn't count as details: the cached record is the fuller one.
        /// </summary>
        public static void ApplyCached(StoreGame product, string pageKey)
        {
            if (product.Enriched || product.Screenshots.Count > 0) return;
            if (Cache.Load(pageKey) is not { HasContent: true } cached) return;
            Apply(product, cached);
        }

        /// <summary>Keep what the page shows now for next time (library games only).</summary>
        public static void Remember(StoreGame product, string pageKey)
        {
            if (string.IsNullOrWhiteSpace(product.Description) && product.Screenshots.Count == 0) return;
            Cache.Save(pageKey, new GameDetails
            {
                Source = "page", Id = pageKey, Title = product.Title, Description = product.Description,
                Screenshots = product.Screenshots.ToList(), Videos = product.Videos.ToList(), Facts = product.Facts, Fetched = DateTime.UtcNow,
            });
        }

        /// <summary>
        /// Forget the product's details so the page loads them again after the player changed a pick. A Steam id that
        /// came from a match goes too, with the Steam price it put on the page.
        /// </summary>
        public static void Reset(StoreGame product)
        {
            product.Enriched = false;
            product.OwnDetails = false;
            product.Description = null;
            product.Screenshots.Clear();
            product.Videos.Clear();
            product.Facts = null;
            if (!product.SteamIdMatched) return;
            product.SteamIdMatched = false;
            product.SteamAppId = null;
            product.Offers.RemoveAll(o => o.Source == GameSource.Steam);
        }
    }
}
