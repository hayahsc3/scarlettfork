using System;
using System.Collections.Generic;
using static Scarlett.Layout.LastResortPlan;

namespace Scarlett.Layout
{
    /// <summary>
    /// What the loading screen's code needs of its layout, free of XAML: its parts, the check a plan must pass before the
    /// loading screen is drawn from it, and the last-resort arrangement used when it can't be. It is drawn inside the game
    /// page's <c>gamepage.launch</c>, which the page's layout places. It has the controller as a whole while a game starts,
    /// so its one region is the prompt; what each press does is its model's, as before.
    /// </summary>
    internal static class LaunchLayout
    {
        public const string Surface = "launch";

        /// <summary>The stage the launch is at, its bar, a launcher's prompt relayed with its buttons, and the hint under them.</summary>
        public const string Stage = "launch.stage", Progress = "launch.progress", Prompt = "launch.prompt", Hint = "launch.hint";

        /// <summary>The prompt's region, where the loading screen's cursor is.</summary>
        public const string PromptRegion = "prompt";

        public static readonly IReadOnlyList<string> Parts = new[] { Stage, Progress, Prompt, Hint };

        private static readonly string[] NoSmart = Array.Empty<string>();

        /// <summary>Loads a theme package with its bases, validates it and resolves the loading screen's variant for the load's device with its checks.</summary>
        public static SurfaceLayoutResult Build(IPackageFiles package, Func<string, IPackageFiles?> findPackage, LayoutTimings? timings = null) =>
            Resolve(ThemeLoader.LoadAndValidate(package, findPackage, timings), timings);

        /// <summary>As <see cref="Build"/>, from a theme already loaded and validated (the shell loads Scarlett Default once at start-up).</summary>
        public static SurfaceLayoutResult Resolve(ThemeLoadResult loaded, LayoutTimings? timings = null) =>
            SurfaceLayout.ResolveChecked(loaded, Surface, Check, timings);

        /// <summary>Every part placed exactly once, and the cursor starting on the prompt.</summary>
        public static void Check(LayoutPlan plan, List<LayoutProblem> problems)
        {
            SurfaceLayout.CheckPlacedOnce(plan, Parts, NoSmart, "The loading screen's", problems);
            if (plan.FocusStart != PromptRegion)
                problems.Add(LayoutProblem.Error(plan.File, $"$.variants.{plan.Variant}.focus.start",
                    $"The loading screen's cursor is on its prompt: its \"focus\" needs \"start\": \"{PromptRegion}\", the prompt's id."));
        }

        /// <summary>How many times each part is placed in a plan.</summary>
        public static Dictionary<string, int> Placed(LayoutPlan plan) => SurfaceLayout.Placed(plan, Parts, NoSmart);

        /// <summary>
        /// The loading screen as Scarlett Default's layout arranges it, for when that layout can't be used: the stage, the
        /// bar, the prompt (8 further down) and the hint in a column, 12 apart. The tests hold it to the layout.
        /// </summary>
        public static LayoutPlan LastResort()
        {
            var root = new PlanNode("stack", At)
            {
                Spacing = 12,
                Children = new[]
                {
                    Part(Stage), Part(Progress),
                    Region(Part(Prompt, new PlanPlacement { Margin = new PlanThickness(0, 8, 0, 0) }), PromptRegion),
                    Part(Hint),
                },
            };
            return Plan(Surface, root, PromptRegion);
        }
    }
}
