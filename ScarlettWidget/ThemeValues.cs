using System.Collections.Generic;
using Windows.Data.Json;
using Windows.UI;
using Scarlett.Theming;

namespace ScarlettWidget
{
    /// <summary>
    /// A theme's values from Scarlett (state.json's "theme" block, written by Scarlett/Theming/WidgetTheme.cs), applied to
    /// the widget's own copy of Scarlett's tokens. A state without the block (Scarlett Default, or a Scarlett older than
    /// this widget) leaves the compiled values and the player's colour choices, exactly as before the block existed.
    /// UI thread only.
    /// </summary>
    internal static class ThemeValues
    {
        // The widget's compiled values for the tokens a theme can give it (all but the accent family and the highlight,
        // which are worked out again on every state), taken before any theme's are applied, to put back without one.
        private static readonly Dictionary<string, Color> OwnColors = new Dictionary<string, Color>();
        private static readonly Dictionary<string, double> OwnRadii = new Dictionary<string, double>();

        // The theme in use (null: none) and its ID and revision, so a block is only read again when it changed.
        private static WidgetTheme _theme;
        private static string _key = "";

        static ThemeValues()
        {
            foreach (var name in WidgetTheme.ColorNames)
                if (!IsAccentFamily(name)) OwnColors[name] = GetColor(name);
            foreach (var name in WidgetTheme.RadiusNames) OwnRadii[name] = GetRadius(name);
        }

        /// <summary>
        /// Takes the "theme" block of a state (null when there is none). True when the values other than the accent family
        /// and the highlight changed, so the page has to be built again; false for the same block as last time, which is
        /// all a running Scarlett sends until its theme changes.
        /// </summary>
        public static bool Use(JsonObject block)
        {
            string key = block == null ? "" : block.Str("id") + "|" + block.Str("rev");
            if (key == _key) return false;
            _key = key;
            var colors = block.Obj("colors");
            var radii = block.Obj("radii");
            _theme = block == null ? null : WidgetTheme.Read(block.Str("id"), name => colors.Str(name), name => radii.Num(name));
            foreach (var own in OwnColors)
                SetColor(own.Key, Palette.Argb(WidgetTheme.ColorOr(_theme, own.Key, ArgbOf(own.Value))));
            foreach (var own in OwnRadii)
                SetRadius(own.Key, WidgetTheme.RadiusOr(_theme, own.Key, own.Value));
            Log.Write(_theme == null ? "theme values: none" : "theme values: " + _theme.Id + " (" + _theme.ColorValues.Count + " colours, " + _theme.Radii.Count + " radii)");
            return true;
        }

        /// <summary>
        /// The accent family and the highlight from the player's choices in Scarlett (as Palette.ApplyChoices sets them),
        /// with the theme's own where it gives them: Scarlett shows a theme's over the player's.
        /// </summary>
        public static void ShowColors(string accent, string highlight)
        {
            Palette.Resolve(accent, highlight, out Color accentColor, out Color muted, out Color dim, out Color ring);
            Palette.SetAccentColors(Pick("accent", accentColor), Pick("accentMuted", muted), Pick("accentDim", dim), Pick("focusRing", ring));
        }

        private static Color Pick(string name, Color own) => _theme == null ? own : Palette.Argb(WidgetTheme.ColorOr(_theme, name, ArgbOf(own)));

        private static uint ArgbOf(Color c) => (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;

        private static bool IsAccentFamily(string name) => name == "accent" || name == "accentMuted" || name == "accentDim" || name == "focusRing";

        private static Color GetColor(string name)
        {
            switch (name)
            {
                case "background": return Palette.Background;
                case "surface": return Palette.Surface;
                case "surfaceRaised": return Palette.SurfaceRaised;
                case "surfaceFocused": return Palette.SurfaceFocused;
                case "divider": return Palette.Divider;
                case "text": return Palette.Text;
                case "textSecondary": return Palette.TextSecondary;
                default: return Palette.TextDim; // "textDim"
            }
        }

        private static void SetColor(string name, Color value)
        {
            switch (name)
            {
                case "background": Palette.Background = value; break;
                case "surface": Palette.Surface = value; break;
                case "surfaceRaised": Palette.SurfaceRaised = value; break;
                case "surfaceFocused": Palette.SurfaceFocused = value; break;
                case "divider": Palette.Divider = value; break;
                case "text": Palette.Text = value; break;
                case "textSecondary": Palette.TextSecondary = value; break;
                case "textDim": Palette.TextDim = value; break;
            }
        }

        private static double GetRadius(string name)
        {
            switch (name)
            {
                case "radiusSmall": return Shape.RadiusSmall;
                case "radiusMedium": return Shape.RadiusMedium;
                case "radiusLarge": return Shape.RadiusLarge;
                case "radiusXL": return Shape.RadiusXL;
                default: return Shape.RadiusXXL; // "radiusXXL"
            }
        }

        private static void SetRadius(string name, double value)
        {
            switch (name)
            {
                case "radiusSmall": Shape.RadiusSmall = value; break;
                case "radiusMedium": Shape.RadiusMedium = value; break;
                case "radiusLarge": Shape.RadiusLarge = value; break;
                case "radiusXL": Shape.RadiusXL = value; break;
                case "radiusXXL": Shape.RadiusXXL = value; break;
            }
        }
    }
}
