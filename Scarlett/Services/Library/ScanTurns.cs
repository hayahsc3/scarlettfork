using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// One library scan at a time. A scan asked for while one runs may be about something that one has already passed (a
    /// source just turned on, a download just finished), so it runs after it; everyone who asks meanwhile shares that one.
    /// </summary>
    internal sealed class ScanTurns
    {
        private readonly SemaphoreSlim _turn = new(1, 1);
        private Task? _waiting;

        /// <summary>
        /// A scan that starts after this call; completes when it has ended. <paramref name="scan"/> begins with
        /// <see cref="WaitAsync"/> and ends with <see cref="Done"/>.
        /// </summary>
        public Task Ask(Func<Task> scan)
        {
            lock (_turn) return _waiting ??= Run(scan);
        }

        private static async Task Run(Func<Task> scan)
        {
            await Task.Yield(); // so that Ask has kept this task before the scan's turn clears it
            await scan();
        }

        /// <summary>Waits for the scan before to end. From here on a new request needs a scan of its own.</summary>
        public async Task WaitAsync()
        {
            await _turn.WaitAsync();
            lock (_turn) _waiting = null;
        }

        public void Done() => _turn.Release();
    }
}
