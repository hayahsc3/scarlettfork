using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class RestartBudgetTests
    {
        private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void AllowsThreeAttemptsThenRefuses()
        {
            var budget = new RestartBudget();
            Assert.True(budget.TryConsume(T0));
            Assert.True(budget.TryConsume(T0.AddSeconds(30)));
            Assert.True(budget.TryConsume(T0.AddMinutes(1)));
            Assert.False(budget.TryConsume(T0.AddMinutes(2)));
            Assert.Equal(3, budget.Used(T0.AddMinutes(2)));
        }

        [Fact]
        public void StartsOverAfterAStableStretch()
        {
            var budget = new RestartBudget();
            for (int i = 0; i < 3; i++) Assert.True(budget.TryConsume(T0.AddSeconds(i)));
            Assert.False(budget.TryConsume(T0.AddMinutes(4)));
            Assert.Equal(0, budget.Used(T0.AddSeconds(2).AddMinutes(5)));
            Assert.True(budget.TryConsume(T0.AddSeconds(2).AddMinutes(5)));
        }

        [Fact]
        public void CrashesAFewMinutesApartStillUseItUp()
        {
            var budget = new RestartBudget();
            Assert.True(budget.TryConsume(T0));
            Assert.True(budget.TryConsume(T0.AddMinutes(4)));
            Assert.True(budget.TryConsume(T0.AddMinutes(8)));
            Assert.False(budget.TryConsume(T0.AddMinutes(12)));
        }
    }

    public sealed class PowerButtonProtocolTests
    {
        [Theory]
        [InlineData("down", "Down", 0)]
        [InlineData("ack", "Ack", 0)]
        [InlineData("bye\r", "Bye", 0)]
        [InlineData("up 212", "Up", 212)]
        [InlineData("  up   0 ", "Up", 0)]
        [InlineData("hello 4242", "Hello", 4242)]
        [InlineData("ready 17", "Ready", 17)]
        [InlineData("ping", "Ping", 0)]
        [InlineData("pong", "Pong", 0)]
        public void ParsesMessages(string line, string kind, long value)
        {
            var message = PowerButtonProtocol.Parse(line);
            Assert.Equal(kind, message.Kind.ToString());
            Assert.Equal(value, message.Value);
            Assert.Equal(0, message.Press);
        }

        [Theory]
        [InlineData("up 212 3", "Up", 212, 3)]
        [InlineData(" up  0  1 ", "Up", 0, 1)]
        [InlineData("ack 7", "Ack", 0, 7)]
        [InlineData("ACK 2147483647", "Ack", 0, int.MaxValue)]
        public void ParsesPressNumbers(string line, string kind, long value, int press)
        {
            var message = PowerButtonProtocol.Parse(line);
            Assert.Equal(kind, message.Kind.ToString());
            Assert.Equal(value, message.Value);
            Assert.Equal(press, message.Press);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("up")]
        [InlineData("up -5")]
        [InlineData("up abc")]
        [InlineData("hello 0")]
        [InlineData("hello 1 2")]
        [InlineData("down 3")]
        [InlineData("sleep")]
        [InlineData("ack 0")]
        [InlineData("ack -1")]
        [InlineData("ack x")]
        [InlineData("ack 1 2")]
        [InlineData("ack 2147483648")]
        [InlineData("up 5 0")]
        [InlineData("up 5 -1")]
        [InlineData("up 5 x")]
        [InlineData("up x 5")]
        [InlineData("up 5 1 1")]
        [InlineData("up 5 2147483648")]
        public void RejectsMalformedMessages(string? line) =>
            Assert.Equal(PowerButtonProtocol.Kind.Unknown, PowerButtonProtocol.Parse(line).Kind);

        [Fact]
        public void FormattedMessagesParseBack()
        {
            Assert.Equal(new PowerButtonProtocol.Message(PowerButtonProtocol.Kind.Up, 95, 4), PowerButtonProtocol.Parse(PowerButtonProtocol.Up(95, 4)));
            Assert.Equal(new PowerButtonProtocol.Message(PowerButtonProtocol.Kind.Ack, 0, 4), PowerButtonProtocol.Parse(PowerButtonProtocol.Ack(4)));
            // No number (press 0) is a plain ack, which no press matches.
            Assert.Equal(new PowerButtonProtocol.Message(PowerButtonProtocol.Kind.Ack), PowerButtonProtocol.Parse(PowerButtonProtocol.Ack(0)));
            Assert.Equal(new PowerButtonProtocol.Message(PowerButtonProtocol.Kind.Hello, 8), PowerButtonProtocol.Parse(PowerButtonProtocol.Hello(8)));
            Assert.Equal(PowerButtonProtocol.Kind.Ready, PowerButtonProtocol.Parse(PowerButtonProtocol.Ready(9)).Kind);
        }

        [Fact]
        public void DaemonArgumentsRoundTrip()
        {
            var args = new PowerButtonProtocol.DaemonArgs(1234, "Scarlett_abc!App", @"C:\Users\me\AppData\Local\Packages\Scarlett_abc\LocalState", @"C:\logs\Power Button.log");
            var built = PowerButtonProtocol.BuildArgs(args).ToArray();
            Assert.True(PowerButtonProtocol.IsDaemonLaunch(built));
            Assert.Equal(args, PowerButtonProtocol.ParseArgs(built));
        }

        [Fact]
        public void DaemonArgumentsNeedParentAumidAndState()
        {
            Assert.Null(PowerButtonProtocol.ParseArgs(new[] { "--power-button-daemon", "--aumid", "a!App", "--state", @"C:\s" }));
            Assert.Null(PowerButtonProtocol.ParseArgs(new[] { "--power-button-daemon", "--parent", "x", "--aumid", "a!App", "--state", @"C:\s" }));
            Assert.Null(PowerButtonProtocol.ParseArgs(new[] { "--parent", "1", "--aumid", "a!App", "--state", @"C:\s" }));
            Assert.False(PowerButtonProtocol.IsDaemonLaunch(Array.Empty<string>()));
            Assert.False(PowerButtonProtocol.IsDaemonLaunch(new[] { "scarlett://home" }));
        }
    }

    public sealed class PowerButtonReportTests
    {
        private static readonly ushort[] None = Array.Empty<ushort>();

        [Fact]
        public void UsesTheUsagesHidReports()
        {
            Assert.True(PowerButtonReport.Decide(PowerButtonReport.HidpSuccess, new ushort[] { 0x81 }, new byte[] { 1, 1 }));
            Assert.False(PowerButtonReport.Decide(PowerButtonReport.HidpSuccess, None, new byte[] { 1, 0 }));
            // Another button in the same collection says nothing about power, whatever the bytes look like.
            Assert.False(PowerButtonReport.Decide(PowerButtonReport.HidpSuccess, new ushort[] { 0x82 }, new byte[] { 1, 1 }));
        }

        [Fact]
        public void IgnoresReportsWithoutTheButton()
        {
            Assert.Null(PowerButtonReport.Decide(PowerButtonReport.HidpIncompatibleReportId, None, new byte[] { 2, 1 }));
            Assert.Null(PowerButtonReport.Decide(PowerButtonReport.HidpUsageNotFound, None, new byte[] { 1, 1 }));
        }

        [Fact]
        public void FallsBackToTheAllyLayoutOnlyWhenHidFails()
        {
            Assert.True(PowerButtonReport.Decide(null, None, new byte[] { 1, 1 }));
            Assert.False(PowerButtonReport.Decide(0xC0110001, None, new byte[] { 1, 0 }));
            Assert.Null(PowerButtonReport.Decide(null, None, new byte[] { 2, 1 }));
            Assert.Null(PowerButtonReport.Decide(null, None, new byte[] { 1, 1, 0 }));
        }

        [Fact]
        public void TracksAPress()
        {
            var tracker = new PowerButtonTracker();
            Assert.Equal(PowerButtonTracker.Edge.Down, tracker.Update(true, 1000).Edge);
            Assert.Equal(PowerButtonTracker.Edge.None, tracker.Update(true, 1050).Edge);
            Assert.Equal((PowerButtonTracker.Edge.Up, 180L), tracker.Update(false, 1180));
            Assert.Equal(PowerButtonTracker.Edge.None, tracker.Update(false, 1200).Edge);
        }

        [Fact]
        public void IgnoresTheReleaseOfTheWakePress() =>
            Assert.Equal(PowerButtonTracker.Edge.None, new PowerButtonTracker().Update(false, 5).Edge);

        [Fact]
        public void LongHoldIsTheFirmwareForceOff()
        {
            var tracker = new PowerButtonTracker();
            tracker.Update(true, 0);
            Assert.Equal(PowerButtonTracker.Edge.LongHold, tracker.Update(false, 4000).Edge);
            tracker.Update(true, 5000);
            Assert.Equal(PowerButtonTracker.Edge.Up, tracker.Update(false, 8000).Edge); // exactly at the limit still counts
        }
    }

    public sealed class PowerButtonPlansTests
    {
        private static readonly Guid Silent = Guid.Parse("11111111-0000-0000-0000-000000000001");
        private static readonly Guid Turbo = Guid.Parse("11111111-0000-0000-0000-000000000002");
        private static readonly Guid Balanced = Guid.Parse("381b4222-f694-41f0-9685-ff5bb260df2e");

        private sealed class FakeStore : IPowerPlanStore
        {
            public readonly Dictionary<Guid, (uint Ac, uint Dc)> Values = new();
            public Guid? Active;
            public readonly List<Guid> Applied = new();
            public readonly HashSet<Guid> ReadOnly = new();
            public IReadOnlyList<Guid> Plans() => Values.Keys.ToList();
            public Guid? ActivePlan() => Active;
            public (uint Ac, uint Dc)? Read(Guid plan) => Values.TryGetValue(plan, out var v) ? v : null;
            public bool Write(Guid plan, uint ac, uint dc)
            {
                if (!Values.ContainsKey(plan) || ReadOnly.Contains(plan)) return false;
                Values[plan] = (ac, dc);
                return true;
            }
            public void Apply(Guid plan) => Applied.Add(plan);
        }

        private sealed class FakeMarker : IPlanMarker
        {
            public Dictionary<Guid, ButtonAction>? Saved;
            public bool Corrupt;
            public int Saves;
            public Func<bool> CanSave = () => true;
            public bool Exists => Saved != null || Corrupt;
            public Dictionary<Guid, ButtonAction>? Load() => Corrupt ? new() : Saved == null ? null : new(Saved);
            public bool Save(IReadOnlyDictionary<Guid, ButtonAction> originals)
            {
                if (!CanSave()) return false;
                Saves++;
                Saved = originals.ToDictionary(p => p.Key, p => p.Value);
                Corrupt = false;
                return true;
            }
            public void Delete() { Saved = null; Corrupt = false; }
        }

        private static (FakeStore, FakeMarker, PowerButtonPlans) Setup()
        {
            var store = new FakeStore { Active = Turbo };
            store.Values[Silent] = (1, 1);
            store.Values[Turbo] = (1, 3);
            store.Values[Balanced] = (2, 1);
            var marker = new FakeMarker();
            return (store, marker, new PowerButtonPlans(store, marker));
        }

        [Fact]
        public void TakingRecordsOriginalsThenSetsEveryPlanToDoNothing()
        {
            var (store, marker, plans) = Setup();
            // The marker must be on disk before anything changes.
            marker.CanSave = () => store.Values.Values.All(v => v != (0u, 0u));
            Assert.True(plans.Take());
            Assert.Equal(new ButtonAction(1, 3), marker.Saved![Turbo]);
            Assert.Equal(new ButtonAction(2, 1), marker.Saved[Balanced]);
            Assert.All(store.Values.Values, v => Assert.Equal((0u, 0u), v));
            Assert.Equal(new[] { Turbo }, store.Applied);
        }

        [Fact]
        public void NothingChangesWhenTheMarkerCantBeWritten()
        {
            var (store, marker, plans) = Setup();
            marker.CanSave = () => false;
            Assert.False(plans.Take());
            Assert.Equal((1u, 3u), store.Values[Turbo]);
        }

        [Fact]
        public void OriginalsAreRecordedOnce()
        {
            var (store, marker, plans) = Setup();
            plans.Take();
            plans.Take();
            Assert.Equal(1, marker.Saves);
            Assert.Equal(new ButtonAction(1, 3), marker.Saved![Turbo]);
        }

        [Fact]
        public void AnExistingMarkerWins()
        {
            var (store, marker, plans) = Setup();
            // A killed run left the plans at do nothing; its marker has the real originals.
            store.Values[Silent] = (0, 0);
            store.Values[Turbo] = (0, 0);
            marker.Saved = new() { [Silent] = new(1, 1), [Turbo] = new(3, 1) };
            plans.Take();
            Assert.Equal(new ButtonAction(3, 1), marker.Saved[Turbo]);
            Assert.Equal(new ButtonAction(1, 1), marker.Saved[Silent]);
            Assert.Equal(new ButtonAction(2, 1), marker.Saved[Balanced]);
        }

        [Fact]
        public void DoNothingLeftByARemovedScarlettGoesBackToSleep()
        {
            var (store, marker, plans) = Setup();
            store.Values[Silent] = (0, 0);
            plans.Take();
            Assert.Equal(new ButtonAction(null, null), marker.Saved![Silent]);
            plans.Restore("test");
            Assert.Equal((1u, 1u), store.Values[Silent]);
        }

        [Fact]
        public void DoNothingOnOnePowerSourceIsThePlayersOwn()
        {
            // Scarlett always writes both, so this can't be left over from it.
            var (store, _, plans) = Setup();
            store.Values[Silent] = (0, 1);
            plans.Take();
            plans.Restore("test");
            Assert.Equal((0u, 1u), store.Values[Silent]);
        }

        [Fact]
        public void APlanThatAppearsLaterIsRecordedToo()
        {
            var (store, marker, plans) = Setup();
            plans.Take();
            var added = Guid.NewGuid();
            store.Values[added] = (4, 4);
            store.Active = added;
            Assert.True(plans.Take());
            Assert.Equal(new ButtonAction(4, 4), marker.Saved![added]);
            Assert.Equal((0u, 0u), store.Values[added]);
            Assert.Equal(added, store.Applied.Last());
        }

        [Fact]
        public void RestorePutsOriginalsBackAndDeletesTheMarker()
        {
            var (store, marker, plans) = Setup();
            plans.Take();
            store.Applied.Clear();
            plans.Restore("test");
            Assert.Equal((1u, 1u), store.Values[Silent]);
            Assert.Equal((1u, 3u), store.Values[Turbo]);
            Assert.Equal((2u, 1u), store.Values[Balanced]);
            Assert.Equal(new[] { Turbo }, store.Applied);
            Assert.False(marker.Exists);
        }

        [Fact]
        public void RestoreSkipsPlansThatAreGoneAndFallsBackToSleep()
        {
            var (store, marker, plans) = Setup();
            marker.Saved = new() { [Silent] = new(null, 3), [Turbo] = new(1, 1), [Guid.NewGuid()] = new(2, 2) };
            store.Values[Silent] = (0, 0);
            store.Values.Remove(Turbo);
            plans.Restore("test");
            Assert.Equal((1u, 3u), store.Values[Silent]);
            Assert.False(store.Values.ContainsKey(Turbo));
            Assert.False(marker.Exists);
        }

        [Fact]
        public void RestoreWithoutAMarkerDoesNothing()
        {
            var (store, _, plans) = Setup();
            store.Values[Silent] = (0, 0);
            plans.Restore("test");
            Assert.Equal((0u, 0u), store.Values[Silent]);
            Assert.Empty(store.Applied);
        }

        [Fact]
        public void AnUnreadableMarkerPutsSleepBackWhereTheButtonDoesNothing()
        {
            var (store, marker, plans) = Setup();
            store.Values[Silent] = (0, 0);
            store.Values[Turbo] = (0, 3);
            marker.Corrupt = true;
            plans.Restore("test");
            Assert.Equal((1u, 1u), store.Values[Silent]);
            Assert.Equal((1u, 3u), store.Values[Turbo]);
            Assert.Equal((2u, 1u), store.Values[Balanced]);
            Assert.False(marker.Exists);
        }

        [Fact]
        public void AFailedRestoreKeepsTheMarker()
        {
            var (store, marker, plans) = Setup();
            plans.Take();
            store.ReadOnly.Add(Silent);
            plans.Restore("test");
            Assert.True(marker.Exists);
        }

        [Fact]
        public void TheActivePlanThatCantBeChangedIsReported()
        {
            var (store, _, plans) = Setup();
            store.ReadOnly.Add(Turbo);
            Assert.False(plans.Take());
        }

        [Fact]
        public void MarkerFileRoundTrips()
        {
            string dir = Path.Combine(Path.GetTempPath(), "scarlett-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                var file = new PlanMarkerFile(Path.Combine(dir, "power-button-plans.json"));
                Assert.False(file.Exists);
                Assert.Null(file.Load());
                Assert.True(file.Save(new Dictionary<Guid, ButtonAction> { [Silent] = new(1, null), [Turbo] = new(3, 1) }));
                var loaded = file.Load()!;
                Assert.Equal(new ButtonAction(1, null), loaded[Silent]);
                Assert.Equal(new ButtonAction(3, 1), loaded[Turbo]);
                Assert.False(File.Exists(Path.Combine(dir, "power-button-plans.json.tmp")));

                File.WriteAllText(Path.Combine(dir, "power-button-plans.json"), "{ not json");
                Assert.Empty(file.Load()!);
                file.Delete();
                Assert.False(file.Exists);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        }
    }

    public sealed class SleepModeDecisionTests
    {
        [Theory]
        [InlineData("Queued")]
        [InlineData("Starting")]
        [InlineData("Downloading")]
        [InlineData("Installing")]
        public void WorkInProgressMeansDownloadMode(string state) =>
            Assert.True(SleepModeDecision.IsDownloadMode(new[] { "Paused", state }));

        [Fact]
        public void PausedOrWaitingAloneMeansSleep()
        {
            Assert.False(SleepModeDecision.IsDownloadMode(Array.Empty<string>()));
            Assert.False(SleepModeDecision.IsDownloadMode(new[] { "Paused", "WaitingForGame", "Done", "Failed", "Canceled" }));
        }

        [Theory]
        [InlineData(null, false, true)]
        [InlineData(null, true, true)]
        [InlineData("on", false, true)]
        [InlineData("launch-rockets", false, true)]
        [InlineData("", false, true)]
        [InlineData("charger", true, true)]
        [InlineData("charger", false, false)]
        [InlineData("off", true, false)]
        [InlineData("off", false, false)]
        public void TheSettingDecidesDownloadModeWhileDownloadsWork(string? mode, bool onCharger, bool expected) =>
            Assert.Equal(expected, SleepModeDecision.IsDownloadMode(new[] { "Downloading" }, mode, onCharger));

        [Theory]
        [InlineData(null)]
        [InlineData("on")]
        [InlineData("charger")]
        public void NoWorkMeansSleepWhateverTheSetting(string? mode)
        {
            Assert.False(SleepModeDecision.IsDownloadMode(Array.Empty<string>(), mode, onCharger: true));
            Assert.False(SleepModeDecision.IsDownloadMode(new[] { "Paused", "WaitingForGame" }, mode, onCharger: true));
        }

        [Fact]
        public void AnUnknownSavedModeCountsAsOn()
        {
            Assert.Equal(SleepModeDecision.DownloadModeOn, SleepModeDecision.DownloadModeFor(null));
            Assert.Equal(SleepModeDecision.DownloadModeOn, SleepModeDecision.DownloadModeFor("bogus"));
            Assert.Equal(SleepModeDecision.DownloadModeOnCharger, SleepModeDecision.DownloadModeFor("charger"));
            Assert.Equal(SleepModeDecision.DownloadModeOff, SleepModeDecision.DownloadModeFor("off"));
        }

        [Theory]
        [InlineData("Idle", false, false, "Start")]
        [InlineData("Idle", true, false, "Ignore")]
        [InlineData("SleepAnimating", false, false, "Ignore")]
        [InlineData("DownloadIntro", false, false, "PauseDownloadsAndSleep")]
        [InlineData("DownloadCountdown", false, false, "PauseDownloadsAndSleep")]
        [InlineData("DownloadDark", false, false, "LeaveDownloadMode")]
        [InlineData("Asleep", false, false, "Ignore")]
        [InlineData("Asleep", false, true, "Wake")]
        [InlineData("Waking", false, true, "Ignore")]
        public void PowerButtonPress(string state, bool justWoke, bool sawScreenOff, string expected) =>
            Assert.Equal(expected, SleepModeDecision.ForPowerButton(Enum.Parse<SleepFlowState>(state), 200, justWoke, sawScreenOff).ToString());

        [Theory]
        [InlineData("Idle")]
        [InlineData("DownloadCountdown")]
        [InlineData("DownloadDark")]
        public void AForceOffHoldIsIgnored(string state) =>
            Assert.Equal("Ignore", SleepModeDecision.ForPowerButton(Enum.Parse<SleepFlowState>(state), PowerButtonProtocol.LongHoldMs + 1, false, false).ToString());

        [Theory]
        [InlineData("DownloadIntro", true, true)]
        [InlineData("DownloadCountdown", true, true)]
        [InlineData("DownloadIntro", false, false)]
        [InlineData("DownloadDark", true, false)]
        [InlineData("SleepAnimating", true, false)]
        [InlineData("Asleep", true, false)]
        [InlineData("Idle", true, false)]
        public void OnlyBCancelsAndOnlyOnTheDownloadScreen(string state, bool isB, bool cancels) =>
            Assert.Equal(cancels, SleepModeDecision.PadCancelsDownloadMode(Enum.Parse<SleepFlowState>(state), isB));

        [Fact]
        public void TheControllerIsReadWhereverBCancelsAndNowhereElse()
        {
            // Over a game nothing reads the controller unless this asks for it: B on the download screen did nothing there.
            foreach (var state in Enum.GetValues<SleepFlowState>())
                Assert.Equal(SleepModeDecision.PadCancelsDownloadMode(state, isB: true), SleepModeDecision.ReadsController(state));
            Assert.False(SleepModeDecision.ReadsController(SleepFlowState.DownloadDark));
        }

        [Fact]
        public void TheGameInFrontWaitsForInputAfterTheSleep()
        {
            // Slept at 1000: the game this flow froze comes back with input after that.
            Assert.Equal<(string, long)?>(("game", 1000L), SleepModeDecision.ResumeAfterFlow("game", 1000, null, 0));
            // Never slept (download mode left, the screen never went off): at once, as before.
            Assert.Equal<(string, long)?>(("game", 0L), SleepModeDecision.ResumeAfterFlow("game", 0, null, 0));
            // Nothing frozen and nothing waiting: nothing to bring back.
            Assert.Null(SleepModeDecision.ResumeAfterFlow(null, 1000, null, 0));
        }

        [Fact]
        public void AGameStillWaitingFromAnEarlierSleepKeepsWaiting()
        {
            // Another sleep while it waited (it was already frozen, so this flow froze nothing): input after this sleep.
            Assert.Equal<(string, long)?>(("earlier", 2000L), SleepModeDecision.ResumeAfterFlow(null, 2000, "earlier", 1000));
            // A flow that didn't sleep: still input after its own sleep (the press that started the flow counts).
            Assert.Equal<(string, long)?>(("earlier", 1000L), SleepModeDecision.ResumeAfterFlow(null, 0, "earlier", 1000));
            // A game this flow froze in front is the one to bring back.
            Assert.Equal<(string, long)?>(("now", 2000L), SleepModeDecision.ResumeAfterFlow("now", 2000, "earlier", 1000));
        }

        [Theory]
        [InlineData(0, 10, 10, 10)]  // the game has the focus
        [InlineData(0, 10, 30, 10)]  // Game Bar or Start has it, the game shows under it
        [InlineData(0, 0, 30, 30)]   // nothing under Game Bar: as it was
        [InlineData(0, 0, 0, 0)]     // no window at all
        [InlineData(10, 20, 20, 10)] // the in-game menu was open: its game, though Scarlett's window is in front
        public void TheWindowInFrontAtSleepIsTheOneThePlayerSees(int underMenu, int shown, int foreground, int front) =>
            Assert.Equal(new IntPtr(front), SleepModeDecision.FrontWindow(new IntPtr(underMenu), new IntPtr(shown), new IntPtr(foreground)));

        [Theory]
        [InlineData("Idle", true, true, true)]     // slept again by Windows itself, the controller still off: only the record can tell
        [InlineData("Idle", true, false, false)]   // the controller is on: its first press brings the game back
        [InlineData("Idle", false, true, false)]
        [InlineData("Idle", false, false, false)]
        [InlineData("Asleep", true, true, false)]  // the flow looks at its end
        [InlineData("Waking", true, true, false)]
        [InlineData("DownloadDark", true, true, false)]
        public void AWakeOutsideAFlowIsLookedAtOnlyWhileAGameWaitsWithTheControllerOff(string state, bool waiting, bool controllerOff, bool look) =>
            Assert.Equal(look, SleepModeDecision.LookWhoWoke(Enum.Parse<SleepFlowState>(state), waiting, controllerOff));
    }

    public sealed class LivenessWatchTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(6), Interval = TimeSpan.FromSeconds(1);

        [Fact]
        public void TripsWhenTheBeatStaysMissingWhileTheWatcherRuns()
        {
            var watch = new LivenessWatch(Limit, Interval, 0);
            for (long t = 1000; t < 6000; t += 1000) Assert.False(watch.Check(t));
            Assert.True(watch.Check(6000));
        }

        [Fact]
        public void BeatsKeepItQuiet()
        {
            var watch = new LivenessWatch(Limit, Interval, 0);
            for (long t = 1000; t <= 30_000; t += 1000)
            {
                if (t % 4000 == 0) watch.Beat(t);
                Assert.False(watch.Check(t));
            }
        }

        [Fact]
        public void StandbyIsNotAHang()
        {
            // The watcher checks on time, then the device sleeps for an hour: the clock jumps past the limit.
            var watch = new LivenessWatch(Limit, Interval, 0);
            Assert.False(watch.Check(1000));
            Assert.False(watch.Check(2000));
            Assert.False(watch.Check(3_602_000));
            // After waking, the beat gets the full limit again, from the first check after standby.
            for (long t = 3_603_000; t < 3_608_000; t += 1000) Assert.False(watch.Check(t));
            Assert.True(watch.Check(3_608_000));
        }

        [Fact]
        public void NeedsTwoOnTimeChecks()
        {
            // Long-stale beat, but the watcher itself was just late: one on-time check isn't proof it was running.
            var watch = new LivenessWatch(Limit, Interval, 0);
            Assert.False(watch.Check(10_000)); // late: starts over
            watch.Beat(-100_000);               // the beat is very old
            Assert.False(watch.Check(11_000)); // first on-time check
            Assert.True(watch.Check(12_000));  // second
        }

        [Fact]
        public void AClockThatGoesBackwardsStartsOver()
        {
            var watch = new LivenessWatch(Limit, Interval, 10_000);
            Assert.False(watch.Check(5_000));
            Assert.False(watch.Check(6_000));
            Assert.Equal(1_000, watch.SinceBeatMs(6_000));
        }
    }
}
