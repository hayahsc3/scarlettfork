using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Steam's friend messages (IFriendMessagesService, the Web API Steam's own chat page belongs to; not documented by
    /// Valve) read into Scarlett's chat records. A field missing or of another type skips that entry. Steam gives a
    /// message no id: its second and its place in that second (ordinal) stand in. No WinRT here, so the tests can run it.
    /// </summary>
    internal static class SteamChatData
    {
        /// <summary>A SteamID64 is this plus the 32-bit account id, for a person's account.</summary>
        private const ulong PersonBase = 76561197960265728;

        public static string SteamId(uint account) => (PersonBase + account).ToString(CultureInfo.InvariantCulture);

        public static uint? Account(string? steamId) =>
            ulong.TryParse(steamId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) && id > PersonBase && id - PersonBase <= uint.MaxValue
                ? (uint)(id - PersonBase) : null;

        /// <summary>
        /// GetActiveMessageSessions: <c>{ response: { message_sessions: [{ accountid_friend, last_message, last_view, unread_message_count }] } }</c>.
        /// It carries no text and doesn't say who wrote last: unread messages mean the friend did, otherwise it counts as
        /// the player's, so it is never announced. Null when the answer can't be read.
        /// </summary>
        public static List<ChatConversation>? ParseSessions(string? json, string me)
        {
            using var doc = TryParse(json);
            if (Response(doc) is not { } response) return null;
            var list = new List<ChatConversation>();
            foreach (var s in Array(response, "message_sessions"))
            {
                if (Number(s, "accountid_friend") is not long account || account is <= 0 or > uint.MaxValue) continue;
                if (Number(s, "last_message") is not long last || Time(last) is not DateTimeOffset at) continue;
                string friend = SteamId((uint)account);
                bool unread = Number(s, "unread_message_count") is > 0;
                list.Add(new ChatConversation(FriendService.Steam, friend, friend, ServiceRead: !unread, Muted: false,
                    new ChatMessage("session:" + last.ToString(CultureInfo.InvariantCulture), unread ? friend : me, at, null, HasOther: false)));
            }
            return list;
        }

        /// <summary>
        /// GetRecentMessages: <c>{ response: { messages: [{ accountid, timestamp, message, ordinal }], more_available } }</c>,
        /// put oldest first. The continuation is the oldest message's time and ordinal ("1765200000:0"). An empty
        /// conversation is answered with an empty response. Null when the answer can't be read.
        /// </summary>
        public static ChatPage? ParseMessages(string? json)
        {
            using var doc = TryParse(json);
            if (Response(doc) is not { } response) return null;
            var messages = new List<(long Time, long Ordinal, ChatMessage Message)>();
            foreach (var m in Array(response, "messages"))
            {
                if (Number(m, "accountid") is not long account || account is <= 0 or > uint.MaxValue) continue;
                if (Number(m, "timestamp") is not long time || Time(time) is not DateTimeOffset at) continue;
                if (!m.TryGetProperty("message", out var t) || ChatJson.Text(t) is not { Length: > 0 } text) continue;
                long ordinal = Number(m, "ordinal") ?? 0;
                messages.Add((time, ordinal, new ChatMessage(FormattableString.Invariant($"{time}:{ordinal}:{account}"), SteamId((uint)account), at, text, false)));
            }
            var sorted = messages.OrderBy(m => m.Time).ThenBy(m => m.Ordinal).ToList();
            bool more = response.TryGetProperty("more_available", out var a) && a.ValueKind == JsonValueKind.True;
            return new ChatPage(sorted.Select(m => m.Message).ToList(),
                more && sorted.Count > 0 ? FormattableString.Invariant($"{sorted[0].Time}:{sorted[0].Ordinal}") : null);
        }

        /// <summary>A continuation as the request takes it: time_last and ordinal_last. Null when it isn't one.</summary>
        public static (long Time, long Ordinal)? Continuation(string? text) =>
            text?.Split(':') is [var time, var ordinal]
            && long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out long t)
            && long.TryParse(ordinal, NumberStyles.None, CultureInfo.InvariantCulture, out long o) ? (t, o) : null;

        // ── Over the live connection ────────────────────────────────────

        public static uint? Account(ulong steamId) => steamId > PersonBase && steamId - PersonBase <= uint.MaxValue ? (uint)(steamId - PersonBase) : null;

        /// <summary>
        /// https://steamcommunity.com/chat/clientjstoken: what the web chat logs on with. The token there is a one-time word,
        /// not one of Steam's readable tokens, so nothing is asked of its form. Null when Steam says nobody is signed in.
        /// </summary>
        public static SteamLogon? ParseLogon(string? json)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("logged_in", out var signedIn) || signedIn.ValueKind != JsonValueKind.True) return null;
            string Str(string name) => root.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "" : "";
            return Account(Str("steamid")) != null && Str("token") is { Length: > 0 } token && Str("account_name") is { Length: > 0 } name ? new SteamLogon(Str("steamid"), name, token) : null;
        }

        /// <summary>GetActiveMessageSessions' answer, as <see cref="ParseSessions"/> has it.</summary>
        public static List<ChatConversation> Sessions(ProtoFields answer, string me)
        {
            var list = new List<ChatConversation>();
            foreach (var s in answer.Many(1))
            {
                if (s.Number(1) is not ulong account || account is 0 or > uint.MaxValue || s.Number(2) is not ulong last || Time((long)last) is not DateTimeOffset at) continue;
                string friend = SteamId((uint)account);
                bool unread = s.Number(4) is > 0;
                list.Add(new ChatConversation(FriendService.Steam, friend, friend, ServiceRead: !unread, Muted: false,
                    new ChatMessage("session:" + last.ToString(CultureInfo.InvariantCulture), unread ? friend : me, at, null, HasOther: false)));
            }
            return list;
        }

        /// <summary>GetRecentMessages' answer, oldest first.</summary>
        public static ChatPage Messages(ProtoFields answer)
        {
            var messages = new List<(ulong Time, ulong Ordinal, ChatMessage Message)>();
            foreach (var m in answer.Many(1))
            {
                ulong time = m.Number(2) ?? 0, ordinal = m.Number(4) ?? 0;
                if (m.Number(1) is not ulong account || account is 0 or > uint.MaxValue || time > uint.MaxValue || ordinal > uint.MaxValue) continue;
                if (Message((uint)time, (uint)ordinal, (uint)account, m.Text(3), bbcode: true) is { } message) messages.Add((time, ordinal, message));
            }
            var sorted = messages.OrderBy(m => m.Time).ThenBy(m => m.Ordinal).ToList();
            return new ChatPage(sorted.Select(m => m.Message).ToList(), answer.Flag(4) && sorted.Count > 0 ? FormattableString.Invariant($"{sorted[0].Time}:{sorted[0].Ordinal}") : null);
        }

        /// <summary>A message with the id Scarlett gives it: its second, its place in that second, and who wrote it. Null when there is nothing to show.</summary>
        public static ChatMessage? Message(uint time, uint ordinal, uint account, string? text, bool bbcode)
        {
            if (account == 0 || Time(time) is not DateTimeOffset at || string.IsNullOrEmpty(text)) return null;
            var (words, other, extra) = bbcode ? Plain(text) : (text, false, ChatExtra.None);
            return words == null && !other ? null : new ChatMessage(FormattableString.Invariant($"{time}:{ordinal}:{account}"), SteamId(account), at, words, other, extra);
        }

        /// <summary>What Steam says without being asked: a message, the friend typing, or a conversation read elsewhere. Null for anything else.</summary>
        public static ChatEvent? Notice(SteamFrame frame, ulong me)
        {
            string? name = frame.Header.Text(SteamFrame.HeaderJobName);
            if (name == "FriendMessagesClient.NotifyAckMessageEcho#1") return new ChatEvent(ChatEventKind.InboxChanged);
            if (name != "FriendMessagesClient.IncomingMessage#1") return null;
            var m = frame.Fields();
            // Always the other person, also for what the player wrote on another device (a local echo).
            if (m.Number(1) is not ulong friend || Account(friend) is not uint account || Account(me) is not uint mine) return null;
            string id = friend.ToString(CultureInfo.InvariantCulture);
            bool echo = m.Flag(7);
            return m.Number(2) switch
            {
                1 => Message((uint)(m.Number(5) ?? 0), (uint)(m.Number(6) ?? 0), echo ? mine : account, m.Text(4) is { Length: > 0 } text ? text : m.Text(8), bbcode: true) is { } message
                    ? new ChatEvent(ChatEventKind.Message, id, Message: message) : null,
                2 when !echo => new ChatEvent(ChatEventKind.Typing, id),
                _ => null,
            };
        }

        // ── Steam's markup, as words ────────────────────────────────────

        /// <summary>Markup around words that only changes how they look. Not "[b]" or "[i]", which chat shows as they are written.</summary>
        private static readonly HashSet<string> Looks = new(StringComparer.OrdinalIgnoreCase) { "spoiler", "code", "pre", "quote", "filteredurl" };
        /// <summary>Cards made of a link.</summary>
        private static readonly HashSet<string> Cards = new(StringComparer.OrdinalIgnoreCase) { "og", "youtube", "tweet", "oembed", "steamstore", "publishedfile", "broadcast", "inviteurl" };

        private static ChatExtra? ExtraOf(string tag) => tag.ToLowerInvariant() switch
        {
            "img" => ChatExtra.Picture,
            "video" => ChatExtra.Clip,
            "sticker" => ChatExtra.Sticker,
            "invite" or "gameinvite" or "lobbyinvite" or "broadcastinvite" or "playtestinvite" => ChatExtra.Game,
            "roomeffect" or "econitem" or "tradeoffer" or "tradeofferlink" or "broadcastviewrequest" => ChatExtra.None,
            _ => null,
        };

        /// <summary>
        /// A message's words without Steam's markup: links with their real address, emoticons as ":name:", and pictures,
        /// stickers and invites only named. Nothing is loaded or opened. Markup not known here stays as it is written.
        /// </summary>
        public static (string? Text, bool Other, ChatExtra Extra) Plain(string text)
        {
            var words = new System.Text.StringBuilder();
            bool other = false;
            var extra = ChatExtra.None;
            var around = new List<string>(); // opened and still to be closed
            for (int i = 0; i < text.Length;)
            {
                if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == '[')
                {
                    words.Append('[');
                    i += 2;
                    continue;
                }
                if (text[i] != '[' || Tag(text, i) is not var (closing, name, value, end))
                {
                    words.Append(text[i++]);
                    continue;
                }
                bool link = name.Equals("url", StringComparison.OrdinalIgnoreCase), emoticon = name.Equals("emoticon", StringComparison.OrdinalIgnoreCase);
                int close = closing ? -1 : text.IndexOf("[/" + name + "]", end, StringComparison.OrdinalIgnoreCase);
                if (closing || Looks.Contains(name))
                {
                    // Markup only as a pair: alone it is something the friend wrote.
                    int opened = around.FindLastIndex(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (closing ? opened >= 0 : close >= 0)
                    {
                        if (closing) around.RemoveAt(opened);
                        else around.Add(name);
                        i = end;
                    }
                    else words.Append(text[i++]);
                    continue;
                }
                string inside = close < 0 ? "" : text[end..close];
                int after = close < 0 ? end : close + name.Length + 3;
                if (link)
                {
                    string said = Plain(inside).Text ?? "", address = value.Length > 0 ? value : said;
                    // A link may say one address and lead to another: both are shown.
                    words.Append(said.Length == 0 || said == address ? address : $"{said} ({address})");
                }
                else if (emoticon) words.Append(':').Append(inside).Append(':');
                else if (Cards.Contains(name))
                {
                    if ((Address(value) ?? Address(inside)) is { } to) words.Append(to);
                    else other = true; // only a number, say: that there is something, not nothing at all
                }
                else if (ExtraOf(name) is { } kind)
                {
                    if (!other) extra = kind;
                    other = true;
                }
                else
                {
                    words.Append(text[i++]);
                    continue;
                }
                i = after;
            }
            string plain = words.ToString().Trim();
            return (plain.Length > 0 ? plain : null, other, extra);
        }

        /// <summary>"[name]", "[name=value]", "[name a=b]" or "[/name]" at this place, with where it ends; null when it isn't one.</summary>
        private static (bool Closing, string Name, string Value, int End)? Tag(string text, int at)
        {
            int end = text.IndexOf(']', at);
            if (end < 0) return null;
            string inside = text[(at + 1)..end];
            bool closing = inside.StartsWith('/');
            if (closing) inside = inside[1..];
            int cut = inside.IndexOfAny(['=', ' ']);
            string name = cut < 0 ? inside : inside[..cut];
            if (name.Length is 0 or > 24 || !name.All(char.IsAsciiLetterOrDigit)) return null;
            return (closing, name, cut < 0 ? "" : inside[(cut + 1)..].Trim().Trim('"'), end + 1);
        }

        private static string? Address(string text)
        {
            int start = text.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
            if (start < 0) start = text.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
            if (start < 0) return null;
            int end = text.IndexOfAny(['"', ' ', '[', '\n'], start);
            return end < 0 ? text[start..] : text[start..end];
        }

        private static JsonDocument? TryParse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonDocument.Parse(json); }
            catch (JsonException) { return null; }
        }

        private static JsonElement? Response(JsonDocument? doc) =>
            doc?.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("response", out var r) && r.ValueKind == JsonValueKind.Object ? r : null;

        private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
            e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : Enumerable.Empty<JsonElement>();

        /// <summary>A number, which Steam writes as a string when it is 64-bit.</summary>
        private static long? Number(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? null : v.ValueKind switch
        {
            JsonValueKind.Number when v.TryGetInt64(out long n) => n,
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long s) => s,
            _ => null,
        };

        /// <summary>A Unix time in seconds; null for none (0) or one no calendar has.</summary>
        private static DateTimeOffset? Time(long seconds) => seconds is > 0 and < 253402300800 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
    }
}
