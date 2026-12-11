using System;

namespace Scarlett.Layout
{
    /// <summary>
    /// The pick of a <c>list</c> or a drawn <c>carousel</c> that binds no <c>selected</c> feed (docs/layout-renderer.md,
    /// "Drawing a layout"): the screen keeps no place for it (the Library, the Store and Game Pass keep their picks in
    /// their own controls), so the list keeps its own. It starts on the first item, steps one item at a time along the
    /// list and stops at its ends, and when the items change it stays on the same item (by its focus ID,
    /// <see cref="ItemKeys"/>) while that is still there, otherwise at the same place, moved back onto the last item when
    /// the list got shorter. Free of XAML, so the tests hold the arithmetic; a step allocates nothing.
    /// </summary>
    internal sealed class ListPick
    {
        private readonly int _limit;
        private object? _items;

        /// <param name="limit">How many items can be picked at most: a list draws only its first <see cref="LayoutLimits.MaxListItems"/>, a carousel all of them.</param>
        public ListPick(int limit = int.MaxValue) => _limit = Math.Max(0, limit);

        /// <summary>The picked item's place, from the first; -1 while there are no items.</summary>
        public int Index { get; private set; } = -1;

        /// <summary>How many items can be picked now.</summary>
        public int Count { get; private set; }

        /// <summary>The picked item, read from the items last shown; null while there is none.</summary>
        public object? Item => LayoutValues.ItemAt(_items, Index);

        /// <summary>
        /// The items feed's new value: the pick stays on the same item when it is still there, otherwise at the same
        /// place (the last item's when the list is shorter now, the first when there was no pick); none when it is empty.
        /// </summary>
        public void Follow(object? items)
        {
            string? key = Index >= 0 ? ItemKeys.Of(Item) : null;
            int was = Index;
            _items = items;
            Count = Math.Min(LayoutValues.CountOf(items), _limit);
            if (Count == 0)
            {
                Index = -1;
                return;
            }
            if (key != null)
                for (int i = 0; i < Count; i++)
                    if (ItemKeys.Of(LayoutValues.ItemAt(items, i)) == key)
                    {
                        Index = i;
                        return;
                    }
            Index = was < 0 ? 0 : Math.Min(was, Count - 1);
        }

        /// <summary>Moves the pick <paramref name="by"/> items along the list (-1 back, 1 on); false at its ends, where it stays.</summary>
        public bool Step(int by)
        {
            int to = Index + by;
            if (Index < 0 || to < 0 || to >= Count) return false;
            Index = to;
            return true;
        }
    }
}
