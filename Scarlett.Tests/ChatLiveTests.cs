using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ChatLiveTests
    {
        private const string Me = "2533274800000001", Kai = "2533274800000002";
        private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

        private static string Frame(string id, string sender, string text, string extra = "", string type = "OneToOne") => $$$"""
            {"messageType":"XboxMessage","channel":{"type":"XboxMessage","id":"{{{Me}}}"},"payload":{"type":"ContentMessage","conversationType":"{{{type}}}",
             "conversationId":"c1","messageId":"{{{id}}}","timestamp":"2026-12-08T12:00:00Z","sender":"{{{sender}}}"{{{extra}}},
             "contentPayload":{ "content":{ "parts":[ { "contentType":"text","version":0,"text":{{{JsonSerializer.Serialize(text)}}} } ] } } } }
            """;

        private static async Task WelcomeAsync(ChatStandIn.Peer peer, string who = Me)
        {
            Assert.Contains("WhoAmI", await peer.ReadTextAsync());
            await peer.SendAsync($$"""{"messageType":"WhoAmI","senderXuid":"{{who}}"}""");
            string? join = await peer.ReadTextAsync();
            if (join == null) return;
            Assert.Contains("\"id\":\"" + Me + "\"", join);
            await peer.SendAsync("""{"messageType":"UserInfo"}""");
            await peer.SendAsync("""{"messageType":"JoinChannel"}""");
        }

        // ── Xbox's live messages, against a stand-in ────────────────────

        [Fact]
        public async Task XboxMessagesArriveWithTheirFriendAndEverythingElseIsPassedOver()
        {
            await using var server = new ChatStandIn { Protocol = "chat" };
            server.OnRequest = (r, _) => r.Headers["Authorization"] == "XBL3.0 x=hash;token" ? (200, """{"AuthKey":"a key/+"}""") : (401, "");
            server.OnSocket = async (peer, request) =>
            {
                Assert.Equal("a key/+", request.QueryString["AuthKey"]);
                await WelcomeAsync(peer);
                await peer.SendAsync("""{"messageType":"NoOp"}""");
                await peer.SendAsync("not json");
                await peer.SendAsync(Frame("m1", Kai, "hey 🎮"));
                await peer.SendAsync(Frame("m2", Me, "from my phone"));
                await peer.SendAsync(Frame("g1", Kai, "to a group", type: "Group"));
                await peer.SendAsync(Frame("r1", "2533274800000009", "a request", ",\"notifyPayload\":{\"folder\":\"Secondary\"}"));
                await peer.SendAsync(Frame("m1", Kai, "Deleted", ",\"isDeleted\":true"));
                await peer.SendAsync("""{"messageType":"XboxMessage","payload":{"type":"SetHorizon"}}""");
                await peer.CloseAsync();
            };
            var said = new ConcurrentQueue<ChatEvent>();
            using var http = new HttpClient();
            await new XboxLiveMessages(http, server.Http, server.Ws).RunAsync(Me, "XBL3.0 x=hash;token", said.Enqueue, CancellationToken.None).WaitAsync(Soon);

            Assert.Empty(server.Faults);
            Assert.Equal(new[] { ChatEventKind.Connected, ChatEventKind.Message, ChatEventKind.Message, ChatEventKind.Deleted, ChatEventKind.InboxChanged }, said.Select(e => e.Kind));
            var all = said.ToArray();
            Assert.Equal((Kai, "hey 🎮"), (all[1].FriendId, all[1].Message!.Text));
            Assert.Equal((null, "c1", Me), (all[2].FriendId, all[2].ConversationId, all[2].Message!.SenderId)); // the player's own: only the conversation says to whom
            Assert.Equal("m1", all[3].MessageId);
        }

        [Theory]
        [InlineData(401, ChatStop.SignInEnded)]
        [InlineData(403, ChatStop.Refused)]
        [InlineData(429, ChatStop.TooMuch)]
        public async Task XboxNotGivingALiveConnectionIsAskedOnceAndLeavesReadingAlone(int status, object why)
        {
            await using var server = new ChatStandIn();
            server.OnRequest = (_, _) => (status, "{}");
            using var http = new HttpClient();
            var refused = await Assert.ThrowsAsync<ChatRefusedException>(() => new XboxLiveMessages(http, server.Http, server.Ws).RunAsync(Me, "a", _ => { }, CancellationToken.None).WaitAsync(Soon));
            Assert.Equal(((ChatStop)why, true), (refused.Why, refused.LiveOnly));
            Assert.Single(server.Asked);
            Assert.DoesNotContain(Me, refused.Message);
        }

        [Fact]
        public async Task AnXboxConnectionForAnotherPlayerIsNotUsed()
        {
            await using var server = new ChatStandIn { Protocol = "chat" };
            server.OnRequest = (_, _) => (200, """{"AuthKey":"k"}""");
            server.OnSocket = (peer, _) => WelcomeAsync(peer, Kai);
            var said = new ConcurrentQueue<ChatEvent>();
            using var http = new HttpClient();
            await Assert.ThrowsAsync<InvalidDataException>(() => new XboxLiveMessages(http, server.Http, server.Ws).RunAsync(Me, "a", said.Enqueue, CancellationToken.None).WaitAsync(Soon));
            Assert.Empty(said);
        }

        [Fact]
        public async Task LeavingThePageEndsTheConnection()
        {
            await using var server = new ChatStandIn { Protocol = "chat" };
            var ended = new TaskCompletionSource();
            server.OnRequest = (_, _) => (200, """{"AuthKey":"k"}""");
            server.OnSocket = async (peer, _) =>
            {
                await WelcomeAsync(peer);
                try { while (await peer.ReadAsync() != null) { } }
                finally { ended.TrySetResult(); }
            };
            using var leave = new CancellationTokenSource();
            using var http = new HttpClient();
            var running = new XboxLiveMessages(http, server.Http, server.Ws).RunAsync(Me, "a", e => { if (e.Kind == ChatEventKind.Connected) leave.Cancel(); }, leave.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Soon));
            await ended.Task.WaitAsync(Soon);
        }

        [Fact]
        public void PicturesClipsAndLinksAreNamed()
        {
            static ChatMessage Read(string part) => XboxMessageData.ParseMessage(JsonDocument.Parse(
                $$"""{ "messageId": "1", "sender": "2", "timestamp": "2026-12-08T11:00:00Z", "contentPayload": { "content": { "parts": [ {{part}} ] } } }""").RootElement)!;
            Assert.Equal((true, ChatExtra.Picture), (Read("""{ "contentType": "image" }""").HasOther, Read("""{ "contentType": "image" }""").Extra));
            Assert.Equal(ChatExtra.Clip, Read("""{ "contentType": "feedItem", "locator": "x" }""").Extra);
            Assert.Equal(ChatExtra.Voice, Read("""{ "contentType": "voice" }""").Extra);
            Assert.Equal((true, ChatExtra.None), (Read("""{ "contentType": "novel" }""").HasOther, Read("""{ "contentType": "novel" }""").Extra));
            var link = Read("""{ "contentType": "weblink", "text": "https://example.com/a" }""");
            Assert.Equal(("https://example.com/a", false), (link.Text, link.HasOther));
        }

        // ── When it is connected ────────────────────────────────────────

        [Fact]
        public void ConnectedOnlyWhileFriendsShowsInFrontAndTheServiceHasntRefused()
        {
            Assert.True(ChatLiveRule.Wanted(inFront: true, friendsShowing: true, asleep: false, signedIn: true, ChatStop.None, notGiven: false));
            Assert.False(ChatLiveRule.Wanted(false, true, false, true, ChatStop.None, false)); // a game has the screen
            Assert.False(ChatLiveRule.Wanted(true, false, false, true, ChatStop.None, false));
            Assert.False(ChatLiveRule.Wanted(true, true, true, true, ChatStop.None, false));
            Assert.False(ChatLiveRule.Wanted(true, true, false, false, ChatStop.None, false));
            Assert.False(ChatLiveRule.Wanted(true, true, false, true, ChatStop.Refused, false));
            Assert.False(ChatLiveRule.Wanted(true, true, false, true, ChatStop.None, true));
        }

        [Fact]
        public void TheInboxIsReadRarelyBesideALiveConnectionAndRetriesRestLonger()
        {
            Assert.Equal(TimeSpan.FromMinutes(5), ChatLiveRule.InboxEvery(live: true, conversationOpen: true));
            Assert.Equal(TimeSpan.FromSeconds(15), ChatLiveRule.InboxEvery(live: false, conversationOpen: true));
            Assert.Equal(TimeSpan.FromSeconds(30), ChatLiveRule.InboxEvery(live: false, conversationOpen: false));
            Assert.Equal(new double[] { 0, 15, 60, 240, 300 }, Enumerable.Range(0, 5).Select(n => ChatLiveRule.Rest(n).TotalSeconds));
        }

        [Fact]
        public void PassingThroughFriendsConnectsToNothingAndComingBackDoesntConnectAtOnce()
        {
            var never = DateTimeOffset.MinValue;
            double Wait(double now, double shown, DateTimeOffset began, DateTimeOffset ended, int failures = 0) =>
                ChatLiveRule.Wait(Noon.AddSeconds(now), Noon.AddSeconds(shown), began, ended, failures).TotalSeconds;
            Assert.Equal(1, Wait(0, 0, never, never));
            Assert.Equal(0, Wait(1, 0, never, never));
            Assert.Equal(3, Wait(2, 1, Noon, Noon.AddSeconds(1))); // connected at 0, left at 1: not before 5
            Assert.Equal(0, Wait(60, 0, Noon, Noon.AddSeconds(59))); // a good one dropped
            Assert.Equal(14, Wait(60, 0, Noon, Noon.AddSeconds(59), failures: 1));
        }

        [Fact]
        public void ConnectionsAreCountedByTheHourHoweverTheyEnded()
        {
            var began = new Queue<DateTimeOffset>();
            for (int i = 0; i < ChatLiveRule.MostAnHour; i++)
            {
                Assert.Equal(TimeSpan.Zero, ChatLiveRule.HourlyWait(Noon.AddMinutes(i), began));
                began.Enqueue(Noon.AddMinutes(i));
            }
            Assert.Equal(TimeSpan.FromMinutes(30), ChatLiveRule.HourlyWait(Noon.AddMinutes(30), began));
            Assert.Equal(TimeSpan.Zero, ChatLiveRule.HourlyWait(Noon.AddMinutes(60), began));
            Assert.Equal(ChatLiveRule.MostAnHour - 1, began.Count);
        }

        [Fact]
        public void AnInboxReadFromBeforeAMessageCameDoesntTakeItBackOrMakeItNewsAgain()
        {
            ChatConversation At(string id, int minute) => new(FriendService.Xbox, Kai, "c1", ServiceRead: false, Muted: false, Msg(id, Kai, minute));
            var inbox = new ChatInbox();
            inbox.ReadBegan();
            inbox.Update(new[] { At("m1", 1) }, Me);
            inbox.ReadBegan();
            Assert.True(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m2", Kai, 2)));
            Assert.Empty(inbox.Update(new[] { At("m1", 1) }, Me));
            Assert.Equal("m2", inbox.With("xbox:" + Kai)!.Last!.Id);
            inbox.ReadBegan();
            Assert.Empty(inbox.Update(new[] { At("m2", 2) }, Me));
            // Taken back on the service: the next read's answer counts.
            inbox.ReadBegan();
            Assert.Empty(inbox.Update(new[] { At("m1", 1) }, Me));
            Assert.Equal("m1", inbox.With("xbox:" + Kai)!.Last!.Id);
        }

        // ── A message that arrives by itself ────────────────────────────

        private static ChatMessage Msg(string id, string sender, int minutes, string text = "x") => new(id, sender, Noon.AddMinutes(minutes), text, false);

        [Fact]
        public void AnArrivedMessageIsNewsOnceAndNeverBeforeTheInboxWasRead()
        {
            var inbox = new ChatInbox();
            Assert.False(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m1", Kai, 1)));
            Assert.False(inbox.Baselined);
            inbox.Update(new[] { new ChatConversation(FriendService.Xbox, Kai, "c1", ServiceRead: true, Muted: false, Msg("m1", Kai, 1)) }, Me);
            Assert.Equal(Kai, inbox.FriendOf("c1"));
            Assert.True(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m2", Kai, 2)));
            Assert.True(inbox.IsUnread("xbox:" + Kai));
            Assert.False(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m2", Kai, 2)));
            Assert.False(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m0", Kai, 0))); // late
            Assert.Equal("m2", inbox.With("xbox:" + Kai)!.Last!.Id);
            Assert.False(inbox.Arrived(FriendService.Xbox, Kai, "c1", Msg("m3", Me, 3))); // answered on another device
            Assert.False(inbox.IsUnread("xbox:" + Kai));
        }

        private static (ChatViewModel Model, List<TaskCompletionSource<ChatPage?>> Reads, List<string> Sent, List<string> Pressed) Screen(ChatSend answer = ChatSend.Accepted)
        {
            ChatViewModel.Wait = _ => Task.CompletedTask;
            var reads = new List<TaskCompletionSource<ChatPage?>>();
            var sent = new List<string>();
            var pressed = new List<string>();
            var friend = new Person(FriendService.Xbox, Kai, "Kai", null, true, null, null, null);
            var model = new ChatViewModel(friend, () => Me, new[] { "GG" }, _ => { reads.Add(new()); return reads[^1].Task; },
                t => { sent.Add(t); return Task.FromResult(answer); }, () => { }, () => { }, () => Noon.AddMinutes(5),
                retry: () => pressed.Add("retry"));
            return (model, reads, sent, pressed);
        }

        [Fact]
        public async Task AMessageThatArrivesDuringAReadStaysEvenThoughTheReadDoesntHaveIt()
        {
            var (model, reads, _, _) = Screen();
            var first = model.RefreshAsync();
            reads[0].SetResult(new ChatPage(new[] { Msg("m1", Kai, 1) }, null));
            await first;
            var second = model.RefreshAsync();
            model.Take(Msg("m2", Kai, 2));
            model.Take(Msg("m2", Kai, 2));
            reads[1].SetResult(new ChatPage(new[] { Msg("m1", Kai, 1) }, null));
            await second;
            Assert.Equal(new[] { "m1", "m2" }, model.Lines.Select(l => l.Id));
            // The next read was asked for after it came: what that doesn't list was deleted.
            var third = model.RefreshAsync();
            reads[2].SetResult(new ChatPage(new[] { Msg("m1", Kai, 1) }, null));
            await third;
            Assert.Equal(new[] { "m1" }, model.Lines.Select(l => l.Id));
        }

        [Fact]
        public async Task TheServicesOwnCopyArrivingSettlesTheMessageSentFromHere()
        {
            var (model, reads, sent, _) = Screen();
            var first = model.RefreshAsync();
            reads[0].SetResult(new ChatPage(new[] { Msg("m1", Kai, 1) }, null));
            await first;
            model.SetTyping(true);
            model.Run(ChatViewModel.SetDraft, "on my way");
            Assert.True(model.Run(ChatViewModel.Send));
            model.Take(Msg("m2", Me, 5, "on my way"));
            Assert.True(model.FriendTyping); // the player's own message says nothing about the friend
            Assert.Equal(new[] { ("m1", ChatLineState.Sent), ("m2", ChatLineState.Sent) }, model.Lines.Select(l => (l.Id, l.State)));
            model.Take(Msg("m3", Kai, 6));
            Assert.False(model.FriendTyping);
            Assert.Single(sent);
        }

        [Fact]
        public async Task WhileAServiceIsStoppedNothingIsSentAndWhatWasTypedStays()
        {
            var (model, reads, sent, pressed) = Screen();
            var first = model.RefreshAsync();
            reads[0].SetResult(new ChatPage(Array.Empty<ChatMessage>(), null));
            await first;
            model.Run(ChatViewModel.SetDraft, "hello");
            model.SetStopped(ChatStop.Refused);
            Assert.Equal(ChatRowKind.Retry, Assert.Single(model.Row).Kind);
            Assert.False(model.Run(ChatViewModel.Send));
            Assert.False(model.Run(ChatViewModel.Type));
            Assert.True(model.Run(ChatViewModel.Press));
            Assert.False(model.Run(ChatViewModel.FocusNext));
            Assert.Equal(new[] { "retry" }, pressed);
            Assert.Empty(sent);
            model.SetStopped(ChatStop.None);
            Assert.Equal("hello", model.Draft);
            Assert.Equal(ChatRowKind.Type, model.Row[model.Focus].Kind);
        }

        [Fact]
        public async Task AMessageTheFriendsSettingsDontAllowSaysSo()
        {
            var (model, reads, sent, _) = Screen(ChatSend.NotAllowed);
            var first = model.RefreshAsync();
            reads[0].SetResult(new ChatPage(Array.Empty<ChatMessage>(), null));
            await first;
            model.Run(ChatViewModel.SetDraft, "hello");
            model.Run(ChatViewModel.Send);
            await model.LastSend;
            var line = Assert.Single(model.Lines);
            Assert.Equal((ChatLineState.Failed, ChatSend.NotAllowed), (line.State, line.Why));
            Assert.Single(sent);
            Assert.Equal("hello", model.Draft);
        }
    }
}
