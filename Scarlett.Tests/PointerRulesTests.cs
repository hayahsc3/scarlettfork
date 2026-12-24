using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>When the mouse pointer is hidden over Scarlett's windows (PointerRules).</summary>
    public sealed class PointerRulesTests
    {
        private const long T = 1_000_000; // a TickCount64-like time well after boot

        [Fact]
        public void ShownAtStart()
        {
            Assert.False(new PointerRules().Hidden);
        }

        [Fact]
        public void ControllerHidesOnceAndMouseDoesNothingWhileShown()
        {
            var rules = new PointerRules();
            Assert.False(rules.MouseMoved(0, 0, T));
            Assert.False(rules.MouseButton(T));
            Assert.True(rules.Controller(T));
            Assert.True(rules.Hidden);
            Assert.False(rules.Controller(T)); // already hidden: nothing changes
        }

        [Fact]
        public void RealMouseMovementShowsOnlyAfterTravellingFromWhereItWasFirstSeen()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            Assert.False(rules.MouseMoved(500, 300, T));       // a window appearing under the pointer: no movement yet
            Assert.False(rules.MouseMoved(500, 300, T + 10));  // the same place again
            Assert.False(rules.MouseMoved(502, 301, T + 20));  // jitter
            Assert.True(rules.MouseMoved(510, 300, T + 30));   // really moved
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void ControllerAfterMouseHidesAgainAndStartsOver()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.MouseMoved(0, 0, T);
            Assert.True(rules.MouseMoved(50, 0, T + 10));
            Assert.True(rules.Controller(T + 10 + PointerRules.StrokeMs));
            // The old starting point is forgotten: the first move after hiding only sets a new one.
            Assert.False(rules.MouseMoved(50, 0, T + 20));
            Assert.True(rules.Hidden);
            Assert.True(rules.MouseMoved(200, 0, T + 30));
        }

        [Fact]
        public void MouseButtonShowsAtOnce()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            Assert.True(rules.MouseButton(T));
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void GyroHidesAndItsOwnMovementNeverShows()
        {
            var rules = new PointerRules();
            Assert.True(rules.Gyro(T));
            // The last gyro movements landing over Scarlett's menu as it opens.
            Assert.False(rules.MouseMoved(900, 500, T + 5));
            Assert.False(rules.MouseMoved(960, 540, T + 50));
            Assert.False(rules.MouseButton(T + 100));
            Assert.False(rules.MouseMoved(1000, 560, T + PointerRules.GyroQuietMs - 1));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void MouseCountsAgainOnceGyroIsQuiet()
        {
            var rules = new PointerRules();
            rules.Gyro(T);
            long after = T + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(1000, 560, after));    // where gyro left it: the starting point
            Assert.True(rules.MouseMoved(1020, 560, after + 16));
        }

        [Fact]
        public void MovementDuringGyroDoesNotCountTowardsShowing()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            Assert.False(rules.MouseMoved(0, 0, T));            // starting point
            rules.GyroSeen(T + 10);                             // gyro moves the pointer far away
            Assert.False(rules.MouseMoved(400, 0, T + 20));
            long quiet = T + 10 + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(400, 0, quiet));      // a new starting point where gyro left it
            Assert.False(rules.MouseMoved(403, 0, quiet + 10));
            Assert.True(rules.MouseMoved(400, 9, quiet + 20));
        }

        [Fact]
        public void GyroSeenAloneDoesNotHide()
        {
            var rules = new PointerRules();
            rules.GyroSeen(T);
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void ScarlettsOwnParkingMoveIsIgnored()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.Parked(1919, 1079);
            Assert.True(rules.IsParkedAt(1919, 1079));
            Assert.False(rules.MouseMoved(1919, 1079, T));       // the move Scarlett's parking produced
            Assert.False(rules.MouseMoved(1919, 1079, T + 500)); // a window appearing over the parked pointer
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void RealMouseLeavingTheParkedCornerShowsAtOnce()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.Parked(1919, 1079);
            Assert.False(rules.MouseMoved(1915, 1077, T));      // less than the threshold from the corner
            Assert.True(rules.MouseMoved(1910, 1075, T + 10));  // the parked corner is the starting point: no extra move needed
            Assert.False(rules.Hidden);
            Assert.False(rules.IsParkedAt(1919, 1079));         // showing forgets the parked place
        }

        [Fact]
        public void ControllerPressAfterParkingKeepsTheCornerAsStartingPoint()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.Parked(0, 1079);
            Assert.False(rules.Controller(T));
            Assert.True(rules.MouseMoved(20, 1079, T));
        }

        [Fact]
        public void GyroMovingAParkedPointerForgetsTheCorner()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.Parked(1919, 1079);
            rules.GyroSeen(T);
            Assert.False(rules.MouseMoved(900, 500, T + 5));    // gyro's movement
            Assert.False(rules.IsParkedAt(1919, 1079));
            long quiet = T + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(900, 500, quiet));    // where gyro left it: the starting point
            Assert.True(rules.MouseMoved(920, 500, quiet + 10));
        }

        [Fact]
        public void ComingToTheFrontAfterGyroHidesEvenWhenAMouseHadShownIt()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            Assert.True(rules.MouseButton(T));                   // a mouse before the game
            Assert.False(rules.Hidden);
            rules.GyroSeen(T + 10_000);                          // gyro aiming in the game (gyro thread: only a time)
            Assert.True(rules.CameToFront(T + 10_000));
            Assert.True(rules.Hidden);
            Assert.False(rules.CameToFront(T + 10_000));         // already hidden: nothing changes
        }

        [Fact]
        public void ComingToTheFrontWithoutGyroLeavesAMouseUsersPointer()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            Assert.True(rules.MouseButton(T + 1000));
            Assert.False(rules.CameToFront(long.MinValue));      // no gyro at all
            Assert.False(rules.Hidden);

            var gyroFirst = new PointerRules();
            gyroFirst.Gyro(T);
            long quiet = T + PointerRules.GyroQuietMs;
            Assert.True(gyroFirst.MouseButton(quiet));           // the mouse came after the gyro movement
            Assert.False(gyroFirst.CameToFront(T));
            Assert.False(gyroFirst.Hidden);
        }

        [Fact]
        public void ComingToTheFrontAfterGyroFromTheStartHides()
        {
            var rules = new PointerRules();
            Assert.True(rules.CameToFront(T));
            Assert.True(rules.Hidden);
        }

        // The trackpad's own movement (MovedBy), with the pointer parked in the bottom-right corner: Go 2, 2026-12-23.

        [Theory]
        [InlineData(1, 0)]
        [InlineData(-1, 0)]
        [InlineData(0, 1)]
        [InlineData(0, -1)]
        [InlineData(1, 1)]
        [InlineData(-1, -1)]
        [InlineData(1, -1)]
        [InlineData(-1, 1)]
        public void AFlickOnTheTrackpadShowsTheParkedPointerInEveryDirection(int x, int y)
        {
            var rules = ParkedInTheCorner();
            Assert.True(rules.MovedBy(6 * x, 6 * y, T, out var moved)); // the first report of a flick
            Assert.Equal((6 * x, 6 * y), moved);
            Assert.False(rules.Hidden);
        }

        [Theory]
        [InlineData(1, 0)]
        [InlineData(-1, 0)]
        [InlineData(0, 1)]
        [InlineData(0, -1)]
        public void ASlowDragAddsUpAndNoneOfItIsLost(int x, int y)
        {
            var rules = ParkedInTheCorner();
            Assert.False(rules.MovedBy(x, y, T, out _));
            Assert.False(rules.MovedBy(x, y, T + 200, out _));
            Assert.False(rules.MovedBy(x, y, T + 400, out _));
            Assert.True(rules.MovedBy(x, y, T + 600, out var moved));
            Assert.Equal((4 * x, 4 * y), moved);
        }

        [Fact]
        public void AFlickOfThreeSmallReportsIsEnough()
        {
            // What the Go 2's log showed: a flick arriving in pieces of a few pixels within 50 ms.
            var rules = ParkedInTheCorner();
            Assert.False(rules.MovedBy(-1, -2, T, out _));
            Assert.True(rules.MovedBy(-1, -2, T + 10, out var moved));
            Assert.Equal((-2, -4), moved);
        }

        [Fact]
        public void BeingParkedAgainMeanwhileDoesNotLoseTheMovementSoFar()
        {
            var rules = ParkedInTheCorner();
            Assert.False(rules.MovedBy(2, 1, T, out _));
            rules.Parked(1919, 1199);
            Assert.True(rules.MovedBy(2, 1, T + 10, out var moved));
            Assert.Equal((4, 2), moved);
        }

        [Fact]
        public void AControllerPressStartsTheDragOver()
        {
            var rules = ParkedInTheCorner();
            Assert.False(rules.MovedBy(3, 0, T, out _));
            rules.Controller(T);
            Assert.False(rules.MovedBy(3, 0, T + 10, out _));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void JitterThereAndBackNeverShows()
        {
            var rules = ParkedInTheCorner();
            for (int i = 0; i < 200; i++)
                Assert.False(rules.MovedBy(i % 2 == 0 ? 2 : -2, i % 2 == 0 ? -1 : 1, T + i * 8, out _));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void SingleStepsFarApartNeverShow()
        {
            var rules = ParkedInTheCorner();
            for (int i = 0; i < 50; i++) Assert.False(rules.MovedBy(1, 0, T + i * 500, out _));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void GyroMovementNeverShowsAndDoesNotCountTowardsADrag()
        {
            var rules = ParkedInTheCorner();
            Assert.False(rules.MovedBy(3, 0, T, out _));
            rules.GyroSeen(T + 10);
            Assert.False(rules.MovedBy(40, 25, T + 12, out _));
            Assert.False(rules.MovedBy(40, 25, T + 409, out _)); // 399 ms after gyro
            Assert.False(rules.MovedBy(3, 0, T + 410, out _));   // the trackpad counts again, from nothing
            Assert.True(rules.Hidden);
            Assert.True(rules.MovedBy(1, 0, T + 420, out var moved));
            Assert.Equal((4, 0), moved);
        }

        [Fact]
        public void AWindowOpeningUnderTheParkedPointerStillDoesNotShowIt()
        {
            var rules = ParkedInTheCorner();
            for (int i = 0; i < 20; i++) Assert.False(rules.MouseMoved(1919, 1199, T + i * 100));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void TrackpadMovementWhileThePointerShowsChangesNothing()
        {
            var rules = new PointerRules();
            Assert.False(rules.MovedBy(50, 50, T, out _));
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void TheParkedPointerComesBackWhereItWasMovedOnByTheFinger()
        {
            Assert.Equal((610, 395), PointerRules.ReturnSpot((600, 400), (10, -5), 0, 0, 1920, 1200));
        }

        [Fact]
        public void ItComesBackInTheMiddleWhenItWasNowhereOrOnAnotherScreen()
        {
            Assert.Equal((964, 600), PointerRules.ReturnSpot(null, (4, 0), 0, 0, 1920, 1200));
            Assert.Equal((960, 600), PointerRules.ReturnSpot((2500, 400), (0, 0), 0, 0, 1920, 1200));
            Assert.Equal((2880, 540), PointerRules.ReturnSpot((600, 400), (0, 0), 1920, 0, 3840, 1080));
        }

        [Fact]
        public void ItComesBackOnTheScreenHoweverFarTheFingerWent()
        {
            Assert.Equal((1919, 0), PointerRules.ReturnSpot((1910, 5), (300, -300), 0, 0, 1920, 1200));
        }

        [Theory]
        [InlineData(1919, 1199, true)]
        [InlineData(1855, 1135, true)]
        [InlineData(1854, 1199, false)]
        [InlineData(1919, 1134, false)]
        [InlineData(600, 400, false)]
        public void APointerLeftByTheParkingIsNotWhereThePlayerHadIt(int x, int y, bool near)
        {
            Assert.Equal(near, PointerRules.NearCorner(x, y, (1919, 1199)));
        }

        [Fact]
        public void APointerWindowsPulledIntoTheCornerAgainIsTakenBackWithWhatItMovedSince()
        {
            // It was at 700,500 before. Put back there with 4 steps left, then Windows applied the last one from the corner.
            Assert.True(PointerRules.PulledBack((1914, 1199), (1919, 1199), (700, 500), out var again));
            Assert.Equal((695, 500), again);
        }

        [Fact]
        public void APointerThatStayedWhereItWasPutIsLeftAlone()
        {
            Assert.False(PointerRules.PulledBack((696, 500), (1919, 1199), (700, 500), out _));
            Assert.False(PointerRules.PulledBack((640, 470), (1919, 1199), (700, 500), out _)); // the finger went on
            Assert.False(PointerRules.PulledBack((1800, 1199), (1919, 1199), (1800, 1199), out _));
        }

        // A press while the thumb strokes the trackpad (LB or RB with the index finger): Go 2, 2026-12-23.

        [Fact]
        public void APressInTheMiddleOfAStrokeLeavesThePointer()
        {
            // As the Go 2's log had it: shown by a flick, a press 73 ms later while the finger went on.
            var rules = ParkedInTheCorner();
            Assert.True(rules.MovedBy(3, -18, T, out _));
            rules.MovedBy(5, -20, T + 60, out _);
            Assert.True(rules.InStroke(T + 73));
            Assert.False(rules.Controller(T + 73));
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void TheFirstPressAfterTheStrokeHidesIt()
        {
            var rules = ParkedInTheCorner();
            rules.MovedBy(8, 0, T, out _);
            rules.MovedBy(8, 0, T + 500, out _);
            Assert.False(rules.Controller(T + 500 + PointerRules.StrokeMs - 1));
            Assert.True(rules.Controller(T + 500 + PointerRules.StrokeMs));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void AHeldStickHidesItOnceTheFingerIsStill()
        {
            var rules = ParkedInTheCorner();
            rules.MovedBy(8, 0, T, out _);
            int hidden = 0;
            for (int ms = 0; ms <= 1000; ms += 10)
            {
                if (ms <= 400) rules.MovedBy(6, 0, T + ms, out _);
                if (ms % 100 == 50 && rules.Controller(T + ms)) { hidden++; Assert.Equal(750, ms); }
            }
            Assert.Equal(1, hidden);
        }

        [Fact]
        public void ARestingThumbsJitterDoesNotKeepIt()
        {
            var rules = ParkedInTheCorner();
            rules.MovedBy(8, 0, T, out _);
            for (int i = 0; i < 100; i++) rules.MovedBy(i % 2 == 0 ? 2 : -2, i % 2 == 0 ? -1 : 1, T + i * 8, out _);
            Assert.True(rules.Controller(T + 800));
        }

        [Fact]
        public void ASlowStrokeKeepsIt()
        {
            var rules = ParkedInTheCorner();
            for (int i = 0; i < 40; i++) rules.MovedBy(1, 0, T + i * 50, out _); // four steps in 200 ms
            Assert.False(rules.Controller(T + 40 * 50));
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void GyroHidesItEvenInAStrokeAndItsMovementIsNoStroke()
        {
            var rules = ParkedInTheCorner();
            rules.MovedBy(8, 0, T, out _);
            Assert.True(rules.Gyro(T + 10));

            rules = new PointerRules();
            rules.GyroSeen(T);
            rules.MovedBy(40, 25, T + 5, out _);
            Assert.False(rules.InStroke(T + 6));
            Assert.True(rules.Controller(T + 6));
        }

        [Fact]
        public void AMouseThatNeverMovedDoesNotKeepIt()
        {
            var rules = new PointerRules();
            Assert.False(rules.InStroke(T));
            Assert.True(rules.Controller(T));
        }

        [Theory]
        [InlineData(1919, 592, 1819, 592)] // where the Go 2 had it: only the tip showed, and a flick to the right did nothing
        [InlineData(0, 0, 100, 100)]
        [InlineData(1919, 1199, 1819, 1099)]
        [InlineData(1819, 1099, 1819, 1099)]
        [InlineData(100, 100, 100, 100)]
        public void ItComesBackAwayFromTheEdges(int x, int y, int backX, int backY)
        {
            Assert.Equal((backX, backY), PointerRules.ReturnSpot((x, y), (0, 0), 0, 0, 1920, 1200));
            Assert.Equal((backX - 1920, backY), PointerRules.ReturnSpot((x - 1920, y), (0, 0), -1920, 0, 0, 1200));
        }

        [Fact]
        public void OnATinyScreenItComesBackInTheMiddle()
        {
            Assert.Equal((90, 100), PointerRules.ReturnSpot((5, 5), (0, 0), 0, 0, 180, 200));
        }

        private static PointerRules ParkedInTheCorner()
        {
            var rules = new PointerRules();
            rules.Controller(T);
            rules.Parked(1919, 1199);
            return rules;
        }

        [Fact]
        public void ParksBottomRightOnASingleMonitor()
        {
            Assert.Equal((1919, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, OnMonitors((0, 0, 1920, 1080))));
        }

        [Fact]
        public void ParksBottomLeftWhenATvIsToTheRight()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 0, 5760, 2160));
            Assert.Equal((0, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksBottomLeftBesideAMonitorOfTheSameHeight()
        {
            // Nothing below or diagonally below the corner, but the arrow would show on the other monitor's edge.
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 0, 3840, 1080));
            Assert.Equal((0, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksBottomLeftWhenAMonitorTouchesOnlyTheCorner()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 1080, 3840, 2160));
            Assert.Equal((0, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksTopRightWhenBothBottomCornersBorderAnotherMonitor()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (-500, 1080, 2500, 2160));
            Assert.Equal((1919, 0), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksBottomRightAnywayWhenEveryCornerBordersAnotherMonitor()
        {
            var monitors = OnMonitors((-3000, -3000, 6000, 6000));
            Assert.Equal((1919, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksOnASecondMonitorsOwnCorner()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 0, 4480, 1440));
            Assert.Equal((4479, 1439), PointerRules.ParkingSpot(1920, 0, 4480, 1440, monitors));
        }

        private static System.Func<int, int, bool> OnMonitors(params (int Left, int Top, int Right, int Bottom)[] monitors) =>
            (x, y) =>
            {
                foreach (var m in monitors)
                    if (x >= m.Left && x < m.Right && y >= m.Top && y < m.Bottom) return true;
                return false;
            };

        [Fact]
        public void AnOlderGyroTimeDoesNotShortenTheQuietTime()
        {
            var rules = new PointerRules();
            rules.Gyro(T + 100);
            rules.GyroSeen(T);
            Assert.False(rules.MouseButton(T + 100 + PointerRules.GyroQuietMs - 1));
            Assert.True(rules.MouseButton(T + 100 + PointerRules.GyroQuietMs));
        }
    }
}
