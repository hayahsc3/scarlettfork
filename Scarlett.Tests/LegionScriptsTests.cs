using Scarlett.Services.Power;
using System;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The scripts Scarlett runs as administrator on a Legion Go. Nobody can try them on a device here, so at least
    /// Windows PowerShell must accept every one of them, and the helper must refuse anything outside its fixed requests.
    /// </summary>
    public sealed class LegionScriptsTests
    {
        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        private const string HelperPath = @"C:\Program Files\Scarlett\legion-power.ps1";
        private const string Slot = "if ($true) { Set-ItemProperty 'HKLM:\\SOFTWARE\\Example' Name 'value' }";
        private static readonly int[] GoSFloor = { 25, 27, 32, 36, 41, 45, 51, 55, 59, 64 };

        private static string Helper => LegionScripts.HelperScript(new LegionScripts.HelperSettings(
            Scarlett.Services.Devices.LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 30, null));
        private static string GoSHelper => LegionScripts.HelperScript(new LegionScripts.HelperSettings(
            Scarlett.Services.Devices.LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 33, GoSFloor));
        private static string Change(bool enabled) => LegionScripts.ChangeScript(enabled, @"HANDHELD\O'Brien", HelperPath, Helper, Slot);

        [Fact]
        public void HelperStartsWithItsProtocolVersion()
        {
            string first = Helper.Split('\n')[0];
            Assert.Equal(Scarlett.Services.Devices.LegionHelperProtocol.Version, Scarlett.Services.Devices.LegionHelperProtocol.VersionOf(first));
        }

        [Fact]
        public void HelperKeepsLimitsInsideTheModelsRange()
        {
            Assert.Contains("$minWatts = 7", Helper);
            Assert.Contains("$lowestWatts = 7", Helper); // no lower lowest unless the model has one
            Assert.Contains("$maxWatts = 30", Helper);
            Assert.Contains("Check ([int]$words[1] -ge $lowestWatts -and [int]$words[1] -le $maxWatts)", Helper);
            Assert.Contains("$words[1] -match '^\\d{1,2}$'", Helper);
            Assert.Contains("$IdSpl = [uint32]0x0102FF00", Helper);
            Assert.Contains("$IdSppt = [uint32]0x0101FF00", Helper);
            Assert.Contains("$IdFppt = [uint32]0x0103FF00", Helper);
            Assert.DoesNotContain("0x0106FF00", Helper); // cross-loading is left to the firmware
            Assert.Contains("if ($before -ne $Custom) { Set-Mode $Custom }", Helper); // Custom mode first: other modes ignore written limits
        }

        [Fact]
        public void HelperCarriesTheModelsLowest()
        {
            string go2 = LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                Scarlett.Services.Devices.LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 35, null, LowestWatts: 5));
            Assert.Contains("$minWatts = 7", go2);
            Assert.Contains("$lowestWatts = 5", go2);
            Assert.Contains("Check ([int]$words[1] -ge $lowestWatts -and [int]$words[1] -le $maxWatts)", go2);
            // As LegionModel.Clamp: only the firmware's own range opens limits below the standard lowest.
            Assert.Contains("if ([int]$row.MinValue -lt $minWatts) { $low = [Math]::Max($lowestWatts, [int]$row.MinValue) }", go2);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(8)] // above the standard lowest
        public void HelperRefusesALowestOutsideTheRange(int lowest) =>
            Assert.Throws<ArgumentException>(() => LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                Scarlett.Services.Devices.LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 35, null, LowestWatts: lowest)));

        // ── Limits that boost ───────────────────────────────────────────

        private static string Go2Helper => LegionScripts.HelperScript(new LegionScripts.HelperSettings(
            Scarlett.Services.Devices.LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 35, null, LowestWatts: 5, MaxSlow: 37, MaxFast: 45));

        [Fact]
        public void HelperTakesABoostOnlyInOrderAndInsideTheModelsMost()
        {
            Assert.Contains("$maxSlow = 37", Go2Helper);
            Assert.Contains("$maxFast = 45", Go2Helper);
            Assert.Contains("Check ([int]$words[2] -ge [int]$words[1] -and [int]$words[2] -le $maxSlow)", Go2Helper);
            Assert.Contains("Check ([int]$words[3] -ge [int]$words[2] -and [int]$words[3] -le $maxFast)", Go2Helper);
            // A model without any: nothing above its highest limit.
            Assert.Contains("$maxSlow = 30", Helper);
            Assert.Contains("$maxFast = 30", Helper);
        }

        /// <summary>The helper's own limit functions, with a Go 2's firmware table and stand-ins that keep what is written.</summary>
        private static string RunLimits(string calls, string sppt = "@{ MinValue = 5; MaxValue = 37 }")
        {
            string helper = Go2Helper.Replace("\r\n", "\n");
            var settings = System.Linq.Enumerable.Where(helper.Split('\n'), line => System.Text.RegularExpressions.Regex.IsMatch(line,
                @"^\$(minWatts|lowestWatts|maxWatts|maxSlow|maxFast|IdSpl|IdSppt|IdFppt|Custom) = "));
            int from = helper.IndexOf("function Fit(", StringComparison.Ordinal), to = helper.IndexOf("# GoPilot's Fan_Set_Table layout", StringComparison.Ordinal);
            Assert.True(from > 0 && to > from);
            string stubs = $$"""
                $global:mode = [uint32]255
                $global:order = @()
                $global:values = @{ [uint32]0x0102FF00 = [uint32]7; [uint32]0x0101FF00 = [uint32]7; [uint32]0x0103FF00 = [uint32]7 }
                $global:rows = @{ [uint32]0x0102FF00 = @{ MinValue = 5; MaxValue = 35 }; [uint32]0x0101FF00 = {{sppt}}; [uint32]0x0103FF00 = @{ MinValue = 5; MaxValue = 45 } }
                function Get-Mode { $global:mode }
                function Set-Mode([uint32]$mode) { $global:mode = $mode }
                function Get-Feature([uint32]$id) { $global:values[$id] }
                function Set-Feature([uint32]$id, [uint32]$value) { $global:values[$id] = $value; $global:order += "$value" }
                function Read-Caps { $global:rows }
                """;
            string root = Path.GetFullPath(Directory.CreateTempSubdirectory("scarlett-limits-").FullName);
            try
            {
                var (code, output) = HarmlessScript.Run(root, string.Join("\n", settings) + "\n" + helper[from..to] + "\n" + calls, stubs);
                Assert.True(code == 0, output);
                return output.Replace("\r\n", "\n").Trim();
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        [FactOnWindows]
        public void TheHelperWritesThreeLimitsHighestFirstWhenRaising() =>
            Assert.Equal("ok limits asked 12 was 255 spl 12 sppt 21 fppt 26\n26 21 12", RunLimits("Set-Limits 12 21 26\n\"$order\""));

        [FactOnWindows]
        public void ALevelLimitIsStillWrittenLowestFirstWhenLowering()
        {
            Assert.Equal("ok watts asked 12 was 255 spl 12 sppt 12 fppt 12\n12 12 12", RunLimits("Set-Watts 12\n\"$order\""));
            // The boosts go up at the same steady limit: the fast one first, so the slow one is never above it.
            Assert.EndsWith("20 15 7", RunLimits("$null = Set-Limits 7 15 20\n\"$order\""));
            Assert.EndsWith("7 7 7", RunLimits("$null = Set-Limits 7 15 20\n$global:order = @()\n$null = Set-Watts 7\n\"$global:order\""));
        }

        [FactOnWindows]
        public void TheHelperKeepsABoostInsideTheFirmwaresRangeAndLeavesItOutWithoutOne()
        {
            Assert.StartsWith("ok limits asked 20 was 255 spl 20 sppt 25 fppt 35", RunLimits("Set-Limits 20 32 35", sppt: "@{ MinValue = 5; MaxValue = 25 }"));
            Assert.StartsWith("ok limits asked 20 was 255 spl 20 sppt 20 fppt 35", RunLimits("Set-Limits 20 32 35", sppt: "$null"));
        }

        [FactOnWindows]
        public void ABoostIsTakenOffOnceScarlettIsGone()
        {
            const string Now = "\n\"$mode $($values[$IdSpl]) $($values[$IdSppt]) $($values[$IdFppt]) left $levelLater\"";
            // Written limits, and a level in Lenovo's Quiet mode: both end level in Custom mode.
            Assert.Equal("255 12 12 12 left 0", RunLimits("$null = Set-Limits 12 21 26\nTake-BoostOff" + Now));
            Assert.Equal("255 7 7 7 left 0", RunLimits("$levelLater = 7\n$levelMode = [uint32]1\nSet-Mode 1\nTake-BoostOff" + Now));
            // Put in another mode since, by Legion Space or the player: left alone.
            Assert.Equal("2 12 21 26 left 0", RunLimits("$null = Set-Limits 12 21 26\nSet-Mode 2\nTake-BoostOff" + Now));
            // A limit without boost leaves nothing to take off.
            Assert.EndsWith("left 0", RunLimits("$null = Set-Limits 12 21 26\n$null = Set-Watts 12" + Now));
        }

        [Fact]
        public void HelperTakesABoostOffAfterItsClientLeft()
        {
            Assert.Contains("if ($levelLater -gt 0 -and ([DateTime]::UtcNow - $idleSince).TotalSeconds -ge 10) { Take-BoostOff }", Helper);
            // Before the helper ends by itself, and after a dropped connection has had time to come back.
            Assert.InRange(Scarlett.Services.Devices.LegionHelperProtocol.LevelAfterSeconds, 8, Scarlett.Services.Devices.LegionHelperProtocol.IdleSeconds / 2);
        }

        [Fact]
        public void HelperTakesOnlyItsOwnRequests()
        {
            Assert.Contains("switch -CaseSensitive -Exact ($words[0])", Helper);
            Assert.Contains("default { throw 'bad request' }", Helper);
            Assert.Contains("$words[1] -match '^[123]$'", Helper); // Lenovo's own modes only; Custom is "watts"
            Assert.DoesNotContain("Invoke-Expression", Helper);
            Assert.DoesNotContain("iex ", Helper);
            Assert.DoesNotContain("[scriptblock]", Helper);
        }

        [Fact]
        public void FanTablesOnlyWhereTheScaleIsKnown()
        {
            Assert.Contains("$fanFloor = @()", Helper);
            Assert.Contains("$fanFloor = @(25,27,32,36,41,45,51,55,59,64)", GoSHelper);
            Assert.Contains("'^\\d{1,3}(,\\d{1,3}){9}$'", GoSHelper);
            Assert.Contains("Check ($speeds[$i] -ge $fanFloor[$i] -and $speeds[$i] -le 100)", GoSHelper);
            Assert.Contains("if ($fanFloor.Count -ne 10) { throw 'fan tables are not written on this model' }", Helper);
        }

        [Fact]
        public void PipeAdmitsOnlyTheUserAndAdministrators()
        {
            Assert.Contains($"$userSid = '{Sid}'", Helper);
            Assert.Contains("$security.AddAccessRule((Rule 'S-1-5-2' 'FullControl' 'Deny'))", Helper);
            Assert.Contains("$security.AddAccessRule((Rule $userSid 'ReadWrite, Synchronize' 'Allow'))", Helper);
            Assert.Contains("$security.SetOwner((New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')))", Helper);
            Assert.Contains("NamedPipeServerStream($pipeName, [System.IO.Pipes.PipeDirection]::InOut, 1,", Helper);
            Assert.DoesNotContain("S-1-1-0", Helper); // never Everyone
        }

        [Theory]
        [InlineData("S-1-1-0")]
        [InlineData("S-1-5-32-544")]
        [InlineData("S-1-5-21-1'; Remove-Item C:\\")]
        public void HelperRefusesAnythingButAUserSid(string sid)
        {
            Assert.False(LegionScripts.ValidSid(sid));
            Assert.Throws<ArgumentException>(() => LegionScripts.HelperScript(new LegionScripts.HelperSettings("ScarlettLegionHelper", sid, 7, 30, null)));
        }

        [Fact]
        public void HelperRefusesAPipeNameThatIsntPlain() =>
            Assert.Throws<ArgumentException>(() => LegionScripts.HelperScript(new LegionScripts.HelperSettings("a'b", Sid, 7, 30, null)));

        [Fact]
        public void HelperRaisesItsOwnPriority()
        {
            int raise = Helper.IndexOf("[System.Diagnostics.Process]::GetCurrentProcess().PriorityClass = [System.Diagnostics.ProcessPriorityClass]::AboveNormal", StringComparison.Ordinal);
            int firmware = Helper.IndexOf("Get-WmiObject", StringComparison.Ordinal);
            Assert.True(raise > 0 && raise < firmware, $"raise {raise}, firmware {firmware}");
            Assert.Contains("try { [System.Diagnostics.Process]::GetCurrentProcess().PriorityClass", Helper); // never fails the start
        }

        [Fact]
        public void HelperKeepsItsFirmwareObjectsAndFetchesOneAgainWhenItFails()
        {
            Assert.Contains("$objects = @{}", Helper);
            Assert.Contains("if ($o) { $script:objects[$class] = $o }", Helper);
            // Fetched in one place only (Lenovo), and only through Firmware once the helper runs.
            const string Fetch = "Get-WmiObject -Namespace root\\WMI -Class $class";
            Assert.True(Helper.Contains(Fetch) && Helper.IndexOf(Fetch, StringComparison.Ordinal) == Helper.LastIndexOf(Fetch, StringComparison.Ordinal));
            Assert.DoesNotContain("$other.", Helper);
            Assert.DoesNotContain("$zone.", Helper);
            Assert.DoesNotContain("$fan.", Helper);
            Assert.Contains("catch { Forget $OtherClass; [uint32]((Firmware $OtherClass).GetFeatureValue($id).value) }", Helper);
            Assert.Contains("catch { Forget $OtherClass; $null = (Firmware $OtherClass).SetFeatureValue($id, $value) }", Helper);
            Assert.Contains("catch { Forget $ZoneClass; [uint32]((Firmware $ZoneClass).GetSmartFanMode().Data) }", Helper);
            Assert.Contains("catch { Forget $ZoneClass; $null = (Firmware $ZoneClass).SetSmartFanMode($mode) }", Helper);
            // The fan table: fetched once again on failure, and on a second refusal sent zero-padded to 64 bytes (the Go 2's
            // firmware takes only that), padded from then on.
            Assert.Contains("if ($script:fanPad) { try { Send-FanTable $padded } catch { Forget $FanClass; Send-FanTable $padded }; return }", Helper);
            Assert.Contains("try { Send-FanTable $table } catch {", Helper);
            Assert.Contains("Forget $FanClass", Helper);
            Assert.Contains("try { Send-FanTable $table } catch { Send-FanTable $padded; $script:fanPad = $true }", Helper);
            Assert.Contains("$padded = [byte[]]($table + (New-Object byte[] (64 - $table.Length)))", Helper);
            // Optional readings are not tried twice: a feature the model lacks would cost a fetch on every poll.
            Assert.Contains("function Try-Feature([uint32]$id) { try { [string][uint32]((Firmware $OtherClass).GetFeatureValue($id).value) } catch { '-' } }", Helper);
            Assert.Contains("if (-not $objects[$ZoneClass] -or -not $objects[$OtherClass]) { exit 3 }", Helper);
        }

        [Fact]
        public void HelperAnswersAsBefore()
        {
            // Scarlett parses these: their words must not change.
            Assert.Contains("\"ok state mode $(Get-Mode) spl $(Get-Feature $IdSpl) sppt $(Get-Feature $IdSppt) fppt $(Get-Feature $IdFppt) full $(Try-Feature $FullFan)\"", Helper);
            Assert.Contains("\"ok watts asked $watts was $before spl $(Get-Feature $IdSpl) sppt $(Get-Feature $IdSppt) fppt $(Get-Feature $IdFppt)\"", Helper);
            Assert.Contains("\"ok sensors apu $(Try-Feature $ApuTemp) fan $(Try-Feature $FanSpeed)\"", Helper);
        }

        [Fact]
        public void HelperSwitchesOnlyThePowerButtonLight()
        {
            Assert.Contains("$LightClass = 'LENOVO_LIGHTING_METHOD'", Helper);
            Assert.Contains("$PowerLightId = [byte]3", Helper);
            Assert.Contains("Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^[01]$'))", Helper);
            // The brightness is written back as read; only the state is Scarlett's.
            Assert.Contains("Set-Light $light[0] ([uint32]$words[1])", Helper);
            Assert.Contains("if (-not $f) { throw 'no lighting interface' }", Helper);
            // The words LegionLight reads, the same as LegionDirect's.
            Assert.Contains("\"ok light power $($light[1])\"", Helper);
            Assert.Contains("\"ok light power $now was $($light[1])\"", Helper);
        }

        [Fact]
        public void HelperEndsByItself()
        {
            Assert.Contains("$idleSeconds = 60", Helper);
            Assert.Contains("(Get-Item -LiteralPath $self).LastWriteTimeUtc -ne $stamp", Helper);
            Assert.Contains("'quit' { Check ($n -eq 1); $script:quit = $true; 'ok quit' }", Helper);
        }

        [Fact]
        public void HelperPassesOnModeChangesAndResume()
        {
            Assert.Contains("SELECT * FROM LENOVO_GAMEZONE_THERMAL_MODE_EVENT", Helper);
            Assert.Contains("\"event mode $([uint32]$e.SourceEventArgs.NewEvent.mode)\"", Helper);
            Assert.Contains("'event resume'", Helper);
        }

        [Fact]
        public void QuotesNamesWithApostrophes() => Assert.Contains(@"-UserId 'HANDHELD\O''Brien'", Change(enabled: false));

        [Fact]
        public void TakingOverInstallsTheHelperAndHandingBackRemovesIt()
        {
            Assert.Contains("Register-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: false));
            Assert.Contains("-RunLevel Highest", Change(enabled: false));
            Assert.Contains("$enable = $false", Change(enabled: false));
            Assert.Contains("$enable = $true", Change(enabled: true));
            Assert.Contains("Unregister-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: true));
            // The helper stays running: no time limit, and a start while it runs is ignored.
            Assert.Contains("-MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero)", Change(enabled: false));
            // Normal task priority (the default, 7, is below normal for CPU, I/O and memory: a game at 7 W starved it).
            Assert.Contains("New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 4", Change(enabled: false));
            // The running helper is stopped first either way.
            Assert.Contains("Stop-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: false));
            Assert.Contains("Stop-ScheduledTask -TaskName 'ScarlettLegionPower'", Change(enabled: true));
        }

        [Fact]
        public void HandingBackTurnsFullFanSpeedOffOnlyWhenScarlettTurnedItOn()
        {
            // The helper itself (written out by the handoff) has its own full-speed request, so look for the handoff's line.
            const string fanOff = "LENOVO_OTHER_METHOD | Select-Object -First 1).SetFeatureValue([uint32]0x04020000, [uint32]0)";
            Assert.DoesNotContain(fanOff, Change(enabled: true));
            Assert.Contains(fanOff, LegionScripts.ChangeScript(true, "user", HelperPath, Helper, Slot, fullFanOff: true));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NothingWaitsOnLegionSpaceWithoutADeadline(bool enabled)
        {
            string script = Change(enabled);
            // As for Armoury Crate (ServiceScripts): Stop-Service and Start-Service wait on the service itself.
            Assert.DoesNotContain("Stop-Service", script);
            Assert.DoesNotContain("Start-Service", script);
            Assert.DoesNotContain("WaitForStatus", script);
            Assert.DoesNotContain("-Wait", script);
            Assert.Contains("Join-Path $env:SystemRoot 'System32\\sc.exe'", script);
            Assert.Contains("Start-Process -FilePath $sc -ArgumentList $verb, $name -WindowStyle Hidden", script);
            Assert.Contains("[DateTime]::UtcNow -lt $deadline", script);
            Assert.Contains("@('DAService')", script);
            Assert.Contains("'LegionSpace','LSDaemon','LegionGoQuickSettings','LegionSettingMenu'", script);
        }

        [Fact]
        public void TakingOverStopsLegionSpaceWithinSecondsThenInstallsTheHelper()
        {
            string off = Change(enabled: false);
            int read = off.IndexOf("Get-CimInstance Win32_Service", StringComparison.Ordinal);
            int disable = off.IndexOf("-StartupType Disabled", StringComparison.Ordinal);
            int stop = off.IndexOf("Send-Control 'stop'", StringComparison.Ordinal);
            int grace = off.IndexOf("$null = Wait-Until { @(Services-Not 'Stopped').Count -eq 0 } 5", StringComparison.Ordinal);
            int end = off.IndexOf("@(Leftovers) | Stop-Process -Force", StringComparison.Ordinal);
            int gone = off.IndexOf("$null = Wait-Until { @(Leftovers).Count -eq 0 } 5", StringComparison.Ordinal);
            int helper = off.IndexOf("Set-Content -LiteralPath $helper", StringComparison.Ordinal);
            int task = off.IndexOf("Register-ScheduledTask -TaskName 'ScarlettLegionPower'", StringComparison.Ordinal);
            int slot = off.IndexOf(Slot, StringComparison.Ordinal);
            Assert.True(read > 0 && read < disable && disable < stop && stop < grace && grace < end && end < gone
                && gone < helper && helper < task && task < slot,
                $"read {read}, disable {disable}, stop {stop}, grace {grace}, end {end}, gone {gone}, helper {helper}, task {task}, slot {slot}");
            Assert.Contains("-ne 'svchost'", off);
            Assert.Contains("$now.ProcessName -eq $recorded.Name", off);
        }

        [Fact]
        public void HandingBackGivesUpAfterADeadlineAndRollsBack()
        {
            string on = Change(enabled: true);
            int start = on.IndexOf("if (-not (Wait-Until { @(Services-Not 'Running').Count -eq 0 } 15)) { throw 'Legion Space did not start' }", StringComparison.Ordinal);
            int unregister = on.IndexOf("Unregister-ScheduledTask -TaskName 'ScarlettLegionPower'", StringComparison.Ordinal);
            // The helper is removed only once Legion Space runs again: otherwise the rollback leaves Scarlett working.
            Assert.True(on.IndexOf("Send-Control 'start' $service.Name", StringComparison.Ordinal) < start && start > 0 && start < unregister);
            int catchAt = on.IndexOf("} catch {", unregister, StringComparison.Ordinal);
            Assert.True(catchAt > 0);
            Assert.Contains("Send-Control $(if ($service.WasRunning) { 'start' } else { 'stop' }) $service.Name", on[catchAt..]);
            Assert.Contains("exit 1", on[catchAt..]);
        }

        [FactOnWindows]
        public void PowerShellAcceptsEveryScript()
        {
            foreach (var script in new[] { Helper, GoSHelper, Change(enabled: false), Change(enabled: true),
                Go2Helper, LegionScripts.ChangeScript(true, "user", HelperPath, "", Slot, fullFanOff: true),
                // Taking the device with the frame counter's access (PowerService.SwitchAsync passes it as the others).
                LegionScripts.ChangeScript(false, @"HANDHELD\O'Brien", HelperPath, Helper, Slot,
                    Scarlett.Services.Sleep.PowerButtonAccess.HandoffScript("S-1-5-21-1111111111-2222222222-3333333333-1001", grant: false)) })
                Assert.Equal("", ParseErrors(script));
        }

        [FactOnWindows]
        public void TheInstalledHelperIsTheHelperScript()
        {
            // Run only the part of the handoff that writes the helper file, pointed at a temporary folder, which it can't leave.
            string root = Path.GetFullPath(Directory.CreateTempSubdirectory("scarlett-legion-").FullName), target = Path.Combine(root, "Program Files", "Scarlett", "legion-power.ps1");
            try
            {
                string script = LegionScripts.ChangeScript(false, "user", target, Helper, Slot);
                int from = script.IndexOf("New-Item -ItemType Directory", StringComparison.Ordinal);
                int to = script.IndexOf("# conhost --headless", StringComparison.Ordinal);
                Assert.True(from > 0 && to > from);
                var (code, output) = HarmlessScript.Run(root, "$helper = '" + target.Replace("'", "''") + "'\n" + script[from..to]);
                Assert.True(code == 0 && File.Exists(target), $"exit code {code}: {output}");
                Assert.Equal(Normalize(Helper), Normalize(File.ReadAllText(target)));
                Assert.Equal("", ParseErrors(File.ReadAllText(target)));
            }
            finally { Directory.Delete(root, recursive: true); }
        }

        private static string Normalize(string text) => text.Replace("\r\n", "\n").Trim('\uFEFF', '\n', ' ');

        internal static string ParseErrors(string script) => HarmlessScript.ParseErrors(script);
    }
}
