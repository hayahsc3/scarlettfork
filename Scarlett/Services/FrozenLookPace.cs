namespace Scarlett.Services
{
    /// <summary>
    /// How often FrozenGameTrace looks at the frozen games. Its looks only write the log, and each costs a look at every
    /// process there is: at every chance for a while after something happened (a freeze, a wake, the screen, a frozen game
    /// that ran code), then only now and then. Times are Environment.TickCount64. Any thread.
    /// </summary>
    internal sealed class FrozenLookPace
    {
        internal const long CloseForMs = 2 * 60_000, QuietEveryMs = 30_000;

        private readonly object _lock = new();
        private long _closeUntil, _lastLook;
        private bool _looked;

        /// <summary>Something happened: look closely again.</summary>
        public void Happened(long now)
        {
            lock (_lock) _closeUntil = now + CloseForMs;
        }

        /// <summary>Whether to look now; a yes counts as a look.</summary>
        public bool Due(long now)
        {
            lock (_lock)
            {
                if (!_looked) _closeUntil = now + CloseForMs; // games found frozen when Scarlett starts
                else if (now >= _closeUntil && now - _lastLook < QuietEveryMs) return false;
                _looked = true;
                _lastLook = now;
                return true;
            }
        }
    }
}
