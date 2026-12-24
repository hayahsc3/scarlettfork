using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ChatTests
    {
        private const string Me = "2533274800000001", Kai = "2533274800000002", Mia = "2533274800000003";
        private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

        // ── Reading Xbox Live's answers ─────────────────────────────────

        private static string Text(string id, string sender, string at, string text, bool deleted = false) => $$"""
            { "messageId": "{{id}}", "sender": "{{sender}}", "timestamp": "{{at}}", "isDeleted": {{(deleted ? "true" : "false")}},
              "contentPayload": { "content": { "parts": [ { "contentType": "text", "text": {{JsonSerializer.Serialize(text)}}, "version": 0 } ] } } }
            """;

        [Fact]
        public void TheInboxKeepsOneToOneConversationsInPrimaryWithTheFriendsId()
        {
            string json = $$"""
                { "folder": "Primary", "totalCount": 4, "unreadCount": 1, "conversations": [
                  { "type": "OneToOne", "conversationId": "c1", "participants": ["{{Me}}", "{{Kai}}"], "isRead": false, "muted": false,
                    "folder": "Primary", "lastMessage": {{Text("m1", Kai, "2026-12-08T11:59:00Z", "gg")}} },
                  { "type": "Group", "conversationId": "g1", "participants": ["{{Me}}", "{{Kai}}", "{{Mia}}"],
                    "lastMessage": {{Text("m2", Mia, "2026-12-08T11:58:00Z", "hi all")}} },
                  { "type": "OneToOne", "conversationId": "s1", "participants": ["{{Me}}", "{{Mia}}"], "folder": "Secondary",
                    "lastMessage": {{Text("m3", Mia, "2026-12-08T11:57:00Z", "add me")}} },
                  { "type": "OneToOne", "participants": [{{Me}}, {{Mia}}], "isRead": true }
                ] }
                """;
            var list = XboxMessageData.ParseInbox(json, Me)!;
            Assert.Equal(2, list.Count);

            var kai = list[0];
            Assert.Equal(FriendService.Xbox, kai.Service);
            Assert.Equal(Kai, kai.FriendId);
            Assert.Equal("xbox:" + Kai, kai.Key);
            Assert.Equal("c1", kai.Id);
            Assert.False(kai.ServiceRead);
            Assert.Equal("m1", kai.Last?.Id);
            Assert.Equal(Kai, kai.Last?.SenderId);
            Assert.Equal("gg", kai.Last?.Text);
            Assert.Equal(new DateTimeOffset(2026, 12, 8, 11, 59, 0, TimeSpan.Zero), kai.Last?.At);

            // Numbers for XUIDs, no conversation id, no last message: still the conversation with Mia.
            var mia = list[1];
            Assert.Equal(Mia, mia.FriendId);
            Assert.Equal(Mia, mia.Id);
            Assert.Null(mia.Last);
            Assert.True(mia.ServiceRead);
        }

        [Fact]
        public void TheInboxSurvivesMissingAndOddFields()
        {
            Assert.Null(XboxMessageData.ParseInbox("not json", Me));
            Assert.Null(XboxMessageData.ParseInbox("[]", Me));
            Assert.Empty(XboxMessageData.ParseInbox("{}", Me)!);
            Assert.Empty(XboxMessageData.ParseInbox("""{ "conversations": "none" }""", Me)!);
            string json = $$"""
                { "conversations": [ 42, {},
                  { "type": "OneToOne", "participants": ["{{Me}}"] },
                  { "participants": ["{{Me}}", "{{Kai}}"], "isRead": "yes", "lastMessage": {{Text("m1", Kai, "2026-12-08T11:00:00Z", "x", deleted: true)}} }
                ] }
                """;
            var list = XboxMessageData.ParseInbox(json, Me)!;
            var only = Assert.Single(list);
            Assert.Equal(Kai, only.FriendId);
            Assert.Null(only.Last); // deleted
            Assert.True(only.ServiceRead); // not a boolean: read, so nothing shows unread that wasn't
        }

        [Fact]
        public void HalfAnEmojiInOneMessageLeavesTheRestReadable()
        {
            string json = $$"""{ "messages": [ {{Text("m1", Kai, "2026-12-08T11:00:00Z", "fine")}}, {{Text("m2", Kai, "2026-12-08T11:01:00Z", "ODD").Replace("ODD", "\\ud83d")}} ] }""";
            Assert.Contains("\\ud83d", json);
            Assert.Contains(XboxMessageData.ParseConversation(json)!.Messages, m => m.Text == "fine");
        }

        [Fact]
        public void WithoutTheXuidTheLastMessagesOwnerTellsWhoIsWho()
        {
            string json = $$"""
                { "conversations": [ { "type": "OneToOne", "participants": ["{{Kai}}", "{{Me}}"],
                  "lastMessage": { "messageId": "m1", "sender": "{{Me}}", "owner": "{{Me}}", "timestamp": "2026-12-08T11:00:00Z",
                    "contentPayload": { "content": { "parts": [ { "contentType": "text", "text": "hi" } ] } } } } ] }
                """;
            Assert.Equal(Kai, Assert.Single(XboxMessageData.ParseInbox(json, null)!).FriendId);
        }

        [Fact]
        public void AConversationIsOldestFirstWithoutDeletedOnesAndWithItsContinuation()
        {
            string json = $$"""
                { "messages": [
                    {{Text("m4", Kai, "2026-12-08T11:04:00Z", "newest")}},
                    {{Text("m3", Me, "2026-12-08T11:03:00Z", "gone", deleted: true)}},
                    { "messageId": "m2", "sender": "{{Kai}}", "timestamp": "2026-12-08T11:02:00Z",
                      "contentPayload": { "content": { "parts": [ { "contentType": "weblink", "url": "https://x" }, { "contentType": "text", "text": "look" } ] } } },
                    { "messageId": "m1b", "sender": "{{Kai}}", "timestamp": "2026-12-08T11:01:00Z",
                      "contentPayload": { "content": { "parts": [ { "contentType": "image" } ] } } },
                    {{Text("m4", Kai, "2026-12-08T11:04:00Z", "newest")}},
                    { "messageId": "m0", "timestamp": "2026-12-08T11:00:00Z" },
                    { "messageId": "sys", "sender": "{{Kai}}", "timestamp": "2026-12-08T11:00:00Z", "type": "JoinMessage" }
                  ], "continuationToken": "abc" }
                """;
            var page = XboxMessageData.ParseConversation(json)!;
            Assert.Equal("abc", page.Continuation);
            Assert.Equal(new[] { "m1b", "m2", "m4" }, page.Messages.Select(m => m.Id));

            var picture = page.Messages[0];
            Assert.Null(picture.Text);
            Assert.False(picture.HasText);
            Assert.True(picture.HasOther);

            var link = page.Messages[1];
            Assert.Equal("look", link.Text);
            Assert.True(link.HasOther);

            Assert.False(page.Messages[2].HasOther);
        }

        [Fact]
        public void APayloadSentAsAStringIsReadToo()
        {
            string payload = JsonSerializer.Serialize("""{"content":{"parts":[{"contentType":"text","text":"hey"}]}}""");
            string json = $$"""{ "messages": [ { "messageId": "m1", "sender": {{Kai}}, "timestamp": "2026-12-08T11:00:00Z", "contentPayload": {{payload}} } ] }""";
            var message = Assert.Single(XboxMessageData.ParseConversation(json)!.Messages);
            Assert.Equal("hey", message.Text);
            Assert.Equal(Kai, message.SenderId);
        }

        [Fact]
        public void AnEmptyOrBrokenConversation()
        {
            Assert.Null(XboxMessageData.ParseConversation("<html>"));
            var page = XboxMessageData.ParseConversation("{}")!;
            Assert.Empty(page.Messages);
            Assert.Null(page.Continuation);
        }

        [Fact]
        public void TheSendBodyIsTheFriendsNumberAndTheText()
        {
            string text = "Say \"hi\" \\ to 🎮\nok";
            string body = XboxMessageData.SendBody("2533270000000002", text);
            using var doc = JsonDocument.Parse(body);
            var friend = Assert.Single(doc.RootElement.GetProperty("header").GetProperty("recipients").EnumerateArray());
            Assert.Equal(2533270000000002UL, friend.GetProperty("xuid").GetUInt64());
            Assert.Equal(text, doc.RootElement.GetProperty("messageText").GetString());
            Assert.Equal("{header: {recipients: [1 of {xuid: number}]}, messageText: string}", XboxMessageData.Shape(body)); // as it is logged
        }

        [Fact]
        public void OnlyDigitsMakeAnXuid()
        {
            Assert.True(XboxMessageData.IsXuid(Kai));
            Assert.False(XboxMessageData.IsXuid(null));
            Assert.False(XboxMessageData.IsXuid(""));
            Assert.False(XboxMessageData.IsXuid("123)/../me"));
        }

        [Fact]
        public void ASendCountsOnlyWithAnIdAndItsAnswerIsLoggedWithoutText()
        {
            string taken = """{ "messageId": "m-1", "conversationId": "c-1", "nudgeUser": false, "error": { "code": 12, "description": "secret words" } }""";
            Assert.Equal("m-1", XboxMessageData.SentId(taken));
            Assert.Equal("{messageId: string, conversationId: string, nudgeUser: false, error: {code: 12, description: string}}", XboxMessageData.Shape(taken));
            foreach (string? other in new[] { null, "", "{}", "[]", "<html>secret words</html>" }) Assert.Null(XboxMessageData.SentId(other));
            Assert.Equal("empty", XboxMessageData.Shape(""));
            // A list by its first entry's fields; a field named by somebody's id isn't named.
            Assert.Equal("{response: {message_sessions: [2 of {accountid_friend: number, last_message: number}], ?: {name: string}}}",
                XboxMessageData.Shape("""{"response":{"message_sessions":[{"accountid_friend":1,"last_message":2},{}],"0a1b2c3d4e5f":{"name":"secret"}}}"""));
            Assert.DoesNotContain("secret", XboxMessageData.Shape("<html>secret words</html>"));
        }

        // ── Reading Steam's answers ─────────────────────────────────────

        private const string SteamMe = "76561197960265729", SteamKai = "76561197960265730"; // account ids 1 and 2

        [Fact]
        public void SteamsSessionsSayWhoHasUnreadMessages()
        {
            var list = SteamChatData.ParseSessions("""
                { "response": { "message_sessions": [
                  { "accountid_friend": 2, "last_message": 1765200000, "last_view": 1765100000, "unread_message_count": 3 },
                  { "accountid_friend": 3, "last_message": 1765200001, "last_view": 1765200001 },
                  { "accountid_friend": "x", "last_message": 1 }, { "accountid_friend": 4 }, 7 ], "timestamp": 1765200100 } }
                """, SteamMe)!;
            Assert.Equal(2, list.Count);
            Assert.Equal("steam:" + SteamKai, list[0].Key);
            Assert.False(list[0].ServiceRead);
            Assert.Equal(SteamKai, list[0].Last!.SenderId);
            Assert.True(list[1].ServiceRead);
            Assert.Equal(SteamMe, list[1].Last!.SenderId);
            Assert.Empty(SteamChatData.ParseSessions("""{ "response": {} }""", SteamMe)!);
            Assert.Null(SteamChatData.ParseSessions("<html>", SteamMe));
        }

        [Fact]
        public void SteamsMessagesAreOldestFirstAndPageBack()
        {
            var page = SteamChatData.ParseMessages("""
                { "response": { "messages": [
                  { "accountid": 2, "timestamp": 1765200005, "message": "third" },
                  { "accountid": 1, "timestamp": 1765200000, "message": "second", "ordinal": 1 },
                  { "accountid": 2, "timestamp": 1765200000, "message": "first" },
                  { "accountid": 2, "timestamp": 1765200009, "message": "" } ], "more_available": true } }
                """)!;
            Assert.Equal(new[] { "first", "second", "third" }, page.Messages.Select(m => m.Text));
            Assert.Equal(new[] { SteamKai, SteamMe, SteamKai }, page.Messages.Select(m => m.SenderId));
            Assert.Equal(3, page.Messages.Select(m => m.Id).Distinct().Count());
            Assert.Equal("1765200000:0", page.Continuation);
            Assert.Equal((1765200000L, 0L), SteamChatData.Continuation(page.Continuation));
            Assert.Null(SteamChatData.Continuation("nonsense"));
            Assert.Null(SteamChatData.ParseMessages("""{ "response": { "messages": [ { "accountid": 2, "timestamp": 5, "message": "a" } ] } }""")!.Continuation);
        }

        [Fact]
        public void OnlyAPersonsSteamIdHasAnAccount()
        {
            Assert.Equal(2u, SteamChatData.Account(SteamKai));
            foreach (string? bad in new[] { null, "", "2", "76561197960265728", "103582791429521408", "7656119796026573x" }) Assert.Null(SteamChatData.Account(bad));
        }

        [Fact]
        public void AMessageSeenInTheOpenSteamConversationIsntNewsUnderTheInboxsOtherId()
        {
            ChatConversation Session(int minute) => new(FriendService.Steam, SteamKai, SteamKai, false, false, Msg("session:" + minute, SteamKai, minute, null));
            var inbox = new ChatInbox();
            inbox.Update(new[] { Session(0) }, SteamMe);
            inbox.Saw("steam:" + SteamKai, Msg("1:0:2", SteamKai, 5), null);
            Assert.Empty(inbox.Update(new[] { Session(5) }, SteamMe));
            Assert.Single(inbox.Update(new[] { Session(6) }, SteamMe));
        }

        // ── New messages ────────────────────────────────────────────────

        private static ChatMessage Msg(string id, string sender, int minute, string? text = "hi") => new(id, sender, Noon.AddMinutes(minute), text, false);

        private static ChatConversation Conv(string friend, ChatMessage? last, bool read = true, bool muted = false) =>
            new(FriendService.Xbox, friend, "c-" + friend, read, muted, last);

        [Fact]
        public void TheFirstPollIsASilentBaseline()
        {
            var inbox = new ChatInbox();
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false) }, Me));
            Assert.True(inbox.Baselined);
            // Unchanged: still nothing.
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false) }, Me));
            // A new last message from Kai is news.
            var fresh = inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 1), read: false) }, Me);
            Assert.Equal("m2", Assert.Single(fresh).Last?.Id);
        }

        [Fact]
        public void OwnMessagesMutedConversationsAndAnUnknownPlayerAreNeverNews()
        {
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0)), Conv(Mia, Msg("n1", Mia, 0), muted: true) }, Me);
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m2", Me, 1)), Conv(Mia, Msg("n2", Mia, 1), muted: true) }, Me));
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m3", Kai, 2)) }, null));
        }

        [Fact]
        public void AConversationNewSinceTheBaselineIsNews()
        {
            var inbox = new ChatInbox();
            inbox.Update(Array.Empty<ChatConversation>(), Me);
            var fresh = inbox.Update(new[] { Conv(Mia, Msg("n1", Mia, 3), read: false), Conv(Kai, null) }, Me);
            Assert.Equal(Mia, Assert.Single(fresh).FriendId);
        }

        [Fact]
        public void ResetMakesTheNextPollABaselineAgain()
        {
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0)) }, Me);
            inbox.Reset();
            Assert.False(inbox.Baselined);
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 1)) }, Me));
        }

        [Fact]
        public void WhatTheOpenConversationAlreadyShowedIsntNewsLater()
        {
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0)) }, Me);
            inbox.Saw("xbox:" + Kai, Msg("m2", Kai, 1), null);
            Assert.Empty(inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 1)) }, Me));
            Assert.False(inbox.IsUnread("xbox:" + Kai));
        }

        [Fact]
        public void OnlyWhatWasShownIsSeen()
        {
            string key = "xbox:" + Kai;
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 5), read: false) }, Me);
            // The conversation read back ends before the newest message: that one is still unread.
            Assert.True(inbox.Saw(key, Msg("m1", Kai, 1), null));
            Assert.True(inbox.IsUnread(key));
            // The read began knowing of it, so it's covered though the conversation doesn't show it.
            Assert.True(inbox.Saw(key, Msg("m1", Kai, 1), Noon.AddMinutes(5)));
            Assert.False(inbox.IsUnread(key));
            // Nothing new seen: nothing to save.
            Assert.False(inbox.Saw(key, Msg("m1", Kai, 1), Noon.AddMinutes(5)));
        }

        [Fact]
        public void AMutedConversationIsNeverUnread()
        {
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false, muted: true) }, Me);
            Assert.False(inbox.IsUnread("xbox:" + Kai));
            Assert.Equal(0, inbox.UnreadCount);
        }

        // ── Unread ──────────────────────────────────────────────────────

        [Fact]
        public void NeverOpenedHereTheServiceSaysWhatIsUnread()
        {
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false), Conv(Mia, Msg("n1", Mia, 0), read: true) }, Me);
            Assert.True(inbox.IsUnread("xbox:" + Kai));
            Assert.False(inbox.IsUnread("xbox:" + Mia));
            Assert.Equal(1, inbox.UnreadCount);
            Assert.Equal(new[] { "xbox:" + Kai }, inbox.UnreadKeys.ToArray());
            Assert.False(inbox.IsUnread("xbox:nobody"));
        }

        [Fact]
        public void OpenedHereItsReadUntilTheyWriteAgain()
        {
            string key = "xbox:" + Kai;
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false) }, Me);
            inbox.MarkOpened(key, Noon.AddMinutes(5));
            Assert.False(inbox.IsUnread(key));
            // The service still says unread (Scarlett marks nothing read there): Scarlett's own time wins.
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 0), read: false) }, Me);
            Assert.False(inbox.IsUnread(key));
            inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 6), read: false) }, Me);
            Assert.True(inbox.IsUnread(key));
            // Read in the Xbox app is read…
            inbox.Update(new[] { Conv(Kai, Msg("m2", Kai, 6), read: true) }, Me);
            Assert.False(inbox.IsUnread(key));
            // …and so is a reply from the player: the conversation ends on their own message.
            inbox.Update(new[] { Conv(Kai, Msg("m3", Me, 7)) }, Me);
            Assert.False(inbox.IsUnread(key));
        }

        [Fact]
        public void AClockBehindTheServiceStillLeavesAnOpenedConversationRead()
        {
            string key = "xbox:" + Kai;
            var inbox = new ChatInbox();
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 10), read: false) }, Me);
            inbox.MarkOpened(key, Noon); // ten minutes before the message, by this clock
            Assert.False(inbox.IsUnread(key));
            Assert.Equal(Noon.AddMinutes(10).ToUnixTimeMilliseconds(), inbox.Opened[key]);
        }

        [Fact]
        public void AServiceTurnedOffLeavesNoOpenedTimesButTheOthers()
        {
            var opened = new Dictionary<string, long>();
            var inbox = new ChatInbox(opened);
            inbox.MarkOpened("xbox:" + Kai, Noon);
            inbox.MarkOpened("steam:1", Noon);
            Assert.True(inbox.ForgetOpened(FriendService.Xbox));
            Assert.Equal(new[] { "steam:1" }, opened.Keys);
            Assert.False(inbox.ForgetOpened(FriendService.Xbox));
        }

        [Fact]
        public void LastOpenedTimesAreKeptFromTheSavedFileAndCapped()
        {
            var saved = new Dictionary<string, long> { ["xbox:" + Kai] = Noon.AddMinutes(30).ToUnixTimeMilliseconds() };
            var inbox = new ChatInbox(saved);
            inbox.Update(new[] { Conv(Kai, Msg("m1", Kai, 20), read: false) }, Me);
            Assert.False(inbox.IsUnread("xbox:" + Kai));

            for (int i = 0; i < ChatInbox.MaxOpened + 10; i++) inbox.MarkOpened("xbox:" + i, Noon.AddDays(1).AddSeconds(i));
            Assert.Equal(ChatInbox.MaxOpened, inbox.Opened.Count);
            Assert.False(inbox.Opened.ContainsKey("xbox:" + Kai)); // the oldest went first
            Assert.True(inbox.Opened.ContainsKey("xbox:" + (ChatInbox.MaxOpened + 9)));
        }

        // ── Notices and polling ─────────────────────────────────────────

        [Fact]
        public void ANewMessageIsAnnouncedOnlyWhileScarlettIsInFront()
        {
            Assert.Equal(MessagePopupRule.OutsideGames, MessagePopupRule.ModeFor(null));
            Assert.Equal(MessagePopupRule.OutsideGames, MessagePopupRule.ModeFor("weird"));
            Assert.Equal(MessagePopupRule.OutsideGames, MessagePopupRule.ModeFor("always")); // an earlier build's choice
            Assert.Equal(MessagePopupRule.Off, MessagePopupRule.ModeFor("off"));

            Assert.True(MessagePopupRule.Announces(null, scarlettInFront: true, conversationOpen: false));
            Assert.False(MessagePopupRule.Announces(null, scarlettInFront: true, conversationOpen: true));
            Assert.False(MessagePopupRule.Announces(null, scarlettInFront: false, conversationOpen: false));
            Assert.False(MessagePopupRule.Announces("always", scarlettInFront: false, conversationOpen: false));
            Assert.False(MessagePopupRule.Announces("off", scarlettInFront: true, conversationOpen: false));
        }

        [Fact]
        public void TheInboxIsReadOnlyInFrontAndAwakeAndLessOftenAfterFailures()
        {
            static TimeSpan S(int seconds) => TimeSpan.FromSeconds(seconds);
            Assert.True(MessagePopupRule.Due(inFront: true, asleep: false, S(30), failures: 0, nudged: false));
            Assert.False(MessagePopupRule.Due(inFront: true, asleep: false, S(20), failures: 0, nudged: false));
            Assert.True(MessagePopupRule.Due(inFront: true, asleep: false, S(20), failures: 0, nudged: true));
            Assert.False(MessagePopupRule.Due(inFront: true, asleep: false, S(5), failures: 0, nudged: true));
            // Behind a game or asleep: never, however long it has been.
            Assert.False(MessagePopupRule.Due(inFront: false, asleep: false, S(9999), failures: 0, nudged: true));
            Assert.False(MessagePopupRule.Due(inFront: true, asleep: true, S(9999), failures: 0, nudged: true));
            // A service that is down: a minute, two, four, then every five, and coming back to Scarlett doesn't hurry it.
            Assert.False(MessagePopupRule.Due(inFront: true, asleep: false, S(45), failures: 1, nudged: true));
            Assert.True(MessagePopupRule.Due(inFront: true, asleep: false, S(60), failures: 1, nudged: false));
            Assert.False(MessagePopupRule.Due(inFront: true, asleep: false, S(299), failures: 20, nudged: false));
            Assert.True(MessagePopupRule.Due(inFront: true, asleep: false, S(300), failures: 20, nudged: false));
        }

        [Fact]
        public void TextIsTrimmedCappedAndPreviewedOnOneLine()
        {
            Assert.Equal("", ChatText.Clean("   \n "));
            Assert.Equal("gg", ChatText.Clean("  gg \n"));
            Assert.Equal(ChatText.MaxLength, ChatText.Clean(new string('a', 400)).Length);
            // A character outside the BMP isn't cut in half.
            string emoji = new string('a', ChatText.MaxLength - 1) + "🎮";
            Assert.Equal(ChatText.MaxLength - 1, ChatText.Clean(emoji).Length);

            Assert.Equal("on my way, see you", ChatText.Preview("on my\n\n way,   see you"));
            string preview = ChatText.Preview(new string('x', 100), 60);
            Assert.Equal(61, preview.Length);
            Assert.EndsWith("…", preview);
        }

        [Theory]
        [InlineData("look\nhttps://example.com/a\nnow", "look https://example.com/a now", true)]
        [InlineData("s** you at 8", "see you at 8", true)]
        [InlineData("see you at 9", "see you at 8", false)]
        [InlineData("see you", "see you at 8", false)]
        [InlineData("**", "GG", false)]
        public void AMessageIsKnownInTheServicesOwnSpellingOnly(string listed, string sent, bool same) =>
            Assert.Equal(same, ChatText.CouldBe(new ChatMessage("m", Me, Noon, listed, false), sent));

        // ── The conversation screen ─────────────────────────────────────

        private sealed class Harness
        {
            public readonly Queue<ChatPage?> Pages = new();
            public readonly List<string?> Asked = new();
            public readonly List<string> Sent = new();
            public TaskCompletionSource<ChatSend>? Send;
            public int Closed, Typing;
            public string? SentId;
            public DateTimeOffset Now = Noon.AddMinutes(30);
            public readonly ChatViewModel Model;

            public Harness(params ChatPage?[] pages) : this(false, pages) { }

            public Harness(bool rewrites, params ChatPage?[] pages) : this(rewrites, false, pages) { }

            public Harness(bool rewrites, bool follow, params ChatPage?[] pages)
            {
                ChatViewModel.Wait = _ => Task.CompletedTask;
                foreach (var p in pages) Pages.Enqueue(p);
                var friend = new Person(FriendService.Xbox, Kai, "Kai", null, true, null, null, null);
                Model = new ChatViewModel(friend, () => Me, new[] { "Want to play?", "Give me 5 min", "GG", "On my way" },
                    c => { Asked.Add(c); return Task.FromResult(Pages.Count > 0 ? Pages.Dequeue() : null); },
                    t => { Sent.Add(t); Send = new TaskCompletionSource<ChatSend>(); return Send.Task; },
                    () => Closed++, () => Typing++, () => Now, rewrites: rewrites, sentId: () => SentId, follow: follow);
            }
        }

        private static ChatPage Page(string? continuation, params ChatMessage[] messages) => new(messages, continuation);

        [Fact]
        public void TheChatContractIdsNeverChange()
        {
            var model = new Harness().Model;
            Assert.Equal(
                new[] { "chat.draft", "chat.focus", "chat.friend", "chat.lines", "chat.more", "chat.row", "chat.sending", "chat.status", "chat.stopped", "chat.typing" },
                model.FeedIds.OrderBy(id => id, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "chat.close", "chat.draft.set", "chat.focus.next", "chat.focus.previous", "chat.focus.set", "chat.older", "chat.press",
                    "chat.reload", "chat.send", "chat.type" },
                model.ActionIds.OrderBy(id => id, StringComparer.Ordinal));
        }

        [Fact]
        public async Task OpeningReadsTheNewestPageMineOnTheRight()
        {
            var h = new Harness(Page("older", Msg("m1", Kai, 0, "want to play?"), Msg("m2", Me, 1, "sure")));
            Assert.Equal(ChatStatus.Loading, h.Model.Status);
            await h.Model.LoadAsync();
            Assert.Equal(ChatStatus.Ready, h.Model.Status);
            Assert.Equal(new[] { false, true }, h.Model.Lines.Select(l => l.Mine));
            Assert.True(h.Model.HasOlder);
            Assert.Equal("m2", h.Model.Newest?.Id);
            Assert.Equal(new string?[] { null }, h.Asked);
        }

        [Fact]
        public async Task AConversationThatCantBeReadSaysSo()
        {
            var h = new Harness((ChatPage?)null);
            await h.Model.LoadAsync();
            Assert.Equal(ChatStatus.Failed, h.Model.Status);
            Assert.Empty(h.Model.Lines);
        }

        [Fact]
        public async Task AQuickReplyIsSentOnThePressAndShownAsSendingUntilTheServiceTakesIt()
        {
            var h = new Harness(Page(null, Msg("m1", Kai, 0)), Page(null, Msg("m1", Kai, 0), Msg("m9", Me, 31, "GG")));
            await h.Model.LoadAsync();
            Assert.True(h.Model.Run(ChatViewModel.FocusAt, 2));
            Assert.True(h.Model.Run(ChatViewModel.Press));
            Assert.Equal(new[] { "GG" }, h.Sent);
            Assert.True(h.Model.Sending);
            Assert.Equal(ChatLineState.Sending, h.Model.Lines[^1].State);
            // One at a time, so they arrive in order.
            Assert.False(h.Model.Run(ChatViewModel.Press));

            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            await h.Model.LastRead;
            Assert.False(h.Model.Sending);
            Assert.Equal(new[] { "m1", "m9" }, h.Model.Lines.Select(l => l.Id));
        }

        [Fact]
        public async Task AMessageTheServiceTookButDoesntListIsNotConfirmedAndNotOfferedAgain()
        {
            // Xbox Live has given ids to messages its conversations then never listed. Nobody knows whether they arrived.
            var h = new Harness(Page(null, Msg("m1", Kai, 0)), Page(null, Msg("m1", Kai, 0)), Page(null, Msg("m1", Kai, 0)));
            var notListed = new List<ChatLineState>();
            int notSent = 0;
            h.Model.NotListed += notListed.Add;
            h.Model.NotSent += () => notSent++;
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.Press); // "Want to play?"
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            var mine = h.Model.Lines[^1];
            Assert.True(mine.Mine);
            Assert.Equal(ChatLineState.Unlisted, mine.State);
            Assert.Equal("", h.Model.Draft);
            Assert.Equal(0, h.Model.Focus);
            Assert.Equal(new[] { ChatLineState.Unlisted }, notListed);
            Assert.Equal(0, notSent);
            Assert.Equal(3, h.Asked.Count); // the first read and two confirming reads
            Assert.Single(h.Sent); // never sent again by itself
        }

        [Fact]
        public async Task AMessageTheServiceTookWhileNothingCouldBeReadIsNeitherSentNorFailedUntilARead()
        {
            var h = new Harness(Page(null, Msg("m1", Kai, 0)), null, null);
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.SetDraft, "see you at 8");
            h.Model.Run(ChatViewModel.Send);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(ChatLineState.Unconfirmed, h.Model.Lines[^1].State);
            Assert.Equal("", h.Model.Draft); // not offered again: it may well have arrived
            Assert.True(h.Model.HasUnconfirmed);

            h.Pages.Enqueue(Page(null, Msg("m1", Kai, 0), Msg("m2", Me, 30, "see you at 8")));
            await h.Model.RefreshAsync();
            Assert.False(h.Model.HasUnsent);
            Assert.Equal(new[] { "m1", "m2" }, h.Model.Lines.Select(l => l.Id));
        }

        [Theory]
        [InlineData("look example.com, now", "look example.com (http://example.com), now", true)]
        [InlineData("see x.org/Foo_(bar) now", "see x.org/Foo_(bar) (https://x.org/Foo_(bar)) now", true)]
        [InlineData("GG", "GG that was fun", false)]
        [InlineData("see you at 8", "see you at 9", false)]
        public async Task AMessageTheServiceWritesItsOwnWayIsNotOfferedAgain(string sent, string listed, bool same)
        {
            var page = Page(null, Msg("m2", Me, 30, listed));
            var h = new Harness(rewrites: true, Page(null), page, page);
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.SetDraft, sent);
            h.Model.Run(ChatViewModel.Send);
            h.Send!.SetResult(ChatSend.Unanswered);
            await h.Model.LastSend;
            Assert.Equal(same ? "" : sent, h.Model.Draft);
            Assert.Equal(same ? 1 : 2, h.Model.Lines.Count);
        }

        [Fact]
        public async Task AMessageListedLateIsSentAfterAllAndLeavesTheBox()
        {
            var h = new Harness(Page(null), Page(null), Page(null));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.SetDraft, "see you at 8");
            h.Model.Run(ChatViewModel.Send);
            h.Send!.SetResult(ChatSend.Unanswered);
            await h.Model.LastSend;
            Assert.Equal(ChatLineState.Failed, Assert.Single(h.Model.Lines).State);
            Assert.Equal("see you at 8", h.Model.Draft);

            h.Pages.Enqueue(Page(null, Msg("m2", Me, 30, "see you at 8")));
            await h.Model.RefreshAsync();
            Assert.Equal(ChatLineState.Sent, Assert.Single(h.Model.Lines).State);
            Assert.Equal("", h.Model.Draft);
        }

        [Fact]
        public async Task TypedWordsTheServiceTookDontGoBackInTheBoxAndALateListingStillCounts()
        {
            var h = new Harness(Page(null), Page(null), Page(null));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.SetDraft, "see you at 8");
            h.Model.Run(ChatViewModel.Send);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(ChatLineState.Unlisted, Assert.Single(h.Model.Lines).State);
            Assert.Equal("", h.Model.Draft);
            Assert.True(h.Model.HasUnsent); // kept when the player goes on to another friend

            h.Pages.Enqueue(Page(null, Msg("m2", Me, 30, "see you at 8")));
            await h.Model.RefreshAsync();
            Assert.Equal(ChatLineState.Sent, Assert.Single(h.Model.Lines).State);
        }

        [Fact]
        public async Task AMessageIsFoundByTheIdTheServiceGaveItWhateverItsWordsOrTime()
        {
            var h = new Harness(Page(null, Msg("m1", Kai, 20)), Page(null, Msg("m1", Kai, 20), Msg("m2", Me, 1, "s** you at 8"))) { SentId = "m2" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.SetDraft, "see you at 8");
            h.Model.Run(ChatViewModel.Send);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(new[] { "m1", "m2" }, h.Model.Lines.Select(l => l.Id).Order());
            Assert.All(h.Model.Lines, l => Assert.Equal(ChatLineState.Sent, l.State));
        }

        [Theory]
        [InlineData("""{"conversationId":"AB-1","folder":"Primary","deleteHorizon":"0","messages":[{"messageId":"15","sender":"1","timestamp":"2026-01-05T18:01:00Z","contentPayload":{"content":{"parts":[{"contentType":"text","text":"secret"}]}}}]}""", true,
            "listed yes, same conversation yes, 1 messages, newest is it, from the player, 1.5 min old, id 2 digits, id given 2 digits, delete mark older, folder primary, more pages no")]
        [InlineData("""{"conversationId":"cd-2","folder":"secret","deleteHorizon":"16","continuationToken":"secret","messages":[{"messageId":"9","sender":"2","timestamp":"2026-01-05T18:00:00Z"},{"messageId":"secret"}]}""", false,
            "listed no, same conversation no, 2 messages, newest older, from the friend, 2.5 min old, id 1 digits, id given 2 digits, delete mark newer, folder other, more pages yes")]
        [InlineData("""{"messages":[{"messageId":"15","isDeleted":true}]}""", true,
            "listed yes, as deleted, same conversation unknown, 1 messages, newest none, id given 2 digits, delete mark unknown, folder none, more pages no")]
        [InlineData("""{"messages":[{"messageId":"15","sender":"1"}]}""", true,
            "listed yes, but it can't be read, same conversation unknown, 1 messages, newest none, id given 2 digits, delete mark unknown, folder none, more pages no")]
        [InlineData("""{"messages":null}""", false, "listed no, same conversation unknown, 0 messages, newest none, id given 2 digits, delete mark unknown, folder none, more pages no")]
        [InlineData("secret", false, "not readable")]
        public void TheLogSaysWhatCouldHideASentMessageAndNoIdsOrWords(string json, bool there, string expected)
        {
            var now = new DateTimeOffset(2026, 1, 5, 18, 2, 30, TimeSpan.Zero);
            Assert.Equal(expected, XboxMessageData.SentCheck(json, "15", "ab-1", "1", now, out bool found));
            Assert.Equal(there, found);
        }

        [Fact]
        public async Task AQuickReplyPressedTwiceGoesOnceHoweverFastTheServiceIs()
        {
            // As on Steam: the message is there as soon as it is taken, so nothing is on its way at the second press.
            var h = new Harness(Page(null)) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            Assert.True(h.Model.Run(ChatViewModel.Press));
            h.Now += TimeSpan.FromSeconds(3); // a slow answer: the rest counts from when the message is there
            h.Model.Take(Msg("a", Me, 31, "GG"));
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.False(h.Model.Sending);
            h.Now += TimeSpan.FromSeconds(1);
            Assert.False(h.Model.Run(ChatViewModel.Press));
            Assert.Equal(new[] { "GG" }, h.Sent);

            h.Model.Run(ChatViewModel.FocusAt, 3); // another one is meant
            Assert.True(h.Model.Run(ChatViewModel.Press));
            h.Send!.SetResult(ChatSend.Failed);
            await h.Model.LastSend;
            Assert.True(h.Model.Run(ChatViewModel.Press)); // not sent: again, at once
            h.Send!.SetResult(ChatSend.Failed);
            await h.Model.LastSend;
            Assert.Equal(new[] { "GG", "On my way", "On my way" }, h.Sent);

        }

        [Fact]
        public async Task AnOlderReplyThatWasntSentDoesntLetTheNewOneGoTwice()
        {
            // The first gets no answer and no read works; the second is taken, and the next read has only that one.
            var h = new Harness(Page(null));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Unanswered);
            await h.Model.LastSend;
            h.Now += ChatViewModel.ReplyRest;
            h.Model.Run(ChatViewModel.Press);
            h.SentId = "b";
            h.Pages.Enqueue(Page(null, Msg("b", Me, 31, "GG")));
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Contains(h.Model.Lines, l => l.State == ChatLineState.Failed);
            Assert.False(h.Model.Sending);
            Assert.False(h.Model.Run(ChatViewModel.Press));
            Assert.Equal(2, h.Sent.Count);
            h.Now += ChatViewModel.ReplyRest;
            Assert.True(h.Model.Run(ChatViewModel.Press)); // the same words, meant this time
        }

        [Fact]
        public async Task TheSameWordsSentBeforeDontCountAsThisMessage()
        {
            // "GG" a minute ago, and again now: the first one listed doesn't say the second arrived.
            var before = Msg("m1", Me, 29, "GG");
            var h = new Harness(Page(null, before), Page(null, before), Page(null, before));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State));
        }

        [Fact]
        public async Task TheSameWordsSentTwiceAndListedOnceLeaveTheOneThatIsntThere()
        {
            var second = Msg("b", Me, 31, "GG");
            var h = new Harness(Page(null), Page(null), Page(null)) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            h.Now += ChatViewModel.ReplyRest;
            h.Model.Run(ChatViewModel.Press);
            h.SentId = "b";
            h.Model.Take(second); // by itself, before the send is answered
            Assert.Contains(h.Model.Lines, l => l.State == ChatLineState.Unlisted);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(new[] { ChatLineState.Unlisted, ChatLineState.Sent }, h.Model.Lines.Select(l => l.State).OrderByDescending(l => l));
        }

        [Fact]
        public async Task TheSameWordsSentAgainWithoutAnAnswerAreTheOnesTheConversationLists()
        {
            // The first is taken and never listed; the second gets no answer, and a later read has one of them.
            var h = new Harness(Page(null), Page(null), Page(null), Page(null), Page(null), Page(null, Msg("b", Me, 31, "GG"))) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            h.Now += ChatViewModel.ReplyRest;
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Unanswered);
            await h.Model.LastSend;
            Assert.Equal(new[] { ChatLineState.Failed, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State).OrderBy(l => l == ChatLineState.Unlisted));
            await h.Model.RefreshAsync();
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State).OrderBy(l => l == ChatLineState.Unlisted));
        }

        [Fact]
        public async Task AMessageThatCameByItselfAndIsntInTheConversationDoesntVanish()
        {
            var asked = Msg("m1", Kai, 0);
            var h = new Harness(Page(null, asked), Page(null, asked), Page(null, asked)) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Model.Take(Msg("a", Me, 31, "GG"));
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State));
            Assert.False(h.Model.HasUnconfirmed);
        }

        [Fact]
        public async Task WithoutIdsTheSameWordsSentAgainWithoutAnAnswerAreTheOnesListed()
        {
            // As on Xbox: the service took the first and gives no id, and no read worked until one of them is listed.
            var h = new Harness(Page(null), null, null, null, null, Page(null, Msg("b", Me, 31, "GG")));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            foreach (var answer in new[] { ChatSend.Accepted, ChatSend.Unanswered })
            {
                h.Now += ChatViewModel.ReplyRest;
                h.Model.Run(ChatViewModel.Press);
                h.Send!.SetResult(answer);
                await h.Model.LastSend;
            }
            await h.Model.RefreshAsync();
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State).OrderBy(l => l));
        }

        [Fact]
        public async Task AMessageThatCameByItselfAndIsListedALittleLateWasNeverInDoubt()
        {
            var asked = Msg("m1", Kai, 0);
            var mine = Msg("a", Me, 31, "GG");
            var h = new Harness(Page(null, asked), Page(null, asked), Page(null, asked, mine));
            int doubts = 0;
            h.Model.NotListed += _ => doubts++;
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Model.Take(mine);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(0, doubts);
            Assert.Equal(new[] { "m1", "a" }, h.Model.Lines.Select(l => l.Id));
        }

        [Fact]
        public async Task TheFirstMessageEverThatOnlyCameByItselfDoesntCountAsListed()
        {
            var h = new Harness(Page(null), Page(null), Page(null)) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Model.Take(Msg("a", Me, 31, "GG"));
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(ChatLineState.Unlisted, Assert.Single(h.Model.Lines).State);
        }

        [Fact]
        public async Task TheSameWordsTwiceThatBothCameByThemselvesAndAreListedOnceLeaveTheOther()
        {
            var asked = Msg("m1", Kai, 0);
            var second = Msg("b", Me, 32, "GG");
            var h = new Harness(Page(null, asked)) { SentId = "a" };
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            foreach (var copy in new[] { Msg("a", Me, 31, "GG"), second })
            {
                h.Now += ChatViewModel.ReplyRest;
                h.SentId = copy.Id;
                h.Model.Run(ChatViewModel.Press);
                h.Model.Take(copy);
                h.Send!.SetResult(ChatSend.Accepted);
                await h.Model.LastSend; // no read works
            }
            Assert.All(h.Model.Lines, l => Assert.Equal(ChatLineState.Sent, l.State));
            Assert.True(h.Model.HasUnconfirmed);
            h.Pages.Enqueue(Page(null, asked, second));
            await h.Model.RefreshAsync();
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Sent, ChatLineState.Unlisted }, h.Model.Lines.Select(l => l.State).OrderBy(l => l));
            Assert.False(h.Model.HasUnconfirmed);
        }

        [Fact]
        public async Task AMessageThatIsntListedStaysWhereItWasWrittenAndIsLookedForAWhile()
        {
            var asked = Msg("m1", Kai, 0);
            var h = new Harness(rewrites: false, follow: true, Page(null, asked), Page(null, asked), Page(null, asked), Page(null, asked, Msg("m3", Kai, 40)));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            await h.Model.LastFollow;
            Assert.Equal(6, h.Asked.Count); // the first, two to confirm, three more
            Assert.Equal(new[] { ChatLineState.Sent, ChatLineState.Unlisted, ChatLineState.Sent }, h.Model.Lines.Select(l => l.State));
            Assert.Equal("m3", h.Model.Lines[^1].Id);
        }

        [Fact]
        public async Task AClockFarAheadOfTheServicesDoesntMakeAnArrivedMessageUnsent()
        {
            var h = new Harness(Page(null, Msg("m1", Kai, 0)), Page(null, Msg("m1", Kai, 0), Msg("m2", Me, 1, "GG")));
            h.Now = Noon.AddHours(3);
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.FocusAt, 2);
            h.Model.Run(ChatViewModel.Press);
            h.Send!.SetResult(ChatSend.Accepted);
            await h.Model.LastSend;
            Assert.Equal(new[] { "m1", "m2" }, h.Model.Lines.Select(l => l.Id));
        }

        [Fact]
        public async Task MoreThanAPageOfNewMessagesLeavesNoGap()
        {
            var h = new Harness(Page("t1", Msg("m1", Kai, 1)), Page("t9", Msg("m8", Kai, 8), Msg("m9", Kai, 9)), Page(null, Msg("m5", Kai, 5)));
            await h.Model.LoadAsync();
            await h.Model.RefreshAsync();
            Assert.Equal(new[] { "m8", "m9" }, h.Model.Lines.Select(l => l.Id));
            h.Model.Run(ChatViewModel.Older);
            await h.Model.LastOlder;
            Assert.Equal(new[] { "m5", "m8", "m9" }, h.Model.Lines.Select(l => l.Id));
            Assert.Equal(new string?[] { null, null, "t9" }, h.Asked);
        }

        [Fact]
        public async Task ASlowEarlierReadDoesntTakeAwayWhatALaterOneShowed()
        {
            var answers = new List<TaskCompletionSource<ChatPage?>>();
            var model = new ChatViewModel(new Person(FriendService.Xbox, Kai, "Kai", null, true, null, null, null), () => Me, new[] { "GG" },
                _ => { answers.Add(new()); return answers[^1].Task; }, _ => Task.FromResult(ChatSend.Accepted), () => { }, () => { }, () => Noon);
            var slow = model.RefreshAsync();
            var later = model.RefreshAsync();
            answers[1].SetResult(Page(null, Msg("m1", Kai, 0), Msg("m2", Kai, 1)));
            Assert.True(await later);
            answers[0].SetResult(Page(null, Msg("m1", Kai, 0)));
            Assert.False(await slow);
            Assert.Equal(new[] { "m1", "m2" }, model.Lines.Select(l => l.Id));
        }

        [Fact]
        public async Task ARefusedMessageIsMarkedGoesBackInTheBoxAndIsNeverRetriedByItself()
        {
            var h = new Harness(Page(null));
            await h.Model.LoadAsync();
            Assert.True(h.Model.Run(ChatViewModel.SetDraft, "  see you at 8 "));
            Assert.Equal(ChatRowKind.Send, h.Model.Row[^1].Kind);
            Assert.True(h.Model.Run(ChatViewModel.Send));
            Assert.Equal(new[] { "see you at 8" }, h.Sent);
            Assert.Equal("", h.Model.Draft);

            h.Send!.SetResult(ChatSend.Failed);
            await h.Model.LastSend;
            Assert.Equal(ChatLineState.Failed, Assert.Single(h.Model.Lines).State);
            Assert.Equal("see you at 8", h.Model.Draft);
            Assert.Single(h.Sent); // nothing more until the player presses again

            // Sent again: the new attempt replaces the refused one.
            Assert.True(h.Model.Run(ChatViewModel.Send));
            Assert.Equal(2, h.Sent.Count);
            Assert.Equal(ChatLineState.Sending, Assert.Single(h.Model.Lines).State);
        }

        [Fact]
        public void EmptyTextIsNeverSent()
        {
            var h = new Harness();
            Assert.False(h.Model.Run(ChatViewModel.Send));
            h.Model.Run(ChatViewModel.SetDraft, "   ");
            Assert.False(h.Model.Run(ChatViewModel.Send));
            Assert.Empty(h.Sent);
            Assert.True(h.Model.Run(ChatViewModel.SetDraft, new string('a', 300)));
            Assert.Equal(ChatText.MaxLength, h.Model.Draft.Length);
        }

        [Fact]
        public void TheRowMovesAlongRepliesTheBoxAndSend()
        {
            var h = new Harness();
            Assert.Equal(5, h.Model.Row.Count); // four replies and the box; Send only with text
            Assert.False(h.Model.Run(ChatViewModel.FocusPrevious));
            for (int i = 0; i < 4; i++) Assert.True(h.Model.Run(ChatViewModel.FocusNext));
            Assert.False(h.Model.Run(ChatViewModel.FocusNext));
            Assert.Equal(h.Model.TypeIndex, h.Model.Focus);
            Assert.True(h.Model.Run(ChatViewModel.Press)); // the box: start typing
            Assert.Equal(1, h.Typing);
            Assert.Empty(h.Sent);
            Assert.True(h.Model.Run(ChatViewModel.Close));
            Assert.Equal(1, h.Closed);
        }

        [Fact]
        public async Task OlderPagesGoAboveAndARepeatedTokenStopsAsking()
        {
            var h = new Harness(Page("t1", Msg("m3", Kai, 3)), Page("t2", Msg("m1", Kai, 1), Msg("m2", Me, 2)), Page("t2", Msg("m0", Kai, 0)));
            await h.Model.LoadAsync();
            Assert.True(h.Model.Run(ChatViewModel.Older));
            await h.Model.LastOlder;
            Assert.Equal(new[] { "m1", "m2", "m3" }, h.Model.Lines.Select(l => l.Id));
            Assert.True(h.Model.Run(ChatViewModel.Older));
            await h.Model.LastOlder;
            Assert.Equal(new[] { "m0", "m1", "m2", "m3" }, h.Model.Lines.Select(l => l.Id));
            Assert.False(h.Model.HasOlder);
            Assert.False(h.Model.Run(ChatViewModel.Older));
            Assert.Equal(new string?[] { null, "t1", "t2" }, h.Asked);
        }

        [Fact]
        public async Task ARefreshDropsWhatWasDeletedButKeepsOlderPages()
        {
            var h = new Harness(Page("t1", Msg("m3", Kai, 3), Msg("m4", Kai, 4), Msg("m5", Kai, 5)), Page(null, Msg("m1", Kai, 1)));
            await h.Model.LoadAsync();
            h.Model.Run(ChatViewModel.Older);
            await h.Model.LastOlder;
            // m4 deleted meanwhile, m6 new; m1 is older than the newest page, so it stays.
            h.Pages.Enqueue(Page("t1", Msg("m3", Kai, 3), Msg("m5", Kai, 5), Msg("m6", Kai, 6)));
            await h.Model.RefreshAsync();
            Assert.Equal(new[] { "m1", "m3", "m5", "m6" }, h.Model.Lines.Select(l => l.Id));
        }
    }
}
