using Scarlett.Services.Library;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The Library keeps the last Steam list, and Accounts knows the sign-in is over, when it has expired.</summary>
    public sealed class SteamSignInExpiredTests : IDisposable
    {
        private const string Account = "76561198000000000", Other = "76561198000000001";
        private static readonly DateTimeOffset Day1 = new(2026, 12, 18, 9, 30, 0, TimeSpan.Zero), Day2 = Day1.AddDays(2);
        private static readonly (string AppId, string Name)[] Owned = [("440", "Team Fortress 2"), ("1145360", "Hades \"II\" é 游戏")];

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-steam-" + Guid.NewGuid().ToString("N"));

        public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }

        // ── The last library ──

        [Fact]
        public void AListSteamGivesIsUsedAndNotStale()
        {
            var answer = SteamLastLibrary.Settle(_folder, Account, Owned, Day1);
            Assert.False(answer.Stale);
            Assert.Equal(Owned, answer.Games);
        }

        [Fact]
        public void AnExpiredSignInKeepsTheLastListAsStale()
        {
            SteamLastLibrary.Settle(_folder, Account, Owned, Day1);
            for (int start = 0; start < 3; start++) // however many starts go by without a sign-in
            {
                var answer = SteamLastLibrary.Settle(_folder, Account, null, Day2.AddDays(start));
                Assert.True(answer.Stale);
                Assert.Equal(Day1, answer.ReadAt);
                Assert.Equal(Owned, answer.Games);
            }
        }

        [Fact]
        public void AnEmptyAnswerDoesNotReplaceTheList()
        {
            SteamLastLibrary.Settle(_folder, Account, Owned, Day1);
            Assert.Equal(Owned, SteamLastLibrary.Settle(_folder, Account, [], Day2).Games);
        }

        [Fact]
        public void SigningInAgainReplacesTheList()
        {
            SteamLastLibrary.Settle(_folder, Account, Owned, Day1);
            SteamLastLibrary.Settle(_folder, Account, null, Day2);
            SteamLastLibrary.Settle(_folder, Account, Owned.Take(1).ToArray(), Day2); // the other was refunded
            var answer = SteamLastLibrary.Settle(_folder, Account, null, Day2);
            Assert.Equal(Owned.Take(1), answer.Games);
            Assert.Equal(Day2, answer.ReadAt);
        }

        [Fact]
        public void AnotherAccountDoesNotGetTheList()
        {
            SteamLastLibrary.Settle(_folder, Account, Owned, Day1);
            var answer = SteamLastLibrary.Settle(_folder, Other, null, Day2);
            Assert.Empty(answer.Games);
            Assert.Null(answer.ReadAt);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"games\":{\"440\":1}}")]
        [InlineData("{\"games\":{\"440\":\"Team Fortress 2\"}}")]
        public void ABrokenFileIsNoList(string content)
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(Path.Combine(_folder, $"steam-library-{Account}.json"), content);
            Assert.Empty(SteamLastLibrary.Settle(_folder, Account, null, Day1).Games);
        }

        // ── Whether it has expired ──

        [Theory]
        [InlineData("{\"logged_in\":true,\"steamid\":\"76561198000000000\",\"token\":\"a.b.c\"}", true)]
        [InlineData("{\"logged_in\":false,\"steamid\":\"\",\"token\":\"\"}", false)]
        [InlineData("{\"error\":\"busy\"}", null)]
        [InlineData("<html>Service unavailable</html>", null)]
        [InlineData("[]", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void OnlySteamsOwnAnswerCounts(string? body, bool? signedIn) => Assert.Equal(signedIn, SteamSignInCheck.LoggedIn(body));

        [Theory]
        [InlineData(false, true, false, false)]  // no, the renewing page loaded, still no: expired
        [InlineData(false, true, true, true)]    // renewed
        [InlineData(false, false, false, null)]  // the renewing page never loaded: it had no chance to renew
        [InlineData(false, true, null, null)]
        [InlineData(null, false, null, null)]    // offline
        [InlineData(true, true, null, true)]     // signed in, without a usable token
        [InlineData(true, true, false, false)]
        public void ExpiredOnlyOnceRenewingHadItsChance(bool? first, bool loaded, bool? second, bool? signedIn) =>
            Assert.Equal(signedIn, SteamSignInCheck.AfterRenewing(first, loaded, second));

        [Fact]
        public void NoAnswerLeavesTheStateAsItWas()
        {
            foreach (var state in Enum.GetValues<SteamSignInState>()) Assert.Equal(state, SteamSignInCheck.Next(state, null));
            Assert.Equal(SteamSignInState.Expired, SteamSignInCheck.Next(SteamSignInState.SignedIn, false));
            Assert.Equal(SteamSignInState.SignedIn, SteamSignInCheck.Next(SteamSignInState.Expired, true));
        }

        [Fact]
        public void TheNoticeShowsOnceAndWaitsForAnAnswer()
        {
            var notice = new SteamExpiryNotice();
            Assert.False(notice.Take(SteamSignInState.Unknown)); // started offline
            Assert.True(notice.Take(SteamSignInState.Expired));
            Assert.False(notice.Take(SteamSignInState.Expired));
        }

        [Fact]
        public void ASignInThatHeldAtStartGivesNoNoticeLater()
        {
            var notice = new SteamExpiryNotice();
            Assert.False(notice.Take(SteamSignInState.SignedIn));
            Assert.False(notice.Take(SteamSignInState.Expired));
        }
    }
}
