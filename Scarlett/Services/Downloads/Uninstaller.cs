using Scarlett.Models;
using Scarlett.Services.Library;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Downloads
{
    /// <summary>Uninstalls games without opening their store app.</summary>
    public static class Uninstaller
    {
        public static bool CanUninstall(Game g) => !g.IsApp && g.Source is not (GameSource.Manual or GameSource.Emulated);

        /// <summary>The key of the game being uninstalled, or null. No update begins meanwhile: uninstalling a Steam game closes Steam.</summary>
        internal static string? Uninstalling { get; private set; }

        public static async Task UninstallAsync(Game g)
        {
            Uninstalling = g.Key;
            try { await UninstallFromStoreAsync(g); }
            finally { Uninstalling = null; }
            await LibraryService.ForceRefreshAsync();
        }

        private static async Task UninstallFromStoreAsync(Game g)
        {
            DebugLogger.Log($"[Uninstall] {g.Key} ({g.Name})");
            switch (g.Source)
            {
                case GameSource.Steam: await SteamAsync(g); break;
                case GameSource.Epic: await EpicAsync(g); break;
                case GameSource.Xbox: await XboxAsync(g); break;
                case GameSource.Gog: await GogAsync(g); break;
                default: throw new InvalidOperationException(L10n.Get("ThisEntryCanOnlyBeRemovedFromTheLibrary"));
            }
        }

        /// <summary>Delete the game's files and manifest with Steam closed, then start Steam again silently.</summary>
        private static async Task SteamAsync(Game g)
        {
            if (SteamInstaller.RunningAppId() != 0) throw new InvalidOperationException(L10n.Get("CloseTheSteamGameYouRePlayingFirst"));
            var steam = GameSources.SteamPath() ?? throw new InvalidOperationException(L10n.Get("SteamIsnTInstalled"));
            var libraries = GameSources.SteamAppsFolders();
            var manifest = libraries
                .Select(d => Path.Combine(d, $"appmanifest_{g.SourceId}.acf"))
                .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException(L10n.Get("SteamSRecordOfThisGameIsMissing"));
            // Before Steam is closed or anything is touched: the folder Steam's record names now must be this game's alone
            // (SteamGameFolder). Otherwise only Steam can tell which files are the game's.
            string why = "";
            if (await Task.Run(() => SteamGameFolder.Own(manifest, libraries, out why)) is not string folder)
            {
                DebugLogger.Log($"[Uninstall] {g.Key}: {why}; not uninstalled");
                throw new InvalidOperationException(L10n.Get("UninstallItFromSteam"));
            }

            bool steamWasRunning = Process.GetProcessesByName("steam").Length > 0;
            try
            {
                if (steamWasRunning)
                {
                    Process.Start(new ProcessStartInfo(SteamInstaller.SteamExe(steam), "-shutdown") { UseShellExecute = false, CreateNoWindow = true });
                    for (int i = 0; i < 60 && Process.GetProcessesByName("steam").Length > 0; i++) await Task.Delay(500);
                    // Still closing (a cloud sync, a large download): it could write the game's record back as it goes.
                    if (Process.GetProcessesByName("steam").Length > 0) throw new InvalidOperationException(L10n.Get("SteamDidntCloseNothingUninstalled"));
                }
                // The manifest last: when a file is in use and the folder can't go, the game is still listed and can be tried again.
                await Task.Run(() =>
                {
                    SteamGameFolder.Delete(folder);
                    File.SetAttributes(manifest, FileAttributes.Normal);
                    File.Delete(manifest);
                });
            }
            finally
            {
                if (steamWasRunning) await StartSteamAgainAsync(steam);
            }
        }

        /// <summary>Steam as it was before: once the one that was closing is gone, since a start until then is lost on it.</summary>
        private static async Task StartSteamAgainAsync(string steam)
        {
            try
            {
                for (int i = 0; i < 60 && Process.GetProcessesByName("steam").Length > 0; i++) await Task.Delay(500);
                SteamInstaller.StartSteamSilently(steam);
            }
            catch (Exception ex) { DebugLogger.Log($"[Uninstall] Steam didn't start again: {ex.Message}"); } // what became of the uninstall counts
        }

        private static async Task EpicAsync(Game g)
        {
            if (!File.Exists(Legendary.Exe) || !await Legendary.IsSignedInAsync())
                throw new InvalidOperationException(L10n.Get("SignInToEpicGamesInSettingsFirst"));
            await Legendary.RunAsync("-y egl-sync --one-shot"); // make sure Legendary knows games the Epic launcher installed
            // The new Epic launcher keeps its installs where egl-sync doesn't look, so Legendary never has those games,
            // and its uninstall then says "not installed" and exits with 0: Scarlett said the game was uninstalled while
            // every file stayed. Such a game is the launcher's to uninstall.
            if (!LegendaryInstallCheck.Knows(Legendary.ReadInstalledJson(), g.SourceId))
            {
                DebugLogger.Log($"[Uninstall] {g.Key}: Legendary doesn't have it (installed by the new Epic launcher?); not uninstalled");
                throw new InvalidOperationException(L10n.Get("UninstallItInTheEpicGamesLauncher"));
            }
            var (code, output) = await Legendary.RunAsync($"-y uninstall {g.SourceId}");
            if (code != 0) throw new InvalidOperationException(output.Trim().Split('\n')[^1].Trim());
            await Legendary.RunAsync("-y egl-sync --one-shot");
        }

        private static async Task XboxAsync(Game g)
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            var pkg = pm.FindPackagesForUser(string.Empty, g.SourceId).FirstOrDefault()
                      ?? throw new InvalidOperationException(L10n.Get("TheGameSPackageWasnTFound"));
            var result = await pm.RemovePackageAsync(pkg.Id.FullName);
            if (result.ExtendedErrorCode != null) throw new InvalidOperationException(result.ErrorText);
        }

        private static async Task GogAsync(Game g)
        {
            var uninstaller = g.InstallDir == null ? null : Directory.EnumerateFiles(g.InstallDir, "unins*.exe").FirstOrDefault();
            if (uninstaller == null) throw new InvalidOperationException(L10n.Get("GOGSUninstallerWasnTFound"));
            var p = Process.Start(new ProcessStartInfo(uninstaller, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            if (p != null) await p.WaitForExitAsync();
        }
    }
}
