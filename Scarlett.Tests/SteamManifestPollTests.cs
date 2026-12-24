using Scarlett.Services.Downloads;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SteamManifestPollTests
    {
        /// <summary>Steam was just rewriting the file: this failed the download while Steam carried on with it.</summary>
        [Fact]
        public void OneLookWithoutTheFileIsNotTheEnd()
        {
            var poll = new SteamManifestPoll();
            Assert.False(poll.Removed(there: true));
            Assert.False(poll.Removed(there: false));
            Assert.False(poll.Removed(there: false));
            Assert.False(poll.Removed(there: true));
            // The count starts again.
            Assert.False(poll.Removed(there: false));
            Assert.False(poll.Removed(there: false));
        }

        [Fact]
        public void AFileThatStaysAwayWasRemoved()
        {
            var poll = new SteamManifestPoll();
            Assert.False(poll.Removed(there: false));
            Assert.False(poll.Removed(there: false));
            Assert.True(poll.Removed(there: false));
        }

        [Fact]
        public void AFileThatStaysUnreadableEndsTheWait()
        {
            var poll = new SteamManifestPoll();
            for (int i = 1; i < SteamManifestPoll.UnreadableLooks; i++) Assert.False(poll.Unreadable(failed: true));
            Assert.False(poll.Unreadable(failed: false)); // read once: the count starts again
            for (int i = 1; i < SteamManifestPoll.UnreadableLooks; i++) Assert.False(poll.Unreadable(failed: true));
            Assert.True(poll.Unreadable(failed: true));
        }
    }
}
