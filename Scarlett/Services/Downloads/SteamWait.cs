using Scarlett.Services.Library;
using System;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Why a Steam download is waiting. The first three: the running Steam couldn't be asked, so it starts once Steam can
    /// be restarted. Held: Steam has it, and holds it back while a game runs. Queued: it is behind another in Steam's queue.
    /// </summary>
    internal enum SteamWaitReason { GameCloses, SignInExpired, NotSignedIn, HeldBySteam, QueuedInSteam }

    /// <summary>
    /// A Steam download waits for the game Steam is running (Steam has to restart to pick up the download, and that
    /// never happens under a game, frozen or not). These say which game counts and what the player sees. No WinUI here.
    /// </summary>
    internal static class SteamWait
    {
        /// <summary>
        /// The app id Steam is running, or 0. Steam clears RunningAppID itself while it runs, so a value left behind
        /// with no steam.exe running is stale: no game is being played through Steam.
        /// </summary>
        public static int GameInTheWay(int runningAppId, bool steamRunning) => steamRunning ? runningAppId : 0;

        /// <summary>
        /// Why the running Steam can't be asked instead: only a sign-in Steam itself has refused counts as expired, not
        /// one that couldn't be renewed without a network.
        /// </summary>
        /// <param name="tokenUsable">False once Steam has refused the sign-in, however long its token still says it lasts.</param>
        public static SteamWaitReason Reason(bool linked, bool tokenUsable, SteamSignInState signIn) =>
            tokenUsable ? SteamWaitReason.GameCloses
            : !linked ? SteamWaitReason.NotSignedIn
            : signIn == SteamSignInState.Expired ? SteamWaitReason.SignInExpired
            : SteamWaitReason.GameCloses;

        /// <summary>Signing in to Steam in Scarlett would start the download without closing the game.</summary>
        public static bool NeedsSignIn(SteamWaitReason reason) => reason is SteamWaitReason.SignInExpired or SteamWaitReason.NotSignedIn;

        /// <summary>
        /// "Starts when Haste closes", "… (it is suspended)", or the generic text when the game is unknown; with the
        /// sign-in's state before it when that is what stops the download from starting now.
        /// </summary>
        public static string Status(string? gameName, bool suspended, SteamWaitReason reason, Func<string, string> text)
        {
            string name = gameName?.Trim() ?? "";
            string Of(string key) => name.Length == 0 ? text(key + "Unknown") : string.Format(text(key), name);
            if (reason == SteamWaitReason.QueuedInSteam) return text("QueuedInSteam");
            if (reason == SteamWaitReason.HeldBySteam) return Of("SteamHolds");
            string closes = suspended && name.Length > 0 ? Of("SteamStartsWhenSuspended") : Of("SteamStartsWhen");
            return reason switch
            {
                SteamWaitReason.SignInExpired => $"{text("SteamSignInExpiredShort")} · {closes}",
                SteamWaitReason.NotSignedIn => $"{text("SteamNotSignedInShort")} · {closes}",
                _ => closes,
            };
        }
    }

    /// <summary>
    /// When a waiting download asks the running Steam again. At once when the sign-in is back, a moment after the network
    /// is, and otherwise now and then, further apart each time: without a usable sign-in each try loads Steam pages to
    /// renew it, while a game runs. Never without a network. No WinUI here.
    /// </summary>
    internal sealed class SteamRetry
    {
        /// <summary>The gaps between tries; the last one repeats. The first is longer than the minute in which a sign-in isn't renewed again.</summary>
        internal static readonly TimeSpan[] Gaps =
        {
            TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15),
        };

        /// <summary>After Steam said the sign-in is over: only the player can mend that, so it is hardly worth asking.</summary>
        internal static readonly TimeSpan ExpiredGap = TimeSpan.FromMinutes(30);

        /// <summary>What a new connection gets before it is used: names often don't resolve in the first seconds.</summary>
        internal static readonly TimeSpan NetworkSettles = TimeSpan.FromSeconds(5);

        private int _tries;
        private DateTime _tried, _next;
        private bool _online, _tokenUsable;

        /// <summary>Made right after a first try failed.</summary>
        public SteamRetry(DateTime now, bool online, bool tokenUsable)
        {
            _online = online;
            _tokenUsable = tokenUsable;
            Tried(now);
        }

        /// <summary>Whether to ask now. Times are UTC, so the time asleep counts.</summary>
        public bool Due(DateTime now, bool online, bool tokenUsable, bool expired)
        {
            bool back = online && !_online, signedIn = tokenUsable && !_tokenUsable;
            _online = online;
            // A sign-in that came back without a network is still news once there is one.
            if (online || !tokenUsable) _tokenUsable = tokenUsable;
            if (!online) return false;
            if (back) { _tries = 0; _next = now + NetworkSettles; }
            if (signedIn) { _tries = 0; _next = now; }
            if (now < _tried) _tried = _next = now; // the clock was set back
            if (expired && !tokenUsable && now - _tried < ExpiredGap) return false;
            return now >= _next;
        }

        public void Tried(DateTime now)
        {
            _tried = now;
            _next = now + Gaps[Math.Min(_tries, Gaps.Length - 1)];
            _tries++;
        }
    }

    /// <summary>
    /// Whether Steam is holding a download it has taken: it waits in Steam's own queue while a game runs, unless Steam's
    /// "Allow downloads during gameplay" is on. Seen as nothing coming in for a while with a game running. No WinUI here.
    /// </summary>
    internal sealed class SteamHold
    {
        internal static readonly TimeSpan After = TimeSpan.FromSeconds(45);

        private ulong _bytes;
        private DateTime? _still;

        /// <param name="waiting">Steam still has something to download for it, and reports no speed.</param>
        public bool Held(DateTime now, bool gameRunning, bool online, bool waiting, ulong bytes)
        {
            if (!gameRunning || !online || !waiting || bytes != _bytes) _still = null;
            _bytes = bytes;
            if (!gameRunning || !online || !waiting) return false;
            _still ??= now;
            return now - _still >= After;
        }

        /// <summary>Starts over: nothing was seen for a moment, or Steam was just asked to go on.</summary>
        public void Rest() => _still = null;
    }

    /// <summary>
    /// What it means that Steam doesn't answer about a download it has taken. Before its first answer: held back, once a
    /// game has run for a while and Steam's log doesn't say the download began. After it, an answer that is missing says
    /// nothing (a slow network): only a long silence in which Steam also writes next to nothing does. No WinUI here.
    /// </summary>
    internal sealed class SteamSilence
    {
        /// <summary>How long a missing answer changes nothing at all: what was shown stays.</summary>
        internal static readonly TimeSpan BriefFor = TimeSpan.FromMinutes(1);
        internal static readonly TimeSpan After = TimeSpan.FromMinutes(10);
        /// <summary>More than Steam writes in <see cref="After"/> for itself, and less than the slowest download worth staying awake for.</summary>
        internal const long Moving = 20_000_000;

        private DateTime? _silent, _still;
        private long _written;

        /// <summary>Steam has given figures for this download at least once.</summary>
        public bool Answered { get; private set; }

        public void Heard()
        {
            Answered = true;
            _silent = _still = null;
        }

        /// <summary>Steam answered before, and hasn't for less than a minute.</summary>
        public bool Brief(DateTime now)
        {
            _silent ??= now;
            return Answered && now - _silent < BriefFor;
        }

        /// <param name="begun">Steam's log says the download began, so its size is known. Counts until Steam's first answer:
        /// after it, answers that stop for good (a sign-in that ran out) mustn't keep the device up all night.</param>
        /// <param name="written">Bytes Steam has written so far.</param>
        public bool Held(DateTime now, bool gameRunning, bool online, bool begun, long written)
        {
            if (!gameRunning || !online || begun && !Answered) { _still = null; return false; }
            if (_still == null || Answered && Math.Abs(written - _written) >= Moving)
            {
                _still = now;
                _written = written;
            }
            return now - _still >= (Answered ? After : SteamHold.After);
        }
    }

    /// <summary>
    /// When to ask Steam to go on with a download it holds back for a suspended game: once for each game, so that a pause
    /// the player made in Steam isn't undone again and again. Again after the device was asleep, and in download mode
    /// whenever a good part came in since: nobody is there to have paused it. A question that didn't reach Steam is asked
    /// again, a few times. No WinUI here.
    /// </summary>
    internal sealed class SteamNudge
    {
        /// <summary>Looks are seconds apart. This long without one: the device was asleep.</summary>
        internal static readonly TimeSpan Slept = TimeSpan.FromMinutes(2);

        /// <summary>What has to come in before download mode asks again: a trickle mustn't keep the device up.</summary>
        internal const ulong Worth = 20_000_000;
        internal const int Tries = 3;

        private DateTime? _look;
        private int _game, _tries;
        private ulong _bytes;
        private bool _reached;

        public void Look(DateTime now)
        {
            if (_look is DateTime last && now - last >= Slept) _game = 0;
            _look = now;
        }

        public bool Due(int game, ulong bytes, bool downloadMode)
        {
            bool again = game == _game && (_reached || _tries >= Tries);
            if (again && !(downloadMode && bytes >= _bytes + Worth)) return false;
            if (again || game != _game) _tries = 0;
            _game = game;
            _bytes = bytes;
            _reached = false;
            _tries++;
            return true;
        }

        /// <summary>What came of asking: whether Steam took the question.</summary>
        public void Asked(bool reached) => _reached = reached;
    }

    /// <summary>
    /// Whether the player paused the download in Steam: it has been paused for a while with no game running or starting.
    /// Steam may also call it paused when it holds it for a game, which this must not be taken for. No WinUI here.
    /// </summary>
    internal sealed class SteamPause
    {
        internal static readonly TimeSpan After = TimeSpan.FromSeconds(20);

        private DateTime? _since;
        private bool _byPlayer;

        public bool ByPlayer(DateTime now, bool paused, bool gameRunningOrStarting)
        {
            if (!paused) { _byPlayer = false; _since = null; }
            else if (gameRunningOrStarting) _since = null; // says nothing new
            else
            {
                _since ??= now;
                if (now - _since >= After) _byPlayer = true;
            }
            return _byPlayer;
        }
    }
}
