using Scarlett.Services;
using Scarlett.Surfaces;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class SurfaceStackTests
    {
        /// <summary>A screen that writes down what the stack asks of it, and uses the presses it's told to.</summary>
        private sealed class Screen : IStackedSurface
        {
            private readonly string _name;
            private readonly List<string> _log;
            public bool Uses = true;

            public Screen(string name, List<string> log)
            {
                _name = name;
                _log = log;
            }

            public void Activate() => _log.Add(_name + " up");
            public void Deactivate() => _log.Add(_name + " down");
            public void RefreshFocus() => _log.Add(_name + " focus");

            public bool HandleInput(PadButton button)
            {
                _log.Add($"{_name} {button}");
                return Uses;
            }
        }

        [Fact]
        public void ATabIsTheBaseAndGetsTheInput()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            stack.SetBase(home);

            Assert.Same(home, stack.Base);
            Assert.Same(home, stack.Top);
            Assert.False(stack.Covered);
            Assert.True(stack.Route(PadButton.A));
            Assert.Equal(new[] { "home A" }, log);
        }

        [Fact]
        public void ItSaysOnceWhenTheTabIsCoveredAndWhenItIsBack()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var said = new List<bool>();
            stack.CoverChanged += () => said.Add(stack.Covered);
            stack.SetBase(new Screen("friends", log));
            var page = new Screen("page", log);
            var panels = new Screen("panels", log);
            stack.Push(page);
            stack.OpenPanels(panels);
            stack.OpenPanels(panels, 2);
            stack.Remove(page);
            Assert.Equal(new[] { true }, said);
            stack.ClosePanels(panels);
            Assert.Equal(new[] { true, false }, said);
        }

        [Fact]
        public void AnotherTabDeactivatesTheOldOne()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            stack.SetBase(home);
            stack.SetBase(home);
            stack.SetBase(new Screen("library", log));
            Assert.Equal(new[] { "home down" }, log);
        }

        [Fact]
        public void AnOverlayGetsTheInputFirst()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            stack.SetBase(home);
            stack.Push(page);

            Assert.True(stack.Covered);
            Assert.Same(page, stack.Top);
            Assert.Same(home, stack.Base);
            Assert.True(stack.Route(PadButton.B));
            Assert.Equal(new[] { "page up", "page B" }, log);

            // A press the overlay doesn't use falls through to the tab.
            log.Clear();
            page.Uses = false;
            Assert.True(stack.Route(PadButton.LB));
            Assert.Equal(new[] { "page LB", "home LB" }, log);
        }

        [Fact]
        public void PushingAnOpenOverlayAgainChangesNothing()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            stack.SetBase(new Screen("home", log));
            var page = new Screen("page", log);
            var media = new Screen("media", log);
            stack.Push(page);
            stack.Push(media);
            stack.Push(page);

            Assert.Same(media, stack.Top);
            Assert.Equal(new[] { "page up", "media up" }, log);
        }

        [Fact]
        public void ClosingTheTopOverlayGivesTheCursorBackBelow()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            var media = new Screen("media", log);
            stack.SetBase(home);
            stack.Push(page);
            stack.Push(media);
            log.Clear();

            stack.Remove(media);
            Assert.Equal(new[] { "media down", "page focus" }, log);
            Assert.Same(page, stack.Top);

            log.Clear();
            stack.Remove(page);
            Assert.Equal(new[] { "page down", "home focus" }, log);
            Assert.False(stack.Covered);
            Assert.Same(home, stack.Top);
        }

        [Fact]
        public void ClosingAnOverlayUnderAnotherLeavesTheTopAlone()
        {
            // The game page closes while its media viewer is open: the viewer keeps the cursor and the input.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            var media = new Screen("media", log);
            stack.SetBase(home);
            stack.Push(page);
            stack.Push(media);
            log.Clear();

            stack.Remove(page);
            Assert.Equal(new[] { "page down" }, log);
            Assert.Same(media, stack.Top);
            Assert.True(stack.Covered);

            log.Clear();
            stack.Route(PadButton.B);
            Assert.Equal(new[] { "media B" }, log);
        }

        [Fact]
        public void RemovingWhatIsNotOpenDoesNothing()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            stack.SetBase(home);
            stack.Remove(new Screen("page", log));
            stack.Remove(home);
            Assert.Empty(log);
            Assert.Same(home, stack.Base);
        }

        [Fact]
        public void PanelsGetTheInputBeforeEveryScreen()
        {
            // A panel opened from the game menu (Controller mapping, Settings) over the game page over Home.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            var menu = new Screen("menu", log);
            var panels = new Screen("panels", log);
            stack.SetBase(home);
            stack.Push(page);
            stack.Push(menu);
            stack.OpenPanels(panels);

            Assert.Same(panels, stack.Panels);
            Assert.Same(panels, stack.Top);
            Assert.True(stack.Covered);
            log.Clear();
            Assert.True(stack.Route(PadButton.B));
            Assert.Equal(new[] { "panels B" }, log);
        }

        [Fact]
        public void PanelsAloneCoverTheTab()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var panels = new Screen("panels", log);
            stack.SetBase(home);
            stack.OpenPanels(panels);
            stack.OpenPanels(panels);

            Assert.True(stack.Covered);
            Assert.Same(panels, stack.Top);
            Assert.True(stack.Contains(panels));
            Assert.Equal(new[] { "panels up" }, log);
            log.Clear();
            stack.Route(PadButton.LB);
            Assert.Equal(new[] { "panels LB" }, log);
        }

        [Fact]
        public void AScreenOpenedWhileAPanelIsOpenGoesUnderThePanels()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            var panels = new Screen("panels", log);
            stack.SetBase(home);
            stack.OpenPanels(panels);
            stack.Push(page);

            Assert.Same(panels, stack.Top);
            log.Clear();
            stack.Route(PadButton.A);
            Assert.Equal(new[] { "panels A" }, log);
        }

        [Fact]
        public void ClosingThePanelsGivesTheInputBackWithoutRedrawingBelow()
        {
            // B on the last panel opened from the menu: the menu has the controller again, its cursor where it was.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var menu = new Screen("menu", log);
            var panels = new Screen("panels", log);
            stack.SetBase(home);
            stack.Push(menu);
            stack.OpenPanels(panels);
            log.Clear();

            stack.ClosePanels(panels);
            Assert.Equal(new[] { "panels down" }, log);
            Assert.Null(stack.Panels);
            Assert.Same(menu, stack.Top);
            Assert.False(stack.Contains(panels));

            log.Clear();
            stack.Route(PadButton.B);
            Assert.Equal(new[] { "menu B" }, log);

            // Closing them again (or what isn't the panel layer) does nothing.
            log.Clear();
            stack.ClosePanels(panels);
            stack.ClosePanels(menu);
            Assert.Empty(log);
            Assert.Same(menu, stack.Top);
        }

        [Fact]
        public void AScreenClosingUnderThePanelsRedrawsTheScreenBelowIt()
        {
            // The game page closes behind a panel (an uninstall confirmed from its options): the tab redraws its ring, and
            // the panels keep the input.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            var panels = new Screen("panels", log);
            stack.SetBase(home);
            stack.Push(page);
            stack.OpenPanels(panels);
            log.Clear();

            stack.Remove(page);
            Assert.Equal(new[] { "page down", "home focus" }, log);
            Assert.Same(panels, stack.Top);
            Assert.True(stack.Covered);
        }

        [Fact]
        public void TheStackKnowsWhatIsOnIt()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var menu = new Screen("menu", log);
            stack.SetBase(home);
            Assert.True(stack.Contains(home));
            Assert.False(stack.Contains(menu));
            stack.Push(menu);
            Assert.True(stack.Contains(menu));
            stack.Remove(menu);
            Assert.False(stack.Contains(menu));
        }

        [Fact]
        public void TheGuideSeesEachPressFirstAndHoldsBackWhatItUses()
        {
            // The welcome tour: it runs over the panels and the screens, and a press it holds back reaches none of them.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var panels = new Screen("panels", log);
            var tour = new Screen("tour", log);
            stack.SetBase(home);
            stack.OpenPanels(panels);
            stack.ShowGuide(tour);
            Assert.Same(tour, stack.Guide);
            Assert.True(stack.Contains(tour));
            log.Clear();

            Assert.True(stack.Intercept(PadButton.A));
            Assert.Equal(new[] { "tour A" }, log);
        }

        [Fact]
        public void APressTheGuideLetsThroughGoesOnAsUsual()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var tour = new Screen("tour", log) { Uses = false };
            stack.SetBase(home);
            stack.ShowGuide(tour);
            log.Clear();

            Assert.False(stack.Intercept(PadButton.Right));
            Assert.True(stack.Route(PadButton.Right));
            Assert.Equal(new[] { "tour Right", "home Right" }, log);
        }

        [Fact]
        public void TheGuideCoversNothing()
        {
            // The shell's own buttons (LB / RB, ≡, ⧉) still work under it: only panels and screens over the tab cover it.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            stack.SetBase(home);
            stack.ShowGuide(new Screen("tour", log));
            Assert.False(stack.Covered);
            Assert.Same(home, stack.Top);
        }

        [Fact]
        public void WithNoGuidePressesAreNotIntercepted()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var tour = new Screen("tour", log);
            stack.SetBase(new Screen("home", log));
            Assert.False(stack.Intercept(PadButton.A));

            stack.ShowGuide(tour);
            stack.ShowGuide(tour);
            stack.HideGuide(new Screen("other", log));
            Assert.Same(tour, stack.Guide);
            stack.HideGuide(tour);
            stack.HideGuide(tour);
            Assert.Null(stack.Guide);
            Assert.False(stack.Contains(tour));
            Assert.False(stack.Intercept(PadButton.A));
            Assert.Equal(new[] { "tour up", "tour down" }, log);
        }

        [Fact]
        public void TheModalWindowTakesEveryPressAheadOfTheGuide()
        {
            // The control switch's window: ahead of the welcome tour, the panels and the screens, and it keeps a press even
            // when it does nothing with it (nothing behind it can be driven until it goes).
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var panels = new Screen("panels", log);
            var tour = new Screen("tour", log);
            var window = new Screen("switch", log) { Uses = false };
            stack.SetBase(home);
            stack.OpenPanels(panels);
            stack.ShowGuide(tour);
            stack.ShowModal(window);
            Assert.Same(window, stack.Modal);
            Assert.True(stack.Contains(window));
            log.Clear();

            Assert.True(stack.Intercept(PadButton.A));
            Assert.True(stack.Intercept(PadButton.LB));
            Assert.Equal(new[] { "switch A", "switch LB" }, log);
        }

        [Fact]
        public void OnceTheModalWindowGoesTheGuideHasThePressesAgain()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var tour = new Screen("tour", log) { Uses = false };
            var window = new Screen("switch", log);
            stack.SetBase(new Screen("home", log));
            stack.ShowGuide(tour);
            stack.ShowModal(window);
            stack.HideModal(window);
            log.Clear();

            Assert.Null(stack.Modal);
            Assert.False(stack.Contains(window));
            Assert.False(stack.Intercept(PadButton.Right));
            Assert.Equal(new[] { "tour Right" }, log);
        }

        [Fact]
        public void TheModalWindowCoversNothing()
        {
            // Under it the screens keep their place: only the presses are held back.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var page = new Screen("page", log);
            stack.SetBase(home);
            stack.ShowModal(new Screen("switch", log));
            Assert.False(stack.Covered);
            Assert.Same(home, stack.Top);

            stack.Push(page);
            Assert.Same(page, stack.Top);
        }

        [Fact]
        public void ShowingAndHidingTheModalWindowTwiceChangesNothing()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var window = new Screen("switch", log);
            stack.SetBase(new Screen("home", log));
            stack.ShowModal(window);
            stack.ShowModal(window);
            stack.HideModal(new Screen("other", log));
            Assert.Same(window, stack.Modal);
            stack.HideModal(window);
            stack.HideModal(window);
            Assert.Null(stack.Modal);
            Assert.False(stack.Intercept(PadButton.A));
            Assert.Equal(new[] { "switch up", "switch down" }, log);
        }

        [Fact]
        public void AScreenOpenedOverThePanelsGetsThePressesAheadOfThem()
        {
            // Quick access's card opened while Settings is open: the card has the presses, Settings stays as it is.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var home = new Screen("home", log);
            var settings = new Screen("panels", log);
            var card = new Screen("card", log);
            stack.SetBase(home);
            stack.OpenPanels(settings, 1);
            stack.PushOverPanels(card);

            Assert.Same(card, stack.Top);
            Assert.True(stack.PanelsCovered);
            Assert.Same(settings, stack.Panels);
            Assert.Equal(1, stack.PanelsUnder(card));
            log.Clear();
            Assert.True(stack.Route(PadButton.A));
            Assert.Equal(new[] { "card A" }, log);

            // A press the card doesn't use falls through to the panels under it, then the tab.
            log.Clear();
            card.Uses = false;
            settings.Uses = false;
            stack.Route(PadButton.LB);
            Assert.Equal(new[] { "card LB", "panels LB", "home LB" }, log);
        }

        [Fact]
        public void APanelOpenedFromTheScreenOverThePanelsGoesOverItUntilItCloses()
        {
            // The card over Settings opens a controller map: the map has the presses, then the card again once it closes.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var settings = new Screen("panels", log);
            var card = new Screen("card", log);
            stack.SetBase(new Screen("home", log));
            stack.OpenPanels(settings, 1);
            stack.PushOverPanels(card);
            stack.OpenPanels(settings, 2);

            Assert.False(stack.PanelsCovered);
            Assert.Same(settings, stack.Top);
            log.Clear();
            stack.Route(PadButton.B);
            Assert.Equal(new[] { "panels B" }, log);

            stack.PanelClosed(1);
            Assert.True(stack.PanelsCovered);
            Assert.Same(card, stack.Top);
            log.Clear();
            stack.Route(PadButton.B);
            Assert.Equal(new[] { "card B" }, log);
        }

        [Fact]
        public void ClosingTheScreenOverThePanelsGivesThemThePressesAgain()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var settings = new Screen("panels", log);
            var card = new Screen("card", log);
            stack.SetBase(new Screen("home", log));
            stack.OpenPanels(settings, 1);
            stack.PushOverPanels(card);
            stack.Remove(card);

            Assert.False(stack.PanelsCovered);
            Assert.Same(settings, stack.Top);
            Assert.Equal(0, stack.PanelsUnder(card));
            log.Clear();
            stack.Route(PadButton.A);
            Assert.Equal(new[] { "panels A" }, log);
        }

        [Fact]
        public void PanelsClosedUnderTheScreenAndOpenedAgainGoOverIt()
        {
            // Settings closes under the card (something closed every panel), then the card opens a panel: that one is over it.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var panels = new Screen("panels", log);
            var card = new Screen("card", log);
            stack.SetBase(new Screen("home", log));
            stack.OpenPanels(panels, 1);
            stack.PushOverPanels(card);
            stack.ClosePanels(panels);

            Assert.Equal(0, stack.PanelsUnder(card));
            Assert.Same(card, stack.Top);
            Assert.False(stack.PanelsCovered);

            stack.OpenPanels(panels, 1);
            Assert.Same(panels, stack.Top);
            log.Clear();
            stack.Route(PadButton.A);
            Assert.Equal(new[] { "panels A" }, log);
        }

        [Fact]
        public void WithNoPanelOpenAScreenOverThePanelsIsAnyScreen()
        {
            var log = new List<string>();
            var stack = new SurfaceStack();
            var card = new Screen("card", log);
            var panels = new Screen("panels", log);
            stack.SetBase(new Screen("home", log));
            stack.PushOverPanels(card);

            Assert.Equal(0, stack.PanelsUnder(card));
            Assert.Same(card, stack.Top);
            // A panel opened from it goes over it, as over any screen.
            stack.OpenPanels(panels, 1);
            Assert.Same(panels, stack.Top);
            log.Clear();
            stack.Route(PadButton.B);
            Assert.Equal(new[] { "panels B" }, log);
        }

        [Fact]
        public void AScreenOpenedTheUsualWayStillGoesUnderThePanels()
        {
            // The full in-game menu's rule is unchanged: the panels open when it opened keep the presses.
            var log = new List<string>();
            var stack = new SurfaceStack();
            var panels = new Screen("panels", log);
            var menu = new Screen("menu", log);
            stack.SetBase(new Screen("home", log));
            stack.OpenPanels(panels, 2);
            stack.Push(menu);

            Assert.Equal(0, stack.PanelsUnder(menu));
            Assert.False(stack.PanelsCovered);
            Assert.Same(panels, stack.Top);
            log.Clear();
            stack.Route(PadButton.A);
            Assert.Equal(new[] { "panels A" }, log);
        }
    }
}
