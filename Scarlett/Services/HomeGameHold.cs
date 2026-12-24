using Microsoft.UI.Dispatching;
using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// A game left running behind Scarlett must not take the controller's presses meant for Scarlett. Two parts:
    ///   - After going Home over a running game (<see cref="WatchFocus"/>) the focus is looked at for a moment and asked
    ///     for again if the game or Game Bar has it: Game Bar's Home button brings Scarlett up while Game Bar closes,
    ///     which can hand the focus back to the game under Scarlett's window.
    ///   - While Scarlett is in front the game is held, with the in-game menu's freeze (GameSession.TryFreezeWindow): it
    ///     stays in memory, is not in Quick Resume, and goes on where it was. The focus alone does not stop every game:
    ///     Steam reads the controller in the background and can pass it on. It follows the menu's pause setting, or the
    ///     game's own choice (≡ Options → When Scarlett is open, BehindScarlett), and a game Quick Resume can't freeze
    ///     (anti-cheat) keeps running.
    /// The game is let go before anything brings it to the front, closes it or suspends it, when another program is in
    /// front, and when the screen goes off, so sleep finds it as it always did. Windows lets it go if Scarlett ends.
    /// The rules are in <see cref="HomeHoldRules"/>. The UI thread, except where noted.
    /// </summary>
    internal static class HomeGameHold
    {
        private sealed record Held(Game Game, IntPtr Window, int Pid, IDisposable Freeze)
        {
            public string Key => Game.Key;
            public string Name => Game.Name;
        }

        private static readonly object Lock = new();
        private static readonly SeenInFront Seen = new(); // under Lock
        private static Held? _held;                       // under Lock
        private static int _attempt;                      // under Lock: a hold being prepared is dropped once this moves on
        private static string? _triedKey;                 // under Lock: tried since Scarlett came in front; not again until it does

        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _settle;
        private static DispatcherQueueTimer? _focus;
        private static Func<bool>? _menuOverGame, _gameStarting;
        private static long _focusSince;
        private static int _retakes;
        private static volatile bool _focusCancelled;
        private static volatile bool _screenOff;
        private static long _notBefore;
        private static int _blocks;

        /// <param name="menuOverGame">The in-game menu is open over a game.</param>
        /// <param name="gameStarting">A game is starting (the loading screen, or a launch under way).</param>
        internal static void Start(DispatcherQueue ui, Func<bool> menuOverGame, Func<bool> gameStarting)
        {
            if (_ui != null) return;
            _menuOverGame = menuOverGame;
            _gameStarting = gameStarting;
            _settle = ui.CreateTimer();
            _settle.IsRepeating = false;
            _settle.Tick += (timer, args) =>
            {
                timer.Stop();
                _ = HoldAsync();
            };
            _focus = ui.CreateTimer();
            _focus.Interval = TimeSpan.FromMilliseconds(HomeHoldRules.RetakeEveryMs);
            _focus.IsRepeating = true;
            _focus.Tick += (_, _) => CheckFocus();
            _ui = ui;
            ForegroundMonitor.Changed += Look;
            PowerService.Changed += LookSoon; // the game was recognised, or another is the one running
            SettingsStore.Changed += LookSoon;
            OverlayService.DisplayChanged += OnDisplay;
            Look();
        }

        internal static void Stop()
        {
            if (_ui == null) return;
            ForegroundMonitor.Changed -= Look;
            PowerService.Changed -= LookSoon;
            SettingsStore.Changed -= LookSoon;
            OverlayService.DisplayChanged -= OnDisplay;
            _settle?.Stop();
            _focus?.Stop();
            _ui = null;
            Release("Scarlett is closing");
        }

        /// <summary>
        /// Who is in front, or something the hold depends on, may have changed: a held game is let go if it is due, or a
        /// game to hold gets its moment (<see cref="HomeHoldRules.SettleMs"/>).
        /// </summary>
        internal static void Look()
        {
            // Scarlett's window is being minimised and restored for its frame pace: who is in front says nothing then.
            if (_ui == null || ForegroundMonitor.Holding) return;
            var front = Front(out int pid);
            if (front is HomeFront.Game or HomeFront.Other)
                lock (Lock) Seen.Add(pid);
            Held? held;
            lock (Lock)
            {
                held = _held;
                // Scarlett is no longer what is in front: the next time it is, the game gets another try.
                if (front is HomeFront.Game or HomeFront.Other) { _triedKey = null; _attempt++; }
            }
            if (held != null)
            {
                _settle?.Stop();
                bool pauseOn = BehindScarlett.Holds(held.Game);
                if (HomeHoldRules.StaysHeld(pauseOn, front, retaking: _focus?.IsRunning == true)) return;
                Release(!pauseOn ? "the settings let it run now" : front == HomeFront.Game ? "it is in front" : "another program is in front");
                if (!pauseOn) lock (Lock) _triedKey = null; // turned on again, still in Scarlett: held again
                return;
            }
            if (Candidate(front) == null) { _settle?.Stop(); return; }
            if (_settle is not { IsRunning: false } settle) return;
            settle.Interval = TimeSpan.FromMilliseconds(Math.Max(HomeHoldRules.SettleMs, Interlocked.Read(ref _notBefore) - Environment.TickCount64));
            settle.Start();
        }

        /// <summary><see cref="Look"/>, from any thread.</summary>
        private static void LookSoon() => _ui?.TryEnqueue(Look);

        private static HomeFront Front(out int pid)
        {
            var window = LaunchMonitor.Foreground;
            pid = 0;
            if (window == IntPtr.Zero) return HomeFront.None;
            if (window == App.MainHwnd) return HomeFront.Scarlett;
            pid = DesktopControlsService.WindowProcessId(window);
            if (pid == 0) return HomeFront.None; // it just went
            if (pid == Environment.ProcessId) return HomeFront.ScarlettOther;
            int held;
            lock (Lock) held = _held?.Pid ?? 0;
            if (pid == held || PowerService.IsRunningGameProcess(pid)) return HomeFront.Game;
            var process = ProcessName(pid);
            if (WidgetPress.IsGameBar(process)) return HomeFront.GameBar;
            return MenuFrontRules.LookUnder(process, ClassName(window)) ? HomeFront.Passing : HomeFront.Other;
        }

        private static string? ProcessName(int pid)
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                return process.ProcessName;
            }
            catch { return null; } // ended meanwhile, or protected: not Game Bar
        }

        private static string ClassName(IntPtr window)
        {
            var name = new StringBuilder(64);
            return GetClassName(window, name, name.Capacity) > 0 ? name.ToString() : "";
        }

        private static bool GameTakesScreen => Volatile.Read(ref _blocks) > 0 || _gameStarting?.Invoke() == true;

        /// <summary>The game to hold now, or null: nothing runs, it was tried already, or it isn't the moment (<see cref="HomeHoldRules.MayHold"/>).</summary>
        private static Game? Candidate(HomeFront front)
        {
            if (PowerService.ForegroundGame is not { IsApp: false } game || QuickResume.IsSuspended(game.Key)) return null;
            lock (Lock) if (_triedKey == game.Key) return null;
            return HomeHoldRules.MayHold(BehindScarlett.Holds(game), front, _menuOverGame?.Invoke() == true, GameTakesScreen,
                asleep: _screenOff || Sleep.SleepCoordinator.Active, DesktopMode.Active) ? game : null;
        }

        private static async Task HoldAsync()
        {
            try
            {
                if (_ui == null || ForegroundMonitor.Holding || Candidate(Front(out _)) is not { } game) return;
                if (Interlocked.Read(ref _notBefore) > Environment.TickCount64) { Look(); return; } // the screen went off, or another window was brought up, meanwhile
                int attempt;
                lock (Lock) { attempt = ++_attempt; _triedKey = game.Key; }
                var (window, why) = await Task.Run(() => Prepare(game));
                if (_ui == null) return;
                if (window == IntPtr.Zero)
                {
                    DebugLogger.Log($"[HomeHold] {game.Name} keeps running behind Scarlett: {why}");
                    return;
                }
                lock (Lock)
                {
                    if (attempt != _attempt) return; // let go, closed or in front meanwhile
                    _triedKey = null;
                }
                // Asked again: preparing took a moment. If it is no longer the time, whatever ends that looks again.
                if (Candidate(Front(out _))?.Key != game.Key) return;
                bool held;
                lock (Lock)
                {
                    if (attempt != _attempt || _held != null) return;
                    _triedKey = game.Key;
                    GetWindowThreadProcessId(window, out uint pid);
                    var freeze = GameSession.TryFreezeWindow(window);
                    held = freeze != null;
                    if (freeze != null) _held = new Held(game, window, (int)pid, freeze);
                }
                DebugLogger.Log(held ? $"[HomeHold] holding {game.Name} while Scarlett is in front" : $"[HomeHold] {game.Name} could not be held: it keeps running behind Scarlett");
            }
            catch (Exception ex) { DebugLogger.Log($"[HomeHold] holding the game failed: {ex.Message}"); }
        }

        /// <summary>The window of the game to freeze, or why there is none. A pool thread: it reads the game's folder and processes.</summary>
        private static (IntPtr Window, string Why) Prepare(Game game)
        {
            if (QuickResume.Blocker(game) is { } blocker) return (IntPtr.Zero, blocker);
            var window = GameSession.MainWindow(game);
            if (window == IntPtr.Zero) return (IntPtr.Zero, "it has no window");
            GetWindowThreadProcessId(window, out uint pid);
            lock (Lock)
                if (!Seen.Contains((int)pid)) return (IntPtr.Zero, "it has not been in front, or was asked to close");
            // A window kept always on top would stay over Scarlett once frozen: it drops that first, as for Quick Resume.
            if ((GetWindowLong(window, -20 /*GWL_EXSTYLE*/) & 0x8 /*WS_EX_TOPMOST*/) != 0)
            {
                SetWindowPos(window, (IntPtr)(-2) /*HWND_NOTOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000 /*NOSIZE|NOMOVE|NOACTIVATE|ASYNCWINDOWPOS*/);
                Thread.Sleep(150);
            }
            return (window, "");
        }

        // ── Letting go: any thread ───────────────────────────────────────

        /// <summary>Let the held game go on, if one is held, and drop a hold being prepared.</summary>
        internal static void Release(string why)
        {
            Held? held;
            lock (Lock)
            {
                held = _held;
                _held = null;
                _attempt++;
                held?.Freeze.Dispose();
            }
            if (held != null) DebugLogger.Log($"[HomeHold] let {held.Name} go: {why}");
        }

        /// <summary>
        /// A window of another program is about to be brought to the front: Scarlett means to leave the screen to it, so the
        /// focus is no longer asked for, and the game goes on first if the window is its own. A game held for a while may
        /// need a moment before its window takes the screen, so it is asked once more if Scarlett is still in front then.
        /// </summary>
        internal static void BeforeBringingToFront(IntPtr window)
        {
            GetWindowThreadProcessId(window, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;
            _focusCancelled = true;
            // A game not held yet: not frozen on its way to the front either. Scarlett can still read as in front for a moment.
            Interlocked.Exchange(ref _notBefore, Math.Max(Interlocked.Read(ref _notBefore), Environment.TickCount64 + HomeHoldRules.HandOverMs));
            lock (Lock)
            {
                _attempt++;
                if (_held == null || _held.Pid != (int)pid) return;
            }
            Release("back to it");
            _ = Task.Delay(400).ContinueWith(_ =>
            {
                if (IsWindow(window) && GameSession.IsForeground(App.MainHwnd)) LaunchMonitor.BringToFront(window);
            }, TaskScheduler.Default);
        }

        /// <summary>The game is asked to close, or ended: it goes on, and isn't held again until it has been in front again.</summary>
        internal static void LeaveClosing(IReadOnlySet<int> pids)
        {
            bool release;
            lock (Lock)
            {
                Seen.Forget(pids);
                release = _held != null && pids.Contains(_held.Pid);
                if (!release) _attempt++;
            }
            if (release) Release("it is closing");
        }

        /// <summary>This game is about to be started, suspended or woken: not held any more.</summary>
        internal static void ReleaseGame(string key, string why)
        {
            lock (Lock)
                if (_held != null && _held.Key != key) return;
            Release(why);
        }

        /// <summary>The held game's window (Windows may have put a "Not responding" stand-in in its place), or zero.</summary>
        internal static IntPtr WindowOf(string key)
        {
            lock (Lock) return _held is { } held && held.Key == key && IsWindow(held.Window) ? held.Window : IntPtr.Zero;
        }

        /// <summary>No game is held until this is disposed: a suspended one is being woken behind Scarlett's screen.</summary>
        internal static IDisposable Block()
        {
            Interlocked.Increment(ref _blocks);
            return new Unblock();
        }

        private sealed class Unblock : IDisposable
        {
            private int _done;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _done, 1) != 0) return;
                Interlocked.Decrement(ref _blocks);
                LookSoon();
            }
        }

        /// <summary>
        /// The screen went off (sleep, or Windows' own timer): the game goes on, and Windows' standby finds it as it always
        /// has. Back on, it is only held again once a controller that left for the sleep has had time to return.
        /// </summary>
        private static void OnDisplay(bool on)
        {
            if (on)
            {
                if (!_screenOff) return;
                Interlocked.Exchange(ref _notBefore, Environment.TickCount64 + HomeHoldRules.AfterScreenOnMs);
                _screenOff = false;
                // Looked at once that time is over: nothing else may happen in Scarlett until then.
                _ = Task.Delay(HomeHoldRules.AfterScreenOnMs).ContinueWith(_ => LookSoon(), TaskScheduler.Default);
                return;
            }
            _screenOff = true;
            Release("the screen went off");
            lock (Lock) _triedKey = null;
        }

        // ── The focus after going Home ───────────────────────────────────

        /// <summary>
        /// Scarlett was just brought to the front to show Home (or another tab): if a game runs, the focus is looked at for
        /// <see cref="HomeHoldRules.RetakeForMs"/> and asked for again while the game or Game Bar has it.
        /// </summary>
        internal static void WatchFocus()
        {
            if (_ui == null || _focus == null || PowerService.ForegroundGame == null || DesktopMode.Active) return;
            _focusCancelled = false;
            _focusSince = Environment.TickCount64;
            _retakes = 0;
            _focus.Start();
        }

        private static void CheckFocus()
        {
            if (_ui == null) return;
            if (!_focusCancelled && ForegroundMonitor.Holding) return; // Scarlett's own minimise and restore
            var front = Front(out int pid);
            var next = _focusCancelled || DesktopMode.Active ? HomeRetake.Stop
                : HomeHoldRules.NextRetake(front, Environment.TickCount64 - _focusSince, _retakes, GameTakesScreen);
            if (next == HomeRetake.Wait) return;
            if (next == HomeRetake.Retake)
            {
                _retakes++;
                // Asked for plainly first: TakeForeground taps Alt to be allowed the focus, and that tap reaches the game.
                LaunchMonitor.BringToFront(App.MainHwnd);
                bool taken = GameSession.IsForeground(App.MainHwnd) || App.TakeForeground(App.MainHwnd, App.KeepOnTop);
                DebugLogger.Log($"[HomeHold] {front} (pid {pid}) had the focus {Environment.TickCount64 - _focusSince} ms after going to Scarlett; taken back: {taken}");
                return;
            }
            _focus?.Stop();
            if (front is HomeFront.Game or HomeFront.GameBar && !_focusCancelled)
                DebugLogger.Log($"[HomeHold] {front} (pid {pid}) keeps the focus after {_retakes} tries");
            Look(); // a held game that kept the focus after all is let go
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
