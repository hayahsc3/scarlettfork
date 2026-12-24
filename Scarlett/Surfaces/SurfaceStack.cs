using System;
using Scarlett.Services;
using System.Collections.Generic;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// What the surface stack drives in a screen (<see cref="ISurface"/> without its view, so the stack is tested without
    /// WinUI).
    /// </summary>
    internal interface IStackedSurface
    {
        /// <summary>The screen comes up (also when it was already showing and its tab is chosen again).</summary>
        void Activate();

        /// <summary>Another screen took its place, or it closed.</summary>
        void Deactivate();

        /// <summary>A controller press while this screen has the cursor. True when it used it.</summary>
        bool HandleInput(PadButton button);

        /// <summary>
        /// Redraws the focus ring: the cursor moved between the header and the content, or to another screen (also back to
        /// this one, when the screen over it closed).
        /// </summary>
        void RefreshFocus();
    }

    /// <summary>
    /// The screens on top of each other: a tab at the bottom, anything opened over it above (the game page, its media
    /// viewer, the game menu), and the panels over everything while one is open. Input goes to the top and falls through
    /// until one uses it. A guide (the welcome tour) sees each press before all of them, and a modal window (the control
    /// switch's progress) before the guide. A screen can also be opened over the panels (<see cref="PushOverPanels"/>:
    /// Quick access's card over Settings): it has the presses ahead of the panels open under it, and a panel opened after
    /// it (from it) is above it again, until that panel closes.
    /// </summary>
    internal sealed class SurfaceStack
    {
        private readonly List<IStackedSurface> _over = new();
        /// <summary>
        /// For each screen in <see cref="_over"/>, how many panels were open under it when it was opened over them
        /// (<see cref="PushOverPanels"/>); 0 for a screen opened the usual way, which the panels cover. Never more than
        /// the panels open now: closing panels lowers it.
        /// </summary>
        private readonly List<int> _panelsUnder = new();
        /// <summary>How many panels are open (as the panel layer last said): 0 while none is.</summary>
        private int _panelDepth;

        /// <summary>The tab showing.</summary>
        public IStackedSurface? Base { get; private set; }

        /// <summary>
        /// The panels (Settings, ≡ Options, confirmations, pickers and the other side panels) while one is open: above every
        /// screen, whatever opens after them, so they have the controller first, but for a screen opened over them
        /// (<see cref="PushOverPanels"/>). One opened from the game menu sits over the menu, and the menu has the controller
        /// again once it closes. Null while no panel is open.
        /// </summary>
        public IStackedSurface? Panels { get; private set; }

        /// <summary>The screen on top of the others (under the panels, unless it was opened over them).</summary>
        private IStackedSurface? TopScreen => _over.Count > 0 ? _over[^1] : Base;

        /// <summary>What has the presses first: the panels, or a screen opened over the panels open now.</summary>
        public IStackedSurface? Top => PanelsCovered ? TopScreen : Panels ?? TopScreen;

        /// <summary>
        /// A screen was opened over the panels open now (<see cref="PushOverPanels"/>), and no panel was opened over it since:
        /// it has the presses, and the panels under it don't.
        /// </summary>
        public bool PanelsCovered => Panels != null && _panelsUnder.Count > 0 && _panelsUnder[^1] > 0 && _panelsUnder[^1] >= _panelDepth;

        /// <summary>
        /// The guide while it runs (the welcome tour), over everything: it sees each press before the panels, the screens and
        /// the shell's own buttons, and holds back the ones it doesn't allow; the rest go on as if it weren't there. It
        /// covers nothing (<see cref="Covered"/> and <see cref="Top"/> leave it out). Null while none runs.
        /// </summary>
        public IStackedSurface? Guide { get; private set; }

        /// <summary>
        /// The modal window while it's up (the control switch's progress), over everything, the guide included: it takes
        /// every press, so nothing behind it can be driven until it goes. Like the guide it covers nothing
        /// (<see cref="Covered"/> and <see cref="Top"/> leave it out). Null while none is up.
        /// </summary>
        public IStackedSurface? Modal { get; private set; }

        /// <summary>Something is open over the tab: a screen or a panel.</summary>
        public bool Covered => Panels != null || _over.Count > 0;

        /// <summary><see cref="Covered"/> changed.</summary>
        public event Action? CoverChanged;

        private void Uncover(bool before)
        {
            if (Covered != before) CoverChanged?.Invoke();
        }

        /// <summary>The screen is on the stack: the tab, something open over it, the panels, the guide or the modal window.</summary>
        public bool Contains(IStackedSurface surface) =>
            ReferenceEquals(Base, surface) || ReferenceEquals(Panels, surface) || ReferenceEquals(Guide, surface)
            || ReferenceEquals(Modal, surface) || _over.Contains(surface);

        /// <summary>A tab takes the bottom; the one it replaces is deactivated. What's open over it stays.</summary>
        public void SetBase(IStackedSurface surface)
        {
            if (ReferenceEquals(Base, surface)) return;
            var old = Base;
            Base = surface;
            old?.Deactivate();
        }

        /// <summary>
        /// A screen opens over the others (under the panels, when one is open). One already open stays where it is (a game
        /// page opened again for another game).
        /// </summary>
        public void Push(IStackedSurface surface) => Push(surface, 0);

        /// <summary>
        /// A screen opens over everything, the panels open now included (Quick access's card over Settings): it has the
        /// presses ahead of them, and they stay as they are under it. A panel opened after it goes over it, as panels do,
        /// and it has the presses again once that panel closes. With no panel open it is the same as <see cref="Push"/>.
        /// One already open stays where it is.
        /// </summary>
        public void PushOverPanels(IStackedSurface surface) => Push(surface, Panels != null ? _panelDepth : 0);

        private void Push(IStackedSurface surface, int panelsUnder)
        {
            if (_over.Contains(surface)) return;
            _over.Add(surface);
            _panelsUnder.Add(panelsUnder);
            surface.Activate();
            if (_over.Count == 1 && Panels == null) CoverChanged?.Invoke();
        }

        /// <summary>How many panels <paramref name="surface"/> was opened over that are still open (0: none, or not open over panels).</summary>
        public int PanelsUnder(IStackedSurface surface)
        {
            int i = _over.IndexOf(surface);
            return i < 0 ? 0 : _panelsUnder[i];
        }

        /// <summary>
        /// Takes a screen off, wherever it is above the tab. When it was the top screen, the screen now on top gets the
        /// cursor back (under any panel: panels draw their own).
        /// </summary>
        public void Remove(IStackedSurface surface)
        {
            bool top = _over.Count > 0 && ReferenceEquals(_over[^1], surface);
            int i = _over.IndexOf(surface);
            if (i < 0) return;
            _over.RemoveAt(i);
            _panelsUnder.RemoveAt(i);
            surface.Deactivate();
            if (top) TopScreen?.RefreshFocus();
            Uncover(before: true);
        }

        /// <summary>
        /// A panel opened (<paramref name="depth"/>: how many are open now). The first one: the panels go over every screen.
        /// A later one goes over a screen opened over the panels too.
        /// </summary>
        public void OpenPanels(IStackedSurface panels, int depth = 1)
        {
            _panelDepth = depth < 1 ? 1 : depth;
            if (ReferenceEquals(Panels, panels)) return;
            bool covered = Covered;
            Panels = panels;
            panels.Activate();
            Uncover(covered);
        }

        /// <summary>
        /// A panel closed and <paramref name="depth"/> are still open: a screen opened over more panels than that is over
        /// those that are left (it has the presses again once the panel opened over it has closed).
        /// </summary>
        public void PanelClosed(int depth)
        {
            _panelDepth = depth < 0 ? 0 : depth;
            for (int i = 0; i < _panelsUnder.Count; i++)
                if (_panelsUnder[i] > _panelDepth) _panelsUnder[i] = _panelDepth;
        }

        /// <summary>
        /// The last panel closed. The screen under them keeps the cursor and the ring it had (a panel never moves them), so
        /// nothing is redrawn; the shell gives it the keyboard focus back.
        /// </summary>
        public void ClosePanels(IStackedSurface panels)
        {
            if (!ReferenceEquals(Panels, panels)) return;
            Panels = null;
            PanelClosed(0);
            panels.Deactivate();
            Uncover(before: true);
        }

        /// <summary>The guide starts: it has each press first until it ends.</summary>
        public void ShowGuide(IStackedSurface guide)
        {
            if (ReferenceEquals(Guide, guide)) return;
            Guide = guide;
            guide.Activate();
        }

        /// <summary>The guide ended (or went off screen with the launcher).</summary>
        public void HideGuide(IStackedSurface guide)
        {
            if (!ReferenceEquals(Guide, guide)) return;
            Guide = null;
            guide.Deactivate();
        }

        /// <summary>The modal window comes up: it takes every press until it goes.</summary>
        public void ShowModal(IStackedSurface modal)
        {
            if (ReferenceEquals(Modal, modal)) return;
            Modal = modal;
            modal.Activate();
        }

        /// <summary>The modal window went.</summary>
        public void HideModal(IStackedSurface modal)
        {
            if (!ReferenceEquals(Modal, modal)) return;
            Modal = null;
            modal.Deactivate();
        }

        /// <summary>
        /// The press goes to the modal window while one is up (which keeps it, used or not), otherwise to the guide, ahead of
        /// everything else. True when it was kept or held back: nothing else sees it then. False lets it through to the
        /// panels, the screens and the shell as usual.
        /// </summary>
        public bool Intercept(PadButton button)
        {
            if (Modal != null)
            {
                Modal.HandleInput(button);
                return true;
            }
            return Guide?.HandleInput(button) == true;
        }

        /// <summary>
        /// The press goes to the panels first, then to the top screen, then down; a screen opened over the panels open now
        /// (<see cref="PushOverPanels"/>) has it before them. True when one used it.
        /// </summary>
        public bool Route(PadButton button)
        {
            bool panelsAsked = Panels == null;
            for (int i = _over.Count - 1; i >= 0; i--)
            {
                // The panels sit under the screens opened over every panel open now, and over the rest.
                if (!panelsAsked && _panelsUnder[i] < _panelDepth)
                {
                    panelsAsked = true;
                    if (Panels!.HandleInput(button)) return true;
                }
                if (_over[i].HandleInput(button)) return true;
            }
            if (!panelsAsked && Panels!.HandleInput(button)) return true;
            return Base?.HandleInput(button) ?? false;
        }
    }
}
