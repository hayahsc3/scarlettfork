using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Where the times to beat fit on the game page (GamePageSurface.Times.cs), free of XAML. Linked into the tests.
    /// </summary>
    internal static class GameTimesFit
    {
        /// <summary>Something on the page, by its edges.</summary>
        internal readonly record struct Box(double Left, double Top, double Right, double Bottom);

        /// <summary>
        /// How wide the strip may be, from its place's right edge: up to <paramref name="widest"/>, and clear of whatever
        /// reaches into its place from the left. Null when its columns would be too narrow to read.
        /// </summary>
        public static double? Width(Box place, IEnumerable<Box> others, int columns, double widest, double clear, double leastColumn)
        {
            double left = Math.Max(place.Left, place.Right - widest);
            foreach (var its in others)
                if (its.Bottom > place.Top && its.Top < place.Bottom && its.Left < place.Right && its.Right > its.Left)
                    left = Math.Max(left, its.Right + clear);
            double width = place.Right - left;
            return width >= columns * leastColumn ? width : null;
        }

        /// <summary>The layout has the strip beside the buttons, so it goes where they go; placed elsewhere it stays there.</summary>
        public static bool GoesWithButtons(double top, double height, double buttonsTop, double buttonsHeight) =>
            top < buttonsTop + buttonsHeight && top + height > buttonsTop;
    }
}
