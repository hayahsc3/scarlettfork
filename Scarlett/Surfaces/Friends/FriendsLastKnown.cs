using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Each service's friends as it last gave them, for a refresh it doesn't answer: they stay on the page instead of
    /// disappearing until the next one. Who is online and playing is only believed for <see cref="StatusLasts"/>; after
    /// that they show as offline, with that game as their last. A service signed out of, or another account's, is
    /// forgotten. XAML-free, so the tests can hold it.
    /// </summary>
    internal sealed class FriendsLastKnown
    {
        public static readonly TimeSpan StatusLasts = TimeSpan.FromMinutes(10);

        private readonly Dictionary<FriendService, (string? Account, IReadOnlyList<Person> People, DateTimeOffset At)> _last = new();

        /// <summary>There are friends from this service's last answer, and it was minutes ago.</summary>
        public bool IsFresh(FriendService service, string? account, DateTimeOffset now) =>
            _last.TryGetValue(service, out var last) && last.Account == account && last.People.Count > 0 && now - last.At < StatusLasts;

        /// <summary>This account had friends there at the last answer.</summary>
        public bool Has(FriendService service, string? account) => _last.TryGetValue(service, out var last) && last.Account == account && last.People.Count > 0;

        /// <summary>The service's friends to show.</summary>
        /// <param name="account">The player's account there, when known.</param>
        /// <param name="answer">What it answered, or null when it gave no list.</param>
        /// <param name="linked">Without a list: the player is still signed in, so the service or the connection is at fault.</param>
        public IReadOnlyList<Person> Take(FriendService service, string? account, IReadOnlyList<Person>? answer, bool linked, DateTimeOffset now)
        {
            if (answer != null)
            {
                _last[service] = (account, answer, now);
                return answer;
            }
            if (!_last.TryGetValue(service, out var last)) return Array.Empty<Person>();
            if (!linked || last.Account != account)
            {
                _last.Remove(service);
                return Array.Empty<Person>();
            }
            if (now - last.At < StatusLasts) return last.People;
            // Their last game keeps its own time: only what they were playing then, or being online with no game known, was as of that answer.
            return last.People.Select(p => p.Online
                ? p with { Online = false, Game = null, LastGame = p.Game ?? p.LastGame, LastSeen = p.Game != null || p.LastGame == null ? last.At : p.LastSeen ?? last.At }
                : p).ToList();
        }
    }
}
