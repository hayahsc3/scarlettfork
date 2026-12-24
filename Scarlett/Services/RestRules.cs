namespace Scarlett.Services
{
    /// <summary>What Rest while playing goes by, read at one moment (<see cref="RestRules.Look"/>).</summary>
    /// <param name="ScarlettInFront">Scarlett shows its own screens (Home, a tab, a panel), not a menu over a game.</param>
    /// <param name="GameInFront">A running library game's window is in front.</param>
    /// <param name="DrawnOverGame">Scarlett draws over the game: the in-game menu, Quick access or the loading screen.</param>
    /// <param name="Asleep">The device is going to sleep, or its screen is off.</param>
    /// <param name="Held">A theme preview, the Keep theme prompt or a safe start holds things as they are.</param>
    internal readonly record struct RestMoment(bool ScarlettInFront, bool GameInFront, bool DrawnOverGame, bool Asleep, bool Held);

    /// <summary>
    /// When Scarlett rests behind a game (Settings → In game → Rest while playing, ShellPage.Rest.cs): once a game has
    /// been in front with Scarlett behind for <see cref="AfterMs"/> without a break, and once per stay. A stay lasts
    /// from one visit to Scarlett's own screens to the next: only those end it, so a menu or Quick access over the game
    /// breaks the count but doesn't make Scarlett rest a second time. No WinUI, so it can be tested on its own.
    /// </summary>
    internal sealed class RestRules
    {
        /// <summary>How long the game is in front first: a short trip to the game and back finds Home as it was.</summary>
        internal const long AfterMs = 30_000;

        /// <summary>How often the shell looks while the count runs (<see cref="Counting"/>), and not otherwise.</summary>
        internal const int LookEveryMs = 1_000;

        /// <summary>
        /// A longer gap between two looks while counting means Scarlett wasn't running (the device slept): the count
        /// starts again. Environment.TickCount64 goes on during sleep.
        /// </summary>
        internal const long MostGapMs = 5_000;

        /// <summary>Whether Scarlett rests at all: chosen in Settings, and on the Experimental channel only (<see cref="ExperimentalFeature.RestWhilePlaying"/>).</summary>
        internal static bool On(bool chosen, UpdateChannel channel) =>
            chosen && ExperimentalFeatures.IsOn(ExperimentalFeature.RestWhilePlaying, channel);

        private long _since = -1, _last;
        private bool _rested, _inScarlett = true;

        /// <summary>The game is in front and the count runs.</summary>
        internal bool Counting => _since >= 0;

        /// <summary>
        /// Away from Scarlett's own screens and not rested yet this stay: the shell looks every <see cref="LookEveryMs"/>,
        /// so a count broken by sleep, a theme preview or a game recognised late starts again without a change of window.
        /// </summary>
        internal bool Watching => !_rested && !_inScarlett;

        /// <summary>Goes up each time a stay ends, so work started in one stay can tell that it has ended.</summary>
        internal int Stay { get; private set; }

        /// <summary>The moment <paramref name="now"/> (ms, Environment.TickCount64) is <paramref name="m"/>: true once, when it is time to rest.</summary>
        internal bool Look(long now, RestMoment m)
        {
            _inScarlett = m.ScarlettInFront;
            if (m.ScarlettInFront)
            {
                if (_rested || _since >= 0) Stay++;
                _rested = false;
                _since = -1;
                return false;
            }
            if (_rested || !m.GameInFront || m.DrawnOverGame || m.Asleep || m.Held)
            {
                _since = -1;
                return false;
            }
            if (_since < 0 || now - _last > MostGapMs) _since = now;
            _last = now;
            if (now - _since < AfterMs) return false;
            _rested = true;
            _since = -1;
            return true;
        }

        /// <summary>The setting went off: the stay ends, and the next one starts afresh once it is on again.</summary>
        internal void Forget()
        {
            if (_rested || _since >= 0) Stay++;
            _rested = false;
            _since = -1;
            _inScarlett = true;
        }
    }
}
