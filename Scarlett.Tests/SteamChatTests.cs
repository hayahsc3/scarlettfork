using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Steam's chat connection against a stand-in on this machine, with invented accounts.</summary>
    public sealed class SteamChatTests
    {
        private const string Me = "76561197960265729", Kai = "76561197960265730"; // account ids 1 and 2
        private const ulong MeId = 76561197960265729, KaiId = 76561197960265730;
        private const uint At = 1766491200;
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);

        // ── The format ──────────────────────────────────────────────────

        [Fact]
        public void TheLogonIsByteForByteWhatSteamsWebChatSends()
        {
            var frame = SteamFrame.Write(SteamFrame.LogOn, new ProtoWriter().Fixed64(1, MeId).ToArray(), SteamChatSession.LogOnBody(new SteamLogon(Me, "testuser", "NONCE")).ToArray());
            Assert.Equal("8a1500800900000009010000000100100108ac80043" + "8c4faffff0fa801028002038802029203087465737475736572a00600ba06054e4f4e4345", Convert.ToHexStringLower(frame));
        }

        [Fact]
        public void PackedMessagesComeApartInOrder()
        {
            byte[] one = SteamFrame.Write(SteamFrame.LogOnAnswer, [], new ProtoWriter().Number(1, 1).ToArray()), two = SteamFrame.Write(SteamFrame.LoggedOff, [], new ProtoWriter().Number(1, 34).ToArray());
            foreach (bool zipped in new[] { false, true })
            {
                var frames = SteamFrame.Read(Pack(zipped, one, Pack(!zipped, two)));
                Assert.Equal(new[] { SteamFrame.LogOnAnswer, SteamFrame.LoggedOff }, frames.Select(f => f.Kind));
                Assert.Equal(34ul, frames[1].Fields().Number(1));
            }
            Assert.Equal(2, SteamFrame.Read(two)[0].Result); // no result in the header: failed
        }

        [Fact]
        public void BrokenMessagesAreRefusedRatherThanReadPastTheirEnd()
        {
            byte[] good = SteamFrame.Write(SteamFrame.LoggedOff, [9, 1, 2, 3, 4, 5, 6, 7, 8], [8, 34]);
            Assert.Single(SteamFrame.Read(good));
            foreach (int cut in new[] { 0, 7, 12 }) Assert.Throws<InvalidDataException>(() => SteamFrame.Read(good.AsMemory(0, cut)));
            Assert.Throws<InvalidDataException>(() => new ProtoFields(new byte[] { 0x12, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F, 1 }));
            Assert.Throws<InvalidDataException>(() => new ProtoFields(new byte[] { 0x08, 0xFF }));
            Assert.Throws<InvalidDataException>(() => SteamFrame.Read(SteamFrame.Write(SteamFrame.Multi, [], new ProtoWriter().Number(1, 1UL << 30).Bytes(2, [1]).ToArray())));
        }

        private static byte[] Pack(bool zipped, params byte[][] frames)
        {
            var whole = new MemoryStream();
            foreach (var f in frames)
            {
                whole.Write(BitConverter.GetBytes((uint)f.Length));
                whole.Write(f);
            }
            byte[] inner = whole.ToArray();
            if (!zipped) return SteamFrame.Write(SteamFrame.Multi, [], new ProtoWriter().Bytes(2, inner).ToArray());
            var packed = new MemoryStream();
            using (var gzip = new GZipStream(packed, CompressionMode.Compress, leaveOpen: true)) gzip.Write(inner);
            return SteamFrame.Write(SteamFrame.Multi, [], new ProtoWriter().Number(1, (ulong)inner.Length).Bytes(2, packed.ToArray()).ToArray());
        }

        [Theory]
        [InlineData("plain words", "plain words", false, 0)]
        [InlineData("[url=https://example.com/a]https://example.com/a[/url]", "https://example.com/a", false, 0)]
        [InlineData("[url=https://example.com/a]my page[/url] look", "my page (https://example.com/a) look", false, 0)]
        [InlineData("[emoticon]steamhappy[/emoticon] hi", ":steamhappy: hi", false, 0)]
        [InlineData("\\[not markup]", "[not markup]", false, 0)]
        [InlineData("a[i] = b[i] [b]x[/b] [unknown]y[/unknown] a[0]", "a[i] = b[i] [b]x[/b] [unknown]y[/unknown] a[0]", false, 0)]
        [InlineData("[code]x[1][/code] and [code] alone, or [/quote]", "x[1] and [code] alone, or [/quote]", false, 0)]
        [InlineData("[steamstore]440[/steamstore]", null, true, 0)]
        [InlineData("[steamstore]https://store.steampowered.com/app/440[/steamstore]", "https://store.steampowered.com/app/440", false, 0)]
        [InlineData("[img src=https://example.com/x.png][/img]", null, true, 1)]
        [InlineData("[sticker type=\"cat\" limit=\"0\"][/sticker]", null, true, 2)]
        [InlineData("[", "[", false, 0)]
        public void MarkupBecomesWords(string raw, string? text, bool other, int extra) =>
            Assert.Equal((text, other, (ChatExtra)extra), SteamChatData.Plain(raw));

        [Fact]
        public void TheOneTimeWordNeedsNoForm()
        {
            Assert.Equal(new SteamLogon(Me, "testuser", "abc"), SteamChatData.ParseLogon($$"""{"logged_in":true,"steamid":"{{Me}}","accountid":1,"account_name":"testuser","token":"abc"}"""));
            Assert.Null(SteamChatData.ParseLogon("""{"logged_in":false,"steamid":"","accountid":0,"account_name":"","token":""}"""));
            Assert.Null(SteamChatData.ParseLogon($$"""{"logged_in":true,"steamid":"{{Me}}","account_name":"testuser","token":""}"""));
            Assert.Null(SteamChatData.ParseLogon("<html>"));
        }

        [Fact]
        public void OnlySteamsOwnServersAreConnectedTo()
        {
            Assert.Equal("wss://cmp1-fra1.steamserver.net:27020/cmsocket/", SteamChatSession.Places.Address("cmp1-fra1.steamserver.net:27020")!.AbsoluteUri);
            foreach (string bad in new[] { "example.com:443", "steamserver.net.example.com:443", "x@example.com/a.steamserver.net", "a.steamserver.net:443@example.com" })
                Assert.Null(SteamChatSession.Places.Address(bad));
            Assert.Equal(new[] { "b", "a" }, SteamChatSession.ServersIn("""
                {"response":{"serverlist":[{"endpoint":"a","type":"websockets","realm":"steamglobal","wtd_load":9.5},{"endpoint":"c","type":"websockets","realm":"steamchina","wtd_load":1},
                 {"endpoint":"d","type":"netfilter","realm":"steamglobal","wtd_load":1},{"endpoint":"b","type":"websockets","realm":"steamglobal","wtd_load":2}],"success":true}}
                """));
            Assert.Empty(SteamChatSession.ServersIn("<html>"));
        }

        // ── A stand-in for Steam ────────────────────────────────────────

        private sealed class Steam : IAsyncDisposable
        {
            public readonly ChatStandIn Server = new();
            public readonly ConcurrentQueue<SteamFrame> Got = new();
            public int LogonResult = 1, Heartbeat = 30;
            public Func<ChatStandIn.Peer, SteamFrame, string, ulong, Task>? OnCall;
            public Func<ChatStandIn.Peer, Task>? OnUp;
            private readonly HttpClient _http = new();
            public readonly SteamChatSession Session;
            public int Logons;

            public Steam()
            {
                Server.OnRequest = (_, _) => (200, $$"""{"response":{"serverlist":[{"endpoint":"localhost:{{Server.Port}}","type":"websockets","realm":"steamglobal","wtd_load":1} ] } }""");
                Server.OnSocket = async (peer, _) =>
                {
                    while (await peer.ReadAsync() is { } data)
                        foreach (var frame in SteamFrame.Read(data))
                        {
                            Got.Enqueue(frame);
                            if (frame.Kind == SteamFrame.LogOn)
                            {
                                byte[] header = new ProtoWriter().Fixed64(1, MeId).Number(2, 1234).ToArray();
                                await peer.SendAsync(Pack(true, SteamFrame.Write(SteamFrame.LogOnAnswer, header, new ProtoWriter().Number(1, (ulong)LogonResult).Number(3, (ulong)Heartbeat).ToArray())), pieces: 3);
                                if (LogonResult == 1 && OnUp != null) await OnUp(peer);
                            }
                            else if (frame.Kind == SteamFrame.ServiceCall && OnCall != null)
                                await OnCall(peer, frame, frame.Header.Text(SteamFrame.HeaderJobName)!, frame.Header.Number(SteamFrame.HeaderJobFrom)!.Value);
                        }
                };
                Session = new SteamChatSession(_http, new SteamChatSession.Places(Server.Http + "/servers", e => new Uri($"ws://{e}/cmsocket/")));
            }

            public Task RunAsync(Action<ChatEvent> said, CancellationToken ct = default, bool online = true) =>
                Session.RunAsync(_ => { Logons++; return Task.FromResult(new SteamLogon(Me, "testuser", "NONCE")); }, online, said, ct);

            public static Task AnswerAsync(ChatStandIn.Peer peer, ulong job, int result, ProtoWriter? body = null) =>
                peer.SendAsync(SteamFrame.Write(SteamFrame.ServiceAnswer, new ProtoWriter().Fixed64(11, job).Number(13, (ulong)result).ToArray(), (body ?? new ProtoWriter()).ToArray()));

            public async ValueTask DisposeAsync()
            {
                await Server.DisposeAsync();
                _http.Dispose();
            }
        }

        private static byte[] Incoming(string text, int type = 1, uint ordinal = 0, bool echo = false)
        {
            var body = new ProtoWriter().Fixed64(1, KaiId).Number(2, (ulong)type).Text(4, text).Fixed32(5, At).Number(6, ordinal).Flag(7, echo);
            return SteamFrame.Write(SteamFrame.ServiceNotice, new ProtoWriter().Text(12, "FriendMessagesClient.IncomingMessage#1").ToArray(), body.ToArray());
        }

        /// <summary>Connected, with what it says in the queue; ends when the returned source is cancelled.</summary>
        private static async Task<(ConcurrentQueue<ChatEvent> Said, Task Running, CancellationTokenSource Leave)> UpAsync(Steam steam, bool online = true)
        {
            var said = new ConcurrentQueue<ChatEvent>();
            var up = new TaskCompletionSource();
            var leave = new CancellationTokenSource();
            var running = steam.RunAsync(e => { said.Enqueue(e); if (e.Kind == ChatEventKind.Connected) up.TrySetResult(); }, leave.Token, online);
            Assert.Same(up.Task, await Task.WhenAny(up.Task, running, Task.Delay(Soon)));
            return (said, running, leave);
        }

        private static async Task UntilAsync(Func<bool> so)
        {
            var end = DateTime.UtcNow + Soon;
            while (!so())
            {
                Assert.True(DateTime.UtcNow < end, "it didn't happen in time");
                await Task.Delay(20);
            }
        }

        [Fact]
        public async Task MessagesArriveAndLeavingSaysGoodbye()
        {
            await using var steam = new Steam();
            steam.OnUp = async peer =>
            {
                await peer.SendAsync(Pack(true, Incoming("hey 🎮"), Incoming("", type: 2)));
                await peer.SendAsync(Incoming("from my phone", ordinal: 1, echo: true));
                await peer.SendAsync(Incoming("", type: 6)); // they left the conversation: nothing to say
            };
            var (said, running, leave) = await UpAsync(steam);
            await UntilAsync(() => said.Count >= 4);
            leave.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Soon));
            await UntilAsync(() => steam.Got.Any(f => f.Kind == SteamFrame.LogOff));

            Assert.Empty(steam.Server.Faults);
            var all = said.ToArray();
            Assert.Equal(new[] { ChatEventKind.Connected, ChatEventKind.Message, ChatEventKind.Typing, ChatEventKind.Message }, all.Select(e => e.Kind));
            Assert.Equal((Kai, Kai, "hey 🎮", $"{At}:0:2"), (all[1].FriendId, all[1].Message!.SenderId, all[1].Message!.Text, all[1].Message!.Id));
            Assert.Equal((Kai, Me, $"{At}:1:1"), (all[3].FriendId, all[3].Message!.SenderId, all[3].Message!.Id)); // the player's own, still with that friend

            var got = steam.Got.ToArray();
            Assert.Equal(new[] { SteamFrame.LogOn, SteamFrame.ChangeStatus, SteamFrame.LogOff }, got.Select(f => f.Kind));
            Assert.Equal((MeId, 1234ul), (got[1].Header.Number(1)!.Value, got[1].Header.Number(2)!.Value));
            Assert.Equal(new byte[] { 8, 1 }, got[1].Body.ToArray()); // online, and nothing else: a name would rename the player
        }

        [Fact]
        public async Task TheStatusIsLeftAloneWhenThePlayerWantsThat()
        {
            await using var steam = new Steam { Heartbeat = 5 };
            var (_, running, leave) = await UpAsync(steam, online: false);
            await UntilAsync(() => steam.Got.Count >= 2);
            leave.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Soon));
            Assert.Equal(new[] { SteamFrame.LogOn, SteamFrame.Heartbeat }, steam.Got.Take(2).Select(f => f.Kind));
        }

        [Theory]
        [InlineData(5, ChatStop.SignInEnded)]
        [InlineData(15, ChatStop.Refused)]
        [InlineData(43, ChatStop.Refused)]
        [InlineData(2, ChatStop.Refused)]
        [InlineData(84, ChatStop.TooMuch)]
        [InlineData(48, null)]
        public async Task ARefusedLogonIsNotTriedAgain(int result, object? why)
        {
            await using var steam = new Steam { LogonResult = result };
            var said = new ConcurrentQueue<ChatEvent>();
            var ex = await Record.ExceptionAsync(() => steam.RunAsync(said.Enqueue).WaitAsync(Soon));
            if (why is ChatStop stop) Assert.Equal(stop, Assert.IsType<ChatRefusedException>(ex).Why);
            else Assert.IsType<IOException>(ex);
            Assert.Empty(said);
            Assert.Single(steam.Got); // the logon, and nothing after the no
            Assert.DoesNotContain("NONCE", ex!.Message);
        }

        [Fact]
        public async Task AnotherConnectionInItsPlaceIsNotFoughtOver()
        {
            await using var steam = new Steam();
            steam.OnUp = peer => peer.SendAsync(SteamFrame.Write(SteamFrame.LoggedOff, [], new ProtoWriter().Number(1, 34).ToArray()));
            var ex = await Assert.ThrowsAsync<ChatRefusedException>(() => steam.RunAsync(_ => { }).WaitAsync(Soon));
            Assert.Equal(ChatStop.Elsewhere, ex.Why);
            Assert.Equal(1, steam.Logons);
        }

        [Fact]
        public async Task TheInboxAndAConversationAreRead()
        {
            await using var steam = new Steam();
            steam.OnCall = async (peer, frame, name, job) =>
            {
                var ask = frame.Fields();
                if (name == "FriendMessages.GetActiveMessageSessions#1")
                    await Steam.AnswerAsync(peer, job, 1, new ProtoWriter()
                        .Bytes(1, new ProtoWriter().Number(1, 2).Number(2, At).Number(4, 3).ToArray())
                        .Bytes(1, new ProtoWriter().Number(1, 7).Number(2, At).ToArray()));
                else
                {
                    Assert.Equal("FriendMessages.GetRecentMessages#1", name);
                    Assert.Equal((MeId, KaiId), (ask.Number(1), ask.Number(2)));
                    ProtoWriter One(uint account, uint time, uint ordinal, string text) => new ProtoWriter().Number(1, account).Number(2, time).Text(3, text).Number(4, ordinal);
                    if (ask.Number(8) == null)
                        await Steam.AnswerAsync(peer, job, 1, new ProtoWriter().Bytes(1, One(1, At, 1, "two").ToArray()).Bytes(1, One(2, At, 0, "one").ToArray()).Flag(4, true));
                    else
                    {
                        Assert.Equal(((ulong)At, null), (ask.Number(8)!.Value, ask.Number(9)));
                        await Steam.AnswerAsync(peer, job, 1);
                    }
                }
            };
            var (_, _, leave) = await UpAsync(steam);
            var inbox = await steam.Session.InboxAsync(Me).WaitAsync(Soon);
            Assert.Equal(new[] { (Kai, false, Kai), ("76561197960265735", true, Me) }, inbox.Select(c => (c.FriendId, c.ServiceRead, c.Last!.SenderId)));
            var page = await steam.Session.ConversationAsync(Kai, null, 30).WaitAsync(Soon);
            Assert.Equal(new[] { "one", "two" }, page.Messages.Select(m => m.Text));
            Assert.Null((await steam.Session.ConversationAsync(Kai, page.Continuation, 30).WaitAsync(Soon)).Continuation);
            Assert.Empty(steam.Server.Faults);
            leave.Cancel();
        }

        [Theory]
        [InlineData(1, ChatSend.Accepted)]
        [InlineData(15, ChatSend.NotAllowed)]
        [InlineData(84, ChatSend.TooFast)]
        [InlineData(16, ChatSend.Unanswered)]
        [InlineData(8, ChatSend.Failed)]
        [InlineData(0, ChatSend.Unanswered)] // the connection ends instead of an answer
        public async Task AMessageIsSentOnceWhateverComesOfIt(int result, object end)
        {
            await using var steam = new Steam();
            steam.OnCall = (peer, _, _, job) => result == 0 ? peer.CloseAsync() : Steam.AnswerAsync(peer, job, result, new ProtoWriter().Number(2, At).Number(3, 4));
            var (_, running, leave) = await UpAsync(steam);
            var (what, message, _) = await steam.Session.SendAsync(Kai, "a [b] c").WaitAsync(Soon);
            Assert.Equal(end, what);
            Assert.Equal(result == 1 ? $"{At}:4:1" : null, message?.Id);
            leave.Cancel();
            await Record.ExceptionAsync(() => running.WaitAsync(Soon));

            var sent = Assert.Single(steam.Got, f => f.Kind == SteamFrame.ServiceCall).Fields();
            Assert.Equal((KaiId, 1ul, "a \\[b] c", 1ul), (sent.Number(1)!.Value, sent.Number(2)!.Value, sent.Text(3), sent.Number(4)!.Value));
            Assert.Equal(16, sent.Text(8)!.Length);
            // Nothing goes once it is over.
            Assert.Equal(ChatSend.Failed, (await steam.Session.SendAsync(Kai, "later")).End);
            Assert.Single(steam.Got, f => f.Kind == SteamFrame.ServiceCall);
        }

        [Fact]
        public async Task SteamsServerListRefusedStopsBeforeAnySignInIsUsed()
        {
            await using var steam = new Steam();
            steam.Server.OnRequest = (_, _) => (429, "");
            var ex = await Assert.ThrowsAsync<ChatRefusedException>(() => steam.RunAsync(_ => { }).WaitAsync(Soon));
            Assert.Equal((ChatStop.TooMuch, 0), (ex.Why, steam.Logons));
        }
    }
}
