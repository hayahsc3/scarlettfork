using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>How a line of the conversation stands: on the service, on its way there, taken but not checked yet, or not sent.</summary>
    internal enum ChatLineState { Sent, Sending, Unconfirmed, Unlisted, Failed }

    /// <summary>A line of the conversation as the screen shows it, oldest first.</summary>
    /// <param name="Mine">The player wrote it: shown on the right.</param>
    /// <param name="Extra">What it holds besides text, when that is known.</param>
    /// <param name="Why">For one that wasn't sent: what the service said.</param>
    internal sealed record ChatLine(string Id, bool Mine, string? Text, bool HasOther, DateTimeOffset At, ChatLineState State, ChatExtra Extra = ChatExtra.None, ChatSend Why = ChatSend.Failed);

    internal enum ChatRowKind { Reply, Type, Send, Retry }

    /// <summary>A place on the reply row: a quick reply, the message box, or Send (only while the box has text). While nothing is asked of the service (<see cref="ChatStop"/>), only Try again.</summary>
    internal sealed record ChatRowItem(ChatRowKind Kind, string Text);

    internal enum ChatStatus { Loading, Ready, Failed }

    /// <summary>
    /// A conversation with one friend: its messages, newest at the bottom, and a row of quick replies, the message box
    /// and Send. A message is only ever sent by an explicit press (a quick reply, Send, or Enter in the box); while it
    /// goes it shows as sending, and a refused one stays marked "Couldn't send", with its text back in the box for the
    /// player to send again. Nothing is retried by itself. Messages live in memory only. No XAML here.
    /// </summary>
    internal sealed class ChatViewModel : SurfaceModel
    {
        // Data feeds
        public const string FriendFeed = "chat.friend", LinesFeed = "chat.lines", RowFeed = "chat.row", FocusFeed = "chat.focus",
            DraftFeed = "chat.draft", StatusFeed = "chat.status", SendingFeed = "chat.sending", MoreFeed = "chat.more",
            StoppedFeed = "chat.stopped", TypingFeed = "chat.typing";

        // Actions
        public const string FocusPrevious = "chat.focus.previous", FocusNext = "chat.focus.next", FocusAt = "chat.focus.set",
            Press = "chat.press", Send = "chat.send", Type = "chat.type", SetDraft = "chat.draft.set", Older = "chat.older",
            Reload = "chat.reload", Close = "chat.close";

        /// <summary>A message sent from here stays shown this long while the service's answers don't list it yet.</summary>
        private static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(2);

        /// <summary>
        /// After the service says it took a message, the conversation is read again after these waits: the message only
        /// counts as sent once it's listed there. Xbox Live has given ids to messages its conversations then never listed.
        /// </summary>
        private static readonly TimeSpan[] ConfirmWaits = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5) };

        /// <summary>One the service took and doesn't list is looked for this much longer, about a minute in all, without holding up the next message.</summary>
        private static readonly TimeSpan[] FollowWaits = { TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30) };

        /// <summary>How the confirming reads wait. The tests make it instant.</summary>
        internal static Func<TimeSpan, Task> Wait = Task.Delay;

        private readonly Func<string?> _whoAmI;
        private readonly IReadOnlyList<string> _quickReplies;
        private readonly Func<string?, Task<ChatPage?>> _read;
        private readonly Func<string, Task<ChatSend>> _send;
        private readonly Func<string?>? _sentId;
        private readonly bool _follow;
        private readonly Action _close, _beginTyping;
        private readonly Action? _retry;
        private readonly Func<DateTimeOffset> _now;
        private readonly int _maxLength;
        private readonly bool _rewrites;

        /// <summary>From the service, oldest first.</summary>
        private List<ChatMessage> _received = new();

        /// <summary>Messages that arrived by themselves: the last read begun by then. That one and those before may not have them yet.</summary>
        private readonly Dictionary<string, int> _arrived = new(StringComparer.Ordinal);

        /// <summary>Sent from here and arrived by themselves, by the service's id: no read has listed them yet, so one may still say they aren't there.</summary>
        private readonly Dictionary<string, Outgoing> _onlyLive = new(StringComparer.Ordinal);

        /// <summary>Messages taken back: the last read begun by then. That one and those before may still have them.</summary>
        private readonly Dictionary<string, int> _removed = new(StringComparer.Ordinal);

        /// <summary>A message sent from here that the conversation doesn't list yet.</summary>
        private sealed class Outgoing
        {
            public required int Number;
            public required string Text;
            public required DateTimeOffset At;
            /// <summary>The service's copy is no older than this, by the service's own clock where it is known: the device's may be wrong.</summary>
            public required DateTimeOffset NotBefore;
            /// <summary>The last read already under way when it was sent: it and those before say nothing about it.</summary>
            public int ReadsBefore;
            /// <summary>The player's messages with the same words that were there before this one: none of them is it.</summary>
            public required HashSet<string> Before;
            /// <summary>Typed, not a quick reply: its words go back in the box when it isn't sent.</summary>
            public required bool Typed;
            public ChatLineState State = ChatLineState.Sending;
            public ChatSend Why = ChatSend.Failed;
            /// <summary>The send and the reads right after it are still under way: they say how it ended, not a read in between.</summary>
            public bool Checking = true;
            /// <summary>The service has it, as far as it said.</summary>
            public bool Taken => Id != null || Why == ChatSend.Accepted || State == ChatLineState.Unlisted;
            /// <summary>The id the service gave it, when it gave one: the surest way to find it in the conversation.</summary>
            public string? Id;
        }

        /// <summary>
        /// The same quick reply pressed again this soon is one press too many: the cursor stays on it, and a service that
        /// says at once that it has the message leaves nothing on its way to wait for.
        /// </summary>
        internal static readonly TimeSpan ReplyRest = TimeSpan.FromSeconds(2);
        /// <summary>The quick reply sent last, and when it was pressed, or was there if that came later.</summary>
        private (Outgoing Sent, DateTimeOffset At)? _replied;

        private readonly List<Outgoing> _outgoing = new();
        private int _sent, _follows;
        private string? _continuation;
        private bool _loadingOlder;
        /// <summary>Reads of the newest page: how many were started, and the latest one that answered. They can overlap.</summary>
        private int _reads, _readShown;

        /// <param name="me">The player's id on the service, as of now: their messages go on the right.</param>
        /// <param name="quickReplies">"Want to play?", "Give me 5 min", … in the player's language.</param>
        /// <param name="read">A page of the conversation: the newest (null) or the one before a continuation. Null when it couldn't be read.</param>
        /// <param name="send">Sends a text message, once.</param>
        /// <param name="close">Back to Friends.</param>
        /// <param name="beginTyping">Focuses the message box and brings up the keyboard.</param>
        /// <param name="retry">Asks a service again that refused (<see cref="Stopped"/>).</param>
        /// <param name="maxLength">The longest message the service takes.</param>
        /// <param name="rewrites">The service may list a message sent in words of its own.</param>
        /// <param name="sentId">The id the service gave the message just sent; null when it gave none.</param>
        /// <param name="follow">Look for a message the service took and doesn't list for about a minute.</param>
        public ChatViewModel(Person friend, Func<string?> me, IReadOnlyList<string> quickReplies, Func<string?, Task<ChatPage?>> read,
            Func<string, Task<ChatSend>> send, Action close, Action beginTyping, Func<DateTimeOffset>? now = null, Action? retry = null,
            int maxLength = ChatText.MaxLength, bool rewrites = false, Func<string?>? sentId = null, bool follow = false)
        {
            Friend = friend;
            _whoAmI = me;
            _quickReplies = quickReplies;
            _read = read;
            _send = send;
            _close = close;
            _beginTyping = beginTyping;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _retry = retry;
            _maxLength = maxLength;
            _rewrites = rewrites;
            _sentId = sentId;
            _follow = follow;

            AddFeed(FriendFeed, () => Friend);
            AddFeed(LinesFeed, () => Lines);
            AddFeed(RowFeed, () => Row);
            AddFeed(FocusFeed, () => Focus);
            AddFeed(DraftFeed, () => Draft);
            AddFeed(StatusFeed, () => Status);
            AddFeed(SendingFeed, () => Sending);
            AddFeed(MoreFeed, () => HasOlder);
            AddFeed(StoppedFeed, () => Stopped);
            AddFeed(TypingFeed, () => FriendTyping);

            AddAction(FocusPrevious, _ => Focus > 0 && SetFocus(Focus - 1));
            AddAction(FocusNext, _ => Focus < Row.Count - 1 && SetFocus(Focus + 1));
            AddAction(FocusAt, arg => arg is int i && SetFocus(i));
            AddAction(Press, _ => PressFocused());
            AddAction(Send, _ => SendText(Draft, fromDraft: true));
            AddAction(Type, _ => { if (Stopped != ChatStop.None) return false; _beginTyping(); return true; });
            AddAction(SetDraft, arg => SetDraftText(arg as string));
            AddAction(Older, _ => { if (!CanLoadOlder) return false; LastOlder = LoadOlderAsync(); return true; });
            AddAction(Reload, _ => { LastRead = RefreshAsync(); return true; });
            AddAction(Close, _ => { _close(); return true; });
        }

        public Person Friend { get; }

        /// <summary>Called after anything the screen shows has changed (also after an answer arrives).</summary>
        public event Action? Changed;

        public ChatStatus Status { get; private set; } = ChatStatus.Loading;

        /// <summary>What's in the message box.</summary>
        public string Draft { get; private set; } = "";

        /// <summary>A message is on its way: the next waits for it, so they arrive in order.</summary>
        public bool Sending => _outgoing.Any(o => o.State == ChatLineState.Sending);

        /// <summary>A message the service took that no read has been able to check yet: the next one settles it.</summary>
        public bool HasUnconfirmed => _onlyLive.Count > 0 || _outgoing.Any(o => o.State == ChatLineState.Unconfirmed);

        /// <summary>Something here would be lost with this model: a message on its way or not sent, or words in the box.</summary>
        public bool HasUnsent => _outgoing.Count > 0 || _onlyLive.Count > 0 || Draft.Length > 0;

        /// <summary>The service has older messages before the first one shown.</summary>
        public bool HasOlder => _continuation != null;

        public bool CanLoadOlder => _continuation != null && !_loadingOlder && Status == ChatStatus.Ready;

        /// <summary>Nothing is asked of the service until the player presses Try again, and nothing can be sent.</summary>
        public ChatStop Stopped { get; private set; }

        /// <summary>The friend is typing, as far as the service says.</summary>
        public bool FriendTyping { get; private set; }

        /// <summary>The place on <see cref="Row"/> the cursor is on.</summary>
        public int Focus { get; private set; }

        /// <summary>The last read, send and older page started (for the tests, which wait for them).</summary>
        public Task LastRead { get; private set; } = Task.CompletedTask;
        public Task LastSend { get; private set; } = Task.CompletedTask;
        public Task LastFollow { get; private set; } = Task.CompletedTask;

        /// <summary>A conversation read after a send doesn't have the message: how it is shown now.</summary>
        public event Action<ChatLineState>? NotListed;

        /// <summary>A message is marked as not sent, whichever way it went wrong.</summary>
        public event Action? NotSent;

        /// <summary>The newest page came: what the friend wrote is on screen now.</summary>
        public event Action? NewestRead;
        public Task LastOlder { get; private set; } = Task.CompletedTask;

        public IReadOnlyList<ChatRowItem> Row
        {
            get
            {
                if (Stopped != ChatStop.None)
                    return new[] { new ChatRowItem(ChatRowKind.Retry, "") };
                var row = _quickReplies.Select(r => new ChatRowItem(ChatRowKind.Reply, r)).ToList();
                row.Add(new ChatRowItem(ChatRowKind.Type, Draft));
                if (Draft.Length > 0) row.Add(new ChatRowItem(ChatRowKind.Send, Draft));
                return row;
            }
        }

        public int TypeIndex => _quickReplies.Count;

        public IReadOnlyList<ChatLine> Lines
        {
            get
            {
                string? me = _whoAmI();
                var lines = _received.Select(m => new ChatLine(m.Id, m.SenderId == me, m.Text, m.HasOther, m.At, ChatLineState.Sent, m.Extra)).ToList();
                int placed = 0;
                foreach (var o in _outgoing)
                {
                    // Not listed, and it may stay so: where it was written, rather than under everything that comes after.
                    int at = o.State == ChatLineState.Unlisted ? Math.Min(_received.Count(m => m.At <= o.NotBefore) + placed++, lines.Count) : lines.Count;
                    lines.Insert(at, new ChatLine("out:" + o.Number, true, o.Text, false, o.At, o.State, Why: o.Why));
                }
                return lines;
            }
        }

        /// <summary>The newest message from the service (not one only sent from here): what the conversation ends on.</summary>
        public ChatMessage? Newest => _received.LastOrDefault();

        /// <summary>The service refused, or is asked again (<see cref="ChatStop.None"/>). What was typed stays.</summary>
        public void SetStopped(ChatStop stop)
        {
            if (stop == Stopped) return;
            Stopped = stop;
            FriendTyping = false;
            Focus = stop == ChatStop.None ? TypeIndex : 0;
            Changed?.Invoke();
        }

        public void SetTyping(bool typing)
        {
            if (typing == FriendTyping || (typing && Stopped != ChatStop.None)) return;
            FriendTyping = typing;
            Changed?.Invoke();
        }

        /// <summary>A message that came by itself, the friend's or the player's own.</summary>
        public void Take(ChatMessage message)
        {
            if (_received.Any(m => m.Id == message.Id)) return;
            _arrived[message.Id] = _reads;
            _received = _received.Append(message).OrderBy(m => m.At).ToList();
            if (message.SenderId != _whoAmI()) FriendTyping = false;
            Settle();
            Changed?.Invoke();
            if (Status == ChatStatus.Ready) NewestRead?.Invoke();
        }

        /// <summary>A message was taken back.</summary>
        public void Remove(string id)
        {
            _removed[id] = _reads;
            _onlyLive.Remove(id);
            if (_received.RemoveAll(m => m.Id == id) > 0) Changed?.Invoke();
        }

        /// <summary>Shows a page read earlier while <see cref="LoadAsync"/> asks again.</summary>
        public void Show(ChatPage page)
        {
            if (Status == ChatStatus.Ready) return;
            Merge(page.Messages, newest: true, _reads);
            _continuation = page.Continuation;
            Status = ChatStatus.Ready;
            Changed?.Invoke();
        }

        /// <summary>The first read: the newest page.</summary>
        public Task LoadAsync() => LastRead = RefreshAsync();

        /// <summary>
        /// Reads the newest page again (the conversation is open while the inbox is polled). Older pages already shown
        /// stay; within the newest page's time the service's answer wins, so a message deleted meanwhile goes. False when
        /// it couldn't be read, which says nothing about whether a message arrived.
        /// </summary>
        public async Task<bool> RefreshAsync()
        {
            int number = ++_reads;
            ChatPage? page;
            try { page = await _read(null); }
            catch { page = null; }
            if (page == null)
            {
                if (Status == ChatStatus.Loading) Status = ChatStatus.Failed;
                Changed?.Invoke();
                return false;
            }
            // A later read answered first: this one would take away what came in between.
            if (number < _readShown) return false;
            _readShown = number;
            bool first = Status != ChatStatus.Ready;
            // More than a page since the last read: what is shown and this page don't meet. Only this page then, with the
            // older ones to be read again, rather than a gap nobody sees.
            if (!first && page.Continuation != null && _received.Count > 0 && !page.Messages.Any(m => _received.Any(r => r.Id == m.Id)))
            {
                var stays = _received.Where(m => _arrived.TryGetValue(m.Id, out int read) && number <= read).ToList();
                BackToOpen(_received.Except(stays));
                _received = stays;
                first = true;
            }
            Merge(page.Messages, newest: true, number);
            if (first) _continuation = page.Continuation;
            Status = ChatStatus.Ready;
            // Not checked when they were sent, and this page doesn't have them either.
            foreach (var o in _outgoing.Where(o => (o.State is ChatLineState.Unconfirmed or ChatLineState.Unlisted) && number > o.ReadsBefore).ToList())
                if (!Rewritten(o) && o.State == ChatLineState.Unconfirmed) MarkNotListed(o);
            Changed?.Invoke();
            NewestRead?.Invoke();
            return true;
        }

        private async Task LoadOlderAsync()
        {
            _loadingOlder = true;
            string? asked = _continuation;
            ChatPage? page;
            try { page = await _read(asked); }
            catch { page = null; }
            _loadingOlder = false;
            if (page != null && _continuation == asked)
            {
                Merge(page.Messages, newest: false, _reads);
                // The same token again would ask for the same page forever.
                _continuation = page.Continuation != asked ? page.Continuation : null;
            }
            Changed?.Invoke();
        }

        /// <param name="number">The read the page is from (<see cref="_arrived"/>).</param>
        private void Merge(IReadOnlyList<ChatMessage> page, bool newest, int number)
        {
            page = page.Where(m => !(_removed.TryGetValue(m.Id, out int gone) && number <= gone)).ToList();
            var ids = new HashSet<string>(page.Select(m => m.Id), StringComparer.Ordinal);
            DateTimeOffset? from = newest && page.Count > 0 ? page.Min(m => m.At) : null;
            // The newest page covers its own time: what it no longer lists there was deleted, unless it came after the page was asked for.
            var kept = _received.Where(m => !ids.Contains(m.Id) && (!(from is DateTimeOffset start && m.At >= start) || (_arrived.TryGetValue(m.Id, out int read) && number <= read))).ToList();
            // An empty page covers all time, for what was sent from here and only came by itself.
            if (newest && page.Count == 0) kept.RemoveAll(m => _onlyLive.ContainsKey(m.Id) && number > _arrived.GetValueOrDefault(m.Id));
            var added = new HashSet<string>(StringComparer.Ordinal);
            kept.AddRange(page.Where(m => added.Add(m.Id)));
            BackToOpen(_received.Where(m => !ids.Contains(m.Id)).Except(kept));
            _received = kept.OrderBy(m => m.At).ToList();
            Settle();
            // Listed, or from before this page: nothing more to find out.
            foreach (string id in _onlyLive.Keys.Where(id => ids.Contains(id) || (newest && number > _arrived.GetValueOrDefault(id))).ToList()) _onlyLive.Remove(id);
        }

        /// <summary>Sent from here, came by themselves, and aren't in the conversation as it was read: not messages taken back.</summary>
        private void BackToOpen(IEnumerable<ChatMessage> gone)
        {
            foreach (var m in gone.ToList())
                if (_onlyLive.Remove(m.Id, out var o)) BackToOpen(o);
        }

        private void BackToOpen(Outgoing o)
        {
            o.State = o.Checking ? ChatLineState.Sending : ChatLineState.Unconfirmed;
            o.Why = ChatSend.Accepted;
            _outgoing.Add(o);
        }

        /// <summary>One line stands for one message: this one, and no other sent from here.</summary>
        private void TakesPlace(Outgoing o, ChatMessage listed)
        {
            _outgoing.Remove(o);
            if (o.State == ChatLineState.Sending && _replied?.Sent == o) _replied = (o, _now());
            // By its words another had taken it before its id was known.
            if (_onlyLive.Remove(listed.Id, out var was) && was != o) BackToOpen(was);
            if (_arrived.ContainsKey(listed.Id)) _onlyLive[listed.Id] = o;
            foreach (var other in _outgoing.Concat(_onlyLive.Values)) if (other != o) other.Before.Add(listed.Id);
        }

        /// <summary>What was sent from here and the service now lists isn't shown twice.</summary>
        private void Settle()
        {
            // Listed, so sent, even one marked otherwise before: the service's line takes its place, one for each. By the
            // service's id first, so that one with the same words never stands for another that isn't there.
            foreach (var o in _outgoing.ToList())
                if (o.Id != null && _received.FirstOrDefault(m => m.Id == o.Id) is { } same) Found(o, same);
            foreach (var o in _outgoing.ToList())
            {
                if (GivesWay(o)) continue;
                if (Listed(o) is { } listed) Found(o, listed);
            }
            // Those that gave way, once the others have theirs: the page may list both.
            foreach (var o in _outgoing.ToList())
                if (!GivesWay(o) && Listed(o) is { } listed) Found(o, listed);

            void Found(Outgoing o, ChatMessage listed)
            {
                TakesPlace(o, listed);
                // Its words had gone back in the box to try again: they arrived after all.
                if (o.State == ChatLineState.Failed && Draft == o.Text)
                {
                    Draft = "";
                    ClampFocus();
                }
            }
        }

        /// <summary>
        /// The service took it, and the same words were sent again without it being known whether they arrived: what the
        /// conversation has may be those, and calling them unsent would have the player send them twice.
        /// </summary>
        private bool GivesWay(Outgoing o) => o.Taken && _outgoing.Any(other => other != o && other.Text == o.Text && !other.Taken
            && (other.State is ChatLineState.Sending or ChatLineState.Unconfirmed || other.Why == ChatSend.Unanswered));

        /// <summary>The service's own copy of a message sent from here: the player's, the same words, and not one from before it.</summary>
        private ChatMessage? Listed(Outgoing o)
        {
            string? me = _whoAmI();
            if (me == null) return null;
            return _received.FirstOrDefault(m => m.SenderId == me && m.Text == o.Text && m.At >= o.NotBefore && !o.Before.Contains(m.Id));
        }

        /// <summary>
        /// Before a message counts as not sent: whether it is there in the service's own words (Steam writes links and some
        /// words its own way). Then that line takes its place, instead of the player being offered to send it twice.
        /// </summary>
        private bool Rewritten(Outgoing o)
        {
            string? me = _whoAmI();
            if (!_rewrites || me == null || GivesWay(o) || _received.FirstOrDefault(m => m.SenderId == me && m.At >= o.NotBefore && !o.Before.Contains(m.Id) && ChatText.CouldBe(m, o.Text)) is not { } listed) return false;
            TakesPlace(o, listed);
            return true;
        }

        private bool PressFocused()
        {
            var row = Row;
            if (Focus >= row.Count) return false;
            var item = row[Focus];
            switch (item.Kind)
            {
                case ChatRowKind.Reply: return !JustReplied(item.Text) && SendText(item.Text, fromDraft: false);
                case ChatRowKind.Send: return SendText(Draft, fromDraft: true);
                case ChatRowKind.Retry: _retry?.Invoke(); return true;
                default: _beginTyping(); return true;
            }
        }

        /// <summary>One that wasn't sent may be pressed again at once.</summary>
        private bool JustReplied(string text) => _replied is var (last, at) && last.State != ChatLineState.Failed
            && last.Text == ChatText.Clean(text, _maxLength) && (_now() - at).Duration() < ReplyRest;

        /// <summary>Sends now, on the player's press. Empty text, or another message still on its way: nothing happens.</summary>
        private bool SendText(string? raw, bool fromDraft)
        {
            string text = ChatText.Clean(raw, _maxLength);
            if (text.Length == 0 || Sending || Stopped != ChatStop.None) return false;
            // Sending a refused message again: the new attempt replaces it.
            int failed = _outgoing.FindIndex(o => o.State == ChatLineState.Failed && o.Text == text);
            if (failed >= 0) _outgoing.RemoveAt(failed);
            string? me = _whoAmI();
            var sending = new Outgoing
            {
                Number = ++_sent, Text = text, At = _now(), Typed = fromDraft,
                NotBefore = Status != ChatStatus.Ready ? _now() - ClockSlack : Newest?.At ?? DateTimeOffset.MinValue,
                Before = _received.Where(m => m.SenderId == me && (m.Text == text || (_rewrites && ChatText.CouldBe(m, text)))).Select(m => m.Id).ToHashSet(StringComparer.Ordinal),
            };
            _outgoing.Add(sending);
            if (fromDraft) Draft = "";
            else _replied = (sending, sending.At);
            ClampFocus();
            Changed?.Invoke();
            LastSend = SendAndCheckAsync(sending);
            return true;
        }

        private async Task SendAndCheckAsync(Outgoing o)
        {
            try { await SendAsync(o); }
            finally { o.Checking = false; }
        }

        private async Task SendAsync(Outgoing o)
        {
            ChatSend answer;
            try { answer = await _send(o.Text); }
            catch { answer = ChatSend.Failed; }
            if (!Open(o)) return; // a read has listed it meanwhile
            if (answer is not (ChatSend.Accepted or ChatSend.Unanswered))
            {
                if (!_outgoing.Contains(o)) return; // it came by itself, whatever the answer says
                o.Why = answer;
                MarkNotSent(o);
                // Sent with the Send button and the cursor hasn't moved since: one press tries again.
                if (o.Typed && Draft == o.Text && Focus == TypeIndex) Focus = Row.Count - 1;
                Changed?.Invoke();
                return;
            }
            if (o.Why != ChatSend.Accepted) o.Why = answer; // it may have come by itself already: taken, whatever the answer says
            if (answer == ChatSend.Accepted && (o.Id = _sentId?.Invoke()) != null)
            {
                Settle(); // it may have come by itself before this answer
                if (!_outgoing.Contains(o)) Changed?.Invoke();
            }
            o.ReadsBefore = _reads;
            // Still shown as sending until the conversation lists it (Merge takes it out then): only then has it really gone.
            bool read = false;
            foreach (var wait in ConfirmWaits)
            {
                await Wait(wait);
                var reading = RefreshAsync();
                LastRead = reading;
                read = await reading;
                if (!Open(o)) return;
            }
            if (!_outgoing.Contains(o)) return; // it came by itself, and no read has worked since: the next one says
            // A read may have said already that it isn't listed.
            if (o.State != ChatLineState.Unlisted)
            {
                if (read)
                {
                    if (!Rewritten(o)) MarkNotListed(o);
                }
                else o.State = ChatLineState.Unconfirmed; // nobody knows yet: the next read that works says
            }
            Changed?.Invoke();
            if (_follow && answer == ChatSend.Accepted) LastFollow = FollowAsync();
        }

        /// <summary>No read has listed it yet, whether or not it came by itself.</summary>
        private bool Open(Outgoing o) => _outgoing.Contains(o) || _onlyLive.ContainsValue(o);

        /// <summary>One at a time, for the newest message: each read looks for all of them.</summary>
        private async Task FollowAsync()
        {
            int mine = ++_follows;
            foreach (var wait in FollowWaits)
            {
                await Wait(wait);
                if (mine != _follows || !_outgoing.Any(other => other.State is ChatLineState.Unconfirmed or ChatLineState.Unlisted)) return;
                await RefreshAsync();
            }
        }

        /// <summary>
        /// A conversation read after the send doesn't have it. Taken by the service, that isn't called unsent, and its words
        /// don't go back in the box: it may still have arrived, and the player would send it twice.
        /// </summary>
        private void MarkNotListed(Outgoing o)
        {
            if (o.Why == ChatSend.Accepted) o.State = ChatLineState.Unlisted;
            else MarkNotSent(o);
            NotListed?.Invoke(o.State);
        }

        /// <summary>
        /// Marked as not sent, with typed words back in the box. Never sent again by itself, and the cursor stays where it
        /// is: it may be some seconds since the press, and the next one is meant for what the player sees there.
        /// </summary>
        private void MarkNotSent(Outgoing o)
        {
            o.State = ChatLineState.Failed;
            if (o.Typed && Draft.Length == 0) Draft = o.Text;
            NotSent?.Invoke();
        }

        private bool SetDraftText(string? text)
        {
            text ??= "";
            if (text.Length > _maxLength) text = text[..(char.IsHighSurrogate(text[_maxLength - 1]) ? _maxLength - 1 : _maxLength)];
            if (text == Draft) return false;
            Draft = text;
            ClampFocus();
            return true;
        }

        private bool SetFocus(int index)
        {
            if (index < 0 || index >= Row.Count || index == Focus) return false;
            Focus = index;
            return true;
        }

        private void ClampFocus() => Focus = Math.Clamp(Focus, 0, Row.Count - 1);
    }
}
