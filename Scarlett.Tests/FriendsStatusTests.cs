using Scarlett.Services.Library;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A service's friends are never just missing: the page says why, and the Xbox list keeps everyone Xbox Live gave.</summary>
    public sealed class FriendsStatusTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData(false, false, false, null, false, "SignedOut")]
        [InlineData(false, true, false, null, false, "SignInLost")]
        [InlineData(true, false, true, null, false, "Failed")]
        [InlineData(true, false, true, null, true, "Kept")]
        [InlineData(false, false, true, null, false, "Failed")]   // Windows couldn't say whether there is a sign-in
        [InlineData(true, false, false, null, false, "NoList")]
        [InlineData(true, false, false, 0, false, "Empty")]
        [InlineData(true, false, false, 3, false, "Listed")]
        public void EveryOutcomeReadsDifferently(bool signedIn, bool lost, bool failed, int? count, bool keptFresh, string state) =>
            Assert.Equal(state, FriendsStatus.Of(signedIn, lost, failed, count, keptFresh).ToString());

        [Fact]
        public void ASignInThatIsntKnownYetIsNotSignedOut()
        {
            Assert.Equal(FriendServiceState.NotKnown, FriendsStatus.Of(false, lost: false, failed: false, count: null, keptFresh: false, known: false));
            var states = States(FriendServiceState.Listed, FriendServiceState.Listed, FriendServiceState.NotKnown);
            Assert.Null(FriendsStatus.Notice(states));
            Assert.Empty(FriendsStatus.With(states, FriendServiceState.SignedOut));
        }

        private static Dictionary<FriendService, FriendServiceState> States(FriendServiceState steam, FriendServiceState epic, FriendServiceState xbox) =>
            new() { [FriendService.Steam] = steam, [FriendService.Epic] = epic, [FriendService.Xbox] = xbox };

        [Fact]
        public void TheLineOverTheListIsForFriendsThatAreMissing()
        {
            Assert.Null(FriendsStatus.Notice(States(FriendServiceState.Listed, FriendServiceState.SignedOut, FriendServiceState.Empty)));
            Assert.Null(FriendsStatus.Notice(States(FriendServiceState.Listed, FriendServiceState.NoList, FriendServiceState.Kept)));

            var lost = FriendsStatus.Notice(States(FriendServiceState.Listed, FriendServiceState.Failed, FriendServiceState.SignInLost));
            Assert.Equal(FriendServiceState.SignInLost, lost?.State);
            Assert.Equal(new[] { FriendService.Xbox }, lost?.Services);

            var failed = FriendsStatus.Notice(States(FriendServiceState.Failed, FriendServiceState.Listed, FriendServiceState.Failed));
            Assert.Equal(FriendServiceState.Failed, failed?.State);
            Assert.Equal(new[] { FriendService.Steam, FriendService.Xbox }.OrderBy(s => s), failed?.Services);
        }

        [Fact]
        public void KeptFriendsAreFreshForMinutesOnly()
        {
            var last = new FriendsLastKnown();
            Assert.False(last.IsFresh(FriendService.Xbox, null, Now));
            last.Take(FriendService.Xbox, null, new[] { new Person(FriendService.Xbox, "1", "Ada", null, true, null, null, null) }, linked: true, Now);
            Assert.True(last.IsFresh(FriendService.Xbox, null, Now.AddMinutes(4)));
            Assert.False(last.IsFresh(FriendService.Xbox, "another account", Now.AddMinutes(4)));
            Assert.False(last.IsFresh(FriendService.Xbox, null, Now.AddHours(1)));
        }

        [Fact]
        public void FriendsStayOnThePageHoweverOftenTheServiceTimesOut()
        {
            var last = new FriendsLastKnown();
            last.Take(FriendService.Steam, "me", new[] { new Person(FriendService.Steam, "1", "Ada", null, true, "Hades", null, null) }, linked: true, Now);
            for (int minute = 2; minute < 300; minute += 2)
            {
                var shown = last.Take(FriendService.Steam, "me", null, linked: true, Now.AddMinutes(minute));
                Assert.Equal("Ada", Assert.Single(shown).Name);
                Assert.Equal(minute < 10, shown[0].Online); // after a while: here, but no longer said to be online
            }
            // A page of Steam's without a list, where there was one, is taken as one that went wrong.
            Assert.True(last.Has(FriendService.Steam, "me"));
            Assert.False(last.Has(FriendService.Steam, "another account"));
            Assert.False(last.Has(FriendService.Xbox, null));
        }

        [Fact]
        public void AServiceNotSignedInToHasAFilterThatOffersIt()
        {
            var signedOut = new List<FriendService> { FriendService.Xbox };
            var people = new List<Person> { new(FriendService.Steam, "1", "Ada", null, true, null, null, null) };
            var model = new FriendsViewModel(() => people, _ => { }, _ => { }, signedOut: () => signedOut);
            model.Refresh();
            Assert.Equal(new (FriendService?, int)[] { (null, 1), (FriendService.Steam, 1), (FriendService.Xbox, 0) }, model.FilterOptions());
            Assert.True(model.Run(FriendsViewModel.FilterSet, FriendService.Xbox));
            Assert.Equal(FriendService.Xbox, model.SignInTo);
            Assert.Empty(model.List);
            model.Refresh();
            Assert.Equal(FriendService.Xbox, model.Filter); // stays while the player signs in
            // Signed in: the same filter lists them.
            signedOut.Clear();
            people.Add(new(FriendService.Xbox, "2", "Bo", null, false, null, null, null));
            model.Refresh();
            Assert.Null(model.SignInTo);
            Assert.Equal("Bo", Assert.Single(model.List).Name);
            // Nobody anywhere: the page itself offers to sign in, not a row of filters.
            people.Clear();
            signedOut.Add(FriendService.Xbox);
            Assert.Single(model.FilterOptions());
        }

        [Fact]
        public void AFailureIsTriedAgainSoonerAFewTimesForEachService()
        {
            var pace = new FriendsRefreshPace();
            long now = 1_000_000;
            bool DueAfter(long ms) => pace.Due(now + ms);
            void Refresh(params FriendService[] failed)
            {
                Assert.True(pace.Due(now));
                pace.Started(now);
                Assert.False(DueAfter(FriendsRefreshPace.EveryMs)); // one at a time
                Assert.False(pace.Ended(now, failed));
            }
            // Epic never can be read: sooner three times, then every 2 minutes.
            for (int i = 0; i < 3; i++)
            {
                Refresh(FriendService.Epic);
                Assert.False(DueAfter(FriendsRefreshPace.SoonerMs - 1));
                Assert.True(DueAfter(FriendsRefreshPace.SoonerMs));
                now += FriendsRefreshPace.SoonerMs;
            }
            Refresh(FriendService.Epic);
            Assert.False(DueAfter(FriendsRefreshPace.SoonerMs));
            Assert.True(DueAfter(FriendsRefreshPace.EveryMs));
            // That doesn't use up Xbox's.
            now += FriendsRefreshPace.EveryMs;
            Refresh(FriendService.Epic, FriendService.Xbox);
            Assert.True(DueAfter(FriendsRefreshPace.SoonerMs));
        }

        [Fact]
        public void AskingWhileARefreshRunsIsntForgotten()
        {
            var pace = new FriendsRefreshPace();
            pace.Started(0);
            pace.Soon();
            Assert.True(pace.Ended(20_000, new[] { FriendService.Epic }));
            Assert.True(pace.Due(20_000));
            pace.Started(20_000);
            Assert.False(pace.Ended(21_000, null)); // once
            Assert.False(pace.Due(50_000));
        }

        [Fact]
        public void AnXboxFriendWithMissingFieldsIsStillAFriend()
        {
            var answer = XboxFriendsData.Parse("""
                { "people": [
                  { "xuid": "1", "modernGamertag": "Ada", "presenceState": "Online", "isFollowedByCaller": true,
                    "presenceDetails": [ { "TitleName": "Home", "IsGame": false, "State": "Active" }, { "TitleName": "Hades", "IsGame": true, "State": "Active" } ] },
                  { "xuid": 2 },
                  { "xuid": "3", "gamertag": "Cy", "modernGamertag": null, "presenceState": null, "presenceDetails": null, "presenceText": 5, "lastSeenDateTimeUtc": "soon", "isFollowedByCaller": null },
                  { "xuid": "4", "gamertag": "Di", "presenceText": "Last seen 3h ago: Tunic", "presenceDetails": [ 1, null ] },
                  { "xuid": "5", "gamertag": "Eve", "isFollowedByCaller": false, "isFriend": true },
                  { "xuid": "6", "gamertag": "Not followed", "isFollowedByCaller": false },
                  { "gamertag": "Nobody" }, null ] }
                """, Now);
            Assert.Equal(8, answer?.People);
            var friends = answer!.Value.Friends;
            Assert.Equal(new[] { "Ada", "Xbox player", "Cy", "Di", "Eve" }, friends.Select(f => f.Gamertag));
            Assert.Equal("2", friends[1].Xuid);
            Assert.Equal("Hades", friends[0].Playing);
            Assert.False(friends[2].Online);
            Assert.Equal(("Tunic", Now.AddHours(-3)), (friends[3].LastGame, friends[3].LastSeen!.Value));
        }

        [Fact]
        public void AnAnswerWithoutAListIsNotAnEmptyList()
        {
            Assert.Empty(XboxFriendsData.Parse("""{ "people": [] }""", Now)!.Value.Friends);
            Assert.Null(XboxFriendsData.Parse("""{ "people": null }""", Now));
            Assert.Null(XboxFriendsData.Parse("{}", Now));
            Assert.Null(XboxFriendsData.Parse("<html>Sign in to the hotel's network</html>", Now));
            Assert.Null(XboxFriendsData.Parse("", Now));
        }

        [Theory]
        [InlineData("""{ "error": "invalid_grant", "error_description": "AADSTS70000: The grant has expired." }""", true)]
        [InlineData("""{ "error": "interaction_required" }""", true)]
        [InlineData("""{ "error": "temporarily_unavailable" }""", false)]
        [InlineData("""{ "error": "invalid_request" }""", false)]
        [InlineData("""{ "error": 5 }""", false)]
        [InlineData("<html>Bad request</html>", false)]
        [InlineData("", false)]
        public void OnlyMicrosoftSayingSoEndsTheXboxSignIn(string body, bool ends) =>
            Assert.Equal(ends, XboxSignInAnswers.EndsSignIn(body));
    }
}
