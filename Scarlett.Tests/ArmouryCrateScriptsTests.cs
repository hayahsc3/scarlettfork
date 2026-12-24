using Scarlett.Services.Power;
using System;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The script that switches Armoury Crate off or back on, as administrator. Its service can leave a stop request
    /// unanswered for minutes, so nothing in the script may wait on it without a deadline.
    /// </summary>
    public sealed class ArmouryCrateScriptsTests
    {
        private const string Slot = "if ($true) { Set-ItemProperty 'HKLM:\\SOFTWARE\\Example' Name 'value' }";
        private const string Others = "Step 'g-helper-off'\n$ghTasks = @()";

        private static string Change(bool enabled) => ArmouryCrateScripts.ChangeScript(enabled, Slot, Others);

        [Fact]
        public void ScarlettGetsAMomentToTakeItsMappingOffBeforeArmouryCrateStarts()
        {
            string on = Change(true), pause = $"Start-Sleep -Milliseconds {ArmouryCrateScripts.GiveBackPause}";
            int at = on.IndexOf(pause, System.StringComparison.Ordinal);
            Assert.True(at >= 0);
            Assert.True(at < on.IndexOf("Step 'maker-on'", System.StringComparison.Ordinal));
            // Switching it off has nothing to wait for.
            Assert.DoesNotContain(pause, Change(false));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NothingWaitsOnTheServicesWithoutADeadline(bool enabled)
        {
            string script = Change(enabled);
            // Stop-Service waits out the Service Control Manager's 90 s timeout even with -NoWait, and Start-Service waits
            // as long as a service says it is starting; WaitForStatus without a timeout waits forever.
            Assert.DoesNotContain("Stop-Service", script);
            Assert.DoesNotContain("Start-Service", script);
            Assert.DoesNotContain("WaitForStatus", script);
            Assert.DoesNotContain("-Wait", script);
            // Requests go out through sc.exe, a system program by its full path, in its own process.
            Assert.Contains("Join-Path $env:SystemRoot 'System32\\sc.exe'", script);
            Assert.Contains("Start-Process -FilePath $sc -ArgumentList $verb, $name -WindowStyle Hidden", script);
            // Every wait loop has a deadline.
            Assert.Contains("[DateTime]::UtcNow -lt $deadline", script);
        }

        [Fact]
        public void SwitchingOffTakesSecondsWhateverTheServicesDo()
        {
            string off = Change(enabled: false);
            int read = off.IndexOf("Get-CimInstance Win32_Service", StringComparison.Ordinal);
            int disable = off.IndexOf("-StartupType Disabled", StringComparison.Ordinal);
            int stop = off.IndexOf("Send-Control 'stop'", StringComparison.Ordinal);
            int grace = off.IndexOf("Wait-Until { @(Services-Not 'Stopped').Count -eq 0 } 5", StringComparison.Ordinal);
            int end = off.IndexOf("@(Leftovers) | Stop-Process -Force", StringComparison.Ordinal);
            int gone = off.IndexOf("Wait-Until { @(Leftovers).Count -eq 0 } 5", StringComparison.Ordinal);
            // The services' processes are read before anything changes, then: disable, ask, a few seconds, end, confirm.
            Assert.True(read > 0 && read < disable && disable < stop && stop < grace && grace < end && end < gone,
                $"read {read}, disable {disable}, stop {stop}, grace {grace}, end {end}, gone {gone}");
            // Neither wait fails the handoff: a service whose process is gone is stopped, whatever its status says.
            Assert.Contains("$null = Wait-Until { @(Services-Not 'Stopped')", off);
            Assert.Contains("$null = Wait-Until { @(Leftovers)", off);
            // The services' own processes are ended by id only while they are still the same program, never a shared host.
            Assert.Contains("$now.ProcessName -eq $recorded.Name", off);
            Assert.Contains("-ne 'svchost'", off);
            Assert.Contains("'ArmouryCrateSE.Service','ArmouryCrateSE.UserSessionHelper'", off);
            // Bounded: the grace and the confirmation are the only waits switching off (the third is the "on" branch's).
            Assert.Equal(3, Regex.Matches(off, @"Wait-Until \{").Count);
            Assert.True(ArmouryCrateScripts.StopGraceSeconds + ArmouryCrateScripts.EndSeconds <= 10);
        }

        [Fact]
        public void SwitchingOnGivesUpAfterADeadlineAndRollsBack()
        {
            string on = Change(enabled: true);
            Assert.Contains("$enable = $true", on);
            Assert.Contains("Send-Control 'start' $service.Name", on);
            Assert.Contains("if (-not (Wait-Until { @(Services-Not 'Running').Count -eq 0 } 15)) { throw 'Armoury Crate did not start' }", on);
            // The rollback only sends requests too: it can't hang on a service that doesn't answer.
            Assert.Contains("Send-Control $(if ($service.WasRunning) { 'start' } else { 'stop' }) $service.Name", on);
            Assert.Contains("exit 1", on);
        }

        [Fact]
        public void TheStepsAndTheOtherAppsAreInTheirPlaces()
        {
            string off = Change(enabled: false), on = Change(enabled: true);
            Assert.Contains("Step 'maker-off'", off);
            Assert.Contains("Step 'maker-on'", on);
            int others = off.IndexOf(Others, StringComparison.Ordinal);
            int widget = off.IndexOf("Step 'widget'", StringComparison.Ordinal);
            int slot = off.IndexOf(Slot, StringComparison.Ordinal);
            int catchAt = off.IndexOf("} catch {", others, StringComparison.Ordinal);
            // The other apps and the slot run after Armoury Crate's own change, inside the same rollback.
            Assert.True(off.IndexOf("Step 'maker-off'", StringComparison.Ordinal) < others && others < widget && widget < slot && slot < catchAt);
        }

        private const string Family = "ScarlettWidget_33vtajdqryaqa";

        [Fact]
        public void TheWidgetGoesInTheSlotWheneverTheAppFoundItInstalled()
        {
            string slot = ArmouryCrateScripts.SlotScript(scarlett: true, widgetInstalled: true, Family);
            // Decided by the app for the player, never inside the elevated session (which may be another account).
            Assert.DoesNotContain("Get-AppxPackage", slot);
            Assert.StartsWith("$cur = (Get-ItemProperty", slot);
            // What was there is remembered before Scarlett's widget replaces it.
            int save = slot.IndexOf("SavedOEMGameBarWidget $cur", StringComparison.Ordinal);
            int set = slot.IndexOf($"OEMGameBarWidget '{Family}'", save + 1, StringComparison.Ordinal);
            Assert.True(save > 0 && set > save, $"save {save}, set {set}");
            // Scarlett's key is created only when missing (New-Item -Force would replace it, and what else is kept there).
            Assert.Contains(@"if (-not (Test-Path 'HKLM:\SOFTWARE\Scarlett')) { New-Item 'HKLM:\SOFTWARE\Scarlett' -Force | Out-Null }", slot);
        }

        [Theory]
        // The names as Windows lists them on a ROG Xbox Ally X (Repository\Packages).
        [InlineData("ScarlettWidget_0.1.9.5_x64__yzt3y8c8yzts0", "ScarlettWidget_yzt3y8c8yzts0", true)]
        [InlineData("scarlettwidget_0.2.1.0_X64__YZT3Y8C8YZTS0", "ScarlettWidget_yzt3y8c8yzts0", true)]
        [InlineData("Scarlett_0.2.1.112_x64__yzt3y8c8yzts0", "ScarlettWidget_yzt3y8c8yzts0", false)] // the launcher itself
        [InlineData("ScarlettWidget_0.1.9.5_x64__yzt3y8c8yzts0", "Scarlett_yzt3y8c8yzts0", false)]
        [InlineData("ScarlettWidget_0.1.9.5_x64__33vtajdqryaqa", "ScarlettWidget_yzt3y8c8yzts0", false)] // another publisher
        [InlineData("ScarlettWidget_yzt3y8c8yzts0", "ScarlettWidget_yzt3y8c8yzts0", false)] // a family, not a full name
        [InlineData("", "ScarlettWidget_yzt3y8c8yzts0", false)]
        [InlineData("ScarlettWidget_0.1.9.5_x64__yzt3y8c8yzts0", "", false)]
        [InlineData("ScarlettWidget_0.1.9.5_x64__yzt3y8c8yzts0", "NoPublisher", false)]
        public void APackageIsMatchedToItsFamily(string fullName, string family, bool expected) =>
            Assert.Equal(expected, ArmouryCrateScripts.PackageInFamily(fullName, family));

        [Fact]
        public void WithoutTheWidgetTheSlotStaysAsItIs()
        {
            Assert.Equal("", ArmouryCrateScripts.SlotScript(scarlett: true, widgetInstalled: false, Family));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void GivingTheDeviceBackPutsTheMakersWidgetBackEitherWay(bool widgetInstalled)
        {
            string back = ArmouryCrateScripts.SlotScript(scarlett: false, widgetInstalled, Family);
            Assert.Contains("SavedOEMGameBarWidget", back);
            Assert.Contains($"$saved = '{ArmouryCrateScripts.ArmouryCrateWidget}'", back);
            Assert.DoesNotContain(Family, back);
            // A maker without a widget of its own (Legion Go): an empty slot when nothing was remembered.
            Assert.Contains("Remove-ItemProperty", ArmouryCrateScripts.SlotScript(false, widgetInstalled, Family, makersWidget: null));
        }

        [FactOnWindows]
        public void PowerShellAcceptsBothScripts()
        {
            Assert.Equal("", LegionScriptsTests.ParseErrors(Change(enabled: false)));
            Assert.Equal("", LegionScriptsTests.ParseErrors(Change(enabled: true)));
            foreach (bool scarlett in new[] { true, false })
                Assert.Equal("", LegionScriptsTests.ParseErrors(
                    ArmouryCrateScripts.ChangeScript(!scarlett, ArmouryCrateScripts.SlotScript(scarlett, widgetInstalled: true, Family))));
            // Taking the device, with the frame counter's and Enhanced sleep's access (PowerService.SwitchAsync adds it to the others).
            foreach (bool grant in new[] { true, false })
                Assert.Equal("", LegionScriptsTests.ParseErrors(ArmouryCrateScripts.ChangeScript(false,
                    ArmouryCrateScripts.SlotScript(true, widgetInstalled: true, Family),
                    Others + "\n" + Scarlett.Services.Sleep.PowerButtonAccess.HandoffScript("S-1-5-21-1111111111-2222222222-3333333333-1001", grant))));
        }
    }
}
