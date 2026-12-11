using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// The side panels' arrangement (<see cref="PanelLayout"/>), from the active theme's own <c>layouts/panel.json</c> when
    /// it has a usable one, otherwise Scarlett Default's. It is resolved once, when the shell is built
    /// (<see cref="LayoutSources.Resolve"/>), and logged as "[Layout] panel: … ms
    /// (…)"; until then, and when the layout can't be used, it is <see cref="PanelLayout.LastResort"/>, the same
    /// arrangement. Every panel is then drawn from it as it is built (<see cref="Arrange"/>), with exactly the calls a
    /// panel made before: the grid's rows as lengths worked out once, and each piece's place set through its own typed
    /// property, so opening a panel costs what it did. Nothing here runs per frame or per press.
    /// </summary>
    internal static class PanelArrangement
    {
        /// <summary>The plan as panels draw it, with its rows and columns as XAML lengths: one object, replaced whole.</summary>
        internal sealed class Drawing
        {
            public Drawing(LayoutPlan plan)
            {
                Frame = PanelLayout.FrameOf(plan);
                Rows = Lengths(Frame.Grid.Rows);
                Columns = Lengths(Frame.Grid.Columns);
            }

            public PanelLayout.Frame Frame { get; }
            public GridLength[] Rows { get; }
            public GridLength[] Columns { get; }

            private static GridLength[] Lengths(IReadOnlyList<PlanLength>? lengths)
            {
                if (lengths == null) return Array.Empty<GridLength>();
                var all = new GridLength[lengths.Count];
                for (int i = 0; i < all.Length; i++)
                    all[i] = lengths[i].Kind switch
                    {
                        PlanLengthKind.Auto => GridLength.Auto,
                        PlanLengthKind.Star => new GridLength(lengths[i].Value, GridUnitType.Star),
                        _ => new GridLength(lengths[i].Value, GridUnitType.Pixel),
                    };
                return all;
            }
        }

        /// <summary>What panels are drawn from now.</summary>
        public static Drawing Current { get; private set; } = new(PanelLayout.LastResort());

        /// <summary>Resolves the panels' layout from <paramref name="sources"/>; panels built from now on are drawn from it.</summary>
        public static void Resolve(LayoutSources sources)
        {
            long started = Stopwatch.GetTimestamp();
            var timings = new LayoutTimings();
            var result = sources.Resolve(PanelLayout.Surface, PanelLayout.Resolve, timings);
            foreach (var problem in result.Problems) DebugLogger.Log("[Layout] " + problem);
            if (result.Plan != null) Current = new Drawing(result.Plan);
            DebugLogger.Log($"[Layout] panel{SurfaceArrangement.From(result)}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms ({timings}){(result.Plan == null ? " (layout not used: last-resort arrangement)" : "")}");
        }

        /// <summary>
        /// Draws a new panel's pieces into it: the grid's rows, columns and spacings on the panel, then each piece placed
        /// and added in the plan's order. Returns what it was drawn from, which the panel keeps for the rows it resizes
        /// and the place a body takes.
        /// </summary>
        public static Drawing Arrange(Grid panel, FrameworkElement title, FrameworkElement extra, FrameworkElement list, FrameworkElement hints)
        {
            var drawing = Current;
            var grid = drawing.Frame.Grid;
            for (int i = 0; i < drawing.Rows.Length; i++) panel.RowDefinitions.Add(new RowDefinition { Height = drawing.Rows[i] });
            for (int i = 0; i < drawing.Columns.Length; i++) panel.ColumnDefinitions.Add(new ColumnDefinition { Width = drawing.Columns[i] });
            if (grid.RowSpacing is double rowSpacing) panel.RowSpacing = rowSpacing;
            if (grid.ColumnSpacing is double columnSpacing) panel.ColumnSpacing = columnSpacing;
            for (int i = 0; i < grid.Children.Count; i++)
            {
                var node = grid.Children[i];
                var piece = node.Type == PanelLayout.List ? list
                    : node.Name == PanelLayout.Title ? title
                    : node.Name == PanelLayout.Extra ? extra
                    : hints;
                Place(piece, node.Placement);
                panel.Children.Add(piece);
            }
            return drawing;
        }

        /// <summary>Sets an element's place in the panel, each property only when the plan gives it, through its typed property.</summary>
        public static void Place(FrameworkElement element, PlanPlacement p)
        {
            if (p == PlanPlacement.None) return;
            if (p.Row is int row) Grid.SetRow(element, row);
            if (p.Column is int column) Grid.SetColumn(element, column);
            if (p.RowSpan is int rowSpan) Grid.SetRowSpan(element, rowSpan);
            if (p.ColumnSpan is int columnSpan) Grid.SetColumnSpan(element, columnSpan);
            if (p.AlignX is PlanAlignX x)
                element.HorizontalAlignment = x switch
                {
                    PlanAlignX.Left => HorizontalAlignment.Left,
                    PlanAlignX.Center => HorizontalAlignment.Center,
                    PlanAlignX.Right => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Stretch,
                };
            if (p.AlignY is PlanAlignY y)
                element.VerticalAlignment = y switch
                {
                    PlanAlignY.Top => VerticalAlignment.Top,
                    PlanAlignY.Center => VerticalAlignment.Center,
                    PlanAlignY.Bottom => VerticalAlignment.Bottom,
                    _ => VerticalAlignment.Stretch,
                };
            if (p.Margin is PlanThickness m) element.Margin = new Thickness(m.Left, m.Top, m.Right, m.Bottom);
            if (p.Width is double width) element.Width = width;
            if (p.Height is double height) element.Height = height;
            if (p.MinWidth is double minWidth) element.MinWidth = minWidth;
            if (p.MaxWidth is double maxWidth) element.MaxWidth = maxWidth;
            if (p.MinHeight is double minHeight) element.MinHeight = minHeight;
            if (p.MaxHeight is double maxHeight) element.MaxHeight = maxHeight;
        }
    }
}
