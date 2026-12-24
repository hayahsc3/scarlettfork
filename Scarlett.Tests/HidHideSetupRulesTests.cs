using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using R = Scarlett.Services.Devices.HidHideSetupRules;
using S = Scarlett.Services.Devices.SystemButtonSetupState;

namespace Scarlett.Tests
{
    public sealed class HidHideSetupRulesTests
    {
        private const string Pad = @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&2BE06C40&0&0000";
        private const string PadParent = @"USB\VID_0B05&PID_1B4C&MI_05\7&1A2B3C4D&0&0005";
        private const string OtherPad = @"HID\VID_054C&PID_0CE6&MI_03\9&1&0&0000";
        private const string Windows = @"C:\Windows";
        private const string Explorer = @"C:\Windows\explorer.exe", ShellHost = @"C:\Windows\System32\ShellHost.exe";
        private const string OtherApp = @"C:\Program Files\DS4Windows\DS4Windows.exe";
        private static readonly string[] PadPaths = { Pad, PadParent };
        private static readonly string[] Shell = { Explorer, ShellHost };
        private static readonly DateTime Boot = new(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
        private static readonly Version Current = new(1, 5, 230, 0);
        /// <summary>Only the boot time known (no shell process read, no filter read).</summary>
        private static readonly HidHideShellSigns AtBoot = new(Boot);

        private static HidHideState State(bool? cloak, bool? inverse, string[]? devices = null, string[]? apps = null) =>
            new(cloak, inverse, devices ?? Array.Empty<string>(), apps ?? Array.Empty<string>());

        private static HidHideState Ours => State(true, true, PadPaths, Shell);

        private static HidHideRecord Record(HidHideChange change = HidHideChange.SetUp, DateTime? at = null, string[]? devices = null, string[]? apps = null,
            string? installed = null, bool inverse = true, bool cloak = true, bool inEffect = false, DateTime? installedAt = null) =>
            new(devices ?? PadPaths, apps ?? Shell, installed, inverse, cloak, at ?? Boot.AddDays(-1), change, "Scarlett", inEffect, installedAt);

        private static S Assess(HidHideState? state, HidHideRecord? record = null, bool installed = true, Version? version = null, IReadOnlyCollection<string>? pad = null,
            HidHideShellSigns? signs = null) =>
            R.Assess(state, installed, version ?? Current, pad ?? PadPaths, record, signs ?? AtBoot, Windows);

        // ── Assess ────────────────────────────────────────────────────────

        [Fact]
        public void NotInstalled() => Assert.Equal(S.NotInstalled, Assess(null, installed: false));

        [Fact]
        public void AnOldVersionWithEmptyListsIsInstalledOver()
        {
            Assert.Equal(S.NotInstalled, Assess(State(false, false), version: new Version(1, 2, 128)));
            // With entries it is another app's: left alone.
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, false, new[] { OtherPad }, new[] { OtherApp }), version: new Version(1, 2, 128)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void InverseOffAndEmptyListsIsNotSetUp(bool cloak) => Assert.Equal(S.NotSetUp, Assess(State(cloak, false)));

        [Fact]
        public void InverseOffWithAnyEntryIsRefused()
        {
            // Normal mode: the device list hides from everyone, the program list says who may still see. Inverse on would flip both.
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, false, new[] { OtherPad }, new[] { OtherApp })));
            Assert.Equal(S.InUseByAnotherApp, Assess(State(false, false, apps: new[] { OtherApp })));
            // Even entries that look like Scarlett's, without a record of Scarlett's set-up.
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, false, new[] { Pad }, Shell)));
        }

        [Fact]
        public void InverseOnWithOnlyOursIsNotSetUpUntilComplete()
        {
            Assert.Equal(S.NotSetUp, Assess(State(true, true)));
            Assert.Equal(S.NotSetUp, Assess(State(false, true, PadPaths, Shell)));
            Assert.Equal(S.NotSetUp, Assess(State(true, true, new[] { Pad }, new[] { Explorer })));
            Assert.Equal(S.NotSetUp, Assess(State(true, true, new[] { PadParent }, Shell)));
        }

        [Fact]
        public void InverseOnWithAForeignDeviceIsRefused() =>
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, true, new[] { Pad, OtherPad }, Shell)));

        [Fact]
        public void InverseOnWithAForeignProgramIsRefused() =>
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, true, PadPaths, new[] { Explorer, ShellHost, OtherApp })));

        [Fact]
        public void ExactlyOursWithoutARecordIsSetUpElsewhere()
        {
            Assert.Equal(S.SetUpElsewhere, Assess(Ours));
            // The HID path alone is enough for the shell; paths compare without case.
            Assert.Equal(S.SetUpElsewhere, Assess(State(true, true, new[] { Pad.ToLowerInvariant() }, new[] { Explorer.ToUpperInvariant(), ShellHost })));
        }

        [Fact]
        public void ScarlettsSetUpBeforeTheBootIsSetUp() => Assert.Equal(S.SetUp, Assess(Ours, Record(at: Boot.AddHours(-2))));

        [Fact]
        public void ScarlettsSetUpAfterTheBootWaitsForARestart() =>
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, Record(at: Boot.AddHours(2))));

        [Fact]
        public void ARemovalAfterTheBootWaitsForARestart()
        {
            var removed = Record(HidHideChange.Removed, Boot.AddHours(2), Array.Empty<string>(), Array.Empty<string>(), inEffect: true);
            Assert.Equal(S.RemovedPendingRestart, Assess(State(false, false), removed));
            // Even with HidHide already uninstalled.
            Assert.Equal(S.RemovedPendingRestart, Assess(null, removed, installed: false));
            // Before the boot it is over: as if there were no record.
            Assert.Equal(S.NotSetUp, Assess(State(false, false), removed with { ChangedAtUtc = Boot.AddHours(-1) }));
        }

        [Fact]
        public void ARemovalOfASetUpNeverInEffectNeedsNoRestart()
        {
            // Removed before it took effect: the shell never lost the controller, so nothing waits.
            var removed = Record(HidHideChange.Removed, Boot.AddHours(2), Array.Empty<string>(), Array.Empty<string>(), inEffect: false);
            Assert.False(R.Pending(removed, AtBoot));
            Assert.Equal(S.NotSetUp, Assess(State(false, false), removed));
            Assert.Equal(S.NotInstalled, Assess(null, removed, installed: false));
        }

        [Fact]
        public void TheShellsStartTimesDecideBeforeTheBootTime()
        {
            var at = Boot.AddHours(2);
            var setUp = Record(at: at);
            // Fast startup or a sign-out: the boot time is old, but both shell programs started after the set-up.
            Assert.Equal(S.SetUp, Assess(Ours, setUp, signs: new(Boot, at.AddMinutes(5), at.AddMinutes(5))));
            // One of them still from before: the shell may still hold the controller.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, setUp, signs: new(Boot, at.AddMinutes(5), at.AddMinutes(-5))));
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, setUp, signs: new(Boot, at.AddMinutes(-5), at.AddMinutes(5))));
            // ShellHost not running: explorer alone decides.
            Assert.Equal(S.SetUp, Assess(Ours, setUp, signs: new(Boot, at.AddMinutes(5), null)));
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, setUp, signs: new(Boot, at.AddMinutes(-5), null)));
            // Neither read: the boot time.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, setUp, signs: new(Boot)));
            Assert.Equal(S.SetUp, Assess(Ours, setUp, signs: new(at.AddMinutes(5))));
            // The shell's own times win over the boot time.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, setUp, signs: new(at.AddMinutes(5), at.AddMinutes(-5), at.AddMinutes(-5))));
        }

        [Fact]
        public void ARemovalInEffectWaitsForTheShellToo()
        {
            var at = Boot.AddHours(2);
            var removed = Record(HidHideChange.Removed, at, Array.Empty<string>(), Array.Empty<string>(), inEffect: true);
            Assert.Equal(S.RemovedPendingRestart, Assess(State(false, false), removed, signs: new(Boot, at.AddMinutes(-5), at.AddMinutes(-5))));
            Assert.Equal(S.NotSetUp, Assess(State(false, false), removed, signs: new(Boot, at.AddMinutes(5), at.AddMinutes(5))));
            Assert.Equal(SystemButtonBlock.None, R.Block(State(false, false), true, new[] { Pad }, Shell, removed, new(Boot, at.AddMinutes(-5), null)));
            Assert.Equal(SystemButtonBlock.NotSetUp, R.Block(State(false, false), true, new[] { Pad }, Shell, removed, new(Boot, at.AddMinutes(5), null)));
        }

        [Fact]
        public void ASetUpThatInstalledHidHideWaitsForItsFilter()
        {
            var at = Boot.AddHours(2);
            var installedHere = Record(at: at, installed: "1.5.230", installedAt: at.AddMinutes(-1));
            var shellRestarted = new HidHideShellSigns(Boot, at.AddMinutes(5), at.AddMinutes(5));
            // A sign-out restarts the shell, but HidHide's filter only joins the controller's stack at a restart.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, installedHere, signs: shellRestarted with { FilterAttached = false }));
            Assert.Equal(S.SetUp, Assess(Ours, installedHere, signs: shellRestarted with { FilterAttached = true }));
            // The filter not found never holds it past a restart: its names may differ from what is looked for.
            Assert.Equal(S.SetUp, Assess(Ours, installedHere, signs: shellRestarted with { FilterAttached = false, LastBootUtc = at.AddMinutes(3) }));
            // The stack can't be read: the boot time decides.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, installedHere, signs: shellRestarted));
            Assert.Equal(S.SetUp, Assess(Ours, installedHere, signs: shellRestarted with { LastBootUtc = at.AddMinutes(3) }));
            // The filter alone isn't enough: the shell must have started again too.
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, installedHere, signs: new(Boot, at.AddMinutes(-5), at.AddMinutes(-5), true)));
            // Without an install the filter isn't asked.
            Assert.Equal(S.SetUp, Assess(Ours, Record(at: at), signs: shellRestarted with { FilterAttached = false }));
            Assert.Equal(SystemButtonBlock.RestartNeeded, R.Block(Ours, true, new[] { Pad }, Shell, installedHere, shellRestarted with { FilterAttached = false }));
            Assert.Equal(SystemButtonBlock.None, R.Block(Ours, true, new[] { Pad }, Shell, installedHere, shellRestarted with { FilterAttached = true }));
        }

        [Fact]
        public void TheSetUpIsOfferedOnTheExperimentalChannelOnly()
        {
            // On Stable nothing of it is offered (row, update page, prompts, installer); a set-up already made stays.
            Assert.False(R.SetupOffered(UpdateChannel.Stable));
            Assert.True(R.SetupOffered(UpdateChannel.Experimental));
            Assert.Contains(ExperimentalFeature.XboxButtonSetup, ExperimentalFeatures.All);
            // A saved channel that isn't "experimental" (or none) is Stable: not offered.
            Assert.False(R.SetupOffered(ExperimentalFeatures.ChannelFrom(null)));
            Assert.False(R.SetupOffered(ExperimentalFeatures.ChannelFrom("stable")));
            Assert.True(R.SetupOffered(ExperimentalFeatures.ChannelFrom("experimental")));
        }

        [Fact]
        public void TheFilterIsFoundInADeviceStack()
        {
            Assert.True(R.StackHasFilter(new[] { @"\Driver\xinputhid", @"\Driver\HidHide", @"\Driver\HidUsb" }));
            Assert.True(R.StackHasFilter(new[] { @"\Driver\hidhide " }));
            Assert.False(R.StackHasFilter(new[] { @"\Driver\xinputhid", @"\Driver\HidUsb" }));
            Assert.False(R.StackHasFilter(new[] { @"\Driver\NotHidHide2" }));
            Assert.False(R.StackHasFilter(Array.Empty<string>()));
        }

        [Fact]
        public void TheBootTimeHasSlack()
        {
            // Set up just before a restart, with the clock and the tick count a little apart: in effect.
            Assert.Equal(S.SetUp, Assess(Ours, Record(at: Boot + TimeSpan.FromSeconds(20))));
            Assert.Equal(S.SetUpPendingRestart, Assess(Ours, Record(at: Boot + TimeSpan.FromMinutes(1))));
            Assert.False(R.Pending(null, AtBoot));
            Assert.False(R.Pending(Record() with { ChangedAtUtc = null }, AtBoot));
        }

        [Fact]
        public void NoPadIsNoController()
        {
            Assert.Equal(S.NoController, Assess(Ours, pad: Array.Empty<string>()));
            Assert.Equal(S.NoController, Assess(null, installed: false, pad: Array.Empty<string>()));
        }

        [Fact]
        public void AnUnreadableToolIsUnknown() => Assert.Equal(S.Unknown, Assess(null));

        [Fact]
        public void ScarlettsOwnEntriesInNormalModeCanBeSetUpAgain()
        {
            // Something switched inverse mode off; the repair unhid the pad. Only Scarlett's entries are left.
            Assert.Equal(S.NotSetUp, Assess(State(true, false, apps: Shell), Record()));
            Assert.Equal(S.InUseByAnotherApp, Assess(State(true, false, new[] { OtherPad }, Shell), Record()));
        }

        [Fact]
        public void AnotherAppJoiningKeepsScarlettsSetUpRemovable()
        {
            var joined = State(true, true, new[] { Pad, PadParent, OtherPad }, Shell);
            Assert.Equal(S.SetUp, Assess(joined, Record()));
            Assert.Equal(S.InUseByAnotherApp, Assess(joined));
        }

        [Fact]
        public void APadPathScarlettRecordedEarlierIsNotForeign()
        {
            // The pad came back under a new path: the old one in the record is still Scarlett's.
            const string OldPad = @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&11111111&0&0000";
            var state = State(true, true, new[] { OldPad }, Shell);
            Assert.Equal(S.NotSetUp, Assess(state, Record(devices: new[] { OldPad })));
            Assert.Equal(S.InUseByAnotherApp, Assess(state));
        }

        // ── Block ─────────────────────────────────────────────────────────

        [Fact]
        public void TheButtonWaitsForTheRestartAfterASetUp()
        {
            var controller = new[] { Pad };
            Assert.Equal(SystemButtonBlock.None, R.Block(Ours, true, controller, Shell, Record(at: Boot.AddHours(-1)), AtBoot));
            Assert.Equal(SystemButtonBlock.RestartNeeded, R.Block(Ours, true, controller, Shell, Record(at: Boot.AddHours(1)), AtBoot));
            Assert.Equal(SystemButtonBlock.None, R.Block(Ours, true, controller, Shell, null, AtBoot));
        }

        [Fact]
        public void TheButtonStaysFreeUntilTheRestartAfterARemoval()
        {
            var controller = new[] { Pad };
            var removed = Record(HidHideChange.Removed, Boot.AddHours(1), Array.Empty<string>(), Array.Empty<string>(), inEffect: true);
            Assert.Equal(SystemButtonBlock.None, R.Block(State(false, false), true, controller, Shell, removed, AtBoot));
            Assert.Equal(SystemButtonBlock.None, R.Block(null, false, controller, Shell, removed, AtBoot));
            // A set-up removed before it ever took effect: the shell still holds the controller.
            Assert.Equal(SystemButtonBlock.NotSetUp, R.Block(State(false, false), true, controller, Shell, removed with { WasInEffect = false }, AtBoot));
            // After the restart the removal is in effect.
            Assert.Equal(SystemButtonBlock.NotSetUp, R.Block(State(false, false), true, controller, Shell, removed with { ChangedAtUtc = Boot.AddHours(-1) }, AtBoot));
        }

        [Fact]
        public void TheButtonsOtherBlocks()
        {
            Assert.Equal(SystemButtonBlock.NoController, R.Block(Ours, true, Array.Empty<string>(), Shell, null, AtBoot));
            Assert.Equal(SystemButtonBlock.NoDriver, R.Block(null, false, new[] { Pad }, Shell, null, AtBoot));
            Assert.Equal(SystemButtonBlock.NoDriver, R.Block(null, true, new[] { Pad }, Shell, null, AtBoot));
            Assert.Equal(SystemButtonBlock.NotSetUp, R.Block(State(true, true), true, new[] { Pad }, Shell, null, AtBoot));
        }

        // ── Set-up plan ───────────────────────────────────────────────────

        [Fact]
        public void ASetUpFromNothingTurnsInverseOnFirstAndHidingOnLast()
        {
            var plan = R.SetUpPlan(null, PadPaths, Shell);
            Assert.Equal(new[]
            {
                new HidHideCall(HidHideCall.InverseOn, null),
                new HidHideCall(HidHideCall.Hide, Pad),
                new HidHideCall(HidHideCall.Hide, PadParent),
                new HidHideCall(HidHideCall.Register, Explorer),
                new HidHideCall(HidHideCall.Register, ShellHost),
                new HidHideCall(HidHideCall.CloakOn, null),
            }, plan.Calls);
            Assert.Equal(PadPaths, plan.AddedDevices);
            Assert.Equal(Shell, plan.AddedApps);
            Assert.True(plan.TurnedOnInverse);
            Assert.True(plan.TurnedOnCloak);
            Assert.False(plan.HadSetUp);
            Assert.Null(plan.KeptInstalledVersion);
        }

        [Fact]
        public void ASetUpAddsOnlyWhatIsMissing()
        {
            var plan = R.SetUpPlan(State(true, true, new[] { Pad.ToLowerInvariant() }, new[] { Explorer.ToUpperInvariant() }), PadPaths, Shell);
            Assert.Equal(new[] { new HidHideCall(HidHideCall.Hide, PadParent), new HidHideCall(HidHideCall.Register, ShellHost) }, plan.Calls);
            Assert.False(plan.TurnedOnInverse);
            Assert.False(plan.TurnedOnCloak);
            Assert.Empty(R.SetUpPlan(Ours, PadPaths, Shell).Calls);
        }

        [Fact]
        public void HidingGoesOnLastAndInverseModeBeforeIt()
        {
            foreach (var state in new HidHideState?[] { null, State(false, false), State(false, true, new[] { Pad }), State(true, false), State(false, false, apps: Shell) })
            {
                var calls = R.SetUpPlan(state, PadPaths, Shell).Calls.Select(c => c.Option).ToList();
                int cloak = calls.IndexOf(HidHideCall.CloakOn), inverse = calls.IndexOf(HidHideCall.InverseOn);
                if (cloak >= 0) Assert.Equal(calls.Count - 1, cloak);
                if (inverse >= 0) Assert.True(cloak < 0 || inverse < cloak);
                if (inverse >= 0) Assert.Equal(0, inverse);
            }
        }

        [Fact]
        public void ASetUpRunAgainKeepsItsEarlierRecord()
        {
            var record = Record(installed: "1.5.230");
            var plan = R.SetUpPlan(State(true, false, new[] { PadParent }, Shell), PadPaths, Shell, record);
            Assert.Equal(new[] { PadParent }, plan.KeptDevices);
            Assert.Equal(Shell, plan.KeptApps);
            Assert.False(plan.KeptInverse); // inverse mode is off now: turning it on again is this run's
            Assert.True(plan.KeptCloak);
            Assert.Equal("1.5.230", plan.KeptInstalledVersion);
            Assert.True(plan.HadSetUp);
            Assert.Equal(new[] { HidHideCall.InverseOn, HidHideCall.Hide }, plan.Calls.Select(c => c.Option));
            // HidHide gone since: the earlier install isn't Scarlett's to claim any more.
            Assert.Null(R.SetUpPlan(null, PadPaths, Shell, record).KeptInstalledVersion);
        }

        [Fact]
        public void ASetUpAgainUnhidesThePadsOldPathsAfterHidingTheNewOnes()
        {
            const string OldPad = @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&11111111&0&0000";
            var record = Record(devices: new[] { OldPad, PadParent });
            // The pad came back under a new path; the old one Scarlett hid is still listed.
            var plan = R.SetUpPlan(State(true, true, new[] { OldPad, PadParent }, Shell), PadPaths, Shell, record);
            Assert.Equal(new[] { new HidHideCall(HidHideCall.Hide, Pad), new HidHideCall(HidHideCall.Unhide, OldPad) }, plan.Calls);
            Assert.Equal(new[] { OldPad }, plan.StaleDevices);
            // Dropped from the record; the parent, still the pad's, is kept.
            Assert.Equal(new[] { PadParent }, plan.KeptDevices);

            // With hiding to turn on, hiding still comes last and the unhiding after every hide.
            var calls = R.SetUpPlan(State(false, true, new[] { OldPad }, Shell), PadPaths, Shell, record).Calls.Select(c => c.Option).ToList();
            Assert.Equal(new[] { HidHideCall.Hide, HidHideCall.Hide, HidHideCall.Unhide, HidHideCall.CloakOn }, calls);

            // An old path no longer listed is only dropped; nothing without Scarlett's set-up record is ever unhidden.
            Assert.DoesNotContain(R.SetUpPlan(State(true, true, new[] { PadParent }, Shell), PadPaths, Shell, record).Calls, c => c.Option == HidHideCall.Unhide);
            Assert.DoesNotContain(R.SetUpPlan(State(true, true, new[] { OldPad }, Shell), PadPaths, Shell).Calls, c => c.Option == HidHideCall.Unhide);
            Assert.DoesNotContain(R.SetUpPlan(State(true, true, new[] { OldPad }, Shell), PadPaths, Shell, Record(HidHideChange.Removed, devices: new[] { OldPad })).Calls,
                c => c.Option == HidHideCall.Unhide);
        }

        [Fact]
        public void ASetUpRunAgainKeepsWhenScarlettInstalledHidHide()
        {
            var installedAt = Boot.AddDays(-2);
            var record = Record(installed: "1.5.230", installedAt: installedAt);
            Assert.Equal(installedAt, R.SetUpPlan(Ours, PadPaths, Shell, record).KeptInstalledAt);
            Assert.Null(R.SetUpPlan(null, PadPaths, Shell, record).KeptInstalledAt);
        }

        [Fact]
        public void DwmIsNeverListed()
        {
            var plan = R.SetUpPlan(null, PadPaths, new[] { Explorer, @"C:\Windows\System32\dwm.exe", ShellHost });
            Assert.DoesNotContain(plan.Calls, c => c.Value != null && c.Value.EndsWith("dwm.exe", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(R.Programs(Windows), p => p.EndsWith("dwm.exe", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(Shell, R.Programs(@"C:\Windows\"));
        }

        // ── Remove plan ───────────────────────────────────────────────────

        [Fact]
        public void ARemovalTakesOutEverythingOfScarlettsAndUninstallsWhatItInstalled()
        {
            var plan = R.RemovePlan(Ours, Record(installed: "1.5.230"));
            Assert.Equal(new[]
            {
                new HidHideCall(HidHideCall.Unhide, Pad),
                new HidHideCall(HidHideCall.Unhide, PadParent),
                new HidHideCall(HidHideCall.Unregister, Explorer),
                new HidHideCall(HidHideCall.Unregister, ShellHost),
                new HidHideCall(HidHideCall.CloakOff, null),
                new HidHideCall(HidHideCall.InverseOff, null),
            }, plan.Calls);
            Assert.True(plan.Uninstall);
        }

        [Fact]
        public void ARemovalKeepsOtherAppsEntriesAndTheirMeaning()
        {
            var plan = R.RemovePlan(State(true, true, new[] { Pad, PadParent, OtherPad }, new[] { Explorer, ShellHost, OtherApp }), Record(installed: "1.5.230"));
            Assert.Equal(new[] { HidHideCall.Unhide, HidHideCall.Unhide, HidHideCall.Unregister, HidHideCall.Unregister }, plan.Calls.Select(c => c.Option));
            Assert.DoesNotContain(plan.Calls, c => c.Value == OtherPad || c.Value == OtherApp);
            Assert.False(plan.Uninstall);

            // Only another app's program left: hiding may go (no device left), inverse mode may not.
            var appLeft = R.RemovePlan(State(true, true, PadPaths, new[] { Explorer, ShellHost, OtherApp }), Record(installed: "1.5.230"));
            Assert.Contains(new HidHideCall(HidHideCall.CloakOff, null), appLeft.Calls);
            Assert.DoesNotContain(new HidHideCall(HidHideCall.InverseOff, null), appLeft.Calls);
            Assert.False(appLeft.Uninstall);
        }

        [Fact]
        public void ARemovalTurnsOffOnlyWhatScarlettTurnedOn()
        {
            var plan = R.RemovePlan(Ours, Record(inverse: false, cloak: false));
            Assert.DoesNotContain(plan.Calls, c => c.Option is HidHideCall.CloakOff or HidHideCall.InverseOff);
            Assert.False(plan.Uninstall); // HidHide was there before Scarlett
        }

        [Fact]
        public void ARemovalSkipsRecordedEntriesNoLongerThere()
        {
            var plan = R.RemovePlan(State(true, true, new[] { Pad }, new[] { Explorer }), Record());
            Assert.Equal(new[] { new HidHideCall(HidHideCall.Unhide, Pad), new HidHideCall(HidHideCall.Unregister, Explorer),
                new HidHideCall(HidHideCall.CloakOff, null), new HidHideCall(HidHideCall.InverseOff, null) }, plan.Calls);
            Assert.Empty(R.RemovePlan(null, Record(installed: "1.5.230")).Calls);
            Assert.False(R.RemovePlan(null, Record(installed: "1.5.230")).Uninstall);
            Assert.Empty(R.RemovePlan(Ours, null).Calls);
        }

        // ── Repair ────────────────────────────────────────────────────────

        [Fact]
        public void TheRepairUnhidesScarlettsPadPathsOnlyInTheDangerCase()
        {
            var danger = State(true, false, new[] { Pad, PadParent, OtherPad }, Shell);
            Assert.Equal(new[] { new HidHideCall(HidHideCall.Unhide, Pad), new HidHideCall(HidHideCall.Unhide, PadParent) }, R.RepairPlan(danger, Record()));

            Assert.Empty(R.RepairPlan(Ours, Record()));                                     // inverse on: fine
            Assert.Empty(R.RepairPlan(State(false, false, PadPaths, Shell), Record()));     // hiding off: nothing hidden
            Assert.Empty(R.RepairPlan(State(true, null, PadPaths, Shell), Record()));       // inverse unknown: don't touch
            Assert.Empty(R.RepairPlan(danger, null));                                       // not Scarlett's set-up
            Assert.Empty(R.RepairPlan(danger, Record(HidHideChange.Removed)));
            Assert.Empty(R.RepairPlan(State(true, false, new[] { OtherPad }, Shell), Record()));
            Assert.Empty(R.RepairPlan(null, Record()));
        }

        [Fact]
        public void ARepairCountsOnlyWhenTheReadingShowsThePathsGone()
        {
            var danger = State(true, false, new[] { Pad, PadParent, OtherPad }, Shell);
            var repair = R.RepairPlan(danger, Record());
            Assert.True(R.RepairTook(State(true, false, new[] { OtherPad }, Shell), repair));
            Assert.False(R.RepairTook(State(true, false, new[] { PadParent.ToLowerInvariant(), OtherPad }, Shell), repair));
            Assert.False(R.RepairTook(danger, repair));
            Assert.False(R.RepairTook(null, repair));
        }

        [Fact]
        public void ScarlettsEntriesCanBeRemovedWhateverTheState()
        {
            Assert.True(R.Removable(S.SetUp, true, Ours, Record()));
            Assert.True(R.Removable(S.SetUpPendingRestart, true, Ours, Record()));
            // A repair that didn't take: inverse mode off, the pad still hidden; the state reads NotSetUp.
            var stuck = State(true, false, PadPaths, Shell);
            Assert.Equal(S.NotSetUp, Assess(stuck, Record()));
            Assert.True(R.Removable(S.NotSetUp, true, stuck, Record()));
            // Only the programs left: still Scarlett's to take out.
            Assert.True(R.Removable(S.NotSetUp, true, State(true, false, apps: Shell), Record()));
            // Nothing of Scarlett's there, or no record of its set-up: nothing to remove.
            Assert.False(R.Removable(S.NotSetUp, true, State(false, false), Record(inverse: false, cloak: false)));
            Assert.False(R.Removable(S.SetUpElsewhere, true, Ours, null));
            Assert.False(R.Removable(S.NotSetUp, true, stuck, Record(HidHideChange.Removed)));
            Assert.False(R.Removable(S.Unknown, true, null, Record()));
        }

        [Fact]
        public void NothingIsRemovedWhileHidHidesToolDoesNotAnswer()
        {
            // A set-up waiting for its restart reads as pending whatever the tool says. Removing it with the settings unread
            // would take the record away and leave the entries.
            Assert.False(R.Removable(S.SetUpPendingRestart, true, null, Record()));
            Assert.False(R.Removable(S.SetUp, true, null, Record()));
            // HidHide itself is gone: only the record is left, and it may go.
            Assert.True(R.Removable(S.SetUpPendingRestart, false, null, Record()));
        }

        [Fact]
        public void NoPlanEverCleansTheProgramList()
        {
            var states = new HidHideState?[] { null, Ours, State(true, false, PadPaths, Shell), State(false, false), State(true, true, new[] { OtherPad }, new[] { OtherApp }) };
            foreach (var state in states)
            {
                var calls = R.SetUpPlan(state, PadPaths, Shell).Calls
                    .Concat(R.RemovePlan(state, Record(installed: "1.5.230")).Calls)
                    .Concat(R.RepairPlan(state, Record()));
                Assert.DoesNotContain(calls, c => c.Option == "--app-clean");
                Assert.DoesNotContain(calls, c => c.Value != null && c.Value.EndsWith("dwm.exe", StringComparison.OrdinalIgnoreCase));
            }
        }

        // ── Results, record, preview ──────────────────────────────────────

        [Fact]
        public void ExitCodesSayWhatHappened()
        {
            Assert.Equal(SystemButtonSetupResult.Done, R.SetUpResult(null, 0));
            Assert.Equal(SystemButtonSetupResult.Declined, R.SetUpResult(R.PromptDeclined, null));
            Assert.Equal(SystemButtonSetupResult.Failed, R.SetUpResult(5, null));
            Assert.Equal(SystemButtonSetupResult.Failed, R.SetUpResult(null, null));
            Assert.Equal(SystemButtonSetupResult.InUseByAnotherApp, R.SetUpResult(null, (int)HidHideSetupStep.InUse));
            Assert.Equal(SystemButtonSetupResult.FileCheckFailed, R.SetUpResult(null, (int)HidHideSetupStep.Verify));
            Assert.Equal(SystemButtonSetupResult.InstallerFailed, R.SetUpResult(null, (int)HidHideSetupStep.Install));
            Assert.Equal(SystemButtonSetupResult.InstallerFailed, R.SetUpResult(null, (int)HidHideSetupStep.Tool));
            // Installed, but its tool didn't answer in time: recorded as Scarlett's, not a failed install.
            Assert.Equal(SystemButtonSetupResult.InstalledNotReady, R.SetUpResult(null, (int)HidHideSetupStep.NotReady));
            Assert.Equal(SystemButtonSetupResult.Failed, R.SetUpResult(null, 1605));
            Assert.Equal(SystemButtonSetupResult.Failed, R.RemoveResult(null, 1605));
            Assert.Equal(SystemButtonSetupResult.Failed, R.SetUpResult(null, (int)HidHideSetupStep.Configure));
            Assert.Equal(SystemButtonSetupResult.Done, R.RemoveResult(null, 0));
            Assert.Equal(SystemButtonSetupResult.Declined, R.RemoveResult(R.PromptDeclined, null));
            Assert.Equal(SystemButtonSetupResult.InstallerFailed, R.RemoveResult(null, (int)HidHideRemoveStep.Uninstall));
            Assert.Equal(SystemButtonSetupResult.Failed, R.RemoveResult(null, (int)HidHideRemoveStep.Configure));
            // Another run of Scarlett's still holds the lock: nothing changed.
            Assert.Equal(SystemButtonSetupResult.AlreadyRunning, R.SetUpResult(null, (int)HidHideSetupStep.Busy));
            Assert.Equal(SystemButtonSetupResult.AlreadyRunning, R.RemoveResult(null, (int)HidHideRemoveStep.Busy));
        }

        [Fact]
        public void TheRecordIsReadFromItsRegistryValues()
        {
            var values = new Dictionary<string, object?>
            {
                [HidHideRecord.AddedDevicesValue] = new[] { Pad, "", PadParent },
                [HidHideRecord.AddedAppsValue] = Shell,
                [HidHideRecord.InstalledVersionValue] = "1.5.230",
                [HidHideRecord.TurnedOnInverseValue] = 1,
                [HidHideRecord.TurnedOnCloakValue] = 0,
                [HidHideRecord.ChangedAtValue] = "2026-12-15T09:30:00.0000000Z",
                [HidHideRecord.ChangeValue] = "SetUp",
                [HidHideRecord.PackageNameValue] = "Scarlett",
                [HidHideRecord.InstalledAtValue] = "2026-12-15T09:28:00.0000000Z",
            };
            var record = HidHideRecord.FromValues(name => values.GetValueOrDefault(name));
            Assert.Equal(PadPaths, record.AddedDevices);
            Assert.Equal(Shell, record.AddedApps);
            Assert.Equal("1.5.230", record.InstalledVersion);
            Assert.True(record.TurnedOnInverse);
            Assert.False(record.TurnedOnCloak);
            Assert.Equal(new DateTime(2026, 12, 15, 9, 30, 0, DateTimeKind.Utc), record.ChangedAtUtc);
            Assert.Equal(DateTimeKind.Utc, record.ChangedAtUtc!.Value.Kind);
            Assert.Equal(HidHideChange.SetUp, record.Change);
            Assert.False(record.WasInEffect);
            Assert.Equal(new DateTime(2026, 12, 15, 9, 28, 0, DateTimeKind.Utc), record.InstalledAtUtc);

            var removed = HidHideRecord.FromValues(name => name switch
            {
                HidHideRecord.ChangeValue => "Removed",
                HidHideRecord.WasInEffectValue => 1,
                HidHideRecord.TurnedOnInverseValue => "yes", // not a DWORD: read as missing
                _ => null,
            });
            Assert.Equal(HidHideChange.Removed, removed.Change);
            Assert.True(removed.WasInEffect);
            Assert.False(removed.TurnedOnInverse);
            Assert.Empty(removed.AddedDevices);
            Assert.Null(removed.ChangedAtUtc);
            Assert.Null(removed.InstalledAtUtc);
        }

        [Fact]
        public void ThePreviewFileNamesAState()
        {
            Assert.Equal((S.NotInstalled, true, false, false), R.ParsePreview("notinstalled bus")!.Value);
            Assert.Equal((S.SetUpPendingRestart, false, false, false), R.ParsePreview(" Pending\n")!.Value);
            Assert.Equal((S.RemovedPendingRestart, false, true, false), R.ParsePreview("removed repaired")!.Value);
            Assert.Equal((S.NotSetUp, false, false, true), R.ParsePreview("notsetup repairfailed")!.Value);
            // A removal from a set-up in effect waits for the restart; from one still pending it needs none.
            Assert.Equal(S.RemovedPendingRestart, R.PreviewAfterRemoval(S.SetUp));
            Assert.Equal(S.NotSetUp, R.PreviewAfterRemoval(S.SetUpPendingRestart));
            Assert.Null(R.ParsePreview("bus"));
            Assert.Null(R.ParsePreview(""));
            Assert.Null(R.ParsePreview(null));
            Assert.Equal(SystemButtonBlock.RestartNeeded, R.PreviewBlock(S.SetUpPendingRestart));
            Assert.Equal(SystemButtonBlock.None, R.PreviewBlock(S.SetUp));
            Assert.Equal(SystemButtonBlock.NoDriver, R.PreviewBlock(S.NotInstalled));
        }

        [Fact]
        public void TheSyntheticBusIsFoundByName()
        {
            Assert.True(R.IsSyntheticBus("XBOX Synthetic Gamepad Bus"));
            Assert.True(R.IsSyntheticBus("Xbox synthetic gamepad bus"));
            Assert.False(R.IsSyntheticBus("Xbox Wireless Adapter for Windows"));
            Assert.False(R.IsSyntheticBus(null));
        }
    }
}
