using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Scarlett.Controls
{
    /// <summary>
    /// Button prompts that follow the input in use (<see cref="PadFace"/>) where they stand: when the faces change, each one on
    /// screen draws itself again, and one that is off it does so as it comes back. So nothing around them is built again: a
    /// question over a game stays open, and a panel kept for later needs no new build.
    /// UI thread.
    /// </summary>
    internal static class ButtonGlyph
    {
        private sealed class Prompt(FrameworkElement element, Action draw)
        {
            public readonly FrameworkElement Element = element;
            private ButtonFaces _drawn = PadFace.Faces;

            public void Follow()
            {
                if (_drawn == PadFace.Faces) return;
                _drawn = PadFace.Faces;
                draw();
            }
        }

        /// <summary>The prompts on screen now, or in a tree that is.</summary>
        private static readonly HashSet<Prompt> Showing = new();
        private static DispatcherQueue? _dispatcher;

        /// <summary>Draws now, and again whenever the faces are others than last drawn.</summary>
        internal static void Live(FrameworkElement element, Action draw)
        {
            if (_dispatcher == null)
            {
                _dispatcher = DispatcherQueue.GetForCurrentThread();
                PadFace.Changed += () => _dispatcher.TryEnqueue(FollowAll);
            }
            var prompt = new Prompt(element, draw);
            draw();
            element.Loaded += (_, _) => { Showing.Add(prompt); prompt.Follow(); };
            // Moved within the tree, it can hear of leaving after it is back.
            element.Unloaded += (_, _) => { if (!element.IsLoaded) Showing.Remove(prompt); };
            if (element.IsLoaded) Showing.Add(prompt);
        }

        private static void FollowAll()
        {
            // One whose window went without a word isn't kept.
            Showing.RemoveWhere(p => !p.Element.IsLoaded);
            foreach (var prompt in new List<Prompt>(Showing))
            {
                try { prompt.Follow(); }
                catch (Exception ex) { DebugLogger.Log($"[Hints] a prompt couldn't be drawn again: {ex.Message}"); }
            }
        }

        /// <summary>
        /// A glyph in <paramref name="ring"/> (its height, border and place are its maker's): <paramref name="pad"/> draws a
        /// controller's button in it, given the button as the faces spell it, and sets the ring's corners, padding, least
        /// width and content each time. The keyboard's keys are drawn here, the same for every maker: a box with the key's name.
        /// </summary>
        internal static Border Make(Border ring, string button, Action<Border, string> pad, Brush? ink = null)
        {
            Live(ring, () =>
            {
                if (PadFace.Keyboard && KeyText(button) is { } key) DrawKey(ring, key, ink);
                else pad(ring, PadFace.RemapText(button));
            });
            return ring;
        }

        /// <summary>The key's name for a button; null for one the keyboard has no key for (a handheld's Command Center).</summary>
        private static string? KeyText(string button) => button == "⊞" ? null : PadFace.RemapText(button);

        private static void DrawKey(Border ring, string key, Brush? ink)
        {
            ring.CornerRadius = Shape.CornerSmall;
            ring.MinWidth = double.IsNaN(ring.Height) ? 22 : ring.Height;
            ring.Padding = new Thickness(6, 0, 6, 0);
            var text = Letters(key);
            if (ink != null) text.Foreground = ink;
            ring.Child = text;
        }

        /// <summary>A button's name in its ring: the letters themselves are centred, not the line they stand in.</summary>
        internal static TextBlock Letters(string text) => new()
        {
            Text = text, FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight,
        };

        /// <summary>
        /// A round glyph drawn in XAML (RoundGlyph) with <paramref name="own"/> in it: the PlayStation mark in its place, or a
        /// key, for which the ring gives up its fixed width.
        /// </summary>
        internal static void Host(Border ring, string button, FrameworkElement own, double mark = 18, Func<bool>? dark = null) =>
            Live(ring, () => DrawHost(ring, button, own, mark, dark?.Invoke() == true));

        internal static void DrawHost(Border ring, string button, FrameworkElement own, double mark, bool dark)
        {
            if (PadFace.Keyboard)
            {
                ring.Width = double.NaN;
                DrawKey(ring, PadFace.RemapText(button), (own as TextBlock)?.Foreground ?? (own as IconElement)?.Foreground);
                return;
            }
            // Back to what its style says.
            ring.ClearValue(FrameworkElement.WidthProperty);
            ring.ClearValue(FrameworkElement.MinWidthProperty);
            ring.ClearValue(Border.CornerRadiusProperty);
            ring.ClearValue(Border.PaddingProperty);
            ring.Child = PlayStationGlyphs.Face(button, mark, dark) ?? PlayStationGlyphs.Symbol(button) ?? own;
        }

        /// <summary>A button's name written in XAML (LB, LT).</summary>
        internal static void Name(TextBlock text, string button) => Live(text, () => text.Text = PadFace.RemapText(button));

        private sealed class Said
        {
            public required string Sentence, Written;
        }

        private static readonly ConditionalWeakTable<TextBlock, Said> Sentences = new();

        /// <summary>
        /// Writes a sentence that names buttons as [A] (<see cref="PadFace.InWords"/>), and again when the faces change, unless
        /// the block says something else by then.
        /// </summary>
        internal static void Say(TextBlock text, string sentence)
        {
            if (Sentences.TryGetValue(text, out var said))
            {
                said.Sentence = sentence;
                text.Text = said.Written = PadFace.InWords(sentence);
                return;
            }
            var kept = new Said { Sentence = sentence, Written = text.Text };
            Sentences.Add(text, kept);
            Live(text, () => { if (text.Text == kept.Written) text.Text = kept.Written = PadFace.InWords(kept.Sentence); });
        }
    }
}
