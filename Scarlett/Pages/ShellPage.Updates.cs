using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Updates;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using System;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Games' updates (GameUpdates) started, skipped and stopped from any screen, and the screens that follow them.
    public sealed partial class ShellPage
    {
        /// <summary>An update was found, skipped or installed: the Library's list and marks, the game page and Home's button follow.</summary>
        private void OnGameUpdatesChanged()
        {
            _librarySurface.UpdatesChanged();
            _homeSurface.UpdatePlayButton();
            _gamePage.Refresh();
        }

        /// <summary>
        /// Update: at once when the game is closed. One that runs or is suspended is closed first, on yes, as its unsaved
        /// progress goes. Pressed again while the update is in the downloads, it asks to stop it.
        /// </summary>
        void IShellHost.UpdateGame(Game game)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (GameUpdates.Job(game) is { } going)
            {
                StopUpdate(going);
                return;
            }
            if (!GameUpdates.IsOpen(game.Key))
            {
                StartUpdate(game);
                return;
            }
            Confirm(PanelSide.Full, L10n.Format("Close0AndUpdateIt", game.Name), L10n.Get("CloseAndUpdate"), async () =>
            {
                if (GameUpdates.IsOpen(game.Key) && !await SteamAccountSwitch.CloseAsync(game))
                {
                    ShowToast(L10n.Format("WindowsDidntLetScarlettClose0", game.Name), NoticeKind.Error);
                    return;
                }
                StartUpdate(game);
            });
        }

        private void StartUpdate(Game game)
        {
            GameUpdates.Start(game);
            ShowToast(L10n.Format("Updating0Started", game.Name));
        }

        /// <summary>Skips this version of the game's update; says that its store may still install it.</summary>
        void IShellHost.SkipUpdate(Game game)
        {
            if (ThemePreview.Holds(PreviewGate.Install) || GameUpdates.Job(game) != null
                || GameUpdates.For(game) is not { Phase: not GameUpdatePhase.Interrupted }) return;
            GameUpdates.Skip(game);
            ShowToast(game.Source switch
            {
                GameSource.Steam => L10n.Format("UpdateSkipped0MayInstallIt", "Steam"),
                GameSource.Xbox => L10n.Format("UpdateSkipped0MayInstallIt", "Windows"),
                _ => L10n.Get("UpdateSkipped"),
            });
        }

        private bool _askingToContinue;

        /// <summary>
        /// Play on a game whose update is paused half-way (the charger was pulled, another game was started, or the player
        /// paused it). On yes it is the player's own update: it runs on battery too, and nothing automatic pauses it again.
        /// It says how much is left, and that the connection is paid by use, as it is the player who decides now.
        /// </summary>
        async void IShellHost.AskToContinueUpdate(Game game)
        {
            if (_askingToContinue) return;
            _askingToContinue = true;
            bool metered = false;
            try { metered = await Task.Run(Connection.KnownMetered); }
            catch (Exception ex) { DebugLogger.Log($"[Updates] connection: {ex.GetType().Name}"); }
            finally { _askingToContinue = false; }
            if (GameUpdates.Job(game) is not { } job) return; // it ended meanwhile
            string question = L10n.Format("TheUpdateOf0IsPaused", game.Name);
            if (job.BytesTotal > job.BytesDone) question += " " + L10n.Format("0LeftToDownload", DownloadJob.Size(job.BytesTotal - job.BytesDone));
            if (metered) question += " " + L10n.Get("TheConnectionIsPaidByUse");
            Confirm(PanelSide.Full, question + " " + L10n.Get("ContinueNowQuestion"), L10n.Get("ContinueNow"), () =>
            {
                if (ThemePreview.Holds(PreviewGate.Install) || !job.Active) return;
                DownloadManager.Continue(job);
                _gamePage.Refresh();
                ShowToast(L10n.Format("Updating0Started", game.Name));
            }, title: L10n.Get("UpdatePaused"), no: L10n.Get("NotNow"));
        }

        void IShellHost.StopUpdate(DownloadJob job) => StopUpdate(job);

        /// <summary>Stops an update. One that hasn't begun just leaves the queue; one under way is asked about first.</summary>
        private void StopUpdate(DownloadJob job)
        {
            if (ThemePreview.Holds(PreviewGate.Install)) return;
            if (!job.Begun)
            {
                DownloadManager.Cancel(job);
                return;
            }
            string question = L10n.Format(job.Source switch
            {
                GameSource.Epic => "StopUpdating0EpicGame",
                GameSource.Steam => "StopUpdating0SteamGame",
                _ => "StopUpdating0",
            }, job.Title);
            Confirm(PanelSide.Right, question, L10n.Get("StopUpdate"), () => DownloadManager.Cancel(job));
        }
    }
}
