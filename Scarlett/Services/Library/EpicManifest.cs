using System;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The Epic Games Launcher's record of an install (Manifests\*.item), and the address that starts an Epic game. Apart
    /// from <see cref="GameSources"/> so it can be tested without Windows.
    /// </summary>
    internal static class EpicManifest
    {
        internal sealed record Installed(string AppName, string Name, string Dir, string LaunchTarget, bool Finished = true);

        /// <summary>The game a manifest records, or null for a DLC, something that isn't a game, or an unfinished install.</summary>
        /// <param name="known">Whether the game (its app name) was installed the last time: an unfinished one is read then too, as it is being updated.</param>
        public static Installed? Read(string json, Func<string, bool>? known = null)
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string S(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            bool B(string p) => r.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;

            var appName = S("AppName");
            bool finished = !B("bIsIncompleteInstall");
            if (!finished && known?.Invoke(appName) != true) return null;
            var main = S("MainGameAppName");
            if (!string.IsNullOrEmpty(main) && !main.Equals(appName, StringComparison.OrdinalIgnoreCase)) return null; // DLC
            var isGame = r.TryGetProperty("AppCategories", out var cats) && cats.ValueKind == JsonValueKind.Array
                         && cats.EnumerateArray().Any(c => c.GetString() == "games");
            if (!isGame) return null;

            return new Installed(appName, S("DisplayName"), S("InstallLocation"), LaunchTarget(S("CatalogNamespace"), S("CatalogItemId"), appName), finished);
        }

        /// <summary>What starts an installed game through Epic's launcher.</summary>
        public static string LaunchTarget(string catalogNamespace, string itemId, string appName) =>
            $"com.epicgames.launcher://apps/{catalogNamespace}%3A{itemId}%3A{appName}?action=launch&silent=true";
    }
}
