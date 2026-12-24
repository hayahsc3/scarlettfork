using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Store.Preview.InstallControl;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Xbox / Game Pass / Microsoft Store games, installed through Windows' own Store install API
    /// (the same service the Xbox app uses), with progress reported back to Scarlett.
    /// A bundle (e.g. "Minecraft: Java &amp; Bedrock Edition") has no package of its own: its games are installed one by one.
    /// </summary>
    /// <param name="updateFamily">Set for an update: the installed game's package family, which Windows is asked to update.</param>
    internal sealed class XboxInstaller(string? updateFamily = null) : IInstaller
    {
        /// <summary>The install in Windows' queue; null before it is there, and between the games of a bundle.</summary>
        private AppInstallItem? _item;
        private readonly PauseGate _pause = new();
        /// <summary>Windows has said the item is paused since the last <see cref="Pause"/>.</summary>
        private bool _pauseSeen;
        private DateTime _resumedAt;

        /// <summary>How long after resuming Windows may still say paused: taken for a pause, that would start the next download too.</summary>
        private static readonly TimeSpan ResumeTakes = TimeSpan.FromSeconds(10);

        public bool CanPause => true;

        /// <summary>How long an install may wait in Windows' queue while another item there has failed.</summary>
        private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(45);

        /// <summary>How long an update may wait in Windows' queue before the downloads behind it go on. Windows keeps it.</summary>
        private static readonly TimeSpan UpdateWaits = TimeSpan.FromMinutes(10);

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            job.State = DownloadState.Starting;
            job.Message = L10n.Get("ContactingTheMicrosoftStore");
            report();
            if (updateFamily != null)
            {
                await UpdateAsync(updateFamily, job, report, ct);
                return;
            }

            List<(string Id, string Title)>? parts = null;
            try { parts = await StoreCatalog.BundleContentsAsync(job.Item.Id); }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] bundle lookup for {job.Item.Id} failed: {ex.Message}"); }

            if (parts == null)
            {
                await InstallAsync(job.Item.Id, null, 0, 1, job, report, ct);
                return;
            }

            DebugLogger.Log($"[Xbox] {job.Item.Id} is a bundle: {string.Join(", ", parts.Select(p => $"{p.Id} {p.Title}"))}");
            if (parts.Count == 0) throw new InvalidOperationException(L10n.Get("ThisBundleHasNothingWindowsCanInstall"));
            int installed = 0;
            var refused = new List<string>();
            for (int i = 0; i < parts.Count; i++)
            {
                var (id, title) = parts[i];
                if (await InstallAsync(id, $"{title} ({i + 1} of {parts.Count})", i, parts.Count, job, report, ct, skipIfRefused: true)) installed++;
                else refused.Add(title);
            }
            if (installed == 0) throw new InvalidOperationException(L10n.Get("StoreWonTInstallThisBundlesGames"));
            if (refused.Count > 0) DebugLogger.Log($"[Xbox] bundle {job.Item.Id}: not installed (not allowed): {string.Join(", ", refused)}");
        }

        /// <summary>Installs one product. Returns false if Windows won't allow it and <paramref name="skipIfRefused"/> is set.</summary>
        private async Task<bool> InstallAsync(string productId, string? label, int index, int count, DownloadJob job, Action report,
            CancellationToken ct, bool skipIfRefused = false)
        {
            var manager = new AppInstallManager();
            bool allowed;
            try { allowed = await manager.GetIsAppAllowedToInstallAsync(productId); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] {productId} install check failed: 0x{ex.HResult:X8} {ex.Message}");
                allowed = false;
            }
            if (!allowed)
            {
                if (skipIfRefused) return false;
                throw new InvalidOperationException(L10n.Get("StoreWonTInstallThisGame"));
            }

            // Paused before there was anything for Windows to pause.
            await _pause.WaitAsync(() => job.State = DownloadState.Paused, ct);
            var options = new AppInstallOptions { CompletedInstallToastNotificationMode = AppInstallationToastNotificationMode.NoToast };
            var items = await manager.StartProductInstallAsync(productId, "", "Scarlett", "", options);
            _item = items.FirstOrDefault() ?? throw new InvalidOperationException(L10n.Get("TheStoreDidnTStartTheInstall"));
            DebugLogger.Log($"[Xbox] install started: {_item.ProductId} {_item.PackageFamilyName} ({items.Count} items)");
            // Canceled or paused while Windows was being asked.
            if (ct.IsCancellationRequested) { _item.Cancel(); ct.ThrowIfCancellationRequested(); }
            if (_pause.Paused) PauseItem();
            await FollowAsync(manager, _item, productId, label, index, count, job, report, ct);
            return true;
        }

        /// <summary>
        /// Updates an installed game: the update Windows already has in its queue is set going, else Windows is asked for
        /// one. Nothing there means there is none left to do. Windows is never told to close the game for it.
        /// </summary>
        private async Task UpdateAsync(string family, DownloadJob job, Action report, CancellationToken ct)
        {
            var manager = new AppInstallManager();
            _item = manager.AppInstallItems.FirstOrDefault(i => i.InstallType == AppInstallType.Update
                && i.PackageFamilyName.Equals(family, StringComparison.OrdinalIgnoreCase)
                && i.GetCurrentStatus().InstallState is not (AppInstallState.Completed or AppInstallState.Canceled));
            if (_item != null)
            {
                DebugLogger.Log($"[Xbox] update of {family}: Windows has it queued ({_item.GetCurrentStatus().InstallState})");
                if (_item.GetCurrentStatus().InstallState is AppInstallState.Error or AppInstallState.Pending or AppInstallState.Paused
                    or AppInstallState.PausedLowBattery or AppInstallState.PausedWiFiRequired or AppInstallState.PausedWiFiRecommended)
                {
                    _resumedAt = DateTime.UtcNow;
                    _item.Restart();
                }
            }
            else
            {
                _item = await manager.UpdateAppByPackageFamilyNameAsync(family);
                DebugLogger.Log(_item == null ? $"[Xbox] update of {family}: Windows has none" : $"[Xbox] update of {family} started");
                if (_item == null) return;
            }
            if (ct.IsCancellationRequested) { _item.Cancel(); ct.ThrowIfCancellationRequested(); }
            if (_pause.Paused) PauseItem();
            await FollowAsync(manager, _item, family, null, 0, 1, job, report, ct);
        }

        /// <summary>Follows an item of Windows' queue until it is installed; throws when it fails or is cancelled.</summary>
        private async Task FollowAsync(AppInstallManager manager, AppInstallItem item, string productId, string? label, int index, int count,
            DownloadJob job, Action report, CancellationToken ct)
        {
            var lastBytes = 0UL;
            var lastTime = DateTime.UtcNow;
            var waitingSince = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var s = item.GetCurrentStatus();
                job.BytesDone = (long)s.BytesDownloaded;
                job.BytesTotal = (long)s.DownloadSizeInBytes;
                job.BytesKind = "xbox download bytes";
                job.Progress = (index + s.PercentComplete / 100.0) / count;
                var now = DateTime.UtcNow;
                if ((now - lastTime).TotalSeconds >= 1)
                {
                    job.BytesPerSecond = (s.BytesDownloaded - lastBytes) / (now - lastTime).TotalSeconds;
                    lastBytes = s.BytesDownloaded;
                    lastTime = now;
                }
                if (s.InstallState != AppInstallState.Pending) waitingSince = now;
                if (_pause.Paused && s.InstallState is AppInstallState.Pending or AppInstallState.Starting or AppInstallState.AcquiringLicense
                    or AppInstallState.Downloading or AppInstallState.ReadyToDownload)
                {
                    if (_pauseSeen) _pause.Resume(); // it was paused, and set going again from the Xbox app
                    else
                    {
                        PauseItem(); // not taken yet
                        job.State = DownloadState.Paused;
                        waitingSince = now;
                        report();
                        await Task.Delay(1000, ct);
                        continue;
                    }
                }
                switch (s.InstallState)
                {
                    case AppInstallState.Completed:
                        _item = null;
                        DebugLogger.Log($"[Xbox] installed {productId}");
                        return;
                    case AppInstallState.Canceled:
                        throw new OperationCanceledException();
                    // Set going again just now: Windows still shows how it ended before.
                    case AppInstallState.Error when updateFamily != null && now - _resumedAt < ResumeTakes:
                        job.State = DownloadState.Starting;
                        break;
                    case AppInstallState.Error:
                        int? error = s.ErrorCode?.HResult;
                        if (!DownloadFailures.IsDiskFull(error)) throw new InvalidOperationException(StoreError(error));
                        // The Store passes Windows' own "disk full" through; the drive it installs to isn't known here,
                        // so only the size it reported is given.
                        DebugLogger.Log($"[Xbox] {productId}: not enough disk space (0x{error:X8}, download {s.DownloadSizeInBytes} bytes)");
                        throw new InstallFailedException(DownloadFailure.DiskSpace,
                            DownloadFailures.DiskSpace(s.DownloadSizeInBytes > 0 ? (double)s.DownloadSizeInBytes : null, null));
                    case AppInstallState.Paused or AppInstallState.PausedLowBattery or AppInstallState.PausedWiFiRequired or AppInstallState.PausedWiFiRecommended:
                        _pauseSeen = true;
                        if (_pause.Paused || now - _resumedAt > ResumeTakes) job.State = DownloadState.Paused;
                        break;
                    case AppInstallState.Installing or AppInstallState.RestoringData:
                        job.State = DownloadState.Installing;
                        break;
                    case AppInstallState.Downloading:
                        job.State = DownloadState.Downloading;
                        break;
                    default:
                        job.State = DownloadState.Starting;
                        job.Message = s.InstallState == AppInstallState.AcquiringLicense ? L10n.Get("GettingTheLicense")
                            : label != null ? L10n.Format("Starting0", label) : L10n.Get("StartingEllipsis");
                        // Waiting in the queue while something else there failed (usually a Windows component the game
                        // needs, which the Store installs first): say so instead of showing "Starting…" forever.
                        // An update of an installed game needs nothing else first, so there it only waits.
                        if (updateFamily != null)
                        {
                            if (s.InstallState == AppInstallState.Pending && now - waitingSince > UpdateWaits)
                                throw new InvalidOperationException(L10n.Get("WindowsHasntBegunTheUpdate"));
                        }
                        else if (s.InstallState == AppInstallState.Pending && now - waitingSince > StuckAfter && BlockingError(manager, item) is { } blocked)
                        {
                            item.Cancel();
                            throw blocked;
                        }
                        break;
                }
                report();
                await Task.Delay(1000, ct);
            }
        }

        /// <summary>A failed item in Windows' install queue that's holding this install back, described for people.</summary>
        private static InstallFailedException? BlockingError(AppInstallManager manager, AppInstallItem mine)
        {
            try
            {
                foreach (var other in manager.AppInstallItems)
                {
                    if (other.ProductId == mine.ProductId) continue;
                    var st = other.GetCurrentStatus();
                    if (st.InstallState != AppInstallState.Error) continue;
                    var name = other.PackageFamilyName.Split('_')[0];
                    DebugLogger.Log($"[Xbox] {mine.ProductId} is waiting behind {other.ProductId} {other.PackageFamilyName}, which failed: 0x{st.ErrorCode?.HResult:X8}");
                    return DownloadFailures.IsDiskFull(st.ErrorCode?.HResult)
                        ? new InstallFailedException(DownloadFailure.DiskSpace, L10n.Format("DiskSpaceForAWindowsComponent", name))
                        : new InstallFailedException(DownloadFailure.Other, L10n.Format("AWindowsComponentItNeeds0CouldnTDownload", name, StoreError(st.ErrorCode?.HResult)));
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] queue check failed: {ex.Message}"); }
            return null;
        }

        internal static string StoreError(int? hresult) => hresult switch
        {
            unchecked((int)0x80244022) or unchecked((int)0x80244019) or unchecked((int)0x8024401F)
                => L10n.Format("MicrosoftDownloadServiceNotAnswering", hresult?.ToString("X8")),
            unchecked((int)0x80072EE7) or unchecked((int)0x80072EFD) or unchecked((int)0x80072EE2)
                => L10n.Format("CouldnTReachTheMicrosoftStore", hresult?.ToString("X8")),
            _ when DownloadFailures.IsDiskFull(hresult) => L10n.Get("NotEnoughDiskSpace"),
            null => L10n.Get("StoreErrorPlain"),
            _ => L10n.Format("StoreError0x0", hresult?.ToString("X8")),
        };

        public void Pause(DownloadJob job)
        {
            _pauseSeen = false;
            _pause.Pause();
            PauseItem();
        }

        private void PauseItem()
        {
            try { _item?.Pause(); }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] pause failed: 0x{ex.HResult:X8} {ex.Message}"); }
        }

        public void Resume(DownloadJob job)
        {
            _pause.Resume();
            _resumedAt = DateTime.UtcNow;
            // The queue calls this as another download ends: Windows refusing (the item just cancelled in the Xbox app) must
            // not end that one's own finish. The poll shows it paused again.
            try { _item?.Restart(); }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] resume failed: 0x{ex.HResult:X8} {ex.Message}"); }
        }

        public void Cancel(DownloadJob job) => _item?.Cancel();
    }
}
