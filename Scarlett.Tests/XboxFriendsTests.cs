using Scarlett.Services.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Xbox Live's friends answer (peoplehub), read into what the Friends page shows.</summary>
    public sealed class XboxFriendsTests
    {
        private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

        private static List<XboxFriend> Read(params string[] people)
        {
            var answer = XboxFriendsData.Parse("{\"people\":[" + string.Join(",", people) + "]}", Now);
            Assert.True(answer != null, "The list of friends wasn't found.");
            return answer.Value.Friends;
        }

        [Fact]
        public void AFriendInAGameShowsTheGameNotTheDashboard()
        {
            var friend = Assert.Single(Read("""
                { "xuid": "2533274800000001", "gamertag": "Zoe1234", "modernGamertag": "Zoë", "displayPicRaw": "https://images.example/zoe.png",
                  "isFollowedByCaller": true, "presenceState": "Online", "presenceText": "Forza Horizon 6", "presenceDetails": [
                  { "IsGame": false, "State": "Active", "TitleName": "Home" }, { "IsGame": true, "State": "Active", "TitleName": "Forza Horizon 6" } ] }
                """));
            Assert.Equal(new XboxFriend("2533274800000001", "Zoë", "https://images.example/zoe.png", true, "Forza Horizon 6", "Forza Horizon 6", null), friend);
        }

        [Fact]
        public void AFriendOnlineWithoutAGamePlaysNothing()
        {
            var friends = Read(
                """{ "xuid": "1", "gamertag": "Dashboard", "presenceState": "Online", "presenceDetails": [ { "IsGame": true, "State": "Active", "TitleName": "Home" } ] }""",
                """{ "xuid": "2", "gamertag": "App", "presenceState": "Online", "presenceDetails": [ { "IsGame": false, "State": "Active", "TitleName": "Netflix" } ] }""",
                """{ "xuid": "3", "gamertag": "Left it open", "presenceState": "Online", "presenceDetails": [ { "IsGame": true, "State": "Inactive", "TitleName": "Halo Infinite" } ] }""");
            Assert.All(friends, friend => Assert.True(friend.Online && friend.Playing == null, $"{friend.Gamertag} shows as playing {friend.Playing}"));
            Assert.Null(friends[0].LastGame);
        }

        [Theory]
        [InlineData("Last seen 5m ago: Halo Infinite", 5, "Halo Infinite")]
        [InlineData("Last seen 3h ago: Halo Infinite", 180, "Halo Infinite")]
        [InlineData("Last seen 2d ago: Halo Infinite", 2880, "Halo Infinite")]
        [InlineData("Last seen 3h ago: Xbox App", 180, null)]
        [InlineData("Last seen 3h ago", 180, null)]
        public void AFriendOfflineShowsWhenTheyWereLastSeenAndTheirLastGame(string text, int minutesAgo, string? game)
        {
            var friend = Assert.Single(Read($$"""{ "xuid": "1", "gamertag": "Bob", "presenceState": "Offline", "presenceText": "{{text}}" }"""));
            Assert.False(friend.Online);
            Assert.Null(friend.Playing);
            Assert.Equal(game, friend.LastGame);
            Assert.Equal(Now.AddMinutes(-minutesAgo), friend.LastSeen);
        }

        [Fact]
        public void TheExactTimeXboxGivesCountsOverTheRoughOne()
        {
            var friend = Assert.Single(Read("""{ "xuid": "1", "gamertag": "Bob", "presenceState": "Offline", "presenceText": "Last seen 1d ago: Halo Infinite", "lastSeenDateTimeUtc": "2026-12-21T09:15:00Z" }"""));
            Assert.Equal(new DateTimeOffset(2026, 12, 21, 9, 15, 0, TimeSpan.Zero), friend.LastSeen);
        }

        [Fact]
        public void SomeoneThePlayerNoLongerFollowsIsNoFriendAndANamelessOneStillShows()
        {
            var friends = Read(
                """{ "xuid": "1", "gamertag": "Follows me", "isFollowedByCaller": false, "presenceState": "Online" }""",
                """{ "xuid": "2", "gamertag": "", "presenceState": "Offline", "presenceText": null, "presenceDetails": null }""");
            Assert.Equal(new[] { "Xbox player" }, friends.Select(friend => friend.Gamertag));
        }

        [Fact]
        public void AnAnswerWithoutAListIsAFailureAndNotAPlayerWithoutFriends()
        {
            foreach (var answer in new[] { "{}", """{ "people": null }""", """{ "people": {} }""", "[]", "<html></html>", "" })
                Assert.True(XboxFriendsData.Parse(answer, Now) == null, $"This answer reads as \"no friends\": {answer}");
            Assert.Empty(Read());
        }
    }
}
