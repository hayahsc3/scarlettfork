using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The shell's panels (Settings and its pages, ≡ Options, Sort and filter, confirmations, pickers, the controller map,
    /// the living room's menus…), the top one taking the controller. While one is open they are the panel layer of the
    /// surface stack, over every screen but one opened over them (<see cref="SurfaceStack.PushOverPanels"/>: Quick access's
    /// card), which tells it how many are open as they open and close; when the last closes, the screen under them
    /// gets the keyboard focus back. The panels draw their own hints and keep their own cursors, so there is nothing to
    /// redraw when one opens or closes over a screen.
    /// </summary>
    internal sealed class PanelStack : IStackedSurface, IReadOnlyList<PadPanel>
    {
        private readonly List<PadPanel> _panels = new();
        private readonly Grid _host;
        private readonly UIElement _scrim;
        private readonly SurfaceStack _surfaces;
        private readonly Action _focusScreen;

        /// <param name="host">Where the panels are put unless one asks for another place (ShellPage's PanelHost).</param>
        /// <param name="scrim">The shade behind them, over the screens.</param>
        /// <param name="surfaces">The surface stack the panels go over.</param>
        /// <param name="focusScreen">Gives the keyboard focus back to the screen on top of the stack, once the last panel closed.</param>
        public PanelStack(Grid host, UIElement scrim, SurfaceStack surfaces, Action focusScreen)
        {
            _host = host;
            _scrim = scrim;
            _surfaces = surfaces;
            _focusScreen = focusScreen;
        }

        public int Count => _panels.Count;

        public PadPanel this[int index] => _panels[index];

        public bool Contains(PadPanel panel) => _panels.Contains(panel);

        public IEnumerator<PadPanel> GetEnumerator() => _panels.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // ── On the surface stack ────────────────────────────────────────

        public void Activate() { }

        public void Deactivate() { }

        /// <summary>The top panel has the press; B, ≡ and View close it when it doesn't use them. Nothing under it gets one.</summary>
        public bool HandleInput(PadButton b)
        {
            var top = _panels[^1];
            if (top.Handle(b)) return true;
            if (b is PadButton.B or PadButton.Menu or PadButton.View) Pop();
            return true;
        }

        // Every panel draws its own cursor.
        public void RefreshFocus() { }

        // ── Opening and closing ─────────────────────────────────────────

        /// <summary>A panel on top, in the shell's panel host or in <paramref name="host"/> (the menu's overlay, for its pages).</summary>
        public void Push(PadPanel p, Grid? host = null)
        {
            p.Back ??= Pop;
            p.CoverPanelUnder(_panels.Count > 0); // each time: ≡ Options' panel is kept and shown again
            (host ?? _host).Children.Add(p);
            _panels.Add(p);
            _surfaces.OpenPanels(this, _panels.Count);
            UpdateScrim();
            _host.DispatcherQueue.TryEnqueue(p.Show); // after it's in the tree, so the slide-in animates
            UiSound.Play(ElementSoundKind.Show);
        }

        public void Pop()
        {
            if (_panels.Count == 0) return;
            var p = _panels[^1];
            _panels.RemoveAt(_panels.Count - 1);
            p.Hide();
            _ = RemoveLater(p);
            UpdateScrim();
            if (_panels.Count == 0)
            {
                _surfaces.ClosePanels(this);
                _focusScreen();
            }
            else
            {
                _surfaces.PanelClosed(_panels.Count);
                // The last panel opened over a screen that was itself opened over the panels left: it has the presses again.
                if (_surfaces.PanelsCovered) _focusScreen();
            }
            UiSound.Play(ElementSoundKind.Hide);
        }

        public void CloseAll()
        {
            if (_panels.Count > 0)
            {
                // Rare (a press or a change of screen), and worth a line: which step closed what was open.
                var callers = new System.Diagnostics.StackTrace(1, false).GetFrames().Take(4).Select(f => f.GetMethod()?.Name);
                DebugLogger.Log($"[Panels] closing all {_panels.Count} (top: {_panels[^1].Title}), from {string.Join(" ← ", callers)}");
            }
            while (_panels.Count > 0) Pop();
        }

        /// <summary>
        /// Closes the panels over the first <paramref name="depth"/>, top first: those opened over a screen that was itself
        /// opened over <paramref name="depth"/> panels (SurfaceStack.PanelsUnder), which stay as they are.
        /// </summary>
        public void CloseAbove(int depth)
        {
            while (_panels.Count > System.Math.Max(0, depth)) Pop();
        }

        /// <summary>
        /// Takes the top panel off without closing it: it stays in the tree as it is (the View all grid behind the game page
        /// it opened). The scrim and the keyboard focus are left to the caller.
        /// </summary>
        public void TakeTop()
        {
            _panels.RemoveAt(_panels.Count - 1);
            if (_panels.Count == 0) _surfaces.ClosePanels(this);
            else _surfaces.PanelClosed(_panels.Count);
        }

        /// <summary>A panel taken off with <see cref="TakeTop"/> is the top one again (the game page opened from it closed with B).</summary>
        public void PutBack(PadPanel p)
        {
            _panels.Add(p);
            _surfaces.OpenPanels(this, _panels.Count);
            UpdateScrim();
        }

        public void UpdateScrim()
        {
            bool hasPanel = _panels.Count > 0;
            _scrim.Opacity = hasPanel ? 1 : 0;
            _scrim.IsHitTestVisible = hasPanel;
        }

        private static async Task RemoveLater(PadPanel p)
        {
            await Task.Delay(300);
            if (p.Parent is Grid host) host.Children.Remove(p);
        }
    }
}
