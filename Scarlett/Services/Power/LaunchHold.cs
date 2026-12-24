using System;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The game being started keeps its profile (its Game preset and power limit) until it is up. A game often starts
    /// more than once: its program hands over to a launcher (Ubisoft Connect, the EA app) and ends, and the launcher
    /// starts it again half a minute later. Judged by its processes alone the preset went on, off and on again, and most of
    /// the wait ran on the normal settings. Takes facts and gives an answer, so it can be tested; PowerService uses it.
    /// </summary>
    internal sealed class LaunchHold
    {
        /// <summary>After the hand-over: how long the game may stay unseen before its profile is let go.</summary>
        private static readonly TimeSpan AfterHandOver = TimeSpan.FromSeconds(20);

        private string? _key;
        private bool _seen;
        private DateTime? _handedOverAt;

        /// <summary>The loading screen is up: the game's window isn't handed over yet, and the launch hasn't ended.</summary>
        internal bool UnderWay => _key != null && _handedOverAt == null;

        /// <summary>A launch is followed, under way or just handed over.</summary>
        internal bool Active => _key != null;

        /// <summary>Play was pressed. A launch still followed is replaced.</summary>
        internal void Begin(string key)
        {
            _key = key;
            _seen = false;
            _handedOverAt = null;
        }

        /// <summary>The game's window was handed over.</summary>
        internal void HandOver(DateTime now)
        {
            if (UnderWay) _handedOverAt = now;
        }

        /// <summary>The launch failed, or the player left the loading screen: what runs decides again.</summary>
        internal void End() => _key = null;

        /// <summary>
        /// The game whose profile is held now, or null: the running game's applies. It is held from the moment it was first
        /// seen running, not from Play: until then nothing says that it starts at all.
        /// </summary>
        /// <param name="running">A process of the game being started is running.</param>
        /// <param name="frozen">The game is in Quick Resume (the device went to sleep, or the player froze it): a frozen game has no profile in force.</param>
        internal string? Held(bool running, bool frozen, DateTime now)
        {
            if (_key == null) return null;
            if (running) _seen = true;
            // Up and running: from here on its processes say it all, as for any game.
            bool done = _handedOverAt is DateTime at && (running || !_seen || now - at > AfterHandOver);
            if (frozen || done)
            {
                End();
                return null;
            }
            return _seen ? _key : null;
        }
    }
}
