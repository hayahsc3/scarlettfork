using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.FrameLimiter;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>When Quicker trackpad may put the pointer in its place itself, next to a suspended game with anti-cheat, and how far (TrackpadPlaceRules).</summary>
    public sealed class TrackpadPlaceRulesTests
    {
        // ── Right before the pointer is moved ──

        private static readonly TrackpadPlaceFacts Fine = new(Leave: true, ConfirmedAgo: 20, ScreenInFront: true, OverScreen: true);

        [Fact]
        public void MayOverScarlettsOwnScreenWithTheGameSeenSuspended() => Assert.True(TrackpadPlaceRules.May(Fine));

        [Fact]
        public void NotOnceASuspendedGameWasLetGo() => Assert.False(TrackpadPlaceRules.May(Fine with { Leave = false }));

        [Fact]
        public void NotWithAnotherWindowInFront() => Assert.False(TrackpadPlaceRules.May(Fine with { ScreenInFront = false }));

        [Fact]
        public void NotOverAnythingElse() => Assert.False(TrackpadPlaceRules.May(Fine with { OverScreen = false }));

        [Theory]
        [InlineData(null, false)] // no look has answered
        [InlineData(0.0, true)]
        [InlineData(500.0, true)]
        [InlineData(501.0, false)]
        [InlineData(-1.0, false)]
        public void OnlyShortlyAfterALookThatFoundItSuspended(double? ago, bool may) =>
            Assert.Equal(may, TrackpadPlaceRules.May(Fine with { ConfirmedAgo = ago }));

        // ── Whether the game is suspended ──

        [Theory]
        [InlineData(100, 93, true)]  // Forza Horizon 6 in Quick Resume, on a device
        [InlineData(61, 59, true)]   // another game there
        [InlineData(2, 1, true)]
        [InlineData(100, 0, false)]  // it runs
        [InlineData(100, 49, false)]
        [InlineData(0, 0, false)]    // nothing is known about it
        public void AProcessIsSuspendedWithAtLeastHalfItsThreads(int threads, int suspended, bool expected) =>
            Assert.Equal(expected, TrackpadPlaceRules.Suspended(threads, suspended));

        private static readonly SeenProgram Explorer = new(10, "explorer");
        private static readonly SeenProgram Forza = new(20, "ForzaHorizon6", 100, 93);
        private static readonly SeenProgram Helper = new(21, "helper", 4, 4);
        private static readonly int[] ForzaHeld = [20, 21];

        private static AntiCheatFacts Game(FolderOutcome files) => new() { Source = GameSource.Steam, SourceId = "1086940", Folder = @"C:\Games\One", Files = new(files) };

        private static bool Only(AntiCheatFacts[] running, int[][] held, params SeenProgram[] programs) =>
            TrackpadPlaceRules.OnlySuspended(running, held, programs);

        [Fact]
        public void TheOnlyGameWithAntiCheatIsSuspended() => Assert.True(Only([], [ForzaHeld], Explorer, Forza, Helper));

        [Fact]
        public void AnotherGameWithoutAntiCheatMayRun() =>
            Assert.True(Only([Game(FolderOutcome.Clean)], [ForzaHeld], Explorer, Forza, Helper));

        [Fact]
        public void NotWhileItRuns()
        {
            Assert.False(Only([], [], Explorer, Forza, Helper));
            Assert.False(Only([], [ForzaHeld], Explorer, Forza with { Suspended = 0 }, Helper));
        }

        [Fact]
        public void NotWhenOneOfItsProcessesRunsOrIsGone()
        {
            Assert.False(Only([], [ForzaHeld], Explorer, Forza, Helper with { Suspended = 0 }));
            Assert.False(Only([], [ForzaHeld], Explorer, Forza));
        }

        [Fact]
        public void NotWithASecondOneThatQuickResumeDoesNotHold() =>
            Assert.False(Only([], [ForzaHeld], Forza, Helper, new SeenProgram(30, "ForzaHorizon6", 100, 93)));

        [Theory]
        [InlineData("cs2")]
        [InlineData("BEService")]
        [InlineData("EasyAntiCheat_EOS")]
        public void NotWithOtherAntiCheatRunning(string program) =>
            Assert.False(Only([], [ForzaHeld], Forza, Helper, new SeenProgram(30, program)));

        [Fact]
        public void NotWithARunningGameThatHasAntiCheatOrCannotBeTold()
        {
            foreach (var files in new[] { FolderOutcome.Found, FolderOutcome.Unreadable, FolderOutcome.Unknown })
                Assert.False(Only([Game(files)], [ForzaHeld], Forza, Helper), $"{files}");
        }

        [Fact]
        public void TwoSuspendedGamesAreJudgedOneByOne()
        {
            var other = new SeenProgram(40, "GTA5", 80, 78);
            Assert.True(Only([], [ForzaHeld, [40]], Forza, Helper, other));
            Assert.False(Only([], [ForzaHeld, [40]], Forza, Helper, other with { Suspended = 0 }));
        }

        [Fact]
        public void WithoutAnyAntiCheatThereIsNothingToSay() =>
            Assert.False(Only([], [[21]], Explorer, Helper));

        // ── Where the pointer goes ──

        [Theory]
        [InlineData(500, 500, 30, -20, 530, 480)]
        [InlineData(1900, 500, 100, 0, 1919, 500)]
        [InlineData(10, 10, -50, -50, 0, 0)]
        [InlineData(500, 1190, 0, 40, 500, 1199)]
        public void ThePointerStaysOnTheScreen(int x, int y, int dx, int dy, int toX, int toY) =>
            Assert.Equal((toX, toY), TrackpadPlaceRules.Target((x, y), (dx, dy), 0, 0, 1920, 1200));

        [Fact]
        public void WithoutAScreenItStaysWhereItIs() =>
            Assert.Equal((5, 6), TrackpadPlaceRules.Target((5, 6), (10, 10), 0, 0, 0, 0));

        // ── How far ──

        /// <summary>A stroke to the right as the pad reports it, every 4 ms, through both rules: how far the pointer goes.</summary>
        private static int Stroke(double mm, int ms, int touchpad = 10, double start = 1000, TrackpadPlaceCurve? curve = null)
        {
            var rules = new TrackpadStartRules();
            curve ??= new TrackpadPlaceCurve();
            curve.TouchpadSpeed = touchpad;
            int pixels = 0, reports = ms / 4;
            curve.Land(start);
            for (int i = 0; i <= reports + 1; i++)
            {
                double now = start + 4 * i;
                PadFinger[] fingers = i > reports ? [] : [new PadFinger(1, true, true, 2 + mm * i / reports, 14)];
                var steps = rules.Report(fingers, now, held: false);
                pixels += curve.Pixels(steps.X, steps.Y, now).X;
            }
            return pixels;
        }

        // Windows' own movement for the same stroke, measured: 538, 453 and 342 pixels for 293, 302 and 307 steps, of 320.
        [Theory]
        [InlineData(48, 588)]
        [InlineData(72, 480)]
        [InlineData(100, 356)]
        public void AStrokeGoesAsFarAsWithWindows(int ms, int pixels) =>
            Assert.InRange(Stroke(24, ms), pixels * 0.95, pixels * 1.05);

        [Fact]
        public void TheTouchpadsSpeedCountsInProportion()
        {
            Assert.InRange(Stroke(24, 72, touchpad: 5), 480 / 2 * 0.95, 480 / 2 * 1.05);
            Assert.InRange(Stroke(24, 72, touchpad: 20), 480 * 2 * 0.95, 480 * 2 * 1.05);
        }

        [Fact]
        public void AFasterFingerGoesFurtherButNotWithoutEnd()
        {
            double last = 0;
            for (double speed = 0; speed <= 0.5; speed += 0.01)
            {
                double now = TrackpadPlaceCurve.PerStep(speed);
                Assert.True(now >= last, $"{speed}");
                last = now;
            }
            Assert.Equal(TrackpadPlaceCurve.PerStep(0.5), TrackpadPlaceCurve.PerStep(50));
            Assert.Equal(TrackpadPlaceCurve.PerStep(0.03), TrackpadPlaceCurve.PerStep(0));
        }

        [Fact]
        public void ANewTouchDoesNotGoByTheLastOnesSpeed()
        {
            var curve = new TrackpadPlaceCurve();
            int alone = Stroke(24, 100);
            Stroke(24, 48, curve: curve);
            Assert.Equal(alone, Stroke(24, 100, start: 2000, curve: curve));
        }

        [Fact]
        public void LessThanAPixelIsKeptForLater()
        {
            var curve = new TrackpadPlaceCurve();
            curve.Land(0);
            int pixels = 0;
            for (int i = 1; i <= 100; i++) pixels += curve.Pixels(1, 0, 100 * i).X;
            Assert.InRange(pixels, 59, 62);
        }
    }
}
