using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Messages from friends, on every service that can be read here (<see cref="IChatService"/>). Each inbox is read every
    /// 30 s while Scarlett is in front, and not at all otherwise: behind a game, on the desktop, asleep or with the screen
    /// off nothing is asked (the page tells it with <see cref="SetInFront"/>, and the timer stops). Says when a friend sent
    /// something new and what is unread, for the Friends page and the tab's badge. Messages are kept in memory only; the
    /// one file here holds when each conversation was last opened (friend to time, no text). Shared by the pages the
    /// session builds; lives on the UI thread.
    /// <para>
    /// While the Friends page shows, a service that offers it is connected to instead, and messages arrive by themselves
    /// (<see cref="ChatLiveRule"/>). A service that refuses is left alone (<see cref="StopOf"/>) until the player presses
    /// Try again: no reads, no connection, nothing sent.
    /// </para>
    /// </summary>
    internal sealed class ChatFeed
    {
        private static readonly string OpenedFile = Path.Combine(ApplicationData.Current.LocalFolder.Path, "chat-opened.json");

        /// <summary>Conversations whose newest page is kept to show at once when their friend is picked again.</summary>
        private const int MaxPages = 20;

        /// <summary>One service's inbox and how reading it goes.</summary>
        private sealed class Line
        {
            public required IChatService Service;
            public required ChatInbox Inbox;
            public string? Account;
            public DateTimeOffset LastRead = DateTimeOffset.MinValue;
            public int Failures;
            public bool Reading;
            public ChatStop Stop;

            /// <summary>The live connection, wanted or standing; null without one.</summary>
            public CancellationTokenSource? Live;
            /// <summary>It stands: messages arrive by themselves.</summary>
            public bool LiveUp;
            public DateTimeOffset LiveSince;
            public string? LiveAccount;
            public int LiveFailures;
            /// <summary>When the last connection ended, for how long to leave it.</summary>
            public DateTimeOffset LiveEnded = DateTimeOffset.MinValue;
            public DateTimeOffset LiveBegan = DateTimeOffset.MinValue;
            /// <summary>When each connection of the last hour was started.</summary>
            public readonly Queue<DateTimeOffset> LiveHour = new();
            /// <summary>Until when no live connection is asked for, as the service doesn't give this sign-in one: messages are asked for instead.</summary>
            public DateTimeOffset NoLiveUntil = DateTimeOffset.MinValue;
            public bool NoLive => DateTimeOffset.UtcNow < NoLiveUntil;
            /// <summary>The account last seen signed in: what is known here, a refusal included, is about that one.</summary>
            public string? Seen;
            /// <summary>Something changed that only the inbox tells.</summary>
            public bool Again;
            /// <summary>For what waits for the connection: true once it stands, false when it won't.</summary>
            public TaskCompletionSource<bool> Up = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>A read waits this long for the live connection it needs.</summary>
        private static readonly TimeSpan LivePatience = TimeSpan.FromSeconds(25);

        private readonly List<Line> _lines;
        private readonly DispatcherQueueTimer _timer;
        private readonly Dictionary<string, (ChatPage Page, DateTimeOffset? Newest)> _pages = new(StringComparer.Ordinal);
        /// <summary>By friend: which read the page kept is from (they can overlap, and a slow one mustn't replace a later one's).</summary>
        private readonly Dictionary<string, int> _pageRead = new(StringComparer.Ordinal);
        private int _reads;
        /// <summary>By friend: when the newest message the inbox knew of, as the page kept was asked for, was sent.</summary>
        private readonly Dictionary<string, DateTimeOffset?> _covered = new(StringComparer.Ordinal);
        private readonly object _saving = new();
        private volatile int _saves;
        private string? _open;
        private bool _inFront, _showing, _behind;
        /// <summary>Since when the Friends page is on screen.</summary>
        private DateTimeOffset _shown = DateTimeOffset.MinValue;
        /// <summary>For a connection that has to wait a moment (<see cref="ChatLiveRule.Wait"/>), sooner than the timer's next look.</summary>
        private readonly DispatcherQueueTimer _soon;
        private readonly DispatcherQueue _dispatcher;

        public ChatFeed(DispatcherQueue dispatcher, IEnumerable<IChatService> services)
        {
            var opened = LoadOpened() ?? new Dictionary<string, long>(StringComparer.Ordinal);
            _lines = services.Select(s => new Line { Service = s, Inbox = new ChatInbox(opened) }).ToList();
            _dispatcher = dispatcher;
            _timer = dispatcher.CreateTimer();
            _timer.Interval = MessagePopupRule.InFrontEvery;
            _timer.IsRepeating = true;
            _timer.Tick += (_, _) => Look(nudged: false);
            _soon = dispatcher.CreateTimer();
            _soon.IsRepeating = false;
            _soon.Tick += (_, _) => Look(nudged: false);
        }

        /// <summary>What is unread, or a friend's last message, may have changed.</summary>
        public event Action? Changed;

        /// <summary>A friend sent something new since the last read (never for what was there at the start).</summary>
        public event Action<ChatConversation>? NewMessage;

        /// <summary>The inbox of this service was read: the conversation open on it reads itself again.</summary>
        public event Action<FriendService>? Read;

        /// <summary>Something arrived over a live connection for the friend with this key: a message, one taken back, or typing.</summary>
        public event Action<string, ChatEvent>? Arrived;

        /// <summary>
        /// The conversation open on the Friends page (a friend's key), or null. It doesn't count as unread while it is open;
        /// what arrived and couldn't be shown there does again once it is closed.
        /// </summary>
        public string? OpenKey
        {
            get => _open;
            set
            {
                if (_open == value) return;
                _open = value;
                SetPace();
                Changed?.Invoke();
            }
        }

        /// <summary>Whether this is the key of a friend on the page's list. Messages from anyone else have no place in Scarlett, so they aren't counted or announced.</summary>
        public Func<string, bool> IsFriend { get; set; } = _ => true;

        /// <summary>How many friends' conversations are unread, for the tab's badge.</summary>
        public int UnreadCount
        {
            get
            {
                int count = 0;
                foreach (var line in _lines)
                    foreach (var key in line.Inbox.UnreadKeys)
                        if ((key != _open || _behind) && IsFriend(key)) count++;
                return count;
            }
        }

        public IChatService? For(FriendService service) => LineOf(service)?.Service;

        /// <summary>The last message with a friend, for their row; null when none is known.</summary>
        public ChatPeek? Peek(Person p) => LineOf(p.Service)?.Inbox is { } inbox && inbox.With(p.Key)?.Last is { } last
            ? new ChatPeek(last.Id, last.Text, last.At, (p.Key != _open || _behind) && inbox.IsUnread(p.Key)) : null;

        /// <summary>
        /// Scarlett came to the front or left it. In front the inboxes are read soon, then every 30 s; otherwise the timer
        /// stops, so nothing runs behind a game.
        /// </summary>
        public void SetInFront(bool inFront)
        {
            if (inFront == _inFront) return;
            _inFront = inFront;
            if (inFront)
            {
                _timer.Start();
                Look(nudged: true);
            }
            else
            {
                _timer.Stop();
                _soon.Stop();
                foreach (var line in _lines) Disconnect(line);
            }
        }

        /// <summary>Something is open over the page (Settings, a game's page): what arrives now isn't seen.</summary>
        public bool Covered => _behind;

        public void SetCovered(bool covered)
        {
            if (covered == _behind) return;
            bool shows = Shows;
            _behind = covered;
            ShowsChanged(shows);
            if (_open != null) Changed?.Invoke();
        }

        /// <summary>The device goes to sleep or its screen off, or it is back: live connections end at once, and come back at once.</summary>
        public void RestChanged()
        {
            if (Asleep) foreach (var line in _lines) Disconnect(line);
            else if (_inFront) Look(nudged: true);
        }

        private static bool Asleep => Services.Sleep.SleepCoordinator.Active || OverlayService.ScreenOff;

        private bool Shows => _showing && !_behind;

        /// <summary>The Friends page shows, or was left: live connections stand only while it does.</summary>
        public void SetShowing(bool showing)
        {
            if (showing == _showing) return;
            bool shows = Shows;
            _showing = showing;
            ShowsChanged(shows);
        }

        private void ShowsChanged(bool before)
        {
            if (Shows == before) return;
            SetPace();
            if (!Shows)
            {
                _soon.Stop();
                foreach (var line in _lines) Disconnect(line);
                return;
            }
            _shown = DateTimeOffset.UtcNow;
            // Failures of an earlier visit don't hold this one up, unless it was only just now.
            foreach (var line in _lines) if (_shown - line.LiveEnded >= ChatLiveRule.Forgiven) line.LiveFailures = 0;
            if (_inFront) Look(nudged: true);
        }

        /// <summary>Why nothing is asked of a service at the moment; None while all is well.</summary>
        public ChatStop StopOf(FriendService service) => LineOf(service)?.Stop ?? ChatStop.None;

        /// <summary>The player wants a service asked again that refused.</summary>
        public void TryAgain(FriendService service)
        {
            if (LineOf(service) is not { Stop: not ChatStop.None } line) return;
            DebugLogger.Log($"[Chat] {service}: the player asks again");
            line.Stop = ChatStop.None;
            line.Failures = line.LiveFailures = 0;
            line.NoLiveUntil = DateTimeOffset.MinValue;
            line.LastRead = DateTimeOffset.MinValue;
            Changed?.Invoke();
            Look(nudged: true);
        }

        /// <summary>A service's chat was turned on or off in Settings, or how it connects changed: what stands ends, and starts again if it is still wanted.</summary>
        /// <param name="keepOpened">Not the player turning it off, but the update channel: what they had read stays read when it is back.</param>
        public void SettingChanged(FriendService service, bool keepOpened = false)
        {
            if (LineOf(service) is not { } line) return;
            Disconnect(line);
            if (!line.Service.Can.Read)
            {
                Forget(line, null);
                if (!keepOpened && line.Inbox.ForgetOpened(service)) SaveOpened();
            }
            else if (_inFront) Look(nudged: true);
        }

        /// <summary>The Friends page opened: the inboxes are read soon rather than in up to 30 s.</summary>
        public void Nudge() => Look(nudged: true);

        /// <summary>Whether there is a sign-in is known now (<see cref="IChatService.SignInUnreadable"/>).</summary>
        public void SignInAnswered()
        {
            if (_inFront) Look(nudged: true);
        }

        /// <summary>The conversation as it was last read, to show at once; null when it hasn't been.</summary>
        public ChatPage? Known(string key) => _pages.TryGetValue(key, out var known) ? known.Page : null;

        /// <summary>The inbox lists a newer message than <see cref="Known"/> ends on, or the conversation was never read.</summary>
        public bool IsStale(Person p) => !_pages.TryGetValue(p.Key, out var known)
            || (Peek(p) is { } peek && peek.At > (known.Newest ?? DateTimeOffset.MinValue) && peek.At > (_covered.GetValueOrDefault(p.Key) ?? DateTimeOffset.MinValue));

        /// <summary>
        /// A page of the conversation with a friend; null when it couldn't be read. Never asked for behind a game or asleep:
        /// a message sent just before one started is checked once Scarlett is back.
        /// </summary>
        /// <param name="account">The player's account the conversation is with, where it is known: another one's isn't read into it.</param>
        public async Task<ChatPage?> ReadAsync(Person p, string? continuation, string? account = null)
        {
            if (!_inFront || Asleep || LineOf(p.Service) is not { Service: { Can.Read: true } service, Stop: ChatStop.None } line) return null;
            if (service.NeedsLive && !await StandsAsync(line)) return null;
            var listed = Peek(p)?.At;
            string? me = service.Me;
            if (account != null && me != account) return null;
            int number = ++_reads;
            try
            {
                var page = await service.ConversationAsync(p.Id, continuation);
                if (!service.Can.Read || (me != null && service.Me != me)) return null; // turned off, or signed in as somebody else, meanwhile
                if (page != null && continuation == null && number > _pageRead.GetValueOrDefault(p.Key))
                {
                    if (_pages.Count >= MaxPages && !_pages.ContainsKey(p.Key)) _pages.Remove(_pages.Keys.First());
                    _pages[p.Key] = (page, page.Messages.Count > 0 ? page.Messages[^1].At : null);
                    _covered[p.Key] = listed;
                    _pageRead[p.Key] = number;
                }
                return page;
            }
            catch (ChatRefusedException ex)
            {
                if (Wanted(service, me)) Stop(line, ex);
                return null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Chat] {p.ServiceName} conversation read failed: {Describe(ex)}");
                return null;
            }
        }

        /// <summary>Sends a text message once, on the player's press only. Taken or not known, the conversation says whether it is there.</summary>
        /// <param name="account">The account it was written as: signed in as another by now, it doesn't go.</param>
        public async Task<ChatSend> SendAsync(Person p, string text, string? account = null)
        {
            if (LineOf(p.Service) is not { Service: var service } line || !Goes()) return ChatSend.Failed;
            // Pressed while it still connects: the message waits for that, as sending, instead of failing at once.
            if (service.NeedsLive && (!await StandsAsync(line) || !Goes())) return ChatSend.Failed;
            string? me = service.Me;
            try { return await service.SendAsync(p.Id, text); }
            catch (ChatRefusedException ex)
            {
                // Said instead of taking it: it didn't go.
                if (Wanted(service, me)) Stop(line, ex);
                return ChatSend.Failed;
            }

            bool Goes() => line.Stop == ChatStop.None && service.Can.Send && (account == null || service.Me == account);
        }

        /// <summary>The id the service gave the last message sent to this friend from here.</summary>
        public string? LastSentId(Person p) => LineOf(p.Service)?.Service.LastSentId(p.Id);

        /// <summary>The conversation open here was read and ends on <paramref name="last"/>: up to there it's seen.</summary>
        public void Saw(Person p, ChatMessage? last)
        {
            if (LineOf(p.Service) is not { } line) return;
            if (!line.Inbox.Saw(p.Key, last, _covered.GetValueOrDefault(p.Key))) return;
            SaveOpened();
            Changed?.Invoke();
        }

        private Line? LineOf(FriendService service)
        {
            foreach (var line in _lines) if (line.Service.Service == service) return line;
            return null;
        }

        private void Look(bool nudged)
        {
            if (SettingsStore.Data.HideFriends) return; // nowhere to read them
            bool asleep = Asleep;
            var now = DateTimeOffset.UtcNow;
            foreach (var line in _lines)
            {
                if (line.Service.SignInUnreadable) continue; // what is known of the inbox stays; SignInAnswered looks again
                // Turned off in Settings is as signed out: nothing is asked, and nothing kept.
                if (!line.Service.Can.Read || !line.Service.SignedIn)
                {
                    Disconnect(line);
                    if (line.Inbox.Baselined || line.Account != null || line.Seen != null || line.Stop != ChatStop.None || line.NoLive) Forget(line, null);
                    continue;
                }
                if (line.Service.Me is { } me)
                {
                    if (line.Seen != null && line.Seen != me)
                    {
                        Disconnect(line);
                        Forget(line, me);
                    }
                    line.Seen = me;
                }
                KeepLive(line, asleep, now);
                if (line.Reading || line.Stop != ChatStop.None || (line.Service.NeedsLive && !line.LiveUp)) continue;
                if (MessagePopupRule.Due(_inFront, asleep, now - line.LastRead, line.Failures, nudged || line.Again, EveryOf(line))) _ = ReadInboxAsync(line);
            }
        }

        private TimeSpan EveryOf(Line line) => ChatLiveRule.InboxEvery(line.LiveUp, _open != null && LineOfKey(_open) == line);

        /// <summary>The timer looks as often as the quickest service needs.</summary>
        private void SetPace()
        {
            var every = _lines.Any(l => l.Service.Can.Read && !l.LiveUp && (EveryOf(l) < MessagePopupRule.InFrontEvery || (Shows && l.Service.HasLive && !l.NoLive)))
                ? ChatLiveRule.OpenEvery : MessagePopupRule.InFrontEvery;
            if (_timer.Interval != every) _timer.Interval = every;
        }

        // ── The live connection ─────────────────────────────────────────

        /// <summary>Connects where that is wanted and isn't so yet, and lets go where it no longer is.</summary>
        private void KeepLive(Line line, bool asleep, DateTimeOffset now)
        {
            if (!line.Service.HasLive) return;
            bool wanted = ChatLiveRule.Wanted(_inFront, Shows, asleep, line.Service.SignedIn, line.Stop, line.NoLive);
            if (!wanted || (line.Live != null && line.LiveAccount != line.Service.Me)) Disconnect(line);
            if (!wanted || line.Live != null || line.LiveFailures >= ChatLiveRule.MostFailures) return;
            var wait = ChatLiveRule.Wait(now, _shown, line.LiveBegan, line.LiveEnded, line.LiveFailures);
            if (ChatLiveRule.HourlyWait(now, line.LiveHour) is var full && full > TimeSpan.Zero)
            {
                // Nothing can be read or sent without it: said, rather than every message waiting and failing.
                if (line.Service.NeedsLive)
                {
                    Stop(line, new ChatRefusedException(ChatStop.Often, $"connected {ChatLiveRule.MostAnHour} times within an hour"));
                    return;
                }
                if (full > wait) wait = full;
            }
            if (wait > TimeSpan.Zero)
            {
                // The timer looks again by itself every so often; this is for when that is too late.
                if (wait < ChatLiveRule.OpenEvery && !_soon.IsRunning)
                {
                    _soon.Interval = wait + TimeSpan.FromMilliseconds(50);
                    _soon.Start();
                }
                return;
            }
            _ = LiveAsync(line);
        }

        private void Disconnect(Line line)
        {
            if (line.Live is not { } live) return;
            line.Live = null;
            live.Cancel(); // the connection closes itself; what it still says isn't listened to (LiveAsync)
            Ended(line);
        }

        private void Ended(Line line)
        {
            line.LiveUp = false;
            line.LiveEnded = DateTimeOffset.UtcNow;
            line.Up.TrySetResult(false);
            line.Up = new(TaskCreationOptions.RunContinuationsAsynchronously);
            SetPace();
        }

        private async Task LiveAsync(Line line)
        {
            string service = line.Service.Service.ToString();
            using var live = new CancellationTokenSource();
            line.Live = live;
            line.LiveAccount = line.Service.Me;
            line.LiveBegan = DateTimeOffset.UtcNow;
            line.LiveHour.Enqueue(line.LiveBegan);
            if (line.LiveHour.Count == ChatLiveRule.MostAnHour) DebugLogger.Log($"[Chat] {service}: connected {ChatLiveRule.MostAnHour} times within an hour, not again until that is over");
            line.LiveUp = false;
            string ended = "closed";
            ChatRefusedException? refused = null;
            try
            {
                await line.Service.LiveAsync(e => _dispatcher.TryEnqueue(() => { if (line.Live == live) Heard(line, e); }), live.Token);
            }
            catch (ChatRefusedException ex) { refused = ex; }
            catch (Exception ex) { ended = Describe(ex); }
            // The page was left, or a game started: over as it should be.
            if (line.Live != live) return;
            line.Live = null;
            bool held = line.LiveUp && DateTimeOffset.UtcNow - line.LiveSince >= ChatLiveRule.Held;
            line.LiveFailures = held ? 0 : line.LiveFailures + 1;
            Ended(line);
            if (refused is { LiveOnly: true })
            {
                line.NoLiveUntil = refused.Why == ChatStop.TooMuch ? DateTimeOffset.UtcNow + ChatLiveRule.TooMuchRest : DateTimeOffset.MaxValue;
                DebugLogger.Log($"[Chat] {service}: {refused.Message}; messages are asked for instead");
                SetPace();
            }
            else if (refused != null) Stop(line, refused);
            else
            {
                DebugLogger.Log($"[Chat] {service} live connection ended after {(held ? "a while" : "a moment")}: {ended}");
                if (held || line.LiveFailures < ChatLiveRule.MostFailures) Look(nudged: false);
                // Without it messages are still asked for; where they can't be, the player is told.
                else if (line.LiveFailures >= ChatLiveRule.MostFailures && line.Service.NeedsLive)
                    Stop(line, new ChatRefusedException(ChatStop.NoAnswer, "not connected after several tries"));
            }
        }

        /// <summary>The live connection said something.</summary>
        private void Heard(Line line, ChatEvent e)
        {
            var service = line.Service.Service;
            if (e.Kind == ChatEventKind.Connected)
            {
                line.LiveUp = true;
                line.LiveSince = DateTimeOffset.UtcNow;
                line.Up.TrySetResult(true);
                DebugLogger.Log($"[Chat] {service}: messages arrive live");
                SetPace();
                // What came while there was no connection.
                foreach (var key in KeysOf(line)) _pages[key] = (_pages[key].Page, null);
                line.Again = true;
                if (!line.Reading) _ = ReadInboxAsync(line);
                return;
            }
            string? friend = e.FriendId ?? line.Inbox.FriendOf(e.ConversationId);
            if (e.Kind == ChatEventKind.InboxChanged || friend == null)
            {
                line.Again = true;
                Look(nudged: false);
                return;
            }
            string named = service.ToString().ToLowerInvariant() + ":" + friend;
            if (e is { Kind: ChatEventKind.Message, Message: { } message })
            {
                if (_pages.TryGetValue(named, out var known) && known.Page.Messages.All(m => m.Id != message.Id))
                    _pages[named] = (known.Page with { Messages = known.Page.Messages.Append(message).OrderBy(m => m.At).ToList() },
                        known.Newest is { } newest && newest < message.At ? message.At : known.Newest);
                // An answer on its way may be from before it, and before the first one there is nothing to put it on.
                line.Again |= line.Reading || !line.Inbox.Baselined;
                bool news = line.Inbox.Arrived(service, friend, e.ConversationId, message);
                Arrived?.Invoke(named, e);
                if (news && _inFront && IsFriend(named) && line.Inbox.With(named) is { } conversation) NewMessage?.Invoke(conversation);
                Changed?.Invoke();
                return;
            }
            if (e.Kind == ChatEventKind.Deleted)
            {
                if (_pages.TryGetValue(named, out var known)) _pages[named] = (known.Page with { Messages = known.Page.Messages.Where(m => m.Id != e.MessageId).ToList() }, known.Newest);
                line.Again |= line.Inbox.With(named)?.Last?.Id == e.MessageId;
            }
            Arrived?.Invoke(named, e);
        }

        /// <summary>For a service that does everything over its connection: whether that stands, or comes to in time.</summary>
        private async Task<bool> StandsAsync(Line line)
        {
            if (line.LiveUp) return true;
            // Never a reason to connect by itself: with the screen off, or the page left, a read that is still due finds none.
            if (Asleep || !_inFront || !Shows) return false;
            KeepLive(line, asleep: false, DateTimeOffset.UtcNow);
            if (line.Stop != ChatStop.None) return false;
            var up = line.Up.Task;
            return await Task.WhenAny(up, Task.Delay(LivePatience)) == up && await up;
        }

        /// <summary>The service refused: nothing more is asked of it.</summary>
        private void Stop(Line line, ChatRefusedException why)
        {
            if (line.Stop != ChatStop.None) return;
            line.Stop = why.Why;
            DebugLogger.Log($"[Chat] {line.Service.Service} stopped ({why.Why}): {why.Message}");
            Disconnect(line);
            Changed?.Invoke();
        }

        private Line? LineOfKey(string key) => _lines.FirstOrDefault(l => key.StartsWith(l.Service.Service.ToString().ToLowerInvariant() + ":", StringComparison.Ordinal));

        private List<string> KeysOf(Line line) => _pages.Keys.Where(k => LineOfKey(k) == line).ToList();

        /// <summary>Signed out, or another account: what was known of the inbox is the other account's.</summary>
        private void Forget(Line line, string? account)
        {
            line.Inbox.Reset();
            line.Account = account;
            line.Stop = ChatStop.None; // the refusal was of the sign-in before
            line.NoLiveUntil = DateTimeOffset.MinValue;
            line.Seen = account;
            line.LiveFailures = 0;
            line.Again = true;
            foreach (var key in KeysOf(line))
            {
                _pages.Remove(key);
                _covered.Remove(key);
            }
            Changed?.Invoke();
        }

        private async Task ReadInboxAsync(Line line)
        {
            line.Reading = true;
            line.Again = false;
            line.LastRead = DateTimeOffset.UtcNow;
            string service = line.Service.Service.ToString();
            string? asked = line.Service.Me;
            line.Inbox.ReadBegan();
            try
            {
                var conversations = await line.Service.InboxAsync();
                // Turned off or another account by now, or refused meanwhile: not this one's answer, or not wanted any more.
                if (!line.Service.Can.Read || !line.Service.SignedIn || (asked != null && line.Service.Me != asked) || line.Stop != ChatStop.None) return;
                if (conversations == null)
                {
                    // Signed in, yet nothing to ask with (the sign-in couldn't be renewed, or no connection): as a failure,
                    // later each time, or it would be renewed over and over.
                    line.Failures++;
                    return;
                }
                if (line.Account != null && line.Service.Me != line.Account) Forget(line, line.Service.Me);
                line.Account = line.Service.Me;
                bool baseline = !line.Inbox.Baselined;
                var fresh = line.Inbox.Update(conversations, line.Account);
                if (baseline) DebugLogger.Log($"[Chat] {service} inbox read: {conversations.Count} conversations, {line.Inbox.UnreadCount} unread");
                else if (fresh.Count > 0) DebugLogger.Log($"[Chat] {service}: {fresh.Count} new message{(fresh.Count == 1 ? "" : "s")}");
                if (line.Failures > 0) DebugLogger.Log($"[Chat] {service} inbox readable again");
                line.Failures = 0;
                if (_inFront)
                    foreach (var c in fresh) if (IsFriend(c.Key)) NewMessage?.Invoke(c);
                Changed?.Invoke();
                if (_inFront) Read?.Invoke(line.Service.Service);
            }
            catch (ChatRefusedException ex) { if (Wanted(line.Service, asked)) Stop(line, ex); }
            catch (Exception ex)
            {
                line.Failures++;
                if (line.Failures <= 3) DebugLogger.Log($"[Chat] {service} inbox read failed: {Describe(ex)}");
            }
            finally { line.Reading = false; }
        }

        /// <summary>Whether a refusal still says something: chat is on, and not for another account than <paramref name="asked"/>.</summary>
        private static bool Wanted(IChatService service, string? asked) => service.Can.Read && (asked == null || service.Me is not string me || me == asked);

        /// <summary>What went wrong, for the log. Only the services' own exceptions say more than their type: those are written here without text or names.</summary>
        private static string Describe(Exception ex) => ex is System.Net.Http.HttpRequestException or InvalidDataException or IOException ? $"{ex.GetType().Name} {ex.Message}" : ex.GetType().Name;

        private static Dictionary<string, long>? LoadOpened()
        {
            try
            {
                if (File.Exists(OpenedFile))
                    return JsonSerializer.Deserialize(File.ReadAllText(OpenedFile), ScarlettJsonContext.Default.DictionaryStringInt64);
            }
            catch (Exception ex) { DebugLogger.Log($"[Chat] last-opened times unreadable: {ex.GetType().Name}"); }
            return null;
        }

        /// <summary>Written off the UI thread, the newest times last whichever write gets there first.</summary>
        private void SaveOpened()
        {
            // Every inbox keeps its times in the same dictionary.
            if (_lines.Count == 0) return;
            var times = new Dictionary<string, long>(_lines[0].Inbox.Opened);
            int number = _saves + 1; // only ever counted on the UI thread
            _saves = number;
            _ = Task.Run(() =>
            {
                lock (_saving)
                {
                    if (number != _saves) return; // a newer one is on its way
                    try { File.WriteAllText(OpenedFile, JsonSerializer.Serialize(times, ScarlettJsonContext.Default.DictionaryStringInt64)); }
                    catch (Exception ex) { DebugLogger.Log($"[Chat] last-opened times not saved: {ex.GetType().Name}"); }
                }
            });
        }
    }
}
