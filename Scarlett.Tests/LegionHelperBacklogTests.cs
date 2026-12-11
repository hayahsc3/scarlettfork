using Scarlett.Services.Devices;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Requests to the Legion helper while it is starved: polls don't pile up behind one that timed out, writes always go,
    /// and a limit that got no answer is sent once more when the helper answers again.
    /// </summary>
    public sealed class LegionHelperBacklogTests
    {
        [Theory]
        [InlineData("state", true)]
        [InlineData("sensors", true)]
        [InlineData("caps", true)]
        [InlineData("fanget", true)]
        [InlineData("version", true)]
        [InlineData("mode", true)]
        [InlineData("mode 2", false)]
        [InlineData("watts 25", false)]
        [InlineData("fanfull 1", false)]
        [InlineData("fantable 25,27,32,36,41,45,51,55,59,64", false)]
        [InlineData("fanreset", false)]
        [InlineData("charge 1", false)]
        [InlineData("quit", false)]
        public void PollsAreReadsWithoutAValue(string command, bool poll)
        {
            Assert.Equal(poll, LegionHelperBacklog.IsPoll(command));
            Assert.Equal(poll ? LegionHelperBacklog.PollTimeoutMs : LegionHelperBacklog.WriteTimeoutMs, LegionHelperBacklog.TimeoutFor(command));
        }

        [Fact]
        public void NothingUnansweredSendsEverything()
        {
            var backlog = new LegionHelperBacklog();
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("sensors"));
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("watts 25"));
        }

        [Fact]
        public void PollsAreSkippedWhileARequestIsUnansweredAndOnlyTheFirstSkipIsLogged()
        {
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            backlog.TimedOut(1);
            Assert.Equal(LegionSendDecision.SkipFirst, backlog.Decide("sensors"));
            Assert.Equal(LegionSendDecision.Skip, backlog.Decide("state"));
            Assert.Equal(LegionSendDecision.Skip, backlog.Decide("sensors"));
            Assert.Equal(1, backlog.Unanswered);
        }

        [Fact]
        public void PollsWaitForOneStillInFlight()
        {
            // Another request on its way (not timed out yet) also holds polls back.
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            Assert.Equal(LegionSendDecision.SkipFirst, backlog.Decide("sensors"));
        }

        [Fact]
        public void WritesAlwaysGo()
        {
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            backlog.TimedOut(1);
            backlog.Sent(2);
            backlog.TimedOut(2);
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("watts 25"));
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("mode 2"));
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("charge 0"));
        }

        [Fact]
        public void ALateAnswerToTheLastRequestClearsTheBacklog()
        {
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            backlog.TimedOut(1);
            backlog.Sent(2);
            backlog.TimedOut(2);
            Assert.Equal(LegionSendDecision.SkipFirst, backlog.Decide("sensors"));
            Assert.False(backlog.Answered(1)); // one still waits
            Assert.Equal(LegionSendDecision.Skip, backlog.Decide("sensors"));
            Assert.True(backlog.Answered(2)); // caught up
            Assert.Equal(0, backlog.Unanswered);
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("sensors"));
            // A later stall logs its first skip again.
            backlog.Sent(3);
            backlog.TimedOut(3);
            Assert.Equal(LegionSendDecision.SkipFirst, backlog.Decide("sensors"));
        }

        [Fact]
        public void AnAnswerSettlesEverythingSentBeforeIt()
        {
            // The helper answers in order: an answer to a later request means the earlier ones are done.
            var backlog = new LegionHelperBacklog();
            backlog.Sent(5);
            backlog.TimedOut(5);
            backlog.Sent(6);
            Assert.True(backlog.Answered(6));
            Assert.Equal(0, backlog.Unanswered);
        }

        [Fact]
        public void AnswersInTimeAreNotACatchUp()
        {
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            Assert.False(backlog.Answered(1));
            Assert.False(backlog.Answered(1)); // already settled, or never sent
            Assert.False(backlog.Answered(99));
        }

        [Fact]
        public void ADroppedConnectionClearsTheBacklog()
        {
            var backlog = new LegionHelperBacklog();
            backlog.Sent(1);
            backlog.TimedOut(1);
            Assert.Equal(LegionSendDecision.SkipFirst, backlog.Decide("sensors"));
            backlog.Dropped();
            Assert.Equal(0, backlog.Unanswered);
            Assert.Equal(LegionSendDecision.Send, backlog.Decide("sensors"));
            Assert.False(backlog.Answered(1)); // a stray answer from the old connection changes nothing
        }

        [Fact]
        public void AnUnansweredLimitIsSentAgainOnce()
        {
            var limit = new LegionUnconfirmedLimit();
            limit.Sent(25, answered: false);
            Assert.Equal(25, limit.Take());
            Assert.Null(limit.Take());
        }

        [Fact]
        public void OnlyTheLatestLimitCounts()
        {
            var limit = new LegionUnconfirmedLimit();
            limit.Sent(25, answered: false);
            limit.Sent(15, answered: false);
            Assert.Equal(15, limit.Take());
            Assert.Null(limit.Take());

            // A newer limit that was answered leaves nothing to send again, not the stale one before it.
            limit.Sent(25, answered: false);
            limit.Sent(15, answered: true);
            Assert.Null(limit.Take());
        }

        [Fact]
        public void AnAnsweredLimitOrOneGivenBackIsNotSentAgain()
        {
            var limit = new LegionUnconfirmedLimit();
            limit.Sent(25, answered: true);
            Assert.Null(limit.Take());
            limit.Sent(25, answered: false);
            limit.Forget();
            Assert.Null(limit.Take());
        }
    }
}
