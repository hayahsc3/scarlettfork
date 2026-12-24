using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    /// <summary>
    /// Scarlett's end of the Legion helper's pipe (<see cref="LegionHelperProtocol"/>). One connection, kept while Scarlett
    /// runs: a request costs a few milliseconds over it. When the pipe isn't there the helper's scheduled task is started
    /// (the task runs it elevated; a start while it runs is ignored). The pipe must be owned by Administrators or SYSTEM, as
    /// the helper makes it: a pipe of the same name made by an ordinary program is refused, never talked to.
    /// <see cref="Call"/> blocks (up to seconds while the helper starts): never on the UI thread.
    /// </summary>
    internal sealed class LegionHelperClient
    {
        private readonly string _pipeName;
        private readonly string _task;
        private readonly object _connectGate = new();
        private readonly object _writeGate = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _pending = new();
        private readonly LegionHelperBacklog _backlog = new();
        private NamedPipeClientStream? _pipe;
        private StreamWriter? _writer;
        private int _generation;
        private int _nextId;
        /// <summary>No new attempt to start or reach the helper before this (Environment.TickCount64, so setting the clock back doesn't hold it up), after one failed.</summary>
        private long _retryAfter = long.MinValue;

        internal LegionHelperClient(string pipeName, string task)
        {
            _pipeName = pipeName;
            _task = task;
        }

        /// <summary>The helper's version, from its greeting on the last connection.</summary>
        internal int? ServerVersion { get; private set; }

        internal bool Connected => _pipe?.IsConnected == true;

        /// <summary>An "event …" line from the helper, without "event " (on the reading thread).</summary>
        internal event Action<string>? EventLine;

        /// <summary>The connection ended (on the reading thread).</summary>
        internal event Action? Disconnected;

        /// <summary>The helper answers again: a connection was made, or it caught up with requests that had timed out.</summary>
        internal event Action? Answering;

        /// <summary>
        /// Send one request and wait for its answer ("ok …" / "error …"), connecting first if needed. Null when the helper
        /// couldn't be reached or didn't answer in time, or for a poll skipped because an earlier request is still
        /// unanswered (<see cref="LegionHelperBacklog"/>). Polls are waited for 4 s, writes 8 s.
        /// </summary>
        internal string? Call(string command)
        {
            if (!EnsureConnected()) return null;
            switch (_backlog.Decide(command))
            {
                case LegionSendDecision.SkipFirst:
                    DebugLogger.Log($"[Lenovo] helper: '{command}' not sent, {_backlog.Unanswered} earlier request(s) unanswered; polls wait until it answers");
                    return null;
                case LegionSendDecision.Skip:
                    return null;
            }
            int timeoutMs = LegionHelperBacklog.TimeoutFor(command);
            int id = Interlocked.Increment(ref _nextId) % 999_999_999 + 1;
            var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            _backlog.Sent(id);
            try
            {
                lock (_writeGate) _writer!.WriteLine(LegionHelperProtocol.Request(id, command));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or NullReferenceException)
            {
                _pending.TryRemove(id, out _);
                DebugLogger.Log($"[Lenovo] helper: '{command}' not sent ({ex.GetType().Name})");
                Drop(_generation);
                return null;
            }
            if (answer.Task.Wait(timeoutMs)) return answer.Task.Result;
            _pending.TryRemove(id, out _);
            _backlog.TimedOut(id);
            DebugLogger.Log($"[Lenovo] helper: no answer to '{command}' within {timeoutMs} ms");
            return null;
        }

        /// <summary>Connected, or connected now (starting the helper's task if its pipe isn't there). Blocks for seconds at most.</summary>
        internal bool EnsureConnected()
        {
            lock (_connectGate)
            {
                if (_pipe?.IsConnected == true) return true;
                if (Environment.TickCount64 < _retryAfter) return false;
                if (TryConnect(150)) return true;
                if (!StartTask())
                {
                    _retryAfter = Environment.TickCount64 + 10_000;
                    return false;
                }
                long deadline = Environment.TickCount64 + 8_000;
                while (Environment.TickCount64 < deadline)
                    if (TryConnect(500)) return true;
                DebugLogger.Log("[Lenovo] helper: started, but its pipe didn't open within 8 s");
                _retryAfter = Environment.TickCount64 + 10_000;
                return false;
            }
        }

        /// <summary>Close the connection (the helper ends by itself a minute later, or at once on "quit").</summary>
        internal void Close() => Drop(_generation);

        private bool StartTask()
        {
            try
            {
                using var start = Process.Start(new ProcessStartInfo("schtasks.exe", $"/run /tn {_task}")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                });
                if (start == null) { DebugLogger.Log("[Lenovo] helper: schtasks could not be started"); return false; }
                string error = start.StandardError.ReadToEnd().Trim();
                start.WaitForExit(10000);
                if (start.ExitCode == 0) { DebugLogger.Log("[Lenovo] helper: its task was started"); return true; }
                DebugLogger.Log($"[Lenovo] helper: its task didn't start (exit {start.ExitCode}): {error}");
            }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] helper: schtasks failed: {ex.Message}"); }
            return false;
        }

        private bool TryConnect(int timeoutMs)
        {
            var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { pipe.Connect(timeoutMs); }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                if (ex is UnauthorizedAccessException) DebugLogger.Log($"[Lenovo] helper: its pipe refused this account ({ex.Message})");
                return false;
            }
            if (!OwnedByAdministrators(pipe))
            {
                pipe.Dispose();
                _retryAfter = Environment.TickCount64 + 30_000;
                return false;
            }
            var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1024, leaveOpen: true);
            var greeting = reader.ReadLineAsync();
            int? version = greeting.Wait(3000) ? LegionHelperProtocol.GreetingVersion(greeting.Result) : null;
            if (version == null)
            {
                DebugLogger.Log("[Lenovo] helper: no greeting on its pipe");
                reader.Dispose();
                pipe.Dispose();
                return false;
            }
            ServerVersion = version;
            int generation = Interlocked.Increment(ref _generation);
            // Nothing sent on an earlier connection will be answered on this one.
            _backlog.Dropped();
            _writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            _pipe = pipe;
            new Thread(() => Read(reader, generation)) { IsBackground = true, Name = "Legion helper pipe" }.Start();
            DebugLogger.Log($"[Lenovo] helper connected (protocol {version})");
            RaiseAnswering();
            return true;
        }

        /// <summary>
        /// The helper makes its pipe owned by Administrators; an ordinary program can't. So a pipe of that name owned by
        /// anyone else isn't the helper.
        /// </summary>
        private static bool OwnedByAdministrators(NamedPipeClientStream pipe)
        {
            try
            {
                var owner = pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                if (owner != null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
                    return true;
                DebugLogger.Log($"[Lenovo] helper: a pipe named like the helper's is owned by {owner?.Value ?? "nobody"}, not Administrators: not used");
            }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] helper: its pipe's owner not readable ({ex.GetType().Name} {ex.Message}): not used"); }
            return false;
        }

        private void Read(StreamReader reader, int generation)
        {
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    if (LegionHelperProtocol.ParseEvent(line) != null) { EventLine?.Invoke(line["event ".Length..]); continue; }
                    if (LegionHelperProtocol.ParseReply(line) is not { } reply) continue;
                    // A late answer too: the helper is alive, and everything sent before it is settled.
                    bool caughtUp = generation == Volatile.Read(ref _generation) && _backlog.Answered(reply.Id);
                    if (_pending.TryRemove(reply.Id, out var waiting)) waiting.TrySetResult(reply.Answer);
                    if (caughtUp)
                    {
                        DebugLogger.Log("[Lenovo] helper: answering again (caught up with requests that had timed out)");
                        RaiseAnswering();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] helper pipe: {ex.GetType().Name} {ex.Message}"); }
            reader.Dispose();
            if (Drop(generation))
            {
                DebugLogger.Log("[Lenovo] helper disconnected");
                Disconnected?.Invoke();
            }
        }

        private void RaiseAnswering()
        {
            try { Answering?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Lenovo] helper answering: {ex.GetType().Name} {ex.Message}"); }
        }

        /// <summary>Close the connection of this generation, if it is still the current one. True when it was.</summary>
        private bool Drop(int generation)
        {
            NamedPipeClientStream? pipe;
            lock (_writeGate)
            {
                if (generation != _generation || _pipe == null) return false;
                pipe = _pipe;
                _pipe = null;
                _writer = null;
            }
            try { pipe.Dispose(); } catch { }
            _backlog.Dropped();
            foreach (var id in _pending.Keys)
                if (_pending.TryRemove(id, out var waiting)) waiting.TrySetResult(null);
            return true;
        }
    }
}
