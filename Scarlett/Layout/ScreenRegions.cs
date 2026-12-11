using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>
    /// The regions of the screens that have no layout (a plugin's page and every other plain tab), written here so they
    /// join the one cursor (<see cref="FocusManager"/>) as Home, the Library, Friends, Game Pass and the Store do from their layouts. This
    /// is scaffolding: each screen's regions and moves move into its own layout when that screen gets one. The moves are
    /// the ones the shell's own code made before (docs/layout-renderer.md, section 7). A move a screen doesn't name goes
    /// on from the frame's content, so Up from the top of a screen reaches the header that way. The region IDs below are
    /// also the ones the shell's code reads, so a screen's layout gives its content, search bar and rail these IDs (the
    /// Library's does, <see cref="LibraryLayout.Regions"/>).
    /// </summary>
    internal static class ScreenRegions
    {
        /// <summary>The screen's content (the grid, the list): where every screen starts.</summary>
        public const string Main = "main";

        /// <summary>The search bar above the content (the Library, Game Pass and the Store).</summary>
        public const string Search = "search";

        /// <summary>The Library's rail of sections, left of its grid (the shell steps along it, ShellPage.Focus.cs).</summary>
        public const string Rail = "rail";

        /// <summary>A screen that is all content and has no layout: a plugin's page, and every tab not named here. One graph serves them all.</summary>
        public static readonly FocusGraph Plain = new(new[] { Region(Main) }, Main);

        private static FocusRegion Region(string id, params (string Move, string To)[] moves)
        {
            var named = new Dictionary<string, IReadOnlyList<MoveTarget>>(StringComparer.Ordinal);
            foreach (var (move, to) in moves) named[move] = new[] { new MoveTarget(to) };
            return new FocusRegion(id, null, named);
        }
    }
}
