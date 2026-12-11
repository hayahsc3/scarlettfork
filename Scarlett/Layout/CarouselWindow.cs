using System;

namespace Scarlett.Layout
{
    /// <summary>
    /// Where the tiles of a carousel drawn from a template are, free of XAML so the tests hold it: every tile is
    /// <see cref="TileWidth"/> wide and <see cref="Spacing"/> from the next, after <see cref="Lead"/> of room at the
    /// start (and as much at the end) that keeps the highlight's ring inside the row. From that alone it gives where the
    /// row scrolls to keep the pick in view, as Home's row does, and which tiles are near enough to the view to be built.
    /// </summary>
    internal readonly record struct CarouselWindow(double TileWidth, double Spacing, double Lead)
    {
        /// <summary>From one tile's left edge to the next one's.</summary>
        public double Step => TileWidth + Spacing;

        /// <summary>Where tile <paramref name="index"/>'s left edge is, from the start of the row.</summary>
        public double Left(int index) => Lead + index * Step;

        /// <summary>How long the row of <paramref name="count"/> tiles is, the room at both ends included.</summary>
        public double Extent(int count) => count <= 0 ? 0 : Lead * 2 + count * Step - Spacing;

        /// <summary>The furthest the row scrolls in a view <paramref name="viewport"/> wide.</summary>
        public double MaxScroll(int count, double viewport) => Math.Max(0, Extent(count) - viewport);

        /// <summary>
        /// Where the row scrolls to from <paramref name="scroll"/> so the picked tile, with the room for its ring, is
        /// whole in view: as little as it takes, as Home's row does, on a whole screen pixel (<paramref name="scale"/>
        /// screen pixels to one), within the row. A pick outside the row leaves the scroll where it is, within the row.
        /// </summary>
        public double ScrollFor(int selected, int count, double scroll, double viewport, double scale = 1)
        {
            double target = scroll;
            if (selected >= 0 && selected < count)
            {
                double left = Left(selected) - Lead, right = Left(selected) + TileWidth + Lead;
                target = Math.Max(Math.Min(target, left), right - viewport);
            }
            target = Math.Clamp(target, 0, MaxScroll(count, viewport));
            return scale > 0 ? Math.Floor(target * scale + 0.5) / scale : target;
        }

        /// <summary>
        /// The tiles to build while the row is anywhere between the scrolls <paramref name="from"/> and <paramref name="to"/>
        /// (where it is and where it is going) in a view <paramref name="viewport"/> wide: those that show anywhere on
        /// the way, and <paramref name="slack"/> more at each side, so a press usually finds its next tile built. As
        /// indexes from <c>First</c> up to, not including, <c>End</c>; empty for an empty row or a view not laid out.
        /// </summary>
        public (int First, int End) Realized(double from, double to, double viewport, int count, int slack = 1)
        {
            if (count <= 0 || viewport <= 0 || Step <= 0) return (0, 0);
            double low = Math.Min(from, to), high = Math.Max(from, to) + viewport;
            // Tile i shows while its left edge is before the view's right and its right edge after the view's left.
            int first = (int)Math.Floor((low - Lead - TileWidth) / Step) + 1 - slack;
            int end = (int)Math.Ceiling((high - Lead) / Step) + slack;
            first = Math.Clamp(first, 0, count);
            end = Math.Clamp(end, first, count);
            return (first, end);
        }
    }
}
