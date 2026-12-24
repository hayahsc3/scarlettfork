using Scarlett.Services.Downloads;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class LegendarySignInTests
    {
        [Fact]
        public void AnAccountIsSignedIn() => Assert.True(LegendarySignIn.Read(0, """{"account": "Kestrel", "games_available": 12}""", saved: true));

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void NoAccountIsSignedOut(bool saved) => Assert.False(LegendarySignIn.Read(0, """{"account": "<not logged in>"}""", saved));

        /// <summary>Started without a connection: this read as signed out, and an empty list took the place of the player's Epic games.</summary>
        [Fact]
        public void AFailedCheckWithASavedSignInIsNotSignedOut()
        {
            Assert.Null(LegendarySignIn.Read(1, "[cli] ERROR: Log in failed!", saved: true));
            Assert.Null(LegendarySignIn.Read(0, "", saved: true));
        }

        [Fact]
        public void AFailedCheckWithoutOneIs() => Assert.False(LegendarySignIn.Read(1, "[cli] ERROR: Log in failed!", saved: false));
    }
}
