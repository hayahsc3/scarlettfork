using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;
using R = Scarlett.Services.Devices.HidHideSetupRules;
using S = Scarlett.Services.Devices.HidHideSetupScript;

namespace Scarlett.Tests
{
    public sealed class HidHideSetupScriptTests
    {
        private const string RunId = "0123456789abcdef0123456789abcdef";
        private const string Source = @"C:\Program Files\WindowsApps\Scarlett_1.0.0.0_x64__abc\Assets\HidHide\HidHide_1.5.230_x64.exe";
        private const string Pad = @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&2BE06C40&0&0000";
        private const string PadParent = @"USB\VID_0B05&PID_1B4C&MI_05\7&1A2B3C4D&0&0005";
        private static readonly string[] PadPaths = { Pad, PadParent };
        private static readonly string[] Shell = R.Programs(@"C:\Windows").ToArray();

        private static HidHideRecord Record(string? installed = "1.5.230") =>
            new(PadPaths, Shell, installed, true, true, new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), HidHideChange.SetUp, "Scarlett", false);

        private static HidHideState Ours => new(true, true, PadPaths, Shell);

        private static string SetUp(HidHideSetUpPlan? plan = null, string source = Source, string package = "Scarlett", string[]? pad = null, string[]? programs = null) =>
            S.SetUpScript(RunId, source, package, plan ?? R.SetUpPlan(null, pad ?? PadPaths, programs ?? Shell), pad ?? PadPaths, programs ?? Shell)
            ?? throw new InvalidOperationException("no script");

        private static string Remove(bool inEffect = true) => S.RemoveScript(RunId, R.RemovePlan(Ours, Record()), inEffect) ?? throw new InvalidOperationException("no script");

        private static string[] All => new[] { SetUp(), Remove(), S.CleanupScript };

        [Fact]
        public void TheSetUpPinsTheInstallerAndItsSigner()
        {
            string script = SetUp();
            Assert.Contains("'F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6'", script);
            Assert.Contains("'1F431092EC96A80B41AB5317F53AC02EA6F9B89B'", script);
            Assert.Contains("Get-AuthenticodeSignature -LiteralPath $copy", script);
            Assert.Contains("Get-FileHash -LiteralPath $copy -Algorithm SHA256", script);
            Assert.Contains("@('/quiet', '/norestart')", script);
            Assert.Contains("$exit -ne 0 -and $exit -ne 3010", script);
            Assert.Contains("Join-Path $env:ProgramFiles 'Scarlett\\HidHide'", script);
            Assert.Contains("'*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-32-545:(OI)(CI)RX'", script);
            Assert.Contains("/inheritance:r", script);
        }

