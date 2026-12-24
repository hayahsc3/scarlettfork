using Microsoft.Win32;
using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Scarlett.Services.Library
{
    /// <summary>Reads each store's own install records. Every scanner is best effort: a failure skips that store.</summary>
    internal static partial class GameSources
    {
        /// <param name="last">
        /// The games found last time. Steam rewrites its own files as it starts, and one that can't be read just then fails
        /// the whole Steam scan: the installed games known are kept until the next scan instead of leaving the Library.
        /// The Epic launcher marks a game it is updating the same as one it is still downloading: the known ones stay.
        /// </param>
        public static List<Game> ScanAll(IReadOnlyList<Game> last)
        {
            var all = new List<Game>();
            foreach (var (name, scan) in new (string, Func<IEnumerable<Game>>)[]
                     { ("Steam", ScanSteam), ("Xbox", ScanXbox), ("Epic", () => ScanEpic(last)), ("GOG", ScanGog) })
            {
                if (SettingsStore.Data.DisabledSources.Contains(name)) continue;
                try
                {
                    var found = scan().ToList();
                    DebugLogger.Log($"[Library] {name}: {found.Count} games");
                    all.AddRange(found);
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] {name} scan failed: {ex.Message}");
                    if (name == "Steam") all.AddRange(last.Where(g => g.Source == GameSource.Steam));
                }
            }
            return all;
        }

        // ── Steam ───────────────────────────────────────────────────────────

        public static string? SteamPath()
        {
            var p = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string;
            if (string.IsNullOrEmpty(p)) return null;
            p = p.Replace('/', '\\');
            return Directory.Exists(p) ? p : null;
        }

        /// <summary>Every "steamapps" folder across all Steam library drives.</summary>
        public static List<string> SteamAppsFolders()
        {
            var result = new List<string>();
            var steam = SteamPath();
            if (steam == null) return result;
            result.Add(Path.Combine(steam, "steamapps"));
            var vdfPath = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                foreach (var apps in SteamManifest.LibraryFolders(File.ReadAllText(vdfPath)))
                    if (Directory.Exists(apps) && !result.Contains(apps, StringComparer.OrdinalIgnoreCase))
                        result.Add(apps);
            }
            return result;
        }

        /// <summary>The updates Steam's manifests spoke of at the last scan, by game key.</summary>
        internal static IReadOnlyDictionary<string, Updates.GameUpdate> SteamUpdates { get; private set; } = new Dictionary<string, Updates.GameUpdate>();

        private static IEnumerable<Game> ScanSteam()
        {
            var steam = SteamPath();
            if (steam == null) yield break;
            var updates = new Dictionary<string, Updates.GameUpdate>();
            bool? running = null; // looked up for the first game with an update
            var cache = Path.Combine(steam, "appcache", "librarycache");
            var info = SteamAppInfo.All(steam);

            foreach (var appsDir in SteamAppsFolders())
            {
                foreach (var acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
                {
                    VdfNode? st;
                    SteamManifest.Installed? app;
                    try { app = SteamManifest.Read(st = SteamManifest.Record(File.ReadAllText(acf)), info); }
                    catch { continue; }
                    if (st == null || app == null) continue;

                    var id = app.AppId;
                    if (Updates.SteamUpdate.Due(Updates.SteamUpdate.Flags(st.Get("StateFlags")))
                        && Updates.SteamUpdate.Read(id, st.Get, running ??= Downloads.SteamInstaller.SteamRunning()) is { } update)
                        updates[update.Key] = update;

                    var installDir = Path.Combine(appsDir, "common", app.Folder);
                    var artDir = Path.Combine(cache, id);

                    yield return new Game
                    {
                        Key = "steam:" + id,
                        Source = GameSource.Steam,
                        IsApp = LibraryCatalog.IsApp(app.IsSoftware, "steam:" + id, LibraryService.Scanned),
                        SourceId = id,
                        Name = Clean(app.Name),
                        InstallDir = installDir,
                        LaunchKind = LaunchKind.Uri,
                        LaunchTarget = "steam://rungameid/" + id,
                        LastPlayed = app.LastPlayed,
                        Added = Directory.Exists(installDir) ? ToUnix(Directory.GetCreationTimeUtc(installDir)) : 0,
                        LocalCover = FindArt(artDir, "library_600x900", ".jpg") ?? FindArt(artDir, "library_capsule", ".jpg"),
                        LocalLandscape = FindArt(artDir, "header", ".jpg") ?? FindArt(artDir, "library_header", ".jpg"),
                        LocalHero = FindArt(artDir, "library_hero", ".jpg"),
                        LocalLogo = FindArt(artDir, "logo", ".png"),
                    };
                }
            }
            SteamUpdates = updates;
        }

        /// <summary>Steam stores art either directly in the app folder or in hashed subfolders.</summary>
        /// <remarks>
        /// Newer games also name the art after the language the Steam client downloaded it in ("logo_schinese.png",
        /// "library_capsule_schinese.jpg" next to "library_hero.jpg"), which is what the client shows itself, so that
        /// file comes first and the plain name second. Anything is better than nothing for the last case: no other
        /// source has art for these games, so a missing file means the name is shown instead.
        /// </remarks>
        private static string? FindArt(string dir, string stem, string extension)
        {
            if (!Directory.Exists(dir)) return null;
            if (GameDisplayName.ArtCode() is string language
                && Find(dir, $"{stem}_{language}{extension}") is string translated) return translated;
            if (Find(dir, $"{stem}{extension}") is string plain) return plain;
            // The client picks its language on its own, so ours may have no file at all.
            return Directory.EnumerateFiles(dir, $"{stem}_*{extension}", SearchOption.AllDirectories)
                .FirstOrDefault(file => !Path.GetFileNameWithoutExtension(file).EndsWith("_blur", StringComparison.OrdinalIgnoreCase));
        }

        private static string? Find(string dir, string name)
        {
            var direct = Path.Combine(dir, name);
            if (File.Exists(direct)) return direct;
            return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
        }

        // ── Xbox / Microsoft Store (GDK games) ─────────────────────────────

        private static IEnumerable<Game> ScanXbox()
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(string.Empty))
            {
                string? path;
                try
                {
                    if (pkg.IsFramework || pkg.IsResourcePackage) continue;
                    path = pkg.InstalledPath;
                }
                catch { continue; }
                var cfgPath = path == null ? null : Path.Combine(path, "MicrosoftGame.config");
                if (cfgPath == null || !File.Exists(cfgPath)) continue;

                Game? game = null;
                try
                {
                    var visuals = XDocument.Load(cfgPath).Root?.Element("ShellVisuals");
                    // The config's name can be a resource reference ("ms-resource:…"); Windows resolves the package's.
                    var configName = visuals?.Attribute("DefaultDisplayName")?.Value;
                    if (string.IsNullOrWhiteSpace(configName) || configName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        configName = pkg.DisplayName;
                    var name = Clean(configName ?? "");
                    if (name.Length == 0 || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) name = pkg.Id.Name;
                    if (XboxPackageNames.IsAddOn(name, pkg.Id.Name)) continue;

                    var entry = pkg.GetAppListEntries().FirstOrDefault();
                    if (entry == null) continue;

                    string? Asset(string attr)
                    {
                        var rel = visuals?.Attribute(attr)?.Value;
                        if (string.IsNullOrEmpty(rel)) return null;
                        var full = Path.Combine(path!, rel);
                        return File.Exists(full) ? full : null;
                    }

                    game = new Game
                    {
                        Key = "xbox:" + pkg.Id.FamilyName,
                        Source = GameSource.Xbox,
                        SourceId = pkg.Id.FamilyName,
                        Name = name,
                        InstallDir = path,
                        LaunchKind = LaunchKind.Aumid,
                        LaunchTarget = entry.AppUserModelId,
                        StoreId = XDocument.Load(cfgPath).Root?.Element("StoreId")?.Value?.Trim(),
                        Added = ToUnix(pkg.InstalledDate.UtcDateTime),
                        LocalHero = Asset("SplashScreenImage"),
                        LocalLandscape = Asset("SplashScreenImage"),
                    };
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] Xbox package {pkg.Id.Name} skipped: {ex.Message}");
                }
                if (game != null) yield return game;
            }
        }

        // ── Epic Games ──────────────────────────────────────────────────────

        public static string EpicManifestDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        private static IEnumerable<Game> ScanEpic(IReadOnlyList<Game> last)
        {
            // Installed by Epic's launcher: one Scarlett installed isn't being updated by it, whatever it is downloading.
            var installed = last.Where(g => g.Source == GameSource.Epic && g.LaunchKind == LaunchKind.Uri)
                .Select(g => g.SourceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var legendary = Scarlett.Services.Downloads.Legendary.InstalledGames()
                .ToDictionary(game => game.SourceId, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var manifests = Directory.Exists(EpicManifestDir) ? Directory.EnumerateFiles(EpicManifestDir, "*.item") : Array.Empty<string>();
            var recorded = new List<(Game Game, bool Finished)>();
            foreach (var file in manifests)
            {
                try
                {
                    // Not finished: a first download, or an update of a game that was here before, which stays.
                    if (EpicManifest.Read(File.ReadAllText(file), installed.Contains) is not { } found) continue;
                    if (!found.Finished && !Directory.Exists(found.Dir)) continue;
                    recorded.Add((new Game
                    {
                        Key = "epic:" + found.AppName,
                        Source = GameSource.Epic,
                        SourceId = found.AppName,
                        Name = Clean(found.Name),
                        InstallDir = found.Dir,
                        LaunchKind = LaunchKind.Uri,
                        LaunchTarget = found.LaunchTarget,
                        Added = Directory.Exists(found.Dir) ? ToUnix(Directory.GetCreationTimeUtc(found.Dir)) : 0,
                    }, found.Finished));
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Library] Epic manifest {Path.GetFileName(file)} skipped: {ex.Message}");
                }
            }
            // A finished install before an unfinished record of the same game.
            foreach (var (game, _) in recorded.OrderByDescending(r => r.Finished))
            {
                if (!seen.Add(game.SourceId)) continue;
                legendary.Remove(game.SourceId);
                yield return game;
            }
            // The new Epic Games Launcher: it removes the manifests above and keeps its installs elsewhere.
            foreach (var found in EpicNewLauncherGames(installed))
            {
                if (!seen.Add(found.AppName)) continue;
                legendary.Remove(found.AppName);
                yield return new Game
                {
                    Key = "epic:" + found.AppName,
                    Source = GameSource.Epic,
                    SourceId = found.AppName,
                    Name = Clean(found.Name),
                    InstallDir = found.Dir,
                    LaunchKind = LaunchKind.Uri,
                    LaunchTarget = EpicManifest.LaunchTarget(found.Namespace, found.ItemId, found.AppName),
                    Added = Directory.Exists(found.Dir) ? ToUnix(Directory.GetCreationTimeUtc(found.Dir)) : 0,
                };
            }
            foreach (var game in legendary.Values) yield return game;
        }

        private static List<EpicNewLauncher.InstalledGame> EpicNewLauncherGames(HashSet<string> installed)
        {
            try
            {
                var games = EpicNewLauncher.InstalledGames(EpicNewLauncher.DataDir, EpicInstalledAppName, out int unfinished, installed.Contains);
                if (games.Count > 0 || unfinished > 0)
                    DebugLogger.Log($"[Library] Epic: {games.Count} from the new launcher{(unfinished > 0 ? $", {unfinished} left out until the launcher finishes installing" : "")}");
                return games;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Library] Epic new launcher skipped: {ex.Message}");
                return new();
            }
        }

        /// <summary>The name the new Epic launcher gave a game in Windows' installed apps (per user), if it wrote one.</summary>
        private static string? EpicInstalledAppName(string appName)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\EpicGames-" + appName);
                return key?.GetValue("DisplayName") as string;
            }
            catch { return null; }
        }

        // ── GOG ─────────────────────────────────────────────────────────────

        /// <summary>Installed GOG games, from GOG's install records (GogInstalls).</summary>
        private static IEnumerable<Game> ScanGog() =>
            GogInstalls.Scan().Select(install => new Game
            {
                Key = "gog:" + install.Id,
                Source = GameSource.Gog,
                SourceId = install.Id,
                Name = Clean(install.Name),
                InstallDir = install.InstallDir,
                LaunchKind = LaunchKind.Exe,
                LaunchTarget = install.Exe,
                LaunchArgs = install.Args,
                WorkingDir = install.WorkingDir,
                Added = install.InstallDir != null && Directory.Exists(install.InstallDir)
                    ? ToUnix(Directory.GetCreationTimeUtc(install.InstallDir)) : 0,
            });

        // ── helpers ─────────────────────────────────────────────────────────

        private static string Clean(string name) =>
            name.Replace("®", "").Replace("™", "").Replace("  ", " ").Trim();

        public static long ToUnix(DateTime utc) =>
            utc.Year < 1980 ? 0 : new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeSeconds();
    }
}
