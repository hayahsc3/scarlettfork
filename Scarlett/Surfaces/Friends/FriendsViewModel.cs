using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    internal enum FriendService { Steam, Epic, Xbox }

    /// <summary>A friend on one service, with what they play now or played last.</summary>
    internal sealed record Person(FriendService Service, string Id, string Name, string? Avatar, bool Online,
        string? Game, string? LastGame, DateTimeOffset? LastSeen)
    {
        /// <summary>The service says whether they are online. Epic doesn't, so its friends aren't called offline.</summary>
        public bool StatusKnown { get; init; } = true;

        public string Key => Service.ToString().ToLowerInvariant() + ":" + Id;
        public string ServiceName => Service.ToString();
        public string? ShownGame => Game ?? LastGame;
        public string ProfileUrl => Service switch
        {
            FriendService.Steam => $"https://steamcommunity.com/profiles/{Id}/",
            FriendService.Epic => $"https://store.epicgames.com/u/{Id}",
            _ => $"https://www.xbox.com/play/user/{Uri.EscapeDataString(Name)}",
        };
    }

    /// <summary>The headings the page groups its friends under, in the page's order.</summary>
    internal enum FriendSection { NewMessages, Playing, Online, Offline, Unknown }

    /// <summary>The last message with a friend, for their row: which one, when, and whether it waits to be read here.</summary>
    internal sealed record ChatPeek(string MessageId, string? Text, DateTimeOffset At, bool Unread);

    /// <summary>
    /// The Friends page's model: Steam, Epic and Xbox friends in one list, those with new messages first, then playing,
    /// online and offline, with one selected. Offline friends with a known last game come first, so the page opens on a game even when
    /// nobody is online. A filter by service narrows the list. After every action and <see cref="Refresh"/> it announces
    /// each feed that changed (<see cref="SurfaceModel.FeedChanged"/>), as Home's and the Library's models do; with nothing
    /// listening nothing is noted.
    /// </summary>
    internal sealed class FriendsViewModel : SurfaceModel
    {
        // Data feeds
        public const string PeopleFeed = "friends.people", PlayingFeed = "friends.playing", OnlineFeed = "friends.online",
            OfflineFeed = "friends.offline", FiltersFeed = "friends.filters", FilterFeed = "friends.filter", SelectedFeed = "friends.selected",
            PlaceFeed = "friends.selected.place";

        // Actions
        public const string FilterPrevious = "friends.filter.previous", FilterNext = "friends.filter.next", FilterSet = "friends.filter.set",
            SelectPrevious = "friends.select.previous", SelectNext = "friends.select.next", SelectAt = "friends.select",
            Play = "friends.play", Profile = "friends.profile", Chat = "friends.chat";

        private static readonly IReadOnlyList<Person> None = Array.Empty<Person>();

        private readonly Func<IReadOnlyList<Person>> _people;
        private readonly Action<string> _openTitle, _openProfile;
        private readonly Func<Person, ChatPeek?> _peek;
        private readonly Func<Person, bool> _chat;
        private readonly Func<IReadOnlyList<FriendService>> _signedOut;

        /// <param name="people">Everyone, from every linked service (FriendsFeed).</param>
        /// <param name="openTitle">Opens a game by name: its page, or its store page when it isn't in the library.</param>
        /// <param name="openProfile">Opens a friend's profile page.</param>
        /// <param name="peek">The last message with a friend; none by default.</param>
        /// <param name="chat">Opens the conversation with a friend, or says there is none to open.</param>
        /// <param name="signedOut">The services the player isn't signed in to: a filter each, which offers to sign in. None by default.</param>
        public FriendsViewModel(Func<IReadOnlyList<Person>> people, Action<string> openTitle, Action<string> openProfile,
            Func<Person, ChatPeek?>? peek = null, Func<Person, bool>? chat = null, Func<IReadOnlyList<FriendService>>? signedOut = null)
        {
            _signedOut = signedOut ?? (() => Array.Empty<FriendService>());
            _peek = peek ?? (_ => null);
            _chat = chat ?? (_ => false);
            _people = people;
            _openTitle = openTitle;
            _openProfile = openProfile;

            AddFeed(PeopleFeed, () => List);
            AddFeed(PlayingFeed, () => Playing);
            AddFeed(OnlineFeed, () => Online);
            AddFeed(OfflineFeed, () => Offline);
            AddFeed(FiltersFeed, () => FilterOptions());
            AddFeed(FilterFeed, () => Filter);
            AddFeed(SelectedFeed, () => Selected);
            AddFeed(PlaceFeed, () => Index);

            AddAction(FilterPrevious, _ => StepFilter(-1));
            AddAction(FilterNext, _ => StepFilter(+1));
            AddAction(FilterSet, arg => SetFilter(arg as FriendService?));
            AddAction(SelectPrevious, _ => Index > 0 && Select(Index - 1));
            AddAction(SelectNext, _ => Index < List.Count - 1 && Select(Index + 1));
            AddAction(SelectAt, arg => arg is int i && Select(i));
            AddAction(Play, _ =>
            {
                if (Selected?.ShownGame is not string game) return false;
                _openTitle(game);
                return true;
            });
            AddAction(Profile, _ =>
            {
                if (Selected is not Person p) return false;
                _openProfile(p.ProfileUrl);
                return true;
            });
            AddAction(Chat, _ =>
            {
                if (Selected is not Person p || !_chat(p)) return false;
                _picked = true;
                return true;
            });
        }

        /// <summary>The service shown, or null for everyone.</summary>
        public FriendService? Filter { get; private set; }

        /// <summary>The service filtered to when the player isn't signed in to it: the page offers to sign in instead of a list.</summary>
        public FriendService? SignInTo => Filter is FriendService s && SignedOutOf(s) ? s : null;

        /// <summary>Not signed in to, and nobody from it listed.</summary>
        private bool SignedOutOf(FriendService service) => _signedOut().Contains(service) && !_people().Any(p => p.Service == service);

        public IReadOnlyList<Person> Playing { get; private set; } = None;
        public IReadOnlyList<Person> Online { get; private set; } = None;
        public IReadOnlyList<Person> Offline { get; private set; } = None;

        /// <summary>New messages, then playing, online and offline: the page's order, which <see cref="Index"/> counts in.</summary>
        public IReadOnlyList<Person> List { get; private set; } = None;

        /// <summary>
        /// The page's groups, each friend in one of them: a friend with new messages is in that group only, though
        /// <see cref="Playing"/>, <see cref="Online"/> and <see cref="Offline"/> still have everyone. Empty groups are left out.
        /// </summary>
        public IReadOnlyList<(FriendSection Section, IReadOnlyList<Person> People)> Sections { get; private set; } =
            Array.Empty<(FriendSection, IReadOnlyList<Person>)>();

        /// <summary>
        /// The friend whose conversation was opened from New messages: they stay in that group after it is read, so the list
        /// doesn't move under the cursor. Null once the page is left.
        /// </summary>
        public string? Held { get; set; }

        public ChatPeek? Peek(Person p) => _peek(p);

        public int Index { get; private set; }

        public Person? Selected => Index < List.Count ? List[Index] : null;

        /// <summary>The friend last shown, so a refresh keeps them selected wherever the list puts them.</summary>
        public string? SelectedKey { get; private set; }

        /// <summary>The player moved to the friend selected, or opened their messages; false while it is only the first one.</summary>
        private bool _picked;

        /// <summary>Regroups from the friends as they are now, keeping the same friend selected.</summary>
        public void Refresh()
        {
            var before = Note();
            Regroup();
            Tell(before);
        }

        private void Regroup()
        {
            // The service filtered to has no friends left: its chip is gone, so everyone shows again. Signed out of, it stays, as the way back in.
            // With nobody left at all there are no chips either, and the page says what to do about every service.
            if (Filter is FriendService only && !_people().Any(p => p.Service == only) && (SignInTo == null || _people().Count == 0)) Filter = null;
            // Steam friends' last games come after the friends themselves: until the player picks somebody, a first friend
            // without a game gives way to the one the games put on top, or the page would open partway down the list.
            var key = !_picked && Index == 0 && Selected?.ShownGame == null ? null : SelectedKey;
            (Playing, Online, Offline) = Arrange();
            Sections = Sectioned(Playing, Online, Offline);
            List = Sections.SelectMany(s => s.People).ToList();
            int kept = key == null ? -1 : List.ToList().FindIndex(p => p.Key == key);
            Index = kept >= 0 ? kept : Math.Clamp(Index, 0, Math.Max(0, List.Count - 1));
            Remember();
        }

        /// <summary>The friends of the service shown, in the page's three groups and their order.</summary>
        private (List<Person> Playing, List<Person> Online, List<Person> Offline) Arrange()
        {
            var people = Filter is FriendService s ? _people().Where(p => p.Service == s).ToList() : _people().ToList();
            var byName = StringComparer.CurrentCultureIgnoreCase;
            var playing = people.Where(p => p.Game != null).OrderBy(p => p.Name, byName).ToList();
            var online = people.Where(p => p.Online && p.Game == null).OrderBy(p => p.Name, byName).ToList();
            // Offline: friends with a known last game first (most recent first), then the rest by when they were last seen.
            // Those whose service doesn't say (Epic) come last: they may well be online.
            var offline = people.Where(p => !p.Online)
                .OrderBy(p => !p.StatusKnown)
                .ThenBy(p => p.LastGame == null)
                .ThenByDescending(p => p.LastSeen ?? DateTimeOffset.MinValue)
                .ThenBy(p => p.Name, byName).ToList();
            return (playing, online, offline);
        }

        private IReadOnlyList<(FriendSection Section, IReadOnlyList<Person> People)> Sectioned(IReadOnlyList<Person> playing, IReadOnlyList<Person> online, IReadOnlyList<Person> offline)
        {
            var fresh = playing.Concat(online).Concat(offline).Select(p => (Person: p, Peek: _peek(p)))
                .Where(f => f.Peek?.Unread == true || (Held == f.Person.Key && f.Peek != null))
                .OrderByDescending(f => f.Peek!.At).Select(f => f.Person).ToList();
            var keys = fresh.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            var sections = new List<(FriendSection, IReadOnlyList<Person>)>();
            void Add(FriendSection section, IEnumerable<Person> people)
            {
                var list = people.ToList();
                if (list.Count > 0) sections.Add((section, list));
            }
            Add(FriendSection.NewMessages, fresh);
            Add(FriendSection.Playing, playing.Where(p => !keys.Contains(p.Key)));
            Add(FriendSection.Online, online.Where(p => !keys.Contains(p.Key)));
            Add(FriendSection.Offline, offline.Where(p => p.StatusKnown && !keys.Contains(p.Key)));
            Add(FriendSection.Unknown, offline.Where(p => !p.StatusKnown && !keys.Contains(p.Key)));
            return sections;
        }

        /// <summary>"All" first, then each service that has friends, with how many, then those not signed in to, with none.</summary>
        public IReadOnlyList<(FriendService? Filter, int Count)> FilterOptions()
        {
            var people = _people();
            var options = new List<(FriendService?, int)> { (null, people.Count) };
            foreach (var s in Enum.GetValues<FriendService>())
            {
                int n = people.Count(p => p.Service == s);
                if (n > 0) options.Add((s, n));
            }
            // With nobody at all the page itself offers to sign in.
            if (people.Count > 0)
                foreach (var s in _signedOut())
                    if (SignedOutOf(s)) options.Add((s, 0));
            return options;
        }

        /// <summary>
        /// What the page is built from: each friend in the page's order with what is drawn of them, but not their times.
        /// The page is rebuilt when this changes. Times only change the words of a line ("5 minutes ago", "yesterday"),
        /// which the page sets in place: with the words of the times in it, a visit a minute or more after the last
        /// rebuilt the whole page (50–140 ms, and as long again to draw, at low power). A time that moves a friend
        /// still changes it, through the order. Without <paramref name="messages"/> it leaves out which new message each
        /// friend's row shows, to tell whether anything else changed.
        /// </summary>
        public string ContentKey(bool messages = true)
        {
            var (playing, online, offline) = Arrange();
            // A new message changes the friend's row and moves it, so the message is part of the key while it is unread.
            string Shown(Person p) => $"{p.Key}|{p.Name}|{p.Avatar}|{p.Online}|{p.StatusKnown}|{p.Game}|{p.LastGame}|{(messages && _peek(p) is { Unread: true } peek ? peek.MessageId : "")}";
            var sections = Sectioned(playing, online, offline);
            return $"{Filter}|{_people().Count}|{string.Join(",", sections.Select(s => $"{s.Section} {s.People.Count}"))}\n{string.Join("\n", sections.SelectMany(s => s.People).Select(Shown))}";
        }

        private bool SetFilter(FriendService? filter)
        {
            if (Filter == filter) return false;
            var before = Note();
            Filter = filter;
            Index = 0;
            SelectedKey = null;
            _picked = false;
            Regroup();
            Tell(before);
            return true;
        }

        private bool StepFilter(int delta)
        {
            var options = FilterOptions();
            if (options.Count < 2) return false;
            int i = Math.Max(0, options.ToList().FindIndex(o => o.Filter == Filter));
            return SetFilter(options[(i + delta + options.Count) % options.Count].Filter);
        }

        private bool Select(int index)
        {
            if (index < 0 || index >= List.Count) return false;
            var before = Note();
            Index = index;
            _picked = true;
            Remember();
            Tell(before);
            return true;
        }

        // ── Change notice ───────────────────────────────────────────────

        /// <summary>The feeds' values before a change, to compare with after it; null when nothing listens, so nothing is noted.</summary>
        private sealed record Values(IReadOnlyList<Person> People, IReadOnlyList<Person> Playing, IReadOnlyList<Person> Online,
            IReadOnlyList<Person> Offline, IReadOnlyList<(FriendService? Filter, int Count)> Filters, FriendService? Filter, Person? Selected, int Index);

        private Values? Note() => HasFeedListeners ? new Values(List, Playing, Online, Offline, FilterOptions(), Filter, Selected, Index) : null;

        /// <summary>
        /// Announces each feed whose value differs from <paramref name="before"/>, once, now that the model is consistent.
        /// The lists are made again on every regroup, so they are compared by the friends in them (a friend is a record,
        /// so one whose name, status or game changed counts as changed). The filters read the friends as they are, so they
        /// are announced when an action finds them changed.
        /// </summary>
        private void Tell(Values? before)
        {
            if (before == null) return;
            if (!before.People.SequenceEqual(List)) Announce(PeopleFeed);
            if (!before.Playing.SequenceEqual(Playing)) Announce(PlayingFeed);
            if (!before.Online.SequenceEqual(Online)) Announce(OnlineFeed);
            if (!before.Offline.SequenceEqual(Offline)) Announce(OfflineFeed);
            if (!before.Filters.SequenceEqual(FilterOptions())) Announce(FiltersFeed);
            if (before.Filter != Filter) Announce(FilterFeed);
            if (before.Selected != Selected) Announce(SelectedFeed);
            if (before.Index != Index) Announce(PlaceFeed);
        }

        private void Remember() => SelectedKey = List.Count == 0 ? null : List[Math.Clamp(Index, 0, List.Count - 1)].Key;
    }
}
