using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the YouTube app decides without any window: the address it opens (the TV site, or its search), the sites it may
    /// stay on, and the key each pad button becomes. No WinUI: linked into the tests.
    /// </summary>
    internal static class YouTubeRules
    {
        /// <summary>YouTube's TV site, the one made for a controller.</summary>
        public const string Home = "https://www.youtube.com/tv";

        /// <summary>The user agent the TV site answers to with its controller layout.</summary>
        public const string TvUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Cobalt/27.lts.3.1040976-gold (unlike Gecko) v8/13.8.258.54-jit gles Starboard/18, " +
            "Scarlett_TV_x8664_2026/1.0 (Scarlett, Windows) Scarlett/1.0";

        /// <summary>The TV site's search for <paramref name="query"/>; its Home when there is nothing to look for.</summary>
        public static string SearchUri(string? query)
        {
            query = query?.Trim();
            return string.IsNullOrEmpty(query) ? Home : Home + "#/search?q=" + Uri.EscapeDataString(query);
        }

        /// <summary>The search for how to get an achievement: "{game} {achievement} achievement guide".</summary>
        public static string AchievementSearch(string game, string achievement, string guideWord) =>
            $"{game} {achievement} {guideWord}".Trim();

        private static readonly string[] Domains =
            { "youtube.com", "youtu.be", "google.com", "gstatic.com", "googlevideo.com", "ytimg.com", "googleusercontent.com", "ggpht.com", "youtube-nocookie.com" };

        /// <summary>Whether the app may go to <paramref name="uri"/>: https on YouTube's or Google's own sites (sign-in included).</summary>
        public static bool Allowed(string? uri)
        {
            if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
            if (u.Scheme == "about" || u.Scheme == "blob" || u.Scheme == "data") return true;
            if (u.Scheme != Uri.UriSchemeHttps) return false;
            string host = u.Host.ToLowerInvariant();
            foreach (var d in Domains)
                if (host == d || host.EndsWith("." + d, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>A key the page is sent: DOM <c>key</c>, <c>code</c> and the legacy key code the TV site reads.</summary>
        public readonly record struct Key(string Name, string Code, int KeyCode);

        /// <summary>The key a pad button becomes, or null for the ones the app keeps (View closes it).</summary>
        public static Key? KeyFor(string button) => button switch
        {
            "Up" => new("ArrowUp", "ArrowUp", 38),
            "Down" => new("ArrowDown", "ArrowDown", 40),
            "Left" => new("ArrowLeft", "ArrowLeft", 37),
            "Right" => new("ArrowRight", "ArrowRight", 39),
            "A" => new("Enter", "Enter", 13),
            "B" => new("Escape", "Escape", 27),
            "X" => new("MediaPlayPause", "MediaPlayPause", 179),
            "LT" => new("MediaRewind", "MediaRewind", 412),
            "RT" => new("MediaFastForward", "MediaFastForward", 417),
            "LB" => new("PageUp", "PageUp", 33),
            "RB" => new("PageDown", "PageDown", 34),
            _ => null,
        };

        /// <summary>The DevTools call that presses and releases <paramref name="key"/>: its two parameter sets, down then up.</summary>
        public static IReadOnlyList<string> KeyEvents(Key key)
        {
            string common = $"\"key\":\"{key.Name}\",\"code\":\"{key.Code}\",\"windowsVirtualKeyCode\":{key.KeyCode},\"nativeVirtualKeyCode\":{key.KeyCode}";
            return new[]
            {
                "{\"type\":\"rawKeyDown\"," + common + "}",
                "{\"type\":\"keyUp\"," + common + "}",
            };
        }

        /// <summary>Runs on every page the app loads: hides the mouse cursor, which has no place in a controller app.</summary>
        public const string PageScript = "(function(){var s=document.createElement('style');s.textContent='*{cursor:none!important}';" +
            "(document.head||document.documentElement).appendChild(s);})();";
    }
}
