using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What a side panel's code (PadPanel) needs of its layout, free of XAML: its pieces (the title, the extra content
    /// above the list, the list and the hints), the check a plan must pass before panels are drawn from it, the
    /// last-resort arrangement used when it can't be, and the few numbers the panel's own code reads from the plan. A
    /// panel's side and width are the panel's own, given by whoever opens it; the layout arranges what is inside it.
    /// <para>
    /// Panels open many times and stack (Settings alone builds one per category on every build), so the plan is resolved
    /// once and every panel is drawn from it by its own code, with exactly the calls it made before: for now a panel's
    /// layout is one grid that holds its four pieces directly (<see cref="Check"/>).
    /// </para>
    /// </summary>
    internal static class PanelLayout
    {
        public const string Surface = "panel";

        /// <summary>The eyebrow and title, the extra content above the list (a text box, a code), and the button hints.</summary>
        public const string Title = "panel.title", Extra = "panel.extra", Hints = "panel.hints";

        /// <summary>The panel's list, a smart primitive by its node type: the panel's own PadList for now.</summary>
        public const string List = "padList";

        /// <summary>The list's region ID: a panel's one region.</summary>
        public const string ListId = "list";

        public static readonly IReadOnlyList<string> Parts = new[] { Title, Extra, Hints };

        public static readonly IReadOnlyList<string> Smart = new[] { List };

        /// <summary>
        /// The plan in the form a panel draws it, worked out once: the grid (the panel itself, holding the pieces in
        /// order), the list's node, and the rows of the extra content and of the list, which the panel's code resizes (an
        /// embedded page whose list is hidden gives the extra content the room). A body set in place of the list takes the
        /// list's place.
        /// </summary>
        internal sealed record Frame(PlanNode Grid, PlanNode ListNode, int ExtraRow, int ListRow);

        /// <summary>
        /// Loads a theme package (with its bases from <paramref name="findPackage"/>), validates it and resolves the
        /// panels' variant for the load's device with their own checks. A package with no <c>panel.json</c> inherits its base's.
        /// </summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>
        /// What a panel's code needs beyond what the validator checks: every piece placed exactly once, the list the region
        /// <see cref="ListId"/> where the cursor starts, and the shape a panel draws, which is one grid (the panel itself,
        /// so with no place, padding or <c>when</c> of its own) holding the four pieces directly, with no padding or
        /// <c>when</c> of their own, and the extra content and the list each in a row of their own.
        /// </summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Smart, "The panels'", problems);
            void Error(string path, string message) => problems.Add(LayoutProblem.Error(plan.File, path, message));
            var root = plan.Root;
            if (root.Type != "grid" || root.Placement != PlanPlacement.None || root.Padding != null || root.When != null)
            {
                Error(root.Path, "A panel is drawn again for every panel that opens, so for now its layout is one \"grid\", with no place, padding or \"when\" of its own: the panel itself.");
                return;
            }
            int rows = root.Rows?.Count ?? 0;
            foreach (var child in root.Children)
            {
                bool piece = child.Type == List || (child.Type == "part" && child.Name != null && Contains(Parts, child.Name));
                if (!piece || child.Children.Count > 0 || child.Padding != null || child.When != null)
                    Error(child.Path, "For now a panel's grid holds its four pieces directly (the title, the extra content, the list and the hints), each with no padding or \"when\" of its own.");
                if (child.Type == List && child.Id != ListId)
                    Error(child.Path + ".id", $"A panel's code finds its list by the id \"{ListId}\". Give it that id.");
                if ((child.Type == List || child.Name == Extra) && (child.Placement.Row ?? 0) >= rows)
                    Error(child.Path + ".row", "A panel's code gives the extra content's row or the list's the room when the other is hidden, so each needs a row of the grid's \"rows\".");
            }
            if (Find(root, List) is { } list && Find(root, Extra) is { } extra && (list.Placement.Row ?? 0) == (extra.Placement.Row ?? 0))
                Error(extra.Path + ".row", "The extra content and the list each need a row of their own: a panel's code resizes the two rows apart.");
            if (plan.FocusStart != ListId)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"A panel starts on its list: its \"focus\" needs \"start\": \"{ListId}\"."));
        }

        /// <summary>How many times each piece is placed in a plan, by name or node type.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>The plan as a panel draws it. Only for a plan that passed <see cref="Check"/>.</summary>
        public static Frame FrameOf(LayoutPlan plan)
        {
            var root = plan.Root;
            var list = Find(root, List)!;
            return new Frame(root, list, Find(root, Extra)!.Placement.Row ?? 0, list.Placement.Row ?? 0);
        }

        /// <summary>
        /// The panels as Scarlett Default's layout arranges them, written in code for when that layout can't be used: in
        /// rows as tall as they need but the list's, which takes the rest, the title (16 in, 20 over the next row), the
        /// extra content, the list and the hints (16 in, 12 under the list). Its region and start are the layout's too.
        /// The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var auto = new PlanLength(PlanLengthKind.Auto, 1);
            var root = new PlanNode("grid", At)
            {
                Rows = new[] { auto, auto, new PlanLength(PlanLengthKind.Star, 1), auto },
                Children = new[]
                {
                    Part(Title, new PlanPlacement { Margin = new PlanThickness(16, 0, 0, 20) }),
                    Part(Extra, new PlanPlacement { Row = 1 }),
                    Region(Supplied(List, new PlanPlacement { Row = 2 }), ListId),
                    Part(Hints, new PlanPlacement { Row = 3, Margin = new PlanThickness(16, 12, 0, 0) }),
                },
            };
            return Plan(Surface, root, ListId);
        }

        private static PlanNode? Find(PlanNode root, string piece)
        {
            foreach (var child in root.Children)
                if (child.Type == piece || (child.Type == "part" && child.Name == piece)) return child;
            return null;
        }

        private static bool Contains(IReadOnlyList<string> names, string name)
        {
            foreach (var n in names)
                if (n == name) return true;
            return false;
        }
    }
}
