using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// The key a player's Epic messages are signed with: Epic only shows messages signed by a key it has registered for the
    /// account. <see cref="Seed"/> is the private half and never leaves the device; <see cref="Certificate"/> is Epic's word
    /// that the public half is the player's, and goes with each message.
    /// </summary>
    internal sealed record EpicChatKey(string Account, byte[] Seed, DateTimeOffset Made, string Certificate)
    {
        /// <summary>Epic's certificate lasts 60 days and messages 30: replaced at half its life, one is good for as long as the message is kept.</summary>
        public static readonly TimeSpan Life = TimeSpan.FromDays(30);

        public bool Usable(string account, DateTimeOffset now) => Account == account && now - Made < Life && Made - now < TimeSpan.FromDays(1);

        public string Save() => string.Join('|', Account, Convert.ToBase64String(Seed), Made.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), Certificate);

        public static EpicChatKey? Load(string? saved)
        {
            if (saved?.Split('|') is not [{ Length: > 0 } account, var seed, var made, { Length: > 0 } certificate]
                || !long.TryParse(made, NumberStyles.None, CultureInfo.InvariantCulture, out long at) || at > 253402300799) return null;
            try { return Convert.FromBase64String(seed) is { Length: 32 } bytes ? new(account, bytes, DateTimeOffset.FromUnixTimeSeconds(at), certificate) : null; }
            catch (FormatException) { return null; }
        }

        // Never its private half, wherever a record would print itself.
        public override string ToString() => "an Epic chat key";
    }

    /// <summary>
    /// The signing key kept on this device, and a new one when a message needs it. Epic takes none back, so as few as can be
    /// are registered: the private half is stored before Epic is asked, and an answer that got lost is asked for again with
    /// the same one. At most one new key a day, whatever goes wrong.
    /// </summary>
    /// <param name="read">What is stored under a name, once that is known. Not known isn't none: another key is only made where there is none.</param>
    /// <param name="set">Stores a value, or removes it for null, in the order asked; false when it couldn't. It counts for reading at once.</param>
    /// <param name="wait">Waits this long; only the tests use another.</param>
    // Everything here runs on the thread of whoever asks (the UI's): only the storing itself is elsewhere.
    internal sealed class EpicChatKeys(Func<string, Task<Secret>> read, Func<string, string?, Task<bool>> set, Action<string> log, Func<TimeSpan, Task>? wait = null)
    {
        internal const string Key = "EpicChatKey", Next = "EpicChatKeyNext";
        /// <summary>In place of the certificate until there is one, and as long: storage that can't hold it says so before Epic is asked.</summary>
        private static readonly string None = new('-', 800);
        /// <summary>A message waits no longer than this for its key to be stored; then it isn't sent.</summary>
        private static readonly TimeSpan StorePatience = TimeSpan.FromSeconds(15);

        private readonly SemaphoreSlim _one = new(1, 1);
        /// <summary>One that isn't stored yet, or couldn't be: used until it is, or Scarlett closes.</summary>
        private EpicChatKey? _unsaved;
        /// <summary>The next key on its way to Windows: it reads as stored already, but may still be refused.</summary>
        private Task<bool>? _storing;
        private volatile int _forgotten;

        /// <summary>How often what is kept was deleted: noted as the player presses send, so that turning chat off counts from then on.</summary>
        public int Forgotten => _forgotten;

        /// <summary>Deletes what is kept. False when it couldn't be.</summary>
        public async Task<bool> ForgetAsync()
        {
            _unsaved = null;
            _storing = null;
            _forgotten++;
            // Both asked for now, so that nothing stored from here on is what they delete.
            Task<bool> key = set(Key, null), next = set(Next, null);
            return await key & await next;
        }

        /// <summary>The account's key, for a message being sent now; null when there is none to use, and nothing is sent.</summary>
        /// <param name="register">Asks Epic to certify the key with this private half (only its public half is sent), and gives the certificate.</param>
        /// <param name="before"><see cref="Forgotten"/> when the message was sent off: with chat turned off since, also if it is on again,
        /// nothing is asked of Epic or stored, and there is no key.</param>
        public async Task<EpicChatKey?> ForAsync(string me, Func<byte[], Task<string>> register, Func<DateTimeOffset> now, int before)
        {
            await _one.WaitAsync();
            try
            {
                if (before != _forgotten) return null; // and again after everything waited for below
                var kept = _unsaved;
                if (kept?.Usable(me, now()) == true) return kept;
                if (kept == null)
                {
                    var stored = await read(Key);
                    if (before != _forgotten) return null;
                    if (stored.State == SecretState.NotKnown) return Unread();
                    kept = EpicChatKey.Load(stored.Value);
                    if (kept?.Usable(me, now()) == true) return kept;
                }
                var waiting = await read(Next);
                if (before != _forgotten) return null;
                if (waiting.State == SecretState.NotKnown) return Unread();
                var next = EpicChatKey.Load(waiting.Value);
                // Past half its life, but its certificate still holds.
                var old = kept != null && kept.Account == me && now() - kept.Made < TimeSpan.FromDays(55) && kept.Made - now() < TimeSpan.FromDays(1) ? kept : null;
                if (next == null || next.Account != me || now() - next.Made >= TimeSpan.FromDays(1) || next.Made - now() >= TimeSpan.FromDays(1))
                {
                    next = new EpicChatKey(me, RandomNumberGenerator.GetBytes(32), now(), None);
                    _storing = set(Next, next.Save());
                }
                // Stored for certain, not only on its way, before Epic is asked; also one an earlier message gave up waiting for.
                if (_storing is { } storing)
                {
                    bool ended = await Task.WhenAny(storing, (wait ?? Task.Delay)(StorePatience)) == storing;
                    if (before != _forgotten) return null;
                    if (ended) _storing = null;
                    if (!ended || !await storing)
                    {
                        log("a new signing key couldn't be stored, so Epic wasn't asked for one");
                        return old;
                    }
                    // Windows may have refused to delete the one from before in the meantime: then no other is needed.
                    var stored = await read(Key);
                    if (before != _forgotten) return null;
                    if (stored.State == SecretState.NotKnown) return Unread();
                    if (EpicChatKey.Load(stored.Value) is { } again && again.Usable(me, now())) return again;
                }
                string certificate;
                try { certificate = await register(next.Seed); }
                catch (Exception ex) when (ex is not ChatRefusedException)
                {
                    log($"signing key not registered ({ex.GetType().Name})");
                    return before == _forgotten ? old : null;
                }
                if (before != _forgotten) return null;
                var made = next with { Made = now(), Certificate = certificate };
                _unsaved = made;
                log("a signing key was registered for this device");
                _ = StoreAsync(made, before);
                return made;
            }
            finally { _one.Release(); }

            EpicChatKey? Unread()
            {
                // There may be one: another isn't registered for that.
                log("the signing key couldn't be read, nothing sent");
                return null;
            }
        }

        /// <summary>The message needn't wait for this: its private half is stored already, and the key is used from here meanwhile.</summary>
        private async Task StoreAsync(EpicChatKey made, int before)
        {
            if (!await set(Key, made.Save()) || before != _forgotten) return;
            if (_unsaved == made) _unsaved = null;
            await set(Next, null);
        }
    }

    /// <summary>
    /// Epic's chat answers read into Scarlett's records, and its messages signed and checked. Written from public
    /// descriptions; Epic documents none of it. No WinRT here, so the tests can run it.
    /// </summary>
    internal static class EpicChatData
    {
        /// <summary>An Epic account's id: 32 hexadecimal digits. It goes in addresses, so nothing else does.</summary>
        public static bool IsAccount(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigit);

        // ── Signing ─────────────────────────────────────────────────────

        public static byte[] PublicKey(byte[] seed) => new Ed25519PrivateKeyParameters(seed).GeneratePublicKey().GetEncoded();

        /// <summary>The message as Epic's own chat writes it. Without a conversation yet, that field is left out.</summary>
        public static string Body(string id, string me, string? conversation, string text, DateTimeOffset now)
        {
            using var to = new MemoryStream();
            using (var json = new Utf8JsonWriter(to, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                json.WriteStartObject();
                json.WriteString("mid", id);
                json.WriteString("sid", me);
                if (conversation != null) json.WriteString("rid", conversation);
                json.WriteString("msg", text);
                json.WriteNumber("tst", now.ToUnixTimeMilliseconds());
                json.WriteNumber("seq", 1);
                json.WriteBoolean("rec", false);
                json.WriteStartArray("mts");
                json.WriteEndArray();
                json.WriteString("cty", "Persistent");
                json.WriteEndObject();
            }
            return Convert.ToBase64String(to.ToArray());
        }

        /// <summary>What is signed: the body as it is sent, and one zero byte.</summary>
        private static byte[] Signed(string body) => [.. Encoding.ASCII.GetBytes(body), 0];

        public static string Sign(string body, byte[] seed)
        {
            var signer = new Ed25519Signer();
            signer.Init(true, new Ed25519PrivateKeyParameters(seed));
            var data = Signed(body);
            signer.BlockUpdate(data, 0, data.Length);
            return Convert.ToBase64String(signer.GenerateSignature());
        }

        private static bool Verified(byte[] data, byte[] signature, byte[] key)
        {
            if (signature.Length != 64 || key.Length != 32) return false;
            var signer = new Ed25519Signer();
            try { signer.Init(false, new Ed25519PublicKeyParameters(key)); }
            catch (ArgumentException) { return false; }
            signer.BlockUpdate(data, 0, data.Length);
            return signer.VerifySignature(signature);
        }

        public static string SendBody(string body, string signature, string certificate)
        {
            using var to = new MemoryStream();
            using (var json = new Utf8JsonWriter(to))
            {
                json.WriteStartObject();
                json.WriteStartObject("message");
                json.WriteString("body", body);
                json.WriteEndObject();
                json.WriteStartObject("metadata");
                json.WriteString("Sig", signature);
                json.WriteString("Pub", certificate);
                json.WriteString("TmV", "2");
                json.WriteEndObject();
                json.WriteEndObject();
            }
            return Encoding.UTF8.GetString(to.ToArray());
        }

        /// <summary>The keys Epic certifies with, by their names (GET …/publickey/signing).</summary>
        public static Dictionary<string, byte[]> SigningKeys(string? json)
        {
            var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            using var doc = TryParse(json);
            if (doc != null)
                foreach (var k in Array(doc.RootElement, "keys"))
                    if (Str(k, "crv") == "Ed25519" && Str(k, "kid") is { } kid && Bytes(Str(k, "x")) is { Length: 32 } x) keys[kid] = x;
            return keys;
        }

        /// <summary>Epic's word on whose key it is: the public key, when it is signed by Epic, for this account, and not run out. Null otherwise.</summary>
        public static byte[]? Certified(string? certificate, string account, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            if (certificate?.Split('.') is not [var header, var claims, var signature] || Bytes(claims) is not { } said || Bytes(signature) is not { } signed) return null;
            using var doc = TryParse(Encoding.UTF8.GetString(said));
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root) return null;
            if (Str(root, "kid") is not { } kid || !epic.TryGetValue(kid, out var by) || !Verified(Encoding.ASCII.GetBytes(header + "." + claims), signed, by)) return null;
            if (Str(root, "account_id") != account || Time(Str(root, "expiration")) is not { } until || until <= now) return null;
            return Bytes(Str(root, "key")) is { Length: 32 } key ? key : null;
        }

        /// <summary>
        /// The text of a message, when it really is the sender's: signed by a key Epic certifies for them, for this
        /// conversation. Null otherwise; Epic's own chat shows nothing of those either.
        /// </summary>
        public static string? Checked(string? body, string? signature, string? certificate, string sender, string? conversation, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            if (body == null || Bytes(signature) is not { } signed || Certified(certificate, sender, epic, now) is not { } key || !Verified(Signed(body), signed, key)) return null;
            if (Bytes(body) is not { } said) return null;
            using var doc = TryParse(Encoding.UTF8.GetString(said));
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || Str(root, "sid") != sender) return null;
            if (Str(root, "rid") is { } about && conversation != null && about != conversation) return null;
            return Str(root, "msg") is { Length: > 0 } text ? text : null;
        }

        /// <summary>The certificate in the answer to registering a key; null when it isn't one for this account and key.</summary>
        public static string? Registered(string? json, string account, byte[] publicKey, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            using var doc = TryParse(json);
            return doc?.RootElement is { } root && Str(root, "jwt") is { } jwt && Certified(jwt, account, epic, now) is { } key && key.AsSpan().SequenceEqual(publicKey) ? jwt : null;
        }

        // ── Reading ─────────────────────────────────────────────────────

        /// <summary>
        /// Whether Epic's settings let this account use text chat. Null when the answer doesn't say; then it isn't used either.
        /// A parent or the player may have turned it off, which Scarlett neither changes nor works around.
        /// </summary>
        public static bool? MayChat(string? json)
        {
            using var doc = TryParse(json);
            return doc == null ? null : Look(doc.RootElement, 0);

            static bool? Look(JsonElement e, int depth)
            {
                if (depth > 6) return null;
                bool? found = null;
                if (e.ValueKind == JsonValueKind.Object)
                {
                    if (Str(e, "effectiveValue") is { } value && (Str(e, "settingName") ?? "text") == "text")
                        return e.TryGetProperty("allowed", out var allowed) && allowed.ValueKind == JsonValueKind.False ? false
                            : value switch { "nobody" => false, "friends" or "friends-and-teammates" or "friends-team-connections" or "everybody" => true, _ => null };
                    foreach (var p in e.EnumerateObject()) if (Look(p.Value, depth + 1) is { } said) found = found == false ? false : said;
                }
                else if (e.ValueKind == JsonValueKind.Array)
                    foreach (var i in e.EnumerateArray()) if (Look(i, depth + 1) is { } said) found = found == false ? false : said;
                return found;
            }
        }

        /// <summary>The player's conversations with one other person. Null when the answer can't be read.</summary>
        public static List<ChatConversation>? Conversations(string? json, string me, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("conversations", out var all) || all.ValueKind != JsonValueKind.Array) return null;
            var list = new List<ChatConversation>();
            foreach (var c in Array(root, "conversations"))
            {
                if (Str(c, "type") != "dm" || Str(c, "conversationId") is not { Length: > 0 } id || !c.TryGetProperty("members", out var m) || m.ValueKind != JsonValueKind.Array) continue;
                var members = m.EnumerateArray().Select(ChatJson.Text).ToList();
                if (members.Count != 2 || !members.Contains(me) || members.FirstOrDefault(x => x != me) is not { } friend || !IsAccount(friend)) continue;
                var last = c.TryGetProperty("lastMessage", out var l) && l.ValueKind == JsonValueKind.Object ? Entry(l, id, epic, now) : null;
                bool unread = c.TryGetProperty("unreadCount", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int count) && count > 0;
                list.Add(new ChatConversation(FriendService.Epic, friend, id, ServiceRead: !unread, Muted: false, last));
            }
            return list;
        }

        /// <summary>The conversation's id in the answer to looking one up; null when there is none yet, which Epic answers without one.</summary>
        public static string? ConversationId(string? json)
        {
            using var doc = TryParse(json);
            return doc?.RootElement is { } root && Str(root, "conversationId") is { Length: > 0 } id ? id : null;
        }

        /// <summary>A page of a conversation, oldest first, and how many of its messages weren't really the sender's. Null when the answer can't be read.</summary>
        public static (ChatPage Page, int Dropped)? Messages(string? json, string conversation, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("page", out var page) || page.ValueKind != JsonValueKind.Array) return null;
            var messages = new List<ChatMessage>();
            int dropped = 0;
            string? oldest = null;
            foreach (var e in Array(root, "page"))
            {
                oldest = Str(e, "msgId") ?? oldest;
                if (Str(e, "type") != "social.chat.v1.NEW_MESSAGE") continue; // a note of the service's own
                if (Entry(e, conversation, epic, now) is { } message) messages.Add(message);
                else dropped++;
            }
            messages.Reverse();
            bool more = root.TryGetProperty("hasNextPage", out var next) && next.ValueKind == JsonValueKind.True;
            return (new ChatPage(messages.OrderBy(m => m.At).ToList(), more ? oldest : null), dropped);
        }

        private static ChatMessage? Entry(JsonElement e, string conversation, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            string? body = e.TryGetProperty("message", out var m) ? Str(m, "body") : null;
            return One(e, body, conversation, epic, now);
        }

        /// <summary>The time is the service's: the one in the message is whatever its sender's device wrote.</summary>
        private static ChatMessage? One(JsonElement e, string? body, string conversation, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            if (Str(e, "msgId") is not { Length: > 0 } id || Str(e, "senderId") is not { } sender || Time(Str(e, "createdAt")) is not { } at || !e.TryGetProperty("metadata", out var meta)) return null;
            return Checked(body, Str(meta, "Sig"), Str(meta, "Pub"), sender, conversation, epic, now) is { } text ? new ChatMessage(id, sender, at, text, false) : null;
        }

        /// <summary>The answer to sending: where the message is now. Null when it doesn't say.</summary>
        public static (string Conversation, string Id, DateTimeOffset At)? Sent(string? json)
        {
            using var doc = TryParse(json);
            return doc?.RootElement is { } root && Str(root, "conversationId") is { Length: > 0 } c && Str(root, "msgId") is { Length: > 0 } id && Time(Str(root, "createdAt")) is { } at ? (c, id, at) : null;
        }

        internal const string NoCode = "no code";

        /// <summary>Epic's short name for what went wrong ("errors.com.epicgames…"), for the log: nothing else of the answer goes there.</summary>
        public static string ErrorCode(string? json)
        {
            using var doc = TryParse(json);
            string? code = doc?.RootElement is { } root ? Str(root, "errorCode") : null;
            return code is { Length: > 0 and < 120 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ? code : NoCode;
        }

        // ── Live ────────────────────────────────────────────────────────

        /// <summary>What an event says; null for one that isn't about messages. Throws when Epic says the account may not chat any more.</summary>
        public static ChatEvent? Event(string json, string me, IReadOnlyDictionary<string, byte[]> epic, DateTimeOffset now)
        {
            using var doc = TryParse(json);
            if (doc?.RootElement is not { ValueKind: JsonValueKind.Object } root || Str(root, "type") is not { } type) return null;
            root.TryGetProperty("payload", out var payload);
            switch (type)
            {
                case "social.chat.v1.NEW_MESSAGE":
                    if (!Object(payload, "conversation", out var c) || Str(c, "type") != "dm" || Str(c, "conversationId") is not { Length: > 0 } conversation || !Object(payload, "message", out var m)) return null;
                    if (One(m, Str(m, "body"), conversation, epic, now) is not { } message) return null;
                    // The player's own, from another device: only the conversation says to whom.
                    return new ChatEvent(ChatEventKind.Message, message.SenderId == me ? null : message.SenderId, conversation, message);
                case "social.chat.v1.MESSAGE_DELETED" or "social.chat.v1.MESSAGE_REDACTED":
                    return Object(payload, "conversation", out var of) && Str(of, "conversationId") is { } where && Str(payload, "msgId") is { } gone
                        ? new ChatEvent(ChatEventKind.Deleted, ConversationId: where, MessageId: gone) : new ChatEvent(ChatEventKind.InboxChanged);
                case "social.chat.v1.MESSAGE_READ" or "social.chat.v1.CONVERSATION_CREATED" or "social.chat.v1.CONVERSATION_DELETED" or "social.chat.v1.CONVERSATION_DEACTIVATED":
                    return new ChatEvent(ChatEventKind.InboxChanged);
                case "socialban.v1.BAN_APPLIED":
                    throw new ChatRefusedException(ChatStop.Refused, "Epic: the account was barred from chat");
                default:
                    return null;
            }
        }

        // ── Small things ────────────────────────────────────────────────

        private static JsonDocument? TryParse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonDocument.Parse(json); }
            catch (JsonException) { return null; }
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? ChatJson.Text(v) : null;

        private static bool Object(JsonElement e, string name, out JsonElement found)
        {
            found = default;
            return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out found) && found.ValueKind == JsonValueKind.Object;
        }

        private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.Object) : Enumerable.Empty<JsonElement>();

        /// <summary>Base64 in either of its two spellings, padded or not; null when it isn't any.</summary>
        internal static byte[]? Bytes(string? text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string plain = text.TrimEnd('=').Replace('-', '+').Replace('_', '/');
            if (plain.Length % 4 == 1) return null;
            try { return Convert.FromBase64String(plain.PadRight((plain.Length + 3) / 4 * 4, '=')); }
            catch (FormatException) { return null; }
        }

        /// <summary>A time as Epic writes it, sometimes with nine decimals, two more than .NET reads.</summary>
        internal static DateTimeOffset? Time(string? text)
        {
            if (text == null) return null;
            int dot = text.IndexOf('.');
            if (dot >= 0)
            {
                int end = dot + 1;
                while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
                if (end - dot > 8) text = text[..(dot + 8)] + text[end..];
            }
            return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
        }
    }

    /// <summary>One frame of STOMP, the simple text protocol Epic's live events come in.</summary>
    internal sealed record StompFrame(string Command, IReadOnlyDictionary<string, string> Headers, string Body)
    {
        /// <summary>The frames in one websocket message; bare line ends between them only keep the line open.</summary>
        public static List<StompFrame> Read(byte[] data)
        {
            var frames = new List<StompFrame>();
            foreach (var piece in Encoding.UTF8.GetString(data).Split('\0'))
            {
                string text = piece.TrimStart('\r', '\n');
                if (text.Length == 0) continue;
                // The first empty line ends the head: a message can have empty lines of its own.
                int cut = text.IndexOf("\n\n", StringComparison.Ordinal), wide = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                bool windows = wide >= 0 && (cut < 0 || wide < cut);
                int end = windows ? wide : cut;
                var lines = (end < 0 ? text : text[..end]).Split('\n');
                var headers = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var line in lines.Skip(1))
                {
                    int colon = line.IndexOf(':');
                    if (colon > 0) headers.TryAdd(line[..colon], line[(colon + 1)..].TrimEnd('\r'));
                }
                frames.Add(new StompFrame(lines[0].TrimEnd('\r'), headers, end < 0 ? "" : text[(end + (windows ? 4 : 2))..]));
            }
            return frames;
        }

        public static string Write(string command, params (string Name, string Value)[] headers) =>
            command + "\n" + string.Concat(headers.Select(h => $"{h.Name}:{h.Value}\n")) + "\n\0";
    }
}
