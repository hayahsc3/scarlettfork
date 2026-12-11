using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>
    /// The PlayStation faces Scarlett's prompts draw while the PlayStation pad's faces are the ones
    /// showing (see <see cref="Services.PadFace"/>). The ring around a prompt stays Scarlett's own,
    /// so a hint looks the same whatever pad it is drawn for: what changes inside it is the mark.
    /// The marks are cropped out of the pack's solid button discs — the pack knocks the glyph out of
    /// a disc and draws a ring of its own around it — and the Create and Options symbols are the
    /// pack's as they are. Icons: "PS5 Button Icons and Controls" by Zacksly, CC BY 3.0
    /// (https://zacksly.itch.io — see THIRD-PARTY-NOTICES.md).
    /// </summary>
    static class PlayStationGlyphs
    {
        /// <summary>A face button's mark (✕ ○ □ △) as an image — but only while the PlayStation
        /// faces are the ones showing: with the Xbox faces up, null, so every prompt draws its own
        /// mark. dark picks the pack's black marks, for the few prompts drawn in dark ink on a
        /// light fill.</summary>
        internal static FrameworkElement? Face(string key, double size = 18, bool dark = false)
        {
            if (!PadFace.PlayStation) return null;
            return key switch
            {
                "A" => Mark("cross", size, dark),
                "B" => Mark("circle", size, dark),
                "X" => Mark("square", size, dark),
                "Y" => Mark("triangle", size, dark),
                _ => null,
            };
        }

        /// <summary>The Options and Create symbols, where the Xbox prompts show ≡ and ⧉ — while the
        /// PlayStation faces are showing, and null otherwise, as <see cref="Face"/> is.</summary>
        internal static FrameworkElement? Symbol(string key)
        {
            if (!PadFace.PlayStation) return null;
            return key switch
            {
                "≡" => Mark("options", 16),
                "⧉" => Mark("create", 16),
                _ => null,
            };
        }

        // One decoded mark per pack image, shared by every prompt: the size a prompt draws a mark at
        // lives on the Image, not on its source, so a footer rebuilt as the tabs change and the menu
        // rebuilt as the pad's faces flip decode nothing anew.
        private static readonly Dictionary<string, BitmapImage> Marks = new();

        private static Image Mark(string name, double size, bool dark = false)
        {
            string file = name + (dark ? "-dark" : "");
            if (!Marks.TryGetValue(file, out var source))
                Marks[file] = source = new BitmapImage(new Uri($"ms-appx:///Assets/ButtonGlyphs/{file}.png"));
            return new Image { Source = source, Width = size, Height = size, Stretch = Stretch.Uniform };
        }
    }
}
