using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Epic's chat against a stand-in on this machine, with invented accounts and keys made here.</summary>
    public sealed class EpicChatTests
    {
        private const string Me = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", Kai = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", Talk = "TESTconversation0001", Kid = "20230621";
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(15);
        private static readonly byte[] EpicSeed = Seed(100), MySeed = Seed(0), KaiSeed = Seed(50);
        private static readonly DateTimeOffset Now = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);
        private static readonly Dictionary<string, byte[]> Epic = new() { [Kid] = EpicChatData.PublicKey(EpicSeed) };

        private static byte[] Seed(int from) => Enumerable.Range(from, 32).Select(i => (byte)i).ToArray();

        // ── Signing ─────────────────────────────────────────────────────

        [Fact]
        public void AMessageIsSignedByteForByteAsEpicsOwnChatDoes()
        {
            Assert.Equal("A6EHv/POEL4dcN0Y50vAmWfk1jCbpQ1fHdyGZBJVMbg=", Convert.ToBase64String(EpicChatData.PublicKey(MySeed)));
            string body = EpicChatData.Body("0d4c2b1a-5e6f-4a7b-8c9d-0e1f2a3b4c5d", Me, Talk, "héllo 😀 <b> & \"q\"", DateTimeOffset.FromUnixTimeMilliseconds(1792001306956));
            using var said = JsonDocument.Parse(Convert.FromBase64String(body));
            Assert.Equal(new[] { "mid", "sid", "rid", "msg", "tst", "seq", "rec", "mts", "cty" }, said.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal("héllo 😀 <b> & \"q\"", said.RootElement.GetProperty("msg").GetString());
            const string vector = "eyJtaWQiOiIwZDRjMmIxYS01ZTZmLTRhN2ItOGM5ZC0wZTFmMmEzYjRjNWQiLCJzaWQiOiJhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYWFhYSIsInJpZCI6IlRFU1Rjb252ZXJzYXRpb24wMDAxIiwibXNnIjoiaMOpbGxvIPCfmIAgPGI+ICYgXCJxXCIiLCJ0c3QiOjE3OTIwMDEzMDY5NTYsInNlcSI6MSwicmVjIjpmYWxzZSwibXRzIjpbXSwiY3R5IjoiUGVyc2lzdGVudCJ9";
            Assert.Equal("3fgHuXCCTMN1eky2Spiz1UMbDYklH9T1BE7vAzbDazAfAM6GCaJbQEGqVmYjq45gdiSU+X70/vxeEreH5i4dDw==", EpicChatData.Sign(vector, MySeed));
            // Without a conversation yet, the message doesn't name one.
            using var first = JsonDocument.Parse(Convert.FromBase64String(EpicChatData.Body("m", Me, null, "hi", Now)));
            Assert.False(first.RootElement.TryGetProperty("rid", out _));
        }

        private static string Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static string Certificate(string account, byte[] seed, DateTimeOffset until, byte[]? by = null, string kid = Kid)
        {
            string claims = JsonSerializer.Serialize(new { account_id = account, generated = 1, key_guid = "g", kid, key = Convert.ToBase64String(EpicChatData.PublicKey(seed)), expiration = until.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss") + ".123456789Z", type = "legacy" });
            string head = Url(Encoding.ASCII.GetBytes("""{"alg":"EdDSA","typ":"JWT"}""")) + "." + Url(Encoding.UTF8.GetBytes(claims));
            var signer = new Ed25519Signer();
            signer.Init(true, new Ed25519PrivateKeyParameters(by ?? EpicSeed));
            var data = Encoding.ASCII.GetBytes(head);
            signer.BlockUpdate(data, 0, data.Length);
            return head + "." + Url(signer.GenerateSignature());
        }

        [Fact]
        public void OnlyWhatItsSenderSignedIsShown()
        {
            string body = EpicChatData.Body("m", Kai, Talk, "hey", Now), signature = EpicChatData.Sign(body, KaiSeed), good = Certificate(Kai, KaiSeed, Now.AddDays(10));
            string? Check(string? b = null, string? s = null, string? c = null, string from = Kai, string talk = Talk) => EpicChatData.Checked(b ?? body, s ?? signature, c ?? good, from, talk, Epic, Now);
            Assert.Equal("hey", Check());
            Assert.Null(Check(b: EpicChatData.Body("m", Kai, Talk, "hex", Now)));                     // changed on the way
            Assert.Null(Check(s: EpicChatData.Sign(body, MySeed)));                                   // signed by somebody else
            Assert.Null(Check(s: "nonsense"));
            Assert.Null(Check(c: Certificate(Kai, KaiSeed, Now.AddDays(-1))));                        // run out
            Assert.Null(Check(c: Certificate(Kai, KaiSeed, Now.AddDays(1), by: KaiSeed)));            // not Epic's word
            Assert.Null(Check(c: Certificate(Kai, KaiSeed, Now.AddDays(1), kid: "other")));
            Assert.Null(Check(c: Certificate(Me, KaiSeed, Now.AddDays(1))));                          // another account's key
            Assert.Null(Check(from: Me));
            Assert.Null(Check(talk: "TESTconversation0002"));                                         // taken from another conversation
            Assert.Null(EpicChatData.Checked(body, null, null, Kai, Talk, Epic, Now));
            string posing = EpicChatData.Body("m", Me, Talk, "hey", Now);
            Assert.Null(Check(b: posing, s: EpicChatData.Sign(posing, KaiSeed)));                      // says it is from the player
        }

        [Fact]
        public void AKeyIsForOneAccountAndHalfItsCertificatesLife()
        {
            var key = new EpicChatKey(Me, MySeed, Now, "a.b.c");
            var kept = EpicChatKey.Load(key.Save())!;
            Assert.Equal((Me, Now, "a.b.c"), (kept.Account, kept.Made, kept.Certificate));
            Assert.Equal(MySeed, kept.Seed);
            Assert.True(kept.Usable(Me, Now.AddDays(29)));
            Assert.False(kept.Usable(Me, Now.AddDays(30)));
            Assert.False(kept.Usable(Kai, Now));
            Assert.False(kept.Usable(Me, Now.AddDays(-2))); // the clock was wrong when it was made, or is now
            foreach (string? bad in new[] { null, "", "-", "a|b|c|d", $"{Me}|AAAA|5|x", $"{Me}|{Convert.ToBase64String(MySeed)}|999999999999999|x" }) Assert.Null(EpicChatKey.Load(bad));
            Assert.DoesNotContain(Convert.ToBase64String(MySeed), key.ToString());
        }

        [Theory]
        [InlineData("""{"values":[{"settingName":"text","effectiveValue":"friends"}]}""", true)]
        [InlineData("""{"settingName":"text","effectiveValue":"everybody","allowed":true}""", true)]
        [InlineData("""{"settingName":"text","effectiveValue":"everybody","allowed":false,"denyReason":"x"}""", false)]
        [InlineData("""{"a":{"settingName":"text","effectiveValue":"nobody"}}""", false)]
        [InlineData("""{"settingName":"voice","effectiveValue":"friends"}""", null)]
        [InlineData("""{"settingName":"text","effectiveValue":"something new"}""", null)]
        [InlineData("""{}""", null)]
        [InlineData("<html>", null)]
        public void ChatIsOnlyUsedWhereEpicsSettingsSayItMayBe(string json, bool? may) => Assert.Equal(may, EpicChatData.MayChat(json));

        [Fact]
        public void AFrameEndsItsHeadAtTheFirstEmptyLine()
        {
            var frames = StompFrame.Read(Encoding.UTF8.GetBytes("\nMESSAGE\ntype:a:b\n\none\n\ntwo\0\n\nERROR\r\nx:1\r\n\r\nno\0"));
            Assert.Equal(new[] { ("MESSAGE", "one\n\ntwo"), ("ERROR", "no") }, frames.Select(f => (f.Command, f.Body)));
            Assert.Equal(("a:b", "1"), (frames[0].Headers["type"], frames[1].Headers["x"]));
            Assert.Empty(StompFrame.Read("\n"u8.ToArray()));
        }

        // ── A stand-in for Epic ─────────────────────────────────────────

        private sealed class Service : IAsyncDisposable
        {
            public readonly ChatStandIn Server = new();
            public readonly HttpClient Http = new();
            public readonly EpicChatSession Session;
            public readonly ConcurrentQueue<string> Got = new();
            public readonly ConcurrentQueue<(string Path, string Body)> Posted = new();
            public string Setting = "friends", Account = Me;
            public bool Has = true;
            public Func<string, (int, string)?>? Instead;
            public Func<ChatStandIn.Peer, Task>? OnUp;

            public Service(EpicChatSession.RefusedToken? refused = null)
            {
                Server.OnRequest = (request, body) =>
                {
                    string path = request.RawUrl!;
                    // As Epic's: a caller without a name gets a web page, whatever its sign-in.
                    if (string.IsNullOrEmpty(request.UserAgent)) return (403, "<html>blocked</html>");
                    if (request.Headers["Authorization"] != "Bearer TOKEN") return (401, "");
                    if (request.HttpMethod == "POST") Posted.Enqueue((path, body));
                    if (Instead?.Invoke(path) is { } other) return other;
                    if (path.StartsWith("/settings/")) return (200, $$"""{"settingName":"text","effectiveValue":"{{Setting}}"}""");
                    if (path == "/keys/signing") return (200, $$"""{"keys":[{"kty":"EC","crv":"P-256","kid":"1","x":"AA"},{"kty":"OKP","crv":"Ed25519","kid":"{{Kid}}","x":"{{Url(Epic[Kid])}}"}]}""");
                    if (path == "/keys/")
                    {
                        using var asked = JsonDocument.Parse(body);
                        return (200, JsonSerializer.Serialize(new { jwt = Certify(Convert.FromBase64String(asked.RootElement.GetProperty("key").GetString()!)) }));
                    }
                    if (path.Contains("/conversations/dm/")) return (200, Has ? $$"""{"conversationId":"{{Talk}}","type":"dm"}""" : """{"type":"dm","active":true}""");
                    if (request.HttpMethod == "POST")
                    {
                        Has = true;
                        return (201, $$"""{"conversationId":"{{Talk}}","msgId":"TESTmessage0009","createdAt":"2026-12-20T18:08:25.783Z"}""");
                    }
                    return (404, """{"errorCode":"errors.com.epicgames.social.chat.conversation_not_found","errorMessage":"a name"}""");
                };
                Server.OnSocket = async (peer, request) =>
                {
                    Agents.Enqueue(request.UserAgent);
                    while (await peer.ReadTextAsync() is { } text)
                    {
                        Got.Enqueue(text);
                        if (text.StartsWith("CONNECT\n")) await peer.SendAsync("CONNECTED\nversion:1.2\nheart-beat:0,45000\n\n\0");
                        else if (text.StartsWith("SUBSCRIBE\n"))
                        {
                            await peer.SendAsync("MESSAGE\nsubscription:sub-0\n\n{\"type\":\"core.connect.v1.connected\"}\0");
                            if (OnUp != null) await OnUp(peer);
                        }
                    }
                };
                Session = new EpicChatSession(Http, Me, () => Task.FromResult<(string, string)?>(("TOKEN", Account)),
                    new EpicChatSession.Places(Server.Http + "/chat", Server.Http + "/keys/", Server.Http + "/settings/", Server.Ws + "/live"), refused);
            }

            public readonly ConcurrentQueue<string?> Agents = new();
            public string? CertifyFor;

            private string Certify(byte[] open)
            {
                string claims = JsonSerializer.Serialize(new { account_id = CertifyFor ?? Me, kid = Kid, key = Convert.ToBase64String(open), expiration = DateTimeOffset.UtcNow.AddDays(60).ToString("o") });
                string head = "e30." + Url(Encoding.UTF8.GetBytes(claims));
                var signer = new Ed25519Signer();
                signer.Init(true, new Ed25519PrivateKeyParameters(EpicSeed));
                signer.BlockUpdate(Encoding.ASCII.GetBytes(head), 0, head.Length);
                return head + "." + Url(signer.GenerateSignature());
            }

            public async ValueTask DisposeAsync()
            {
                await Server.DisposeAsync();
                Http.Dispose();
            }
        }

        private static object Written(string id, string from, byte[] seed, string text, bool nested, byte[]? signedWith = null)
        {
            string body = EpicChatData.Body("m", from, Talk, text, Now);
            var metadata = new { Pub = Certificate(from, seed, DateTimeOffset.UtcNow.AddDays(20)), Sig = EpicChatData.Sign(body, signedWith ?? seed), TmV = "2" };
            const string at = "2026-12-20T18:05:43.889Z";
            return nested ? new { body, senderId = from, msgId = id, createdAt = at, metadata } : new { type = "social.chat.v1.NEW_MESSAGE", msgId = id, senderId = from, createdAt = at, metadata, message = new { body } };
        }

        private static string Said(string id, string from, byte[] seed, string text, byte[]? signedWith = null) => "MESSAGE\nsubscription:sub-0\n\n"
            + JsonSerializer.Serialize(new { type = "social.chat.v1.NEW_MESSAGE", payload = new { conversation = new { conversationId = Talk, type = "dm" }, message = Written(id, from, seed, text, nested: true, signedWith) } }) + "\0";

        private static async Task<(ConcurrentQueue<ChatEvent> Said, Task Running, CancellationTokenSource Leave)> UpAsync(Service epic)
        {
            var said = new ConcurrentQueue<ChatEvent>();
            var up = new TaskCompletionSource();
            var leave = new CancellationTokenSource();
            var running = epic.Session.RunAsync(e => { said.Enqueue(e); if (e.Kind == ChatEventKind.Connected) up.TrySetResult(); }, leave.Token);
            Assert.Same(up.Task, await Task.WhenAny(up.Task, running, Task.Delay(Soon)));
            return (said, running, leave);
        }

        [Fact]
        public async Task MessagesArriveAndNothingIsRegisteredOrSaidForReading()
        {
            await using var epic = new Service();
            epic.OnUp = async peer =>
            {
                await peer.SendAsync(Encoding.UTF8.GetBytes(Said("one", Kai, KaiSeed, "hey 🎮\n\nthere")), pieces: 4);
                await peer.SendAsync(Said("forged", Kai, KaiSeed, "not from Kai", signedWith: MySeed));
                await peer.SendAsync(Said("two", Me, MySeed, "from my phone"));
            };
            var (said, running, leave) = await UpAsync(epic);
            var end = DateTime.UtcNow + Soon;
            while (said.Count < 3 && DateTime.UtcNow < end) await Task.Delay(20);
            leave.Cancel();
            await Assert.ThrowsAnyAsync<Exception>(() => running.WaitAsync(Soon));

            Assert.Empty(epic.Server.Faults);
            Assert.Equal(new (string?, string?, string?)[] { (null, null, null), (Kai, Talk, "hey 🎮\n\nthere"), (null, Talk, "from my phone") }, said.Select(e => (e.FriendId, e.ConversationId, e.Message?.Text)));
            Assert.Empty(epic.Posted);
            Assert.Contains($"/account/{Me}\n", epic.Got.ToArray()[1]);
            Assert.Equal(2, epic.Got.Count); // nothing about being online
            Assert.Equal(new[] { EpicChatSession.Agent }, epic.Agents);
        }

        [Theory]
        [InlineData("<html>somebody</html>", "Epic chat setting: 403, no code, no content type, answer not JSON (21 characters)")]
        [InlineData("""{"error":{"message":"somebody"}}""", "Epic chat setting: 403, no code, no content type, answer {error: {message: string}}")]
        [InlineData("""{"errorCode":"errors.com.epicgames.k3s.x","errorMessage":"somebody"}""", "Epic chat setting: 403, errors.com.epicgames.k3s.x")]
        public async Task ARefusalIsLoggedByItsKindNotItsWords(string body, string logged)
        {
            await using var epic = new Service { Instead = _ => (403, body) };
            var ex = await Assert.ThrowsAsync<ChatRefusedException>(() => epic.Session.RunAsync(_ => { }, default).WaitAsync(Soon));
            Assert.Equal(logged, ex.Message);
        }

        [Fact]
        public void TheSettingIsReadFromAnAnswerShapedLikeEpics() => Assert.True(EpicChatData.MayChat("""
            {"response":{"settings":[{"namespace":"chat","settingName":"text","preferredValue":"friends","effectiveValue":"friends","effectiveSource":"default",
            "definition":{"namespace":"chat","settingName":"text","options":[{"value":"nobody"}],"ageBracket":{"defaultValue":"friends"}}}]},"meta":{"requestId":"x"}}
            """));

        [Theory]
        [InlineData("nobody", 0, ChatStop.TurnedOff)]
        [InlineData("who knows", 0, ChatStop.Refused)]
        [InlineData("friends", 403, ChatStop.Refused)]
        [InlineData("friends", 429, ChatStop.TooMuch)]
        public async Task ANoIsTakenBeforeAnythingIsConnectedTo(string setting, int status, object why)
        {
            await using var epic = new Service { Setting = setting };
            if (status != 0) epic.Instead = _ => (status, """{"errorCode":"errors.com.epicgames.common.missing_permission","errorMessage":"somebody"}""");
            var ex = await Assert.ThrowsAsync<ChatRefusedException>(() => epic.Session.RunAsync(_ => { }, default).WaitAsync(Soon));
            Assert.Equal(why, ex.Why);
            Assert.DoesNotContain("somebody", ex.Message);
            Assert.Empty(epic.Got);
            Assert.Single(epic.Server.Asked);
        }

        [Fact]
        public async Task AnotherAccountsSignInIsNotUsed()
        {
            await using var epic = new Service { Account = Kai };
            var ex = await Assert.ThrowsAsync<ChatRefusedException>(() => epic.Session.RunAsync(_ => { }, default).WaitAsync(Soon));
            Assert.Equal(ChatStop.SignInEnded, ex.Why);
            Assert.Empty(epic.Server.Asked);
        }

        [Theory]
        [InlineData(4019, false)]
        [InlineData(4001, true)]
        public async Task EpicEndingTheConnectionIsARefusalUnlessItMeansLater(int code, bool refused)
        {
            await using var epic = new Service { OnUp = peer => peer.SendAsync($"ERROR\n\n{{\"statusCode\":{code},\"message\":\"somebody\"}}\0") };
            var ex = await Record.ExceptionAsync(() => epic.Session.RunAsync(_ => { }, default).WaitAsync(Soon));
            Assert.Equal(refused ? typeof(ChatRefusedException) : typeof(IOException), ex!.GetType());
            Assert.DoesNotContain("TOKEN", ex.ToString());
            Assert.DoesNotContain("somebody", ex.ToString());
        }

        [Fact]
        public async Task TheInboxAndAConversationAreRead()
        {
            await using var epic = new Service();
            epic.Instead = path => path.Contains("/conversations?") ? (200, JsonSerializer.Serialize(new { conversations = new object[]
                {
                    new { conversationId = Talk, type = "dm", members = new[] { Me, Kai }, unreadCount = 2, lastMessage = Written("m2", Kai, KaiSeed, "two", nested: false) },
                    new { conversationId = "TESTgroup", type = "group", members = new[] { Me, Kai } },
                } }))
                : path.Contains("/messages?") ? (200, JsonSerializer.Serialize(new { page = new object[]
                {
                    Written("m2", Kai, KaiSeed, "two", nested: false), Written("forged", Kai, KaiSeed, "no", nested: false, signedWith: MySeed), Written("m1", Me, MySeed, "one", nested: false),
                    new { type = "social.chat.v1.REPORTABILITY_CHANGE", system = true, msgId = "m0", createdAt = "2026-12-20T18:00:00.000Z" },
                }, hasNextPage = true }))
                : null;
            var (_, _, leave) = await UpAsync(epic);
            var one = Assert.Single(await epic.Session.InboxAsync().WaitAsync(Soon));
            Assert.Equal((Kai, Talk, false, "two"), (one.FriendId, one.Id, one.ServiceRead, one.Last!.Text));
            var (page, dropped) = await epic.Session.ConversationAsync(Kai, null).WaitAsync(Soon);
            Assert.Equal(new[] { "one", "two" }, page.Messages.Select(m => m.Text));
            Assert.Equal(("m0", 1), (page.Continuation, dropped));
            Assert.Empty(epic.Posted); // nothing is marked as read either
            leave.Cancel();
        }

        [Fact]
        public async Task TheFirstMessageMakesTheConversationAndTheNextGoesInIt()
        {
            await using var epic = new Service { Has = false };
            var (_, _, leave) = await UpAsync(epic);
            Assert.Empty((await epic.Session.ConversationAsync(Kai, null).WaitAsync(Soon)).Page.Messages);
            var kept = new Kept();
            Task<EpicChatKey?> Key() => kept.ForAsync(Me, seed => epic.Session.RegisterAsync(seed), () => DateTimeOffset.UtcNow);

            Assert.Equal((ChatSend.Accepted, "201, message id given"), await epic.Session.SendAsync(Kai, "hi <3", Key, () => true).WaitAsync(Soon));
            Assert.DoesNotContain(Convert.ToBase64String(EpicChatKey.Load(kept.Values[EpicChatKeys.Key])!.Seed), epic.Posted.First().Body); // only the public half goes
            Assert.Equal(ChatSend.Accepted, (await epic.Session.SendAsync(Kai, "again", Key, () => true).WaitAsync(Soon)).End);

            var sent = epic.Posted.Skip(1).ToArray();
            Assert.Equal(2, sent.Length);
            Assert.StartsWith($"/chat/dm/{Me}/{Kai}?sourceMsgId=", sent[0].Path);
            Assert.StartsWith($"/chat/conversations/{Talk}/messages?fromAccountId={Me}&sourceMsgId=", sent[1].Path);
            string? Read(int i, string? conversation)
            {
                using var doc = JsonDocument.Parse(sent[i].Body);
                var meta = doc.RootElement.GetProperty("metadata");
                string body = doc.RootElement.GetProperty("message").GetProperty("body").GetString()!;
                using var inside = JsonDocument.Parse(Convert.FromBase64String(body));
                Assert.Equal(conversation, inside.RootElement.TryGetProperty("rid", out var rid) ? rid.GetString() : null);
                Assert.EndsWith("sourceMsgId=" + inside.RootElement.GetProperty("mid").GetString(), sent[i].Path);
                return EpicChatData.Checked(body, meta.GetProperty("Sig").GetString(), meta.GetProperty("Pub").GetString(), Me, conversation, Epic, DateTimeOffset.UtcNow);
            }
            Assert.Equal("hi <3", Read(0, null));
            Assert.Equal("again", Read(1, Talk));
            leave.Cancel();
        }

        [Theory]
        [InlineData(400, ChatSend.Failed)]
        [InlineData(403, ChatSend.NotAllowed)]
        [InlineData(429, ChatSend.TooFast)]
        [InlineData(503, ChatSend.Unanswered)]
        public async Task AMessageIsSentOnceWhateverComesOfIt(int status, object end)
        {
            await using var epic = new Service();
            epic.Instead = path => path.Contains("/messages?") ? (status, """{"errorCode":"errors.x","errorMessage":"somebody"}""") : null;
            var (_, _, leave) = await UpAsync(epic);
            var (what, detail) = await epic.Session.SendAsync(Kai, "hi", AnyKey, () => true).WaitAsync(Soon);
            Assert.Equal(end, what);
            Assert.Equal($"{status}, errors.x", detail);
            Assert.Single(epic.Posted);
            leave.Cancel();
        }

        private static Task<EpicChatKey?> AnyKey() => Task.FromResult<EpicChatKey?>(new EpicChatKey(Me, MySeed, DateTimeOffset.UtcNow, "c"));

        [Fact]
        public async Task TurnedOffOrNotReadyNothingGoesAndNoKeyIsAskedFor()
        {
            await using var epic = new Service();
            var (_, _, leave) = await UpAsync(epic);
            Assert.Equal(ChatSend.Failed, (await epic.Session.SendAsync(Kai, "hi", AnyKey, () => false).WaitAsync(Soon)).End);
            Assert.Equal(ChatSend.Failed, (await epic.Session.SendAsync(Kai, "hi", () => Task.FromResult<EpicChatKey?>(null), () => true).WaitAsync(Soon)).End);
            epic.Instead = path => path.Contains("/dm/") ? (503, "") : null;
            await using var other = new Service { Instead = epic.Instead };
            var (_, _, leaveOther) = await UpAsync(other);
            int asked = 0;
            Assert.Equal(ChatSend.Failed, (await other.Session.SendAsync(Kai, "hi", () => { asked++; return AnyKey(); }, () => true).WaitAsync(Soon)).End);
            Assert.Equal(0, asked);
            Assert.Empty(epic.Posted);
            Assert.Empty(other.Posted);
            leave.Cancel();
            leaveOther.Cancel();
        }

        [Fact]
        public async Task TheSameTokenRefusedTwiceIsASignInEndedOnTheNextConnectionToo()
        {
            var refused = new EpicChatSession.RefusedToken();
            async Task<Exception?> Try()
            {
                await using var epic = new Service(refused) { Instead = _ => (401, "") };
                return await Record.ExceptionAsync(() => epic.Session.RunAsync(_ => { }, default).WaitAsync(Soon));
            }
            Assert.IsType<HttpRequestException>(await Try());
            await Task.Delay(50); // later than the first answer, by a coarse clock
            Assert.Equal(ChatStop.SignInEnded, Assert.IsType<ChatRefusedException>(await Try()).Why);
        }

        [Fact]
        public void HalfAnEmojiInOneMessageLeavesTheRestReadable()
        {
            string odd = Convert.ToBase64String(Encoding.ASCII.GetBytes($$"""{"mid":"m","sid":"{{Kai}}","rid":"{{Talk}}","msg":"\ud83d"}"""));
            Assert.Null(EpicChatData.Checked(odd, EpicChatData.Sign(odd, KaiSeed), Certificate(Kai, KaiSeed, Now.AddDays(1)), Kai, Talk, Epic, Now));
            Assert.Null(EpicChatData.Event("{\"type\":\"\\ud83d\"}", Me, Epic, Now));
        }

        // ── The key kept on this device ─────────────────────────────────

        private sealed class Kept
        {
            public readonly Dictionary<string, string> Values = new();
            public bool Full, Unreadable;
            public readonly EpicChatKeys Keys;

            /// <summary>While set, what is stored counts for reading, and whether it was kept isn't said yet.</summary>
            public TaskCompletionSource<bool>? Slow;

            /// <summary>For a message sent off now.</summary>
            public Task<EpicChatKey?> ForAsync(string me, Func<byte[], Task<string>> register, Func<DateTimeOffset> now) => Keys.ForAsync(me, register, now, Keys.Forgotten);

            public Kept(Func<TimeSpan, Task>? wait = null) => Keys = new EpicChatKeys(name => Task.FromResult(Unreadable ? default : Secret.Of(Values.GetValueOrDefault(name))), (name, value) =>
            {
                if (value != null && Full) return Task.FromResult(false); // as SecretStore: what was stored before stays
                if (value != null) Values[name] = value;
                else Values.Remove(name);
                return Slow?.Task ?? Task.FromResult(true);
            }, _ => { }, wait ?? (_ => new TaskCompletionSource().Task));
        }

        [Fact]
        public async Task ALostAnswerIsAskedForAgainWithTheSameKeyForADay()
        {
            var kept = new Kept();
            var now = Now;
            var asked = new List<string>();
            Task<string> Lost(byte[] seed) { asked.Add(Convert.ToBase64String(seed)); throw new IOException(); }
            Assert.Null(await kept.ForAsync(Me, Lost, () => now));
            now += TimeSpan.FromHours(23);
            Assert.Null(await kept.ForAsync(Me, Lost, () => now));
            Assert.Single(asked.Distinct());
            now += TimeSpan.FromHours(2);
            var key = await kept.ForAsync(Me, seed => { asked.Add(Convert.ToBase64String(seed)); return Task.FromResult("cert"); }, () => now);
            Assert.Equal((2, "cert", now), (asked.Distinct().Count(), key!.Certificate, key.Made));
            Assert.Equal(new[] { EpicChatKeys.Key }, kept.Values.Keys);
            // From now on nothing is asked, until it is replaced at half its life; and if that doesn't work, it is still good.
            now += TimeSpan.FromDays(29);
            Assert.Equal(key.Save(), (await kept.ForAsync(Me, Lost, () => now))!.Save());
            Assert.Equal(3, asked.Count);
            now += TimeSpan.FromDays(2);
            Assert.Equal(key.Save(), (await kept.ForAsync(Me, Lost, () => now))!.Save());
            Assert.Equal(4, asked.Count);
            Assert.Null(await kept.ForAsync(Kai, Lost, () => now)); // never another account's
        }

        [Fact]
        public async Task NoKeyIsRegisteredThatCouldNotBeKeptOrRead()
        {
            int asked = 0;
            Task<string> Never(byte[] _) { asked++; return Task.FromResult("cert"); }
            Assert.Null(await new Kept { Full = true }.ForAsync(Me, Never, () => Now));
            // A renewal that can't be kept isn't asked for either: the key from before goes on being used.
            var kept = new Kept();
            var first = await kept.ForAsync(Me, _ => Task.FromResult("cert"), () => Now);
            kept.Full = true;
            Assert.Equal(first!.Save(), (await kept.ForAsync(Me, Never, () => Now.AddDays(31)))!.Save());
            Assert.Null(await new Kept { Unreadable = true }.ForAsync(Me, Never, () => Now));
            Assert.Equal(0, asked);
        }

        [Fact]
        public async Task TurnedOffWhileEpicIsAskedTheKeyIsNotKept()
        {
            var kept = new Kept();
            var answer = new TaskCompletionSource<string>();
            var asking = kept.ForAsync(Me, _ => answer.Task, () => Now);
            Assert.Single(kept.Values); // stored before Epic is asked
            Assert.True(await kept.Keys.ForgetAsync());
            answer.SetResult("cert");
            Assert.Null(await asking.WaitAsync(Soon));
            Assert.Empty(kept.Values);
        }

        [Fact]
        public async Task EpicIsNotAskedUntilWindowsHasTheKeyForCertain()
        {
            int asked = 0;
            Task<string> Ask(byte[] _) { asked++; return Task.FromResult("cert"); }
            var kept = new Kept { Slow = new() };
            var asking = kept.ForAsync(Me, Ask, () => Now);
            Assert.Equal((1, 0), (kept.Values.Count, asked)); // it counts here already, but could still be refused
            kept.Slow.SetResult(true);
            Assert.NotNull(await asking.WaitAsync(Soon));
            Assert.Equal(1, asked);

            var refused = new Kept { Slow = new() };
            asking = refused.ForAsync(Me, Ask, () => Now);
            refused.Slow.SetResult(false);
            Assert.Null(await asking.WaitAsync(Soon));
            // Neither is a message left waiting for good.
            var late = new Kept(_ => Task.CompletedTask) { Slow = new() };
            Assert.Null(await late.ForAsync(Me, Ask, () => Now).WaitAsync(Soon));
            // The next message finds that key, which still isn't stored for certain.
            Assert.Null(await late.ForAsync(Me, Ask, () => Now).WaitAsync(Soon));
            Assert.Equal((1, 1), (late.Values.Count, asked));
            late.Slow.SetResult(true);
            Assert.NotNull(await late.ForAsync(Me, Ask, () => Now).WaitAsync(Soon));
            Assert.Equal(2, asked);
        }

        [Fact]
        public async Task TurnedOffWhileTheKeyIsBeingStoredEpicIsNotAsked()
        {
            int asked = 0;
            var kept = new Kept { Slow = new() };
            var asking = kept.ForAsync(Me, _ => { asked++; return Task.FromResult("cert"); }, () => Now);
            var forgetting = kept.Keys.ForgetAsync();
            Assert.Empty(kept.Values);
            kept.Slow.SetResult(true);
            Assert.True(await forgetting.WaitAsync(Soon));
            Assert.Null(await asking.WaitAsync(Soon));
            Assert.Equal(0, asked);
        }

        [Fact]
        public async Task TurnedOffBeforeTheKeysTurnNothingIsAskedOrKept()
        {
            int asked = 0;
            var kept = new Kept();
            var answer = new TaskCompletionSource<string>();
            Task<string> Ask(byte[] _) { asked++; return answer.Task; }
            // One message is asking for the key, another waits behind it, and a third still looks up the conversation.
            int before = kept.Keys.Forgotten;
            var first = kept.ForAsync(Me, Ask, () => Now);
            var second = kept.ForAsync(Me, Ask, () => Now);
            Assert.True(await kept.Keys.ForgetAsync());
            answer.SetResult("cert");
            Assert.Null(await first.WaitAsync(Soon));
            Assert.Null(await second.WaitAsync(Soon));
            Assert.Null(await kept.Keys.ForAsync(Me, Ask, () => Now, before).WaitAsync(Soon)); // also with chat on again
            Assert.Equal(1, asked);
            Assert.Empty(kept.Values);
        }

        [Fact]
        public async Task TurnedOffWhileTheSignInIsRenewedNoKeyIsRegistered()
        {
            await using var epic = new Service();
            var (_, _, leave) = await UpAsync(epic);
            await Assert.ThrowsAsync<OperationCanceledException>(() => epic.Session.RegisterAsync(MySeed, () => false).WaitAsync(Soon));
            Assert.Empty(epic.Posted);
            leave.Cancel();
        }

        [Fact]
        public async Task AKeyWindowsRefusedToDeleteIsUsedRatherThanAnotherRegistered()
        {
            var stored = new EpicChatKey(Me, MySeed, Now, "cert");
            int asked = 0, reads = 0;
            var values = new Dictionary<string, string>();
            // Being deleted it counts as gone, and it is back by the time the next key is stored.
            var keys = new EpicChatKeys(name => Task.FromResult(Secret.Of(name == EpicChatKeys.Key ? reads++ == 0 ? null : stored.Save() : values.GetValueOrDefault(name))),
                (name, value) => { if (value != null) values[name] = value; return Task.FromResult(true); }, _ => { });
            var key = await keys.ForAsync(Me, _ => { asked++; return Task.FromResult("other"); }, () => Now, keys.Forgotten).WaitAsync(Soon);
            Assert.Equal((stored.Save(), 0), (key!.Save(), asked));
        }

        /// <summary>Windows' store, holding every read until it opens, as right after a restart.</summary>
        private sealed class LateVault : ISecretVault
        {
            public readonly ManualResetEventSlim Open = new(false);
            public readonly ConcurrentDictionary<string, string> Kept = new();

            public string? Read(string name)
            {
                Open.Wait();
                return Kept.GetValueOrDefault(name);
            }

            public void Write(string name, string? value)
            {
                Open.Wait();
                if (value == null) Kept.TryRemove(name, out _);
                else Kept[name] = value;
            }
        }

        [Fact]
        public async Task AKeyWindowsHasNotGivenYetIsNeverReplacedByAnother()
        {
            var stored = new EpicChatKey(Me, MySeed, Now, "cert");
            var vault = new LateVault();
            vault.Kept[EpicChatKeys.Key] = stored.Save();
            var cache = new SecretCache(vault, _ => { });
            int asked = 0;
            Task<string> Never(byte[] _) { asked++; return Task.FromResult("other"); }
            TimeSpan? patience = TimeSpan.FromMilliseconds(50);
            var keys = new EpicChatKeys(name => cache.AskAsync(name, patience), cache.WriteAsync, _ => { });
            try
            {
                Assert.Null(await keys.ForAsync(Me, Never, () => Now, keys.Forgotten).WaitAsync(Soon)); // not known: nothing is sent
            }
            finally { vault.Open.Set(); }
            patience = null;
            Assert.Equal(stored.Save(), (await keys.ForAsync(Me, Never, () => Now, keys.Forgotten).WaitAsync(Soon))!.Save());
            Assert.Equal(0, asked);

            // Turned off: gone from Windows once the task ends.
            Assert.True(await keys.ForgetAsync().WaitAsync(Soon));
            Assert.Empty(vault.Kept);
        }

        [Fact]
        public async Task AKeyCertifiedForSomebodyElseIsNotUsed()
        {
            await using var epic = new Service { CertifyFor = Kai };
            var (_, _, leave) = await UpAsync(epic);
            await Assert.ThrowsAsync<ChatRefusedException>(() => epic.Session.RegisterAsync(MySeed).WaitAsync(Soon));
            Assert.Single(epic.Posted);
            leave.Cancel();
        }
    }
}
