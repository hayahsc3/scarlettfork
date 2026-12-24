using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The power button must never be left doing nothing: whatever ends Scarlett while it has the button, the values from
    /// before come back, from Scarlett or from the Windows task that waits for it to be gone.
    /// </summary>
    public sealed class PowerButtonGuardTests : IDisposable
    {
        private static readonly Guid Silent = Guid.Parse("11111111-1111-1111-1111-111111111111"), Turbo = Guid.Parse("22222222-2222-2222-2222-222222222222");

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-guard-" + Guid.NewGuid().ToString("N"));
        private readonly Windows _windows = new();
        private readonly Guard _guard;

        public PowerButtonGuardTests() => _guard = new Guard(_windows);

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private sealed class Windows : IPowerPlanStore
        {
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Values = new() { [Silent] = (1, 3), [Turbo] = (2, 1) };
            public int WritesLeft = int.MaxValue;
            public IReadOnlyList<Guid> Plans() => Values.Keys.ToList();
            public Guid? ActivePlan() => Turbo;
            public (uint Ac, uint Dc)? Read(Guid plan) => Values.TryGetValue(plan, out var v) ? v : null;
            public bool Write(Guid plan, uint ac, uint dc)
            {
                if (WritesLeft-- <= 0) throw new OperationCanceledException("Scarlett was ended here");
                Values[plan] = (ac, dc);
                return true;
            }
            public void Apply(Guid plan) { }
        }

        /// <summary>The Windows task: holds the powercfg lines it was set up with, and can carry them out.</summary>
        private sealed class Guard(Windows windows) : IPowerButtonGuard
        {
            public IReadOnlyList<string>? Steps;
            public int Armed;
            public void Arm(IReadOnlyDictionary<Guid, ButtonAction> originals, Guid? active)
            {
                Armed++;
                Assert.True(Steps != null || windows.Values.Values.All(v => v != (0u, 0u)), "a plan was changed before anything guarded it");
                Steps = PowerButtonGuardTask.Restores(originals, null, active);
            }
            public void Disarm()
            {
                Assert.All(windows.Values.Values, v => Assert.NotEqual((0u, 0u), v));
                Steps = null;
            }
            public void ScarlettIsGone()
            {
                foreach (var step in Steps!)
                {
                    var part = step.Split(' ');
                    var plan = Guid.Parse(part[1]);
                    uint value = uint.Parse(part[4]);
                    var now = windows.Values[plan];
                    windows.Values[plan] = part[0] == "/setacvalueindex" ? (value, now.Dc) : (now.Ac, value);
                }
                Steps = null;
            }
        }

        private PowerButtonPlans NewRun() => new(_windows, new PlanMarkerFile(Path.Combine(_folder, "marker.json")), _guard);

        private void AssertOriginals()
        {
            Assert.Equal((1u, 3u), _windows.Values[Silent]);
            Assert.Equal((2u, 1u), _windows.Values[Turbo]);
        }

        [Fact]
        public void EndedCompletelyTheGuardPutsTheOriginalsBack()
        {
            Assert.True(NewRun().Take());
            Assert.All(_windows.Values.Values, v => Assert.Equal((0u, 0u), v));
            _guard.ScarlettIsGone();
            AssertOriginals();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void EndedWhileTakingTheButtonTheGuardStillKnowsEveryPlan(int written)
        {
            _windows.WritesLeft = written;
            Assert.Throws<OperationCanceledException>(() => NewRun().Take());
            _guard.ScarlettIsGone();
            AssertOriginals();
        }

        [Fact]
        public void EndedWhileGivingItBackTheGuardIsStillThere()
        {
            NewRun().Take();
            _windows.WritesLeft = 1;
            Assert.Throws<OperationCanceledException>(() => NewRun().Restore("closing"));
            _guard.ScarlettIsGone();
            AssertOriginals();
        }

        [Fact]
        public void GivenBackByScarlettNoGuardIsLeft()
        {
            NewRun().Take();
            NewRun().Restore("closing");
            Assert.Null(_guard.Steps);
            AssertOriginals();
        }

        [Fact]
        public void TheNextRunAfterTheGuardStartsFromTheSameOriginals()
        {
            NewRun().Take();
            _guard.ScarlettIsGone(); // the marker is still there
            NewRun().Take();
            NewRun().Restore("closing");
            AssertOriginals();
        }

        [Fact]
        public void WhatThePlayerChoseAfterTheGuardStays()
        {
            NewRun().Take();
            _guard.ScarlettIsGone(); // the marker is still there
            _windows.Values[Turbo] = (2, 2);
            NewRun().Restore("left over from an earlier run");
            Assert.Equal((2u, 2u), _windows.Values[Turbo]);
            Assert.Equal((1u, 3u), _windows.Values[Silent]);
            NewRun().Take();
            NewRun().Restore("closing");
            Assert.Equal((2u, 2u), _windows.Values[Turbo]);
        }

        [Theory]
        [InlineData(0u, 1u)] // plugged in it still does nothing
        [InlineData(2u, 0u)]
        [InlineData(0u, 0u)]
        public void AGuardCutOffHalfwayLeavesNoDeadButton(uint ac, uint dc)
        {
            NewRun().Take();
            _windows.Values[Turbo] = (ac, dc);
            NewRun().Restore("left over from an earlier run");
            AssertOriginals();
        }

        [Fact]
        public void ATaskThatCannotBeSetUpIsNotTriedAtEveryLook()
        {
            const long minute = 60_000;
            Assert.True(PowerButtonGuardTask.TriesNow(failures: 0, sinceLastMs: 0));
            Assert.True(PowerButtonGuardTask.TriesNow(failures: 2, sinceLastMs: minute));
            Assert.False(PowerButtonGuardTask.TriesNow(failures: 3, sinceLastMs: 14 * minute));
            Assert.True(PowerButtonGuardTask.TriesNow(failures: 40, sinceLastMs: 15 * minute));
        }

        [Fact]
        public void APlanAddedLaterIsGuardedToo()
        {
            var run = NewRun();
            run.Take();
            var added = Guid.NewGuid();
            _windows.Values[added] = (3, 3);
            run.Take();
            _guard.ScarlettIsGone();
            Assert.Equal((3u, 3u), _windows.Values[added]);
            AssertOriginals();
        }

        [Fact]
        public void ListeningScarlettHasNoGuard()
        {
            // Not owning the button is never taking the plans.
            NewRun().Restore("still listening");
            Assert.Equal(0, _guard.Armed);
        }

        [Fact]
        public void DoNothingChosenByThePlayerAfterScarlettGaveTheButtonBackIsKept()
        {
            NewRun().Take();
            NewRun().Restore("closing");
            _windows.Values[Turbo] = (0, 0);
            NewRunWithoutChecks().Take();
            NewRunWithoutChecks().Restore("closing");
            Assert.Equal((0u, 0u), _windows.Values[Turbo]);
            Assert.Equal((1u, 3u), _windows.Values[Silent]);
        }

        [Fact]
        public void ACopyOfAPlanScarlettHasIsNotThePlayersChoice()
        {
            NewRun().Take();
            NewRun().Restore("closing");
            var run = NewRun();
            run.Take();
            var copy = Guid.NewGuid();
            _windows.Values[copy] = (0, 0);
            run.Take();
            run.Restore("closing");
            Assert.Equal((1u, 1u), _windows.Values[copy]);
        }

        private PowerButtonPlans NewRunWithoutChecks() => new(_windows, new PlanMarkerFile(Path.Combine(_folder, "marker.json")));

        // ── The task ──────────────────────────────────────────────────────

        private const string Aumid = "Scarlett_yzt3y8c8yzts0!App";

        private static Dictionary<Guid, ButtonAction> Plans(int count) =>
            Enumerable.Range(1, count).ToDictionary(i => new Guid(i, 0, 0, new byte[8]), _ => new ButtonAction(1, 1));

        [Fact]
        public void EveryScarlettHasItsOwnTaskAndNothingInTheNameReachesTheCommandLine()
        {
            Assert.Equal("Scarlett-PowerButton-Scarlett_yzt3y8c8yzts0", PowerButtonGuardTask.Name(Aumid));
            Assert.NotEqual(PowerButtonGuardTask.Name(Aumid), PowerButtonGuardTask.Name("ScarlettPreview_yzt3y8c8yzts0!App"));
            Assert.Equal("Scarlett-PowerButton-a___b", PowerButtonGuardTask.Name("a&\" b"));
        }

        [Fact]
        public void AnUnknownButtonActionBecomesSleepAndAnUnknownTimeoutIsLeft()
        {
            var steps = PowerButtonGuardTask.Restores(
                new Dictionary<Guid, ButtonAction> { [Silent] = new(null, 3) },
                new Dictionary<Guid, ButtonAction> { [Silent] = new(null, 10800) }, null);
            Assert.Equal(new[]
            {
                $"/setacvalueindex {Silent} 4f971e89-eebd-4455-a8de-9e59040e7347 7648efa3-dd9c-4e3e-b566-50f929386280 1",
                $"/setdcvalueindex {Silent} 4f971e89-eebd-4455-a8de-9e59040e7347 7648efa3-dd9c-4e3e-b566-50f929386280 3",
                $"/setdcvalueindex {Silent} 238c9fa8-0aad-41ed-83f4-97be242c8f20 9d7815a6-7ee4-497e-8888-515a05f02364 10800",
            }, steps);
        }

        [Fact]
        public void WithMorePlansThanFitTheActiveOneComesFirst()
        {
            var plans = Plans(60);
            var active = plans.Keys.Max();
            string command = PowerButtonGuardTask.Command("task", "pipe", PowerButtonGuardTask.Restores(plans, null, active));
            Assert.InRange(command.Length, 6000, PowerButtonGuardTask.LongestCommand);
            Assert.Contains(active.ToString(), command);
            Assert.EndsWith("powercfg /setactive SCHEME_CURRENT & schtasks /delete /tn task /f)\"", command);
        }

        [Fact]
        public void TheCommandWaitsForScarlettAndDoesNothingWhenItIsDone()
        {
            string command = PowerButtonGuardTask.Command("task", "pipe.1", new[] { "/a", "/b" });
            Assert.Equal("--headless %SystemRoot%\\System32\\cmd.exe /d /v:on /s /c \"set x=& (set /p x=<\\\\.\\pipe\\pipe.1) & "
                + "if not \"!x!\"==\"done\" (powercfg /a & powercfg /b & powercfg /setactive SCHEME_CURRENT & schtasks /delete /tn task /f)\"", command);
        }

        [Fact]
        public void TheTaskRunsAtSignInWithoutMoreRightsOnBatteryAndOnlyOnce()
        {
            string command = PowerButtonGuardTask.Command("task", "pipe", PowerButtonGuardTask.Restores(Plans(2), null, null));
            var task = XDocument.Parse(PowerButtonGuardTask.Xml("S-1-5-21-1", command)).Root!;
            string Value(string name) => task.Descendants().Single(e => e.Name.LocalName == name).Value;
            Assert.Equal(command, Value("Arguments"));
            Assert.Equal("LeastPrivilege", Value("RunLevel"));
            Assert.Equal("StopExisting", Value("MultipleInstancesPolicy"));
            Assert.Equal("false", Value("DisallowStartIfOnBatteries"));
            Assert.Equal("false", Value("StopIfGoingOnBatteries"));
            Assert.Equal("PT0S", Value("ExecutionTimeLimit"));
            Assert.Equal("S-1-5-21-1", task.Descendants().Single(e => e.Name.LocalName == "LogonTrigger").Elements().Single(e => e.Name.LocalName == "UserId").Value);
        }
    }
}
