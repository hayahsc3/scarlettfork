using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Xbox Live messaging's answers (xblmessaging.xboxlive.com, contract 1) read into Scarlett's chat records, and the
    /// body of a message to send. Defensive throughout: a field missing or of another type skips that conversation or
    /// message rather than failing the whole answer. Only one-to-one conversations are kept (groups aren't shown yet);
    /// deleted messages are dropped. No WinRT here, so the tests can run it.
    /// </summary>
    internal static class XboxMessageData
    {
        /// <summary>
        /// The Primary inbox: <c>{ conversations: [{ type, conversationId, participants, isRead, muted, folder, lastMessage }] }</c>.
        /// <paramref name="me"/> is the signed-in player's XUID; without it, the last message's owner stands in. Null
        /// when the answer isn't a JSON object at all.
        /// </summary>
        public static List<ChatConversation>? ParseInbox(string json, string? me)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
            var list = new List<ChatConversation>();
            if (!root.TryGetProperty("conversations", out var conversations) || conversations.ValueKind != JsonValueKind.Array) return list;
            foreach (var c in conversations.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                // Groups, and anything that isn't a conversation with one person, aren't shown yet.
                if (Str(c, "type") is string type && !type.Equals("OneToOne", StringComparison.OrdinalIgnoreCase)) continue;
                // Secondary holds message requests from people who aren't friends: not counted.
                if (Str(c, "folder") is string folder && !folder.Equals("Primary", StringComparison.OrdinalIgnoreCase)) continue;
                var participants = new List<string>();
                if (c.TryGetProperty("participants", out var people) && people.ValueKind == JsonValueKind.Array)
                    foreach (var p in people.EnumerateArray())
                        if (IdOf(p) is string id && !participants.Contains(id)) participants.Add(id);
                if (participants.Count > 2) continue;

                JsonElement lastElement = default;
                bool hasLast = c.TryGetProperty("lastMessage", out lastElement) && lastElement.ValueKind == JsonValueKind.Object;
                var last = hasLast ? ParseMessage(lastElement) : null;
                string? self = me ?? (hasLast ? Id(lastElement, "owner") : null);
                string? friend = participants.FirstOrDefault(p => p != self);
                if (friend == null && participants.Count == 0 && last != null && self != null && last.SenderId != self) friend = last.SenderId;
                if (friend == null || friend == self) continue;

                list.Add(new ChatConversation(FriendService.Xbox, friend, Id(c, "conversationId") ?? friend,
                    ServiceRead: Bool(c, "isRead") ?? true, Muted: Bool(c, "muted") ?? false, last));
            }
            return list;
        }

        /// <summary>
        /// A conversation: <c>{ messages: [...], continuationToken }</c>, put oldest first. Null when the answer isn't a
        /// JSON object at all.
        /// </summary>
        public static ChatPage? ParseConversation(string json)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
            var messages = new List<(ChatMessage Message, int Order)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("messages", out var array) && array.ValueKind == JsonValueKind.Array)
            {
                int order = 0;
                foreach (var m in array.EnumerateArray())
                {
                    order++;
                    if (ParseMessage(m) is { } message && seen.Add(message.Id)) messages.Add((message, order));
                }
            }
            // The service lists the newest first; the same time keeps the service's order, reversed.
            var sorted = messages.OrderBy(m => m.Message.At).ThenByDescending(m => m.Order).Select(m => m.Message).ToList();
            return new ChatPage(sorted, Str(root, "continuationToken"));
        }

        /// <summary>
        /// One message: <c>{ messageId, sender, timestamp, isDeleted, contentPayload: { content: { parts: [{ contentType, text }] } } }</c>.
        /// Null for a deleted message, one without an id, sender or time, and one with nothing to show (no parts at all,
        /// as for the service's own notices).
        /// </summary>
        public static ChatMessage? ParseMessage(JsonElement m)
        {
            if (m.ValueKind != JsonValueKind.Object || Bool(m, "isDeleted") == true) return null;
            if (Id(m, "messageId") is not string id || Id(m, "sender") is not string sender) return null;
            if ((Time(m, "timestamp") ?? Time(m, "lastUpdateTimestamp")) is not DateTimeOffset at) return null;
            if (Parts(m) is not { } parts) return null;

            var text = new StringBuilder();
            bool other = false;
            var extra = ChatExtra.None;
            foreach (var part in parts)
            {
                if (part.ValueKind != JsonValueKind.Object) { other = true; continue; }
                string kind = Str(part, "contentType")?.ToLowerInvariant() ?? "";
                // A link is its address, a mention its words: both are read as text.
                if (kind is "text" or "directmention" || (kind == "weblink" && Str(part, "text") != null))
                {
                    if (part.TryGetProperty("text", out var t) && ChatJson.Text(t) is { Length: > 0 } s)
                    {
                        if (text.Length > 0) text.Append('\n');
                        text.Append(s);
                    }
                }
                else
                {
                    other = true;
                    if (extra == ChatExtra.None) extra = ExtraOf(kind);
                }
            }
            if (text.Length == 0 && !other) return null;
            return new ChatMessage(id, sender, at, text.Length > 0 ? text.ToString() : null, other, extra);
        }

        private static ChatExtra ExtraOf(string kind) => kind switch
        {
            "image" => ChatExtra.Picture,
            "feeditem" => ChatExtra.Clip,
            "voice" => ChatExtra.Voice,
            "title" => ChatExtra.Game,
            _ => ChatExtra.None,
        };

        /// <summary>The longest message the outbox takes.</summary>
        public const int MaxLength = 250;

        /// <summary>
        /// The body of a text message for the outbox, as Microsoft documents it:
        /// <c>{"header":{"recipients":[{"xuid":123}]},"messageText":"…"}</c>. The friend's id is a number there.
        /// </summary>
        public static string SendBody(string xuid, string text)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartObject("header");
                w.WriteStartArray("recipients");
                w.WriteStartObject();
                w.WriteNumber("xuid", ulong.Parse(xuid, NumberStyles.None, CultureInfo.InvariantCulture));
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteString("messageText", text);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>The id Xbox Live gave a message it took; null when the answer has none, as the outbox's doesn't.</summary>
        public static string? SentId(string? json)
        {
            using var doc = TryParse(json ?? "");
            return doc == null ? null : Id(doc.RootElement, "messageId");
        }

        /// <summary>
        /// For the log: whether a conversation as Xbox Live gave it has a message it took, and what could keep it from being
        /// shown (another conversation, an entry that isn't read, a mark that hides older ones, an old page). Only yes, no,
        /// counts, ages, how long the ids are, and older or newer: never an id, a name or a text.
        /// </summary>
        public static string SentCheck(string json, string? messageId, string? conversationId, string? me, DateTimeOffset now, out bool found)
        {
            found = false;
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root) return "not readable";
            string? read = Id(root, "conversationId");
            string same = conversationId == null || read == null ? "unknown" : conversationId.Equals(read, StringComparison.OrdinalIgnoreCase) ? "yes" : "no";
            var messages = root.TryGetProperty("messages", out var array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().ToList() : new();
            var ids = messages.Select(m => Id(m, "messageId")).ToList();
            int at = messageId == null ? -1 : ids.IndexOf(messageId);
            string listed = messageId == null ? "unknown" : at < 0 ? "no" : Bool(messages[at], "isDeleted") == true ? "yes, as deleted" : ParseMessage(messages[at]) == null ? "yes, but it can't be read" : "yes";
            found = at >= 0;
            var newest = messages.OrderBy(m => Time(m, "timestamp")).LastOrDefault(m => Time(m, "timestamp") != null);
            string last = newest.ValueKind != JsonValueKind.Object ? "none"
                : $"{Against(Id(newest, "messageId"))}, from {(me == null ? "unknown" : Id(newest, "sender") == me ? "the player" : "the friend")}, {Math.Round((now - Time(newest, "timestamp")!.Value).TotalMinutes, 1).ToString(CultureInfo.InvariantCulture)} min old, id {Kind(Id(newest, "messageId"))}";
            string folder = Str(root, "folder")?.ToLowerInvariant() switch { "primary" => "primary", "secondary" => "secondary", "unspecified" => "unspecified", null => "none", _ => "other" };
            return $"listed {listed}, same conversation {same}, {messages.Count} messages, newest {last}, id given {Kind(messageId)}"
                + $", delete mark {Against(Id(root, "deleteHorizon"))}, folder {folder}, more pages {(Str(root, "continuationToken") != null ? "yes" : "no")}";

            static string Kind(string? id) => id == null ? "missing" : $"{id.Length} {(id.All(char.IsAsciiDigit) ? "digits" : "characters")}";

            // Ids grow with time. Too long for a double, so compared as whole numbers.
            string Against(string? id) => !ulong.TryParse(id, out ulong other) || !ulong.TryParse(messageId, out ulong given) ? "unknown"
                : other == given ? "is it" : other < given ? "older" : "newer";
        }

        /// <summary>
        /// An answer for the log: its fields' names and kinds, with the value only of yes/no ones and of a number that is a
        /// code ("{messageId: string, nudgeUser: false}"), and a list by its length and its first entry's fields. Never a
        /// text: it could be the message or a name. Nor a field's name that could be an id (an answer keyed by account).
        /// </summary>
        public static string Shape(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return "empty";
            using var doc = TryParse(json);
            return doc == null ? $"not JSON ({json.Length} characters)" : Shape(doc.RootElement, "", 0);
        }

        private static string Shape(JsonElement e, string name, int depth) => e.ValueKind switch
        {
            JsonValueKind.Object when depth < 4 => "{" + string.Join(", ", e.EnumerateObject().Take(20).Select(p => $"{FieldName(p.Name)}: {Shape(p.Value, p.Name, depth + 1)}")) + "}",
            JsonValueKind.Array when depth < 4 && e.GetArrayLength() > 0 && e[0].ValueKind == JsonValueKind.Object => $"[{e.GetArrayLength()} of {Shape(e[0], "", depth + 1)}]",
            JsonValueKind.Array => $"[{e.GetArrayLength()}]",
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            JsonValueKind.Number when name.Contains("code", StringComparison.OrdinalIgnoreCase) => e.GetRawText(),
            JsonValueKind.Number => "number",
            JsonValueKind.String => "string",
            _ => "object",
        };

        /// <summary>A field's name as services write them ("last_message", "steamid1"); "?" for anything longer or with more digits.</summary>
        private static string FieldName(string name) =>
            name.Length is > 0 and <= 30 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '$') && name.Count(char.IsAsciiDigit) <= 2 ? name : "?";

        /// <summary>An Xbox user id as a URL path part takes it: digits only.</summary>
        public static bool IsXuid(string? id) => !string.IsNullOrEmpty(id) && id.Length <= 20 && id.All(char.IsAsciiDigit);

        // ── Parts ──────────────────────────────────────────────────────

        /// <summary>contentPayload.content.parts (or contentPayload.parts), with a payload sent as a JSON string read too.</summary>
        private static List<JsonElement>? Parts(JsonElement m)
        {
            if (!m.TryGetProperty("contentPayload", out var payload)) return null;
            if (payload.ValueKind == JsonValueKind.String)
            {
                using var inner = TryParse(ChatJson.Text(payload) ?? "");
                if (inner == null) return null;
                // Cloned, so they outlive the inner document.
                return PartsOf(inner.RootElement)?.Select(p => p.Clone()).ToList();
            }
            return PartsOf(payload);
        }

        private static List<JsonElement>? PartsOf(JsonElement payload)
        {
            if (payload.ValueKind != JsonValueKind.Object) return null;
            var holder = payload.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object ? content : payload;
            return holder.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array ? parts.EnumerateArray().ToList() : null;
        }

        private static JsonDocument? TryParse(string json)
        {
            try { return JsonDocument.Parse(json); }
            catch (JsonException) { return null; }
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && ChatJson.Text(v) is { Length: > 0 } s ? s : null;

        /// <summary>An id that may come as a string or a number (XUIDs are 64-bit numbers).</summary>
        private static string? Id(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? IdOf(v) : null;

        private static string? IdOf(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.String when ChatJson.Text(v) is { Length: > 0 } s => s,
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };

        private static bool? Bool(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        private static DateTimeOffset? Time(JsonElement e, string name) =>
            Str(e, name) is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
    }
}
