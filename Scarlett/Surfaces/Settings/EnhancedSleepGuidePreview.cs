using Microsoft.UI.Dispatching;
using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using System.IO;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Development only: look at Enhanced sleep's setup guide on a PC that isn't a handheld, where the Sleep settings are
    /// hidden. A file named dev-sleep-guide in LocalState (single-use, like dev-sleep-screen) opens the card a few seconds
    /// after startup and walks it through its steps, one every few seconds: the prompt waiting, the prompt declined, the
    /// sign-out, the power button press, ready. Nothing is set up, asked or changed.
    /// </summary>
    internal static class EnhancedSleepGuidePreview
    {
        private static readonly TimeSpan Step = TimeSpan.FromSeconds(4);
        // Kept in fields: a timer nothing references can be collected and stop ticking.
        private static DispatcherQueueTimer? _timer;
        private static EnhancedSleepGuideCard? _card;
        private static int _step;

        public static void StartIfAsked(IShellHost host, DispatcherQueue ui)
        {
            if (!DevPreview.Active) return;
            try
            {
                string flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-sleep-guide");
                if (!File.Exists(flag)) return;
                File.Delete(flag);
            }
            catch { return; }
            DebugLogger.Log("[Sleep] dev preview of the Enhanced sleep setup guide");
            _step = -1;
            _card = new EnhancedSleepGuideCard(host, () => { }, () => _step switch
            {
                <= 1 => (PowerButtonAccessState.NeedsSetup, PowerButtonDaemonState.NoAccess, _step <= 0),
                2 => (PowerButtonAccessState.NeedsSignOut, PowerButtonDaemonState.NoAccess, false),
                3 => (PowerButtonAccessState.Ready, PowerButtonDaemonState.Listening, false),
                _ => (PowerButtonAccessState.Ready, PowerButtonDaemonState.Trace, false),
            });
            _timer = ui.CreateTimer();
            _timer.Interval = Step;
            _timer.Tick += (_, _) =>
            {
                _step++;
                DebugLogger.Log($"[Sleep] setup guide preview: step {_step}");
                if (_step == 0) _card.Open(startSetup: false);
                else if (_step == 1) _card.SetupFinished(PowerButtonAccessResult.Declined, PowerButtonAccessState.NeedsSetup);
                else if (_step >= 4) _timer!.Stop();
            };
            _timer.Start();
        }
    }
}
