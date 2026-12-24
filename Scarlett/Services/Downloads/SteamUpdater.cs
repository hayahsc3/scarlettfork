using Scarlett.Services.Library;
using Scarlett.Services.Updates;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// An update Steam has noticed, brought forward: the running Steam (started quietly when it is closed) is asked to go on
    /// with it, and then followed as an install is. Steam does the work and keeps its own rules about games being played.
    /// Nothing here restarts Steam, writes a manifest or removes anything. Only for an update the player asked for is Steam
    /// started, or "validate" used when it doesn't begin: that begins at once, but may bring up Steam's window and check every
    /// file first.
    /// </summary>
    internal sealed class SteamUpdater : IInstaller
    {
        /// <summary>How long Steam gets to come up and be reachable, and then to show that it has begun.</summary>
        private static readonly TimeSpan SteamTakes = TimeSpan.FromSeconds(60), BeginsWithin = TimeSpan.FromSeconds(25);

        private readonly SteamInstaller _follow = new();
        private (string User, ulong Instance)? _remote;

        /// <summary>What Steam reads and writes at least in <see cref="BeginsWithin"/> when it is at work.</summary>
        private const long AtWork = 4L << 20;

        /// <summary>Waits until Steam's window may come up: nobody plays, the game is closed and nothing else downloads (<see cref="UpdateInstaller"/>).</summary>
        internal Func<DownloadJob, Action, CancellationToken, Task>? TurnAgain { get; set; }

        public bool CanPause => false;

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            var steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamIsnTInstalled"));
            string appId = job.Item.Id;
            string manifest = SteamInstaller.ReadManifest(appId).Path ?? throw new InvalidOperationException(L10n.Get("SteamRemovedTheInstall"));

            job.State = DownloadState.Starting;
            bool started = !SteamInstaller.SteamRunning();
            if (started && job.Automatic)
            {
                // Closed since it was queued. Steam isn't started for an update nobody asked for.
                job.LeftForLater = true;
                throw new OperationCanceledException();
            }
            job.Message = L10n.Get(started ? "StartingSteamInTheBackground" : "WaitingForSteam");
            report();
            if (started) SteamInstaller.StartSteamSilently(steam);

            string before = Flags(appId, out _);
            await AskAsync(appId, retry: started, ct);
            if (!await BeginsAsync(job, report, appId, before, started ? SteamTakes + BeginsWithin : BeginsWithin, ct))
            {
                if (job.Automatic) throw new InvalidOperationException(L10n.Get("SteamDidntBeginTheUpdate"));
                if (TurnAgain != null) await TurnAgain(job, report, ct);
                DebugLogger.Log($"[SteamUpdate] {appId}: Steam didn't begin; using validate");
                await Windows.System.Launcher.LaunchUriAsync(new Uri("steam://validate/" + appId));
                if (!await BeginsAsync(job, report, appId, before, SteamTakes + BeginsWithin, ct))
                    throw new InvalidOperationException(L10n.Get("SteamDidntBeginTheUpdate"));
            }
            await _follow.FollowUpdateAsync(job, report, steam, appId, manifest, _remote, ct);
        }

        /// <summary>
        /// Asks the running Steam to go on with the update, as Resume in its own list does. Needs Steam signed in in
        /// Scarlett; without it Steam goes on by its own plan. A Steam just started is asked until it can be reached.
        /// </summary>
        private async Task AskAsync(string appId, bool retry, CancellationToken ct)
        {
            var waited = Stopwatch.StartNew();
            while (true)
            {
                if (SteamRemoteClient.Account is not string user) { DebugLogger.Log($"[SteamUpdate] {appId}: no Steam account to ask with"); return; }
                var sessions = await SteamRemoteClient.SessionsAsync(user, ct);
                if (sessions.Value != null && SteamRemoteData.MatchThisPc(sessions.Value, Environment.MachineName).InstanceId is ulong instance)
                {
                    var asked = await SteamRemoteClient.SetUpdateStateAsync(user, instance, appId, resume: true, ct);
                    DebugLogger.Log($"[SteamUpdate] {appId}: asked Steam to go on: {asked.Status}, {asked.Detail}");
                    if (asked.Status == SteamRemoteStatus.Ok) _remote = (user, instance);
                    return;
                }
                if (!retry || sessions.Status == SteamRemoteStatus.NotSignedIn || waited.Elapsed > SteamTakes)
                {
                    DebugLogger.Log($"[SteamUpdate] {appId}: Steam couldn't be asked ({sessions.Status}, {sessions.Detail})");
                    return;
                }
                await Task.Delay(5000, ct);
            }
        }

        /// <summary>
        /// Whether Steam shows that it is at work on the update (or done with it): the game's manifest changes, or it says so
        /// already and Steam is busy with files. The manifest alone can be left saying so with nothing going on, and Steam
        /// doesn't write it while it downloads.
        /// </summary>
        private static async Task<bool> BeginsAsync(DownloadJob job, Action report, string appId, string before, TimeSpan within, CancellationToken ct)
        {
            var waited = Stopwatch.StartNew();
            long traffic = SteamInstaller.SteamTraffic();
            while (true)
            {
                string now = Flags(appId, out int flags);
                if (SteamUpdate.Finished(flags) || SteamUpdate.Working(flags) && now != before) return true;
                if (waited.Elapsed > within) return SteamUpdate.Working(flags) && SteamInstaller.SteamTraffic() - traffic > AtWork;
                job.State = DownloadState.Starting;
                job.Message = L10n.Get("WaitingForSteam");
                report();
                await Task.Delay(1500, ct);
            }
        }

        /// <summary>The manifest's state with its byte counts, to see whether anything has moved.</summary>
        private static string Flags(string appId, out int flags)
        {
            var fields = SteamRemoteData.ManifestFields(SteamInstaller.ReadManifest(appId).Text);
            string Field(string name) => fields.TryGetValue(name, out var value) ? value : "";
            flags = SteamUpdate.Flags(Field("StateFlags"));
            return $"{flags}/{Field("BytesDownloaded")}/{Field("BytesStaged")}/{Field("TargetBuildID")}";
        }

        public void Pause(DownloadJob job) { }
        public void Resume(DownloadJob job) { }

        /// <summary>Asks Steam to leave the update for later. The game stays installed: this is never an uninstall.</summary>
        public void Cancel(DownloadJob job)
        {
            if (_remote is not { } remote) return;
            string appId = job.Item.Id;
            _ = Task.Run(async () =>
            {
                var result = await SteamRemoteClient.SetUpdateStateAsync(remote.User, remote.Instance, appId, resume: false);
                DebugLogger.Log($"[SteamUpdate] {appId}: asked Steam to pause: {result.Status}, {result.Detail}");
            });
        }
    }
}
