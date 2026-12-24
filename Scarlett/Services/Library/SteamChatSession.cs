using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>What Steam gives a signed-in browser to open its chat with. Good for one connection; never logged or kept.</summary>
    internal sealed record SteamLogon(string SteamId, string AccountName, string Nonce)
    {
        // Never the word itself, wherever a record would print itself.
        public override string ToString() => "a Steam chat logon";
    }

    /// <summary>
    /// One connection to Steam's friend messages, as Steam's own web chat makes it, written from public descriptions of it.
    /// Unofficial, and not allowed by Steam's terms: only ever opened while the player has turned Steam chat on. It tells
    /// Steam no name, no game and no device, marks nothing as read, and sends a message only when told to, once. Tried
    /// with one real account (2026-12-23): it connected, and Steam took a message. No WinRT here, so the tests can run it against a stand-in server.
    /// </summary>
    internal sealed class SteamChatSession(HttpClient http, SteamChatSession.Places? places = null)
    {
        /// <summary>Where Steam's list of servers is and how one is reached. Only the tests use others.</summary>
        internal sealed record Places(string ServerList, Func<string, Uri?> Server)
        {
            public static readonly Places Steam = new("https://api.steampowered.com/ISteamDirectory/GetCMListForConnect/v1/?cellid=0&cmtype=websockets", Address);

            /// <summary>Only Steam's own servers: the logon goes there.</summary>
            internal static Uri? Address(string endpoint) =>
                Uri.TryCreate($"wss://{endpoint}/cmsocket/", UriKind.Absolute, out var uri) && uri.UserInfo.Length == 0
                && uri.Host.EndsWith(".steamserver.net", StringComparison.OrdinalIgnoreCase) ? uri : null;
        }

        private static readonly TimeSpan ConnectPatience = TimeSpan.FromSeconds(6), AnswerPatience = TimeSpan.FromSeconds(15);
        private const int Servers = 3;

        private readonly Places _places = places ?? Places.Steam;
        private readonly ConcurrentDictionary<ulong, TaskCompletionSource<SteamFrame>> _asked = new();
        private long _jobs;
        private ChatSocket? _socket;
        private ulong _me;
        private uint _session;
        private volatile bool _up;
        /// <summary>Steam took the logon, so leaving says goodbye.</summary>
        private volatile bool _loggedOn;

        /// <summary>
        /// Connects and says what happens until cancelled or the connection ends. Throws <see cref="ChatRefusedException"/>
        /// when Steam says no, and an <see cref="IOException"/> when it only couldn't be reached.
        /// </summary>
        /// <param name="logon">Asked for once, when a server has answered: what it gives is used up by one attempt.</param>
        /// <param name="online">Whether friends see the player online meanwhile, as with Steam's own chat page.</param>
        public async Task RunAsync(Func<CancellationToken, Task<SteamLogon>> logon, bool online, Action<ChatEvent> said, CancellationToken ct)
        {
            // Leaving says goodbye first and only then stops listening: a websocket that is cancelled can't say anything more.
            var stop = new CancellationTokenSource();
            using var over = new CancellationTokenSource();
            using var socket = await ConnectAsync(ct).ConfigureAwait(false);
            Task beating = Task.CompletedTask;
            using var leaving = ct.Register(() => _ = LeaveAsync(socket, stop));
            try
            {
                var who = await logon(ct).ConfigureAwait(false);
                _me = ulong.Parse(who.SteamId, System.Globalization.CultureInfo.InvariantCulture);
                _socket = socket;
                await SendAsync(SteamFrame.LogOn, Header(), LogOnBody(who), ct).ConfigureAwait(false);
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                patience.CancelAfter(AnswerPatience);
                while (true)
                {
                    (bool Text, byte[] Data)? came;
                    try { came = await socket.ReceiveAsync(_up ? stop.Token : patience.Token).ConfigureAwait(false); }
                    catch (Exception ex) when (ct.IsCancellationRequested && ex is OperationCanceledException or IOException) { throw new OperationCanceledException(ct); }
                    catch (OperationCanceledException) { throw new IOException("no answer to the logon in time"); }
                    if (came is not var (text, data)) throw new IOException($"closed by Steam ({socket.CloseCode})");
                    if (text) continue;
                    foreach (var frame in SteamFrame.Read(data))
                    {
                        if (frame.Kind == SteamFrame.LogOnAnswer && !_up)
                        {
                            var answer = frame.Fields();
                            int result = (int)(answer.Number(1) ?? 2);
                            if (result != 1) throw Refused(result, "logon", final: true);
                            _session = (uint)(frame.Header.Number(SteamFrame.HeaderSession) ?? 0);
                            // Without this Steam may deliver nothing. No name goes with it: one would rename the player.
                            _loggedOn = true;
                            if (online) await SendAsync(SteamFrame.ChangeStatus, Header(), new ProtoWriter().Number(1, 1).ToArray(), stop.Token).ConfigureAwait(false);
                            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
                            _up = true;
                            beating = BeatAsync(TimeSpan.FromSeconds(Math.Clamp((int)(answer.Number(3) ?? 27), 5, 27)), over.Token);
                            said(new ChatEvent(ChatEventKind.Connected));
                        }
                        else if (frame.Kind == SteamFrame.LoggedOff) throw Refused((int)(frame.Fields().Number(1) ?? 2), "logged off", final: true);
                        else if (frame.Kind == SteamFrame.ServiceAnswer && frame.Header.Number(SteamFrame.HeaderJobTo) is ulong job && _asked.TryRemove(job, out var waiting)) waiting.TrySetResult(frame);
                        else if (frame.Kind == SteamFrame.ServiceNotice && _up && SteamChatData.Notice(frame, _me) is { } e) said(e);
                    }
                }
            }
            finally
            {
                _up = false;
                over.Cancel();
                try { await beating.ConfigureAwait(false); } catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
                await socket.CloseAsync().ConfigureAwait(false);
                foreach (var job in _asked.Keys) if (_asked.TryRemove(job, out var waiting)) waiting.TrySetException(new IOException("the connection ended"));
            }
        }

        /// <summary>Logs off, so the player doesn't stay online for the friends until Steam misses the heartbeats, and ends the listening.</summary>
        private async Task LeaveAsync(ChatSocket socket, CancellationTokenSource stop)
        {
            try
            {
                if (!_loggedOn) return;
                _up = false; // nothing more is asked or sent
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.SendBinaryAsync(SteamFrame.Write(SteamFrame.LogOff, Header().ToArray(), []), limit.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }
            finally { stop.Cancel(); }
        }

        // ── Asking ──────────────────────────────────────────────────────

        public async Task<IReadOnlyList<ChatConversation>> InboxAsync(string me)
        {
            var answer = await CallAsync("FriendMessages.GetActiveMessageSessions#1", new ProtoWriter().Flag(2, true), "sessions").ConfigureAwait(false);
            return SteamChatData.Sessions(answer.Fields(), me);
        }

        public async Task<ChatPage> ConversationAsync(string friend, string? continuation, int count)
        {
            var ask = new ProtoWriter().Fixed64(1, _me).Fixed64(2, ulong.Parse(friend, System.Globalization.CultureInfo.InvariantCulture)).Number(3, (ulong)count).Flag(6, true);
            if (SteamChatData.Continuation(continuation) is var (time, ordinal)) ask.Number(8, (ulong)time).Number(9, (ulong)ordinal);
            var answer = await CallAsync("FriendMessages.GetRecentMessages#1", ask, "messages").ConfigureAwait(false);
            return SteamChatData.Messages(answer.Fields());
        }

        /// <summary>
        /// Sends a message once. When Steam takes it, its answer places the message in the conversation, which
        /// <paramref name="message"/> is then. Never throws.
        /// </summary>
        /// <returns>Steam's result code for the log, 0 when there was none.</returns>
        public async Task<(ChatSend End, ChatMessage? Message, int Result)> SendAsync(string friend, string text)
        {
            if (!_up) return (ChatSend.Failed, null, 0);
            var body = new ProtoWriter().Fixed64(1, ulong.Parse(friend, System.Globalization.CultureInfo.InvariantCulture)).Number(2, 1)
                .Text(3, text.Replace("[", "\\[", StringComparison.Ordinal)).Flag(4, true).Text(8, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
            try
            {
                var answer = await AskAsync("FriendMessages.SendMessage#1", body).ConfigureAwait(false);
                var fields = answer.Fields();
                switch (answer.Result)
                {
                    case 1:
                        // As typed: Steam's own form of it (links, commands) comes with the next read.
                        var message = SteamChatData.Message((uint)(fields.Number(2) ?? 0), (uint)(fields.Number(3) ?? 0), SteamChatData.Account(_me) ?? 0, text, bbcode: false);
                        return (message != null ? ChatSend.Accepted : ChatSend.Unanswered, message, 1);
                    case 15: return (ChatSend.NotAllowed, null, 15);
                    case 25 or 84: return (ChatSend.TooFast, null, answer.Result);
                    // Steam didn't hear from whichever of its machines keeps the messages: it may be there.
                    case 3 or 16 or 20 or 35: return (ChatSend.Unanswered, null, answer.Result);
                    default: return (ChatSend.Failed, null, answer.Result);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException or InvalidOperationException)
            {
                return (ChatSend.Unanswered, null, 0);
            }
        }

        private async Task<SteamFrame> CallAsync(string method, ProtoWriter body, string what)
        {
            if (!_up) throw new IOException("not connected");
            var answer = await AskAsync(method, body).ConfigureAwait(false);
            return answer.Result == 1 ? answer : throw Refused(answer.Result, what);
        }

        private async Task<SteamFrame> AskAsync(string method, ProtoWriter body)
        {
            ulong job = (ulong)Interlocked.Increment(ref _jobs);
            var waiting = new TaskCompletionSource<SteamFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
            _asked[job] = waiting;
            try
            {
                using var limit = new CancellationTokenSource(AnswerPatience);
                await SendAsync(SteamFrame.ServiceCall, Header().Fixed64(SteamFrame.HeaderJobFrom, job).Text(SteamFrame.HeaderJobName, method), body, limit.Token).ConfigureAwait(false);
                // The connection may have ended between the look and the question, with nobody left to answer it.
                if (!_up) throw new IOException("the connection ended");
                return await waiting.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            }
            finally { _asked.TryRemove(job, out _); }
        }

        /// <summary>What a result code means here. The codes are Steam's (EResult); a refusal ends the chat until the player tries again.</summary>
        /// <param name="final">A plain "failed" (2) is a no too: to the logon it can mean the sign-in, and asking on would be asking over and over.</param>
        internal static Exception Refused(int result, string what, bool final = false)
        {
            string detail = $"Steam {what}: result {result}";
            return result switch
            {
                5 or 26 or 27 or 21 or 65 or 85 => new ChatRefusedException(ChatStop.SignInEnded, detail),
                6 or 34 => new ChatRefusedException(ChatStop.Elsewhere, detail),
                25 or 84 or 87 => new ChatRefusedException(ChatStop.TooMuch, detail),
                2 when !final => new IOException(detail),
                3 or 16 or 20 or 35 or 48 => new IOException(detail), // Steam's own trouble: later is fine
                _ => new ChatRefusedException(ChatStop.Refused, detail),
            };
        }

        // ── The connection ──────────────────────────────────────────────

        private async Task<ChatSocket> ConnectAsync(CancellationToken ct)
        {
            using var response = await http.GetAsync(_places.ServerList, ct).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status is 401 or 403) throw new ChatRefusedException(ChatStop.Refused, $"Steam servers: {status}");
            if (status == 429) throw new ChatRefusedException(ChatStop.TooMuch, "Steam servers: 429");
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Steam servers: {status}", null, response.StatusCode);
            var servers = ServersIn(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Select(_places.Server).OfType<Uri>().Take(5).ToArray();
            if (servers.Length == 0) throw new IOException("Steam named no server");
            Random.Shared.Shuffle(servers);
            Exception? last = null;
            foreach (var server in servers.Take(Servers))
            {
                try { return await ChatSocket.ConnectAsync(server, null, ConnectPatience, ct).ConfigureAwait(false); }
                catch (ChatSocketRefusedException ex) { throw new ChatRefusedException(ex.Status == 429 ? ChatStop.TooMuch : ChatStop.Refused, $"Steam {ex.Message}"); }
                catch (IOException ex) { last = ex; }
            }
            throw last!;
        }

        /// <summary>The websocket servers for players everywhere but China, the least busy first.</summary>
        internal static IReadOnlyList<string> ServersIn(string json)
        {
            var list = new List<(string Endpoint, double Load)>();
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object
                    || !response.TryGetProperty("serverlist", out var servers) || servers.ValueKind != JsonValueKind.Array) return [];
                foreach (var s in servers.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object || Str(s, "type") != "websockets" || Str(s, "realm") != "steamglobal" || Str(s, "endpoint") is not { Length: > 0 } endpoint) continue;
                    list.Add((endpoint, s.TryGetProperty("wtd_load", out var load) && load.ValueKind == JsonValueKind.Number && load.TryGetDouble(out double l) ? l : double.MaxValue));
                }
            }
            catch (JsonException) { }
            return list.OrderBy(s => s.Load).Select(s => s.Endpoint).ToList();

            static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }

        /// <summary>As Steam's web chat says who it is, and no more: no device, no address, no saved password.</summary>
        internal static ProtoWriter LogOnBody(SteamLogon who) => new ProtoWriter()
            .Number(1, 65580)          // the protocol
            .Number(7, 4294966596)     // a web page
            .Number(21, 2)
            .Number(32, 3)             // the web
            .Number(33, 2)             // friends and chat as they are now
            .Text(50, who.AccountName)
            .Number(100, 0, always: true)
            .Text(103, who.Nonce);

        private ProtoWriter Header()
        {
            var header = new ProtoWriter().Fixed64(SteamFrame.HeaderSteamId, _me);
            return _session != 0 ? header.Number(SteamFrame.HeaderSession, _session) : header;
        }

        private Task SendAsync(uint kind, ProtoWriter header, ProtoWriter body, CancellationToken ct) => SendAsync(kind, header, body.ToArray(), ct);

        private Task SendAsync(uint kind, ProtoWriter header, byte[] body, CancellationToken ct) =>
            (_socket ?? throw new IOException("not connected")).SendBinaryAsync(SteamFrame.Write(kind, header.ToArray(), body), ct);

        private async Task BeatAsync(TimeSpan every, CancellationToken ct)
        {
            using var timer = new PeriodicTimer(every);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) await SendAsync(SteamFrame.Heartbeat, Header(), Array.Empty<byte>(), ct).ConfigureAwait(false);
        }
    }
}
