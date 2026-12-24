#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Development only, Debug builds: invented friends for looking at the Friends tab, from the file dev-friends in
    /// LocalState (DevPreview.FriendsFile): <c>{ "linked": ["steam", "xbox"], "people": [{ "service": "steam", "name": "…",
    /// "online": true, "game": "…", "lastGame": "…", "hoursAgo": 3, "avatar": "…", "unread": true,
    /// "messages": [{ "mine": false, "text": "…", "minutesAgo": 5 }] }] }</c>. A service in "linked" counts as signed in;
    /// "lost" lists services whose sign-in ended and "failed" those that couldn't be read. "people" may be empty. Read again at every refresh. Messages (<see cref="PreviewChat"/>) never leave the device: what
    /// is sent only appears here.
    /// </summary>
    internal static class FriendsPreview
    {
        public static (HashSet<FriendService> Linked, List<Person> People, Dictionary<FriendService, FriendServiceState> States) Read(string file)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            HashSet<FriendService> Services(string name)
            {
                var found = new HashSet<FriendService>();
                if (doc.RootElement.TryGetProperty(name, out var services))
                    foreach (var s in services.EnumerateArray())
                        if (Enum.TryParse<FriendService>(s.GetString(), ignoreCase: true, out var service)) found.Add(service);
                return found;
            }
            var (linked, lost, failed) = (Services("linked"), Services("lost"), Services("failed"));
            var people = new List<Person>();
            if (doc.RootElement.TryGetProperty("people", out var list))
                foreach (var p in list.EnumerateArray())
                {
                    string? Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    if (!Enum.TryParse<FriendService>(Text("service"), ignoreCase: true, out var service) || Text("name") is not string person) continue;
                    people.Add(new Person(service, "demo-" + people.Count, person, Text("avatar"),
                        p.TryGetProperty("online", out var on) && on.ValueKind == JsonValueKind.True, Text("game"), Text("lastGame"),
                        p.TryGetProperty("hoursAgo", out var h) && h.TryGetDouble(out double hours) ? DateTimeOffset.UtcNow.AddHours(-hours) : null)
                    { StatusKnown = service != FriendService.Epic });
                }
            var states = Enum.GetValues<FriendService>().ToDictionary(s => s, s => FriendsStatus.Of(linked.Contains(s) || failed.Contains(s), lost.Contains(s),
                failed.Contains(s), linked.Contains(s) ? people.Count(p => p.Service == s) : null, keptFresh: false));
            return (linked, people, states);
        }
    }

    /// <summary>
    /// Debug builds: the conversations written in dev-friends, behind the same interface as a real service, for one that
    /// Scarlett can answer on (Xbox) and one it only reads (Steam). Nothing goes out. A message with "fail" in it is
    /// refused, and one with "lost" is taken and never listed, as Xbox Live has done.
    /// </summary>
    internal sealed class PreviewChat : IChatService
    {
        private const string Player = "demo-me";
        private readonly string _file;
        private readonly List<(string Friend, ChatMessage Message)> _sent = new();

        private readonly Func<bool>? _on, _offered;

        /// <param name="on">For a chat the player turns on in Settings: whether it is.</param>
        /// <param name="offered">For one of those: whether this update channel has it.</param>
        public PreviewChat(string file, FriendService service, Func<bool>? on = null, Func<bool>? offered = null)
        {
            _file = file;
            Service = service;
            _on = on;
            _offered = offered;
        }

        public FriendService Service { get; }
        private bool On => _on?.Invoke() ?? true;
        public ChatAbilities Can => new(Read: On, Send: On, History: true, Unread: true, ChatText.MaxLength);
        public bool SignedIn => true;
        public string? Me => Player;

        public bool CanTurnOn => _offered?.Invoke() == true && !On;

        public Task<IReadOnlyList<ChatConversation>?> InboxAsync()
        {
            IReadOnlyList<ChatConversation> list = Conversations().Where(c => c.Messages.Count > 0)
                .Select(c => new ChatConversation(Service, c.Friend, c.Friend, ServiceRead: !c.Unread, Muted: false, c.Messages[^1])).ToList();
            return Task.FromResult<IReadOnlyList<ChatConversation>?>(list);
        }

        public Task<ChatPage?> ConversationAsync(string friendId, string? continuation) =>
            _refuses && !(_refuses = false) ? throw new ChatRefusedException(ChatStop.Refused, "demo") : Task.FromResult<ChatPage?>(new ChatPage(Conversations().FirstOrDefault(c => c.Friend == friendId).Messages ?? new(), null));

        public Task<ChatSend> SendAsync(string friendId, string text)
        {
            if (text.Contains("fail", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(ChatSend.Failed);
            if (text.Contains("blocked", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(ChatSend.NotAllowed);
            if (text.Contains("stop", StringComparison.OrdinalIgnoreCase)) _refuses = true;
            if (text.Contains("answer", StringComparison.OrdinalIgnoreCase)) _ = AnswerAsync(friendId);
            if (!text.Contains("lost", StringComparison.OrdinalIgnoreCase))
                _sent.Add((friendId, new ChatMessage("sent-" + _sent.Count, Player, DateTimeOffset.UtcNow, text, false)));
            return Task.FromResult(ChatSend.Accepted);
        }

        // "answer" in a message sent: the friend types, and a message arrives. "stop": the next read is refused, once.
        private Action<ChatEvent>? _said;
        private bool _refuses;

        public bool HasLive => Can.Read;

        public async Task LiveAsync(Action<ChatEvent> said, System.Threading.CancellationToken ct)
        {
            _said = said;
            said(new ChatEvent(ChatEventKind.Connected));
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
        }

        private async Task AnswerAsync(string friend)
        {
            await Task.Delay(1000);
            _said?.Invoke(new ChatEvent(ChatEventKind.Typing, friend));
            await Task.Delay(4000);
            var message = new ChatMessage("sent-" + _sent.Count, friend, DateTimeOffset.UtcNow, "On my way 🎮", false);
            _sent.Add((friend, message));
            _said?.Invoke(new ChatEvent(ChatEventKind.Message, friend, Message: message));
        }

        private List<(string Friend, bool Unread, List<ChatMessage> Messages)> Conversations()
        {
            var list = new List<(string, bool, List<ChatMessage>)>();
            using var doc = JsonDocument.Parse(File.ReadAllText(_file));
            if (!doc.RootElement.TryGetProperty("people", out var people)) return list;
            int number = -1;
            foreach (var p in people.EnumerateArray())
            {
                number++;
                if (!Enum.TryParse<FriendService>(p.GetProperty("service").GetString(), ignoreCase: true, out var service) || service != Service) continue;
                string friend = "demo-" + number;
                var messages = new List<ChatMessage>();
                if (p.TryGetProperty("messages", out var written))
                    foreach (var m in written.EnumerateArray())
                    {
                        // As of when Scarlett started, so a message doesn't move with every read.
                        var at = Started.AddMinutes(-(m.TryGetProperty("minutesAgo", out var ago) ? ago.GetDouble() : 0));
                        bool mine = m.TryGetProperty("mine", out var own) && own.ValueKind == JsonValueKind.True;
                        messages.Add(new ChatMessage($"{friend}-{messages.Count}", mine ? Player : friend, at, m.TryGetProperty("text", out var t) ? t.GetString() : null,
                            m.TryGetProperty("other", out var o) && o.ValueKind == JsonValueKind.True,
                            m.TryGetProperty("extra", out var x) && Enum.TryParse<ChatExtra>(x.GetString(), out var extra) ? extra : ChatExtra.None));
                    }
                messages.AddRange(_sent.Where(s => s.Friend == friend).Select(s => s.Message));
                list.Add((friend, p.TryGetProperty("unread", out var u) && u.ValueKind == JsonValueKind.True, messages));
            }
            return list;
        }

        private static readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
    }
}
#endif
