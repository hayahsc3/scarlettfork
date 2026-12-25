using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Apps tab, between Library and Game Pass (LB / RB reach it like the others): the same icon grid as the Library's
    /// Apps page, with the apps added there, and Scarlett's own apps first (YouTube, see <see cref="YouTubeSurface"/>) and
    /// "Add an app" last. A opens an app's page like it does in the Library, or YouTube over the shell; B goes Home.
    /// </summary>
    internal sealed class AppsSurface : ISurface
    {
        /// <summary>The tags of the tiles that aren't an app of the library's.</summary>
        private const string YouTubeTag = "builtin:youtube", AddTag = "builtin:add";
        internal const string YouTubeIconUrl = "https://www.google.com/s2/favicons?domain=youtube.com&sz=128";

        private readonly IShellHost _host;
        private readonly Grid _view;
        private readonly CoverGrid _grid = new() { WidensWithScreen = true };
        private IReadOnlyList<Game>? _shownApps;

        public AppsSurface(IShellHost host, Grid view)
        {
            _host = host;
            _view = view;
            _grid.LogName = "apps";
            _view.Children.Add(_grid);
            _grid.Activated += item => Open(item.Tag);
        }

        public string Id => "apps";
        public FrameworkElement View => _view;
        public string? FocusId => LibraryViewModel.TileKey(_grid.Current?.Tag);

        public void Activate()
        {
            Build();
            _grid.SetActive(true);
            RefreshFocus();
        }

        public void Deactivate() => _grid.SetActive(false, keepArtwork: true);

        public bool HandleInput(PadButton b)
        {
            if (b == PadButton.B) { _host.GoHome(); return true; }
            if (!_grid.Handle(b)) _host.Leave(b);
            return true;
        }

        public void AddHints(List<(string Glyph, string Label)> hints)
        {
            hints.Add(("A", L10n.Get("Open")));
            hints.Add(("B", L10n.Get("Home")));
        }

        public void RefreshFocus() => _grid.SetRingVisible(_host.CursorInContent);

        private void Open(object? tag)
        {
            switch (tag)
            {
                case YouTubeTag: _host.OpenYouTube(); break;
                case AddTag: _host.OpenAddProgram(true); break;
                case Game g: _host.OpenGame(g); break;
            }
        }

        /// <summary>The tiles: YouTube, the library's apps that aren't hidden, and Add an app. Only made again when the apps changed.</summary>
        private void Build()
        {
            var apps = LibraryService.Apps.Where(a => !LibraryService.IsHidden(a)).ToList();
            if (_shownApps != null && _shownApps.SequenceEqual(apps)) return;
            _shownApps = apps;
            int pixels = (int)Math.Ceiling(Metrics.CoverGrid.IconSize * 2);
            var items = new List<CoverItem>
            {
                new()
                {
                    Shape = CoverTileShape.Icon, Title = L10n.Get("YouTubeApp"), Icon = "\uE714", Tag = YouTubeTag, DecodeWidth = pixels,
                    // YouTube's own icon, fetched once and kept (as the stores' icons are); the glyph stands in until it is there or offline.
                    Artwork = () => ArtworkService.GetUrlAsync(YouTubeIconUrl, "app_youtube_icon"),
                },
            };
            items.AddRange(apps.Select(g => new CoverItem
            {
                Shape = CoverTileShape.Icon, Title = g.Name, Tag = g, Icon = "\uECAA", DecodeWidth = pixels,
                Artwork = () => LibraryFeed.IconArtAsync(g),
            }));
            items.Add(new CoverItem { Shape = CoverTileShape.Icon, Title = L10n.Get("AddAnApp"), Icon = "\uE710", Tag = AddTag, DecodeWidth = pixels });
            _grid.SetColumns(6, Metrics.CoverGrid.TileMinWidth, Metrics.CoverGrid.IconTileHeight);
            _grid.SetItems(items, L10n.Get("NoAppsYet"), _grid.Current?.Tag);
        }
    }
}
