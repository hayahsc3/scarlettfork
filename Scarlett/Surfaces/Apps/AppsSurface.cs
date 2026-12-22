using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Apps tab, between Library and Game Pass (LB / RB reach it like the others): a row of apps Scarlett runs itself,
    /// each opened over the shell. For now the one app is YouTube (<see cref="YouTubeSurface"/>). Left and right move
    /// along the row, A opens, Up goes to the header, B goes Home.
    /// </summary>
    internal sealed class AppsSurface : ISurface
    {
        /// <summary>One app in the row.</summary>
        private sealed record AppTile(string Key, string Name, string Glyph, Windows.UI.Color Color, Action Open);

        private readonly IShellHost _host;
        private readonly Grid _view;
        private readonly List<AppTile> _tiles = new();
        private readonly List<Border> _frames = new();
        private int _selected;

        public AppsSurface(IShellHost host, Grid view, Action openYouTube)
        {
            _host = host;
            _view = view;
            // YouTube's red as the tile's colour, with a plain play mark: no logo is drawn.
            _tiles.Add(new AppTile("youtube", L10n.Get("YouTubeApp"), "\uE768", Windows.UI.Color.FromArgb(0xFF, 0xCC, 0x00, 0x00), openYouTube));
            Build();
        }

        public string Id => "apps";
        public FrameworkElement View => _view;
        public string? FocusId => _tiles.Count > 0 ? _tiles[_selected].Key : null;

        private void Build()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 24, 0, 0) };
            for (int i = 0; i < _tiles.Count; i++)
            {
                int index = i;
                var tile = _tiles[i];
                var icon = new TextBlock
                {
                    Text = tile.Glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 56,
                    Foreground = Palette.Paint(Colors.White), HorizontalAlignment = HorizontalAlignment.Center,
                };
                var badge = new Border
                {
                    Width = 120, Height = 84, CornerRadius = new CornerRadius(16), Background = Palette.Paint(tile.Color),
                    HorizontalAlignment = HorizontalAlignment.Center, Child = icon,
                };
                var name = new TextBlock
                {
                    Text = tile.Name, FontSize = 20, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = Palette.Paint(Palette.Text),
                };
                var frame = new Border
                {
                    Width = 220, Height = 180, CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(3),
                    BorderBrush = Palette.Paint(Colors.Transparent), Background = Palette.Paint(Palette.SurfaceRaised),
                    Child = new StackPanel { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { badge, name } },
                };
                frame.Tapped += (_, _) => { _selected = index; RefreshFocus(); tile.Open(); };
                _frames.Add(frame);
                row.Children.Add(frame);
            }
            _view.Children.Add(row);
        }

        public void Activate() => RefreshFocus();
        public void Deactivate() { }

        public bool HandleInput(PadButton button)
        {
            switch (button)
            {
                case PadButton.Left when _selected > 0: _selected--; break;
                case PadButton.Right when _selected < _tiles.Count - 1: _selected++; break;
                case PadButton.Left or PadButton.Right: return true;
                case PadButton.Up: _host.Leave(button); return true;
                case PadButton.Down: return true;
                case PadButton.A: _tiles[_selected].Open(); return true;
                case PadButton.B: _host.GoHome(); return true;
                default: return false;
            }
            UiSound.Play(ElementSoundKind.Focus);
            RefreshFocus();
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            hints.Add(("A", L10n.Get("Open")));
            hints.Add(("B", L10n.Get("Home")));
        }

        /// <summary>The ring on the selected app while the cursor is in the tab.</summary>
        public void RefreshFocus()
        {
            bool focused = _host.HasFocus(this);
            for (int i = 0; i < _frames.Count; i++)
                _frames[i].BorderBrush = Palette.Paint(focused && i == _selected ? Palette.FocusRing : Colors.Transparent);
        }
    }
}
