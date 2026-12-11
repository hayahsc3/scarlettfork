using System.Collections.Generic;

namespace Scarlett.Services.Sleep
{
    /// <summary>The steps of Enhanced sleep's setup guide, in the order they come.</summary>
    internal enum EnhancedSleepGuideStep
    {
        /// <summary>Approve the administrator prompt (the one-time setup).</summary>
        Approve,
        /// <summary>Sign out and back in: only where Windows needs it for the group membership to count.</summary>
        SignOut,
        /// <summary>Press the power button once: that press still sleeps the Windows way, and the daemon takes the button after it.</summary>
        PressButton,
        /// <summary>Enhanced sleep handles the power button.</summary>
        Ready,
    }

    /// <summary>How a step of the guide stands.</summary>
    internal enum EnhancedSleepStepStatus { Waiting, Current, Done, Failed }

    /// <summary>What A does on the guide.</summary>
    internal enum EnhancedSleepGuideA
    {
        /// <summary>Nothing: the guide waits for Windows, the player or the daemon.</summary>
        None,
        /// <summary>Starts the setup (again): its administrator prompt.</summary>
        RunSetup,
        /// <summary>Closes the guide: everything is done.</summary>
        Close,
    }

    /// <summary>One line of the guide.</summary>
    internal readonly record struct EnhancedSleepStepLine(EnhancedSleepGuideStep Step, EnhancedSleepStepStatus Status);

    /// <summary>
    /// What the guide shows: its lines in order, what A does, and why the approval failed (the last setup's result) or
    /// whether the daemon could not follow the button, when one of those is the failed line.
    /// </summary>
    internal sealed record EnhancedSleepGuideView(IReadOnlyList<EnhancedSleepStepLine> Lines, EnhancedSleepGuideA A,
        PowerButtonAccessResult? SetupFailure, bool ButtonFailed)
    {
        /// <summary>The power button is Enhanced sleep's: every line is ticked.</summary>
        public bool Complete => A == EnhancedSleepGuideA.Close;

        /// <summary>The line that is current or failed (the one its help text is for); the last line once complete.</summary>
        public EnhancedSleepStepLine Focus
        {
            get
            {
                foreach (var line in Lines)
                    if (line.Status is EnhancedSleepStepStatus.Current or EnhancedSleepStepStatus.Failed) return line;
                return Lines[^1];
            }
        }
    }

    /// <summary>
    /// Enhanced sleep's setup guide on the handhelds whose power button only Windows' power events show
    /// (<see cref="PowerButtonAccess.NeedsTrace"/>): when it opens, and which steps it shows, read from where the access
    /// stands and what the daemon says. Kept apart from the card so every state can be checked without one.
    /// </summary>
    internal static class EnhancedSleepGuide
    {
        /// <summary>
        /// How long to wait for a daemon just started to say what it is doing (Unknown until then), in steps: where the
        /// permission can't be read without admin rights, it is the daemon being refused that says the setup is needed,
        /// about half a second after it starts (seen on a Legion Go 2).
        /// </summary>
        internal const int DaemonAnswerTries = 20, DaemonAnswerStepMs = 300;

        /// <summary>
        /// Whether switching Enhanced sleep on opens the guide, once the daemon has answered: there is something left
        /// for the player to do. Not when the daemon already owns the button, or failed (its row says so).
        /// </summary>
        internal static bool Opens(PowerButtonAccessState access, PowerButtonDaemonState daemon)
        {
            if (daemon is PowerButtonDaemonState.Trace or PowerButtonDaemonState.Hid or PowerButtonDaemonState.Failed) return false;
            return access switch
            {
                PowerButtonAccessState.NeedsSetup or PowerButtonAccessState.NeedsSignOut => true,
                PowerButtonAccessState.Ready => daemon == PowerButtonDaemonState.Listening,
                _ => false,
            };
        }

        /// <summary>
        /// The guide's lines. <paramref name="setupRunning"/>: the setup's prompt is up or its script runs.
        /// <paramref name="lastResult"/>: how the setup started from the guide ended (null: none ended since it last
        /// started). <paramref name="signOutSeen"/>: the guide has shown the sign-out step, so it stays in the list once done.
        /// </summary>
        internal static EnhancedSleepGuideView Build(PowerButtonAccessState access, PowerButtonDaemonState daemon, bool setupRunning,
            PowerButtonAccessResult? lastResult, bool signOutSeen)
        {
            bool owned = daemon is PowerButtonDaemonState.Trace or PowerButtonDaemonState.Hid || access == PowerButtonAccessState.NotNeeded;
            // A setup that worked counts at once: until the restarted daemon reports, the state may still read as before.
            bool approved = owned || access is PowerButtonAccessState.NeedsSignOut or PowerButtonAccessState.Ready
                || lastResult == PowerButtonAccessResult.Done;
            bool signOut = !owned && access == PowerButtonAccessState.NeedsSignOut;
            bool setupFailed = !approved && !setupRunning && lastResult is { } result && result != PowerButtonAccessResult.Done;
            bool buttonFailed = approved && !owned && !signOut && daemon == PowerButtonDaemonState.Failed;

            var lines = new List<EnhancedSleepStepLine>
            {
                new(EnhancedSleepGuideStep.Approve, approved ? EnhancedSleepStepStatus.Done
                    : setupFailed ? EnhancedSleepStepStatus.Failed : EnhancedSleepStepStatus.Current),
            };
            if (signOut || signOutSeen)
                lines.Add(new(EnhancedSleepGuideStep.SignOut, !approved ? EnhancedSleepStepStatus.Waiting
                    : signOut ? EnhancedSleepStepStatus.Current : EnhancedSleepStepStatus.Done));
            lines.Add(new(EnhancedSleepGuideStep.PressButton, owned ? EnhancedSleepStepStatus.Done
                : !approved || signOut ? EnhancedSleepStepStatus.Waiting
                : buttonFailed ? EnhancedSleepStepStatus.Failed : EnhancedSleepStepStatus.Current));
            lines.Add(new(EnhancedSleepGuideStep.Ready, owned ? EnhancedSleepStepStatus.Done : EnhancedSleepStepStatus.Waiting));

            var a = owned ? EnhancedSleepGuideA.Close
                : !approved && !setupRunning ? EnhancedSleepGuideA.RunSetup
                : EnhancedSleepGuideA.None;
            return new EnhancedSleepGuideView(lines, a, setupFailed ? lastResult : null, buttonFailed);
        }
    }
}
