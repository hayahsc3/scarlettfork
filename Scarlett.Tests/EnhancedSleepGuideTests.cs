using Scarlett.Services.Sleep;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Access = Scarlett.Services.Sleep.PowerButtonAccessState;
using Daemon = Scarlett.Services.Sleep.PowerButtonDaemonState;
using Result = Scarlett.Services.Sleep.PowerButtonAccessResult;
using Status = Scarlett.Services.Sleep.EnhancedSleepStepStatus;
using Step = Scarlett.Services.Sleep.EnhancedSleepGuideStep;

namespace Scarlett.Tests
{
    /// <summary>
    /// Enhanced sleep's setup guide on the handhelds whose power button only Windows' power events show: when switching
    /// Enhanced sleep on opens it, which steps it shows as the setup goes, and what A does.
    /// </summary>
    public sealed class EnhancedSleepGuideTests
    {
        private static (Step, Status)[] Lines(EnhancedSleepGuideView view) => view.Lines.Select(line => (line.Step, line.Status)).ToArray();

        [Theory]
        [InlineData("NeedsSetup", "NoAccess", true)]
        [InlineData("NeedsSetup", "Unknown", true)]
        [InlineData("NeedsSignOut", "NoAccess", true)]
        [InlineData("Ready", "Listening", true)]
        [InlineData("Ready", "Trace", false)]
        [InlineData("NotNeeded", "Hid", false)]
        [InlineData("NeedsSetup", "Failed", false)]
        [InlineData("Ready", "Failed", false)]
        [InlineData("Ready", "Unknown", false)]
        [InlineData("Ready", "NoAccess", false)]
        [InlineData("NotNeeded", "Unknown", false)]
        public void OpensOnlyWithSomethingLeftToDo(string access, string daemon, bool opens) =>
            Assert.Equal(opens, EnhancedSleepGuide.Opens(Enum.Parse<Access>(access), Enum.Parse<Daemon>(daemon)));

        [Fact]
        public void SetupNeededStartsOnTheApprovalWithASettingItUp()
        {
            var view = EnhancedSleepGuide.Build(Access.NeedsSetup, Daemon.NoAccess, setupRunning: false, lastResult: null, signOutSeen: false);
            Assert.Equal(new[] { (Step.Approve, Status.Current), (Step.PressButton, Status.Waiting), (Step.Ready, Status.Waiting) }, Lines(view));
            Assert.Equal(EnhancedSleepGuideA.RunSetup, view.A);
            Assert.Equal(Step.Approve, view.Focus.Step);
            Assert.False(view.Complete);
        }

        [Fact]
        public void APromptUpLeavesANothingToDo()
        {
            var view = EnhancedSleepGuide.Build(Access.NeedsSetup, Daemon.NoAccess, setupRunning: true, lastResult: null, signOutSeen: false);
            Assert.Equal(Status.Current, view.Lines[0].Status);
            Assert.Equal(EnhancedSleepGuideA.None, view.A);
            Assert.Null(view.SetupFailure);
        }

        [Theory]
        [InlineData("Declined")]
        [InlineData("MembershipFailed")]
        [InlineData("GrantFailed")]
        [InlineData("Failed")]
        public void AFailedSetupShowsWhyAndOffersItAgain(string failure)
        {
            var result = Enum.Parse<Result>(failure);
            var view = EnhancedSleepGuide.Build(Access.NeedsSetup, Daemon.NoAccess, setupRunning: false, result, signOutSeen: false);
            Assert.Equal((Step.Approve, Status.Failed), (view.Lines[0].Step, view.Lines[0].Status));
            Assert.Equal(result, view.SetupFailure);
            Assert.Equal(EnhancedSleepGuideA.RunSetup, view.A);
            Assert.Equal(Step.Approve, view.Focus.Step);
        }

