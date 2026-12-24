using Scarlett.Services.Library;
using System;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Steam's friends page, owned games answer and list of accounts, read into what Friends and the Library show.</summary>
    public sealed class SteamCommunityPagesTests
    {
        private static string Card(string id, string persona, string name, string? game = null) => $"""
            <div class="selectable friend_block_v2 persona {persona}" id="fr_{id}" data-steamid="{id}" data-search="{name} ; ">
              <div class="indicator select_friend"><input class="select_friend_checkbox" type="checkbox"></div>
              <a class="selectable_overlay" data-container="#fr_{id}" href="https://steamcommunity.com/profiles/{id}"></a>
              <div class="player_avatar friend_block_link_overlay {persona}"><img src="https://avatars.steamstatic.com/{id}_medium.jpg"></div>
              <div class="friend_block_content">{name}<br><span class="friend_small_text">{(game == null ? "" : $"<span class=\"friend_game_link\">{game}</span>")}</span></div>
            </div>
            """;

        private static string Page(params string[] cards) => "<html><div id=\"search_results\" class=\"profile_friends search_results\">" + string.Concat(cards) + "</div></html>";

        [Fact]
        public void EveryFriendShowsWithTheirOwnStatusGameAndPicture()
        {
            var friends = SteamCommunity.ParseFriends(Page(
                Card("76561198000000001", "in-game", "Zo&#235; &amp; Co", "Hades II"),
                Card("76561198000000002", "in-game", "Hides the game"), // the next one's game isn't theirs
                Card("76561198000000003", "in-game", "Bob", "Dota 2"),
                Card("76561198000000004", "online", "Carol"),
                Card("76561198000000005", "offline", "Dave"),
                Card("76561198000000006", "something new", "Eve")));

            Assert.Equal(new[]
            {
                new SteamCommunity.Friend("76561198000000001", "Zoë & Co", "Playing Hades II", "Hades II", "https://avatars.steamstatic.com/76561198000000001_full.jpg"),
                new SteamCommunity.Friend("76561198000000002", "Hides the game", "In game", null, "https://avatars.steamstatic.com/76561198000000002_full.jpg"),
                new SteamCommunity.Friend("76561198000000003", "Bob", "Playing Dota 2", "Dota 2", "https://avatars.steamstatic.com/76561198000000003_full.jpg"),
                new SteamCommunity.Friend("76561198000000004", "Carol", "Online", null, "https://avatars.steamstatic.com/76561198000000004_full.jpg"),
                new SteamCommunity.Friend("76561198000000005", "Dave", "Offline", null, "https://avatars.steamstatic.com/76561198000000005_full.jpg"),
                new SteamCommunity.Friend("76561198000000006", "Eve", "Status unavailable", null, "https://avatars.steamstatic.com/76561198000000006_full.jpg"),
            }, friends);
        }

        [Fact]
        public void NoFriendsIsAnEmptyListButASignInPageIsNoAnswer()
        {
            Assert.Empty(SteamCommunity.ParseFriends(Page())!);
            Assert.Null(SteamCommunity.ParseFriends("<html><title>Sign In</title><div class=\"login_form\"></div></html>"));
            Assert.Null(SteamCommunity.ParseFriends(""));
        }

        [Fact]
        public void OwnedGamesAreReadWithTheirNames()
        {
            Assert.Equal(new[] { ("440", "Team Fortress 2"), ("3000000001", "原神") }, SteamCommunity.ParseOwnedGames("""
                {"response":{"game_count":4,"games":[{"appid":440,"name":"Team Fortress 2","playtime_forever":12},{"appid":3000000001,"name":"原神"},
                  {"appid":5,"name":""},{"appid":6}]}}
                """));
        }

        [Fact]
        public void AnAnswerWithoutAListIsNotAnEmptyLibrary()
        {
            // What Steam gives for a private profile or a token of another account: not "owns nothing", which would clear the Library.
            Assert.Null(SteamCommunity.ParseOwnedGames("""{"response":{}}"""));
            Assert.Null(SteamCommunity.ParseOwnedGames("""{}"""));
            Assert.Empty(SteamCommunity.ParseOwnedGames("""{"response":{"game_count":0,"games":[]}}""")!);
        }

        private static string Users(params (string Id, string MostRecent)[] users) =>
            "\"users\"\n{\n" + string.Concat(Array.ConvertAll(users, user =>
                $"\t\"{user.Id}\"\n\t{{\n\t\t\"AccountName\"\t\t\"name\"\n\t\t\"MostRecent\"\t\t\"{user.MostRecent}\"\n\t}}\n")) + "}\n";

        private static string? LocalUser(string loginUsers)
        {
            Assert.True(SteamCommunity.TryLocalUser(loginUsers, out string? user), "The list of accounts wasn't found.");
            return user;
        }

        [Fact]
        public void TheAccountIsTheOneSteamUsedLastOrTheOnlyOne()
        {
            Assert.Equal("76561198000000002", LocalUser(Users(("76561198000000001", "0"), ("76561198000000002", "1"), ("76561198000000003", "0"))));
            Assert.Equal("76561198000000001", LocalUser(Users(("76561198000000001", "0"))));
        }

        [Fact]
        public void WithoutALastAccountNoneIsGuessed()
        {
            // Guessing would show one player's friends and games to another.
            Assert.Null(LocalUser(Users(("76561198000000001", "0"), ("76561198000000002", "0"))));
            Assert.Null(LocalUser(Users(("12345", "1"))));
        }

        [Fact]
        public void AListOfAccountsCaughtHalfWrittenIsNotAListWithoutOne()
        {
            // Steam writes the file anew at each sign-in. False keeps the account read before; true with none would sign the player out.
            Assert.False(SteamCommunity.TryLocalUser("", out _));
            Assert.False(SteamCommunity.TryLocalUser("\"use", out _));
            Assert.True(SteamCommunity.TryLocalUser(Users(), out string? none));
            Assert.Null(none);
        }
    }
}
