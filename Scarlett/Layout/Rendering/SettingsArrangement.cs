using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// Arranges Settings from its layout: the active theme's own <c>layouts/settings.json</c> when it has a usable one,
    /// otherwise Scarlett Default's. The layout is resolved once, when the shell is built (<see cref="LayoutSources.Resolve"/>),
    /// and logged as
    /// "[Layout] settings: … ms (…)"; each Settings view (one each time Settings opens, and one when its layout is
    /// switched) is then drawn from that plan with its own rail, page and tiles. When the layout can't be resolved or
    /// drawn, Settings is arranged by <see cref="SettingsLayout.LastResort"/>, which gives the same arrangement, and each
    /// problem is logged under [Layout].
    /// </summary>
    internal static class SettingsArrangement
    {
        /// <summary>The plan every Settings view is drawn from: the theme's or Scarlett Default's layout, or the last resort when neither can be used.</summary>
        public static LayoutPlan Resolve(LayoutSources sources)
        {
            long started = Stopwatch.GetTimestamp();
            var timings = new LayoutTimings();
            var result = sources.Resolve(SettingsLayout.Surface, SettingsLayout.Resolve, timings);
            foreach (var problem in result.Problems) DebugLogger.Log("[Layout] " + problem);
            DebugLogger.Log($"[Layout] settings{SurfaceArrangement.From(result)}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms ({timings}){(result.Plan == null ? " (layout not used: last-resort arrangement)" : "")}");
            return result.Plan ?? SettingsLayout.LastResort();
        }

        /// <summary>
        /// Moves a Settings view's parts (by name, in <paramref name="binding"/>) into the tree <paramref name="plan"/>
        /// gives, drawn into <paramref name="host"/>, or the last resort's when it can't be drawn. Returns the plan drawn.
        /// </summary>
        public static LayoutPlan Draw(LayoutPlan plan, Grid host, SurfaceBinding binding)
        {
            var problems = new List<LayoutProblem>();
            var drawn = LayoutRenderer.TryRender(plan, host, binding, problems);
            if (drawn == null)
            {
                drawn = LayoutRenderer.TryRender(SettingsLayout.LastResort(), host, binding, problems);
                DebugLogger.Log("[Layout] settings: layout not drawn, last-resort arrangement");
            }
            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
            return drawn?.Plan ?? SettingsLayout.LastResort();
        }
    }
}
