using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>A region of a drawn layout as measured on screen: whether it is showing now and its rectangle (in the surface's coordinate space).</summary>
    internal readonly record struct MeasuredRegion(PlanRegion Region, bool Showing, FocusRect Rect);

    /// <summary>
    /// The on-screen check (docs/layout-renderer.md, sections 7 and 8), run once after a theme's layout is first drawn
    /// and measured, never for Scarlett Default's own layouts (the tests hold those). Free of XAML: rectangles in,
    /// problems out. A region that carries an action the contract marks Required and is showing must have a rectangle
    /// that isn't empty and lies inside the surface (otherwise the player can't see or reach it); in a spatial variant
    /// the cursor must also reach each such region from where it starts, by the named moves and the spatial rule over
    /// the measured rectangles. Each failure is an error at the region's path, so the surface falls back to Scarlett
    /// Default's layout as for any other error.
    /// </summary>
    internal static class LayoutGeometry
    {
        private static readonly string[] Directions = { FocusManager.Up, FocusManager.Down, FocusManager.Left, FocusManager.Right };

        /// <summary>
        /// Checks <paramref name="plan"/> as drawn: <paramref name="regions"/> are its regions as measured, in the plan's
        /// order, and <paramref name="surface"/> is the rectangle of the element it was drawn into.
        /// </summary>
        public static List<LayoutProblem> Check(LayoutPlan plan, IReadOnlyList<MeasuredRegion> regions, FocusRect surface)
        {
            var problems = new List<LayoutProblem>();
            var required = Required(plan);
            if (required.Count == 0) return problems;

            var needed = new List<int>();
            for (int i = 0; i < regions.Count; i++)
            {
                var measured = regions[i];
                if (!measured.Showing || Carried(measured.Region, required) is not string action) continue;
                if (measured.Rect.IsEmpty)
                    problems.Add(LayoutProblem.Error(plan.File, measured.Region.Path,
                        $"{Describe(measured.Region)} carries the Required action \"{action}\" but takes no room on the screen, so the player can't see or reach it. Give it a size, or room in its parent."));
                else if (!surface.Contains(measured.Rect))
                    problems.Add(LayoutProblem.Error(plan.File, measured.Region.Path,
                        $"{Describe(measured.Region)} carries the Required action \"{action}\" but lies partly outside the screen ({Show(measured.Rect)} on a screen of {Show(surface)}). Move it, or make it smaller."));
                else
                    needed.Add(i);
            }
            if (!plan.FocusSpatial || plan.FocusStart == null || needed.Count == 0) return problems;

            var reached = Walk(plan, regions);
            foreach (int i in needed)
                if (!reached[i])
                    problems.Add(LayoutProblem.Error(plan.File, regions[i].Region.Path,
                        $"{Describe(regions[i].Region)} carries the Required action \"{Carried(regions[i].Region, required)}\", but the cursor can't reach it from \"{plan.FocusStart}\" by the named moves or the nearest region on screen in any direction. Name a move to it."));
            return problems;
        }

        /// <summary>The actions the plan's surface marks Required, those tied to a part only while that part is in the layout.</summary>
        private static HashSet<string> Required(LayoutPlan plan)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (!LayoutCatalog.Surfaces.TryGetValue(plan.Surface, out var surface)) return required;
            var parts = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in plan.Root.DescendantsAndSelf())
                if (node.Type == "part" && node.Name != null) parts.Add(node.Name);
            foreach (var action in surface.Actions)
            {
                if (!action.Required) continue;
                bool placed = action.RequiredWith == null;
                if (!placed)
                    foreach (var part in action.RequiredWith!)
                        if (parts.Contains(part)) { placed = true; break; }
                if (placed) required.Add(action.Id);
            }
            return required;
        }

        private static string? Carried(PlanRegion region, HashSet<string> required)
        {
            foreach (var action in region.Carries)
                if (required.Contains(action)) return action;
            return null;
        }

        /// <summary>
        /// Which regions the cursor reaches from the start and from every place it lands coming in from the frame: every
        /// showing target of a named move (any of a list may be the one taken), and for a direction a region doesn't name
        /// (never <c>back</c>) the nearest showing region on screen that way, as the focus manager picks it.
        /// </summary>
        private static bool[] Walk(LayoutPlan plan, IReadOnlyList<MeasuredRegion> regions)
        {
            var reached = new bool[regions.Count];
            var byId = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < regions.Count; i++)
                if (regions[i].Region.Id is string id) byId.TryAdd(id, i);

            var queue = new Queue<int>();
            void Reach(string id)
            {
                if (byId.TryGetValue(id, out int i) && !reached[i] && (regions[i].Showing || id == plan.FocusStart))
                {
                    reached[i] = true;
                    queue.Enqueue(i);
                }
            }
            Reach(plan.FocusStart!);
            foreach (var targets in plan.FocusEnter.Values)
                foreach (var target in targets) Reach(target.Id);

            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                var from = regions[i];
                foreach (var targets in from.Region.Moves.Values)
                    foreach (var target in targets) Reach(target.Id);
                if (from.Rect.IsEmpty) continue;
                foreach (var move in Directions)
                {
                    if (from.Region.Moves.ContainsKey(move)) continue;
                    var best = new SpatialMove.Choice();
                    for (int j = 0; j < regions.Count; j++)
                        if (j != i && regions[j].Showing) best.Offer(from.Rect, move, j.ToString(), regions[j].Rect);
                    if (best.Id is string picked && int.TryParse(picked, out int next) && !reached[next])
                    {
                        reached[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }
            return reached;
        }

        private static string Describe(PlanRegion region) =>
            region.Id != null ? $"The region \"{region.Id}\"" : $"The \"{region.Type}\"{(region.Name != null ? $" ({region.Name})" : "")}";

        private static string Show(FocusRect rect) => FormattableString.Invariant($"{rect.Width:0} by {rect.Height:0} at {rect.X:0}, {rect.Y:0}");
    }
}
