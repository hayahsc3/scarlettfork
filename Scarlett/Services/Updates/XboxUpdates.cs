using Scarlett.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Store.Preview.InstallControl;

namespace Scarlett.Services.Updates
{
    /// <summary>
    /// Updates of Xbox and Microsoft Store games, which Windows looks for and installs by itself: read from its own queue.
    /// Whether such a game starts without its update isn't known, so none counts as needed.
    /// </summary>
    internal static class XboxUpdates
    {
        /// <summary>The updates in Windows' queue for these games, by game key. Asks nobody; not for the UI thread.</summary>
        public static Dictionary<string, GameUpdate> Queue(IReadOnlyList<Game> games)
        {
            var updates = new Dictionary<string, GameUpdate>();
            try
            {
                foreach (var item in new AppInstallManager().AppInstallItems)
                    if (item.InstallType == AppInstallType.Update && Of(item, games) is { } update) updates[update.Key] = update;
            }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] Windows' update queue unavailable: 0x{ex.HResult:X8} {ex.Message}"); }
            return updates;
        }

        /// <summary>
        /// Has Windows look for updates of these games, told only to look. Whether it keeps to that isn't certain, so this is
        /// done only when the player asks, never for a game that is open or suspended, and what Windows made of it is logged.
        /// </summary>
        public static async Task AskAsync(IReadOnlyList<Game> games)
        {
            var manager = new AppInstallManager();
            foreach (var game in games)
            {
                if (game.StoreId is not { Length: > 0 } product) continue;
                try
                {
                    var found = await manager.SearchForUpdatesAsync(product, "", "", "Scarlett",
                        new AppUpdateOptions { AutomaticallyDownloadAndInstallUpdateIfFound = false, AllowForcedAppRestart = false });
                    if (found == null) continue;
                    var status = found.GetCurrentStatus();
                    DebugLogger.Log($"[Xbox] asked for updates of {game.Name}: {found.InstallType} {status.InstallState}, {status.DownloadSizeInBytes} bytes");
                }
                catch (Exception ex) { DebugLogger.Log($"[Xbox] asking for updates of {game.Name} failed: 0x{ex.HResult:X8} {ex.Message}"); }
            }
        }

        private static GameUpdate? Of(AppInstallItem item, IReadOnlyList<Game> games)
        {
            if (games.FirstOrDefault(g => g.Source == GameSource.Xbox && g.SourceId.Equals(item.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) is not { } game) return null;
            var status = item.GetCurrentStatus();
            if (status.InstallState is AppInstallState.Completed or AppInstallState.Canceled) return null;
            long left = Math.Max(0, (long)status.DownloadSizeInBytes - (long)status.BytesDownloaded);
            bool working = status.InstallState is AppInstallState.Starting or AppInstallState.AcquiringLicense or AppInstallState.Downloading
                or AppInstallState.RestoringData or AppInstallState.Installing;
            return new(game.Key, GameSource.Xbox, InstalledVersion(game.SourceId), null, left, Needed: false,
                working ? GameUpdatePhase.Working : GameUpdatePhase.Waiting);
        }

        /// <summary>The installed package's version: once it changes, an update the player skipped is over.</summary>
        private static string? InstalledVersion(string family)
        {
            try
            {
                var v = new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty, family).FirstOrDefault()?.Id.Version;
                return v is { } version ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}" : null;
            }
            catch (Exception) { return null; }
        }
    }
}
