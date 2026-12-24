using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    internal enum FrontColumnKind { Feature, Spots, Panel }
    internal enum FrontDirection { Left, Right, Up, Down }
    internal enum FrontExit { None, Search, Shelves }
    internal readonly record struct FrontPosition(int Column, int Index);

    internal static class FrontNavigation
    {
        internal const int Height = 336, Gap = 12, SpotHeight = (Height - Gap) / 2;
        internal const int PanelPadding = 12, PanelHeaderHeight = 28, RowGap = 4, RowHeight = 66;

        /// <summary>A side column's width, and how narrow it may get so that the featured card stays a card.</summary>
        internal const int SideWidth = 276, SideWidthMin = 200, FeatureWidthMin = 260;

        /// <summary>
        /// How wide each column beside the featured card is, in a block this wide. Where the screen is narrow (a large
        /// Interface size, a theme with things at both sides) the side columns give way first: at their full width they
        /// left the featured card a strip that cut its title to two letters.
        /// </summary>
        internal static double SideWidthIn(double width, int sides)
        {
            if (width <= 0 || sides <= 0) return SideWidth;
            return Math.Clamp(Math.Floor((width - FeatureWidthMin - sides * Gap) / sides), SideWidthMin, SideWidth);
        }

        internal static (FrontPosition Position, FrontExit Exit) Move(
            IReadOnlyList<(FrontColumnKind Kind, int Count)> columns, FrontPosition current, FrontDirection direction)
        {
            var (kind, count) = columns[current.Column];
            if (direction == FrontDirection.Up)
                return current.Index == 0 ? (current, FrontExit.Search) : (current with { Index = current.Index - 1 }, FrontExit.None);
            if (direction == FrontDirection.Down)
                return current.Index == count - 1 ? (current, FrontExit.Shelves) : (current with { Index = current.Index + 1 }, FrontExit.None);

            int destination = current.Column + (direction == FrontDirection.Left ? -1 : 1);
            if (destination < 0 || destination >= columns.Count) return (current, FrontExit.None);

            var (nextKind, nextCount) = columns[destination];
            // Start at the first game when moving out of the feature, even if a panel has several rows.
            if (kind == FrontColumnKind.Feature)
                return (new(destination, nextKind == FrontColumnKind.Panel ? 1 : 0), FrontExit.None);

            double center = Center(kind, count, current.Index);
            int nearest = 0;
            for (int i = 1; i < nextCount; i++)
                if (Math.Abs(Center(nextKind, nextCount, i) - center) < Math.Abs(Center(nextKind, nextCount, nearest) - center))
                    nearest = i;
            return (new(destination, nearest), FrontExit.None);
        }

        private static double Center(FrontColumnKind kind, int count, int index) => kind switch
        {
            FrontColumnKind.Feature => Height / 2.0,
            FrontColumnKind.Spots => count == 1 ? Height / 2.0 : SpotHeight / 2.0 + index * (SpotHeight + Gap),
            _ => index == 0 ? PanelPadding + PanelHeaderHeight / 2.0
                : PanelPadding + PanelHeaderHeight + RowGap + RowHeight / 2.0 + (index - 1) * (RowHeight + RowGap),
        };
    }
}
