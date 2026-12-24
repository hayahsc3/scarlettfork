using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Accounts → Steam chat: what turning on a chat its service doesn't approve of means, said before it can be
    /// turned on. "Not now" has the cursor, so nothing is agreed to by pressing A once too often. Turned on, the same page
    /// turns it off again.
    /// </summary>
    internal static class ChatConsentPanel
    {
        internal sealed record Point(string Glyph, string Title, string Body);

        /// <param name="option">A choice that goes with it, shown over the buttons; null for none.</param>
        public static void Open(SettingsSurface settings, string service, string title, IReadOnlyList<Point> points, bool on, Action<bool> turn, PadRow? option = null)
        {
            if (ThemePreview.Holds(PreviewGate.SignIn)) return;
            var panel = new PadPanel(PanelSide.Full, service, title, settingsRows: true);
            var said = new StackPanel { Spacing = 14, MaxWidth = 720, Margin = new Thickness(0, 0, 0, 16), HorizontalAlignment = HorizontalAlignment.Left };
            foreach (var point in points)
            {
                var line = new Grid { ColumnSpacing = 14 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.Children.Add(new FontIcon { Glyph = point.Glyph, FontSize = TypeRamp.Title, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                var words = new StackPanel { Spacing = 2 };
                words.Children.Add(new TextBlock { Text = point.Title, FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap });
                words.Children.Add(new TextBlock { Text = point.Body, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(words, 1);
                line.Children.Add(words);
                said.Children.Add(line);
            }
            panel.Extra = said;

            void End(bool to)
            {
                panel.Back?.Invoke();
                turn(to);
                settings.Refresh();
            }
            var rows = new List<PadRow>();
            if (option != null) rows.Add(option);
            rows.Add(on
                ? new PadRow { Label = L10n.Get("TurnOff"), Glyph = "\uE7E8", Invoke = () => End(false) }
                : new PadRow { Label = L10n.Get("NotNow"), Glyph = "\uE711", Invoke = () => panel.Back?.Invoke(), ChangesNothing = true });
            if (!on) rows.Add(new PadRow { Label = L10n.Get("TurnOn"), Glyph = "\uE73E", Invoke = () => End(true) });
            panel.List.SetRows(rows, option != null ? 1 : 0);
            settings.OpenPage(panel, title, wide: true);
        }
    }
}
