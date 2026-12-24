using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// While Scarlett owns the power button, Windows is told to do nothing on a press, and keeps being told so when Scarlett
    /// is gone: ended as a whole in Task Manager, uninstalled, or cut off with the power. This keeps a Windows task
    /// (<see cref="PowerButtonGuardTask"/>) registered and waiting for exactly as long as the plans are changed; it puts the
    /// originals back when the daemon is no longer there to. Only the daemon arms it. No administrator rights: the task is
    /// this user's own. When it can't be set up the button is taken all the same, as before it existed, and the daemon's
    /// recheck tries again, after a few failures less often (<see cref="PowerButtonGuardTask.TriesNow"/>).
    /// </summary>
    internal sealed class PowerButtonGuard : IPowerButtonGuard
    {
        private static readonly TimeSpan ArmLimit = TimeSpan.FromSeconds(4), DisarmLimit = TimeSpan.FromMilliseconds(1500), ConnectLimit = TimeSpan.FromSeconds(2), DismissLimit = TimeSpan.FromMilliseconds(500);
        /// <summary>The daemon rechecks the plans every minute; other plan changes in between don't ask Windows about the task again.</summary>
        private const long CheckAgainMs = 50_000;
        private const int CreateOrUpdate = 6, InteractiveToken = 3, TaskRunning = 4, PipeInstances = 8;

        private readonly string _task, _pipe;
        private readonly Func<IReadOnlyDictionary<Guid, ButtonAction>?> _hibernate;
        private readonly object _gate = new();
        private readonly List<NamedPipeServerStream> _watchers = new(); // connected ones; its own lock
        private CancellationTokenSource? _listening;
        private volatile TaskCompletionSource? _connected;
        private string? _armed, _lastFailure;
        private long _checkedAt;
        // Tries to arm that failed in a row, and when the last one did. Only used by Arm's caller, the daemon's loop.
        private int _failures;
        private long _failedAt;

        /// <param name="hibernate">The hibernate timeouts' originals while the Hibernate setting has changed them: they go back the same way.</param>
        public PowerButtonGuard(string aumid, Func<IReadOnlyDictionary<Guid, ButtonAction>?> hibernate)
        {
            _task = PowerButtonGuardTask.Name(aumid);
            _pipe = PowerButtonGuardTask.PipeName(_task, Process.GetCurrentProcess().SessionId);
            _hibernate = hibernate;
        }

        public void Arm(IReadOnlyDictionary<Guid, ButtonAction> originals, Guid? active)
        {
            if (!PowerButtonGuardTask.TriesNow(_failures, Environment.TickCount64 - _failedAt)) return;
            var copy = originals.ToDictionary(p => p.Key, p => p.Value);
            bool armed = Bounded("setting up", ArmLimit, () =>
            {
                string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
                var hibernate = _hibernate();
                string xml = PowerButtonGuardTask.Xml(sid, PowerButtonGuardTask.Command(_task, _pipe,
                    PowerButtonGuardTask.Restores(copy, hibernate, active)));
                // The active plan only decides the order: another one becoming active is no reason to start over.
                string same = string.Join('\n', PowerButtonGuardTask.Restores(copy, hibernate, null));
                if (same == _armed)
                {
                    if (Environment.TickCount64 - _checkedAt < CheckAgainMs) return;
                    if (IsWaiting()) { _checkedAt = Environment.TickCount64; return; }
                    PowerButtonLog.Log("the guard task is gone or not waiting; starting it again");
                }
                Listen();
                Dismiss(); // one that still waits with the old values
                var connected = _connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Folder().RegisterTask(_task, xml, CreateOrUpdate, null, null, InteractiveToken, null).Run(null);
                bool waiting = connected.Task.Wait(ConnectLimit);
                _armed = waiting ? same : null; // otherwise the next recheck tries again; the task is there for the next sign-in
                _checkedAt = Environment.TickCount64;
                if (!waiting) throw new TimeoutException("the task was registered but didn't start waiting");
                _lastFailure = null;
                PowerButtonLog.Log($"guard task '{_task}' is waiting");
            });
            _failures = armed ? 0 : _failures + 1;
            if (!armed) _failedAt = Environment.TickCount64;
        }

        public void Disarm() => Bounded("removing", DisarmLimit, () =>
        {
            if (_listening == null) return; // never armed by this process
            Dismiss();
            _listening.Cancel();
            _listening = null;
            _armed = null;
            Delete(_task);
            PowerButtonLog.Log("guard task removed");
        });

        /// <summary>For Scarlett itself, when it gave the button back in a daemon's place and starts no other: whatever task is left goes.</summary>
        public static void Remove(string aumid)
        {
            try { Task.Run(() => Delete(PowerButtonGuardTask.Name(aumid))).Wait(DisarmLimit); }
            catch (Exception ex) { PowerButtonLog.Log($"removing the guard task failed: {(ex.InnerException ?? ex).Message}"); }
        }

        /// <summary>On a pool thread, one at a time, waited for at most <paramref name="limit"/>: Windows' task service may not answer. False when it failed or took longer.</summary>
        private bool Bounded(string what, TimeSpan limit, Action action)
        {
            try
            {
                var work = Task.Run(() =>
                {
                    if (!Monitor.TryEnter(_gate, limit)) throw new TimeoutException("the last change is still under way");
                    try { action(); }
                    finally { Monitor.Exit(_gate); }
                });
                if (work.Wait(limit)) return true;
                Failed("Windows' task service didn't answer in time");
            }
            catch (Exception ex) { Failed((ex as AggregateException)?.InnerException?.Message ?? ex.Message); }
            return false;

            void Failed(string why)
            {
                // Tried again and again: said once.
                if (why != _lastFailure) PowerButtonLog.Log($"{what} the guard task failed: {why}");
                _lastFailure = why;
            }
        }

        // ── The pipe ──────────────────────────────────────────────────────

        /// <summary>
        /// Two places are always open: a task that found none would take the daemon for gone and give the button back.
        /// </summary>
        private void Listen()
        {
            if (_listening != null) return;
            _listening = new CancellationTokenSource();
            for (int i = 0; i < 2; i++) _ = ServeAsync(NewPipe(), _listening.Token);
        }

        // Two-way only so that a read here ends when the other side goes; nothing is ever sent to the daemon.
        private NamedPipeServerStream NewPipe() =>
            new(_pipe, PipeDirection.InOut, PipeInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken stop)
        {
            try
            {
                while (true)
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    var connected = pipe;
                    pipe = NewPipe();
                    lock (_watchers) _watchers.Add(connected);
                    _ = HoldAsync(connected);
                    _connected?.TrySetResult();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { PowerButtonLog.Log($"the guard's pipe stopped: {ex.Message}"); }
            finally { pipe.Dispose(); }
        }

        /// <summary>Kept open while the other side is there.</summary>
        private async Task HoldAsync(NamedPipeServerStream pipe)
        {
            var one = new byte[1];
            try { while (await pipe.ReadAsync(one).ConfigureAwait(false) > 0) { } }
            catch { }
            lock (_watchers) _watchers.Remove(pipe);
            pipe.Dispose();
        }

        /// <summary>Tell a waiting task there is nothing to put back: it ends without touching the plans.</summary>
        private void Dismiss()
        {
            NamedPipeServerStream[] waiting;
            lock (_watchers) waiting = _watchers.ToArray();
            foreach (var pipe in waiting)
            {
                // Read before this process may end, but never waited on for long: anyone may have opened the pipe.
                try
                {
                    Task.Run(() =>
                    {
                        pipe.Write(Encoding.ASCII.GetBytes(PowerButtonGuardTask.Done + "\r\n"));
                        pipe.WaitForPipeDrain();
                    }).Wait(DismissLimit);
                }
                catch (AggregateException) { } // already gone
            }
        }

        // ── Windows' task service ─────────────────────────────────────────

        private static dynamic Folder()
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            return service.GetFolder("\\");
        }

        private bool IsWaiting()
        {
            try { return (int)Folder().GetTask(_task).State == TaskRunning; }
            catch (FileNotFoundException) { return false; }
        }

        private static void Delete(string task)
        {
            try { Folder().DeleteTask(task, 0); }
            catch (FileNotFoundException) { }
        }
    }
}
