using Scarlett.Surfaces;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Xbox messages as they arrive, over chat.xboxlive.com: the connection the player's own Xbox app has. Written from
    /// what public clients do (LucienHH/xbox-message, MIT); whether Xbox gives it to Scarlett's sign-in isn't known until it
    /// has been tried, so being refused only means that messages are read by asking, as before. It only listens: nothing is
    /// sent over it but who is listening. No WinRT here, so the tests can run it against a stand-in server.
    /// </summary>
    internal sealed class XboxLiveMessages(HttpClient http, string address = "https://chat.xboxlive.com", string socket = "wss://chat.xboxlive.com")
    {
        /// <summary>Public clients replace the connection this often.</summary>
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(90);
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        /// <summary>Listens until cancelled or the connection ends. Throws when it can't be had.</summary>
        /// <param name="me">The player's XUID: a connection that says it is anyone else's isn't used.</param>
        /// <param name="authorization">The header Xbox's other services are asked with. Never logged.</param>
        public async Task RunAsync(string me, string authorization, Action<ChatEvent> said, CancellationToken ct)
        {
            if (!XboxMessageData.IsXuid(me)) throw new InvalidDataException("no player id");
            string key = await KeyAsync(me, authorization, ct).ConfigureAwait(false);
            using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
            life.CancelAfter(Lifetime);
            ChatSocket connection;
            try
            {
                connection = await ChatSocket.ConnectAsync(new Uri($"{socket}/users/xuid({me})/chat/connect?AuthKey={Uri.EscapeDataString(key)}"),
                    "chat", Patience, life.Token).ConfigureAwait(false);
            }
            catch (ChatSocketRefusedException ex) { throw new ChatRefusedException(Why(ex.Status), $"live messages: {ex.Message}", liveOnly: true); }
            using (connection)
            {
                try { await ListenAsync(connection, me, said, life.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (life.IsCancellationRequested && !ct.IsCancellationRequested) { } // its time is up: the next one starts
                finally { await connection.CloseAsync().ConfigureAwait(false); }
            }
        }

        private async Task<string> KeyAsync(string me, string authorization, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{address}/users/xuid({me})/chat/auth");
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
            request.Headers.Add("x-xbl-contract-version", "2");
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            // An answer in the 400s won't be another one the next time.
            if (status is >= 400 and < 500 && response.StatusCode != HttpStatusCode.RequestTimeout)
                throw new ChatRefusedException(Why(status), $"live messages not given: {status}", liveOnly: true);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"live messages: {status}", null, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return KeyIn(body) ?? throw new ChatRefusedException(ChatStop.Refused, $"live messages: no key, answer {XboxMessageData.Shape(body)}", liveOnly: true);
        }

        private static ChatStop Why(int status) => status switch
        {
            401 => ChatStop.SignInEnded,
            429 => ChatStop.TooMuch,
            _ => ChatStop.Refused,
        };

        private static string? KeyIn(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("AuthKey", out var key)
                    && ChatJson.Text(key) is { Length: > 0 } value ? value : null;
            }
            catch (JsonException) { return null; }
        }

        private static async Task ListenAsync(ChatSocket connection, string me, Action<ChatEvent> said, CancellationToken ct)
        {
            using var greeting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            greeting.CancelAfter(Patience);
            await connection.SendTextAsync("""{"messageType":"WhoAmI","channel":{"type":"System"},"clientSeqNum":0}""", ct).ConfigureAwait(false);
            bool joining = false, joined = false;
            while (true)
            {
                (bool Text, byte[] Data)? frame;
                try { frame = await connection.ReceiveAsync(joined ? ct : greeting.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("live messages: no welcome in time"); }
                if (frame is not var (_, data))
                {
                    if (!joined) throw new IOException($"live messages: closed before they began ({connection.CloseCode})");
                    return;
                }
                switch (XboxLiveData.Read(Encoding.UTF8.GetString(data), me))
                {
                    case { Kind: XboxLiveKind.Me } hello when !joining:
                        if (hello.Id != me) throw new InvalidDataException("live messages: another player's");
                        joining = true;
                        await connection.SendTextAsync($$$"""{"messageType":"JoinChannel","channel":{"type":"XboxMessage","id":"{{{me}}}"},"flagLurk":true,"clientSeqNum":1}""", ct).ConfigureAwait(false);
                        break;
                    case { Kind: XboxLiveKind.Joined } when joining && !joined:
                        joined = true;
                        said(new ChatEvent(ChatEventKind.Connected));
                        break;
                    case { Kind: XboxLiveKind.Event, Event: { } e } when joined:
                        said(e);
                        break;
                }
            }
        }
    }

    internal enum XboxLiveKind { Other, Me, Joined, Event }

    /// <summary>One frame of Xbox's live messages, read. Anything unknown is <see cref="XboxLiveKind.Other"/> and passed over.</summary>
    internal sealed record XboxLiveFrame(XboxLiveKind Kind, string? Id = null, ChatEvent? Event = null);

    internal static class XboxLiveData
    {
        private static readonly XboxLiveFrame Other = new(XboxLiveKind.Other);

        public static XboxLiveFrame Read(string json, string me)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                return Str(root, "messageType") switch
                {
                    "WhoAmI" => new XboxLiveFrame(XboxLiveKind.Me, Str(root, "senderXuid")),
                    "JoinChannel" => new XboxLiveFrame(XboxLiveKind.Joined),
                    "XboxMessage" when root.TryGetProperty("payload", out var payload) && Event(payload, me) is { } e => new XboxLiveFrame(XboxLiveKind.Event, Event: e),
                    _ => Other,
                };
            }
            catch (JsonException) { return Other; }
        }

        private static ChatEvent? Event(JsonElement payload, string me)
        {
            switch (Str(payload, "type"))
            {
                case "SetHorizon": return new ChatEvent(ChatEventKind.InboxChanged);
                case "ContentMessage":
                    // As the inbox is read: conversations with one friend, not the requests from people who aren't.
                    if (Str(payload, "conversationType") is string type && !type.Equals("OneToOne", StringComparison.OrdinalIgnoreCase)) return null;
                    if (payload.TryGetProperty("notifyPayload", out var notify) && Str(notify, "folder") is string folder && !folder.Equals("Primary", StringComparison.OrdinalIgnoreCase)) return null;
                    string? sender = Str(payload, "sender"), conversation = Str(payload, "conversationId");
                    string? friend = sender != null && sender != me ? sender : null;
                    if (payload.TryGetProperty("isDeleted", out var gone) && gone.ValueKind == JsonValueKind.True)
                        return Str(payload, "messageId") is string id ? new ChatEvent(ChatEventKind.Deleted, friend, conversation, MessageId: id) : null;
                    return XboxMessageData.ParseMessage(payload) is { } message ? new ChatEvent(ChatEventKind.Message, friend, conversation, message) : null;
                default: return null;
            }
        }

        /// <summary>A string, or a number as written (ids come as both).</summary>
        private static string? Str(JsonElement e, string name) =>
            e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) ? null
            : v.ValueKind == JsonValueKind.String ? ChatJson.Text(v) is { Length: > 0 } s ? s : null
            : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null;
    }
}
