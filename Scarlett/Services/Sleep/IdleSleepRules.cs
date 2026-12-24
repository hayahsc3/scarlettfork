using System;

namespace Scarlett.Services.Sleep
{
    /// <summary>What a look at the idle time leads to (<see cref="IdleSleepRules.Decide"/>).</summary>
    internal enum IdleSleepStep
    {
        /// <summary>Nothing to do yet (or idle sleep is off).</summary>
        Wait,
        /// <summary>Long enough idle, but something asks Windows to keep the screen on (a video): no sleep.</summary>
        Held,
        /// <summary>Start the 30-second notice: the device sleeps when it runs out without input.</summary>
        Warn,
    }

    /// <summary>Which of Windows' own timers ends the screen or the session before Sleep when idle would.</summary>
    internal enum WindowsTimer { None, ScreenOff, Sleep }

    /// <summary>
    /// Sleep when idle's decisions, free of Windows so they can be tested on their own. With Enhanced sleep on, the
    /// device goes to sleep by itself (the normal Enhanced sleep flow, games frozen first) after the chosen time
    /// without input: controller, device buttons, touch, keyboard or mouse. Separate times on battery and plugged in.
    /// Something asking Windows to keep the screen on (a video, a stream) holds it off, except while a game is running:
    /// many games keep that request for their whole session, and Scarlett can't tell whose request it is, so then
    /// only input counts. Where there is no download mode, a working download holds it off too. A notice counts down <see cref="Warning"/> before the device sleeps; any input cancels it.
    /// After a wake (or any sleep), the idle time counts again from then.
    /// </summary>
    internal static class IdleSleepRules
    {
        /// <summary>The choices, in minutes, in the order the setting lists them; 0 is Off.</summary>
        public static readonly int[] Choices = { 0, 5, 10, 15, 30, 60 };
        public const int DefaultBatteryMinutes = 10, DefaultPluggedMinutes = 30;

        /// <summary>How long the notice counts down before the device sleeps.</summary>
        public static readonly TimeSpan Warning = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Between two looks at the clock, more time than expected plus this means Scarlett stood still: the device
        /// slept (Scarlett is frozen in standby) and the idle time starts again from the wake.
        /// </summary>
        public static readonly TimeSpan WakeSlack = TimeSpan.FromSeconds(15);

        /// <summary>
        /// The saved choice as one of <see cref="Choices"/>: null is the default for the power source, 0 or less is
        /// Off, any other number the nearest choice that isn't Off (the shorter one when two are as near).
        /// </summary>
        public static int MinutesFor(int? saved, bool battery)
        {
            if (saved is not int value) return battery ? DefaultBatteryMinutes : DefaultPluggedMinutes;
            if (value <= 0) return 0;
            int best = 0;
            foreach (int choice in Choices)
            {
                if (choice == 0) continue;
                if (best == 0 || Math.Abs(choice - value) < Math.Abs(best - value)) best = choice;
            }
            return best;
        }

        /// <summary>The idle time that ends in sleep, or null when idle sleep doesn't apply (Enhanced sleep off, or Off chosen).</summary>
        public static TimeSpan? Limit(bool enhancedSleep, int minutes) =>
            enhancedSleep && minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;

        /// <summary>
        /// Whether a request to keep the screen on holds idle sleep off: never while a game is running (its own request
        /// can't be told apart), nor while Scarlett holds one itself (download mode's).
        /// </summary>
        public static bool DisplayRequestHolds(bool displayRequired, bool gameRunning, bool scarlettHoldsOne) =>
            displayRequired && !gameRunning && !scarlettHoldsOne;

        /// <summary>
        /// Whether Scarlett's own downloads hold idle sleep off: only where Scarlett doesn't have the power button
        /// (<paramref name="ownsButton"/>). With it, download mode looks after them; without it, the sleep would stop them.
        /// </summary>
        /// <param name="working">As download mode counts it (SleepModeDecision): not when all are paused or wait for a game.</param>
        public static bool DownloadsHold(bool ownsButton, bool working) => working && !ownsButton;

        /// <summary>
        /// Whether the device slept between two looks: either clock moved on by more than <paramref name="interval"/>
        /// plus <see cref="WakeSlack"/> (wall time catches a standby the stopwatch doesn't count, and the other way round).
        /// </summary>
        public static bool IsWake(TimeSpan wallElapsed, TimeSpan stopwatchElapsed, TimeSpan interval) =>
            wallElapsed > interval + WakeSlack || stopwatchElapsed > interval + WakeSlack;

        /// <summary>
        /// Where the idle time counts from: the latest input, or a later restart (Scarlett starting, a wake, a sleep
        /// flow ending). Stopwatch timestamps; 0 is "no input yet".
        /// </summary>
        public static long CountFrom(long lastInput, long restartedAt) => Math.Max(lastInput, restartedAt);

        /// <summary>
        /// What the idle time leads to. Nothing while a sleep flow runs or with no <paramref name="limit"/>; the notice
        /// once the idle time reaches the limit less <see cref="Warning"/> (so the full warning still comes first when
        /// a look comes late); held while <paramref name="displayHolds"/>.
        /// </summary>
        public static IdleSleepStep Decide(TimeSpan? limit, TimeSpan idle, bool flowActive, bool displayHolds)
        {
            if (limit is not TimeSpan full || flowActive) return IdleSleepStep.Wait;
            var warnAt = full > Warning ? full - Warning : TimeSpan.Zero;
            if (idle < warnAt) return IdleSleepStep.Wait;
            return displayHolds ? IdleSleepStep.Held : IdleSleepStep.Warn;
        }

        /// <summary>The whole seconds the notice shows, counting down from <see cref="Warning"/>; 0 when it has run out.</summary>
        public static int SecondsLeft(TimeSpan sinceNotice)
        {
            var left = Warning - sinceNotice;
            return left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
        }

        /// <summary>
        /// Which of Windows' own timeouts for this power source (seconds; 0 = never) comes before
        /// <paramref name="minutes"/> of idle time, the earlier one when both do; None when neither does or idle sleep
        /// is Off. Scarlett leaves those timers alone and only says so.
        /// </summary>
        public static (WindowsTimer Timer, uint Seconds) WindowsFirst(int minutes, uint screenOffSeconds, uint sleepSeconds)
        {
            if (minutes <= 0) return (WindowsTimer.None, 0);
            uint ours = (uint)minutes * 60;
            bool screen = screenOffSeconds > 0 && screenOffSeconds < ours;
            bool sleep = sleepSeconds > 0 && sleepSeconds < ours;
            if (screen && (!sleep || screenOffSeconds <= sleepSeconds)) return (WindowsTimer.ScreenOff, screenOffSeconds);
            if (sleep) return (WindowsTimer.Sleep, sleepSeconds);
            return (WindowsTimer.None, 0);
        }
    }
}
