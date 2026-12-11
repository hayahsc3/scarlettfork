using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the media viewer's code needs of its layout, free of XAML: its stage and hints, the check a plan must pass
    /// before the viewer is drawn from it, and the last-resort arrangement used when it can't be. The viewer has the
    /// controller whole while it is open, so its one region is the stage: Left and Right step through the media, A plays or
    /// pauses a trailer and B closes it, as before.
    /// </summary>
    internal static class MediaViewerLayout
    {
        public const string Surface = "media-viewer";

        /// <summary>The stage: the screenshot, or the trailer's player over it.</summary>
        public const string Stage = "mediaviewer.stage";

        /// <summary>The viewer's own hints (◂ ▸ Previous / next, B Close), placed as the smart primitive "hints".</summary>
        public const string Hints = "hints";

        /// <summary>The stage's region, where the viewer's cursor is.</summary>
        public const string StageRegion = "stage";

        public static readonly IReadOnlyList<string> Parts = new[] { Stage };

        public static readonly IReadOnlyList<string> Smart = new[] { Hints };

        /// <summary>Loads a theme package with its bases, validates it and resolves the viewer's variant for the load's device with its checks.</summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>The stage and the hints placed exactly once, and the cursor starting on the stage.</summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, Smart, "The media viewer's", problems);
            if (plan.FocusStart != StageRegion)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"The media viewer's cursor is on its stage: its \"focus\" needs \"start\": \"{StageRegion}\", the stage's id."));
        }

        /// <summary>How many times the stage and the hints are placed in a plan.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, Smart);

        /// <summary>
        /// The viewer as Scarlett Default's layout arranges it, for when that layout can't be used: the stage filling the
        /// screen and the hints at the bottom right, 40 in at each side and 24 up. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var root = new PlanNode("layer", At)
            {
                Children = new[]
                {
                    Region(Part(Stage), StageRegion),
                    Supplied(Hints, new PlanPlacement { AlignX = PlanAlignX.Right, AlignY = PlanAlignY.Bottom, Margin = new PlanThickness(40, 0, 40, 24) }),
                },
            };
            return Plan(Surface, root, StageRegion);
        }
    }
}
