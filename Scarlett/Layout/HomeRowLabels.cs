using System;

namespace Scarlett.Layout
{
    /// <summary>Where the labels of Home's row go when a layout puts them below the tiles (<c>"quickResumeLabels": "bottom"</c>).</summary>
    internal static class HomeRowLabels
    {
        /// <summary>
        /// The labels' top edge: under the taller of the resting and the focused tile, so it doesn't move with the cursor.
        /// The focused game's title hangs <paramref name="titleSpace"/> below the resting tiles, beside the focused one
        /// (0 without a title), and the labels stay under it too.
        /// </summary>
        public static double TopBelow(double tilesTop, double restingHeight, double focusedHeight, double cartridgeLift, double titleSpace, double gap) =>
            tilesTop + Math.Max(Math.Max(restingHeight, focusedHeight) + cartridgeLift, restingHeight + titleSpace) + gap;
    }
}
