using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Scarlett.Models;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Preload game launchers (Settings → Library, Experimental channel): a while after Scarlett starts, and once Home is left
    /// alone, the launchers games go through are started one at a time without their windows, so the first game doesn't wait
    /// for them. Off until turned on; then every installed one, less those the player takes out. Once each time Scarlett
    /// runs: a launcher the player closes stays closed, and none is ever closed from here. On the charger only for now.
    /// Nothing in a launcher is clicked, typed or changed: one that shows a window goes behind Scarlett, and waits to be
    /// opened by hand before it is started ahead again. What may start when is <see cref="PreloadRules"/>'. UI thread.
    /// </summary>
    internal static class PreloadLaunchers
    {
        /// <summary>A launcher Scarlett can start ahead.</summary>
        /// <param name="Id">As saved in the settings.</param>
        /// <param name="Name">Its own name, as it is in every language.</param>
        /// <param name="Processes">Its programs, without ".exe": the first is the launcher itself.</param>
        /// <param name="Exe">Its program, or null when it isn't installed.</param>
        /// <param name="Quiet">The arguments that start it without its window.</param>
        /// <param name="Ready">Why it can't start by itself now (for the log), or null.</param>
        private sealed record Launcher(string Id, string Name, string[] Processes, Func<string?> Exe, string Quiet, Func<string?>? Ready = null);

        private static readonly Launcher[] Known =
        {
            // The switch Scarlett has always used for a download or a change of account (SteamInstaller.StartSteamSilently).
            new("steam", "Steam", new[] { "steam", "steamwebhelper" }, SteamExe, "-silent", SteamReady),
            // Ubisoft documents no quiet start: its own entry in Windows' start-up list is used where there is one (StartUpArguments).
            new("ubisoft", "Ubisoft Connect", new[] { "upc", "UbisoftConnect", "UplayWebCore" }, UbisoftExe, ""),
            // As in its own entry in Windows' start-up list, read on a Legion Go 2 (2026-12-23).
            new("ea", "EA app", new[] { "EADesktop", "EALauncher", "EACefSubProcess" }, () => FromLink("link2ea", "EALauncher.exe"), "-silentOs"),
            // The switches of the next three are what players report (Epic's a guess), not what the makers document. None was seen working by us.
            // Scarlett starts Epic's games through its own downloader where that is installed; the launcher isn't needed then.
            new("epic", "Epic Games Launcher", new[] { "EpicGamesLauncher", "EpicWebHelper" },
                () => Legendary.IsInstalled || Off("Epic") ? null : FromLink("com.epicgames.launcher"), "-silent"),
            // GOG's games start by themselves unless the player has them go through Galaxy.
            new("gog", "GOG Galaxy", new[] { "GalaxyClient", "GalaxyClient Helper" },
                () => !SettingsStore.Data.LaunchGogViaGalaxy || Off("GOG") ? null : FromLink("goggalaxy", "GalaxyClient.exe"), "/launchViaAutoStart"),
            new("battlenet", "Battle.net", new[] { "Battle.net", "Battle.net Launcher" }, () => FromLink("battlenet", "Battle.net.exe"), "--autostarted"),
        };

        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5), TickWaiting = TimeSpan.FromSeconds(20);
        private static DispatcherQueue? _ui;
        private static DispatcherQueueTimer? _timer;
        private static Func<bool> _launching = () => false, _leftAlone = () => false;
        private static bool _ticking, _powerWatched;
        private static long _nextAt;
        private static string? _waiting;
        /// <summary>Launchers started, found running or given up on since Scarlett started.</summary>
        private static readonly HashSet<string> Done = new();

        // The launcher started last, while it is watched.
        private static Launcher? _started;
        private static PreloadWatch? _watch;
        private static long _startedAt;
        private static bool _wasInFront;

        internal static bool Offered => ExperimentalFeatures.IsOn(ExperimentalFeature.PreloadLaunchers);

        /// <param name="launching">A game is on its way.</param>
        /// <param name="leftAlone">Scarlett is in front and nobody pressed anything for <see cref="PreloadRules.Quiet"/>.</param>
        internal static void Start(DispatcherQueue ui, Func<bool> launching, Func<bool> leftAlone)
        {
            if (SafeStart.Active) return;
            _ui = ui;
            _launching = launching;
            _leftAlone = leftAlone;
            Begin();
        }

        // ── Settings ────────────────────────────────────────────────────

        /// <summary>The installed launchers, for their rows.</summary>
        internal static List<(string Id, string Name)> Installed() => Known.Where(l => l.Exe() != null).Select(l => (l.Id, l.Name)).ToList();

        internal static bool IsOn(string id) => !SettingsStore.Data.PreloadLeftOut.Contains(id);

        /// <summary>It opened a window last time and is left alone until the player opened it, or chose it again.</summary>
        internal static bool NeedsYou(string id) => SettingsStore.Data.PreloadNeedsYou.Contains(id);

        /// <summary>Chosen or taken out. The caller saves (SettingsRowsBase.Saved), then calls <see cref="Changed"/>.</summary>
        internal static void Choose(string id, bool on)
        {
            var d = SettingsStore.Data;
            d.PreloadNeedsYou.Remove(id);
            if (on) d.PreloadLeftOut.Remove(id);
            else if (!d.PreloadLeftOut.Contains(id)) d.PreloadLeftOut.Add(id);
            Done.Remove(id);
        }

        /// <summary>The switch or a launcher was changed in Settings.</summary>
        internal static void Changed() => Begin();

        // ── At work ─────────────────────────────────────────────────────

        private static void Begin()
        {
            if (_ui is not { } ui || !Offered || !SettingsStore.Data.PreloadLaunchers) { Stop(); return; }
            _nextAt = Math.Max(_nextAt, Environment.TickCount64 + (long)PreloadRules.First.TotalMilliseconds);
            if (!_powerWatched)
            {
                _powerWatched = true;
                // On battery nothing is looked at: the charger starts it again.
                Windows.System.Power.PowerManager.PowerSupplyStatusChanged += (_, _) => _ui?.TryEnqueue(() =>
                {
                    if (Offered && SettingsStore.Data.PreloadLaunchers && PowerService.Source == PowerSource.Plugged) _timer?.Start();
                });
            }
            if (_timer == null)
            {
                _timer = ui.CreateTimer();
                _timer.Interval = Tick;
                _timer.Tick += (_, _) => Look();
            }
            _timer.Start();
        }

        /// <summary>Nothing left to do, or not now: no timer runs. A launcher just started is still watched.</summary>
        private static void Stop()
        {
            if (_started == null) _timer?.Stop();
        }

        private static async void Look()
        {
            if (_ticking) return;
            _ticking = true;
            try
            {
                if (_started != null) await WatchAsync();
                else await NextAsync();
            }
            catch (Exception ex) { DebugLogger.Log($"[Preload] {ex.Message}"); }
            finally { _ticking = false; }
        }

        private static async Task NextAsync()
        {
            var d = SettingsStore.Data;
            if (!Offered || !d.PreloadLaunchers) { Stop(); return; }
            if (Environment.TickCount64 < _nextAt) return;
            var left = PreloadRules.Chosen(Known.Where(l => !Done.Contains(l.Id)).Select(l => l.Id), d.PreloadLeftOut, Array.Empty<string>());
            if (left.Count == 0) { Stop(); return; }
            var launcher = Known.First(l => l.Id == left[0]);

            // First, as it costs next to nothing: while a game runs no process is looked for.
            bool plugged = PowerService.Source == PowerSource.Plugged;
            string? waits = PreloadRules.WaitsFor(new(plugged, _leftAlone(), Busy(), FreeMemory(),
                QuickResume.HasSuspendedGames ? QuickResume.FreeCommit() - QuickResumeRules.ReserveBytes : null));
            if (_timer != null) _timer.Interval = waits == null ? Tick : TickWaiting;
            if (waits != null)
            {
                if (waits != _waiting) DebugLogger.Log($"[Preload] {launcher.Name} waits for {waits}");
                _waiting = waits;
                if (!plugged) Stop();
                return;
            }
            _waiting = null;

            var (exe, running, notReady) = await Task.Run(() =>
            {
                var path = launcher.Exe();
                bool up = path != null && Running(launcher.Processes);
                return (path, up, path == null || up ? null : launcher.Ready?.Invoke());
            });
            if (exe == null) { Done.Add(launcher.Id); return; }
            if (running)
            {
                // Windows, the player or a game started it: there is nothing to do, and it has been opened since.
                Done.Add(launcher.Id);
                if (d.PreloadNeedsYou.Remove(launcher.Id)) SettingsStore.Save();
                DebugLogger.Log($"[Preload] {launcher.Name} runs already");
                return;
            }
            if (NeedsYou(launcher.Id) || notReady != null)
            {
                Done.Add(launcher.Id);
                DebugLogger.Log($"[Preload] {launcher.Name} isn't started: {notReady ?? "it opened a window last time, and waits to be opened by hand"}");
                return;
            }

            Done.Add(launcher.Id);
            _wasInFront = GameSession.IsForeground(App.MainHwnd);
            string arguments = await Task.Run(() => StartUpArguments(exe)) ?? launcher.Quiet;
            DebugLogger.Log($"[Preload] starting {launcher.Name}{(arguments.Length > 0 ? $" with {arguments}" : ", which has no quiet start that is known")}");
            try
            {
                Process.Start(new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!, WindowStyle = ProcessWindowStyle.Minimized,
                })?.Dispose();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Preload] {launcher.Name} didn't start: {ex.Message}");
                return;
            }
            if (_timer != null) _timer.Interval = Tick;
            _started = launcher;
            _watch = new PreloadWatch();
            _startedAt = Environment.TickCount64;
        }

        /// <summary>The launcher just started: a window goes behind Scarlett, and one that stays means it wants the player.</summary>
        private static async Task WatchAsync()
        {
            if (_started is not { } launcher || _watch is not { } watch) return;
            // A game started meanwhile: the loading screen and the game deal with every window themselves.
            if (_launching() || PowerService.ForegroundGame != null) { EndWatch(); return; }
            var (window, permission) = await Task.Run(() => (WindowOf(launcher.Processes), Running("consent")));
            var at = TimeSpan.FromMilliseconds(Environment.TickCount64 - _startedAt);
            switch (watch.Look(at, window != IntPtr.Zero, permission))
            {
                case PreloadLook.PutBehind:
                    DebugLogger.Log($"[Preload] {launcher.Name} opened a window after {at.TotalSeconds:0} s: put behind Scarlett");
                    PutBehind(window, launcher.Processes);
                    break;
                case PreloadLook.NeedsYou:
                    DebugLogger.Log($"[Preload] {launcher.Name} {(permission ? "had Windows ask for permission" : "keeps its window open")}: not started ahead again until it was opened by hand");
                    if (!NeedsYou(launcher.Id))
                    {
                        SettingsStore.Data.PreloadNeedsYou.Add(launcher.Id);
                        SettingsStore.Save();
                    }
                    EndWatch();
                    break;
                case PreloadLook.Quiet:
                    DebugLogger.Log($"[Preload] {launcher.Name} is up without a window; {FreeMemory() / 1073741824.0:0.0} GB of memory free");
                    EndWatch();
                    break;
            }
        }

        private static void EndWatch()
        {
            _started = null;
            _watch = null;
            _nextAt = Environment.TickCount64 + (long)PreloadRules.Apart.TotalMilliseconds;
        }

        private static bool Busy() => _launching() || PowerService.ForegroundGame != null || SleepCoordinator.Active || DownloadManager.ActiveJobs.Any();

        // ── The launchers ───────────────────────────────────────────────

        private static bool Off(string source) => SettingsStore.Data.DisabledSources.Contains(source);

        /// <summary>
        /// A launcher's program from the kind of link it opens ("battlenet://"), which each registers as it installs, wherever
        /// that is. <paramref name="name"/>: the launcher itself, where a helper beside it opens the links.
        /// </summary>
        private static string? FromLink(string link, string? name = null)
        {
            try
            {
                using var key = Registry.ClassesRoot.OpenSubKey($@"{link}\shell\open\command");
                if (key?.GetValue(null) is not string command || StartUpEntry.Program(command) is not string program) return null;
                var exe = name == null ? program : Path.Combine(Path.GetDirectoryName(program) ?? "", name);
                return File.Exists(exe) ? exe : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Preload] looking for what opens {link} links: {ex.Message}");
                return null;
            }
        }

        private static string? SteamExe() =>
            GameSources.SteamPath() is string steam && SteamInstaller.SteamExe(steam) is string exe && File.Exists(exe) ? exe : null;

        /// <summary>Steam comes up quietly only when it signs in by itself; otherwise its sign-in window would be all there is.</summary>
        private static string? SteamReady() =>
            SteamAccountSwitch.Current() is { Remembered: true } ? null : "Steam doesn't sign in by itself";

        private static string? UbisoftExe()
        {
            string? folder = null;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher");
                folder = key?.GetValue("InstallDir") as string;
            }
            catch (Exception ex) { DebugLogger.Log($"[Preload] looking for Ubisoft Connect: {ex.Message}"); }
            folder ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Ubisoft", "Ubisoft Game Launcher");
            return new[] { "upc.exe", "UbisoftConnect.exe" }.Select(name => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
        }

        /// <summary>
        /// The arguments a launcher gave itself in Windows' start-up list, for its own "start with Windows": the one quiet
        /// start each maker chose. Null when it has no entry there. Only read: the entry is the player's to turn on or off.
        /// </summary>
        private static string? StartUpArguments(string exe)
        {
            const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
            foreach (var (hive, path) in new[] { (Registry.CurrentUser, run), (Registry.LocalMachine, run), (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run") })
            {
                try
                {
                    using var key = hive.OpenSubKey(path);
                    foreach (var name in key?.GetValueNames() ?? Array.Empty<string>())
                        if (key!.GetValue(name) is string command && StartUpEntry.Arguments(command, exe) is string arguments) return arguments;
                }
                catch (Exception ex) { DebugLogger.Log($"[Preload] reading Windows' start-up list: {ex.Message}"); }
            }
            return null;
        }

        // ── Windows ─────────────────────────────────────────────────────

        private static bool Running(params string[] names)
        {
            foreach (var name in names)
            {
                var found = Process.GetProcessesByName(name);
                foreach (var process in found) process.Dispose();
                if (found.Length > 0) return true;
            }
            return false;
        }

        private static HashSet<uint> ProcessIds(string[] names)
        {
            var ids = new HashSet<uint>();
            foreach (var name in names)
                foreach (var process in Process.GetProcessesByName(name))
                    using (process) ids.Add((uint)process.Id);
            return ids;
        }

        /// <summary>A window of the launcher's the player would see, or zero: not minimized, not a tray helper's, not hidden by the launcher itself.</summary>
        private static IntPtr WindowOf(string[] processes)
        {
            var ids = ProcessIds(processes);
            var found = IntPtr.Zero;
            if (ids.Count == 0) return found;
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (!ids.Contains(pid) || !GetWindowRect(hwnd, out var r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 100) return true;
                // Xbox mode cloaks what isn't in front, which doesn't count: that window is real.
                if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && (cloaked & 1 /* by the app itself */) != 0) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>Below everything, and Scarlett in front again if it was when the launcher started and the launcher took that.</summary>
        private static void PutBehind(IntPtr window, string[] processes)
        {
            var front = LaunchMonitor.Foreground;
            GetWindowThreadProcessId(front, out uint pid);
            SetWindowPos(window, new IntPtr(1) /* HWND_BOTTOM */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* no size, no move, no activate */);
            if (_wasInFront && ProcessIds(processes).Contains(pid)) App.ForceForeground();
        }

        /// <summary>Memory not in use (bytes); as good as none when Windows doesn't say.</summary>
        private static long FreeMemory()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? (long)m.ullAvailPhys : 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc each, IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    }
}