        [Fact]
        public void ASetupThatWorkedTicksTheApprovalBeforeTheDaemonReports()
        {
            // The restarted daemon hasn't reported yet: the state still reads as before the setup.
            var view = EnhancedSleepGuide.Build(Access.NeedsSetup, Daemon.NoAccess, setupRunning: false, Result.Done, signOutSeen: false);
            Assert.Equal(new[] { (Step.Approve, Status.Done), (Step.PressButton, Status.Current), (Step.Ready, Status.Waiting) }, Lines(view));
            Assert.Equal(EnhancedSleepGuideA.None, view.A);
            Assert.Null(view.SetupFailure);
        }

        [Fact]
        public void TheSignOutStepAppearsOnlyWhenWindowsNeedsIt()
        {
            var signOut = EnhancedSleepGuide.Build(Access.NeedsSignOut, Daemon.NoAccess, setupRunning: false, Result.Done, signOutSeen: true);
            Assert.Equal(new[] { (Step.Approve, Status.Done), (Step.SignOut, Status.Current), (Step.PressButton, Status.Waiting), (Step.Ready, Status.Waiting) },
                Lines(signOut));
            Assert.Equal(EnhancedSleepGuideA.None, signOut.A);

            var noSignOut = EnhancedSleepGuide.Build(Access.Ready, Daemon.Listening, setupRunning: false, Result.Done, signOutSeen: false);
            Assert.DoesNotContain(noSignOut.Lines, line => line.Step == Step.SignOut);
        }

        [Fact]
        public void ASignOutShownStaysTickedOnceDone()
        {
            var view = EnhancedSleepGuide.Build(Access.Ready, Daemon.Listening, setupRunning: false, lastResult: null, signOutSeen: true);
            Assert.Equal(new[] { (Step.Approve, Status.Done), (Step.SignOut, Status.Done), (Step.PressButton, Status.Current), (Step.Ready, Status.Waiting) },
                Lines(view));
        }

        [Fact]
        public void ListeningWaitsForTheFirstPress()
        {
            var view = EnhancedSleepGuide.Build(Access.Ready, Daemon.Listening, setupRunning: false, lastResult: null, signOutSeen: false);
            Assert.Equal(new[] { (Step.Approve, Status.Done), (Step.PressButton, Status.Current), (Step.Ready, Status.Waiting) }, Lines(view));
            Assert.Equal(Step.PressButton, view.Focus.Step);
            Assert.Equal(EnhancedSleepGuideA.None, view.A);
        }

        [Theory]
        [InlineData("Ready", "Trace")]
        [InlineData("NotNeeded", "Hid")]
        [InlineData("NeedsSetup", "Trace")]
        public void OwningTheButtonTicksEverythingAndAClosesIt(string access, string daemon)
        {
            var view = EnhancedSleepGuide.Build(Enum.Parse<Access>(access), Enum.Parse<Daemon>(daemon), setupRunning: false, lastResult: null, signOutSeen: false);
            Assert.All(view.Lines, line => Assert.Equal(Status.Done, line.Status));
            Assert.Equal(Step.Ready, view.Lines[^1].Step);
            Assert.Equal(Step.Ready, view.Focus.Step);
            Assert.Equal(EnhancedSleepGuideA.Close, view.A);
            Assert.True(view.Complete);
        }

        [Fact]
        public void ADaemonThatFailedMarksThePress()
        {
            var view = EnhancedSleepGuide.Build(Access.Ready, Daemon.Failed, setupRunning: false, lastResult: null, signOutSeen: false);
            Assert.Equal(new[] { (Step.Approve, Status.Done), (Step.PressButton, Status.Failed), (Step.Ready, Status.Waiting) }, Lines(view));
            Assert.True(view.ButtonFailed);
            Assert.Equal(EnhancedSleepGuideA.None, view.A);
        }

        [Fact]
        public void ADaemonRestartingAfterTheSetupStillWaitsForThePress()
        {
            var view = EnhancedSleepGuide.Build(Access.Ready, Daemon.Unknown, setupRunning: false, Result.Done, signOutSeen: false);
            Assert.Equal(Status.Current, view.Lines.Single(line => line.Step == Step.PressButton).Status);
            Assert.False(view.ButtonFailed);
        }

