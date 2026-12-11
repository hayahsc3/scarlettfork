using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using System;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The control switch's progress window (<see cref="ControlSwitchWindow"/>) while a switch runs or shows why it failed:
    /// the surface stack's modal layer, so it takes every press ahead of the welcome tour, the panels and the screens (the
    /// sleep screen and Sleep when idle's notice still come first, in OnPad). It goes over everything in the shell
    /// (notifications are a window of their own, above it). What a switch does and the prompts that start one are <see cref="ControlSwitchFlow"/>'s.
    /// </summary>
    internal sealed class ControlSwitchSurface : IStackedSurface
    {
        private readonly SurfaceStack _stack;
        private readonly Grid _root;
        private readonly Action _focusShell;

        /// <param name="root">ShellPage's root, which the window goes into, on top.</param>
        /// <param name="focusShell">Gives the shell the keyboard focus, so keys reach its handler (and so the window), not a text box behind it.</param>
        public ControlSwitchSurface(SurfaceStack stack, Grid root, Action focusShell)
        {
            _stack = stack;
            _root = root;
            _focusShell = focusShell;
        }

        /// <summary>The window up now (null when none).</summary>
        public ControlSwitchWindow? Window { get; private set; }

        /// <summary>Over everything, wherever Scarlett is (Settings in either layout, another panel, Home).</summary>
        public void Show(ControlSwitchWindow window)
        {
            Window = window;
            _stack.ShowModal(this);
            _root.Children.Add(window);
            // Keys reach OnKeyDown (and so the window), not a text box behind it.
            _focusShell();
            UiSound.Play(ElementSoundKind.Show);
        }

        /// <summary>The window closed: the stack's input goes back to the tour, the panels and the screens, unless another took its place.</summary>
        public void Closed(ControlSwitchWindow window)
        {
            if (Window != window) return;
            Window = null;
            _stack.HideModal(this);
        }

        public void Activate() { }

        public void Deactivate() { }

        /// <summary>Every press while the window is up: only A or B, after a failure, do anything (close it).</summary>
        public bool HandleInput(PadButton button) => Window?.Handle(button) ?? true;

        public void RefreshFocus() { }
    }
}
