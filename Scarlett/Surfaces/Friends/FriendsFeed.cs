using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Friends from every linked service, refreshed at most every 2 minutes, with what each played last. Shared: the
    /// Friends page shows it, and Home's hero line says who is playing the focused game. Lives on the UI thread.
    /// </summary>
    internal sealed class FriendsFeed
    {
        private static readonly TimeSpan ActivityWindow = TimeSpan.FromHours(24);
        private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(30);
        private static readonly string PlayedFile = Path.Combine(ApplicationData.Current.LocalFolder.Path, "friends-played.json");
        private static readonly string SeenFile = Path.Combine(ApplicationData.Current.LocalFolder.Path, "friends-seen.json");

        private readonly Func<Task> _loadSteamSession;
        private List<Person> _people = new();
        private List<FriendPlay>? _played;
        private Dictionary<string, long>? _seen;
        private readonly FriendsLastKnown _lastKnown = new();
        private bool _steamLinked, _epicLinked, _xboxLinked;
        private readonly FriendsRefreshPace _pace = new();
        private bool _readingRecent;
        /// <summary>The friends as the services gave them, before what Scarlett knows of their last games is filled in.</summary>
        private List<Person> _listed = new();

        /// <summary>Steam's friends page answered in this refresh, with a list or without one (a private list).</summary>
        private bool _steamAnswered;
        /// <summary>The last reading of Steam's sign-in; friends' last games wait for it.</summary>
        private Task _steamSession = Task.CompletedTask;

        private DateTimeOffset _nextSteamSession, _nextSteamRecent;
        private readonly Dictionary<string, (string Game, DateTimeOffset? When)> _steamRecent = new();

        /// <param name="loadSteamSession">Reads Steam's sign-in from Scarlett's browser (every 6 hours while linked).</param>
        public FriendsFeed(Func<Task> loadSteamSession) => _loadSteamSession = loadSteamSession;

        public IReadOnlyList<Person> People => _people;

        /// <summary>The services have answered at least once.</summary>
        public bool Loaded { get; private set; }

        /// <summary>At least one service answered with a friends list.</summary>
        public bool AnyLinked => _steamLinked || _epicLinked || _xboxLinked;

        /// <summary>What came of asking each service the last time.</summary>
        public IReadOnlyDictionary<FriendService, FriendServiceState> States { get; private set; } = new Dictionary<FriendService, FriendServiceState>();

        /// <summary>The services the player isn't signed in to here, for the page's offer to sign in. Not one that merely didn't answer, or whose sign-in ended.</summary>
        public IReadOnlyList<FriendService> SignedOut => FriendsStatus.With(States, FriendServiceState.SignedOut);

        /// <summary>The services with no sign-in here, never had or ended: the page's filters offer to sign in to each.</summary>
        public IReadOnlyList<FriendService> CanSignIn => States.Where(s => s.Value is FriendServiceState.SignedOut or FriendServiceState.SignInLost).Select(s => s.Key).OrderBy(s => s).ToList();

        private string? _statesLogged;

        private void SetStates(Dictionary<FriendService, FriendServiceState> states)
        {
            States = states;
            string line = string.Join(", ", states.Select(s => $"{s.Key} {s.Value}"));
            if (line == _statesLogged) return;
            _statesLogged = line;
            DebugLogger.Log($"[Friends] {line}");
        }

        /// <summary>A friend's name by their key, for a message's notice; null when they aren't on the list.</summary>
        public string? NameOf(string key)
        {
            foreach (var p in People) if (p.Key == key) return p.Name;
            return null;
        }

        /// <summary>
        /// The list may have changed: the services answered, the refresh failed, or Steam friends' last games came in after.
        /// </summary>
        public event Action? Changed;

        /// <summary>The next <see cref="RefreshAsync"/> asks the services even if the last was under 2 minutes ago.</summary>
        public void RefreshSoon() => _pace.Soon();

        /// <summary>The player signed in to Steam again: the next refresh reads the new sign-in, and friends' games with it.</summary>
        public void SteamSignedInAgain()
        {
            _nextSteamSession = _nextSteamRecent = DateTimeOffset.MinValue;
            RefreshSoon();
        }

        /// <summary>Windows hadn't said whether there is an Xbox sign-in when the friends were last read.</summary>
        private bool _xboxNotKnown;

        /// <summary>Windows says now whether there is one: the friends are read again if they were read without knowing.</summary>
        public void XboxSignInAnswered()
        {
            if (!_xboxNotKnown) return;
            RefreshSoon();
            _ = RefreshAsync();
        }

        public async Task RefreshAsync()
        {
            var now = DateTimeOffset.UtcNow;
            if (!_pace.Due(Environment.TickCount64)) return;
#if DEBUG
            if (DevPreview.FriendsFile is string preview)
            {
                (var linked, _people, var states) = FriendsPreview.Read(preview);
                (_steamLinked, _epicLinked, _xboxLinked) = (linked.Contains(FriendService.Steam), linked.Contains(FriendService.Epic), linked.Contains(FriendService.Xbox));
                SetStates(states);
                Loaded = true;
                Changed?.Invoke();
                return;
            }
#endif
            _pace.Started(Environment.TickCount64);
            List<FriendService>? failed = null;
            bool told = false;
            try
            {
                LoadHistory();
                string? user = SettingsStore.Data.LinkedSteamId ?? SteamCommunity.LocalUserId();
                _steamAnswered = false;
                var steamTask = user == null ? Task.FromResult<(IReadOnlyList<SteamCommunity.Friend>?, bool)>((null, false)) : SafeAsync(SteamFriendsAsync(user), "Steam");
                var epicTask = SafeAsync(EpicFriends.FriendsAsync(), "Epic");
                var xboxTask = SafeAsync(XboxFriends.FriendsAsync(), "Xbox");
                var (steam, steamFailed) = await steamTask;
                var (epic, epicFailed) = await epicTask;
                var (xbox, xboxFailed) = await xboxTask;
                _steamLinked = steam != null;
                _epicLinked = epic != null;
                _xboxLinked = xbox != null;

                // Steam's page came without a list where there was one: a page that went wrong (a busy one, a sign-in page),
                // not friends that are gone.
                steamFailed |= steam == null && user != null && _lastKnown.Has(FriendService.Steam, user);
                // Xbox and Epic say "no list" for a sign-in that couldn't be renewed too: signed out only once it is gone.
                bool xboxSignedIn = XboxFriends.SignedIn;
                // Windows hasn't said whether there is a sign-in: only a failure where Xbox friends have been seen before.
                _xboxNotKnown = xbox == null && XboxFriends.SignInUnreadable;
                bool xboxUnknown = _xboxNotKnown && _seen!.Keys.Any(k => k.StartsWith("xbox:", StringComparison.Ordinal));
                xboxFailed |= xbox == null && (xboxSignedIn || xboxUnknown);
                bool epicSignedIn = Legendary.IsInstalled && File.Exists(Path.Combine(Legendary.ConfigDir, "user.json"));
                epicFailed |= epic == null && epicSignedIn;
                SetStates(new()
                {
                    [FriendService.Steam] = FriendsStatus.Of(user != null, lost: false, steamFailed, steam?.Count, _lastKnown.IsFresh(FriendService.Steam, user, now)),
                    [FriendService.Epic] = FriendsStatus.Of(epicSignedIn, lost: false, epicFailed, epic?.Count, _lastKnown.IsFresh(FriendService.Epic, null, now)),
                    [FriendService.Xbox] = FriendsStatus.Of(xboxSignedIn, XboxFriends.SignInLost, xboxFailed, xbox?.Count, _lastKnown.IsFresh(FriendService.Xbox, null, now), known: !_xboxNotKnown),
                });
                failed = new();
                if (steamFailed) failed.Add(FriendService.Steam);
                if (epicFailed) failed.Add(FriendService.Epic);
                if (xboxFailed || _xboxNotKnown) failed.Add(FriendService.Xbox);

                var steamPeople = steam?.Select(f => new Person(FriendService.Steam, f.Id, f.Name, f.Avatar, f.Online, f.Game, null, null)).ToList();
                // Epic doesn't say who's online or what they play, only when they were last online.
                var epicPeople = epic?.Select(f => new Person(FriendService.Epic, f.Id, f.Name, null, false, null, null, f.LastOnline) { StatusKnown = false }).ToList();
                var xboxPeople = xbox?.Select(f => new Person(FriendService.Xbox, f.Xuid, f.Gamertag, f.Picture, f.Online, f.Playing, f.LastGame, f.LastSeen)).ToList();
                var answered = new[] { steamPeople, epicPeople, xboxPeople }.OfType<List<Person>>().SelectMany(p => p).ToList();
                var people = new List<Person>();
                people.AddRange(_lastKnown.Take(FriendService.Steam, user, steamPeople, steamFailed, now));
                people.AddRange(_lastKnown.Take(FriendService.Epic, null, epicPeople, epicFailed, now));
                people.AddRange(_lastKnown.Take(FriendService.Xbox, null, xboxPeople, xboxFailed, now));

                // Remember who was online and what they played, for friends whose service doesn't keep that.
                long stamp = now.ToUnixTimeSeconds();
                foreach (var p in answered.Where(p => p.Online)) _seen![p.Key] = stamp;
                foreach (var p in answered.Where(p => p.Game != null))
                {
                    var key = UnifiedStore.Key(p.Game!);
                    var entry = _played!.FirstOrDefault(e => e.Friend == p.Key && UnifiedStore.Key(e.Game) == key);
                    if (entry == null) _played!.Add(entry = new FriendPlay { Friend = p.Key, Game = p.Game! });
                    entry.Name = p.Name;
                    entry.Avatar = p.Avatar;
                    entry.At = stamp;
                }
                long cutoff = now.Subtract(RecentWindow).ToUnixTimeSeconds();
                _played!.RemoveAll(e => e.At < cutoff);
                SaveHistory();

                _listed = people;
                Loaded = true;
                told = true;
                // Steam friends' last games take a page each, one after another. Not part of the refresh: everyone is on the
                // page meanwhile, and a service that couldn't be read is asked again without waiting for them.
                if (_steamAnswered) _ = ReadSteamAsync(steam);
                Publish();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Friends] refresh failed: {ex.GetType().Name}");
                if (!told) Changed?.Invoke();
            }
            finally
            {
                // Asked for while this one ran (signed in, or "Try again"): what was read may be from before that.
                if (_pace.Ended(Environment.TickCount64, failed)) _ = RefreshAsync();
            }
        }

        /// <summary>The friends as last listed, with their last games and times as far as Scarlett knows them now.</summary>
        private void Publish()
        {
            _people = _listed.Select(p =>
            {
                if (p.LastGame == null && p.Service == FriendService.Steam && _steamRecent.TryGetValue(p.Id, out var recent))
                    p = p with { LastGame = recent.Game, LastSeen = recent.When ?? p.LastSeen };
                if (p.Online) return p;
                var seen = p.LastSeen ?? (_seen!.TryGetValue(p.Key, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null);
                var last = p.LastGame ?? _played!.Where(e => e.Friend == p.Key).OrderByDescending(e => e.At).FirstOrDefault()?.Game;
                return p with { LastSeen = seen, LastGame = last };
            }).ToList();
            Changed?.Invoke();
        }

        /// <summary>Home's hero line: "Kestrel is playing on Steam" / "Kestrel played recently on Xbox".</summary>
        public string? Activity(string title)
        {
            string key = UnifiedStore.Key(title);
            var current = _people.FirstOrDefault(p => p.Game != null && UnifiedStore.Key(p.Game) == key);
            if (current != null) return L10n.Format("0IsPlayingOn1", current.Name, current.ServiceName);
            var cutoff = DateTimeOffset.UtcNow - ActivityWindow;
            var recent = _people.Where(p => p.LastGame != null && UnifiedStore.Key(p.LastGame) == key && p.LastSeen >= cutoff)
                .OrderByDescending(p => p.LastSeen).FirstOrDefault();
            return recent == null ? null : L10n.Format("0PlayedRecentlyOn1", recent.Name, recent.ServiceName);
        }

        private async Task<IReadOnlyList<SteamCommunity.Friend>?> SteamFriendsAsync(string user)
        {
            var friends = await SteamCommunity.FriendsAsync(user);
            _steamAnswered = true;
            return friends;
        }

        /// <summary>Steam's sign-in, then the friends' last games with it. The sign-in also when the friends list is private.</summary>
        private async Task ReadSteamAsync(IReadOnlyList<SteamCommunity.Friend>? friends)
        {
            if (_steamSession.IsCompleted) _steamSession = ReadSteamSessionAsync();
            await _steamSession;
            if (friends != null) await RefreshSteamRecentAsync(friends);
        }

        /// <summary>
        /// Every 6 hours while linked, once Steam can be reached: Steam's sign-in from Scarlett's browser. The Library's
        /// owned games need it too, so it is read even when the friends list is private and gave nothing.
        /// </summary>
        private async Task ReadSteamSessionAsync()
        {
            var now = DateTimeOffset.UtcNow;
            if (now < _nextSteamSession || SettingsStore.Data.LinkedSteamId == null) return;
            _nextSteamSession = now.AddHours(6);
            // A page in Scarlett's browser, which may never come up.
            try { await _loadSteamSession().WaitAsync(TimeSpan.FromMinutes(1)); }
            catch (TimeoutException) { DebugLogger.Log("[Friends] Steam's sign-in took too long to read"); }
            catch (Exception ex) { DebugLogger.Log($"[Friends] Steam's sign-in couldn't be read: {ex.GetType().Name}"); }
        }

        /// <summary>
        /// Each Steam friend's most recent game from their profile, every 30 minutes. Uses the steamcommunity.com
        /// sign-in left in Scarlett's browser by the Steam link: Steam shows friends' games to friends only by default. The list
        /// is published again when any changed.
        /// </summary>
        private async Task RefreshSteamRecentAsync(IReadOnlyList<SteamCommunity.Friend> friends)
        {
            if (_readingRecent) return;
            _readingRecent = true;
            try { if (await ReadSteamRecentAsync(friends)) Publish(); }
            catch (Exception ex) { DebugLogger.Log($"[Friends] Steam recent games failed: {ex.GetType().Name}"); }
            finally { _readingRecent = false; }
        }

        private async Task<bool> ReadSteamRecentAsync(IReadOnlyList<SteamCommunity.Friend> friends)
        {
            var now = DateTimeOffset.UtcNow;
            if (now < _nextSteamRecent) return false;
            _nextSteamRecent = now.AddMinutes(30);
            int found = 0;
            bool changed = false;
            foreach (var friend in friends)
            {
                try
                {
                    if (await SteamCommunity.RecentGameAsync(friend.Id) is not { } recent) continue;
                    changed |= !_steamRecent.TryGetValue(friend.Id, out var before) || before != recent;
                    _steamRecent[friend.Id] = recent;
                    found++;
                }
                catch (Exception ex) { DebugLogger.Log($"[Friends] Steam profile read failed: {ex.GetType().Name}"); }
            }
            DebugLogger.Log($"[Friends] Steam recent games: {found} of {friends.Count} (signed in: {SteamCommunity.HasSession})");
            return changed;
        }

        /// <summary>The service's list, or null; Failed when it couldn't be read (and not merely signed out or private).</summary>
        private static async Task<(T? List, bool Failed)> SafeAsync<T>(Task<T?> task, string service) where T : class
        {
            try { return (await task, false); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Friends] {service} friends failed: {ex.GetType().Name} {ex.Message}");
                return (null, true);
            }
        }

        private void LoadHistory()
        {
            if (_played != null) return;
            _played = SafeFile.Read(PlayedFile, text => JsonSerializer.Deserialize(text, ScarlettJsonContext.Default.ListFriendPlay)) ?? new();
            _seen = SafeFile.Read(SeenFile, text => JsonSerializer.Deserialize(text, ScarlettJsonContext.Default.DictionaryStringInt64)) ?? new();
        }

        private void SaveHistory()
        {
            try
            {
                SafeFile.Write(PlayedFile, JsonSerializer.Serialize(_played!, ScarlettJsonContext.Default.ListFriendPlay));
                SafeFile.Write(SeenFile, JsonSerializer.Serialize(_seen!, ScarlettJsonContext.Default.DictionaryStringInt64));
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] history not saved: {ex.GetType().Name}"); }
        }
    }
}
