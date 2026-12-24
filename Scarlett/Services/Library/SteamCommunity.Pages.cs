using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Library
{
    /// <summary>Reading Steam's answers, pages and list of accounts, in a file of its own so it can be tested without Windows.</summary>
    internal static partial class SteamCommunity
    {
        internal sealed record Friend(string Id, string Name, string Status, string? Game, string? Avatar = null)
        {
            public bool Online => Status != "Offline";
        }

        /// <summary>The games in a GetOwnedGames answer, or null when it has no list (which isn't the same as owning none).</summary>
        internal static List<(string AppId, string Name)>? ParseOwnedGames(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("games", out var games)) return null;
            var list = new List<(string, string)>();
            foreach (var g in games.EnumerateArray())
                if (g.TryGetProperty("appid", out var id) && g.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                    list.Add((id.GetInt64().ToString(), n));
            return list;
        }

        /// <summary>
        /// The account loginusers.vdf says Steam used last (the only one, when there is one); null when it doesn't say.
        /// False when the text has no list of accounts, as when Steam is writing the file.
        /// </summary>
        internal static bool TryLocalUser(string loginUsers, out string? userId)
        {
            userId = null;
            var users = VdfNode.Parse(loginUsers).Child("users");
            var accounts = users?.Children.Where(pair => pair.Key.Length == 17 && pair.Key.All(char.IsAsciiDigit)).ToArray();
            if (accounts == null) return false;
            userId = accounts.Length == 1 ? accounts[0].Key : accounts.FirstOrDefault(pair => pair.Value.Get("MostRecent") == "1").Key;
            return true;
        }

        private static readonly Regex Cards = new(@"class=""selectable friend_block_v2 persona (?<status>[^""]*)""[^>]*\bdata-steamid=""(?<id>\d{17})""[^>]*>", RegexOptions.Compiled);
        private static readonly Regex Name = new(@"class=""friend_block_content""\s*>(?<text>[^<]+)", RegexOptions.Compiled);
        private static readonly Regex Avatar = new(@"class=""player_avatar[^""]*""\s*>\s*<img src=""(?<text>https://[^""]+)""", RegexOptions.Compiled);
        private static readonly Regex Game = new(@"class=""friend_game_link""\s*>(?<text>[^<]+)", RegexOptions.Compiled);

        /// <summary>The friends on a Steam Community friends page; null when it isn't one (a sign-in page, a private profile).</summary>
        internal static IReadOnlyList<Friend>? ParseFriends(string html)
        {
            var cards = Cards.Matches(html);
            if (cards.Count == 0) return html.Contains("id=\"search_results\"", StringComparison.Ordinal) ? Array.Empty<Friend>() : null;
            var friends = new List<Friend>();
            for (int i = 0; i < cards.Count; i++)
            {
                var card = cards[i];
                int start = card.Index + card.Length;
                int end = i + 1 < cards.Count ? cards[i + 1].Index : html.Length;
                var details = html[start..end];
                string? name = Text(Name, details);
                if (name == null) continue;
                string? game = Text(Game, details);
                string status = card.Groups["status"].Value.Trim() switch
                {
                    "in-game" => game == null ? "In game" : "Playing " + game,
                    "online" => "Online",
                    "offline" => "Offline",
                    _ => "Status unavailable",
                };
                // The page links the 64 px picture; Steam serves the same image at 184 px as _full.
                string? avatar = Text(Avatar, details)?.Replace("_medium.jpg", "_full.jpg", StringComparison.Ordinal);
                friends.Add(new Friend(card.Groups["id"].Value, name, status, game, avatar));
            }
            return friends;
        }

        private static string? Text(Regex pattern, string content)
        {
            var value = WebUtility.HtmlDecode(pattern.Match(content).Groups["text"].Value).Trim();
            return value.Length > 0 ? value : null;
        }
    }
}
