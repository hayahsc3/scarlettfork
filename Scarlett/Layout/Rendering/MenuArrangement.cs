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
    /// The arrangement of a menu that builds its view each time it opens (the in-game menu, Quick access's card): its
    /// layout is resolved once when the shell is built (<see cref="LayoutSources.Resolve"/>: the active theme's own, or
    /// Scarlett Default's, until the next start), and drawn with the
    /// menu's freshly built parts each time the menu builds its view, at the moment its code made those containers
    /// itself before. Resolving logs its problems and "[Layout] game-menu: … ms (…)" once; drawing logs only a failure,
    /// after which the last-resort plan is drawn, then and on every later opening. Nothing binds a feed, so nothing is
    /// subscribed and nothing runs while the menu is open.
    /// </summary>
    internal sealed class MenuArrangement
    {
        private readonly string _surface;
        private readonly Func<LayoutPlan> _lastResort;
        private readonly DispatcherQueue _dispatcher;
        private LayoutPlan _plan;
        private bool _lastResortUsed;

        private MenuArrangement(string surface, LayoutPlan? plan, Func<LayoutPlan> lastResort, DispatcherQueue dispatcher)
        {
            _surface = surface;
            _lastResort = lastResort;
            _dispatcher = dispatcher;
            _lastResortUsed = plan == null;
            _plan = plan ?? lastResort();
        }

        /// <summary>The plan the menu is drawn from: the theme's or Scarlett Default's layout, or the last resort.</summary>
        public LayoutPlan Plan => _plan;

        /// <summary>
        /// Resolves <paramref name="surface"/>'s layout from <paramref name="sources"/> with <paramref name="resolve"/>,
        /// falling back to <paramref name="lastResort"/>'s plan, and logs each of the screen's problems and the time it took.
        /// </summary>
        public static MenuArrangement Resolve(string surface, LayoutSources sources,
            Func<ThemeLoadResult, LayoutTimings?, SurfaceLayoutResult> resolve, Func<LayoutPlan> lastResort, DispatcherQueue dispatcher)
        {
            long started = Stopwatch.GetTimestamp();
            var timings = new LayoutTimings();
            var result = sources.Resolve(surface, resolve, timings);
            foreach (var problem in result.Problems) DebugLogger.Log("[Layout] " + problem);
            DebugLogger.Log($"[Layout] {surface}{SurfaceArrangement.From(result)}: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms ({timings}){(result.Plan == null ? " (layout not used: last-resort arrangement)" : "")}");
            return new MenuArrangement(surface, result.Plan, lastResort, dispatcher);
        }

        /// <summary>
        /// Moves <paramref name="parts"/> (by name; just built, in no container yet) into <paramref name="host"/> as the
        /// plan arranges them. The host keeps what its code gave it (a padding) where the plan gives nothing.
        /// </summary>
        public void Draw(Grid host, IReadOnlyDictionary<string, FrameworkElement> parts)
        {
            var binding = new SurfaceBinding { Parts = parts, Dispatcher = _dispatcher };
            var problems = new List<LayoutProblem>();
            if (LayoutRenderer.TryRender(_plan, host, binding, problems) != null) return;
            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
            if (_lastResortUsed) return;
            // Drawn from the last resort from now on: the layout failed once and would fail again.
            DebugLogger.Log($"[Layout] {_surface}: drawn from the last-resort arrangement from now on");
            _lastResortUsed = true;
            _plan = _lastResort();
            problems.Clear();
            if (LayoutRenderer.TryRender(_plan, host, binding, problems) != null) return;
            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
        }
    }
}
