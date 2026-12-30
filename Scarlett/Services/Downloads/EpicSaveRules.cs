using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Downloads
{
    /// <summary>The decisions of <see cref="EpicSaves"/> that need no Windows. No WinUI here.</summary>
    internal static class EpicSaveRules
    {
        /// <summary>How many copies of one game's save are kept.</summary>
        public const int Copies = 10;

        /// <summary>The save folder Legendary noted for this game in installed.json; null when it has none.</summary>
        public static string? SavePath(string? installedJson, string appName)
        {
            if (string.IsNullOrWhiteSpace(installedJson)) return null;
            try
            {
                using var doc = JsonDocument.Parse(installedJson);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(appName, out var game) && game.ValueKind == JsonValueKind.Object
                    && game.TryGetProperty("save_path", out var path) && path.ValueKind == JsonValueKind.String
                    && path.GetString() is { Length: > 0 } folder ? folder : null;
            }
            catch (JsonException) { return null; }
        }

        /// <summary>The copies to delete: all but the newest <see cref="Copies"/>. Their names are times, so they sort.</summary>
        public static IEnumerable<string> Outdated(IEnumerable<string> copies) =>
            copies.OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(Copies);

        /// <summary>True when <paramref name="program"/> is a file inside <paramref name="folder"/>.</summary>
        public static bool IsInside(string program, string folder)
        {
            var root = folder.Replace('/', '\\').TrimEnd('\\');
            return root.Length > 2 && program.Replace('/', '\\').StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
