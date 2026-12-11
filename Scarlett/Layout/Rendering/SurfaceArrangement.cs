using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// Arranges a screen from its layout when the shell is built: resolves the layout through
    /// <see cref="LayoutSources.Resolve"/> (the active theme's own when it has a usable one, otherwise Scarlett Default's,
    /// both loaded once at start-up), draws it into the screen's view with the screen's own elements, and falls back to
    /// the screen's last-resort plan when the layout can't be resolved or drawn. Each problem is logged once under
    /// [Layout] (each package's own were logged when it was loaded), and so is the time it took, as
    /// "[Layout] library: … ms (…)". The shell's frame and Home have arrangements of their own
    /// (<see cref="ShellArrangement"/>, <see cref="HomeArrangement"/>), since both can be drawn again from a development
    /// package and Home's code fits the hero's stack; a screen arranged here keeps its layout until the next start.
    /// </summary>
    internal static class SurfaceArrangement
    {
        /// <summary>
        /// Moves the screen's parts and its elements for its smart primitives (by node type, in <paramref name="binding"/>)
        /// out of <paramref name="host"/> into the tree <paramref name="resolve"/> gives from <paramref name="sources"/>, or
        /// <paramref name="lastResort"/>'s. Returns the drawn layout (its plan is the one used), or null when not even the
        /// last resort could be drawn.
        /// </summary>
        public static RenderedLayout? Arrange(string surface, LayoutSources sources,
            Func<ThemeLoadResult, LayoutTimings?, SurfaceLayoutResult> resolve, Func<LayoutPlan> lastResort, Grid host, SurfaceBinding binding)
        {
            long started = Stopwatch.GetTimestamp();
            var timings = new LayoutTimings();
            return Draw(surface, sources.Resolve(surface, resolve, timings), lastResort, host, binding, timings, started);
        }

        /// <summary>
        /// As <see cref="Arrange"/>, for a screen that resolved its layout earlier through <see cref="LayoutSources.Resolve"/>
        /// (the Friends tab resolves when it is made and draws when its page is first built); its resolve shows as 0.
        /// </summary>
        public static RenderedLayout? Draw(string surface, SurfaceLayoutResult resolved, Func<LayoutPlan> lastResort, Grid host, SurfaceBinding binding) =>
            Draw(surface, resolved, lastResort, host, binding, new LayoutTimings(), Stopwatch.GetTimestamp());

        /// <summary>
        /// Draws the resolved plan into <paramref name="host"/>, or <paramref name="lastResort"/>'s plan when it is null or
        /// can't be drawn, then logs every problem and the time since <paramref name="started"/> with each stage's. A
        /// theme's own layout is checked on screen once the host is first laid out (<see cref="CheckOnScreen"/>).
        /// </summary>
        private static RenderedLayout? Draw(string surface, SurfaceLayoutResult resolved, Func<LayoutPlan> lastResort, Grid host, SurfaceBinding binding,
            LayoutTimings timings, long started)
        {
            var problems = new List<LayoutProblem>(resolved.Problems);
            var plan = resolved.Plan;
            long drawing = Stopwatch.GetTimestamp();
            var drawn = plan != null ? LayoutRenderer.TryRender(plan, host, binding, problems) : null;
            bool usedLastResort = drawn == null;
            if (usedLastResort) drawn = LayoutRenderer.TryRender(lastResort(), host, binding, problems);
            timings.AddDraw(drawing);

            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
            string from = usedLastResort ? "" : From(resolved);
            DebugLogger.Log($"[Layout] {surface}{from}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms ({timings}){(usedLastResort ? " (layout not used: last-resort arrangement)" : "")}");
            if (from.Length > 0 && drawn != null) CheckOnScreen(drawn, host, resolved.DrawnFrom!);
            return drawn;
        }

        /// <summary>" from &lt;theme&gt;" for the log line of a screen drawn from a theme's own layout, otherwise nothing.</summary>
        internal static string From(SurfaceLayoutResult resolved) => resolved.DrawnFrom is { } theme && resolved.Plan != null ? " from " + theme : "";

        /// <summary>
        /// The on-screen check of a theme's layout drawn into a screen arranged once at start-up (<see cref="HomeArrangement.OnScreen"/>),
        /// run once, on the dispatcher, after the screen is first laid out: a tab when it is first shown or warmed up, an
        /// overlay when it first opens. Such a screen can't be arranged again while Scarlett runs, so a failure is only
        /// logged; the theme's layout stays until the next start. Never for Scarlett Default's layouts, so a start-up
        /// without a theme hooks nothing.
        /// </summary>
        private static void CheckOnScreen(RenderedLayout drawn, Grid host, string theme) =>
            WhenLaidOut(host, () =>
            {
                var problems = new List<LayoutProblem>();
                bool passed = HomeArrangement.OnScreen(drawn, host, problems);
                foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
                if (!passed)
                    DebugLogger.Log($"[Layout] {drawn.Plan.Surface}: {theme}'s layout failed the on-screen check; it stays until the next start, which draws it again");
            });

        /// <summary>Runs <paramref name="then"/> on the dispatcher once <paramref name="element"/> has a size, after the work queued before it.</summary>
        public static void WhenLaidOut(FrameworkElement element, Action then)
        {
            var dispatcher = element.DispatcherQueue;
            if (element.ActualWidth > 0 && element.ActualHeight > 0)
            {
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => then());
                return;
            }
            void Sized(object sender, SizeChangedEventArgs e)
            {
                if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
                element.SizeChanged -= Sized;
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => then());
            }
            element.SizeChanged += Sized;
        }
    }
}
