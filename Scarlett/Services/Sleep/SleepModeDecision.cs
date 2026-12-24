using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Sleep
{
    /// <summary>Where the sleep flow is (SleepCoordinator). Anything but Idle means Scarlett ignores normal input.</summary>
    internal enum SleepFlowState { Idle, SleepAnimating, DownloadIntro, DownloadCountdown, DownloadDark, Asleep, Waking }

    /// <summary>What a power button press does in a given state of the flow.</summary>
    internal enum SleepPressAction { Ignore, Start, PauseDownloadsAndSleep, LeaveDownloadMode, Wake }

    /// <summary>
    /// The sleep flow's decisions, kept free of WinUI so they can be tested on their own. Job states are passed by name
    /// (DownloadState).
    /// </summary>
    internal static class SleepModeDecision
    {
        /// <summary>States that are real work. Paused and waiting-for-a-game downloads alone don't keep the device up.</summary>
        private static readonly HashSet<string> Working = new(StringComparer.Ordinal) { "Queued", "Starting", "Downloading", "Installing" };

        /// <summary>The Download mode setting (ScarlettSettingsData.DownloadMode): always, only while plugged in, or never.</summary>
        public const string DownloadModeOn = "on", DownloadModeOnCharger = "charger", DownloadModeOff = "off";

        /// <summary>Every Download mode choice, in the order the setting lists them.</summary>
        public static readonly string[] DownloadModes = { DownloadModeOn, DownloadModeOnCharger, DownloadModeOff };

        /// <summary>The saved Download mode choice; null or a value this version doesn't know is <see cref="DownloadModeOn"/>.</summary>
        public static string DownloadModeFor(string? saved) => Array.IndexOf(DownloadModes, saved) >= 0 ? saved! : DownloadModeOn;

        /// <summary>Whether the queue has work in progress: download mode, when the setting allows it.</summary>
        public static bool IsDownloadMode(IEnumerable<string> jobStates) => jobStates.Any(Working.Contains);

        /// <summary>
        /// Download mode for a sleep starting now: work in progress, and the setting allows it (On: always; Only on
        /// charger: only when plugged in at this moment; Off: never). Otherwise plain sleep.
        /// </summary>
        public static bool IsDownloadMode(IEnumerable<string> jobStates, string? mode, bool onCharger) =>
            DownloadModeFor(mode) switch
            {
                DownloadModeOff => false,
                DownloadModeOnCharger => onCharger && IsDownloadMode(jobStates),
                _ => IsDownloadMode(jobStates),
            };

        /// <summary>
        /// A power button press. Idle: start (unless it is the press that just woke the device). Download intro and
        /// countdown: pause the downloads and sleep now. Dark: back to normal (the only way out there). Asleep with the
        /// screen-off seen: we are running again, so the screen-on notice was missed; wake. Everything else is ignored,
        /// and so is a hold long enough to be the firmware's force-off.
        /// </summary>
        public static SleepPressAction ForPowerButton(SleepFlowState state, long holdMs, bool justWoke, bool sawScreenOff)
        {
            if (holdMs > PowerButtonProtocol.LongHoldMs) return SleepPressAction.Ignore;
            return state switch
            {
                SleepFlowState.Idle => justWoke ? SleepPressAction.Ignore : SleepPressAction.Start,
                SleepFlowState.DownloadIntro or SleepFlowState.DownloadCountdown => SleepPressAction.PauseDownloadsAndSleep,
                SleepFlowState.DownloadDark => SleepPressAction.LeaveDownloadMode,
                SleepFlowState.Asleep when sawScreenOff => SleepPressAction.Wake,
                _ => SleepPressAction.Ignore,
            };
        }

        /// <summary>
        /// The window that counts as in front when a sleep begins; its game is the one brought back on waking. The game's
        /// under the in-game menu, when that was open (<paramref name="underMenu"/>). Else what the player sees in front
        /// (<paramref name="shown"/>, from MenuFront: what shows under Game Bar, Start or the taskbar, or the foreground
        /// window itself). With nothing found under those, the foreground window. Zero stands for none.
        /// </summary>
        public static IntPtr FrontWindow(IntPtr underMenu, IntPtr shown, IntPtr foreground) =>
            underMenu != IntPtr.Zero ? underMenu : shown != IntPtr.Zero ? shown : foreground;

        /// <summary>
        /// The frozen game to bring back once a sleep flow is over, and the input that does it: the first input after
        /// <c>InputSince</c> (a Stopwatch timestamp), or none needed when that is 0. The game this flow froze in front
        /// comes back at once when the device never slept, else with the first input after it went to sleep (a wake
        /// nobody asked for, like the charger plugged in, leaves it frozen). Without one, a game still waiting from an
        /// earlier sleep (this flow found it frozen already) keeps waiting: for input after this sleep, or after its
        /// own when this flow didn't sleep. Null: nothing to bring back.
        /// </summary>
        public static (string Key, long InputSince)? ResumeAfterFlow(string? frozenByFlow, long sleptAt, string? waiting, long waitingSince)
        {
            if (frozenByFlow != null) return (frozenByFlow, sleptAt);
            if (waiting != null) return (waiting, sleptAt != 0 ? sleptAt : waitingSince);
            return null;
        }

        /// <summary>
        /// The screen came on: whether to look up what woke the device. Only outside a flow (a flow looks itself, at its
        /// end), with a game frozen for an earlier sleep still waiting for input and the controller off for it: with the
        /// controller on, its first press is the input.
        /// </summary>
        public static bool LookWhoWoke(SleepFlowState state, bool gameWaiting, bool controllerOff) =>
            state == SleepFlowState.Idle && gameWaiting && controllerOff;

        /// <summary>The controller while the flow runs: only B, during the download intro and countdown, does anything (cancel).</summary>
        public static bool PadCancelsDownloadMode(SleepFlowState state, bool isB) => isB && ReadsController(state);

        /// <summary>
        /// The controller must be read, whichever window is in front: the states where a press does something. Once dark
        /// nothing it does counts, and reading it would only cost power.
        /// </summary>
        public static bool ReadsController(SleepFlowState state) =>
            state is SleepFlowState.DownloadIntro or SleepFlowState.DownloadCountdown;
    }
}
