using Scarlett.Services;
using Scarlett.Surfaces;
using System;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// A theme's layout drawn into a tab (the Library, the Store, Game Pass, Friends) with regions it draws itself: a
    /// <c>button</c>, a <c>list</c>, a <c>carousel</c> from its tile (<see cref="LayoutCatalog.IsGeneric"/>). The tab hands
    /// the layout to the shell (<see cref="ILayoutSurface"/>), which runs a region's bound A, X, Y and ≡ there, and asks
    /// <see cref="Input"/> first with every press of its own: a press along such a region steps it, and a press it can't
    /// use leaves it by the layout's named moves, as on Home (<see cref="Press"/>). The tab's own controls keep their
    /// input. Scarlett Default's layouts draw no such region, so under them a tab has none and a press costs a null check.
    /// </summary>
    internal sealed class DrawnRegions
    {
        private DrawnRegions(RenderedLayout layout) => Layout = layout;

        public RenderedLayout Layout { get; }

        /// <summary>The drawn layout's regions it draws itself, or null when it has none (every Scarlett Default layout) or nothing was drawn.</summary>
        public static DrawnRegions? Of(RenderedLayout? drawn) => drawn != null && HasGeneric(drawn.Plan) ? new DrawnRegions(drawn) : null;

        /// <summary>Whether a plan has a region the renderer draws itself.</summary>
        public static bool HasGeneric(LayoutPlan? plan)
        {
            if (plan == null) return false;
            foreach (var region in plan.Regions)
                if (region.Generic) return true;
            return false;
        }

        /// <summary>
        /// A tab's regions for the one cursor when its layout draws regions itself: a region it draws counts as showing
        /// while it and everything around it does (a <c>when</c> can hide it), and a list or carousel with no items takes no move; every other as the tab says
        /// (<paramref name="showing"/>, or always); a move's <c>when</c> reads the tab's feeds; and a region's place on
        /// screen, asked only for a move in a variant that says "spatial", is its element's.
        /// </summary>
        public static FocusGraph Focus(LayoutPlan plan, SurfaceModel model, Func<DrawnRegions?> drawn, Func<string, bool>? showing = null) =>
            FocusGraph.FromPlan(plan,
                showing: id => (showing == null || showing(id)) && (drawn()?.Layout.Region(id) is not { Plan.Generic: true } region || region.IsShowing),
                holds: when => when.Feed != null && LayoutValues.Shows(when.Is, when.Not, model.Read(when.Feed)),
                bounds: id => drawn()?.Layout.Region(id) is { } region ? LayoutBounds.Of(region.Element) : null,
                empty: id => drawn()?.Layout.Region(id) is { IsEmpty: true });

        /// <summary>
        /// A press on <paramref name="tab"/>: when the cursor is on a region the layout draws itself, the press is that
        /// region's (<see cref="Press"/>) and true comes back. Anything the region leaves (B without a named <c>back</c>,
        /// LT and RT, X and Y it binds nothing to) and every press elsewhere is the tab's own, as before (false).
        /// </summary>
        public bool Input(IShellHost host, ISurface tab, PadButton button)
        {
            var (at, _) = host.Cursor(tab);
            return at != null && Layout.Region(at) is { Plan.Generic: true } region && Press(host, at, region, button);
        }

        /// <summary>
        /// A press on a region a layout draws itself, on Home or a tab. Along a list's or a carousel's axis it steps the
        /// region (its own pick, or its bound <c>previous</c> or <c>next</c>) and the cursor's ring, footer and sound follow;
        /// at an end, across the axis, on a button, and B where the region names a <c>back</c> move, the cursor leaves by
        /// the layout's named moves (and the spatial rule where the variant asks for it), and on from the frame's content
        /// when they name nothing. A is the region's whether or not it binds it (the shell ran it when it does). Returns
        /// false for a press the region leaves to its screen. Allocates nothing.
        /// </summary>
        public static bool Press(IShellHost host, string at, RenderedRegion region, PadButton button)
        {
            if (region.StepFor(button) is string step && region.Step(step))
            {
                host.MoveCursor(at);
                return true;
            }
            if (button is PadButton.Up or PadButton.Down or PadButton.Left or PadButton.Right
                || button == PadButton.B && region.Moves.ContainsKey(FocusManager.Back))
            {
                host.Leave(button);
                return true;
            }
            return button == PadButton.A;
        }

        /// <summary>Shows the cursor on the region the layout draws itself that has it on <paramref name="tab"/>, and on none of them otherwise.</summary>
        public void ShowCursor(IShellHost host, ISurface tab)
        {
            var (at, _) = host.Cursor(tab);
            Layout.ShowCursor(at != null && Layout.Region(at) is { Plan.Generic: true } region ? region : null);
        }
    }
}
