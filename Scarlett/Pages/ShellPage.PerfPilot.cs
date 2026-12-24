using Scarlett.Services;
using Scarlett.Surfaces;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Developer frame-time runs (with LocalState\dev-frame-probe present): writing LocalState\dev-perf-run starts a fixed
    // walk through Home, the tabs, the shelves, panels and the game page, driven through the same controller path as
    // real presses, with each part measured as its own [Frame] segment. It never presses A or anything that launches,
    // installs or changes settings.
    public sealed partial class ShellPage
    {
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _perfWatch;
        private bool _perfRunning;
        /// <summary>The menu's walks change the volume on its slider (LevelWalk): only when the walk's file asks for it.</summary>
        private bool _walkSetsVolume;

        /// <param name="first">The first page: the probe starts (once for the app); a rebuilt page only gives it its context.</param>
        private void StartPerfProbe(bool first)
        {
            Func<string> context = () => $"{ShowingTab.Id}{(_panels.Count > 0 ? " +panel" : "")}{(_gamePage.IsOpen ? " +page" : "")}";
            if (first) FrameProbe.StartIfRequested(context);
            else FrameProbe.UseContext(context);
            if (!FrameProbe.Enabled) return;
            LayoutUpdated += (_, _) => FrameProbe.NoteLayout();
            _perfWatch = DispatcherQueue.CreateTimer();
            _perfWatch.Interval = TimeSpan.FromSeconds(2);
            _perfWatch.Tick += (_, _) =>
            {
                if (_perfRunning) return;
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-perf-run");
                if (!File.Exists(flag)) return;
                // "tabs" in the file: only the tabs, each switch measured on its own. "card": only the menu over Home (the
                // Quick access card), each of its moves measured on its own. "quick": the same card in its own window, as it
                // opens beside a game or over the loading screen (here over Scarlett's window). "cursor": the cursor's walk.
                // With a game in front (the walk's script puts one there first): "gamequick", Quick access over it as a
                // hold opens it; "gamemenu", the in-game menu as the menu button opens it. " volume" after one of the menu's
                // walks: the volume slider is adjusted too (in a virtual machine that can be its host's own volume).
                // "settings": Settings, its categories and their rows.
                string mode;
                try { mode = File.ReadAllText(flag).Trim().ToLowerInvariant(); File.Delete(flag); } catch { return; }
                _walkSetsVolume = mode.EndsWith(" volume", StringComparison.Ordinal);
                if (_walkSetsVolume) mode = mode[..^" volume".Length];
                _ = mode switch { "tabs" => RunTabWalkAsync(), "card" => RunCardWalkAsync(quick: false), "quick" => RunCardWalkAsync(quick: true),
                    "gamequick" => RunCardWalkAsync(quick: true, overGame: true), "gamemenu" => RunGameMenuWalkAsync(),
                    "cursor" => RunCursorWalkAsync(), "settings" => RunSettingsWalkAsync(), _ => RunPerfWalkAsync() };
            };
            _perfWatch.Start();
            Lifetime.Defer(_perfWatch.Stop, "the frame probe's watch");
        }

        private async Task RunPerfWalkAsync()
        {
            // What Scarlett builds ahead while idle (tabs, the menu over Home, Options) is held back during a walk: wait for
            // it first, as a user would have, so the walk measures what they get. At most 60 s.
            // In a VM Windows may not count Scarlett in front, which pauses the warm-up: the walk runs what is left itself,
            // a piece every 50 ms, as the idle timer would.
            _perfWarming = true;
            try
            {
                for (int waited = 0; waited < 60000 && (_warmStep < _views.Length * 2 || _warmMore != null || _warmAgain.Count > 0); waited += 50)
                {
                    WarmNextTab();
                    await Wait(50);
                }
            }
            finally { _perfWarming = false; }
            await Wait(3000); // the menu's own steps run a few frames apart after the shell asked
            _perfRunning = true;
            DebugLogger.Log("[Frame] walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);

                await Seg("home-idle", async () => await Wait(3000));
                await Seg("home-step", async () => { await Press(PadButton.Right, 8, 250); await Press(PadButton.Left, 8, 250); });
                await Seg("home-held", async () => { await Press(PadButton.Right, 10, 95); await Press(PadButton.Left, 10, 95); });

                await Seg("tabs-switch", async () =>
                {
                    for (int i = 0; i < 5; i++) { await Press(PadButton.RB, 1, 900); }
                    ShowTab(_homeSurface);
                    await Wait(900);
                });

                await Seg("library-open", async () => { ShowTab(_librarySurface); await Wait(1500); });
                await Seg("library-held", async () => { await Press(PadButton.Down, 10, 95); await Press(PadButton.Right, 4, 95); await Press(PadButton.Up, 10, 95); });
                await Seg("library-step", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });
                await Seg("library-across", async () => { await Press(PadButton.Right, 5, 250); await Press(PadButton.Left, 5, 250); });
                await Seg("library-rail", async () =>
                {
                    await Press(PadButton.Left, 6, 250); // to the rail
                    await Press(PadButton.Down, 4, 300);
                    await Press(PadButton.Up, 4, 300);
                    await Press(PadButton.Right, 1, 400);
                });
                await Seg("library-back", async () =>
                {
                    // Away and back: what returning to the Library costs once its tab has gone far off.
                    for (int i = 0; i < 3; i++) { await Press(PadButton.LB, 1, 900); await Press(PadButton.RB, 1, 900); }
                });

                if (IsTabVisible(_gamePassSurface))
                {
                    await Seg("gamepass-open", async () => { ShowTab(_gamePassSurface); await Wait(1500); });
                    await Seg("gamepass-shelves", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });
                    await Seg("gamepass-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }
                if (IsTabVisible(_storeSurface))
                {
                    await Seg("store-open", async () => { ShowTab(_storeSurface); await Wait(1500); });
                    await Seg("store-shelves", async () => { await Press(PadButton.Down, 5, 250); await Press(PadButton.Up, 5, 250); });
                    await Seg("store-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }

                ShowTab(_homeSurface);
                await Wait(1000);
                await Seg("menu-home", async () => { await Press(PadButton.View, 1, 600); await Press(PadButton.Down, 4, 150); await Press(PadButton.RB, 1, 400); await Press(PadButton.Down, 3, 150); await Press(PadButton.B, 1, 600); });
                await Seg("panel-options", async () => { await Press(PadButton.Menu, 1, 600); await Press(PadButton.Down, 4, 150); await Press(PadButton.B, 1, 600); });

                if (_homeSurface.Games.Count > 0)
                {
                    var game = _homeSurface.Games[Math.Min(1, _homeSurface.Games.Count - 1)];
                    await Seg("gamepage", async () =>
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            _gamePage.OpenGame(game);
                            await Wait(1500);
                            await Press(PadButton.Down, 1, 300);
                            await Press(PadButton.Right, 3, 200);
                            await Press(PadButton.Up, 1, 300);
                            await Press(PadButton.B, 1, 1000);
                        }
                    });
                }
                ShowTab(_homeSurface);
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] walk end");
            }
        }

        /// <summary>
        /// Three times round the tabs with RB and once back with LB, each switch its own segment named after the tab it
        /// lands on ("to-library 2"), so a slow switch shows which tab it was to and on which visit.
        /// </summary>
        private async Task RunTabWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] tab walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);
                int shown = 0;
                foreach (var tab in _tabs) if (tab.IsVisible(SettingsStore.Data)) shown++;
                for (int round = 1; round <= 4; round++)
                    for (int i = 0; i < shown; i++)
                    {
                        var button = round == 4 ? PadButton.LB : PadButton.RB;
                        string to = ShellTabs.Step(_tabOrder, SettingsStore.Data, ShowingTab.Id, button == PadButton.RB ? 1 : -1);
                        await Seg($"to-{to} {round}", async () => await Press(button, 1, 900));
                        // What the compositor has for each tab's layer once the switch has settled: only the one
                        // showing may be visible.
                        DebugLogger.Log($"[Frame] layers after to-{to} {round}: {string.Join(", ", _tabs.Select((tab, n) => $"{tab.Id} {_viewFades[n].State}"))}; backdrop {_homeBackdropFade?.State}");
                    }
                ShowTab(_homeSurface);
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] tab walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] tab walk end");
            }
        }

        /// <summary>
        /// The card over Home, three times: opened, down and up its Game tab's rows, round its tabs with RB (each switch
        /// its own segment, named after the tab it lands on), over the Command Center tiles, onto the brightness and
        /// volume sliders (<see cref="LevelWalk"/>: the volume is adjusted only when asked for, and put back), and closed.
        /// It presses nothing that starts anything.
        /// </summary>
        /// <param name="quick">The card in its own window (Quick access beside a game), opened over Scarlett's window,
        /// rather than the menu over Home inside it.</param>
        /// <param name="overGame">Quick access over the game in front, opened as a hold opens it (MainWindow's
        /// OpenQuickMenu), Scarlett's window left as it is behind.</param>
        private async Task RunCardWalkAsync(bool quick, bool overGame = false)
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] card walk start");
            try
            {
                if (!overGame)
                {
                    CloseAllPanels();
                    _gamePage.Close();
                    ShowTab(_homeSurface);
                    await Wait(1500);
                }
                for (int round = 1; round <= 3; round++)
                {
                    if (overGame) await Seg($"card-open {round}", async () => await OpenForWalk(quick: true, 900));
                    else if (quick) await Seg($"card-open {round}", async () => await Open(900));
                    else await Seg($"card-open {round}", async () => await Press(PadButton.View, 1, 900));
                    DebugLogger.Log($"[Frame] card-open {round}: {_gameMenu.WalkPresentation}");
                    if (!_gameMenu.IsOpen) break;
                    await Seg($"card-rows {round}", async () => { await Press(PadButton.Down, 5, 160); await Press(PadButton.Up, 5, 160); });
                    await Seg($"card-rows-held {round}", async () => { await Press(PadButton.Down, 6, 95); await Press(PadButton.Up, 6, 95); });
                    // Once round the strip, back to the Game tab. Performance is Command Center on the card.
                    for (int tabs = _gameMenu.WalkTabCount, i = 0; i < tabs; i++)
                    {
                        string to = _gameMenu.WalkNextTab is "performance" ? "command" : _gameMenu.WalkNextTab;
                        await Seg($"card-to-{to} {round}", async () => await Press(PadButton.RB, 1, 700));
                        if (to == "command")
                            await Seg($"card-tiles {round}", async () => { await Press(PadButton.Down, 3, 160); await Press(PadButton.Right, 1, 160); await Press(PadButton.Up, 3, 160); await Press(PadButton.Left, 1, 160); });
                        if (to == "system")
                            await Seg($"card-system-rows {round}", async () => { await Press(PadButton.Down, 4, 160); await Press(PadButton.Up, 4, 160); });
                    }
                    await LevelWalk("card", round);
                    await Seg($"card-idle {round}", async () => await Wait(2500));
                    await Seg($"card-close {round}", async () => await Press(PadButton.B, 1, 900));
                }
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] card walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] card walk end");
            }
        }

        /// <summary>
        /// The in-game menu over the game in front, three times: opened as the menu button opens it (the walk's script has
        /// put the game in front), down and up the Game tab, round its tabs with RB (each switch its own segment, named
        /// after the tab it lands on, and each settings tab's rows), the sliders (<see cref="LevelWalk"/>), and closed with
        /// B. How it was shown is logged after each opening. It presses nothing that starts anything.
        /// </summary>
        private async Task RunGameMenuWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] game menu walk start");
            try
            {
                for (int round = 1; round <= 3; round++)
                {
                    await Seg($"gm-open {round}", async () => await OpenForWalk(quick: false, 1500));
                    DebugLogger.Log($"[Frame] gm-open {round}: {_gameMenu.WalkPresentation}");
                    if (!_gameMenu.OverGame) break;
                    await Seg($"gm-rows {round}", async () => { await Press(PadButton.Down, 4, 160); await Press(PadButton.Up, 4, 160); });
                    await Seg($"gm-rows-held {round}", async () => { await Press(PadButton.Down, 6, 95); await Press(PadButton.Up, 6, 95); });
                    for (int tabs = _gameMenu.WalkTabCount, i = 0; i < tabs; i++)
                    {
                        string to = _gameMenu.WalkNextTab;
                        await Seg($"gm-to-{to} {round}", async () => await Press(PadButton.RB, 1, 900));
                        if (to != "game")
                            await Seg($"gm-{to}-rows {round}", async () => { await Press(PadButton.Down, 4, 160); await Press(PadButton.Up, 4, 160); });
                    }
                    await LevelWalk("gm", round);
                    await Seg($"gm-idle {round}", async () => await Wait(2500));
                    await Seg($"gm-close {round}", async () => await Press(PadButton.B, 1, 1500));
                }
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] game menu walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] game menu walk end");
            }
        }

        /// <summary>
        /// The brightness and volume sliders, from the cursor's place on the Game tab: Left onto them, up and down between
        /// them (ending on the volume), A to hold it, single presses and held ones, A to let go and Right back. The volume
        /// goes away from its nearer end first and as far back, so no press knocks against an end and it ends where it
        /// was; it is put back in any case, to the whole percent the menu knows. Only when asked for (<see cref="_walkSetsVolume"/>): otherwise the slider is held and let go, its level
        /// left alone. The brightness is only moved past, never changed.
        /// </summary>
        private async Task LevelWalk(string prefix, int round)
        {
            var (volume, brightness, muted) = _gameMenu.WalkLevels();
            DebugLogger.Log(FormattableString.Invariant($"[Frame] {prefix}-levels {round}: showing {_gameMenu.WalkLevelsShown}; volume {volume?.ToString() ?? "none"}, brightness {brightness?.ToString() ?? "none"}, muted {muted}"));
            await Seg($"{prefix}-levels-in {round}", async () => await Press(PadButton.Left, 1, 400));
            if (!_gameMenu.WalkOnLevels)
            {
                DebugLogger.Log($"[Frame] {prefix}-levels {round}: Left did not reach the sliders; left out");
                return;
            }
            await Seg($"{prefix}-levels-move {round}", async () => { for (int i = 0; i < 2; i++) { await Press(PadButton.Up, 1, 250); await Press(PadButton.Down, 1, 250); } });
            DebugLogger.Log($"[Frame] {prefix}-levels {round}: on {_gameMenu.WalkLevelsAt}");
            if (volume is double v && _gameMenu.WalkLevelsAt == "Volume")
            {
                var away = v >= 50 ? PadButton.Down : PadButton.Up;
                var back = away == PadButton.Down ? PadButton.Up : PadButton.Down;
                try
                {
                    await Seg($"{prefix}-levels-hold {round}", async () => await Press(PadButton.A, 1, 400));
                    if (_walkSetsVolume)
                    {
                        await Seg($"{prefix}-levels-step {round}", async () => { await Press(away, 3, 250); await Press(back, 3, 250); });
                        await Seg($"{prefix}-levels-held {round}", async () => { await Press(away, 6, 95); await Press(back, 6, 95); });
                    }
                    await Seg($"{prefix}-levels-out {round}", async () => { await Press(PadButton.A, 1, 300); await Press(PadButton.Right, 1, 400); });
                }
                finally { if (_walkSetsVolume) _gameMenu.WalkPutVolumeBack(v); } // a walk that fails half way leaves it as it was too
                await Wait(300);
                DebugLogger.Log(FormattableString.Invariant($"[Frame] {prefix}-levels {round}: volume after {_gameMenu.WalkLevels().Volume?.ToString() ?? "none"} (was {v})"));
            }
            else
            {
                DebugLogger.Log($"[Frame] {prefix}-levels {round}: no volume to adjust; back");
                await Seg($"{prefix}-levels-out {round}", async () => await Press(PadButton.Right, 1, 400));
            }
        }

        /// <summary>
        /// Set by the main window: the menu as the player opens it beside a game, Quick access (true) as a hold opens it
        /// or the in-game menu (false) as the menu button does. For the walks over a game only.
        /// </summary>
        internal static Action<bool>? WalkMenuRequest;

        /// <summary>A menu opened over the game in front through <see cref="WalkMenuRequest"/>, measured as a press is.</summary>
        private async Task OpenForWalk(bool quick, int gapMs)
        {
            if (WalkMenuRequest is not { } open) throw new InvalidOperationException("no menu request from the main window");
            FrameProbe.Mark();
            long t = FrameProbe.Stamp();
            open(quick);
            FrameProbe.AddWorkSince("input", t);
            if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            // The in-game menu is put up after a step off the UI thread (MainWindow.OpenGameMenu): how long until it is.
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int waited = 0; waited < gapMs && !_gameMenu.IsOpen; waited += 5) await Task.Delay(5);
            DebugLogger.Log(FormattableString.Invariant($"[Frame] menu open after {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms ({(_gameMenu.IsOpen ? "open" : "not open")})"));
            await Task.Delay(Math.Max(0, gapMs - (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        }

        /// <summary>
        /// Settings, twice (the second visit has everything compiled): opened, down and up its categories, step by step and
        /// held, then into a few categories and down and up their rows. It never presses A, left or right on a row, so no
        /// setting changes.
        /// </summary>
        private async Task RunSettingsWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] settings walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                ShowTab(_homeSurface);
                await Wait(1500);
                for (int round = 1; round <= 2; round++)
                {
                    await Seg($"settings-open {round}", async () =>
                    {
                        FrameProbe.Mark();
                        long t = FrameProbe.Stamp();
                        OpenSettings();
                        FrameProbe.AddWorkSince("settings:open", t);
                        if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                        await Wait(1200);
                    });
                    await Seg($"settings-rail {round}", async () => { await Press(PadButton.Down, 8, 250); await Press(PadButton.Up, 8, 250); });
                    await Seg($"settings-rail-held {round}", async () => { await Press(PadButton.Down, 10, 95); await Press(PadButton.Up, 12, 95); });
                    for (int category = 0; category < 5 && ActiveSettings != null; category++)
                    {
                        await Press(PadButton.A, 1, 400); // from the categories: into this one's rows
                        await Seg($"settings-rows {round}", async () => { await Press(PadButton.Down, 6, 200); await Press(PadButton.Up, 6, 200); });
                        await Seg($"settings-rows-held {round}", async () => { await Press(PadButton.Down, 8, 95); await Press(PadButton.Up, 8, 95); });
                        await Press(PadButton.B, 1, 300);
                        if (ActiveSettings == null) break;
                        await Press(PadButton.Down, 1, 300);
                    }
                    CloseAllPanels();
                    await Wait(800);
                }
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] settings walk failed: {ex}"); }
            finally
            {
                CloseAllPanels();
                _perfRunning = false;
                DebugLogger.Log("[Frame] settings walk end");
            }
        }

        /// <summary>
        /// A fixed walk of the cursor, to compare two builds move for move: on Home, the Library, Game Pass and the
        /// Store it presses the directions and B in an order that is the same every run (a fixed seed), with the row on a
        /// game and on the Full library tile, and logs where the cursor is after each press as "[Cursor] n tab press ->
        /// where". It never presses A, X, Y, ≡ or View, so nothing opens, launches or closes.
        /// </summary>
        private async Task RunCursorWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Cursor] walk start");
            try
            {
                CloseAllPanels();
                _gamePage.Close();
                uint seed = 20261210;
                int n = 0;
                var buttons = new[] { PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right, PadButton.Up, PadButton.Down, PadButton.Left, PadButton.Right, PadButton.B };
                async Task Step(PadButton b)
                {
                    OnPad(b);
                    await Task.Delay(140);
                    DebugLogger.Log($"[Cursor] {++n} {ShowingTab.Id} {b} -> {CursorForLog()}");
                }
                async Task Wander(int presses)
                {
                    for (int i = 0; i < presses; i++)
                    {
                        seed = seed * 1664525 + 1013904223;
                        await Step(buttons[(int)((seed >> 16) % (uint)buttons.Length)]);
                    }
                }
                async Task Line(PadButton b, int times) { for (int i = 0; i < times; i++) await Step(b); }

                ShowTab(_homeSurface);
                await Wait(1500);
                DebugLogger.Log($"[Cursor] home at {CursorForLog()}");
                // Straight up to the header and along it, then back down, before wandering.
                await Line(PadButton.Up, 4); await Line(PadButton.Left, 3); await Line(PadButton.Right, 3); await Line(PadButton.Down, 4);
                await Wander(90);
                // The same with the row on the Full library tile, its last.
                ShowTab(_homeSurface);
                await Wait(600);
                await Line(PadButton.Down, 3); await Line(PadButton.Right, 30);
                await Line(PadButton.Up, 3); await Line(PadButton.Down, 3);
                await Wander(60);
                ShowTab(_homeSurface);
                await Wait(600);
                await Line(PadButton.Down, 3); await Line(PadButton.Left, 30);

                foreach (var tab in _tabs.Select(entry => entry.Value.Surface).Where(surface => surface != _homeSurface).ToList())
                {
                    if (!IsTabVisible(tab)) continue;
                    for (int round = 0; round < 2; round++)
                    {
                        ShowTab(tab);
                        await Wait(1500);
                        DebugLogger.Log($"[Cursor] {tab.Id} at {CursorForLog()}");
                        await Line(PadButton.Up, 3); await Line(PadButton.Down, 2); await Line(PadButton.Left, 3); await Line(PadButton.Up, 12);
                        await Line(PadButton.Down, 2); await Line(PadButton.Right, 2);
                        await Wander(50);
                    }
                }
                ShowTab(_homeSurface);
            }
            catch (Exception ex) { DebugLogger.Log($"[Cursor] walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Cursor] walk end");
            }
        }

        /// <summary>Where the cursor is, for the walk's log: the frame's region or the tab's, its place, and what the tab has picked.</summary>
        private string CursorForLog()
        {
            var at = _focus.Cursor;
            return $"{(at.InFrame ? "frame:" : "")}{at} pick={ShowingTab.FocusId}";
        }

        private static async Task Seg(string name, Func<Task> body)
        {
            FrameProbe.Segment(name);
            await body();
            FrameProbe.Segment("between");
        }

        private static Task Wait(int ms) => Task.Delay(ms);

        /// <summary>Quick access in its own window over Scarlett's, measured as a press is.</summary>
        private async Task Open(int gapMs)
        {
            FrameProbe.Mark();
            long t = FrameProbe.Stamp();
            OpenQuickMenu(App.MainHwnd, null);
            FrameProbe.AddWorkSince("input", t);
            if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            await Task.Delay(gapMs);
        }

        private async Task Press(PadButton b, int times, int gapMs)
        {
            for (int i = 0; i < times; i++)
            {
                // Never launch anything: A only in a panel, on the game page, or on the menu's sliders (to hold one).
                if (_panels.Count == 0 && !_gamePage.IsOpen && b is PadButton.A && !_gameMenu.WalkOnLevels) return;
                FrameProbe.Mark();
                long t = FrameProbe.Stamp();
                OnPad(b);
                FrameProbe.AddWorkSince("input", t);
                if (t != 0) FrameProbe.AddPressWork(System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                await Task.Delay(gapMs);
            }
        }
    }
}