        [Fact]
        public void ThePinnedHashIsTheBundledInstaller()
        {
            string folder = Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Assets", "HidHide");
            using var stream = File.OpenRead(Path.Combine(folder, S.InstallerName));
            Assert.Equal(S.InstallerSha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
        }

        [Fact]
        public void OnlyTheCheckedCopyRunsAndOnlyAfterTheCheck()
        {
            string script = SetUp();
            int copy = script.IndexOf("$current = 'copy'", StringComparison.Ordinal);
            int verify = script.IndexOf("$current = 'verify'", StringComparison.Ordinal);
            int install = script.IndexOf("$current = 'install'", StringComparison.Ordinal);
            int run = script.IndexOf("Start-Process -FilePath $copy", StringComparison.Ordinal);
            int tool = script.IndexOf("$current = 'tool'", StringComparison.Ordinal);
            Assert.True(copy > 0 && copy < verify && verify < install && install < run && run < tool);
            // Never the app's own file: it is only copied.
            Assert.DoesNotContain("Start-Process -FilePath $source", script);
        }

        [Fact]
        public void TheSettingsAreReadAgainAndCheckedBeforeAnythingChanges()
        {
            string script = SetUp();
            int read = script.LastIndexOf("$state = ReadState $cli", StringComparison.Ordinal);
            int check = script.IndexOf("CheckShared $state", StringComparison.Ordinal);
            int configure = script.IndexOf("$current = 'configure'", StringComparison.Ordinal);
            int firstCall = script.IndexOf("Apply $cli $option $value", StringComparison.Ordinal);
            Assert.True(read > 0 && read < check && check < configure && configure < firstCall);
            Assert.Contains("throw \"another app's entries are in HidHide's settings", script.Replace("''", "'"));
        }

        [Fact]
        public void TheCallsGoInTheirOrderWithHidingLast()
        {
            string script = SetUp();
            var added = Regex.Matches(script, @"\$calls\.Add\(@\('([^']+)', '((?:[^']|'')*)'\)\)").Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToArray();
            Assert.Equal(new[]
            {
                ("--inv-on", ""), ("--dev-hide", Pad), ("--dev-hide", PadParent),
                ("--app-reg", Shell[0]), ("--app-reg", Shell[1]), ("--cloak-on", ""),
            }, added);
        }

        [Fact]
        public void NoScriptCleansTheProgramListOrListsDwm()
        {
            foreach (var script in All)
            {
                Assert.DoesNotContain("--app-clean", script);
                Assert.DoesNotMatch(@"--app-reg'?,? '[^']*dwm\.exe", script);
            }
            Assert.Contains("'dwm.exe') { throw", SetUp());
        }

        [Fact]
        public void TheCleanUpTaskRunsAtStartUpAsSystem()
        {
            Assert.Equal("ScarlettHidHideCleanup", S.CleanupTask);
            string script = SetUp();
            Assert.Contains("Register-ScheduledTask -TaskName 'ScarlettHidHideCleanup'", script);
            Assert.Contains("New-ScheduledTaskTrigger -AtStartup", script);
            Assert.Contains("$trigger.Delay = 'PT3M'", script);
            Assert.Contains("New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest", script);
            Assert.Contains("Join-Path $folder 'cleanup.ps1'", script);
            Assert.Contains("Register-ScheduledTask -TaskName 'ScarlettHidHideCleanup'", Remove());
            // The task's script goes in whole, quoted.
            Assert.Contains(S.CleanupScript.Replace("'", "''"), script);
        }

        [Fact]
        public void TheCleanUpTakesOutOnlyScarlettsEntriesAndNeverUninstalls()
        {
            string cleanup = S.CleanupScript;
            Assert.Contains("Get-AppxPackage -AllUsers -ErrorAction Stop", cleanup);
            Assert.Contains("if ($change -eq 'Removed')", cleanup);
            Assert.Contains("Unregister-ScheduledTask -TaskName 'ScarlettHidHideCleanup'", cleanup);
            Assert.DoesNotContain("msiexec", cleanup, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("UninstallHidHide", cleanup);
            // It only ever takes out: never hides, lists or turns anything on.
            foreach (var option in new[] { HidHideCall.Hide, HidHideCall.Register, HidHideCall.InverseOn, HidHideCall.CloakOn })
            {
                Assert.DoesNotContain($"@('{option}'", cleanup);
                Assert.DoesNotContain($"Apply $cli '{option}'", cleanup);
            }
            // Package listing that fails, or comes back empty, changes nothing; and the package must be missing twice.
            int list = cleanup.IndexOf("Get-AppxPackage", StringComparison.Ordinal);
            int bail = cleanup.IndexOf("could not be listed", StringComparison.Ordinal);
            int empty = cleanup.IndexOf("if ($all.Count -eq 0)", StringComparison.Ordinal);
            int first = cleanup.IndexOf("if (-not (PackageMissing)) { exit 0 }", StringComparison.Ordinal);
            int wait = cleanup.IndexOf("Start-Sleep -Seconds 60", StringComparison.Ordinal);
            int second = cleanup.IndexOf("if (-not (PackageMissing)) { Log", StringComparison.Ordinal);
            int unhide = cleanup.IndexOf("Apply $cli '--dev-unhide'", StringComparison.Ordinal);
            Assert.True(list > 0 && list < bail && bail < empty && empty < first && first < wait && wait < second && second < unhide);
            // Hiding off only with no device left, inverse mode off only with both lists empty, both after the unhiding.
            int cloakOff = cleanup.IndexOf("Apply $cli '--cloak-off'", StringComparison.Ordinal);
            int inverseOff = cleanup.IndexOf("Apply $cli '--inv-off'", StringComparison.Ordinal);
            Assert.True(unhide < cloakOff && cloakOff < inverseOff);
            Assert.Contains("$turnedOnInverse -and $now.Inverse -eq $true -and @($now.Devices).Count -eq 0 -and @($now.Apps).Count -eq 0", cleanup);
        }

        [Fact]
        public void TheRecordIsWrittenWithTheNamesTheAppReads()
        {
            string script = SetUp();
            foreach (var name in new[] { HidHideRecord.AddedDevicesValue, HidHideRecord.AddedAppsValue, HidHideRecord.InstalledVersionValue,
                HidHideRecord.TurnedOnInverseValue, HidHideRecord.TurnedOnCloakValue, HidHideRecord.ChangedAtValue, HidHideRecord.ChangeValue,
                HidHideRecord.PackageNameValue, HidHideRecord.InstalledAtValue })
                Assert.Contains($"$key.SetValue('{name}'", script);
            Assert.Contains("CreateSubKey('SOFTWARE\\Scarlett\\HidHide')", script);
            Assert.Contains("[DateTime]::UtcNow.ToString('o')", script);
            Assert.Contains("'SetUp', [Microsoft.Win32.RegistryValueKind]::String", script);
            // The clean-up task comes before the record, so a set-up is never recorded without it.
            Assert.True(script.IndexOf("$current = 'cleanup'", StringComparison.Ordinal) < script.IndexOf("$current = 'record'", StringComparison.Ordinal));

            string removal = Remove();
            Assert.Contains("'Removed', [Microsoft.Win32.RegistryValueKind]::String", removal);
            Assert.Contains("$key.SetValue('WasInEffect'", removal);
            Assert.Contains("$wasInEffect = $true", Remove(inEffect: true));
            Assert.Contains("$wasInEffect = $false", Remove(inEffect: false));
        }

        [Fact]
        public void TheRemovalChecksAgainBeforeTurningAnythingOff()
        {
            string removal = Remove();
            Assert.Contains("$needed = $now.Cloak -eq $true -and @($now.Devices).Count -eq 0", removal);
            Assert.Contains("$needed = $now.Inverse -eq $true -and @($now.Devices).Count -eq 0 -and @($now.Apps).Count -eq 0", removal);
            Assert.Contains("$uninstall = $true", removal);
            Assert.Contains("$uninstall = $false", S.RemoveScript(RunId, R.RemovePlan(Ours, Record(installed: null)), true));
            Assert.Contains("'/x', $msi.Key, '/qn', '/norestart'", removal);
            // The removal is recorded before HidHide's uninstaller runs.
            Assert.True(removal.IndexOf("$current = 'record'", StringComparison.Ordinal) < removal.IndexOf("$current = 'uninstall'", StringComparison.Ordinal));
        }

        [Fact]
        public void NothingIsEverHiddenInNormalMode()
        {
            foreach (var script in All)
            {
                // Every change goes through Apply, the one place the tool is run with a change (the set-up and the removal
                // also hold cleanup.ps1, quoted, with its own Apply).
                Assert.Equal(Regex.Matches(script, @"function Apply\(").Count, Regex.Matches(script, @"Cli \$cli \$arguments").Count);
                Assert.DoesNotContain("Cli $cli @('--dev-hide'", script);
                // Apply reads again right before hiding a device and refuses with inverse mode off.
                string apply = script[script.IndexOf("function Apply(", StringComparison.Ordinal)..];
                int read = apply.IndexOf("$before = ReadState $cli", StringComparison.Ordinal);
                int refuse = apply.IndexOf("if ($before.Inverse -ne $true) { throw", StringComparison.Ordinal);
                int run = apply.IndexOf("Cli $cli $arguments", StringComparison.Ordinal);
                Assert.True(read > 0 && read < refuse && refuse < run);
                // Its exit code and a reading afterwards decide whether it took.
                Assert.Contains("if ($result.Code -ne 0) { throw", apply);
                Assert.Contains("elseif ($option -eq '--dev-hide') { $took = @($after.Devices) -contains $value }", apply);
                Assert.Contains("elseif ($option -eq '--dev-unhide') { $took = @($after.Devices) -notcontains $value }", apply);
                Assert.Contains("if (-not $took) { throw", apply);
            }
        }

        [Fact]
        public void TheInstallIsRecordedAtOnceAndNotReadyIsItsOwnStep()
        {
            string script = SetUp();
            int exit = script.IndexOf("$exit -ne 0 -and $exit -ne 3010", StringComparison.Ordinal);
            int recorded = script.IndexOf("$key.SetValue('InstalledAt', $installedAt", StringComparison.Ordinal);
            int notReady = script.IndexOf("$current = 'notready'", StringComparison.Ordinal);
            int rolledBack = script.IndexOf("$current = 'tool'", StringComparison.Ordinal);
            Assert.True(exit > 0 && exit < recorded && recorded < notReady && notReady < rolledBack);
            // Only HidHide that wasn't there at all becomes Scarlett's own.
            Assert.Contains("if (-not $wasInstalled) { $key.SetValue('InstalledVersion'", script);
            Assert.Contains("if ($installedNow -and -not $wasInstalled) { $installedVersion = '1.5.230' }", script);
            // A roll-back is only one when neither the tool nor HidHide's uninstall entry is there.
            Assert.Contains("if (-not (FindCli) -and @(HidHideEntries).Count -eq 0) {", script);
            Assert.Equal("notready", S.StepName((int)HidHideSetupStep.NotReady));
        }

        [Fact]
        public void InstallersAreWaitedOnForTenMinutesAndNeverStopped()
        {
            Assert.Contains("if (-not $process.WaitForExit(600000)) { throw 'the installer did not finish", SetUp());
            Assert.Contains("if (-not $process.WaitForExit(600000)) { throw \"HidHide's uninstaller did not finish", Remove());
            foreach (var script in All)
            {
                Assert.DoesNotContain("-Wait -PassThru", script);
                Assert.DoesNotContain(".Kill(", script);
                Assert.DoesNotContain("Stop-Process", script);
            }
        }

        [Fact]
        public void TheCopyGoesWhetherTheInstallWorkedOrNot()
        {
            string script = SetUp();
            int fail = script.IndexOf("FAILED at the step", StringComparison.Ordinal);
            int cleanUp = script.IndexOf("# The copy is only needed while the installer runs", StringComparison.Ordinal);
            int remove = script.IndexOf("if ($copy) { Remove-Item -LiteralPath $copy -Force", StringComparison.Ordinal);
            Assert.True(fail > 0 && fail < cleanUp && cleanUp < remove);
            // Not removed on the way any more: only in the finally block.
            Assert.Single(Regex.Matches(script, @"Remove-Item -LiteralPath \$copy"));
        }

        [Fact]
        public void EveryRunHoldsTheSameLock()
        {
            foreach (string script in new[] { Remove(), S.CleanupScript })
                Assert.Contains("New-Object System.Threading.Mutex($false, 'Global\\ScarlettHidHideRun')", script);
            Assert.Contains("$scarlettHidHideRun.Code = " + (int)HidHideRemoveStep.Busy, Remove());
        }

        [Fact]
        public void TheUninstallNeverRestartsAndChecksHidHideIsGone()
        {
            string removal = Remove();
            // The Windows Installer entry first; otherwise the entry's own command, always with /norestart.
            Assert.Contains("$_.WindowsInstaller -eq 1 -and $_.Key -match", removal);
            Assert.Contains("if (-not $command) { $command = $entry.UninstallString }", removal);
            Assert.Contains("if ($rest -notmatch '(^|\\s)[/-]norestart(\\s|$)') { $rest = ($rest + ' /norestart').Trim() }", removal);
            // A plain uninstall command runs only when it is msiexec's, made quiet; any other is left to the user.
            Assert.Contains("throw \"HidHide's uninstall command has no quiet form ($command); uninstall it from Windows' Settings\"", removal);
            Assert.Contains("if ($rest -notmatch '(^|\\s)[/-]q[nb]?(\\s|$)') { $rest = ($rest + ' /qn').Trim() }", removal);
            // 0 and 3010 only: 1605 (product unknown) is a failure.
            Assert.Contains("if ($code -ne 0 -and $code -ne 3010) { throw", removal);
            Assert.DoesNotContain("1605, 3010", removal);
            // Afterwards neither the tool nor an uninstall entry may be left.
            Assert.Contains("if (-not $tool -and $left -eq 0) { Log 'HidHide is uninstalled'; return }", removal);
            Assert.Contains("throw \"HidHide is still there after its uninstaller", removal);
            foreach (var script in All)
                Assert.DoesNotMatch(@"(?i)Restart-Computer|shutdown(\.exe)?\s+/r|/forcerestart", script);
        }

        [Fact]
        public void ASetUpAgainUnhidesOldPadPathsOnlyAfterTheNewOnesAreHidden()
        {
            const string OldPad = @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&11111111&0&0000";
            var record = new HidHideRecord(new[] { OldPad }, Shell, null, true, true, new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), HidHideChange.SetUp, "Scarlett", false);
            var plan = R.SetUpPlan(new HidHideState(true, true, new[] { OldPad }, Shell), PadPaths, Shell, record);
            string script = SetUp(plan);
            Assert.Contains($"$staleDevices = @('{OldPad}')", script);
            Assert.Contains("-or ($staleDevices -contains $device)", script);
            Assert.Contains("if ($padPaths -contains $value) { throw", script);
            Assert.Contains("old controller paths are still hidden", script);
            // An unhide before a hide, or of one of the controller's own paths, isn't run.
            var calls = plan.Calls.ToList();
            var early = calls.Where(c => c.Option == HidHideCall.Unhide).Concat(calls.Where(c => c.Option != HidHideCall.Unhide)).ToArray();
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan with { Calls = early }, PadPaths, Shell));
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan with { Calls = calls.Append(new HidHideCall(HidHideCall.Unhide, Pad)).ToArray() }, PadPaths, Shell));
        }

        [Fact]
        public void HostileInputsAreEscapedOrRefused()
        {
            string odd = @"C:\it's\Windows\explorer.exe";
            Assert.Contains(@"'C:\it''s\Windows\explorer.exe'", SetUp(programs: new[] { odd, Shell[1] }));
            Assert.Contains("'C:\\it\u2019\u2019s\\Windows\\explorer.exe'", SetUp(programs: new[] { "C:\\it\u2019s\\Windows\\explorer.exe", Shell[1] }));
            Assert.Contains(@"$source = 'C:\Scarlett''s\HidHide_1.5.230_x64.exe'", SetUp(source: @"C:\Scarlett's\HidHide_1.5.230_x64.exe"));
            Assert.Contains(@"'HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&O''Brien'", SetUp(pad: new[] { @"HID\VID_0B05&PID_1B4C&MI_05&IG_00\8&O'Brien" }));

            var plan = R.SetUpPlan(null, PadPaths, Shell);
            Assert.Null(S.SetUpScript("not a run id", Source, "Scarlett", plan, PadPaths, Shell));
            // As long as a run's id, or made of the right letters, isn't enough: it goes into the script.
            foreach (var id in new[] { "'; Remove-Item C:\\ -Recurse;   #", RunId[..31], RunId + "0", "" })
                Assert.Null(S.SetUpScript(id, Source, "Scarlett", plan, PadPaths, Shell));
            foreach (var source in new[] { @"5:\Scarlett\HidHide_1.5.230_x64.exe", @"C:Scarlett\HidHide_1.5.230_x64.exe", "C:", @"C" })
                Assert.Null(S.SetUpScript(RunId, source, "Scarlett", plan, PadPaths, Shell));
            Assert.Null(S.SetUpScript(RunId, @"Assets\HidHide\HidHide_1.5.230_x64.exe", "Scarlett", plan, PadPaths, Shell));
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett'; Remove-Item C:\\ #", plan, PadPaths, Shell));
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan, Array.Empty<string>(), Shell));
            foreach (var device in new[] { "--app-clean", "HID\\x\"; evil", "HID\\x\nevil", "", "NoBackslash" })
                Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", R.SetUpPlan(null, new[] { device }, Shell), new[] { device }, Shell));
            foreach (var program in new[] { @"C:\Windows\System32\dwm.exe", @"explorer.exe", "C:\\Windows\\expl\"orer.exe" })
                Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan, PadPaths, new[] { program, Shell[1] }));
            // A plan with a step that isn't a set-up step, or hiding not last, isn't run.
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan with { Calls = plan.Calls.Append(new HidHideCall("--app-clean", null)).ToArray() }, PadPaths, Shell));
            Assert.Null(S.SetUpScript(RunId, Source, "Scarlett", plan with { Calls = plan.Calls.Reverse().ToArray() }, PadPaths, Shell));
            Assert.Null(S.RemoveScript(RunId, new HidHideRemovePlan(new[] { new HidHideCall(HidHideCall.Hide, Pad) }, false), true));
            Assert.Null(S.RemoveScript("x", new HidHideRemovePlan(Array.Empty<HidHideCall>(), false), true));
            // An empty package name (not packaged) is allowed: the clean-up task then checks nothing.
            Assert.Contains("$packageName = ''", SetUp(package: ""));
        }

        [Fact]
        public void StepNamesForTheLog()
        {
            Assert.Equal("done", S.StepName(0));
            Assert.Equal("inuse", S.StepName((int)HidHideSetupStep.InUse));
            Assert.Equal("verify", S.StepName((int)HidHideSetupStep.Verify));
            Assert.Equal("uninstall", S.StepName((int)HidHideRemoveStep.Uninstall));
            Assert.Equal("exit 1", S.StepName(1));
            Assert.Equal("none", S.StepName(null));
            string setUp = SetUp(), removal = Remove();
            foreach (var step in Enum.GetValues<HidHideSetupStep>().Where(s => s is not (HidHideSetupStep.Done or HidHideSetupStep.Unexpected)))
                Assert.Contains($"'{S.Name(step)}' = {(int)step}", setUp);
            foreach (var step in Enum.GetValues<HidHideRemoveStep>().Where(s => s is not (HidHideRemoveStep.Done or HidHideRemoveStep.Unexpected)))
                Assert.Contains($"'{S.Name(step)}' = {(int)step}", removal);
            foreach (Match used in Regex.Matches(setUp, @"\$current = '([a-z]+)'"))
                Assert.True(Enum.TryParse<HidHideSetupStep>(used.Groups[1].Value, ignoreCase: true, out _), used.Value);
            foreach (Match used in Regex.Matches(removal, @"\$current = '([a-z]+)'"))
                Assert.True(Enum.TryParse<HidHideRemoveStep>(used.Groups[1].Value, ignoreCase: true, out _), used.Value);
        }

        [Fact]
        public void EachScriptEndsWithItsCode()
        {
            Assert.EndsWith("exit $scarlettHidHideRun.Code", SetUp().TrimEnd());
            Assert.EndsWith("exit $scarlettHidHideRun.Code", Remove().TrimEnd());
            Assert.Contains($"Log \"run $runId", SetUp());
            Assert.Contains($"$runId = '{RunId}'", Remove());
        }

        [Fact]
        public void TheScriptsAreAscii()
        {
            // cleanup.ps1 is written without a byte order mark, which PowerShell 5.1 reads as the system code page.
            foreach (var script in All)
                Assert.True(script.All(c => c < 128), "ASCII only");
        }

        [FactOnWindows]
        public void PowerShellAcceptsEveryScript()
        {
            foreach (var script in All)
                Assert.Equal("", LegionScriptsTests.ParseErrors(script));
        }
    }
}
