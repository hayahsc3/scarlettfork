using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Services;
using Scarlett.Theming;

namespace Scarlett.Controls
{
    /// <summary>
    /// The look of Scarlett's notifications, shared by <see cref="ShellNotice"/> and Sleep when idle's countdown
    /// (<see cref="IdleSleepNotice"/>): near-black glass with a hairline edge, a round well on the left holding the
    /// kind's icon (or a spinner while work runs), the words beside it. An error has a red edge, a red well and red words.
    /// Every colour is a palette token, so a theme restyles them. UI thread only.
    /// </summary>
    internal static class NoticeCard
    {
        // Design units (the Interface size scales them).
        public const double MinWidth = 320, MaxWidth = 560, MinHeight = 76;
        private const double WellSize = 44, RingSize = 24;

        /// <summary>The glyph a kind shows when the caller gives none (Segoe Fluent Icons: Info, Warning).</summary>
        public static string Glyph(NoticeKind kind) => kind == NoticeKind.Error ? "" : "";

        /// <summary>The notification's main line: wraps to at most three lines, in the kind's colour.</summary>
        public static TextBlock Title(string text, NoticeKind kind) => new()
        {
            Text = text, FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.SemiBold,
            Foreground = Palette.Paint(kind == NoticeKind.Error ? Palette.DangerText : Palette.Text),
            TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <summary>A quieter second line under the title (the idle countdown's "Press anything to stay awake").</summary>
        public static TextBlock Hint(string text) => new()
        {
            Text = text, FontSize = TypeRamp.Body, Foreground = Palette.Paint(Palette.TextTertiary),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <summary>The card around <paramref name="lines"/>, with the kind's well and <paramref name="glyph"/> in it.</summary>
        public static Border Build(NoticeKind kind, FrameworkElement lines, string? glyph = null)
        {
            bool error = kind == NoticeKind.Error;
            var well = new Grid { Width = WellSize, Height = WellSize, VerticalAlignment = VerticalAlignment.Center };
            well.Children.Add(new Ellipse { Fill = Palette.Paint(error ? Palette.Alpha(Palette.Danger, 0x40) : Palette.SurfaceRaised) });
            if (kind == NoticeKind.Working)
                well.Children.Add(new ProgressRing { Width = RingSize, Height = RingSize, IsActive = true, Foreground = Palette.AccentBrush });
            else
                well.Children.Add(new FontIcon
                {
                    Glyph = glyph ?? Glyph(kind), FontSize = TypeRamp.TitleSmall,
                    Foreground = error ? Palette.Paint(Palette.DangerText) : Palette.AccentBrush,
                });

            lines.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid { ColumnSpacing = 14, Margin = new Thickness(16, 14, 20, 14) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(lines, 1);
            row.Children.Add(well);
            row.Children.Add(lines);

            return new Border
            {
                MinHeight = MinHeight, CornerRadius = Theming.Shape.CornerXXL,
                Background = Palette.Paint(Palette.Alpha(Palette.Surface, 0xF0)),
                BorderBrush = Palette.Paint(error ? Palette.Danger : Palette.LightAt(Theming.Opacity.Fill)),
                BorderThickness = new Thickness(1), RequestedTheme = ElementTheme.Dark, Child = row,
            };
        }
    }
}
