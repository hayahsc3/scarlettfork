using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Epic's friend messages as its own chat reads and sends them, written from public descriptions. Unofficial: only used
    /// while the player has turned Epic chat on. It says nothing about the player being online, and marks nothing as read. The
    /// sign-in is the one Legendary has, which is the Epic launcher's kind; nothing more claims to be Epic's app, and each
    /// request says it is Scarlett's. No WinRT here, so the tests can run it against a stand-in server.
    /// </summary>
    /// <param name="signIn">Epic's sign-in as it is now (Legendary's; it renews it by itself); null when there is none.</param>
    /// <param name="me">The account chat was turned on for.</param>
    internal sealed class EpicChatSession(HttpClient http, string me, Func<Task<(string Token, string Account)?>> signIn, EpicChatSession.Places? places = null, EpicChatSession.RefusedToken? refused = null)
    {
        internal sealed record Places(string Chat, string Keys, string Settings, string Live)
        {
            public static readonly Places Epic = new("https://api.epicgames.dev/epic/chat/v1/public/_", "https://publickey-service-prod.ecbc.live.use1a.on.epicgames.com/publickey/v2/publickey/",
                "https://api.kws.ol.epicgames.com/v1/epic-settings/public/users/", "wss://connect.ol.epicgames.com/");
        }

        /// <summary>
        /// The sign-in's token Epic last answered 401 to, kept from one connection to the next: once may be chance, the same
        /// one twice is a no, and it isn't used a third time by itself.
        /// </summary>
        internal sealed class RefusedToken
        {
            private readonly object _gate = new();
            private string? _token;
            private long _at;

            /// <summary>True when Epic had already refused this token before the question was <paramref name="asked"/>.</summary>
            public bool Again(string token, long asked)
            {
                lock (_gate)
                {
                    if (_token == token) return asked > _at;
                    _token = token;
                    _at = Environment.TickCount64;
                    return false;
                }
            }
        }

        /// <summary>
        /// Scarlett's own name, on everything asked of Epic. Without one, the firewall before the settings answers 403 and a
        /// web page, whoever asks (seen 2026-12-23): that isn't Epic refusing the account.
        /// </summary>
        internal const string Agent = "Scarlett-Launcher/1.0";

        private const int PageSize = 30;
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
        /// <summary>Epic wants a sign of life every 45 s.</summary>
        internal static TimeSpan Beat = TimeSpan.FromSeconds(35);

        private readonly Places _places = places ?? Places.Epic;
        /// <summary>By friend: their conversation, where one is known.</summary>
        private readonly ConcurrentDictionary<string, string> _with = new(StringComparer.Ordinal);
        private volatile IReadOnlyDictionary<string, byte[]> _epic = new Dictionary<string, byte[]>();
        private readonly RefusedToken _refused = refused ?? new();

        /// <summary>
        /// Asks whether the account may chat, connects, and says what happens until cancelled or the connection ends.
        /// Throws <see cref="ChatRefusedException"/> when Epic says no, and another exception when it only couldn't be reached.
        /// </summary>
        public async Task RunAsync(Action<ChatEvent> said, CancellationToken ct)
        {
            var may = EpicChatData.MayChat(await GetAsync($"{_places.Settings}{me}/values?game=fn&namespace=chat&settingName=text", "chat setting", ct).ConfigureAwait(false));
            if (may != true) throw new ChatRefusedException(may == false ? ChatStop.TurnedOff : ChatStop.Refused, may == false ? "Epic: text chat is off for the account" : "Epic: the chat setting couldn't be read");
            var keys = EpicChatData.SigningKeys(await GetAsync(_places.Keys + "signing", "signing keys", ct).ConfigureAwait(false));
            if (keys.Count == 0) throw new InvalidDataException("Epic gave no signing keys");
            _epic = keys;

            string token = await TokenAsync().ConfigureAwait(false);
            long asked = Environment.TickCount64;
            ChatSocket socket;
            try { socket = await ChatSocket.ConnectAsync(new Uri($"{_places.Live}?auth-token={Uri.EscapeDataString(token)}&accept-language=en"), null, Patience, ct, Agent).ConfigureAwait(false); }
            catch (ChatSocketRefusedException ex) { throw Refused(ex.Status, "live messages", ex.Message, token, asked); }
            using (socket)
            using (var over = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                Task beating = Task.CompletedTask;
                try
                {
                    using var welcome = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    welcome.CancelAfter(Patience);
                    await socket.SendTextAsync(StompFrame.Write("CONNECT", ("accept-version", "1.2,1.1,1.0"), ("heart-beat", "45000,0")), ct).ConfigureAwait(false);
                    bool up = false;
                    while (true)
                    {
                        (bool Text, byte[] Data)? came;
                        try { came = await socket.ReceiveAsync(up ? ct : welcome.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("Epic: no welcome in time"); }
                        if (came is not var (_, data)) throw new IOException($"closed by Epic ({socket.CloseCode})");
                        foreach (var frame in StompFrame.Read(data))
                        {
                            if (frame.Command == "ERROR") throw Broken(frame.Body);
                            if (frame.Command == "CONNECTED")
                            {
                                beating = BeatAsync(socket, over.Token);
                                await socket.SendTextAsync(StompFrame.Write("SUBSCRIBE", ("id", "sub-0"), ("destination", $"{Guid.NewGuid():D}/account/{me}")), ct).ConfigureAwait(false);
                            }
                            else if (frame.Command == "MESSAGE")
                            {
                                if (!up && Type(frame.Body) == "core.connect.v1.connected")
                                {
                                    up = true;
                                    said(new ChatEvent(ChatEventKind.Connected));
                                }
                                else if (up && EpicChatData.Event(frame.Body, me, _epic, DateTimeOffset.UtcNow) is { } e)
                                {
                                    if (e is { Kind: ChatEventKind.Message, FriendId: { } friend, ConversationId: { } conversation }) _with[friend] = conversation;
                                    said(e);
                                }
                            }
                        }
                    }
                }
                finally
                {
                    over.Cancel();
                    try { await beating.ConfigureAwait(false); } catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
                    await socket.CloseAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task BeatAsync(ChatSocket socket, CancellationToken ct)
        {
            using var timer = new PeriodicTimer(Beat);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) await socket.SendTextAsync("\n", ct).ConfigureAwait(false);
        }

        private static string? Type(string json) => Field(json, "type") is { ValueKind: JsonValueKind.String } t ? t.GetString() : null;

        /// <summary>Epic ended it with a reason: a few of them only mean "again, later" (one is a token that has run out), any other is a no.</summary>
        private static Exception Broken(string body)
        {
            int code = Field(body, "statusCode") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out int c) ? c : 0;
            return code is 4003 or 4004 or 4006 or 4009 or 4019 ? new IOException($"Epic live messages: {code}") : new ChatRefusedException(ChatStop.Refused, $"Epic live messages: {code}");
        }

        private static JsonElement? Field(string json, string name)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) ? v.Clone() : null;
            }
            catch (JsonException) { return null; }
        }

        // ── Reading ─────────────────────────────────────────────────────

        public async Task<IReadOnlyList<ChatConversation>> InboxAsync()
        {
            var body = await GetAsync($"{_places.Chat}/users/{me}/conversations?includeLastMessage=true&sortBy=lastActivity&limit=20", "inbox").ConfigureAwait(false);
            var list = EpicChatData.Conversations(body, me, _epic, DateTimeOffset.UtcNow) ?? throw new InvalidDataException("Epic's conversations couldn't be read");
            foreach (var c in list) _with[c.FriendId] = c.Id;
            return list;
        }

        /// <summary>A page of the conversation with a friend; an empty one where there is none yet, which asking doesn't change.</summary>
        public async Task<(ChatPage Page, int Dropped)> ConversationAsync(string friend, string? before)
        {
            if (await WithAsync(friend).ConfigureAwait(false) is not { } conversation) return (new ChatPage([], null), 0);
            string body;
            try
            {
                body = await GetAsync($"{_places.Chat}/conversations/{Uri.EscapeDataString(conversation)}/messages?requestingAccountId={me}&limit={PageSize}"
                    + (before != null ? "&before=" + Uri.EscapeDataString(before) : ""), "conversation").ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                _with.TryRemove(friend, out _); // gone: the next read looks it up again
                throw;
            }
            return EpicChatData.Messages(body, conversation, _epic, DateTimeOffset.UtcNow) ?? throw new InvalidDataException("Epic's conversation couldn't be read");
        }

        private async Task<string?> WithAsync(string friend)
        {
            if (_with.TryGetValue(friend, out var known)) return known;
            var body = await GetAsync($"{_places.Chat}/users/{me}/conversations/dm/{friend}?includeLastMessage=false", "conversation lookup").ConfigureAwait(false);
            var found = EpicChatData.ConversationId(body);
            if (found == null && Type(body) != "dm") throw new InvalidDataException("Epic's conversation lookup couldn't be read");
            if (found != null) _with[friend] = found;
            return found;
        }

        // ── Sending ─────────────────────────────────────────────────────

        /// <summary>
        /// Has Epic certify a signing key for the account, asking once. Only called for a message the player is sending: it stays on the
        /// account for 60 days, and Epic offers no way to take one back. Throws when Epic doesn't take it.
        /// Only the public half of <paramref name="seed"/> is sent.
        /// </summary>
        /// <param name="still">Whether chat is still on, looked at last: renewing the sign-in can take a while.</param>
        public async Task<string> RegisterAsync(byte[] seed, Func<bool>? still = null)
        {
            byte[] open = EpicChatData.PublicKey(seed);
            using var request = new HttpRequestMessage(HttpMethod.Post, _places.Keys)
            {
                Content = new StringContent($$"""{"algorithm":"ed25519","key":"{{Convert.ToBase64String(open)}}"}""", Encoding.UTF8, "application/json"),
            };
            var body = await AskAsync(request, "key registration", default, still).ConfigureAwait(false);
            return EpicChatData.Registered(body, me, open, _epic, DateTimeOffset.UtcNow) is { } certificate ? certificate
                : throw new ChatRefusedException(ChatStop.Refused, "Epic key registration: no certificate for this account in the answer");
        }

        /// <summary>
        /// Sends a message once; Detail is for the log. Throws <see cref="ChatRefusedException"/> only when it didn't go.
        /// </summary>
        /// <param name="keyOf">The signing key, asked for once everything else is ready; null: nothing is sent.</param>
        /// <param name="still">Whether chat is still on for this account, looked at last.</param>
        // No ConfigureAwait up to the send: the key and the setting are the caller's thread's.
        public async Task<(ChatSend End, string Detail)> SendAsync(string friend, string text, Func<Task<EpicChatKey?>> keyOf, Func<bool> still)
        {
            string? conversation;
            string token;
            EpicChatKey? key;
            try
            {
                conversation = await WithAsync(friend);
                await TokenAsync();
                key = await keyOf();
                if (key == null) return (ChatSend.Failed, "not sent, no signing key");
                token = await TokenAsync();
            }
            catch (Exception ex) when (ex is not ChatRefusedException) { return (ChatSend.Failed, $"not sent, {ex.GetType().Name}"); }
            if (!still()) return (ChatSend.Failed, "not sent, turned off meanwhile");

            string id = Guid.NewGuid().ToString("D");
            string body = EpicChatData.Body(id, me, conversation, text, DateTimeOffset.UtcNow);
            string address = conversation == null ? $"{_places.Chat}/dm/{me}/{friend}?sourceMsgId={id}"
                : $"{_places.Chat}/conversations/{Uri.EscapeDataString(conversation)}/messages?fromAccountId={me}&sourceMsgId={id}";
            using var request = new HttpRequestMessage(HttpMethod.Post, address)
            {
                Content = new StringContent(EpicChatData.SendBody(body, EpicChatData.Sign(body, key.Seed), key.Certificate), Encoding.UTF8, "application/json"),
            };
            Sign(request, token);
            try
            {
                using var response = await http.SendAsync(request).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                var answer = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (EpicChatData.Sent(answer) is not { } sent) return (ChatSend.Unanswered, $"{status}, no message id");
                    _with[friend] = sent.Conversation;
                    // Taken isn't shown: some were never seen again. The conversation says, when it is read next.
                    return (ChatSend.Accepted, $"{status}, message id given");
                }
                string code = Why(response, answer);
                // The sign-in's fault, or something before Epic said no: not the friend's doing.
                if (status == 403 && (code.EndsWith(".missing_permission", StringComparison.Ordinal) || code.StartsWith(EpicChatData.NoCode, StringComparison.Ordinal))) throw new ChatRefusedException(ChatStop.Refused, $"Epic send: {status}, {code}");
                if (status == 404) _with.TryRemove(friend, out _);
                return (status switch { 403 => ChatSend.NotAllowed, 429 => ChatSend.TooFast, 408 or >= 500 => ChatSend.Unanswered, _ => ChatSend.Failed }, $"{status}, {code}");
            }
            // It may have reached Epic before the connection dropped: the conversation says.
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException) { return (ChatSend.Unanswered, ex.GetType().Name); }
        }

        // ── Asking ──────────────────────────────────────────────────────

        /// <summary>The sign-in's token, only for the account chat was turned on for.</summary>
        private async Task<string> TokenAsync() => await signIn().ConfigureAwait(false) is not var (token, account) ? throw new ChatRefusedException(ChatStop.SignInEnded, "Epic: not signed in")
            : account == me ? token : throw new ChatRefusedException(ChatStop.SignInEnded, "Epic: another account is signed in");

        private async Task<string> GetAsync(string address, string what, CancellationToken ct = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            return await AskAsync(request, what, ct).ConfigureAwait(false);
        }

        private async Task<string> AskAsync(HttpRequestMessage request, string what, CancellationToken ct, Func<bool>? still = null)
        {
            string token = await TokenAsync().ConfigureAwait(false);
            if (still?.Invoke() == false) throw new OperationCanceledException("turned off meanwhile");
            Sign(request, token);
            long asked = Environment.TickCount64;
            using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw Refused((int)response.StatusCode, what, Why(response, body), token, asked);
            return body;
        }

        private static void Sign(HttpRequestMessage request, string token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.UserAgent.ParseAdd(Agent);
        }

        /// <summary>What a refusal says of itself, for the log: Epic's short name for it, or without one the kind of answer and the names of its fields.</summary>
        private static string Why(HttpResponseMessage response, string body)
        {
            string code = EpicChatData.ErrorCode(body);
            return code != EpicChatData.NoCode ? code : $"{code}, {response.Content.Headers.ContentType?.MediaType ?? "no content type"}, answer {XboxMessageData.Shape(body)}";
        }

        private Exception Refused(int status, string what, string code, string token, long asked)
        {
            string detail = $"Epic {what}: {status}, {code}";
            switch (status)
            {
                case 403: return new ChatRefusedException(ChatStop.Refused, detail);
                case 429: return new ChatRefusedException(ChatStop.TooMuch, detail);
                case 401 when _refused.Again(token, asked): return new ChatRefusedException(ChatStop.SignInEnded, detail);
            }
            return new HttpRequestException(detail, null, (System.Net.HttpStatusCode)status);
        }
    }
}
