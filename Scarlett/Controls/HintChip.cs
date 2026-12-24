using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;

namespace Scarlett.Controls
{
    /// <summary>A button hint that can be clicked: it does what its button does here. It looks the same until the mouse is over it.</summary>
    internal static class HintChip
    {
        /// <param name="touch">By touch too (Back in a panel); the other hints take only the mouse.</param>
        /// <returns><paramref name="content"/> itself when its glyph stands for nothing one click could mean.</returns>
        internal static FrameworkElement Make(FrameworkElement content, string glyph, Action<PadButton> press, bool touch = false)
        {
            if (HintPress.Of(glyph) is not { } buttons) return content;
            var rest = new SolidColorBrush(Colors.Transparent);
            var hover = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Subtle));
            var hint = new Border
            {
                Child = content,
                CornerRadius = Shape.CornerXXL,
                Padding = Metrics.Hint.ChipInset,
                Margin = Metrics.Hint.ChipOutset,
                // Transparent rather than none, so the whole chip takes the click and not only the glyph and the text.
                Background = rest,
            };
            hint.PointerEntered += (_, e) => { if (touch || MouseChoice.IsMouse(e.Pointer.PointerDeviceType)) hint.Background = hover; };
            hint.PointerExited += (_, _) => hint.Background = rest;
            void Press(double x) => press(x < hint.ActualWidth / 2 ? buttons.Left : buttons.Right);
            hint.Tapped += (_, e) =>
            {
                if (!touch && !MouseChoice.IsMouse(e.PointerDeviceType)) return;
                e.Handled = true;
                Press(e.GetPosition(hint).X);
            };
            // Quick clicks on a hint of two buttons are steps, and each counts (Windows tells the second as DoubleTapped).
            if (buttons.Left != buttons.Right)
                hint.DoubleTapped += (_, e) =>
                {
                    if (!MouseChoice.IsMouse(e.PointerDeviceType)) return;
                    e.Handled = true;
                    Press(e.GetPosition(hint).X);
                };
            return hint;
        }
    }
}
