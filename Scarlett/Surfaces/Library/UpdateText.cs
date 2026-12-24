using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Services.Updates;

namespace Scarlett.Surfaces
{
    /// <summary>What Library → Updates and the game page say of an update that isn't in the downloads.</summary>
    internal static class UpdateText
    {
        /// <summary>"2.3 GB to download", or why it waits.</summary>
        public static string Status(Game game, GameUpdate update)
        {
            if (QuickResume.IsSuspended(game.Key)) return L10n.Get("SuspendedCloseToUpdate");
            if (GameUpdates.IsOpen(game.Key)) return L10n.Get("OpenCloseToUpdate");
            return update.Phase switch
            {
                GameUpdatePhase.Interrupted => L10n.Get("UpdateWasCutOff"),
                GameUpdatePhase.Working => L10n.Format("0IsUpdatingIt", update.Source == GameSource.Xbox ? "Windows" : UnifiedStore.StoreName(update.Source)),
                _ => Size(update),
            };
        }

        public static string Size(GameUpdate update) =>
            update.Bytes > 0 ? L10n.Format("0ToDownload", DownloadFailures.Size(update.Bytes)) : L10n.Get("UpdateSizeNotKnown");

        /// <summary>The button that starts it. Pressed while its store is at it, Scarlett follows along.</summary>
        public static string Button(Game game, GameUpdate update) =>
            GameUpdates.IsOpen(game.Key) ? L10n.Get("CloseAndUpdate")
            : L10n.Get(update.Phase == GameUpdatePhase.Interrupted ? "ContinueUpdate" : "UpdateGame");
    }
}
