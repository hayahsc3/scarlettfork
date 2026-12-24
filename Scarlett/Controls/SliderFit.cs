using System;

namespace Scarlett.Controls
{
    /// <summary>
    /// How long the bar of a slider row in Settings is. The bar, its value and the arrows beside it take what they ask for
    /// before the row's name does, so where the list is narrow (a large Interface size) they left the name nothing at all
    /// and ran out of the row. The bar gives way first: shorter, and then not drawn, as in a row with only arrows and a value.
    /// </summary>
    internal static class SliderFit
    {
        internal const double Full = 140, Shortest = 60;
        /// <summary>From this list width on the bar has its full length.</summary>
        internal const double RoomyList = 530;

        /// <summary>The bar's length in a list this wide; 0: no bar.</summary>
        internal static double Bar(double listWidth)
        {
            if (listWidth <= 0 || listWidth >= RoomyList) return Full; // 0: not measured yet
            double bar = Math.Floor(Full - (RoomyList - listWidth));
            return bar >= Shortest ? bar : 0;
        }

        /// <summary>
        /// The most room the chosen words of a row take, in a list this wide: they wrap where the list is narrow, as "When
        /// the store doesn't show one" left its row's name two letters.
        /// </summary>
        internal static double Words(double listWidth) =>
            listWidth <= 0 || listWidth >= RoomyList ? double.PositiveInfinity : Math.Floor(listWidth * 0.4);

        /// <summary>The least room its value gets: beside a bar, enough that the bars of rows under each other line up.</summary>
        internal static double Value(double bar) => bar > 0 ? 84 : 44;
    }
}
