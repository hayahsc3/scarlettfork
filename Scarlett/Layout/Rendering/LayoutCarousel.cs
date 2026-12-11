using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Theming;
using System;
using System.Collections;
using System.Collections.Generic;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// A <c>carousel</c> that isn't Home's own row: a row of tiles drawn from a template, one per game of its items feed,
    /// that scrolls across to keep the pick in view. Only the tiles in view (and one more at each side) are built
    /// (<see cref="CarouselWindow"/>): a tile that leaves them is taken down, which lets its art go, and one that comes
    /// near is built then. The row scrolls and the highlight's ring slides with the Home row's own ease
    /// (<see cref="HomeRowMotion"/>, at <see cref="Motion.ScrollSpeed"/> and <see cref="Motion.RingSpeed"/>), run by the
    /// compositor, so a press starts an animation or two and no frame needs the UI thread. A press that keeps every tile
    /// it needs built allocates nothing. As on a list, the pick's template takes its <c>selected</c> state, and its
    /// <c>focused</c> state while the carousel has the cursor; the ring shows and hides at once, so between regions the
    /// cursor snaps.
    /// </summary>
    internal sealed class LayoutCarousel : IDisposable
    {
        private readonly Grid _root;
        private readonly Canvas _strip;
        private readonly Border _ring;
        private readonly RectangleGeometry _clip = new();
        private readonly Func<object?, TemplateInstance?> _build;
        private readonly CarouselWindow _window;
        private readonly SizeChangedEventHandler _tileSized;
        private HomeRowMotion? _rowMotion, _ringMotion;
        private HomeRowGlide _scroll;
        private IList? _items;
        private TemplateInstance?[] _tiles = Array.Empty<TemplateInstance?>();
        private int _count, _first, _end, _selected = -1;
        private double _viewport, _ringAt = double.NaN, _tileHeight;
        private bool _cursor, _disposed;

        /// <param name="tileWidth">How wide each tile is: its template root's <c>width</c>.</param>
        /// <param name="tileHeight">How tall, when the template's root says; otherwise the first tile laid out says.</param>
        /// <param name="spacing">The room between two tiles.</param>
        /// <param name="build">Draws the template for one game.</param>
        public LayoutCarousel(double tileWidth, double? tileHeight, double spacing, Func<object?, TemplateInstance?> build)
        {
            // Room around every tile for the ring, which sits outside the tile as a button's does.
            double outset = Theming.Shape.RingGap + Theming.Shape.FocusRingWidth;
            _window = new CarouselWindow(tileWidth, spacing, outset);
            _build = build;
            _tileSized = OnTileSized;
            _strip = new Canvas();
            _ring = new Border
            {
                IsHitTestVisible = false,
                Width = tileWidth + outset * 2,
                BorderThickness = Theming.Shape.FocusRingThickness,
                CornerRadius = new CornerRadius(Theming.Shape.RingAround(Theming.Shape.RadiusMedium) + Theming.Shape.FocusRingWidth),
                BorderBrush = Palette.FocusRingBrush,
                Opacity = 0,
            };
            Canvas.SetZIndex(_ring, 1);
            _strip.Children.Add(_ring);
            _root = new Grid { Clip = _clip };
            _root.Children.Add(_strip);
            if (tileHeight is double height) Fit(height);
            _root.SizeChanged += (_, e) =>
            {
                _clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
                _viewport = e.NewSize.Width;
                Arrange(animate: false);
            };
        }

        public FrameworkElement Element => _root;

        /// <summary>Draws the row again from the items feed's value; the tiles in view are built anew.</summary>
        public void ShowItems(object? value) => ShowItems(value, _selected);

        /// <summary>As <see cref="ShowItems(object?)"/>, with the tile at <paramref name="selected"/> picked (a carousel that keeps its own pick).</summary>
        public void ShowItems(object? value, int selected)
        {
            if (_disposed) return;
            for (int i = _first; i < _end; i++) TakeDown(i);
            _first = _end = 0;
            _items = value switch
            {
                IList list => list,
                IEnumerable items and not string => Copy(items),
                _ => null,
            };
            _count = _items?.Count ?? 0;
            _selected = selected;
            if (_tiles.Length < _count) _tiles = new TemplateInstance?[_count];
            Arrange(animate: false);
        }

        private static List<object?> Copy(IEnumerable items)
        {
            var copy = new List<object?>();
            foreach (var item in items) copy.Add(item);
            return copy;
        }

        /// <summary>Moves the pick to the selected feed's value: the row scrolls to keep it in view, and the ring slides to it.</summary>
        public void Select(object? value) => SelectAt(value is int i ? i : -1);

        /// <summary>Moves the pick to the tile at <paramref name="index"/>: the row scrolls to keep it in view, and the ring slides to it.</summary>
        public void SelectAt(int index)
        {
            if (_disposed || index == _selected) return;
            Mark(_selected, false);
            _selected = index;
            Mark(_selected, true);
            Arrange(animate: true);
        }

        /// <summary>The carousel has the cursor, or no longer: the pick's <c>focused</c> state follows, and the ring shows or hides at once.</summary>
        public void ShowCursor(bool on)
        {
            _cursor = on;
            Mark(_selected, true);
            PlaceRing(animate: false);
        }

        /// <summary>
        /// Scrolls to where the pick is whole in view, builds the tiles shown on the way there and takes down the
        /// others, and moves the ring. <paramref name="animate"/> eases the scroll as Home's row does; otherwise
        /// everything is put where it goes at once.
        /// </summary>
        private void Arrange(bool animate)
        {
            if (_disposed || _viewport <= 0) return;
            double scale = _root.XamlRoot?.RasterizationScale ?? 1;
            double to = _window.ScrollFor(_selected, _count, _scroll.To, _viewport, scale);
            double from = animate ? _scroll.Now : to;
            var motion = _rowMotion ??= new HomeRowMotion(_strip);
            double speed = animate ? Motion.ScrollSpeed : HomeRowMotion.Instant;
            if (!animate || speed >= HomeRowMotion.Instant)
            {
                _scroll.Jump(to);
                motion.Scroll(to, HomeRowMotion.Instant);
            }
            else if (to != _scroll.To)
            {
                _scroll.Go(to, speed);
                motion.Scroll(to, speed);
            }
            var (first, end) = _window.Realized(from, to, _viewport, _count);
            Realize(first, end);
            PlaceRing(animate);
        }

        /// <summary>Builds the tiles from <paramref name="first"/> up to <paramref name="end"/> that aren't, and takes down the rest.</summary>
        private void Realize(int first, int end)
        {
            for (int i = _first; i < _end; i++)
                if (i < first || i >= end) TakeDown(i);
            for (int i = first; i < end; i++)
            {
                if (_tiles[i] != null) continue;
                if (_build(_items![i]) is not { } tile) continue;
                _tiles[i] = tile;
                Canvas.SetLeft(tile.Root, _window.Left(i));
                Canvas.SetTop(tile.Root, _window.Lead);
                if (_tileHeight <= 0) tile.Root.SizeChanged += _tileSized;
                _strip.Children.Add(tile.Root);
                if (i == _selected) Mark(i, true);
            }
            _first = first;
            _end = end;
        }

        private void TakeDown(int index)
        {
            if (_tiles[index] is not { } tile) return;
            _tiles[index] = null;
            tile.Root.SizeChanged -= _tileSized;
            _strip.Children.Remove(tile.Root);
            tile.Dispose();
        }

        /// <summary>A tile's template gives no height: the first one laid out gives the row's, and the ring's.</summary>
        private void OnTileSized(object sender, SizeChangedEventArgs e)
        {
            if (e.NewSize.Height <= 0 || _tileHeight > 0) return;
            ((FrameworkElement)sender).SizeChanged -= _tileSized;
            Fit(e.NewSize.Height);
        }

        private void Fit(double tileHeight)
        {
            _tileHeight = tileHeight;
            _strip.Height = _ring.Height = tileHeight + _window.Lead * 2;
        }

        private void Mark(int index, bool picked)
        {
            if (index < 0 || index >= _count || _tiles[index] is not { } tile) return;
            tile.Set(LayoutCatalog.Selected, picked);
            tile.Set(LayoutCatalog.Focused, picked && _cursor);
        }

        /// <summary>
        /// Puts the ring around the pick: sliding there with the Home row's ring ease when <paramref name="animate"/>
        /// and it showed already, otherwise at once. It shows only while the carousel has the cursor and has a pick.
        /// The ring rides a motion of its own whose scroll is the ring's place, backwards.
        /// </summary>
        private void PlaceRing(bool animate)
        {
            bool shows = _cursor && _selected >= 0 && _selected < _count;
            bool showed = _ring.Opacity > 0;
            _ring.Opacity = shows ? 1 : 0;
            if (!shows) return;
            double at = _window.Left(_selected) - _window.Lead;
            if (at == _ringAt && showed) return;
            var motion = _ringMotion ??= new HomeRowMotion(_ring);
            motion.Scroll(-at, animate && showed ? Motion.RingSpeed : HomeRowMotion.Instant);
            _ringAt = at;
        }

        public void Dispose()
        {
            if (_disposed) return;
            for (int i = _first; i < _end; i++) TakeDown(i);
            _first = _end = 0;
            _items = null;
            _disposed = true;
        }
    }
}
