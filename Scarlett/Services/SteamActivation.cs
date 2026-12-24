using System;

namespace Scarlett.Services
{
    /// <summary>
    /// Follows Steam's controller log after a reconnect for <see cref="SteamInputLog"/>: Steam Input taking the controller
    /// for the game, or the controller settling in Steam without that: open, with no further close, for a while. A
    /// reconnect doesn't show in Steam as one connect: the Ally's controller opened, failed and reopened a few times over
    /// about 6 s (2026-12-08), so silence soon after it says nothing. The time is passed in, so the tests can check it.
    /// </summary>
    internal sealed class SteamActivation
    {
        public enum Outcome
        {
            /// <summary>Steam Input took the controller for the app.</summary>
            Took,
            /// <summary>The controller settled in Steam, but Steam Input took it for another app (<see cref="Result.App"/>).</summary>
            OtherApp,
            /// <summary>The controller settled in Steam with no activation at all.</summary>
            Settled,
            /// <summary>Steam was still opening and losing the controller when the time ran out.</summary>
            Unsettled,
        }

        public readonly record struct Result(Outcome Outcome, string? App = null);

        private readonly string _appId;
        private readonly TimeSpan _quiet, _limit;
        private string? _other;
        private bool _open;
        private TimeSpan _changed;

        /// <param name="quiet">How long the controller must stay open to count as settled.</param>
        /// <param name="limit">When to give up.</param>
        public SteamActivation(string appId, TimeSpan quiet, TimeSpan limit)
        {
            _appId = appId;
            _quiet = quiet;
            _limit = limit;
        }

        /// <summary>What Steam wrote since the last call (whole lines, or nothing), read <paramref name="elapsed"/> after the start. Null: keep waiting.</summary>
        public Result? Read(string written, TimeSpan elapsed)
        {
            foreach (var line in written.Split('\n'))
            {
                if (SteamInputLogLines.ActivationApp(line) is { } app)
                {
                    if (app == _appId) return new(Outcome.Took, _appId);
                    _other = app;
                }
                else if (SteamInputLogLines.IsOpened(line)) { _open = true; _changed = elapsed; }
                else if (SteamInputLogLines.IsClosed(line)) { _open = false; _changed = elapsed; }
            }
            if (_open && elapsed - _changed >= _quiet) return _other != null ? new(Outcome.OtherApp, _other) : new(Outcome.Settled);
            if (elapsed >= _limit) return _other != null ? new(Outcome.OtherApp, _other) : new(Outcome.Unsettled);
            return null;
        }
    }
}
