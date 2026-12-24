using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Whether the player (or sleep) has a download paused, for its installer: a pause can come before the store has
    /// anything to pause, and must hold until there is. Free of WinUI and the stores so it can be tested on its own.
    /// </summary>
    internal sealed class PauseGate
    {
        private static readonly TimeSpan Check = TimeSpan.FromMilliseconds(250);
        private volatile bool _paused;

        public bool Paused => _paused;
        public void Pause() => _paused = true;
        public void Resume() => _paused = false;

        /// <summary>
        /// Returns once it isn't paused; throws when the download is canceled, also meanwhile. Each time it looks,
        /// <paramref name="whilePaused"/> puts back the paused state, which a late report of progress may have replaced.
        /// </summary>
        public async Task WaitAsync(Action whilePaused, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            while (_paused)
            {
                whilePaused();
                await Task.Delay(Check, ct);
            }
        }
    }
}
