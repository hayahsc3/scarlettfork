using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class EdgeSwipeTests
    {
        private static bool Run(EdgeSwipe swipe, params (int Down, double X, double Y, long Ms)[] reports)
        {
            bool fired = false;
            foreach (var (down, x, y, ms) in reports) fired |= swipe.Feed(down, x, y, ms) == SwipeKind.InFromLeft;
            return fired;
        }

        [Fact]
        public void AFingerInFromTheLeftEdgeIsASwipeOnce()
        {
            var swipe = new EdgeSwipe();
            Assert.Equal(SwipeKind.None, swipe.Feed(1, 0.0, 0.5, 0));
            Assert.True(swipe.AtEdge);
            Assert.Equal(SwipeKind.None, swipe.Feed(1, 0.03, 0.5, 20));
            Assert.Equal(SwipeKind.InFromLeft, swipe.Feed(1, 0.07, 0.51, 40));
            Assert.Equal(SwipeKind.None, swipe.Feed(1, 0.2, 0.51, 60)); // the same touch says it once
            Assert.Equal(SwipeKind.None, swipe.Feed(0, 0, 0, 80));
        }

        [Fact]
        public void ATouchAwayFromTheEdgeIsNot() =>
            Assert.False(Run(new EdgeSwipe(), (1, 0.05, 0.5, 0), (1, 0.2, 0.5, 30), (1, 0.4, 0.5, 60)));

        [Fact]
        public void ASlowDragFromTheEdgeIsNot() =>
            Assert.False(Run(new EdgeSwipe(), (1, 0.0, 0.5, 0), (1, 0.02, 0.5, 400), (1, 0.1, 0.5, EdgeSwipe.WithinMs + 1), (1, 0.3, 0.5, EdgeSwipe.WithinMs + 50)));

        [Fact]
        public void AStrokeAlongTheEdgeIsNot()
        {
            // Mostly down the screen: scrolling at the edge, not a swipe in. 16:9, so 0.07 across is 0.124 down.
            Assert.False(Run(new EdgeSwipe(), (1, 0.0, 0.2, 0), (1, 0.03, 0.4, 30), (1, 0.07, 0.6, 60)));
            Assert.True(Run(new EdgeSwipe(), (1, 0.0, 0.2, 0), (1, 0.03, 0.25, 30), (1, 0.07, 0.3, 60)));
        }

        [Fact]
        public void TwoFingersAreNot()
        {
            Assert.False(Run(new EdgeSwipe(), (2, 0.0, 0.5, 0), (2, 0.1, 0.5, 30)));
            Assert.False(Run(new EdgeSwipe(), (1, 0.0, 0.5, 0), (2, 0.03, 0.5, 20), (1, 0.1, 0.5, 40)));
        }

        [Fact]
        public void AFingerAlreadyDownElsewhereKeepsAnEdgeTouchFromCounting() =>
            Assert.False(Run(new EdgeSwipe(), (1, 0.5, 0.5, 0), (1, 0.0, 0.5, 20), (1, 0.1, 0.5, 40)));

        [Fact]
        public void AfterALiftTheNextTouchCountsAgain()
        {
            var swipe = new EdgeSwipe();
            Assert.True(Run(swipe, (1, 0.01, 0.5, 0), (1, 0.1, 0.5, 30), (0, 0, 0, 60)));
            Assert.True(Run(swipe, (1, 0.01, 0.5, 100), (1, 0.1, 0.5, 130)));
        }

        [Fact]
        public void ReportsThatStopCountAsALift()
        {
            var swipe = new EdgeSwipe();
            Assert.False(Run(swipe, (1, 0.5, 0.5, 0), (1, 0.5, 0.5, 20)));
            // No lift was reported; much later a finger lands at the edge.
            long later = 20 + EdgeSwipe.GapMs + 1;
            Assert.True(Run(swipe, (1, 0.0, 0.5, later), (1, 0.08, 0.5, later + 30)));
        }

        private static bool Back(params (int Down, double X, double Y, long Ms)[] reports)
        {
            var swipe = new EdgeSwipe();
            bool back = false;
            foreach (var (down, x, y, ms) in reports) back |= swipe.Feed(down, x, y, ms) == SwipeKind.BackLeft;
            return back;
        }

        [Fact]
        public void ASwipeLeftFromOffTheCardIsASwipeBack()
        {
            Assert.True(Back((1, 0.7, 0.5, 0), (1, 0.65, 0.5, 20), (1, 0.6, 0.51, 40)));
            Assert.True(Back((1, 0.999, 0.5, 0), (1, 0.9, 0.5, 40))); // in from the right edge
        }

        [Fact]
        public void OnTheCardItMustRunOutAtTheLeftEdge()
        {
            // A slider dragged down on the card: left, but it stops well inside.
            Assert.False(Back((1, 0.3, 0.5, 0), (1, 0.25, 0.5, 30), (1, 0.18, 0.5, 60)));
            // The card pushed back: the thumb runs out at the edge.
            Assert.True(Back((1, 0.2, 0.5, 0), (1, 0.1, 0.5, 30), (1, 0.02, 0.5, 60)));
        }

        [Fact]
        public void ASwipeBackIsQuickLevelAndOneFinger()
        {
            Assert.False(Back((1, 0.7, 0.5, 0), (1, 0.69, 0.5, 400), (1, 0.5, 0.5, EdgeSwipe.WithinMs + 1)));
            Assert.False(Back((1, 0.7, 0.2, 0), (1, 0.6, 0.6, 40)));
            Assert.False(Back((2, 0.7, 0.5, 0), (2, 0.5, 0.5, 40)));
            Assert.False(Back((1, 0.5, 0.5, 0), (1, 0.6, 0.5, 20), (1, 0.7, 0.5, 40))); // to the right
        }

        [Fact]
        public void HowFarItMovedCanBeRead()
        {
            var swipe = new EdgeSwipe();
            Run(swipe, (1, 0.01, 0.5, 0), (1, 0.04, 0.52, 25));
            var (across, down, ms) = swipe.Moved;
            Assert.Equal(0.03, across, 3);
            Assert.Equal(0.02, down, 3);
            Assert.Equal(25, ms);
        }
    }
}
