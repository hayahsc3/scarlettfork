using Scarlett.Layout;
using Scarlett.Theming;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The theme values the Command Center widget is sent (docs/layout-renderer.md, "The overlay and the widget"): which
    /// of a theme's values go and when none do, the "theme" block of state.json as Scarlett writes it and as the widget
    /// reads it back, and both mixes of versions: a widget older than Scarlett reading a state with the block, and one
    /// newer than Scarlett reading a state without it.
    /// </summary>
    public sealed class WidgetThemeTests
    {
        private static TokenValues Values(string themeJson)
        {
            var problems = new List<LayoutProblem>();
            var theme = LayoutParser.ParseTheme("theme.json", themeJson, problems);
            Assert.DoesNotContain(problems, p => p.IsError);
            return TokenValues.From(theme!.Tokens);
        }

        private static readonly TokenValues Themed = Values("""
            {
              "colors": { "accent": "#FFB547", "focusRing": "#FFFFB547", "surfaceRaised": "#2C2438", "text": "#F0F0F0", "warning": "#FF0000" },
              "radii": { "radiusMedium": 14, "radiusLarge": 18 },
              "type": { "body": 15 }
            }
            """);

        /// <summary>The widget's side of reading a block: the same lookups ThemeValues.Use makes, on a parsed state.</summary>
        private static WidgetTheme? Read(JsonObject state)
        {
            if (state["theme"] is not JsonObject block) return null;
            var colors = block["colors"] as JsonObject;
            var radii = block["radii"] as JsonObject;
            return WidgetTheme.Read((string?)block["id"], name => colors?[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null,
                name => radii?[name] is JsonValue v && v.TryGetValue<double>(out var r) ? r : null);
        }

        private static (string, T)[] Pairs<T>(IReadOnlyDictionary<string, T> values) => values.Select(p => (p.Key, p.Value)).ToArray();

        /// <summary>A state as CommandCenterBridge writes it, sent through text as the file is.</summary>
        private static JsonObject State(WidgetTheme? theme)
        {
            var state = new JsonObject { ["v"] = 1, ["accent"] = "blue", ["highlight"] = "accent", ["scarlett"] = true };
            if (theme != null) state["theme"] = theme.ToJson();
            return (JsonObject)JsonNode.Parse(state.ToJsonString())!;
        }

        [Fact]
        public void ScarlettDefaultSendsNothing()
        {
            Assert.Null(TokenValues.ForWidget(null, TokenValues.None, null, TokenValues.None));
            Assert.Null(TokenValues.ForWidget(ThemeLoader.DefaultId, TokenValues.None, ThemeLoader.DefaultId, TokenValues.None));
            // A theme whose values are none the widget takes sends nothing either.
            Assert.Null(TokenValues.ForWidget("x.y", Values("""{ "type": { "body": 15 }, "colors": { "warning": "#FF0000" } }"""), null, TokenValues.None));
        }

        [Fact]
        public void StartValuesGoWithoutTheAccentFamily()
        {
            // Applied at start only: the accent family and the highlight are applied live, from the theme applied now.
            var theme = TokenValues.ForWidget("x.start", Themed, null, TokenValues.None)!;
            Assert.Equal("x.start", theme.Id);
            Assert.Equal(new[] { "surfaceRaised", "text" }, theme.ColorValues.Keys.ToArray());
            Assert.Equal(0xFF2C2438u, theme.ColorValues["surfaceRaised"]);
            Assert.Equal(0xFFF0F0F0u, theme.ColorValues["text"]);
            Assert.Equal(new[] { ("radiusMedium", 14.0), ("radiusLarge", 18.0) }, Pairs(theme.Radii));
        }

        [Fact]
        public void LiveAccentFamilyGoesOverThePlayersChoice()
        {
            var theme = TokenValues.ForWidget("x.start", TokenValues.None, "x.live", Themed)!;
            Assert.Equal("x.live", theme.Id);
            Assert.Equal(new[] { "accent", "focusRing" }, theme.ColorValues.Keys.ToArray());
            Assert.Empty(theme.Radii);
            // Where the theme gives a value it is shown; where it doesn't (accentMuted), and without a theme, the
            // player's choice is.
            Assert.Equal(0xFFFFB547u, WidgetTheme.ColorOr(theme, "accent", 0xFF0078D4u));
            Assert.Equal(0xFF0078D4u, WidgetTheme.ColorOr(theme, "accentMuted", 0xFF0078D4u));
            Assert.Equal(0xFF0078D4u, WidgetTheme.ColorOr(null, "accent", 0xFF0078D4u));
            Assert.Equal(8.0, WidgetTheme.RadiusOr(theme, "radiusMedium", 8));
        }

        [Fact]
        public void BothThemesTogether()
        {
            var theme = TokenValues.ForWidget("x.start", Themed, "x.live", Themed)!;
            Assert.Equal(new[] { "surfaceRaised", "text", "accent", "focusRing" }.OrderBy(n => n), theme.ColorValues.Keys.OrderBy(n => n));
            Assert.Equal(2, theme.Radii.Count);
        }

        [Fact]
        public void RevisionFollowsTheValuesOnly()
        {
            var a = TokenValues.ForWidget("x.a", Themed, null, TokenValues.None)!;
            var b = TokenValues.ForWidget("x.b", Themed, null, TokenValues.None)!;
            var other = TokenValues.ForWidget("x.a", Values("""{ "colors": { "text": "#F0F0F1" }, "radii": { "radiusMedium": 14, "radiusLarge": 18 } }"""), null, TokenValues.None)!;
            Assert.Equal(a.Revision, b.Revision);
            Assert.NotEqual(a.Revision, other.Revision);
            Assert.Matches("^[0-9a-f]{8}$", a.Revision);
        }

        [Fact]
        public void WrittenBlockReadsBackTheSame()
        {
            var sent = TokenValues.ForWidget("x.start", Themed, "x.live", Themed)!;
            var state = State(sent);
            var block = (JsonObject)state["theme"]!;
            Assert.Equal("#FF2C2438", (string?)block["colors"]!["surfaceRaised"]);
            Assert.Equal(sent.Revision, (string?)block["rev"]);
            var read = Read(state)!;
            Assert.Equal(sent.Id, read.Id);
            Assert.Equal(sent.Revision, read.Revision);
            Assert.Equal(Pairs(sent.ColorValues), Pairs(read.ColorValues));
            Assert.Equal(Pairs(sent.Radii), Pairs(read.Radii));
        }

        [Fact]
        public void OlderWidgetReadsTheNewStateAsBefore()
        {
            // An older widget reads "accent" and "highlight" and nothing of "theme": they are written as they always were,
            // and the block is one key of its own beside them.
            var withTheme = State(TokenValues.ForWidget("x.start", Themed, "x.live", Themed));
            var without = State(null);
            Assert.Equal((string?)without["accent"], (string?)withTheme["accent"]);
            Assert.Equal((string?)without["highlight"], (string?)withTheme["highlight"]);
            Assert.Equal(without.Select(p => p.Key).Append("theme"), withTheme.Select(p => p.Key));
        }

        [Fact]
        public void NewerWidgetReadsAnOldStateAsItsOwnValues()
        {
            // A Scarlett older than the widget (or one under Scarlett Default) writes no block: no theme, so every value is
            // the widget's own and the accent family the player's choice.
            Assert.Null(Read(State(null)));
            Assert.Equal(0xFF0078D4u, WidgetTheme.ColorOr(null, "accent", 0xFF0078D4u));
            Assert.Equal(12.0, WidgetTheme.RadiusOr(null, "radiusXL", 12));
        }

        [Fact]
        public void ReadingSkipsWhatTheWidgetCantUse()
        {
            var state = JsonNode.Parse("""
                { "theme": { "id": "x.y", "rev": "00000000",
                  "colors": { "text": "#FFF", "surface": "#FF101010", "accent": "red", "bogus": "#FF000000", "divider": 3 },
                  "radii": { "radiusSmall": -1, "radiusMedium": 1000, "radiusLarge": 18, "radiusHuge": 4 } } }
                """)!.AsObject();
            var read = Read(state)!;
            Assert.Equal(new[] { ("surface", 0xFF101010u) }, Pairs(read.ColorValues));
            Assert.Equal(new[] { ("radiusLarge", 18.0) }, Pairs(read.Radii));
            // Nothing usable: no theme at all.
            Assert.Null(Read(JsonNode.Parse("""{ "theme": { "id": "x.y", "colors": { "text": "white" } } }""")!.AsObject()));
            Assert.True(WidgetTheme.TryParseHex("#80FFB547", out uint argb));
            Assert.Equal(0x80FFB547u, argb);
            Assert.False(WidgetTheme.TryParseHex("#+0FFB547", out _));
        }
    }
}
