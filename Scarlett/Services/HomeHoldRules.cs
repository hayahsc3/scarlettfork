using System.Collections.Generic;

namespace Scarlett.Services
{
    /// <summary>Whose window is in front, as far as a game behind Scarlett cares.</summary>
    internal enum HomeFront
    {
        /// <summary>No window, for a moment, while the foreground changes hands.</summary>
        None,
        /// <summary>Scarlett's main window.</summary>
        Scarlett,
        /// <summary>Another window of Scarlett's (Quick access over Home, the loading screen).</summary>
        ScarlettOther,
        /// <summary>Game Bar, or its closed frame, which can keep the focus.</summary>
        GameBar,
        /// <summary>Another of Windows' surfaces that come and go over Scarlett: the touch keyboard, Start, the taskbar.</summary>
        Passing,
        /// <summary>A window of a running library game.</summary>
        Game,
        Other,
    }

    /// <summary>What the look at the focus after going Home does next (<see cref="HomeHoldRules.NextRetake"/>).</summary>
    internal enum HomeRetake { Wait, Retake, Stop }

    /// <summary>
    /// The decisions behind <see cref="HomeGameHold"/>: when Scarlett asks for the focus again after going Home over a
    /// running game, when that game is held (frozen where it is), and when it is let go.
    /// </summary>
    internal static class HomeHoldRules
    {
        /// <summary>How long after going Home the focus is looked at: Game Bar hands it back to the game as it closes.</summary>
        internal const int RetakeForMs = 1500;
        internal const int RetakeEveryMs = 150;

        /// <summary>At most this many times: a game that keeps taking the focus back is not fought for the rest of the time.</summary>
        internal const int MaxRetakes = 5;

        /// <summary>Scarlett is in front this long before the game is held, so one that is closing or minimising is through with it.</summary>
        internal const int SettleMs = 400;

        /// <summary>After Scarlett brings another program's window to the front: no game is held for this long.</summary>
        internal const int HandOverMs = 1500;

        /// <summary>
        /// The wait after the screen comes back on: a handheld's built-in controller returns some seconds after a wake,
        /// and the game should see that while it runs.
        /// </summary>
        internal const int AfterScreenOnMs = 10_000;

        /// <summary>
        /// The focus after going Home: asked for again only while a running game or Game Bar has it. Another app in front
        /// is the player's doing, and a game that is starting takes the screen by right.
        /// </summary>
        internal static HomeRetake NextRetake(HomeFront front, long elapsedMs, int retakes, bool gameTakesScreen)
        {
            if (elapsedMs >= RetakeForMs || gameTakesScreen || front == HomeFront.Other) return HomeRetake.Stop;
            if (front is not (HomeFront.Game or HomeFront.GameBar)) return HomeRetake.Wait;
            return retakes < MaxRetakes ? HomeRetake.Retake : HomeRetake.Stop;
        }

        /// <summary>
        /// The game behind Scarlett may be held now. Only with Scarlett's main window really in front: a game frozen while
        /// it still has the focus would leave nobody reading the controller.
        /// </summary>
        /// <param name="pauseOn">Settings → In game → the pause setting, or the game's own choice (BehindScarlettRules.Holds).</param>
        /// <param name="menuOverGame">The in-game menu is open over the game, in Scarlett's window: it has its own freeze.</param>
        /// <param name="gameTakesScreen">A game is starting, or a suspended one is being woken, behind Scarlett's screen.</param>
        /// <param name="asleep">The device is going to sleep, or its screen is off.</param>
        internal static bool MayHold(bool pauseOn, HomeFront front, bool menuOverGame, bool gameTakesScreen, bool asleep, bool desktopMode) =>
            pauseOn && front == HomeFront.Scarlett && !menuOverGame && !gameTakesScreen && !asleep && !desktopMode;

        /// <summary>
        /// A held game stays held. It is let go when it, or any other program, is in front; not for a moment without a
        /// window, for Game Bar or the touch keyboard over Scarlett, or while the focus the game got back is being taken again (<paramref name="retaking"/>).
        /// </summary>
        internal static bool StaysHeld(bool pauseOn, HomeFront front, bool retaking)
        {
            if (!pauseOn || front == HomeFront.Other) return false;
            return front != HomeFront.Game || retaking;
        }
    }

    /// <summary>
    /// The processes whose windows have been in front. Only a game the player was in is held: one still starting behind
    /// Scarlett is left to it, and so is one asked to close (<see cref="Forget"/>), until it is in front again.
    /// </summary>
    internal sealed class SeenInFront
    {
        internal const int Most = 16;
        private readonly List<int> _pids = new();

        internal void Add(int pid)
        {
            _pids.Remove(pid);
            _pids.Add(pid);
            if (_pids.Count > Most) _pids.RemoveAt(0);
        }

        internal bool Contains(int pid) => _pids.Contains(pid);

        internal void Forget(IEnumerable<int> pids)
        {
            foreach (var pid in pids) _pids.Remove(pid);
        }
    }
}
