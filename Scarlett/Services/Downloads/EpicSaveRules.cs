using System;
using System.Collections.Generic;
using System.Globalization;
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

        /// <summary>How a copy's folder is named: the time it was made.</summary>
        public const string CopyName = "yyyyMMdd-HHmmss-fff";

        /// <summary>A name from the Epic manifest that can be one folder and one argument: no path, no option.</summary>
        public static bool IsAppName(string app) =>
            app.Length > 0 && app[0] is not ('-' or '.') && app.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

        /// <summary>
        /// The copies to delete: all but the newest <see cref="Copies"/>. Only folders named as <see cref="CopyName"/> says
        /// are counted or given back, so nothing else that is there is ever deleted.
        /// </summary>
        public static IEnumerable<string> Outdated(IEnumerable<string> folders) =>
            folders.Where(f => DateTime.TryParseExact(Path.GetFileName(f), CopyName, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Skip(Copies);

        /// <summary>True when <paramref name="program"/> is a file inside <paramref name="folder"/>.</summary>
        public static bool IsInside(string program, string folder)
        {
            var root = folder.Replace('/', '\\').TrimEnd('\\');
            return root.Length > 2 && program.Replace('/', '\\').StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }
}
