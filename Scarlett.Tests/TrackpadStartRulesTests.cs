using System;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>The start of a trackpad stroke that Windows leaves out (TrackpadStartRules), with made-up fingers.</summary>
    public sealed class TrackpadStartRulesTests
    {
        /// <summary>A made-up pad with a report every 4 ms, and Windows moving the pointer from <see cref="_wait"/> ms into each touch.</summary>
        private sealed class Pad(double wait)
        {
            internal readonly TrackpadStartRules Rules = new();
            internal double Now = 1000;
            internal int SentX, SentY, Id = 1;
            /// <summary>Steps Windows made itself.</summary>
            internal double WindowsX;
            internal bool Held;
            private readonly double _wait = wait;

            internal void Send(params PadFinger[] fingers)
            {
                var (x, y) = Rules.Report(fingers, Now, Held && Rules.AsksForButtons);
                SentX += x;
                SentY += y;
            }

            /// <summary>One finger from (x, y), going (dx, dy) in ms; its lift too unless told otherwise.</summary>
            internal void Stroke(double x, double y, double dx, double dy, double ms, bool lift = true)
            {
                int n = (int)(ms / 4);
                double landed = Now, windowsAt = x;
                Send(new PadFinger(Id, true, true, x, y));
                for (int i = 1; i <= n; i++)
                {
                    Now += 4;
                    double at = x + dx * i / n;
                    Send(new PadFinger(Id, true, true, at, y + dy * i / n));
                    if (Now - landed >= _wait)
                    {
                        // Windows moves with this report, a moment after it.
                        WindowsX += (at - windowsAt) * 13.33;
                        Rules.WindowsMoved(Now + 1);
                    }
                    windowsAt = at;
                }
                Now += 4;
                if (lift) Send();
            }
        }

        private const double Go2 = 105, Never = 1e9;

        [Theory]
        [InlineData(48)]
        [InlineData(72)]
        [InlineData(100)]
        public void AFlickWindowsMakesNothingOfMovesThePointerAllTheWay(double ms)
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 24, 0, ms);
            Assert.Equal(0, pad.WindowsX);
            Assert.InRange(pad.SentX, 318, 320); // 24 mm
            Assert.Equal(0, pad.SentY);
        }

        [Theory]
        [InlineData(120)]
        [InlineData(132)]
        [InlineData(400)]
        public void WhereWindowsTakesOverTheTwoMakeUpTheWholeStrokeOnce(double ms)
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 24, 0, ms);
            Assert.True(pad.WindowsX > 0);
            Assert.InRange(pad.SentX + pad.WindowsX, 316, 321);
        }

        /// <summary>Not 3 mm yet when Windows starts: the start stays lost, as without this, rather than a tap moving the pointer.</summary>
        [Fact]
        public void ASlowStrokeIsWindowsAlone()
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 24, 0, 1000);
            Assert.Equal(0, pad.SentX);
            Assert.InRange(pad.WindowsX, 280, 292);
        }

        [Fact]
        public void NothingMoreIsSentOnceWindowsMoves()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 12, 0, 60, lift: false);
            pad.Rules.WindowsMoved(pad.Now);
            int before = pad.SentX;
            pad.Send(new PadFinger(1, true, true, 16, 14));
            pad.Now += 4;
            pad.Send(new PadFinger(1, true, true, 18, 14));
            pad.Now += 4;
            pad.Send();
            Assert.Equal(before, pad.SentX);
        }

        [Fact]
        public void TheNewestReportIsHeldBackUntilTheNextOne()
        {
            var pad = new Pad(Never);
            pad.Send(new PadFinger(1, true, true, 5, 14));
            pad.Now += 4;
            pad.Send(new PadFinger(1, true, true, 9, 14)); // 4 mm: enough, but Windows may be about to move with it
            Assert.Equal(0, pad.SentX);
            pad.Now += 4;
            pad.Send(new PadFinger(1, true, true, 10, 14));
            Assert.Equal(53, pad.SentX);
        }

        [Fact]
        public void EveryDirectionCounts()
        {
            var pad = new Pad(Never);
            pad.Stroke(24, 4, -18, 18, 80);
            Assert.InRange(pad.SentX, -240, -238);
            Assert.InRange(pad.SentY, 238, 240);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(2.5)]
        [InlineData(2.9)]
        public void ATapMovesNothing(double mm)
        {
            var pad = new Pad(Never);
            pad.Stroke(10, 14, mm, 0, 48);
            Assert.Equal((0, 0), (pad.SentX, pad.SentY));
        }

        [Fact]
        public void ThreeMillimetresIsAStroke()
        {
            var pad = new Pad(Never);
            pad.Stroke(10, 14, 3, 0, 48);
            Assert.InRange(pad.SentX, 38, 40);
        }

        [Fact]
        public void AFingerTremblingInPlaceForLongMovesNothing()
        {
            var pad = new Pad(Never);
            pad.Send(new PadFinger(1, true, true, 10, 14));
            for (int i = 0; i < 2000; i++)
            {
                pad.Now += 4;
                pad.Send(new PadFinger(1, true, true, 10 + (i % 2 == 0 ? 1 : -1), 14));
            }
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void TwoFingersMoveNothing()
        {
            var pad = new Pad(Never);
            for (int i = 0; i <= 20; i++, pad.Now += 4)
                pad.Send(new PadFinger(1, true, true, 6, 4 + i), new PadFinger(2, true, true, 18, 4 + i));
            pad.Send();
            Assert.Equal((0, 0), (pad.SentX, pad.SentY));
        }

        [Fact]
        public void ASecondFingerLandingLateStopsIt()
        {
            var pad = new Pad(Never);
            pad.Stroke(6, 4, 0, 8, 32, lift: false);
            int before = pad.SentY;
            Assert.True(before > 0);
            for (int i = 0; i <= 10; i++, pad.Now += 4)
                pad.Send(new PadFinger(1, true, true, 6, 12 + i), new PadFinger(2, true, true, 18, 12 + i));
            Assert.Equal(before, pad.SentY);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void WhatIsLeftOfTwoFingersMovesNothing(int staying)
        {
            var pad = new Pad(Never);
            pad.Send(new PadFinger(1, true, true, 6, 4), new PadFinger(2, true, true, 18, 4));
            for (int i = 1; i <= 15; i++)
            {
                pad.Now += 4;
                pad.Send(new PadFinger(staying, true, true, 6, 4 + i));
            }
            pad.Now += 4;
            pad.Send();
            Assert.Equal((0, 0), (pad.SentX, pad.SentY));
            // The next touch, a moment later, is an ordinary one again.
            pad.Now += 300;
            pad.Stroke(2, 14, 24, 0, 72);
            Assert.InRange(pad.SentX, 318, 320);
        }

        [Theory]
        [InlineData(0, false)]  // another finger number at once, no empty report
        [InlineData(4, true)]
        [InlineData(20, true)]
        public void AFlickBrokenIntoPiecesIsFilledInAllTheWay(double gap, bool empty)
        {
            var pad = new Pad(Never);
            // 2, 11 and 11 mm: the first piece alone is still short enough for a tap.
            pad.Stroke(2, 14, 2, 0, 8, lift: empty);
            pad.Now += empty ? gap : 0;
            pad.Id = 2;
            pad.Stroke(4, 14, 11, 0, 36, lift: empty);
            pad.Now += empty ? gap : 0;
            pad.Id = 3;
            pad.Stroke(15, 14, 11, 0, 36);
            Assert.InRange(pad.SentX, 317, 320); // 24 mm
        }

        [Fact]
        public void APieceAfterWindowsHadStartedIsFilledInFromItsFirstReport()
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 20, 0, 160);
            int before = pad.SentX;
            Assert.True(pad.WindowsX > 0);
            pad.Id = 2;
            pad.Stroke(22, 14, 2, 0, 20);
            Assert.InRange(pad.SentX - before, 25, 27); // 2 mm, under the 3 a new touch needs
        }

        [Fact]
        public void APieceAfterASlowStartThatWindowsMovedNeedsNoThreeMillimetresEither()
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 2, 0, 400); // Windows took over half a millimetre in
            Assert.Equal(0, pad.SentX);
            pad.Id = 2;
            pad.Stroke(4, 14, 2, 0, 20);
            Assert.InRange(pad.SentX, 25, 27); // 2 mm; 2.5 with the start of the first piece
        }

        [Fact]
        public void WindowsLastMovementForOnePieceDoesNotStopTheNext()
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 12, 0, 120, lift: false);
            int before = pad.SentX;
            pad.Id = 2;
            pad.Send(new PadFinger(2, true, true, 14, 14));
            pad.Rules.WindowsMoved(pad.Now + 1);
            for (int i = 1; i <= 8; i++)
            {
                pad.Now += 4;
                pad.Send(new PadFinger(2, true, true, 14 + i, 14));
            }
            pad.Now += 4;
            pad.Send();
            Assert.InRange(pad.SentX - before, 105, 107); // 8 mm
        }

        [Fact]
        public void AStrokeAfterAPauseStartsFromNothing()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 2, 0, 400);
            pad.Now += 21;
            pad.Stroke(4, 14, 2, 0, 400);
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void AnImpossiblePlaceAtTheLiftIsPassedOver()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 24, 0, 72, lift: false);
            pad.Send(new PadFinger(1, true, false, 1792, 1792));
            pad.Now += 4;
            pad.Send();
            Assert.InRange(pad.SentX, 318, 320);
            Assert.Equal(0, pad.SentY);
        }

        [Fact]
        public void AnImpossiblePlaceInTheMiddleOfAStrokeLosesNoneOfIt()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 12, 0, 36, lift: false);
            pad.Send(new PadFinger(1, true, false, 1792, 1792));
            pad.Now += 4;
            pad.Stroke(16, 14, 10, 0, 32); // the finger went on meanwhile
            Assert.InRange(pad.SentX, 318, 320); // 24 mm
            Assert.Equal(0, pad.SentY);
        }

        [Fact]
        public void AJumpOnThePadIsNoMovement()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 8, 0, 40, lift: false);
            pad.Send(new PadFinger(1, true, true, 27, 1));
            pad.Now += 4;
            pad.Send(new PadFinger(1, true, true, 27, 1));
            pad.Now += 4;
            pad.Send();
            Assert.InRange(pad.SentX, 105, 107); // the 8 mm before it
            Assert.Equal(0, pad.SentY);
        }

        [Fact]
        public void AFastFingerWithALateReportIsNoJump()
        {
            var pad = new Pad(Never);
            pad.Send(new PadFinger(1, true, true, 2, 14));
            foreach (double x in new[] { 10.0, 18, 26 }) // 8 mm in 8 ms
            {
                pad.Now += 8;
                pad.Send(new PadFinger(1, true, true, x, 14));
            }
            pad.Now += 4;
            pad.Send();
            Assert.InRange(pad.SentX, 318, 320);
        }

        [Fact]
        public void APalmMovesNothingAndNeitherDoesAFingerThatBecomesOne()
        {
            var pad = new Pad(Never);
            for (int i = 0; i <= 20; i++, pad.Now += 4) pad.Send(new PadFinger(1, false, true, 2 + i, 14));
            pad.Send();
            Assert.Equal(0, pad.SentX);
            pad.Now += 1000;
            pad.Send(new PadFinger(1, true, true, 2, 14));
            pad.Now += 4;
            pad.Send(new PadFinger(1, false, true, 3, 14));
            for (int i = 2; i <= 20; i++, pad.Now += 4) pad.Send(new PadFinger(1, true, true, 2 + i, 14));
            pad.Send();
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void NothingWhileAMouseButtonIsDown()
        {
            var pad = new Pad(Never) { Held = true };
            pad.Stroke(2, 14, 24, 0, 72);
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void AStrokeRightAfterATapStaysWindows()
        {
            var pad = new Pad(Never);
            pad.Stroke(10, 14, 0, 0, 48);
            pad.Now += 150;
            pad.Stroke(2, 14, 24, 0, 72); // a tap and a drag: the button isn't down yet
            Assert.Equal(0, pad.SentX);
            pad.Now += 600;
            pad.Stroke(2, 14, 24, 0, 72);
            Assert.InRange(pad.SentX, 318, 320);
        }

        [Fact]
        public void PiecesOfAStrokeRightAfterATapStayWindowsToo()
        {
            var pad = new Pad(Never);
            pad.Stroke(10, 14, 0, 0, 48);
            pad.Now += 150;
            pad.Stroke(2, 14, 12, 0, 36);
            pad.Id = 2;
            pad.Stroke(14, 14, 12, 0, 36);
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void AStrokeAfterAFingerThatOnlyRestedIsFilledIn()
        {
            var pad = new Pad(Never);
            pad.Stroke(10, 14, 0, 0, 900);
            pad.Now += 150;
            pad.Stroke(2, 14, 24, 0, 72);
            Assert.InRange(pad.SentX, 318, 320);
        }

        [Fact]
        public void AFingerThatRestedFirstIsWindowsFromItsFirstMovement()
        {
            var pad = new Pad(Go2);
            pad.Stroke(2, 14, 0, 0, 200, lift: false);
            // Windows' wait is over: it moves with every report from here on.
            for (int i = 1; i <= 20; i++, pad.Now += 4)
            {
                pad.Send(new PadFinger(1, true, true, 2 + i, 14));
                pad.Rules.WindowsMoved(pad.Now + 1);
            }
            pad.Send();
            Assert.Equal(0, pad.SentX);
        }

        [Fact]
        public void AfterStartingOverNothingOfTheOldTouchIsLeft()
        {
            var pad = new Pad(Never);
            pad.Stroke(2, 14, 2.5, 0, 20, lift: false);
            pad.Rules.Reset();
            pad.Stroke(4.5, 14, 2.5, 0, 20);
            Assert.Equal(0, pad.SentX);
        }
    }
}
