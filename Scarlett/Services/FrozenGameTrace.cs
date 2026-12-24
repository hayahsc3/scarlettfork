using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Diagnostic for games that end while frozen by Quick Resume (Forza Horizon 6 after a long sleep). A frozen game
    /// can't run code, unless a thread starts in it after the freeze (the freeze only stops threads that exist at that
    /// moment) or something resumes it. This watches each frozen process: its threads (new ones, ones not suspended)
    /// and its CPU time, which can only grow if code ran. Quiet unless something changes; a summary at wake, screen on,
    /// resume and exit.
    /// </summary>
    internal static class FrozenGameTrace
    {
        private sealed class Watch
        {
            public required string Name;
            public required HashSet<int> Known;          // thread ids seen so far
            public required HashSet<int> AtFreeze;       // thread ids when frozen
            public HashSet<int> Running = new();         // threads last seen not suspended
            public long CpuAtFreeze, Cpu, CpuUnlogged;   // 100 ns units
            public DateTime LastCpuLog;
            public List<(long Base, long End, string Name)>? Modules;
        }

        private static readonly Dictionary<int, Watch> _watches = new();
        private static readonly object _lock = new();
        private static readonly FrozenLookPace _pace = new();
        private static readonly TimeSpan CpuLogEvery = TimeSpan.FromSeconds(60);

        /// <summary>Right after the freeze: remember each process's threads and CPU time.</summary>
        public static void Started(SuspendedGame entry)
        {
            _pace.Happened(Environment.TickCount64);
            lock (_lock)
            {
                using var system = new Processes(entry.Pids.Where(pid => !_watches.ContainsKey(pid)));
                WatchNew(entry, "frozen", system);
            }
        }

        /// <summary>Start watching the processes of a frozen game that aren't watched yet. Under <see cref="_lock"/>.</summary>
        private static void WatchNew(SuspendedGame entry, string how, Processes system)
        {
            foreach (var pid in entry.Pids)
            {
                if (_watches.ContainsKey(pid)) continue;
                var threads = Threads(system, pid);
                if (threads == null) continue;
                long cpu = Cpu(pid) ?? 0;
                var ids = threads.Select(t => t.Id).ToHashSet();
                var running = threads.Where(t => !t.Suspended).ToList();
                _watches[pid] = new Watch { Name = entry.Name, Known = new(ids), AtFreeze = ids, Running = running.Select(t => t.Id).ToHashSet(), CpuAtFreeze = cpu, Cpu = cpu, LastCpuLog = DateTime.UtcNow };
                DebugLogger.Log($"[FrozenTrace] {entry.Name} pid {pid} {how}: {threads.Count} threads, {threads.Count - running.Count} suspended{RunningText(running)}");
            }
        }

        /// <summary>Look at every frozen game, if it is time to. With a reason (wake, screen on), always look and log a summary.</summary>
        public static void CheckAll(IEnumerable<SuspendedGame> games, string? reason = null)
        {
            var list = games.ToList();
            if (list.Count == 0) return;
            if (reason != null) _pace.Happened(Environment.TickCount64);
            if (!_pace.Due(Environment.TickCount64)) return;
            Task.Run(() =>
            {
                lock (_lock)
                {
                    using var system = new Processes(list.SelectMany(g => g.Pids));
                    foreach (var game in list)
                    {
                        // Frozen before this Scarlett started (an update, a restart): watched from now on.
                        try { WatchNew(game, "found frozen", system); }
                        catch (Exception ex) { DebugLogger.Log($"[FrozenTrace] watching {game.Name} failed: {ex.Message}"); }
                        foreach (var pid in game.Pids)
                            try { Check(pid, reason, system); }
                            catch (Exception ex) { DebugLogger.Log($"[FrozenTrace] check of pid {pid} failed: {ex.Message}"); }
                    }
                }
            });
        }

        /// <summary>Scarlett unfroze the game (resume or close): what happened while it was frozen.</summary>
        public static void Stopped(SuspendedGame entry, string how)
        {
            lock (_lock)
            {
                using var system = new Processes(entry.Pids.Where(_watches.ContainsKey));
                foreach (var pid in entry.Pids)
                {
                    if (!_watches.TryGetValue(pid, out var w)) continue;
                    Check(pid, null, system);
                    DebugLogger.Log($"[FrozenTrace] {w.Name} pid {pid} {how}: CPU while frozen {Ms(w.Cpu - w.CpuAtFreeze)}, {w.Known.Count - w.AtFreeze.Count} threads started while frozen");
                    _watches.Remove(pid);
                }
            }
        }

        /// <summary>The process has ended (its handle has an exit code): when, and whether it ran code first.</summary>
        public static string Ended(int pid, IntPtr handle)
        {
            string at = GetProcessTimes(handle, out _, out long exited, out long kernel, out long user) && exited != 0
                ? DateTime.FromFileTime(exited).ToString("HH:mm:ss.fff") : "?";
            lock (_lock)
            {
                if (!_watches.Remove(pid, out var w)) return $"at {at}";
                long cpu = kernel + user;
                return $"at {at}; CPU while frozen {Ms(cpu - w.CpuAtFreeze)} ({Ms(cpu - w.Cpu)} since Scarlett last looked), "
                     + $"{w.Known.Count - w.AtFreeze.Count} threads started while frozen";
            }
        }

        private static void Check(int pid, string? reason, Processes system)
        {
            if (!_watches.TryGetValue(pid, out var w)) return;
            var threads = Threads(system, pid);
            long? cpuNow = Cpu(pid);
            if (threads == null || cpuNow == null) return; // ended: Ended() reports it

            var fresh = threads.Where(t => !w.Known.Contains(t.Id)).ToList();
            var running = threads.Where(t => !t.Suspended).ToList();
            var runningIds = running.Select(t => t.Id).ToHashSet();
            long cpuDelta = cpuNow.Value - w.Cpu;
            w.Cpu = cpuNow.Value;
            w.CpuUnlogged += cpuDelta;

            foreach (var t in fresh)
            {
                w.Known.Add(t.Id);
                DebugLogger.Log($"[FrozenTrace] {w.Name} pid {pid}: new thread {t.Id} started {t.Started} from {Module(pid, w, t.StartAddress)}, {(t.Suspended ? "suspended" : t.State)}, CPU {t.Cpu}");
            }

            bool runningChanged = !runningIds.SetEquals(w.Running);
            if (fresh.Count > 0 || runningChanged || cpuDelta > 0) _pace.Happened(Environment.TickCount64);
            w.Running = runningIds;
            bool cpuDue = w.CpuUnlogged > 0 && DateTime.UtcNow - w.LastCpuLog >= CpuLogEvery;
            if (reason == null && fresh.Count == 0 && !runningChanged && !cpuDue) return;

            int gone = w.Known.Count(id => !threads.Any(t => t.Id == id));
            DebugLogger.Log($"[FrozenTrace] {w.Name} pid {pid}{(reason != null ? $" ({reason})" : "")}: {threads.Count} threads, "
                + $"{threads.Count - running.Count} suspended{RunningText(running)}, CPU +{Ms(w.CpuUnlogged)} since last report "
                + $"({Ms(w.Cpu - w.CpuAtFreeze)} since freeze), {w.Known.Count - w.AtFreeze.Count} started and {gone} ended since freeze");
            w.CpuUnlogged = 0;
            w.LastCpuLog = DateTime.UtcNow;
        }

        private static string RunningText(List<ThreadInfo> running) =>
            running.Count == 0 ? "" : $", not suspended: {string.Join(", ", running.Take(8).Select(t => $"{t.Id} {t.State}"))}{(running.Count > 8 ? "…" : "")}";

        private static string Ms(long ticks) => $"{ticks / 10_000} ms";

        private readonly record struct ThreadInfo(int Id, bool Suspended, string State, IntPtr StartAddress, string Started, string Cpu);

        /// <summary>
        /// The processes asked for, all from one look at the system. Asking for a process by its id costs a look at every
        /// process and thread there is, each time (12 ms on a Legion Go 2): with a few games frozen, one per process every
        /// three seconds was a steady 3–4 % of a core.
        /// </summary>
        private sealed class Processes : IDisposable
        {
            private readonly Dictionary<int, Process> _byId = new();

            public Processes(IEnumerable<int> pids)
            {
                var wanted = pids.ToHashSet();
                if (wanted.Count == 0) return;
                Process[] all;
                try { all = Process.GetProcesses(); }
                catch (Exception ex) { DebugLogger.Log($"[FrozenTrace] could not list the processes: {ex.Message}"); return; }
                foreach (var p in all)
                    if (!wanted.Contains(p.Id) || !_byId.TryAdd(p.Id, p)) p.Dispose();
            }

            public Process? this[int pid] => _byId.GetValueOrDefault(pid);

            public void Dispose()
            {
                foreach (var p in _byId.Values) p.Dispose();
            }
        }

        /// <summary>The process's threads, or null if it is gone. Needs no handle to the process.</summary>
        private static List<ThreadInfo>? Threads(Processes system, int pid)
        {
            try
            {
                if (system[pid] is not { } p) return null;
                var list = new List<ThreadInfo>();
                foreach (ProcessThread t in p.Threads)
                {
                    using (t)
                    {
                        bool suspended = false;
                        string state;
                        try
                        {
                            state = t.ThreadState.ToString();
                            if (t.ThreadState == System.Diagnostics.ThreadState.Wait)
                            {
                                suspended = t.WaitReason == ThreadWaitReason.Suspended;
                                state = $"Wait/{t.WaitReason}";
                            }
                        }
                        catch { state = "?"; }
                        IntPtr start = IntPtr.Zero;
                        string started = "?", cpu = "?";
                        try { start = t.StartAddress; } catch { }
                        try { started = t.StartTime.ToString("HH:mm:ss.fff"); } catch { }
                        try { cpu = $"{(long)t.TotalProcessorTime.TotalMilliseconds} ms"; } catch { }
                        list.Add(new ThreadInfo(t.Id, suspended, state, start, started, cpu));
                    }
                }
                return list.Count > 0 ? list : null;
            }
            catch { return null; }
        }

        /// <summary>Total CPU time (kernel + user, 100 ns units), or null if the process has ended.</summary>
        private static long? Cpu(int pid)
        {
            var h = OpenProcess(0x1000 /*PROCESS_QUERY_LIMITED_INFORMATION*/, false, (uint)pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                if (GetExitCodeProcess(h, out uint code) && code != 259 /*STILL_ACTIVE*/) return null;
                return GetProcessTimes(h, out _, out _, out long kernel, out long user) ? kernel + user : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Which module a thread started in (module+offset), best effort.</summary>
        private static string Module(int pid, Watch w, IntPtr address)
        {
            if (address == IntPtr.Zero) return "?";
            if (w.Modules == null)
            {
                w.Modules = new();
                try
                {
                    using var p = Process.GetProcessById(pid);
                    foreach (ProcessModule m in p.Modules)
                        using (m) w.Modules.Add((m.BaseAddress.ToInt64(), m.BaseAddress.ToInt64() + m.ModuleMemorySize, m.ModuleName));
                }
                catch (Exception ex) { DebugLogger.Log($"[FrozenTrace] could not list pid {pid}'s modules: {ex.Message}"); }
            }
            long a = address.ToInt64();
            foreach (var (b, e, n) in w.Modules)
                if (a >= b && a < e) return $"{n}+0x{a - b:X}";
            return $"0x{a:X}";
        }

        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
    }
}
