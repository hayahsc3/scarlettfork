using Scarlett.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Windows' vault can take over a minute to answer right after a restart: nobody waits for it, and until it has
    /// answered nobody is signed out, no key is missing and none is replaced.
    /// </summary>
    public sealed class SecretCacheTests
    {
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20), Moment = TimeSpan.FromMilliseconds(50);
        /// <summary>Far below what a caller that waits for the closed vault would take, and enough for a busy test machine.</summary>
        private static readonly TimeSpan AtOnce = TimeSpan.FromSeconds(5);

        /// <summary>Holds every call until <see cref="Open"/>.</summary>
        private sealed class Vault : ISecretVault
        {
            private readonly ManualResetEventSlim _open = new(false);
            public readonly ConcurrentDictionary<string, string> Kept = new();
            public readonly ConcurrentQueue<string> Calls = new();
            public volatile bool FailReads, FailWrites;
            public int Inside;

            public Vault(bool open = false) { if (open) _open.Set(); }
            public void Open() => _open.Set();
            public void Close() => _open.Reset();

            public string? Read(string name)
            {
                Enter("read " + name);
                if (FailReads) throw new InvalidOperationException("the vault failed");
                return Kept.TryGetValue(name, out var value) ? value : null;
            }

            public void Write(string name, string? value)
            {
                Enter($"write {name}={value}");
                if (FailWrites) throw new InvalidOperationException("the vault refused");
                if (value == null) Kept.TryRemove(name, out _);
                else Kept[name] = value;
            }

            private void Enter(string call)
            {
                Interlocked.Increment(ref Inside);
                _open.Wait();
                Calls.Enqueue(call);
            }
        }

        private static SecretCache Cache(Vault vault, long askAgainAfterMs = 10_000) => new(vault, _ => { }, askAgainAfterMs);

        private static T AtOnceIs<T>(Func<T> call)
        {
            var clock = Stopwatch.StartNew();
            T result = call();
            Assert.True(clock.Elapsed < AtOnce, $"waited {clock.Elapsed.TotalSeconds:0.0} s");
            return result;
        }

        private static async Task Until(Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                Assert.True(clock.Elapsed < Soon, "it never happened");
                await Task.Delay(5);
            }
        }

        [Fact]
        public async Task AVaultThatDoesntAnswerIsNotKnownRatherThanNone()
        {
            var vault = new Vault();
            vault.Kept["token"] = "abc";
            var cache = Cache(vault);
            var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            cache.Answered += answered.SetResult;

            Assert.Equal(new Secret(SecretState.NotKnown, null), AtOnceIs(() => cache.Ask("token")));
            await Until(() => vault.Inside == 1);
            Assert.Equal(SecretState.NotKnown, AtOnceIs(() => cache.Ask("token")).State); // also while the read is running

            vault.Open();
            Assert.Equal("token", await answered.Task.WaitAsync(Soon));
            Assert.Equal(new Secret(SecretState.Stored, "abc"), cache.Ask("token"));
            Assert.Equal(["read token"], vault.Calls); // asked once, however often it was wanted
        }

        [Fact]
        public async Task WhatIsKnownIsReadableWhileAnotherReadIsStuck()
        {
            var vault = new Vault(open: true);
            vault.Kept["key"] = "k";
            var cache = Cache(vault);
            Assert.Equal("k", (await cache.AskAsync("key", Soon)).Value);

            vault.Close();
            cache.Ask("token");
            await Until(() => vault.Inside == 2);
            Assert.Equal("k", AtOnceIs(() => cache.Ask("key")).Value);
            vault.Open();
        }

        [Fact]
        public async Task NothingStoredIsAnAnswer()
        {
            var cache = Cache(new Vault(open: true));
            Assert.Equal(new Secret(SecretState.None, null), await cache.AskAsync("token", Soon));
            Assert.Equal(SecretState.None, cache.Ask("token").State);
        }

        [Fact]
        public async Task WorkInTheBackgroundWaitsOnlyAsLongAsItSays()
        {
            var vault = new Vault();
            vault.Kept["token"] = "abc";
            var cache = Cache(vault);
            Assert.Equal(SecretState.NotKnown, (await cache.AskAsync("token", Moment).WaitAsync(Soon)).State);
            var patient = cache.AskAsync("token", null);
            Assert.False(patient.IsCompleted);
            vault.Open();
            Assert.Equal("abc", (await patient.WaitAsync(Soon)).Value);
        }

        [Fact]
        public async Task AWriteCountsAtOnceAndEndsOnceTheVaultHasIt()
        {
            var vault = new Vault();
            var cache = Cache(vault);
            var written = AtOnceIs(() => cache.WriteAsync("key", " new "));
            Assert.Equal(new Secret(SecretState.Stored, "new"), AtOnceIs(() => cache.Ask("key")));
            Assert.False(written.IsCompleted);
            Assert.Empty(vault.Kept);
            vault.Open();
            Assert.True(await written.WaitAsync(Soon));
            Assert.Equal("new", vault.Kept["key"]);
        }

        [Fact]
        public async Task SigningOutCountsAtOnceAndAReadUnderWayDoesntBringTheSignInBack()
        {
            var vault = new Vault();
            vault.Kept["token"] = "abc";
            var cache = Cache(vault);
            cache.Ask("token");
            await Until(() => vault.Inside == 1);
            var removed = cache.WriteAsync("token", null);
            Assert.Equal(SecretState.None, AtOnceIs(() => cache.Ask("token")).State);
            vault.Open();
            Assert.True(await removed.WaitAsync(Soon));
            Assert.Equal(SecretState.None, cache.Ask("token").State);
            Assert.Empty(vault.Kept);
            Assert.Equal(["read token", "write token="], vault.Calls);
        }

        [Fact]
        public async Task ARefusedWriteBringsTheValueBeforeBack()
        {
            var vault = new Vault(open: true);
            vault.Kept["key"] = "old";
            var cache = Cache(vault);
            await cache.AskAsync("key", Soon);
            var told = new ConcurrentQueue<string>();
            cache.Answered += told.Enqueue;
            vault.FailWrites = true;
            Assert.False(await cache.WriteAsync("key", "new").WaitAsync(Soon));
            Assert.Equal("old", cache.Ask("key").Value);
            Assert.Equal(["key"], told);
        }

        [Fact]
        public async Task ARefusedWriteOverAValueNeverReadIsNotKnownAgain()
        {
            var vault = new Vault(open: true) { FailWrites = true };
            vault.Kept["key"] = "old";
            var cache = Cache(vault);
            Assert.False(await cache.WriteAsync("key", "new").WaitAsync(Soon));
            Assert.Equal("old", (await cache.AskAsync("key", Soon)).Value);
        }

        [Fact]
        public async Task TheLastOfSeveralWritesIsTheOneThatStays()
        {
            var vault = new Vault();
            var cache = Cache(vault);
            var all = new List<Task<bool>>();
            for (int i = 0; i < 20; i++) all.Add(cache.WriteAsync("key", i.ToString()));
            Assert.Equal("19", cache.Ask("key").Value);
            vault.Open();
            await Task.WhenAll(all).WaitAsync(Soon);
            Assert.Equal("19", vault.Kept["key"]);
            Assert.Equal("19", cache.Ask("key").Value);
        }

        [Fact]
        public async Task AFailedReadIsNotKnownAndAskedAgainOnlyAfterAWhile()
        {
            var vault = new Vault(open: true) { FailReads = true };
            vault.Kept["token"] = "abc";
            var cache = Cache(vault, askAgainAfterMs: 300);
            Assert.Equal(SecretState.NotKnown, (await cache.AskAsync("token", Soon)).State);
            vault.FailReads = false;
            await Until(() => cache.Ask("token").State == SecretState.Stored);
            Assert.Equal(["read token", "read token"], vault.Calls);
        }

        [Fact]
        public async Task AnOlderKeyNeverReplacesOneTheVaultHasOrMayHave()
        {
            var vault = new Vault();
            vault.Kept["key"] = "newer";
            var cache = Cache(vault);
            var moved = cache.WriteIfNoneAsync("key", "older");
            Assert.False(moved.IsCompleted);
            vault.Open();
            Assert.True(await moved.WaitAsync(Soon));
            Assert.Equal("newer", vault.Kept["key"]);

            vault.FailReads = true;
            vault.Kept["other"] = "newer";
            Assert.False(await cache.WriteIfNoneAsync("other", "older").WaitAsync(Soon)); // the caller keeps its own
            Assert.Equal("newer", vault.Kept["other"]);
            vault.FailReads = false;
            Assert.True(await cache.WriteIfNoneAsync("none", "older").WaitAsync(Soon));
            Assert.Equal("older", vault.Kept["none"]);
        }

        [Fact]
        public async Task OnlyThoseToldNotKnownHearOfTheAnswer()
        {
            var vault = new Vault(open: true);
            vault.Kept["token"] = "abc";
            var cache = Cache(vault);
            var told = new ConcurrentQueue<string>();
            cache.Answered += told.Enqueue;
            cache.Preload("token");
            await cache.AskAsync("token", Soon);
            await cache.WriteAsync("token", "def").WaitAsync(Soon);
            Assert.Empty(told);
        }

        [Fact]
        public async Task ClosingWaitsForWhatWasWrittenButNotForever()
        {
            var vault = new Vault();
            var cache = Cache(vault);
            cache.Ask("token");
            Assert.True(AtOnceIs(() => cache.Flush(Soon))); // a read is nothing to wait for
            var written = cache.WriteAsync("key", "new");
            Assert.False(cache.Flush(Moment));
            vault.Open();
            Assert.True(cache.Flush(Soon));
            Assert.True(await written.WaitAsync(Soon));
            Assert.Equal("new", vault.Kept["key"]);
        }
    }
}
