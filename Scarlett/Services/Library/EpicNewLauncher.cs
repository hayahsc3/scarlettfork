using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Installed games of the new Epic Games Launcher (the one Fortnite asks for since late 2026, "eglv2").
    /// Moving to it removes the old launcher and its <c>ProgramData\Epic\EpicGamesLauncher\Data\Manifests\*.item</c>
    /// files. The new one keeps installs in <c>%LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl</c>: a header
    /// line, then one line per change, where the last line of an <c>installationId</c> is its state now and
    /// <c>"deleted": true</c> removes it. The file has no game names. They come, in this order, from the old
    /// manifest the launcher kept when it took the game over (<c>import-scan\v1-items</c>), the game's entry in
    /// Windows' installed apps, and the launcher's library and catalog caches.
    /// A game whose download or update isn't finished has <c>"complete": false</c>, as the old manifests'
    /// <c>bIsIncompleteInstall</c>. Nothing in the file tells a first download from an update, so the caller says which
    /// games it knew as installed: those are being updated and stay, the others are left out until they are finished.
    /// Epic does not document any of this. The file, the kept manifests, the caches and the installed apps entry
    /// were read on a ROG Xbox Ally X with launcher 0.133; removed installs and add-ons are known only from other
    /// projects' reading of 0.95 to 0.123. So every field is optional and anything unreadable is skipped.
    /// </summary>
    internal static class EpicNewLauncher
    {
        public const string InstallLog = "installations.jsonl";

        public static string DataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");

        /// <summary>One line of the install log. <see cref="AppName"/> is what the old manifests called AppName.</summary>
        internal sealed record Install(string Id, string Dir, string Namespace, string ItemId, string AppName, bool Complete, bool AddOn);

        /// <summary>A finished install of a game, with the name to show.</summary>
        internal sealed record InstalledGame(string AppName, string Name, string Dir, string Namespace, string ItemId);

        /// <summary>The log's lines turned into what is installed now. A half-written or unknown line is skipped.</summary>
        public static List<Install> Replay(IEnumerable<string> lines)
        {
            var live = new Dictionary<string, Install>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object || Text(r, "installationId") is not { Length: > 0 } id) continue; // the header
                    if (r.TryGetProperty("deleted", out var deleted) && deleted.ValueKind == JsonValueKind.True)
                    {
                        live.Remove(id);
                        continue;
                    }
                    live[id] = new Install(id, Text(r, "dir") ?? "", Text(r, "namespace") ?? "", Text(r, "itemId") ?? "",
                        Text(r, "artifactId") ?? "",
                        Complete: r.TryGetProperty("complete", out var complete) && complete.ValueKind == JsonValueKind.True,
                        AddOn: !string.IsNullOrEmpty(Text(r, "parentInstallationId")));
                }
                catch (JsonException) { }
            }
            return live.Values.ToList();
        }

        /// <summary>
        /// The games the new launcher has installed under <paramref name="dataDir"/>, or none when it isn't there.
        /// <paramref name="installedAppName"/> gives the name Windows' installed apps has for an app name, if any.
        /// </summary>
        public static List<InstalledGame> InstalledGames(string dataDir, Func<string, string?>? installedAppName = null) =>
            InstalledGames(dataDir, installedAppName, out _);

        /// <summary>As above; <paramref name="unfinished"/> counts the installs left out because the launcher isn't done with them.</summary>
        /// <param name="known">Whether the game (its app name) was installed the last time: an unfinished one stays then, as it is being updated.</param>
        public static List<InstalledGame> InstalledGames(string dataDir, Func<string, string?>? installedAppName, out int unfinished,
            Func<string, bool>? known = null)
        {
            unfinished = 0;
            var games = new List<InstalledGame>();
            var log = Path.Combine(dataDir, InstallLog);
            if (!File.Exists(log)) return games;

            Dictionary<string, CatalogItem>? catalog = null;
            // A finished install before an unfinished record of the same game: the first one is kept.
            foreach (var install in Replay(ReadLines(log)).OrderByDescending(i => i.Complete))
            {
                if (install.AddOn || install.Dir.Length == 0 || install.AppName.Length == 0) continue;
                if (!install.Complete && known?.Invoke(install.AppName) != true)
                {
                    unfinished++;
                    continue;
                }

                var (name, isGame) = MigratedManifest(dataDir, install.Id);
                if (isGame == false) continue; // Unreal Engine, a plugin, Fab content
                if (string.IsNullOrWhiteSpace(name)) name = installedAppName?.Invoke(install.AppName);

                catalog ??= Catalog(dataDir);
                if (catalog.TryGetValue(install.ItemId, out var item))
                {
                    if (item.AddOn || item.NotAGame) continue;
                    if (string.IsNullOrWhiteSpace(name)) name = item.Title;
                }
                // Better a game under its folder's name than a game that is missing.
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(install.Dir.TrimEnd('\\', '/'));
                if (string.IsNullOrWhiteSpace(name)) continue;

                games.Add(new InstalledGame(install.AppName, name.Trim(), install.Dir, install.Namespace, install.ItemId));
            }
            return games.GroupBy(game => game.AppName, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        }

        // The launcher appends to the log while it runs, so read it without locking it.
        private static IEnumerable<string> ReadLines(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line) yield return line;
        }

        /// <summary>Name and "is it a game" from the old manifest kept for a game taken over from the old launcher.</summary>
        private static (string? Name, bool? IsGame) MigratedManifest(string dataDir, string installationId)
        {
            try
            {
                var file = Path.Combine(dataDir, "import-scan", "v1-items", installationId + ".item");
                if (!File.Exists(file)) return (null, null);
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                var r = doc.RootElement;
                bool? isGame = r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                    ? cats.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.String && c.GetString() == "games")
                    : null;
                if (Text(r, "MainGameAppName") is { Length: > 0 } main
                    && !main.Equals(Text(r, "AppName"), StringComparison.OrdinalIgnoreCase)) isGame = false; // DLC
                return (Text(r, "DisplayName"), isGame);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return (null, null);
            }
        }

        internal sealed record CatalogItem(string? Title, bool AddOn, bool NotAGame);

        /// <summary>What the launcher's caches say about each item id: the signed-in account's library first, then the catalog.</summary>
        internal static Dictionary<string, CatalogItem> Catalog(string dataDir)
        {
            var items = new Dictionary<string, CatalogItem>(StringComparer.OrdinalIgnoreCase);
            var cache = Path.Combine(dataDir, "cache", "prod");
            try
            {
                var catalog = Path.Combine(cache, "catalog-cache.json");
                if (File.Exists(catalog)) ReadCatalogCache(Read(catalog), items);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            try
            {
                var accounts = Path.Combine(cache, "account");
                if (Directory.Exists(accounts))
                    foreach (var file in Directory.EnumerateFiles(accounts, "library-cache.json", SearchOption.AllDirectories))
                        ReadLibraryCache(Read(file), items);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return items;
        }

        private static string Read(string file)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        /// <summary><c>{"items":{"&lt;itemId&gt;":{"item":{"title":…,"mainGameItem":{"id":…}|null,"categories":[{"path":…}]}}}}</c></summary>
        internal static void ReadCatalogCache(string json, Dictionary<string, CatalogItem> into)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object) return;
            foreach (var entry in items.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object
                    || !entry.Value.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) continue;
                var addOn = item.TryGetProperty("mainGameItem", out var main) && main.ValueKind == JsonValueKind.Object;
                var notAGame = false;
                if (item.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array && cats.GetArrayLength() > 0)
                {
                    var paths = cats.EnumerateArray().Select(c => Text(c, "path")).ToList();
                    notAGame = !paths.Contains("games");
                    addOn |= paths.Contains("addons");
                }
                into[entry.Name] = new CatalogItem(Text(item, "title"), addOn, notAGame);
            }
        }

        /// <summary><c>{"items":[{"title":…,"appId":{"itemId":…}}]}</c>: only adds a title the catalog didn't have.</summary>
        internal static void ReadLibraryCache(string json, Dictionary<string, CatalogItem> into)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return;
            foreach (var item in items.EnumerateArray())
            {
                if (Text(item, "title") is not { Length: > 0 } title) continue;
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("appId", out var appId)
                    || Text(appId, "itemId") is not { Length: > 0 } itemId) continue;
                if (into.TryGetValue(itemId, out var known))
                {
                    if (string.IsNullOrWhiteSpace(known.Title)) into[itemId] = known with { Title = title };
                }
                else into[itemId] = new CatalogItem(title, AddOn: false, NotAGame: false);
            }
        }

        private static string? Text(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
    }
}
