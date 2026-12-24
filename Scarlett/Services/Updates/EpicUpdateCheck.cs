using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Scarlett.Services.Updates
{
    /// <summary>What Legendary's "list-installed --check-updates --csv" answers (0.21.1), and the versions in its installed.json.</summary>
    internal static class EpicUpdateCheck
    {
        /// <summary>
        /// Legendary couldn't sign in or reach Epic: it lists the games all the same, with the versions it last knew, and
        /// ends with 0. Only this line in its log tells.
        /// </summary>
        internal const string NotCheckedText = "Login failed";

        /// <summary>
        /// The games with an update, by app name. Null when the check didn't happen (no sign-in, no network) or the answer
        /// can't be read: what was found before stays then.
        /// </summary>
        public static Dictionary<string, KeptUpdate>? Read(int exitCode, string stdout, string stderr)
        {
            if (exitCode != 0 || stderr.Contains(NotCheckedText, StringComparison.OrdinalIgnoreCase)) return null;
            var rows = Csv(stdout);
            if (rows.Count == 0) return null;
            int app = rows[0].IndexOf("App name"), installed = rows[0].IndexOf("Installed version"),
                available = rows[0].IndexOf("Available version"), update = rows[0].IndexOf("Update available");
            if (app < 0 || installed < 0 || available < 0 || update < 0) return null;
            var found = new Dictionary<string, KeptUpdate>(StringComparer.OrdinalIgnoreCase);
            int last = Math.Max(Math.Max(app, installed), Math.Max(available, update));
            for (int i = 1; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Count <= last || !row[update].Equals("True", StringComparison.OrdinalIgnoreCase)) continue;
                found[row[app]] = new KeptUpdate { Installed = row[installed], Available = row[available] };
            }
            return found;
        }

        /// <summary>The installed games' versions by app name, from installed.json; DLC is left out. Empty when it can't be read.</summary>
        public static Dictionary<string, string?> InstalledVersions(string? installedJson)
        {
            var versions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(installedJson)) return versions;
            try
            {
                using var doc = JsonDocument.Parse(installedJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return versions;
                foreach (var game in doc.RootElement.EnumerateObject())
                {
                    if (game.Value.ValueKind != JsonValueKind.Object) continue;
                    if (game.Value.TryGetProperty("is_dlc", out var dlc) && dlc.ValueKind == JsonValueKind.True) continue;
                    versions[game.Name] = game.Value.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                }
            }
            catch (JsonException) { }
            return versions;
        }

        /// <summary>Comma-separated rows; a value in quotes may hold commas, line breaks and doubled quotes.</summary>
        internal static List<List<string>> Csv(string text)
        {
            var rows = new List<List<string>>();
            var row = new List<string>();
            var value = new StringBuilder();
            bool quoted = false;
            void EndRow()
            {
                if (row.Count == 0 && value.Length == 0) return; // an empty line
                row.Add(value.ToString());
                value.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c != '"') value.Append(c);
                    else if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                    else quoted = false;
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { row.Add(value.ToString()); value.Clear(); }
                else if (c == '\n') EndRow();
                else if (c != '\r') value.Append(c);
            }
            EndRow();
            return rows;
        }
    }
}
