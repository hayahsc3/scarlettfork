using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Scarlett.Surfaces;
using System;
using System.Collections.Generic;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// What a surface hands the renderer to draw its layout: its view model (the feeds and actions generic nodes bind
    /// to), its parts by name, its smart primitives by node type (Home's row for <c>carousel</c>), the projection that
    /// gives its items' fields, and the dispatcher of the thread its elements live on. A surface fills one in and passes
    /// it to <see cref="LayoutRenderer.Render"/>.
    /// </summary>
    internal sealed class SurfaceBinding
    {
        private static readonly IReadOnlyDictionary<string, FrameworkElement> None = new Dictionary<string, FrameworkElement>();

        /// <summary>
        /// The surface's view model. Null draws only parts, smart primitives and nodes that bind nothing: Scarlett
        /// Default's Home is drawn this way at startup, before Home's model exists, and binds nothing.
        /// </summary>
        public SurfaceModel? Model { get; init; }

        /// <summary>The surface's parts by name (<c>home.hero.buttons</c>): its own elements, moved into the layout's tree.</summary>
        public IReadOnlyDictionary<string, FrameworkElement> Parts { get; init; } = None;

        /// <summary>The elements the surface draws its smart primitives with, by node type (<c>carousel</c>: Home's row).</summary>
        public IReadOnlyDictionary<string, FrameworkElement> Smart { get; init; } = None;

        private IItemProjection? _items;
        private Func<IItemProjection>? _makeItems;

        /// <summary>
        /// The fields of the surface's items (<see cref="GameFields.Create"/> for games); null when its layout draws no
        /// items. Given through <see cref="ItemsFrom"/>, it is made the first time a node reads an item's field.
        /// </summary>
        public IItemProjection? Items
        {
            get => _items ??= _makeItems?.Invoke();
            init => _items = value;
        }

        /// <summary>
        /// Makes <see cref="Items"/> when a node first reads an item's field, so a layout that draws no items (Scarlett
        /// Default's of every tab) builds no projection.
        /// </summary>
        public Func<IItemProjection>? ItemsFrom
        {
            get => _makeItems;
            init => _makeItems = value;
        }

        /// <summary>The UI thread's dispatcher: a feed changed on another thread is redrawn there.</summary>
        public required DispatcherQueue Dispatcher { get; init; }

        /// <summary>The element for a smart primitive, or null when the surface supplies none.</summary>
        internal FrameworkElement? SmartFor(string type) => Smart.TryGetValue(type, out var element) ? element : null;
    }
}
