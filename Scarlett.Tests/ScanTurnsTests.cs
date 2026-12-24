using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ScanTurnsTests
    {
        private readonly ScanTurns _turns = new();
        private readonly List<TaskCompletionSource> _ends = new();
        private readonly List<TaskCompletionSource> _begun = new();
        private int _running, _count;

        public ScanTurnsTests()
        {
            for (int i = 0; i < 3; i++)
            {
                _begun.Add(new(TaskCreationOptions.RunContinuationsAsynchronously));
                _ends.Add(new(TaskCreationOptions.RunContinuationsAsynchronously));
            }
        }

        private async Task Scan()
        {
            await _turns.WaitAsync();
            try
            {
                Assert.Equal(1, ++_running);
                int me = _count++;
                _begun[me].SetResult();
                await _ends[me].Task;
                _running--;
            }
            finally { _turns.Done(); }
        }

        private static Task Soon(Task task) => task.WaitAsync(TimeSpan.FromSeconds(10));

        /// <summary>A source switched on during a scan: the request was dropped, and its games stayed missing.</summary>
        [Fact]
        public async Task ARequestDuringAScanGetsAScanOfItsOwn()
        {
            var first = _turns.Ask(Scan);
            await Soon(_begun[0].Task);
            var second = _turns.Ask(Scan);
            Assert.NotSame(first, second);
            Assert.Equal(1, _count);

            _ends[0].SetResult();
            await Soon(first);
            await Soon(_begun[1].Task);
            Assert.False(second.IsCompleted);
            _ends[1].SetResult();
            await Soon(second);
            Assert.Equal(2, _count);
        }

        [Fact]
        public async Task SeveralRequestsDuringAScanShareTheNextOne()
        {
            var first = _turns.Ask(Scan);
            await Soon(_begun[0].Task);
            var second = _turns.Ask(Scan);
            Assert.Same(second, _turns.Ask(Scan));
            _ends[0].SetResult();
            _ends[1].SetResult();
            await Soon(Task.WhenAll(first, second));
            Assert.Equal(2, _count);
        }

        [Fact]
        public async Task ARequestAfterwardsScansAgain()
        {
            _ends[0].SetResult();
            _ends[1].SetResult();
            await Soon(_turns.Ask(Scan));
            await Soon(_turns.Ask(Scan));
            Assert.Equal(2, _count);
        }

        [Fact]
        public async Task AFailedScanDoesNotHoldUpTheNext()
        {
            async Task Fails()
            {
                await _turns.WaitAsync();
                try { throw new InvalidOperationException("no"); }
                finally { _turns.Done(); }
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => Soon(_turns.Ask(Fails)));
            _ends[0].SetResult();
            await Soon(_turns.Ask(Scan));
            Assert.Equal(1, _count);
        }
    }
}