        // ── The model ───────────────────────────────────────────────────

        private sealed class Harness
        {
            public readonly List<string> Pressed = new();
            public readonly EnhancedSleepGuideViewModel Model;

            public Harness() => Model = new EnhancedSleepGuideViewModel(id =>
            {
                Pressed.Add(id);
                return true;
            });
        }

        [Fact]
        public void TheModelFollowsTheSetupFromPromptToReady()
        {
            var h = new Harness();
            h.Model.Update(Access.NeedsSetup, Daemon.NoAccess, setupRunning: false);
            Assert.True(h.Model.Run(EnhancedSleepGuideViewModel.Primary));
            Assert.Equal(new[] { EnhancedSleepGuideViewModel.RunSetup }, h.Pressed);

            Assert.True(h.Model.SetupStarted());
            Assert.Equal(EnhancedSleepGuideA.None, h.Model.View.A);
            Assert.False(h.Model.Run(EnhancedSleepGuideViewModel.Primary));

            h.Model.SetupFinished(Result.Declined, Access.NeedsSetup);
            Assert.Equal(Result.Declined, h.Model.View.SetupFailure);
            Assert.Equal(EnhancedSleepGuideA.RunSetup, h.Model.View.A);

            // Tried again: the earlier refusal no longer shows.
            h.Model.SetupStarted();
            Assert.Null(h.Model.View.SetupFailure);
            h.Model.SetupFinished(Result.Done, Access.Ready);
            Assert.Equal(Status.Done, h.Model.View.Lines[0].Status);

            // The next reading still has the old refusal from the daemon: the approval stays ticked.
            h.Model.Update(Access.NeedsSetup, Daemon.NoAccess, setupRunning: false);
            Assert.Equal(Status.Done, h.Model.View.Lines[0].Status);

            Assert.True(h.Model.Update(Access.Ready, Daemon.Trace, setupRunning: false));
            Assert.True(h.Model.View.Complete);
            Assert.True(h.Model.Run(EnhancedSleepGuideViewModel.Primary));
            Assert.Equal(EnhancedSleepGuideViewModel.Close, h.Pressed[^1]);
        }

        [Fact]
        public void TheSignOutStepStaysOnceSeenAndResetForgetsIt()
        {
            var h = new Harness();
            h.Model.Update(Access.NeedsSignOut, Daemon.NoAccess, setupRunning: false);
            h.Model.Update(Access.Ready, Daemon.Listening, setupRunning: false);
            Assert.Contains(h.Model.View.Lines, line => line.Step == Step.SignOut && line.Status == Status.Done);

            h.Model.Reset();
            h.Model.Update(Access.Ready, Daemon.Listening, setupRunning: false);
            Assert.DoesNotContain(h.Model.View.Lines, line => line.Step == Step.SignOut);
        }

        [Fact]
        public void AReadingThatChangesNothingSaysSo()
        {
            var h = new Harness();
            h.Model.Update(Access.Ready, Daemon.Listening, setupRunning: false);
            Assert.False(h.Model.Update(Access.Ready, Daemon.Listening, setupRunning: false));
        }

        [Fact]
        public void BAlwaysCloses()
        {
            var h = new Harness();
            h.Model.Update(Access.NeedsSetup, Daemon.NoAccess, setupRunning: true);
            Assert.True(h.Model.Run(EnhancedSleepGuideViewModel.Close));
            Assert.Equal(new[] { EnhancedSleepGuideViewModel.Close }, h.Pressed);
        }

        [Fact]
        public void TheModelKeepsItsContract()
        {
            var model = new Harness().Model;
            Assert.Equal(new[] { EnhancedSleepGuideViewModel.LinesFeed, EnhancedSleepGuideViewModel.AFeed, EnhancedSleepGuideViewModel.FailureFeed },
                model.FeedIds.ToArray());
            Assert.Equal(new[] { EnhancedSleepGuideViewModel.Primary, EnhancedSleepGuideViewModel.Close }, model.ActionIds.ToArray());
        }
    }
}
