using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What Scarlett knows about one service's inbox between polls: which message each conversation ended on, to tell a new
    /// message from one already seen, and when each conversation was last opened in Scarlett, for its unread mark.
    /// Nothing here touches the service: Scarlett never marks anything read there, so the service's own app keeps its
    /// unread marks. XAML-free, so the tests can hold it.
    /// </summary>
    internal sealed class ChatInbox
    {
        /// <summary>Conversations whose "last opened" is kept at most: the oldest go first.</summary>
        public const int MaxOpened = 300;

        private readonly Dictionary<string, (string? Id, DateTimeOffset At)> _last = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ChatConversation> _conversations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _opened;

        /// <param name="opened">When each conversation was last opened in Scarlett (friend key → Unix ms), as saved.</param>
        public ChatInbox(Dictionary<string, long>? opened = null) => _opened = opened ?? new(StringComparer.Ordinal);

        /// <summary>A poll has been taken in since the start (or the last <see cref="Reset"/>).</summary>
        public bool Baselined { get; private set; }

        /// <summary>The signed-in player's id on the service, as the last poll was told.</summary>
        public string? Me { get; private set; }

        public IReadOnlyDictionary<string, long> Opened => _opened;

        public IReadOnlyCollection<ChatConversation> Conversations => _conversations.Values;

        /// <summary>Conversations with a message that arrived by itself since the read under way began: its answer may be from before it.</summary>
        private readonly HashSet<string> _since = new(StringComparer.Ordinal);

        /// <summary>A poll is asked for now: what arrives until its answer isn't taken back by it.</summary>
        public void ReadBegan() => _since.Clear();

        /// <summary>
        /// Takes a poll's answer and gives the conversations with a new message from the friend: their last message
        /// changed since the last poll (or the conversation is new), and it isn't the player's own. The first poll is a
        /// silent baseline: what was there before Scarlett started isn't news. Muted conversations are never news.
        /// </summary>
        public IReadOnlyList<ChatConversation> Update(IEnumerable<ChatConversation> now, string? me) =>
            Take(now.Where(c => !_since.Contains(c.Key)), me);

        private IReadOnlyList<ChatConversation> Take(IEnumerable<ChatConversation> now, string? me)
        {
            bool baseline = !Baselined;
            Me = me;
            var fresh = new List<ChatConversation>();
            foreach (var c in now)
            {
                _conversations[c.Key] = c;
                string? id = c.Last?.Id;
                bool known = _last.TryGetValue(c.Key, out var before);
                _last[c.Key] = (id, c.Last?.At ?? before.At);
                // By time as well as id: Steam's inbox has no ids, so what the open conversation showed goes by another there,
                // and a newest message deleted leaves an older one, which isn't news either.
                if (baseline || id == null || (known && (before.Id == id || c.Last!.At <= before.At))) continue;
                if (me == null || c.Last!.SenderId == me || c.Muted) continue;
                fresh.Add(c);
            }
            Baselined = true;
            return fresh;
        }

        /// <summary>
        /// The open conversation was read and ends on <paramref name="last"/>: the inbox's next answer with that message
        /// isn't news, and everything up to it has been seen, but nothing after it. <paramref name="listed"/> is when the
        /// newest message the inbox knew of as that read began was sent: the read covers it even where the conversation
        /// doesn't show it (deleted, or a kind Scarlett hides). False when nothing changed.
        /// </summary>
        public bool Saw(string key, ChatMessage? last, DateTimeOffset? listed)
        {
            if (last != null && (!_last.TryGetValue(key, out var known) || known.At <= last.At))
            {
                _last[key] = (last.Id, last.At);
                if (_conversations.TryGetValue(key, out var c) && (c.Last == null || c.Last.At <= last.At))
                    _conversations[key] = c with { Last = last };
            }
            long at = Math.Max(last?.At.ToUnixTimeMilliseconds() ?? 0, listed?.ToUnixTimeMilliseconds() ?? 0);
            if (at == 0 || (_opened.TryGetValue(key, out long seen) && seen >= at)) return false;
            SetOpened(key, at);
            return true;
        }

        /// <summary>
        /// The conversation was opened in Scarlett. Kept as the later of now and its newest message's time, so a clock
        /// that runs a little behind the service's doesn't leave it unread.
        /// </summary>
        public void MarkOpened(string key, DateTimeOffset now)
        {
            long at = now.ToUnixTimeMilliseconds();
            if (_conversations.TryGetValue(key, out var c) && c.Last is { } last) at = Math.Max(at, last.At.ToUnixTimeMilliseconds());
            SetOpened(key, at);
        }

        /// <summary>Chat was turned off for this service: when its conversations were opened isn't kept either. False when there was nothing.</summary>
        public bool ForgetOpened(FriendService service)
        {
            var its = _opened.Keys.Where(k => k.StartsWith(service.ToString().ToLowerInvariant() + ":", StringComparison.Ordinal)).ToList();
            foreach (var key in its) _opened.Remove(key);
            return its.Count > 0;
        }

        private void SetOpened(string key, long at)
        {
            _opened[key] = at;
            if (_opened.Count > MaxOpened)
                foreach (var old in _opened.OrderBy(o => o.Value).Take(_opened.Count - MaxOpened).Select(o => o.Key).ToList())
                    _opened.Remove(old);
        }

        /// <summary>
        /// Unread: the conversation ends on a message from the friend that was seen neither here (Scarlett marks nothing as
        /// read on the service, so it keeps its own time) nor, by what the service says, anywhere else. A muted one never is.
        /// </summary>
        public bool IsUnread(string key)
        {
            if (!_conversations.TryGetValue(key, out var c) || c.Last is not { } last) return false;
            if (Me == null || last.SenderId == Me || c.Muted || c.ServiceRead) return false;
            return !_opened.TryGetValue(key, out var opened) || last.At.ToUnixTimeMilliseconds() > opened;
        }

        /// <summary>
        /// A message that arrived by itself, put on the conversation as the inbox last listed it. True when it is news.
        /// Never before the first poll: that one is the silent baseline.
        /// </summary>
        public bool Arrived(FriendService service, string friendId, string? conversationId, ChatMessage message)
        {
            if (!Baselined) return false;
            var before = With(service.ToString().ToLowerInvariant() + ":" + friendId);
            if (before?.Last is { } last && last.At > message.At) return false; // late, after a newer one
            _since.Add(service.ToString().ToLowerInvariant() + ":" + friendId);
            return Take(new[] { new ChatConversation(service, friendId, before?.Id ?? conversationId ?? friendId, ServiceRead: false, before?.Muted ?? false, message) }, Me).Count > 0;
        }

        /// <summary>The friend of a conversation known only by its own id; null when the inbox hasn't listed it.</summary>
        public string? FriendOf(string? conversationId) => conversationId == null ? null : _conversations.Values.FirstOrDefault(c => c.Id == conversationId)?.FriendId;

        /// <summary>The conversation the inbox last listed with this friend; null for none.</summary>
        public ChatConversation? With(string key) => _conversations.GetValueOrDefault(key);

        public IReadOnlyCollection<string> UnreadKeys => _conversations.Keys.Where(IsUnread).ToList();

        public int UnreadCount => _conversations.Keys.Count(IsUnread);

        /// <summary>Signed out, or another account: the next poll is a silent baseline again. "Last opened" stays.</summary>
        public void Reset()
        {
            _last.Clear();
            _conversations.Clear();
            _since.Clear();
            Baselined = false;
            Me = null;
        }
    }

    /// <summary>
    /// Settings → Home → Message pop-ups. Off, or outside games: a notice while Scarlett is in front. There is no pop-up over
    /// a game, as that would mean asking the services for messages behind it, and Scarlett asks for nothing while you play.
    /// </summary>
    internal static class MessagePopupRule
    {
        /// <summary>The setting's values.</summary>
        public const string Off = "off", OutsideGames = "outside-games";

        /// <summary>How often the inboxes are read while Scarlett is in front.</summary>
        public static readonly TimeSpan InFrontEvery = TimeSpan.FromSeconds(30);

        /// <summary>A saved value; anything unknown (or nothing) is the default, outside games.</summary>
        public static string ModeFor(string? saved) => saved == Off ? Off : OutsideGames;

        /// <summary>Whether a new message is announced: only while Scarlett is in front, and not for the conversation open there.</summary>
        public static bool Announces(string? saved, bool scarlettInFront, bool conversationOpen) =>
            ModeFor(saved) != Off && scarlettInFront && !conversationOpen;

        /// <summary>
        /// Whether an inbox is due: only while Scarlett is in front and awake, <see cref="InFrontEvery"/> after the last read
        /// (<paramref name="nudged"/>, coming back to Scarlett or opening Friends: 10 s after it), and after failures later
        /// each time, up to 5 minutes, so a service that is down isn't hammered.
        /// </summary>
        /// <param name="every">Another pace than <see cref="InFrontEvery"/> (<see cref="ChatLiveRule.InboxEvery"/>).</param>
        public static bool Due(bool inFront, bool asleep, TimeSpan since, int failures, bool nudged, TimeSpan? every = null)
        {
            if (!inFront || asleep) return false;
            // A little slack: the timer's 30 s and the read's 30 s shouldn't miss each other by a few milliseconds.
            if (since < (nudged ? TimeSpan.FromSeconds(10) : (every ?? InFrontEvery) - TimeSpan.FromSeconds(2))) return false;
            return failures == 0 || since >= TimeSpan.FromSeconds(Math.Min(300, 30 * (1 << Math.Min(failures, 4))));
        }
    }
}
