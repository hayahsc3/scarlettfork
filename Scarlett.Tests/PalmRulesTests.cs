using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Which touches Scarlett's own palm rejection would ignore (PalmRules), with made-up fingers, and what the log says of them (PalmLog).</summary>
    public sealed class PalmRulesTests
    {
        private sealed class Pad
        {
            internal readonly PalmRules Rules = new(28, 28);
            internal readonly List<PalmTouch> Ended = new();
            internal double Now = 5000;
            internal RightHand Hand = RightHand.Free;

            internal void Send(params PadFinger[] fingers) => Rules.Report(fingers, Now, Hand, Ended);

            /// <summary>One finger from (x, y) going dx in ms, and its lift.</summary>
            internal PalmTouch Touch(double dx, double ms, double x = 14, double y = 14, bool meant = true, Action<double>? each = null)
            {
                int n = (int)(ms / 4);
                double start = Now;
                for (int i = 0; i <= n; i++, Now += 4)
                {
                    each?.Invoke(Now - start);
                    Send(new PadFinger(1, meant, true, x + dx * i / n, y));
                }
                Send();
                return Ended.Last();
            }

            internal static RightHand StickAt(double at, bool now = false) => new(now, false, at, double.NegativeInfinity);
            internal static RightHand ButtonAt(double at, bool now = false) => new(false, now, double.NegativeInfinity, at);
        }

        [Theory]
        [InlineData(12, 48)]
        [InlineData(-12, 80)]
        [InlineData(6, 400)]
        [InlineData(0, 100)] // a tap
        public void WithTheRightHandFreeEverythingIsLetThrough(double dx, double ms)
        {
            var touch = new Pad().Touch(dx, ms);
            Assert.Equal(PalmReason.None, touch.Held);
            Assert.False(touch.Ignored);
        }

        [Fact]
        public void AThumbRestingWhileTheStickIsHeldIsIgnored()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            var touch = pad.Touch(0.6, 700);
            Assert.Equal(PalmReason.Stick, touch.Held);
            Assert.True(touch.Ignored);
        }

        [Fact]
        public void TheSameWithAButtonHeld()
        {
            var pad = new Pad { Hand = Pad.ButtonAt(5000, now: true) };
            Assert.Equal(PalmReason.Buttons, pad.Touch(0.6, 700).Held);
        }

        [Theory]
        [InlineData(100, true)]
        [InlineData(108, false)]
        public void TheHandIsBusyForAMomentAfterItLetGo(double before, bool held)
        {
            var pad = new Pad();
            pad.Hand = Pad.StickAt(pad.Now - before);
            Assert.Equal(held, pad.Touch(4, 600).Held == PalmReason.Stick); // slow: no way out
        }

        [Fact]
        public void AFlickWithTheStickHeldIsLetGoAfterThreeMillimetres()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            var touch = pad.Touch(12, 80);
            Assert.False(touch.Ignored);
            Assert.InRange(touch.FreedMs!.Value, 20, 24);
        }

        [Fact]
        public void ADriftThatGetsThereLaterStaysIgnored()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            Assert.True(pad.Touch(6, 400).Ignored);
        }

        [Fact]
        public void AStrokeUnderWayIsNeverHeldForWhatTheHandDoesNext()
        {
            var pad = new Pad();
            var touch = pad.Touch(10, 600, each: ms => { if (ms >= 100) pad.Hand = Pad.StickAt(pad.Now, now: true); });
            Assert.Equal(PalmReason.None, touch.Held);
        }

        [Fact]
        public void WhatThePadCallsAPalmIsIgnored() => Assert.Equal(PalmReason.NotMeant, new Pad().Touch(1, 300, meant: false).Held);

        [Fact]
        public void AFingerThatBecomesAPalmIsNotedNotHeld()
        {
            var pad = new Pad();
            pad.Send(new PadFinger(1, true, true, 14, 14));
            pad.Now += 4;
            pad.Send(new PadFinger(1, false, true, 14, 14));
            pad.Now += 400;
            pad.Send();
            Assert.True(pad.Ended.Single().Lost);
            Assert.False(pad.Ended.Single().Ignored);
        }

        [Theory]
        [InlineData(1.5, 14)]
        [InlineData(26.5, 14)]
        [InlineData(14, 1.5)]
        [InlineData(14, 26.5)]
        public void RestingAtAnyEdgeIsIgnoredAndTheFirstMillimetreFreesIt(double x, double y)
        {
            Assert.Equal(PalmReason.Edge, new Pad().Touch(0.5, 900, x, y).Held);
            Assert.True(new Pad().Touch(0.5, 900, x, y).Ignored);
            Assert.False(new Pad().Touch(x > 20 ? -1.5 : 1.5, 900, x, y).Ignored);
        }

        [Fact]
        public void AtTheEdgeWithTheStickHeldAMillimetreIsNotEnough()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            var touch = pad.Touch(1.5, 900, x: 1);
            Assert.Equal(PalmReason.Stick | PalmReason.Edge, touch.Held);
            Assert.True(touch.Ignored);
        }

        [Theory]
        [InlineData(140, true)]
        [InlineData(160, false)]
        public void ABrushJustAfterAButtonIsNoTap(double before, bool ignored)
        {
            var pad = new Pad();
            pad.Hand = Pad.ButtonAt(pad.Now - before);
            Assert.Equal(ignored ? PalmReason.Tap : PalmReason.None, pad.Touch(0.5, 80).Held);
        }

        [Fact]
        public void ABrushAsTheButtonGoesDownIsNoTapEither()
        {
            var pad = new Pad();
            var touch = pad.Touch(0.5, 80, each: ms => { if (ms >= 40) pad.Hand = Pad.ButtonAt(pad.Now, now: true); });
            Assert.Equal(PalmReason.Tap, touch.Held);
        }

        [Fact]
        public void AnImpossiblePlaceIsCountedAndIsNoMovement()
        {
            var pad = new Pad();
            pad.Send(new PadFinger(1, true, true, 14, 14));
            pad.Now += 4;
            pad.Send(new PadFinger(1, true, false, 1800, 1800));
            pad.Now += 4;
            pad.Send();
            Assert.Equal(1, pad.Ended.Single().Misplaced);
            Assert.Equal(0, pad.Ended.Single().Mm);
        }

        [Fact]
        public void EachFingerIsATouchOfItsOwn()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            pad.Send(new PadFinger(1, true, true, 14, 14));
            pad.Hand = RightHand.Free;
            pad.Now += 400;
            pad.Send(new PadFinger(1, true, true, 14, 14), new PadFinger(2, true, true, 8, 8));
            pad.Now += 400;
            pad.Send(new PadFinger(1, true, true, 14, 14));
            pad.Now += 4;
            pad.Send();
            Assert.Equal([PalmReason.None, PalmReason.Stick], pad.Ended.Select(t => t.Held));
            Assert.All(pad.Ended, t => Assert.True(t.Others));
        }

        [Fact]
        public void AfterReadingStoppedAFingerStillDownIsNew()
        {
            var pad = new Pad();
            pad.Send(new PadFinger(1, true, true, 14, 14));
            pad.Rules.Reset();
            pad.Now += 1000;
            pad.Touch(0, 100);
            Assert.InRange(pad.Ended.Single().Ms, 100, 108);
        }

        [Theory]
        [InlineData(104, true)]
        [InlineData(400, true)]
        [InlineData(420, false)]
        public void AStickLetGoALittleTooEarlyForTheRuleIsNoted(double before, bool near)
        {
            var pad = new Pad();
            pad.Hand = Pad.StickAt(pad.Now - before);
            var touch = pad.Touch(4, 600);
            Assert.Equal(near ? PalmReason.Stick : PalmReason.None, touch.Near);
            Assert.Equal(new PalmUse(before, null, 0), touch.Stick);
            Assert.False(touch.Ignored);
        }

        [Fact]
        public void AUseLongAgoIsNotTold()
        {
            var pad = new Pad();
            pad.Hand = Pad.StickAt(pad.Now - 1004);
            Assert.Null(pad.Touch(4, 600).Stick.Before);
        }

        [Theory]
        [InlineData(148, true)]
        [InlineData(152, false)]
        public void AStickUsedJustAfterTheFingerLandedIsNotedWithHowLong(double after, bool near)
        {
            var pad = new Pad();
            var touch = pad.Touch(10, 600, each: ms => pad.Hand = ms < after ? RightHand.Free : ms < after + 100 ? Pad.StickAt(pad.Now, now: true) : Pad.StickAt(5000 + after + 100));
            Assert.Equal(near ? PalmReason.Stick : PalmReason.None, touch.Near);
            Assert.Equal(new PalmUse(null, after, 100), touch.Stick);
        }

        [Fact]
        public void AButtonPressedAndLetGoBetweenTwoReportsIsNoted()
        {
            var pad = new Pad();
            var touch = pad.Touch(10, 600, each: ms => pad.Hand = ms < 300 ? RightHand.Free : Pad.ButtonAt(5298));
            Assert.Equal(new PalmUse(null, 298, 0), touch.Buttons);
            Assert.Equal(default, touch.Stick);
        }

        [Theory]
        [InlineData(3, 14, true)]
        [InlineData(14, 25, true)]
        [InlineData(5, 14, false)]
        public void LandingJustInsideTheEdgeIsNoted(double x, double y, bool near)
        {
            var touch = new Pad().Touch(4, 600, x, y);
            Assert.Equal(near ? PalmReason.Edge : PalmReason.None, touch.Near);
            Assert.Equal(PalmReason.None, touch.Held);
        }

        [Fact]
        public void WhatARuleHeldIsNotNearlyHeldAsWell()
        {
            var pad = new Pad { Hand = Pad.StickAt(5000, now: true) };
            var touch = pad.Touch(2, 400, x: 3);
            Assert.Equal(PalmReason.None, touch.Near);
            Assert.Equal(new PalmUse(0, 0, 400), touch.Stick);
            Assert.InRange(touch.EarlyMm, 0.45, 0.55); // what the way out went by
        }

        private static readonly PalmTouch Fine = new(90, 21.3, PalmReason.None, null, false, false, 0);

        private static readonly PalmUse Used = new(0, 0, 480), Before = new(240, null, 0), Later = new(null, 60, 320);

        [Fact]
        public void TheLogSaysWhichRuleHeldWhichTouch()
        {
            var log = new PalmLog();
            Assert.Null(log.Add(Fine, 0));
            Assert.Null(log.Add(new PalmTouch(480, 0.42, PalmReason.Stick | PalmReason.Edge, null, false, false, 0, Stick: Used, EarlyMm: 0.2), 1000));
            Assert.Null(log.Add(new PalmTouch(62, 14, PalmReason.Stick, 24, false, false, 1), 2000));
            Assert.Equal("4 touches, 2 would have been ignored, 1 held at first and let go for moving, 0 nearly held, 1 with the right stick in use (used 0 times), "
                + "0 with A, B, X or Y, ignored: stick 1, edge 1, tap 1: "
                + "ok 90 ms 21 mm; stick+edge 480 ms 0.4 mm (0.2 in 100 ms), stick from 0 for 480 ms; stick 62 ms 14 mm, free after 24 ms, 1 impossible places; tap 40 ms 0.0 mm, with another finger",
                log.Add(new PalmTouch(40, 0, PalmReason.Tap, null, true, false, 0), 60_000));
            Assert.Null(log.Rest());
        }

        [Fact]
        public void AndWhichWereNearlyHeld()
        {
            var log = new PalmLog();
            log.StickUsed(3);
            log.StickUsed(2);
            log.Add(new PalmTouch(800, 12, PalmReason.None, null, false, false, 0, PalmReason.Stick, Before), 0);
            log.Add(new PalmTouch(500, 9, PalmReason.None, null, false, false, 0, PalmReason.Buttons | PalmReason.Edge, Buttons: Later), 0);
            Assert.Equal("2 touches, 0 would have been ignored, 0 held at first and let go for moving, 2 nearly held, 0 with the right stick in use (used 5 times), "
                + "1 with A, B, X or Y, nearly: stick 1, buttons 1, edge 1: ok 800 ms 12 mm, stick 240 ms before; ok 500 ms 9.0 mm, buttons from 60 for 320 ms, near the edge", log.Rest());
        }

        [Fact]
        public void AtMostOneLineAMinuteAndTheOnesThatTellSomethingAreNeverLeftOut()
        {
            var log = new PalmLog();
            for (int i = 0; i < 100; i++) Assert.Null(log.Add(Fine, i * 100));
            Assert.Null(log.Add(new PalmTouch(300, 0.1, PalmReason.Stick, null, false, false, 0), 11_000));
            Assert.Null(log.Add(new PalmTouch(301, 9, PalmReason.None, null, false, false, 0, PalmReason.Edge), 11_000));
            Assert.Null(log.Add(new PalmTouch(302, 9, PalmReason.None, null, false, false, 0, Stick: new(null, 200, 40)), 11_000));
            Assert.Null(log.Due(59_999));
            string line = log.Due(60_000)!;
            Assert.Contains("stick 300 ms 0.1 mm", line);
            Assert.Contains("ok 301 ms", line);
            Assert.Contains("ok 302 ms", line);
            Assert.EndsWith("; and 63 more", line);
        }

        [Fact]
        public void EachLineAfterTheFirstEndsWithEverythingSoFar()
        {
            var log = new PalmLog();
            log.StickUsed(1);
            log.Add(Fine, 0);
            Assert.DoesNotContain("in all", log.Due(60_000));
            log.StickUsed(1);
            log.Add(new PalmTouch(300, 0.1, PalmReason.Stick, null, false, false, 0), 70_000);
            const string All = "in all: 2 touches, 1 would have been ignored, 0 held at first and let go for moving, 0 nearly held, 0 with the right stick in use (used 2 times), 0 with A, B, X or Y";
            Assert.EndsWith(" | " + All, log.Rest());
            Assert.Equal(All, log.Total());
        }

        [Fact]
        public void AStickThatWasUsedWithoutAnyTouchIsToldAtTheEnd()
        {
            var log = new PalmLog();
            Assert.Null(log.Total());
            log.StickUsed(7);
            Assert.StartsWith("in all: 0 touches", log.Total());
            Assert.Contains("(used 7 times)", log.Total());
        }
    }
}
