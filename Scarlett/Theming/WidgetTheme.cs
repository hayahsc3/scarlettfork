#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
#if !WINDOWS_UWP
using System.Text.Json.Nodes;
#endif

// The theme values Scarlett sends the Command Center widget in state.json (docs/layout-renderer.md, "The overlay and the
// widget"). Like Palette.cs this file uses only plain .NET types and C# 8, so the widget (a UWP app inside Game Bar)
// compiles the same file and both sides agree on the names and the format. Only the part that writes the block with
// System.Text.Json is Scarlett's own.
namespace Scarlett.Theming
{
    /// <summary>
    /// A theme's values for the Command Center widget, as Scarlett applied them: colors as ARGB and radii in pixels, for
    /// the tokens in <see cref="ColorNames"/> and <see cref="RadiusNames"/> that a theme gives. state.json carries them as
    /// its "theme" block only while a theme gives any. Without the block (Scarlett Default, or a Scarlett older than the
    /// widget) the widget keeps its compiled values and works the accent family out from the player's choice IDs, which
    /// stay in the file for widgets older than Scarlett.
    /// </summary>
    public sealed class WidgetTheme
    {
        /// <summary>The color tokens the widget takes from a theme.</summary>
        public static readonly string[] ColorNames =
        {
            "background", "surface", "surfaceRaised", "surfaceFocused", "divider", "text", "textSecondary", "textDim",
            "accent", "accentMuted", "accentDim", "focusRing",
        };

        /// <summary>The radius tokens the widget takes from a theme.</summary>
        public static readonly string[] RadiusNames = { "radiusSmall", "radiusMedium", "radiusLarge", "radiusXL", "radiusXXL" };

        /// <summary>The largest radius the widget takes: anything above is no corner a tile or a sheet can have.</summary>
        public const double MaxRadius = 100;

        /// <summary>The theme the values come from (its package ID).</summary>
        public string Id { get; }

        /// <summary>
        /// Changes whenever a value does, and only then (the same values give the same revision in every run), so the
        /// widget builds its page again only for new values.
        /// </summary>
        public string Revision { get; }

        public IReadOnlyDictionary<string, uint> ColorValues { get; }
        public IReadOnlyDictionary<string, double> Radii { get; }

        private WidgetTheme(string id, Dictionary<string, uint> colors, Dictionary<string, double> radii)
        {
            Id = id ?? "";
            ColorValues = colors;
            Radii = radii;
            Revision = RevisionOf(colors, radii);
        }

        /// <summary>
        /// The block for a theme's values: the colors and radii it gives among the widget's tokens, in the order of
        /// <see cref="ColorNames"/> and <see cref="RadiusNames"/>; any other name and any radius out of range is left out.
        /// Null when nothing is left, so no block is written.
        /// </summary>
        public static WidgetTheme From(string id, IEnumerable<KeyValuePair<string, uint>> colors, IEnumerable<KeyValuePair<string, double>> radii)
        {
            var givenColors = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var pair in colors) givenColors[pair.Key] = pair.Value;
            var givenRadii = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var pair in radii) givenRadii[pair.Key] = pair.Value;
            return Make(id, name => givenColors.TryGetValue(name, out uint argb) ? argb : (uint?)null,
                name => givenRadii.TryGetValue(name, out double r) ? r : (double?)null);
        }

        /// <summary>
        /// Reads a "theme" block back (the widget): <paramref name="color"/> gives the text of a color by name (null when
        /// the block has none) and <paramref name="radius"/> a radius. A color that isn't "#AARRGGBB", a radius out of
        /// range and any name the widget doesn't know are skipped. Null when no value is left: the widget's own values.
        /// </summary>
        public static WidgetTheme Read(string id, Func<string, string> color, Func<string, double?> radius) =>
            Make(id, name => TryParseHex(color(name), out uint argb) ? argb : (uint?)null, radius);

        private static WidgetTheme Make(string id, Func<string, uint?> color, Func<string, double?> radius)
        {
            var colors = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var name in ColorNames)
                if (color(name) is uint argb) colors[name] = argb;
            var radii = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var name in RadiusNames)
                if (radius(name) is double r && r >= 0 && r <= MaxRadius) radii[name] = r;
            return colors.Count == 0 && radii.Count == 0 ? null : new WidgetTheme(id, colors, radii);
        }

        /// <summary>The theme's color for a token, or <paramref name="own"/> when it gives none (or there is no theme).</summary>
        public static uint ColorOr(WidgetTheme theme, string name, uint own) =>
            theme != null && theme.ColorValues.TryGetValue(name, out uint argb) ? argb : own;

        /// <summary>The theme's radius for a token, or <paramref name="own"/> when it gives none (or there is no theme).</summary>
        public static double RadiusOr(WidgetTheme theme, string name, double own) =>
            theme != null && theme.Radii.TryGetValue(name, out double r) ? r : own;

        /// <summary>A color as state.json writes it: "#AARRGGBB".</summary>
        public static string Hex(uint argb) => "#" + argb.ToString("X8", CultureInfo.InvariantCulture);

        /// <summary>Reads "#AARRGGBB" (exactly that form).</summary>
        public static bool TryParseHex(string text, out uint argb)
        {
            argb = 0;
            return text != null && text.Length == 9 && text[0] == '#'
                && uint.TryParse(text.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out argb);
        }

        // FNV-1a over the values in a fixed order, as eight hex digits: stable from run to run, unlike string.GetHashCode.
        private static string RevisionOf(Dictionary<string, uint> colors, Dictionary<string, double> radii)
        {
            uint hash = 2166136261;
            void Add(string text)
            {
                foreach (char c in text)
                {
                    hash ^= c;
                    hash *= 16777619;
                }
            }
            foreach (var name in ColorNames)
                if (colors.TryGetValue(name, out uint argb)) Add(name + "=" + Hex(argb) + ";");
            foreach (var name in RadiusNames)
                if (radii.TryGetValue(name, out double r)) Add(name + "=" + r.ToString("R", CultureInfo.InvariantCulture) + ";");
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }

#if !WINDOWS_UWP
        /// <summary>The "theme" block of state.json: {"id", "rev", "colors": {name: "#AARRGGBB"}, "radii": {name: pixels}}.</summary>
        public JsonObject ToJson()
        {
            var colors = new JsonObject();
            foreach (var name in ColorNames)
                if (ColorValues.TryGetValue(name, out uint argb)) colors[name] = Hex(argb);
            var radii = new JsonObject();
            foreach (var name in RadiusNames)
                if (Radii.TryGetValue(name, out double r)) radii[name] = r;
            return new JsonObject { ["id"] = Id, ["rev"] = Revision, ["colors"] = colors, ["radii"] = radii };
        }
#endif
    }
}
