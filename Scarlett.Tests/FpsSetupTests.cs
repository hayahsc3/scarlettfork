using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The frame counter's one-time setup: the script run as administrator, and what its end means. In 0.2.0 the script
    /// ignored its own errors and always exited 0, so a setup that did nothing was reported as done.
    /// </summary>
    public sealed class FpsSetupTests
    {
        private const string Player = "S-1-5-21-1004336348-1177238915-682003330-1001";

        [Fact]
        public void TheScriptAddsThePlayerByIdentifierNotTheElevatedAccount()
        {
            string script = PowerButtonAccess.SetupScript(Player, grant: false);
            Assert.Contains($"$player = '{Player}'", script);
            Assert.Contains("Add-LocalGroupMember -SID 'S-1-5-32-559' -Member $player", script);
            // Nothing in the script reads who it runs as: the elevated session may be another administrator's.
            Assert.DoesNotContain("$env:USERNAME", script);
            Assert.DoesNotContain("$env:USERDOMAIN", script);
            Assert.DoesNotContain("WindowsIdentity", script);
            Assert.DoesNotContain("whoami", script);
        }

        [Fact]
        public void TheScriptReportsWhetherItWorked()
        {
            string script = PowerButtonAccess.SetupScript(Player, grant: false);
            // No error is swallowed into a success any more.
            Assert.DoesNotContain("SilentlyContinue; exit 0", script);
            Assert.Contains("$ErrorActionPreference = 'Stop'", script);
            // An account already in the group is left as it is; the end is decided by reading the group again.
            int check = script.IndexOf("if (-not (Test-Member))", StringComparison.Ordinal);
            int add = script.IndexOf("Add-LocalGroupMember", StringComparison.Ordinal);
            int verify = script.IndexOf("$memberNow = Test-Member", StringComparison.Ordinal);
            int done = script.IndexOf($"if ($memberOk -and $grantOk) {{ exit {FpsSetup.MemberExit} }}", StringComparison.Ordinal);
            int fail = script.IndexOf($"exit {FpsSetup.NotMemberExit}", StringComparison.Ordinal);
            Assert.True(check > 0 && check < add && add < verify && verify < done && done < fail, $"check {check}, add {add}, verify {verify}, done {done}, fail {fail}");
            Assert.NotEqual(FpsSetup.MemberExit, FpsSetup.NotMemberExit);
            // The group is found by its identifier, never by its English name.
            Assert.DoesNotContain("'Performance Log Users'", script);
        }

        [Theory]
        [InlineData("")]
        [InlineData("husse")]
        [InlineData("S-1-5-21-1'; Remove-Item C:\\ -Recurse; '")]
        [InlineData("DESKTOP\\player")]
        public void OnlyAnIdentifierGoesIntoTheScript(string notASid)
        {
            Assert.False(FpsSetup.IsSid(notASid));
            Assert.Throws<ArgumentException>(() => FpsSetup.MemberFragment(notASid));
            Assert.Throws<ArgumentException>(() => PowerButtonAccess.SetupScript(notASid, grant: true));
        }

        [Theory]
        [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001")]
        [InlineData("S-1-12-1-1234567890-1234567890-1234567890-1234567890")] // a Microsoft Entra account
        public void AccountIdentifiersAreAccepted(string sid) => Assert.True(FpsSetup.IsSid(sid));

        [Fact]
        public void ADeclinedPromptIsNotAFailure()
        {
            Assert.Equal(FpsSetupResult.Declined, FpsSetup.Result(FpsSetup.PromptDeclined, null, mayTrace: false));
            Assert.Equal(FpsSetupResult.Failed, FpsSetup.Result(2, null, mayTrace: false)); // PowerShell missing, say
            Assert.Equal(FpsSetupResult.Failed, FpsSetup.Result(-1, null, mayTrace: false));
        }

        [Theory]
        // The app's probe of the trace decides first, whatever the script says.
        [InlineData(0, true, null, FpsSetupResult.Ready)]
        [InlineData(5, true, false, FpsSetupResult.Ready)]
        [InlineData(1, true, null, FpsSetupResult.Ready)]
        // Still refused: the group means a sign-out finishes it.
        [InlineData(0, false, null, FpsSetupResult.NeedsSignOut)]
        [InlineData(0, false, true, FpsSetupResult.NeedsSignOut)]
        [InlineData(0, false, false, FpsSetupResult.Failed)] // the app's own reading of the group wins over the script's word
        [InlineData(4, false, null, FpsSetupResult.NeedsSignOut)] // only Enhanced sleep's permission failed
        [InlineData(4, false, false, FpsSetupResult.Failed)]
        [InlineData(3, false, null, FpsSetupResult.Failed)]
        [InlineData(5, false, null, FpsSetupResult.Failed)]
        [InlineData(3, false, true, FpsSetupResult.NeedsSignOut)] // in the group already, from an earlier setup
        [InlineData(1, false, null, FpsSetupResult.Failed)] // a terminating error in the script
        public void TheProbeThenTheGroupDecide(int exitCode, bool mayTrace, bool? memberNow, FpsSetupResult expected) =>
            Assert.Equal(expected, FpsSetup.Result(null, exitCode, mayTrace, memberNow));

        [Fact]
        public void ADeclinedPromptStaysDeclinedEvenIfTheTraceWorks() =>
            Assert.Equal(FpsSetupResult.Declined, FpsSetup.Result(FpsSetup.PromptDeclined, null, mayTrace: true));

        [Theory]
        [InlineData(true, null, false, "ok")]
        [InlineData(true, false, false, "ok")]
        [InlineData(true, true, true, "ok")]
        [InlineData(false, true, false, "signin")]
        [InlineData(false, false, true, "setup")] // set up in 0.2.0 by a script that didn't work: offered again
        [InlineData(false, false, false, "setup")]
        [InlineData(false, null, true, "signin")] // the group can't be read: the last setup's word
        [InlineData(false, null, false, "setup")]
        public void StatusFollowsTheTraceThenTheGroup(bool mayTrace, bool? member, bool setupDone, string expected) =>
            Assert.Equal(expected, FpsSetup.Status(mayTrace, member, setupDone));

        // ── The trace rules ───────────────────────────────────────────────

        private static int Index(string script, string text)
        {
            int at = script.IndexOf(text, StringComparison.Ordinal);
            Assert.True(at >= 0, "missing: " + text);
            return at;
        }

        [Fact]
        public void TheTraceRulesGiveThePlayerTheSessionAndTheThreeProviders()
        {
            string trace = FpsSetup.TraceFragment(Player);
            Assert.Contains(@"$ftKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security'", trace);
            Assert.Contains($"$ftPlayer = [byte[]]@({FpsSetup.SidBytes(Player)})", trace);
            Assert.Contains("'5c2f6d0e-8a41-4f7b-b9d3-6e1a27c4f0a9' = 1185", trace); // 0x4A1
            Assert.Contains("'ca11c036-0102-4a2d-a6ad-f03cfed5d3c9' = 128", trace); // DXGI
            Assert.Contains("'783aca0a-790e-4d7f-8451-aa850511c6b9' = 128", trace); // D3D9
            Assert.Contains("'802ec45a-1e99-4b83-9920-87c98277ba9d' = 128", trace); // DxgKrnl
            Assert.Equal(0x4A1, FrameEvents.SessionRights);
            Assert.Equal(0x80, FrameEvents.ProviderRights);
            Assert.Contains("$traceOk = $ftAllowed -eq $ftRules.Count", trace);
            // Nothing compiled, nothing downloaded, and none of .NET's classes, which constrained language mode refuses.
            Assert.DoesNotMatch(@"\[(System|Microsoft)\.|::|New-Object", trace);
            Assert.DoesNotContain("Add-Type", trace);
            Assert.DoesNotContain("Invoke-WebRequest", trace);
            // The player only, by identifier: never the group, never whoever runs the script.
            Assert.DoesNotContain(FpsSetup.PerfLogUsers, trace);
            Assert.DoesNotContain("WindowsIdentity", trace);
        }

        [Fact]
        public void TheDefaultRuleIsOnlyEverCopied()
        {
            string trace = FpsSetup.TraceFragment(Player);
            Assert.Contains("$ftDefault = '0811c1af-7a07-4a06-82ed-869455cdf713'", trace);
            Assert.Contains("$ftBase = Get-ScarlettFrameRule $ftDefault", trace);
            Assert.DoesNotMatch(@"-Name \$ftDefault", trace);
            // Writes go to the rule being changed: the new bytes, or the old ones put back.
            Assert.Equal(2, Regex.Matches(trace, @"Set-ItemProperty -LiteralPath \$ftKey -Name \$ftName").Count);
            Assert.Single(Regex.Matches(trace, @"Remove-ItemProperty -LiteralPath \$ftKey -Name \$ftName"));
        }

        [Fact]
        public void TheTraceRuleIsBuiltAndCheckedBeforeItIsWrittenAndReadAgainAfter()
        {
            string trace = FpsSetup.TraceFragment(Player);
            int binary = Index(trace, "$ftOld = Get-ScarlettFrameRule $ftName");
            int already = Index(trace, "if ($null -eq $ftOld -or -not $ftAllows) {");
            int build = Index(trace, "$ftNew = Add-ScarlettFrameEntry $ftBase $ftRights");
            int check = Index(trace, "if (-not (Read-ScarlettFrameRule $ftNew $ftRights).Allows) { throw");
            int write = Index(trace, "Set-ItemProperty -LiteralPath $ftKey -Name $ftName -Value ([byte[]]$ftNew) -Type Binary");
            int verify = Index(trace, "$ftNow = Get-ScarlettFrameRule $ftName");
            int putBack = Index(trace, "if ($ftWrote) {");
            Assert.True(binary < already && already < build && build < check && check < write && write < verify && verify < putBack,
                $"binary {binary}, already {already}, build {build}, check {check}, write {write}, verify {verify}, put back {putBack}");
        }

        [Fact]
        public void TheTraceRulesNeitherExitNorLetAnErrorOut()
        {
            string trace = FpsSetup.TraceFragment(Player);
            Assert.DoesNotMatch(@"\bexit\b", trace);
            string text = trace.Replace("\r\n", "\n").Trim();
            Assert.StartsWith("$traceOk = $false\ntry {", text);
            Assert.EndsWith("} catch { $traceOk = $false }", text);
            // The names can't meet the other fragments' in the same script.
            Assert.DoesNotContain("$kp", trace);
            Assert.DoesNotContain("Test-ScarlettPower", trace);
            Assert.DoesNotContain("$player ", trace);
        }

        [Fact]
        public void TheSetupAndTheHandoffCarryTheTraceRulesWithoutChangingTheExitCodes()
        {
            foreach (bool grant in new[] { true, false })
            {
                string setup = PowerButtonAccess.SetupScript(Player, grant);
                int member = Index(setup, "$memberNow = Test-Member");
                int trace = Index(setup, "$traceOk = $false");
                int done = Index(setup, $"if ($memberOk -and $grantOk) {{ exit {FpsSetup.MemberExit} }}");
                Assert.True(member < trace && trace < done, $"member {member}, trace {trace}, done {done}");
                Assert.DoesNotContain("if ($traceOk", setup);
            }
            Assert.Contains("$traceOk = $false", PowerButtonAccess.HandoffScript(Player, grant: false));
            Assert.DoesNotContain("$traceOk", PowerButtonAccess.HandoffScript("DESKTOP\\player", grant: true));
        }

        [Theory]
        [InlineData("")]
        [InlineData("S-1-5-21-1'; Remove-Item C:\\ -Recurse; '")]
        public void OnlyAnIdentifierGoesIntoTheTraceRules(string notASid) =>
            Assert.Throws<ArgumentException>(() => FpsSetup.TraceFragment(notASid));

        [FactOnWindows]
        public void PowerShellAcceptsTheScript()
        {
            Assert.Equal("", LegionScriptsTests.ParseErrors(PowerButtonAccess.SetupScript(Player, grant: false)));
            Assert.Equal("", LegionScriptsTests.ParseErrors(FpsSetup.TraceFragment(Player)));
        }
    }
}
