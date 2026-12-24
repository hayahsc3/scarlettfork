using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout
{
    /// <summary>
    /// Where the cursor is: on one of the frame's regions (the header's buttons) or on one of the showing screen's, by
    /// the region's ID, and its place in that region. Only the hero's buttons use the place (Play is 0, Options 1); every
    /// other region keeps its own pick (the row's tile, the card, the rail's section) in its model.
    /// </summary>
    internal readonly record struct FocusSpot(bool InFrame, string Region, int Place = 0)
    {
        /// <summary>"buttons", "buttons:1": how the tests write a spot.</summary>
        public override string ToString() => Place > 0 ? $"{Region}:{Place}" : Region;
    }

    /// <summary>A region the cursor can be on: its ID, the part it is (when it is a part) and its named moves.</summary>
    internal sealed record FocusRegion(string Id, string? Name, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Moves);

    /// <summary>A region's rectangle on screen, in pixels, in one coordinate space shared by every region of a graph.</summary>
    internal readonly record struct FocusRect(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;

        /// <summary>Nothing to see or point at: no width or no height.</summary>
        public bool IsEmpty => !(Width > 0) || !(Height > 0);

        /// <summary>Whether <paramref name="inner"/> lies inside this rectangle, allowing half a pixel for rounding.</summary>
        public bool Contains(FocusRect inner) =>
            inner.X >= X - 0.5 && inner.Y >= Y - 0.5 && inner.Right <= Right + 0.5 && inner.Bottom <= Bottom + 0.5;
    }

    /// <summary>
    /// The spatial rule (docs/layout-renderer.md, section 7, "Spatial moves"), on plain rectangles: where a move a region
    /// doesn't name goes in a variant that asks for it. A region lies in a direction when it reaches further that way
    /// than the cursor's region does and starts beyond its near edge; of those, one that overlaps the cursor's row (for
    /// Left and Right) or its column (for Up and Down) comes first, then the nearest by the gap between the two, then the
    /// one whose middle is closest across the move. <c>back</c> is never spatial.
    /// </summary>
    internal static class SpatialMove
    {
        /// <summary>Whether <paramref name="to"/> lies in the direction <paramref name="move"/> from <paramref name="from"/>.</summary>
        public static bool InDirection(FocusRect from, FocusRect to, string move) => move switch
        {
            FocusManager.Right => (from.X < to.X || from.Right <= to.X) && from.Right < to.Right,
            FocusManager.Left => (from.Right > to.Right || from.X >= to.Right) && from.X > to.X,
            FocusManager.Down => (from.Y < to.Y || from.Bottom <= to.Y) && from.Bottom < to.Bottom,
            FocusManager.Up => (from.Bottom > to.Bottom || from.Y >= to.Bottom) && from.Y > to.Y,
            _ => false,
        };

        /// <summary>Whether <paramref name="to"/> shares the cursor's row (a move Left or Right) or column (Up or Down).</summary>
        public static bool Overlaps(FocusRect from, FocusRect to, string move) => move is FocusManager.Left or FocusManager.Right
            ? to.Y < from.Bottom && to.Bottom > from.Y
            : to.X < from.Right && to.Right > from.X;

        /// <summary>The squared gap between two rectangles (zero when they touch or overlap).</summary>
        public static double Gap(FocusRect from, FocusRect to)
        {
            double dx = Math.Max(0, Math.Max(from.X - to.Right, to.X - from.Right));
            double dy = Math.Max(0, Math.Max(from.Y - to.Bottom, to.Y - from.Bottom));
            return dx * dx + dy * dy;
        }

        /// <summary>How far apart the two middles are across the move: down for Left and Right, along for Up and Down.</summary>
        public static double Across(FocusRect from, FocusRect to, string move) => move is FocusManager.Left or FocusManager.Right
            ? Math.Abs(from.Y + from.Height / 2 - (to.Y + to.Height / 2))
            : Math.Abs(from.X + from.Width / 2 - (to.X + to.Width / 2));

        /// <summary>
        /// The nearest of <paramref name="candidates"/> (each an ID and its rectangle, the cursor's own region and empty
        /// rectangles left out) in the direction <paramref name="move"/> from <paramref name="from"/>, or null when none
        /// lies that way. Ties go to the first in the list.
        /// </summary>
        public static string? Pick(FocusRect from, string move, IEnumerable<(string Id, FocusRect Rect)> candidates)
        {
            var best = new Choice();
            foreach (var (id, rect) in candidates) best.Offer(from, move, id, rect);
            return best.Id;
        }

        /// <summary>The best candidate so far, compared without allocating.</summary>
        internal struct Choice
        {
            private bool _overlaps;
            private double _gap, _across;

            public string? Id { get; private set; }

            public void Offer(FocusRect from, string move, string id, FocusRect rect)
            {
                if (rect.IsEmpty || !InDirection(from, rect, move)) return;
                bool overlaps = Overlaps(from, rect, move);
                double gap = Gap(from, rect), across = Across(from, rect, move);
                if (Id != null)
                {
                    if (_overlaps && !overlaps) return;
                    if (_overlaps == overlaps && (gap > _gap || gap == _gap && across >= _across)) return;
                }
                (Id, _overlaps, _gap, _across) = (id, overlaps, gap, across);
            }
        }
    }

    /// <summary>
    /// One set of regions the cursor moves between: the frame's (from <c>shell.json</c>) or one screen's (from its
    /// layout, or written in code for a screen without one yet, <see cref="ScreenRegions"/>). It holds the regions and
    /// their moves, the region the screen starts on, where the cursor lands coming in from the frame, and three
    /// questions only the screen can answer, asked when a move looks for its target: whether a region is showing,
    /// whether a move's <c>when</c> holds (read from the screen's feeds), and how many places a region has. A region
    /// without an ID can't be named by a move, so it isn't one here. In a variant that asks for spatial moves
    /// (<see cref="Spatial"/>) a fourth question, where each region is on screen, is asked only when a move the region
    /// doesn't name is made (<see cref="Nearest"/>).
    /// </summary>
    internal sealed class FocusGraph
    {
        private readonly Dictionary<string, FocusRegion> _regions = new(StringComparer.Ordinal);
        private readonly Func<string, bool>? _showing;
        private readonly Func<LayoutWhen, bool>? _holds;
        private readonly Func<string, int>? _places;
        private readonly Func<string, FocusRect?>? _bounds;
        private readonly Func<string, bool>? _empty;

        /// <param name="regions">The regions, by their IDs (the first of two with one ID is kept).</param>
        /// <param name="start">The region the screen starts on: where showing a tab, and a move into it that names no entry, put the cursor.</param>
        /// <param name="enter">Where the cursor lands coming in from the frame, by the move's name.</param>
        /// <param name="showing">Whether a region is on screen now; without it every region is.</param>
        /// <param name="holds">Whether a move's <c>when</c> holds now; without it every one does.</param>
        /// <param name="places">How many places a region has (the hero's buttons: 2 while Options shows); without it, one each.</param>
        /// <param name="spatial">Whether a move a region doesn't name goes to the nearest region on screen that way.</param>
        /// <param name="bounds">Where a region is on screen now (null when it can't be told); asked only for a spatial move.</param>
        /// <param name="empty">Whether a region has nothing in it to put the cursor on now (a list with no items); without it, none is.</param>
        public FocusGraph(IEnumerable<FocusRegion> regions, string? start, IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>>? enter = null,
            Func<string, bool>? showing = null, Func<LayoutWhen, bool>? holds = null, Func<string, int>? places = null,
            bool spatial = false, Func<string, FocusRect?>? bounds = null, Func<string, bool>? empty = null)
        {
            foreach (var region in regions) _regions.TryAdd(region.Id, region);
            Start = start;
            Enter = enter ?? LayoutNode.NoMoves;
            _showing = showing;
            _holds = holds;
            _places = places;
            Spatial = spatial;
            _bounds = bounds;
            _empty = empty;
        }

        /// <summary>
        /// The regions of a resolved layout, its start (or <paramref name="start"/> when the layout names none), its
        /// entries and whether it asks for spatial moves; <paramref name="bounds"/> tells where a region is on screen.
        /// </summary>
        public static FocusGraph FromPlan(LayoutPlan plan, string? start = null, Func<string, bool>? showing = null, Func<LayoutWhen, bool>? holds = null,
            Func<string, int>? places = null, Func<string, FocusRect?>? bounds = null, Func<string, bool>? empty = null)
        {
            var regions = new List<FocusRegion>();
            foreach (var region in plan.Regions)
                if (region.Id != null) regions.Add(new FocusRegion(region.Id, region.Name, region.Moves));
            return new FocusGraph(regions, plan.FocusStart ?? start, plan.FocusEnter, showing, holds, places, plan.FocusSpatial, bounds, empty);
        }

        public string? Start { get; }

        /// <summary>Whether a move a region doesn't name goes to the nearest showing region on screen in that direction.</summary>
        public bool Spatial { get; }

        public IReadOnlyDictionary<string, IReadOnlyList<MoveTarget>> Enter { get; }

        public IReadOnlyCollection<FocusRegion> Regions => _regions.Values;

        /// <summary>A region by its ID, or null.</summary>
        public FocusRegion? Region(string id) => _regions.TryGetValue(id, out var region) ? region : null;

        /// <summary>The ID of the region that is the part <paramref name="name"/>, or null.</summary>
        public string? Named(string name)
        {
            foreach (var region in _regions.Values)
                if (region.Name == name) return region.Id;
            return null;
        }

        /// <summary>How many places a region has, at least one.</summary>
        public int Places(string id) => _places == null ? 1 : Math.Max(1, _places(id));

        /// <summary>Whether a move can go to this target now: the region is here, is showing with something in it, and the move's <c>when</c> holds.</summary>
        public bool Takes(MoveTarget target) => Open(target) && !Empty(target.Id);

        /// <summary>As <see cref="Takes"/>, but for a region with nothing in it now: a move goes on through it.</summary>
        public bool TakesNothing(MoveTarget target) => Open(target) && Empty(target.Id);

        /// <summary>Whether the cursor can be seen on a region now: it is here, is showing, and has something in it.</summary>
        public bool Holds(string id) => _regions.ContainsKey(id) && Showing(id) && !Empty(id);

        private bool Open(MoveTarget target) =>
            _regions.ContainsKey(target.Id) && Showing(target.Id) && (target.When == null || _holds == null || _holds(target.When));

        private bool Showing(string id) => _showing == null || _showing(id);

        private bool Empty(string id) => _empty != null && _empty(id);

        /// <summary>
        /// Where a spatial <paramref name="move"/> goes from <paramref name="from"/>: the nearest other showing region on
        /// screen in that direction (<see cref="SpatialMove"/>), or null when the graph isn't spatial, the move is
        /// <c>back</c>, the region names the move itself, or nothing lies that way. Each region's rectangle is asked for
        /// once, now; nothing is kept.
        /// </summary>
        public string? Nearest(string from, string move)
        {
            if (!Spatial || _bounds == null || move == FocusManager.Back) return null;
            if (!_regions.TryGetValue(from, out var region) || region.Moves.ContainsKey(move)) return null;
            if (_bounds(from) is not { IsEmpty: false } origin) return null;
            var best = new SpatialMove.Choice();
            foreach (var other in _regions.Values)
                if (other.Id != from && Holds(other.Id) && _bounds(other.Id) is { } rect) best.Offer(origin, move, other.Id, rect);
            return best.Id;
        }
    }

    /// <summary>
    /// The launcher's one cursor (docs/layout-renderer.md, section 7): the frame's regions and the showing screen's are
    /// one set, and the cursor is on one of them. Free of XAML; the shell owns one and tells it which screen is showing,
    /// and asks it where a move goes. Inside a region nothing is the manager's: a region handles the controller along its
    /// own axis itself and asks the manager only when it can't use a press. The manager answers from the named moves:
    /// <list type="bullet">
    /// <item>From a screen's region, the move as the screen names it: the first target that is showing and whose
    /// <c>when</c> holds. When the region doesn't name the move and the screen's variant is spatial, the nearest region
    /// on screen that way. When neither gives a region, the same move is tried out of the frame's content region, where
    /// the screen sits (Up from Home's buttons goes to the header that way), by the frame's named moves.</item>
    /// <item>From a frame's region, the frame's move, or in a spatial frame the nearest of its regions that way when the
    /// region doesn't name it; a move to the content lands in the showing screen, where the screen's
    /// <c>focus.enter</c> says for that move, otherwise on the region it starts on.</item>
    /// <item>A move that names nothing the cursor can take leaves it where it is.</item>
    /// <item>A list with no items has nothing to show the cursor on: a move passes it by for the next target, or goes on
    /// through it the way it was going. Only <c>back</c> still lands there, so B always leads out.</item>
    /// </list>
    /// Landing on a region by Left puts the cursor on its last place (Options, coming to the hero's buttons from the
    /// panel), any other move on its first. Nothing here runs per frame: a press is a few dictionary lookups and the
    /// screen's own answers, with nothing allocated; only a spatial move asks where regions are on screen.
    /// </summary>
    internal sealed class FocusManager
    {
        public const string Up = "up", Down = "down", Left = "left", Right = "right", Back = "back";

        private string? _content;

        public FocusManager(FocusGraph frame)
        {
            Frame = frame;
            _content = frame.Named(ShellLayout.Content);
        }

        /// <summary>The frame's regions: the header's buttons and the content, where the showing screen is.</summary>
        public FocusGraph Frame { get; private set; }

        /// <summary>The showing screen's regions; null until the shell shows its first tab.</summary>
        public FocusGraph? Screen { get; private set; }

        public FocusSpot Cursor { get; private set; }

        /// <summary>Where the showing screen starts, or null with no screen.</summary>
        public FocusSpot? Start => Screen?.Start is string start ? new FocusSpot(false, start) : null;

        /// <summary>The cursor is on this region of the showing screen.</summary>
        public bool On(string region) => !Cursor.InFrame && Cursor.Region == region;

        /// <summary>
        /// Where the cursor goes when it can't be seen where it is (its region of the screen hid, or its list emptied, with
        /// the cursor on it): where the screen starts. Null while it can be seen, and when the start is no better.
        /// </summary>
        public FocusSpot? Lost => !Cursor.InFrame && Screen is { Start: string start } screen && screen.Region(Cursor.Region) != null
            && !screen.Holds(Cursor.Region) && screen.Holds(start) ? new FocusSpot(false, start) : null;

        /// <summary>Puts the cursor on a spot. What else a move does (the rings, the footer, the sound) is the shell's.</summary>
        public void Put(FocusSpot spot) => Cursor = spot;

        /// <summary>
        /// A tab is shown: its regions are the screen's now, and the cursor goes to where it starts, except that when the
        /// same screen is shown again with the cursor on <paramref name="keep"/> (its search bar) it stays there.
        /// </summary>
        public void Show(FocusGraph screen, string? keep = null)
        {
            bool stay = keep != null && ReferenceEquals(screen, Screen) && On(keep);
            Screen = screen;
            if (!stay && Start is { } start) Cursor = start;
        }

        /// <summary>The showing screen was drawn again from another layout: its regions change, the cursor isn't moved.</summary>
        public void Redraw(FocusGraph screen) => Screen = screen;

        /// <summary>
        /// The frame was drawn again from another layout (a development switch): its regions change. A cursor on the
        /// frame stays on the region with the same ID when the new frame has it showing, otherwise it goes to where the
        /// showing screen starts; a cursor on the screen isn't moved.
        /// </summary>
        public void Reframe(FocusGraph frame)
        {
            Frame = frame;
            _content = frame.Named(ShellLayout.Content);
            if (Cursor.InFrame && !frame.Takes(new MoveTarget(Cursor.Region)) && Start is { } start) Cursor = start;
        }

        /// <summary>Where <paramref name="move"/> takes the cursor from where it is, or null when it stays.</summary>
        public FocusSpot? Find(string move) => Find(Cursor, move);

        /// <summary>Where <paramref name="move"/> takes the cursor from <paramref name="from"/>, or null when it stays.</summary>
        public FocusSpot? Find(FocusSpot from, string move)
        {
            if (!from.InFrame && Screen != null && Screen.Region(from.Region) is { } region)
            {
                if (region.Moves.TryGetValue(move, out var named) && First(Screen, named, move) is string target)
                    return new FocusSpot(false, target, Land(Screen, target, move));
                // A direction the region doesn't name, in a spatial variant: the nearest region on screen that way.
                if (Screen.Nearest(from.Region, move) is string near)
                    return new FocusSpot(false, near, Land(Screen, near, move));
            }

            // A move the screen doesn't name goes on as the same move out of the frame's content, where the screen is.
            string? frameFrom = from.InFrame ? from.Region : _content;
            if (frameFrom == null || Frame.Region(frameFrom) is not { } frameRegion) return null;
            if (frameRegion.Moves.TryGetValue(move, out var targets))
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    var next = targets[i];
                    if (next.Id == _content)
                    {
                        // Into the content: the showing screen. From the content itself that would go nowhere.
                        if (from.InFrame) return Enter(move);
                        continue;
                    }
                    if (Frame.Takes(next)) return new FocusSpot(true, next.Id, Land(Frame, next.Id, move));
                }
                return null;
            }
            // Between the frame's own regions a spatial frame finds the nearest one; the content is entered as by a move.
            if (from.InFrame && Frame.Nearest(from.Region, move) is string nearest)
                return nearest == _content ? Enter(move) : new FocusSpot(true, nearest, Land(Frame, nearest, move));
            return null;
        }

        /// <summary>Where a move from the frame lands in the showing screen: its entry for that move, otherwise its start.</summary>
        public FocusSpot? Enter(string move)
        {
            if (Screen == null) return null;
            if (Screen.Enter.TryGetValue(move, out var targets) && First(Screen, targets, move) is string target)
                return new FocusSpot(false, target, Land(Screen, target, move));
            return Start;
        }

        /// <summary>The named move a button makes when its region can't use it: a direction, or <c>back</c> for B; null for any other.</summary>
        public static string? MoveOf(PadButton button) => button switch
        {
            PadButton.Up => Up,
            PadButton.Down => Down,
            PadButton.Left => Left,
            PadButton.Right => Right,
            PadButton.B => Back,
            _ => null,
        };

        /// <summary>
        /// The first target that takes the cursor. When none does, the move goes on the same way from each target that is
        /// a list with no items, in order, so what lies past them is still reached. B takes the first target that is
        /// showing, items or not: skipping one would send B on to another region, and two that name each other as the way
        /// round an empty list would pass the cursor between them for ever.
        /// </summary>
        private static string? First(FocusGraph graph, IReadOnlyList<MoveTarget> targets, string move, HashSet<string>? passed = null)
        {
            bool empty = false;
            for (int i = 0; i < targets.Count; i++)
            {
                if (graph.Takes(targets[i])) return targets[i].Id;
                if (!graph.TakesNothing(targets[i])) continue;
                if (move == Back) return targets[i].Id;
                empty = true;
            }
            if (!empty) return null;
            // Only a move into an empty list gets here, so only that allocates. Each list is passed once: they may name each other.
            passed ??= new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < targets.Count; i++)
                if (graph.TakesNothing(targets[i]) && passed.Add(targets[i].Id)
                    && graph.Region(targets[i].Id)!.Moves.TryGetValue(move, out var on) && First(graph, on, move, passed) is string past)
                    return past;
            return null;
        }

        /// <summary>The place the cursor lands on in a region: its last coming in by Left (from its right), otherwise its first.</summary>
        private static int Land(FocusGraph graph, string region, string move) => move == Left ? graph.Places(region) - 1 : 0;
    }
}
