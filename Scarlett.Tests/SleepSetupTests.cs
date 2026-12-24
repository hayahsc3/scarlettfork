using Scarlett.Services.Sleep;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Setting up Enhanced sleep: what the guide says after a declined prompt, and which folder an admin script may be run from.</summary>
    public sealed class SleepSetupTests
    {
        [Fact]
        public void ADeclinedPromptIsForgottenOnceItNoLongerMatters()
        {
            // Set up some other way since: no failure under a ticked step.
            var ready = EnhancedSleepGuide.Build(PowerButtonAccessState.Ready, PowerButtonDaemonState.Listening, setupRunning: false,
                PowerButtonAccessResult.Declined, signOutSeen: false);
            Assert.Equal(EnhancedSleepStepStatus.Done, ready.Lines[0].Status);
            Assert.Null(ready.SetupFailure);

            // The prompt is up again: the last answer isn't this one's.
            var again = EnhancedSleepGuide.Build(PowerButtonAccessState.NeedsSetup, PowerButtonDaemonState.NoAccess, setupRunning: true,
                PowerButtonAccessResult.Declined, signOutSeen: false);
            Assert.Equal(EnhancedSleepStepStatus.Current, again.Lines[0].Status);
            Assert.Null(again.SetupFailure);
            Assert.Equal(EnhancedSleepGuideA.None, again.A);
        }

        [Theory]
        [InlineData(@"C:\Scarlett", true)]
        [InlineData(@"C:\", true)]
        [InlineData(@"\\server\share", true)]
        [InlineData(@"1:\Scarlett", false)]  // no drive letter
        [InlineData(@"C:Scarlett", false)]   // relative to wherever drive C happens to be
        [InlineData(@"C:\Scarlett:hidden", false)] // a file's hidden stream
        [InlineData("C:", false)]
        [InlineData("C", false)]
        [InlineData(@"\\", false)]
        public void TheAdminScriptOnlyTakesAWholePath(string path, bool taken) =>
            Assert.Equal(taken, PanelOffSetupScript.ValidFolder(path));
    }
}
