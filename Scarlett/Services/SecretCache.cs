using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>Where secrets are kept (Windows' Credential Locker). Its calls may take any time to come back.</summary>
    internal interface ISecretVault
    {
        /// <summary>The value, or null when none is stored. Throws when that can't be told.</summary>
        string? Read(string name);

        /// <summary>Stores the value in place of the one before, or removes it (null). Throws when it is refused; the one before then stays.</summary>
        void Write(string name, string? value);
    }

    /// <summary>What is known of a secret. <see cref="NotKnown"/> is not <see cref="None"/>: the vault hasn't said yet, or couldn't.</summary>
    internal enum SecretState { NotKnown, None, Stored }

    internal readonly record struct Secret(SecretState State, string? Value)
    {
        public static Secret Of(string? value) => new(value == null ? SecretState.None : SecretState.Stored, value);
    }

    /// <summary>
    /// The secrets as last read, and the only way to the vault. Right after Windows starts the vault can take over a minute
    /// to answer, so nobody waits in here: every call to it is made on a worker, one at a time and in the order asked, and
    /// the lock is never held during one. <see cref="Ask"/> says what is known now; <see cref="AskAsync"/> waits for the
    /// answer; <see cref="WriteAsync"/> counts at once for whoever asks here, and is taken back when the vault refuses it.
    /// XAML- and WinRT-free, so the tests can hold it.
    /// </summary>
    internal sealed class SecretCache(ISecretVault vault, Action<string> log, long askAgainAfterMs = 10_000)
    {
        /// <summary>A call to the vault that took longer than this is logged.</summary>
        private const long SlowMs = 2_000;

        private sealed class Entry
        {
            /// <summary>What the vault holds, as far as it has said.</summary>
            public Secret Held;
            /// <summary>Written here and not taken by the vault yet, the oldest first. The last one is the value for now.</summary>
            public readonly List<Secret> Writing = new();
            public Task? Reading;
            /// <summary>When the last read failed; it is asked for again after a while, not at every call.</summary>
            public long? FailedAt;
            /// <summary>Somebody was told "not known": they hear when it is.</summary>
            public bool Awaited;

            public Secret Now => Writing.Count > 0 ? Writing[^1] : Held;
        }

        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        private Task _last = Task.CompletedTask;
        private int _writes;

        /// <summary>
        /// A value that somebody was told isn't known is known now, or one written was refused and the one before is back.
        /// Raised on the worker, never for a write that went through.
        /// </summary>
        public event Action<string>? Answered;

        /// <summary>What is known now, without waiting. The first time it asks the vault in the background.</summary>
        public Secret Ask(string name)
        {
            lock (_gate)
            {
                var entry = EntryOf(name);
                if (entry.Now is { State: not SecretState.NotKnown } known) return known;
                entry.Awaited = true;
                Read(name, entry);
                return default;
            }
        }

        /// <summary>Asks the vault in the background, for whoever asks later.</summary>
        public void Preload(string name)
        {
            lock (_gate) if (EntryOf(name) is { Now.State: SecretState.NotKnown } entry) Read(name, entry);
        }

        /// <summary>As <see cref="Ask"/>, once the vault has answered: not known only when it failed or <paramref name="limit"/> went by (null: no limit).</summary>
        public async Task<Secret> AskAsync(string name, TimeSpan? limit)
        {
            Task? reading;
            lock (_gate)
            {
                var entry = EntryOf(name);
                if (entry.Now is { State: not SecretState.NotKnown } known) return known;
                reading = Read(name, entry);
            }
            if (reading != null)
                try { await reading.WaitAsync(limit ?? Timeout.InfiniteTimeSpan).ConfigureAwait(false); }
                catch (TimeoutException) { }
            return Ask(name);
        }

        /// <summary>
        /// Stores the value, or removes it when empty. True once the vault has taken it, false when it refused (the value
        /// before is back then). Never throws.
        /// </summary>
        public Task<bool> WriteAsync(string name, string? value)
        {
            var wanted = Secret.Of(string.IsNullOrWhiteSpace(value) ? null : value.Trim());
            lock (_gate)
            {
                var entry = EntryOf(name);
                entry.Writing.Add(wanted);
                _writes++;
                var written = Next(() => Write(name, entry, wanted));
                return written;
            }
        }

        /// <summary>
        /// Stores the value unless there is one already, which is newer. True once the vault holds one; false when it can't
        /// say whether it does, or refused: the caller keeps its own then.
        /// </summary>
        public async Task<bool> WriteIfNoneAsync(string name, string value) => (await AskAsync(name, null).ConfigureAwait(false)).State switch
        {
            SecretState.Stored => true,
            SecretState.None => await WriteAsync(name, value).ConfigureAwait(false),
            _ => false,
        };

        /// <summary>Waits until what was written is stored, as Scarlett closes: at most <paramref name="limit"/>.</summary>
        public bool Flush(TimeSpan limit)
        {
            Task last;
            lock (_gate)
            {
                if (_writes == 0) return true;
                last = _last;
            }
            if (last.Wait(limit)) return true;
            log("closing before Windows stored the last change");
            return false;
        }

        private Entry EntryOf(string name)
        {
            if (!_entries.TryGetValue(name, out var entry)) _entries[name] = entry = new();
            return entry;
        }

        /// <summary>The read under way, or a new one; null when the last failed a moment ago. Called with the lock.</summary>
        private Task? Read(string name, Entry entry)
        {
            if (entry.Reading != null) return entry.Reading;
            if (entry.FailedAt is long at && Environment.TickCount64 - at < askAgainAfterMs) return null;
            return entry.Reading = Next(() => { ReadNow(name, entry); return true; });
        }

        /// <summary>After the calls asked for before it. Called with the lock.</summary>
        private Task<bool> Next(Func<bool> call)
        {
            var next = _last.ContinueWith(_ => call(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _last = next;
            return next;
        }

        private void ReadNow(string name, Entry entry)
        {
            Secret? read = null;
            string? failure = null;
            long started = Environment.TickCount64;
            try { read = Secret.Of(vault.Read(name)); }
            catch (Exception ex) { failure = $"read {name} failed: 0x{ex.HResult:X8} {ex.Message}"; }
            long took = Environment.TickCount64 - started;
            bool tell = false, again = false;
            lock (_gate)
            {
                entry.Reading = null;
                if (read is { } value)
                {
                    again = entry.FailedAt != null;
                    entry.FailedAt = null;
                    entry.Held = value;
                    (tell, entry.Awaited) = (entry.Awaited, false);
                }
                else entry.FailedAt = Environment.TickCount64;
            }
            if (took > SlowMs) log($"Windows took {took / 1000.0:0.0} s over reading {name}");
            if (failure != null) log(failure);
            else if (again) log($"{name} readable again");
            if (tell) Tell(name);
        }

        private bool Write(string name, Entry entry, Secret wanted)
        {
            string? failure = null;
            long started = Environment.TickCount64;
            try { vault.Write(name, wanted.Value); }
            catch (Exception ex) { failure = $"write {name} failed: 0x{ex.HResult:X8} {ex.Message}"; }
            long took = Environment.TickCount64 - started;
            bool tell;
            lock (_gate)
            {
                var shown = entry.Now;
                entry.Writing.RemoveAt(0); // one at a time and in order: always the oldest
                _writes--;
                if (failure == null)
                {
                    entry.Held = wanted;
                    entry.FailedAt = null;
                    entry.Awaited = false;
                }
                tell = entry.Now != shown;
            }
            if (took > SlowMs) log($"Windows took {took / 1000.0:0.0} s over storing {name}");
            if (failure != null) log(failure);
            if (tell) Tell(name);
            return failure == null;
        }

        private void Tell(string name)
        {
            foreach (var listener in Answered?.GetInvocationList().Cast<Action<string>>() ?? [])
                try { listener(name); }
                catch (Exception ex) { log($"after {name} was answered: {ex.GetType().Name} {ex.Message}"); }
        }
    }
}
