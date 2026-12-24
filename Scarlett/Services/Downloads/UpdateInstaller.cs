using Scarlett.Models;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// An update of an installed game: the store's own way of doing it, kept back until the game is closed. A game that runs,
    /// is suspended in Quick Resume or is just starting is never updated. While the game is open the other downloads go on, and
    /// the update then waits its turn in the queue. While any game is starting it keeps its place there, and what comes after
    /// it waits too. The launch looks at <see cref="DownloadJob.Begun"/>
    /// the other way round, so the two never overlap (both decide on the UI thread).
    /// </summary>
    internal sealed class UpdateInstaller : IInstaller
    {
        /// <summary>A launch cancelled on the loading screen may still go through, so one counts for a while after it was seen.</summary>
        private static readonly TimeSpan LaunchCounts = TimeSpan.FromSeconds(60);
        private static DateTime? _launchCancelled;

        private readonly Game _game;
        private readonly IInstaller _inner;
        private DateTime? _launchSeen;
        private bool _paused;
        /// <summary>The store's own part has started. <see cref="DownloadJob.Begun"/> is let go again while that waits its turn.</summary>
        private bool _running;

        public UpdateInstaller(Game game, IInstaller inner)
        {
            _game = game;
            _inner = inner;
            if (inner is SteamUpdater steam) steam.TurnAgain = (job, report, ct) => TakeTurnAsync(job, report, nobodyPlays: true, ct);
        }

        /// <summary>The player left a loading screen; the game may come up all the same.</summary>
        internal static void LaunchCancelled() => _launchCancelled = DateTime.UtcNow;

        public bool CanPause => _inner.CanPause;

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            await TakeTurnAsync(job, report, nobodyPlays: false, ct);
            _running = true;
            await _inner.RunAsync(job, report, ct);
        }

        /// <summary>
        /// Waits until the game is closed and nothing else downloads, then takes the turn (<see cref="DownloadJob.Begun"/>).
        /// Ends the update when the game has been uninstalled meanwhile.
        /// </summary>
        /// <param name="nobodyPlays">No other game may be played either: the store's window may come up.</param>
        private async Task TakeTurnAsync(DownloadJob job, Action report, bool nobodyPlays, CancellationToken ct)
        {
            job.Begun = false;
            job.State = DownloadState.Starting; // its place in the queue is taken while the processes are looked through
            job.Message = null;
            bool said = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                bool open = Open();
                if (!open)
                {
                    var (installed, files) = await Task.Run(() => (Installed(_game), FilesInUse(_game)), ct);
                    ct.ThrowIfCancellationRequested(); // cancelled while they were looked through
                    if (!installed)
                    {
                        DebugLogger.Log($"[Updates] {job.Title} isn't installed any more: not updated");
                        throw new OperationCanceledException();
                    }
                    open = Open() || files;
                }
                string? other = (nobodyPlays || job.Automatic) && !open ? PowerService.ForegroundGame?.Name : null;
                // From here to the store's first step nothing is awaited: no launch and no other download comes between.
                if (!open && other == null && !_paused && !Launching() && Uninstaller.Uninstalling == null && DownloadManager.MayBegin(job)) break;
                if (_paused) job.State = DownloadState.Paused;
                else if (open || other != null)
                {
                    if (!said) { said = true; DebugLogger.Log($"[Updates] {job.Title} waits for {(open ? "the game" : "another game")} to close"); }
                    job.WaitingFor = other ?? _game.Name;
                    job.WaitingForSuspended = open && QuickResume.IsSuspended(_game.Key);
                    job.State = DownloadState.WaitingForGame;
                }
                else
                {
                    job.WaitingFor = null;
                    job.State = DownloadState.Queued;
                }
                report();
                await Task.Delay(open || other != null ? 5000 : 2000, ct);
            }
            job.WaitingFor = null;
            job.WaitingForSuspended = false;
            job.Begun = true;
            job.State = DownloadState.Starting; // the slot is its own before the store has done anything
        }

        /// <summary>Still installed. Only Epic's downloader would install a game again that is gone; the others find no update.</summary>
        private static bool Installed(Game game) =>
            game.Source != GameSource.Epic || LegendaryInstallCheck.IsInstalled(Legendary.ReadInstalledJson(), game.SourceId, System.IO.Directory.Exists);

        /// <summary>The game is running or suspended: known without looking through the processes.</summary>
        private bool Open() => PowerService.ForegroundGame?.Key == _game.Key || QuickResume.IsSuspended(_game.Key);

        /// <summary>A game is starting (this one, for all that is known here).</summary>
        private bool Launching()
        {
            if (SteamInstaller.GameLaunching?.Invoke() == true) _launchSeen = DateTime.UtcNow;
            return Lately(_launchSeen) || Lately(_launchCancelled);

            static bool Lately(DateTime? at) => at is { } seen && (DateTime.UtcNow - seen).Duration() < LaunchCounts;
        }

        /// <summary>
        /// Something of the game's still runs. Epic's downloader swaps the files itself, so there anything started from the
        /// game's folder counts; the other stores look after that on their own.
        /// </summary>
        private static bool FilesInUse(Game game) =>
            game.Source == GameSource.Epic ? PowerService.GameProcessIds(game).Any() : PowerService.IsGameRunning(game);

        public void Pause(DownloadJob job)
        {
            _paused = true;
            if (_running) _inner.Pause(job);
        }

        public void Resume(DownloadJob job)
        {
            _paused = false;
            if (_running) _inner.Resume(job);
        }

        public void Cancel(DownloadJob job) { if (_running) _inner.Cancel(job); }
    }
}
