using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The place under a friend's banner while their service's chat is off and can be turned on (Steam, Epic): what turning it on
    /// means, with "Turn on" right there. X gives it the controller, with the cursor on "Not now", so nothing is agreed to
    /// by pressing A once too often; Left and Right move, Up and Down scroll, B goes back to the friends. A touch on "Turn
    /// on" counts at once, as the words are over it.
    /// </summary>
    internal sealed class ChatOfferView
    {
        private static readonly SolidColorBrush NoRing = new(Colors.Transparent);
        private const double ChipHeight = 42, ScrollStep = 100, BrowsingOpacity = 0.55;

        private readonly IShellHost _host;
        private readonly Action _turnOn, _closed;
        private readonly ScrollViewer _scroll;
        private readonly StackPanel _choices = new() { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(20, 8, 20, 18), Opacity = BrowsingOpacity };
        private readonly Border[] _chips;
        private int _focus;

        /// <param name="points">What it means: an icon, a line, and more about it (null for none).</param>
        public ChatOfferView(IShellHost host, Person friend, string title, IReadOnlyList<(string Glyph, string Title, string? Body)> points, Action turnOn, Action closed)
        {
            _host = host;
            Friend = friend;
            _turnOn = turnOn;
            _closed = closed;
            var said = new StackPanel { Spacing = 10, MaxWidth = 620, Padding = new Thickness(20, 14, 20, 6), HorizontalAlignment = HorizontalAlignment.Left };
            said.Children.Add(new TextBlock { Text = title, FontSize = TypeRamp.Title, FontWeight = TypeRamp.SemiBold, TextWrapping = TextWrapping.Wrap });
            foreach (var (glyph, point, body) in points)
            {
                var line = new Grid { ColumnSpacing = 12 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.Body, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) });
                var words = new StackPanel();
                words.Children.Add(new TextBlock { Text = point, FontSize = TypeRamp.Body, TextWrapping = TextWrapping.Wrap });
                if (body != null) words.Children.Add(new TextBlock { Text = body, FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap });
                Grid.SetColumn(words, 1);
                line.Children.Add(words);
                said.Children.Add(line);
            }
            _scroll = new ScrollViewer
            {
                Content = said, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Enabled,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
            // The banner shrinks as the page is entered: whether it all fits is known only then.
            _scroll.SizeChanged += (_, _) => { if (Active) _host.UpdateFooter(); };
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Children.Add(_scroll);
            _chips = new[] { Chip("NotNow", Close), Chip("TurnOn", TurnOn) };
            foreach (var chip in _chips) _choices.Children.Add(chip);
            Grid.SetRow(_choices, 1);
            root.Children.Add(_choices);
            View = root;
        }

        public FrameworkElement View { get; }
        public Person Friend { get; }

        /// <summary>It has the controller.</summary>
        public bool Active { get; private set; }

        public void Enter()
        {
            Active = true;
            _focus = 0;
            _choices.Opacity = 1;
            RefreshFocus();
        }

        public void Leave()
        {
            Active = false;
            _choices.Opacity = BrowsingOpacity;
            _scroll.ChangeView(null, 0, null);
            RefreshFocus();
        }

        public bool HandleInput(PadButton button)
        {
            // Everything until B is this page's: nothing falls through to the list beside it.
            switch (button)
            {
                case PadButton.Left when _focus > 0:
                case PadButton.Right when _focus < _chips.Length - 1:
                    _focus += button == PadButton.Left ? -1 : 1;
                    UiSound.Play(ElementSoundKind.Focus);
                    RefreshFocus();
                    break;
                case PadButton.Up: _scroll.ChangeView(null, _scroll.VerticalOffset - ScrollStep, null); break;
                case PadButton.Down: _scroll.ChangeView(null, _scroll.VerticalOffset + ScrollStep, null); break;
                case PadButton.A when _focus == 1: TurnOn(); break;
                case PadButton.A or PadButton.B: Close(); break;
            }
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints, bool brief)
        {
            hints.Add(("A", L10n.Get(_focus == 1 ? "TurnOn" : "NotNow")));
            if (_scroll.ScrollableHeight > 0) hints.Add(("↑↓", L10n.Get("ChatScroll")));
            hints.Add(("B", L10n.Get(brief ? "Back" : "ChatBack")));
        }

        public void RefreshFocus()
        {
            bool cursor = Active && _host.LauncherIsActive;
            for (int i = 0; i < _chips.Length; i++)
            {
                var brush = cursor && i == _focus ? Palette.FocusRingBrush : NoRing;
                if (_chips[i].BorderBrush != brush) _chips[i].BorderBrush = brush;
            }
            if (Active) _host.UpdateFooter();
        }

        private void TurnOn()
        {
            UiSound.Play(ElementSoundKind.Invoke);
            _turnOn();
        }

        private void Close()
        {
            if (Active) UiSound.Play(ElementSoundKind.GoBack);
            _closed();
        }

        private static Border Chip(string label, Action press)
        {
            var chip = new Border
            {
                Height = ChipHeight, CornerRadius = Theming.Shape.PillCorner(ChipHeight), Padding = new Thickness(18, 0, 18, 0), BorderThickness = Theming.Shape.FocusRingThickness,
                BorderBrush = NoRing, Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Fill)),
                Child = new TextBlock { Text = L10n.Get(label), FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            };
            chip.Tapped += (_, _) => press();
            return chip;
        }
    }
}
