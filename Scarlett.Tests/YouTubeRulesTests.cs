using Scarlett.Surfaces;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The YouTube app's rules: where it opens, where it may go, and what each pad button sends the page.</summary>
    public class YouTubeRulesTests
    {
        [Fact]
        public void No_search_opens_the_tv_home_and_a_search_is_escaped()
        {
            Assert.Equal(YouTubeRules.Home, YouTubeRules.SearchUri(null));
            Assert.Equal(YouTubeRules.Home, YouTubeRules.SearchUri("   "));
            Assert.Equal(YouTubeRules.Home + "#/search?q=Hades%20Heat%20Sink%20guide", YouTubeRules.SearchUri(" Hades Heat Sink guide "));
            Assert.Equal(YouTubeRules.Home + "#/search?q=a%26b%3Dc", YouTubeRules.SearchUri("a&b=c"));
        }

        [Fact]
        public void The_achievement_search_names_the_game_and_the_achievement()
        {
            Assert.Equal("Hades Heat Sink achievement guide", YouTubeRules.AchievementSearch("Hades", "Heat Sink", "achievement guide"));
        }

        [Theory]
        [InlineData("https://www.youtube.com/tv", true)]
        [InlineData("https://accounts.google.com/signin", true)]
        [InlineData("https://rr3---sn-x.googlevideo.com/videoplayback", true)]
        [InlineData("https://i.ytimg.com/vi/x/hq.jpg", true)]
        [InlineData("about:blank", true)]
        [InlineData("http://www.youtube.com/tv", false)]
        [InlineData("https://evil-youtube.com/tv", false)]
        [InlineData("https://youtube.com.evil.example/", false)]
        [InlineData("https://example.com/", false)]
        [InlineData("file:///C:/Windows/win.ini", false)]
        [InlineData("not a uri", false)]
        [InlineData(null, false)]
        public void It_only_goes_to_youtube_and_google(string? uri, bool allowed) => Assert.Equal(allowed, YouTubeRules.Allowed(uri));

        [Theory]
        [InlineData("Up", "ArrowUp", 38)] [InlineData("Down", "ArrowDown", 40)] [InlineData("Left", "ArrowLeft", 37)] [InlineData("Right", "ArrowRight", 39)]
        [InlineData("A", "Enter", 13)] [InlineData("B", "Escape", 27)]
        public void Pad_buttons_become_the_keys_the_site_reads(string button, string name, int code)
        {
            var key = YouTubeRules.KeyFor(button);
            Assert.NotNull(key);
            Assert.Equal(name, key!.Value.Name);
            Assert.Equal(code, key.Value.KeyCode);
        }

        [Theory]
        [InlineData("View")] [InlineData("Menu")] [InlineData("Nonsense")]
        public void The_buttons_the_app_keeps_send_nothing(string button) => Assert.Null(YouTubeRules.KeyFor(button));

        [Fact]
        public void A_key_is_pressed_then_released_as_valid_json()
        {
            var events = YouTubeRules.KeyEvents(YouTubeRules.KeyFor("A")!.Value);
            Assert.Equal(2, events.Count);
            foreach (var json in events) using (System.Text.Json.JsonDocument.Parse(json)) { }
            Assert.Contains("rawKeyDown", events[0]);
            Assert.Contains("keyUp", events[1]);
        }
    }
}
