using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// When the services are asked for friends: at most every 2 minutes, sooner the first times one of them couldn't be read
    /// (just awake, the network takes a few seconds), and at once when the player asks, also when they ask while it is under
    /// way. Times are Environment.TickCount64: the clock can jump. XAML-free, so the tests can hold it.
    /// </summary>
    internal sealed class FriendsRefreshPace
    {
        public const long EveryMs = 120_000, SoonerMs = 30_000;
        private const int SoonerTimes = 3;

        /// <summary>By service: how many times in a row it couldn't be read. Each has its own, or one that never can would use up the others'.</summary>
        private readonly Dictionary<FriendService, int> _failures = new();
        private long _next = long.MinValue;
        private bool _running, _again;

        public bool Due(long now) => !_running && now >= _next;

        /// <summary>The next refresh doesn't wait; one under way is followed by another.</summary>
        public void Soon()
        {
            _next = long.MinValue;
            _again = _running;
        }

        public void Started(long now)
        {
            _running = true;
            _again = false;
            _next = now + EveryMs;
        }

        /// <summary>A refresh is over. True when it was asked for again meanwhile: it is due now.</summary>
        /// <param name="failed">The services that couldn't be read, or null when it didn't get that far.</param>
        public bool Ended(long now, IReadOnlyCollection<FriendService>? failed)
        {
            _running = false;
            if (failed != null)
                foreach (var service in Enum.GetValues<FriendService>())
                {
                    bool bad = false;
                    foreach (var f in failed) bad |= f == service;
                    int count = _failures[service] = bad ? _failures.GetValueOrDefault(service) + 1 : 0;
                    if (count is > 0 and <= SoonerTimes) _next = Math.Min(_next, now + SoonerMs);
                }
            bool again = _again;
            _again = false;
            return again;
        }
    }
}
