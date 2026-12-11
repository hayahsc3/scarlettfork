using System;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// A screen's view model: everything it shows as data feeds and everything it does as actions, each under a stable
    /// ID (docs/modular-architecture.md, "Surfaces and the surface stack"). The IDs are the screen's contract: phase 4's
    /// layout renderer binds a theme's layout to them, so an ID is never renamed once a theme can use it. No XAML here,
    /// so the tests can hold a model to its contract.
    /// </summary>
    internal abstract class SurfaceModel
    {
        private readonly Dictionary<string, Func<object?>> _feeds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Func<object?, bool>> _actions = new(StringComparer.Ordinal);

        /// <summary>The data feeds' IDs.</summary>
        public IEnumerable<string> FeedIds => _feeds.Keys;

        /// <summary>The actions' IDs.</summary>
        public IEnumerable<string> ActionIds => _actions.Keys;

        protected void AddFeed(string id, Func<object?> read) => _feeds.Add(id, read);

        protected void AddAction(string id, Func<object?, bool> run) => _actions.Add(id, run);

        /// <summary>A feed's current value; null for an ID this screen doesn't have.</summary>
        public object? Read(string id) => _feeds.TryGetValue(id, out var read) ? read() : null;

        /// <summary>Runs an action. False when the ID is unknown or the action had nothing to do.</summary>
        public bool Run(string id, object? argument = null) => _actions.TryGetValue(id, out var run) && run(argument);

        /// <summary>
        /// A feed's value changed, by its ID (docs/layout-renderer.md, "Data"). Raised on the thread that made the
        /// change, once per feed per change, after the model is consistent again, so a handler can read any feed. A
        /// layout's generic nodes redraw from it; parts keep redrawing themselves as before. A model raises it from the
        /// step its screen is drawn from a layout: Home's and the Library's do now.
        /// </summary>
        public event Action<string>? FeedChanged;

        /// <summary>Whether anything listens to <see cref="FeedChanged"/>: with nothing listening, a model needn't note what it changes.</summary>
        protected bool HasFeedListeners => FeedChanged != null;

        /// <summary>Tells the listeners a feed's value changed.</summary>
        protected void Announce(string feed) => FeedChanged?.Invoke(feed);
    }
}
