using Scarlett.Services.Downloads;
using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class PauseGateTests
    {
        [Fact]
        public async Task APauseBeforeTheStoreHasStartedHoldsUntilResumed()
        {
            var gate = new PauseGate();
            await gate.WaitAsync(() => throw new InvalidOperationException("not paused"), CancellationToken.None);

            gate.Pause();
            int told = 0;
            var waiting = gate.WaitAsync(() => told++, CancellationToken.None);
            Assert.False(waiting.IsCompleted);
            Assert.Equal(1, told);

            gate.Resume();
            await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [Fact]
        public async Task CancelEndsTheWaitAndAnAlreadyCanceledDownloadDoesNotGoOn()
        {
            var gate = new PauseGate();
            gate.Pause();
            using var cancel = new CancellationTokenSource();
            var waiting = gate.WaitAsync(() => { }, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

            gate.Resume();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.WaitAsync(() => { }, cancel.Token));
        }
    }
}
