using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using System;
using System.Security.AccessControl;
using System.Text.RegularExpressions;
using Xunit;
using Daemon = Scarlett.Services.Sleep.PowerButtonDaemonState;

namespace Scarlett.Tests
{
    /// <summary>
    /// Enhanced sleep's access to Windows' power events on the ROG Allys without an Xbox button: the scripts run as
    /// administrator (one more entry in the provider's access rule, and the player in Performance Log Users), and what
    /// the app makes of where things stand. Nobody may run the scripts here, so they are checked as text, and Windows
    /// PowerShell must accept them.
    /// </summary>
    public sealed class PowerButtonAccessTests
    {
        private const string Player = "S-1-5-21-1111111111-2222222222-3333333333-1001";

        /// <summary>The rule Windows 11 ships for Microsoft-Windows-Kernel-Power.</summary>
        private const string Windows11Rule = "O:BAG:BAD:(A;;0x120fff;;;SY)(A;;0x120fff;;;BA)(A;;LO;;;LS)";

        private static byte[] Bytes(string sddl)
        {
            var sd = new RawSecurityDescriptor(sddl);
            var bytes = new byte[sd.BinaryLength];
            sd.GetBinaryForm(bytes, 0);
            return bytes;
        }

        private static int Index(string script, string text)
        {
            int at = script.IndexOf(text, StringComparison.Ordinal);
            Assert.True(at >= 0, "missing: " + text);
            return at;
        }

        // ── The rule ──────────────────────────────────────────────────────

        [Fact]
        public void TheShippedRuleDoesNotAllowTheGroup() => Assert.False(PowerButtonAccess.Allows(Bytes(Windows11Rule), exists: true));

        [Theory]
        [InlineData(Windows11Rule + "(A;;LO;;;LU)")] // Scarlett's entry: "LO" is 0x80, "LU" Performance Log Users
        [InlineData(Windows11Rule + "(A;;0x1800;;;BU)(A;;0x120fff;;;LU)")] // a wider right that includes it
        [InlineData("O:BAG:BAD:(A;;LO;;;LU)(A;;0x120fff;;;SY)")]
        public void AnEntryForTheGroupWithTheRightAllowsIt(string sddl) => Assert.True(PowerButtonAccess.Allows(Bytes(sddl), exists: true));

        [Theory]
        [InlineData(Windows11Rule + "(A;;0x1;;;LU)")] // the group, without the right to turn the provider on
        [InlineData(Windows11Rule + "(A;;LO;;;BU)")] // the right, for another group
        [InlineData(Windows11Rule + "(D;;LO;;;LU)")] // a deny entry is no grant
        public void OtherEntriesDoNotAllowIt(string sddl) => Assert.False(PowerButtonAccess.Allows(Bytes(sddl), exists: true));

        [Fact]
        public void NoRuleOfItsOwnMeansWindowsDefaultWhichAllowsTheGroup() => Assert.True(PowerButtonAccess.Allows(null, exists: false));

        [Fact]
        public void ARuleThatDoesNotReadIsUnknown()
        {
            Assert.Null(PowerButtonAccess.Allows(new byte[] { 1, 2, 3 }, exists: true));
            Assert.Null(PowerButtonAccess.Allows(Array.Empty<byte>(), exists: true));
            Assert.Null(PowerButtonAccess.Allows(null, exists: true)); // there, but not binary
        }

        [Fact]
        public void TheEnableRightIsSddlLO() => Assert.Equal(Bytes("O:BAG:BAD:(A;;LO;;;LU)"), Bytes("O:BAG:BAD:(A;;0x80;;;LU)"));

        // ── The grant ─────────────────────────────────────────────────────

        [Fact]
        public void TheGrantAddsOneEntryForTheGroupToTheProvidersRule()
        {
            string grant = PowerButtonAccess.GrantFragment();
            Assert.Contains(@"$kpKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security'", grant);
            Assert.Contains("$kpName = '331c3b3a-2005-44c2-ac5e-77220c37d6b4'", grant);
            Assert.Contains("$kpGroup = 'S-1-5-32-559'", grant);
            Assert.Contains("[System.Security.AccessControl.AceQualifier]::AccessAllowed, 128, $kpSid", grant);
            Assert.Contains("InsertAce($kpSd.DiscretionaryAcl.Count, $kpAce)", grant);
            // Built with .NET's own types: nothing compiled, nothing downloaded.
            Assert.DoesNotContain("Add-Type", grant);
            Assert.DoesNotContain("Invoke-WebRequest", grant);
        }

        [Fact]
        public void TheGrantWritesNothingWhenThereIsNoRuleOrTheGroupIsAllowedAlready()
        {
            string grant = PowerButtonAccess.GrantFragment();
            int missing = Index(grant, "if ($null -eq $kpOld) {");
            int already = Index(grant, "if (-not (Test-ScarlettPowerGrant $kpOld)) {");
            int write = Index(grant, "Set-ItemProperty -LiteralPath $kpKey -Name $kpName -Value $kpNew -Type Binary");
            Assert.True(missing < already && already < write, $"missing {missing}, already {already}, write {write}");
            // The "no rule" branch sets the result and nothing else.
            Assert.Contains("if ($null -eq $kpOld) {\n        # No rule of its own", grant.Replace("\r\n", "\n"));
        }

        [Fact]
        public void TheGrantBuildsAndChecksTheNewRuleAndSavesTheOldOneOnceBeforeWriting()
        {
            string grant = PowerButtonAccess.GrantFragment();
            int build = Index(grant, "$kpSd.GetBinaryForm($kpNew, 0)");
            int check = Index(grant, "if ($kpNew.Length -lt 20 -or -not (Test-ScarlettPowerGrant $kpNew)) { throw");
            int saveCheck = Index(grant, "if ($null -eq (Get-Item -LiteralPath 'HKLM:\\SOFTWARE\\Scarlett').GetValue('SavedKernelPowerSecurity')) {");
            int save = Index(grant, "New-ItemProperty -LiteralPath 'HKLM:\\SOFTWARE\\Scarlett' -Name 'SavedKernelPowerSecurity' -PropertyType Binary -Value $kpOld");
            int write = Index(grant, "-Value $kpNew -Type Binary");
            int verify = Index(grant, "$grantOk = [bool](Test-ScarlettPowerGrant ([byte[]](Get-Item -LiteralPath $kpKey).GetValue($kpName)))");
            Assert.True(build < check && check < saveCheck && saveCheck < save && save < write && write < verify,
                $"build {build}, check {check}, save check {saveCheck}, save {save}, write {write}, verify {verify}");
            // A saved rule is never overwritten: only New-ItemProperty, and only when there is none.
            Assert.DoesNotContain("Set-ItemProperty -LiteralPath 'HKLM:\\SOFTWARE\\Scarlett'", grant);
            // The rule is only ever written whole: the new bytes, or the old ones put back.
            Assert.Equal(2, Regex.Matches(grant, "Set-ItemProperty -LiteralPath \\$kpKey").Count);
            Assert.Contains("if (-not $grantOk -and $kpWrote) {", grant);
            Assert.Contains("-Value $kpOld -Type Binary", grant);
        }

        [Fact]
        public void TheFragmentsNeitherExitNorLetAnErrorOut()
        {
            foreach (var (fragment, result) in new[]
            {
                (PowerButtonAccess.GrantFragment(), "$grantOk"),
                (PowerButtonAccess.RevokeFragment(), "$revokeOk"),
                (FpsSetup.MemberFragment(Player), "$memberOk"),
                (FpsSetup.TraceFragment(Player), "$traceOk"),
            })
            {
                Assert.DoesNotMatch(@"\bexit\b", fragment);
                string text = fragment.Replace("\r\n", "\n").Trim();
                Assert.StartsWith(result + " = $false\ntry {", text);
                Assert.EndsWith("} catch { " + result + " = $false }", text);
            }
        }

        [Fact]
        public void TheRevokeRemovesOnlyScarlettsOwnEntry()
        {
            string revoke = PowerButtonAccess.RevokeFragment();
            // Only allow entries for the group with exactly the enable right ($true: exact), checked before the write.
            Assert.Contains("if (Test-ScarlettPowerAce ($kpSd.DiscretionaryAcl[$kpI]) $true) { $kpSd.DiscretionaryAcl.RemoveAce($kpI)", revoke);
            Assert.Contains("if ($exact) { return $ace.AccessMask -eq 128 }", revoke);
            int check = Index(revoke, "if ($kpNew.Length -lt 20 -or (Test-ScarlettPowerEntry $kpNew)) { throw");
            int write = Index(revoke, "Set-ItemProperty -LiteralPath $kpKey -Name $kpName -Value $kpNew -Type Binary");
            Assert.True(check < write);
            Assert.Single(Regex.Matches(revoke, "Set-ItemProperty"));
            Assert.DoesNotContain("SavedKernelPowerSecurity", revoke);
        }

        // ── The setup and the handoff ─────────────────────────────────────

        [Fact]
        public void TheSetupTriesBothAndSaysWhichFailed()
        {
            string setup = PowerButtonAccess.SetupScript(Player, grant: true);
            int member = Index(setup, "$memberOk = $false");
            int grant = Index(setup, "$grantOk = $false");
            int all = Index(setup, "if ($memberOk -and $grantOk) { exit 0 }");
            int grantFailed = Index(setup, "if ($memberOk) { exit 4 }");
            int memberFailed = Index(setup, "if ($grantOk) { exit 3 }");
            int neither = Index(setup, "exit 5");
            Assert.True(member < grant && grant < all && all < grantFailed && grantFailed < memberFailed && memberFailed < neither);
            Assert.Equal(new[] { 0, 3, 4, 5 }, new[] { FpsSetup.MemberExit, FpsSetup.NotMemberExit, FpsSetup.GrantFailedExit, FpsSetup.NeitherExit });
            Assert.StartsWith("$ErrorActionPreference = 'Stop'", setup);
        }

        [Fact]
        public void WithoutTheGrantTheSetupIsTheFrameCountersAlone()
        {
            string setup = PowerButtonAccess.SetupScript(Player, grant: false);
            Assert.DoesNotContain(PowerButtonAccess.ProviderValue, setup);
            Assert.DoesNotContain("$grantOk = $false", setup);
            Assert.Contains("$grantOk = $true", setup);
            Assert.Contains($"$player = '{Player}'", setup);
        }

        [Fact]
        public void TheHandoffAddsTheAccessWrappedSoItCanNotFail()
        {
            string both = PowerButtonAccess.HandoffScript(Player, grant: true);
            Assert.DoesNotMatch(@"\bexit\b", both);
            Assert.Contains($"$player = '{Player}'", both);
            Assert.Contains("WMI\\Security", both);
            string text = both.Replace("\r\n", "\n").Trim();
            Assert.StartsWith("# Frame counter and Enhanced sleep access: never part of the handoff's result.\ntry {", text);
            Assert.EndsWith("} catch { }", text);
            // The player only by identifier; the permission only where asked for.
            Assert.DoesNotContain("$player", PowerButtonAccess.HandoffScript("DESKTOP\\player", grant: true));
            Assert.DoesNotContain(PowerButtonAccess.ProviderValue, PowerButtonAccess.HandoffScript(Player, grant: false));
            Assert.Equal("", PowerButtonAccess.HandoffScript(null, grant: false));
        }

        [Fact]
        public void TheHandoffCarriesTheAccessInsideItsTryOnTheAllysAndTheLegionGo()
        {
            string access = PowerButtonAccess.HandoffScript(Player, grant: true);
            string ally = ArmouryCrateScripts.ChangeScript(false, "", "Step 'g-helper-off'\n" + access);
            Assert.True(Index(ally, "Step 'maker-off'") < Index(ally, access) && Index(ally, access) < Index(ally, "Step 'widget'"));
            string legion = LegionScripts.ChangeScript(false, "user", @"C:\Program Files\Scarlett\legion-power.ps1", "# helper", "", access);
            int task = Index(legion, "Register-ScheduledTask -TaskName 'ScarlettLegionPower'");
            int at = Index(legion, access);
            int rollback = Index(legion, "Send-Control $(if ($service.WasRunning)");
            Assert.True(task < at && at < rollback, $"task {task}, access {at}, rollback {rollback}");
        }

        // ── What a run means, and where things stand ──────────────────────

        [Theory]
        [InlineData(1223, null, "Declined")]
        [InlineData(2, null, "Failed")]
        [InlineData(-1, null, "Failed")]
        [InlineData(null, 0, "Done")]
        [InlineData(null, 3, "MembershipFailed")]
        [InlineData(null, 4, "GrantFailed")]
        [InlineData(null, 5, "MembershipFailed")]
        [InlineData(null, 1, "Failed")] // a terminating error in the script
        public void TheScriptsEndDecides(int? startError, int? exitCode, string expected) =>
            Assert.Equal(expected, PowerButtonAccess.Result(startError, exitCode).ToString());

        [Theory]
        [InlineData(0, FpsSetupResult.NeedsSignOut)]
        [InlineData(4, FpsSetupResult.NeedsSignOut)] // only the power button permission failed: the frame counter is set up
        [InlineData(3, FpsSetupResult.Failed)]
        [InlineData(5, FpsSetupResult.Failed)]
        public void TheFrameCounterOnlyCaresAboutTheGroup(int exitCode, FpsSetupResult expected) =>
            Assert.Equal(expected, FpsSetup.Result(null, exitCode, mayTrace: false));

        [Fact]
        public void OnlyTheHandheldsWithoutAKnownHidButtonNeedIt()
        {
            Assert.True(PowerButtonAccess.NeedsTrace(traceFamily: true, modelHasXboxButton: false, traceOverride: false)); // Ally, Ally X
            Assert.True(PowerButtonAccess.NeedsTrace(traceFamily: true, modelHasXboxButton: null, traceOverride: false)); // a newer Ally, a Legion Go
            Assert.False(PowerButtonAccess.NeedsTrace(traceFamily: true, modelHasXboxButton: true, traceOverride: false)); // Xbox Allys
            Assert.False(PowerButtonAccess.NeedsTrace(traceFamily: false, modelHasXboxButton: null, traceOverride: false)); // any other PC
            Assert.True(PowerButtonAccess.NeedsTrace(traceFamily: true, modelHasXboxButton: true, traceOverride: true)); // developer override
            Assert.True(PowerButtonAccess.NeedsTrace(traceFamily: false, modelHasXboxButton: null, traceOverride: true));
        }

        [Theory]
        // Not needed: a trusted model, or the daemon owns the button through raw input.
        [InlineData(false, "Unknown", false, false, false, false, "NotNeeded")]
        [InlineData(true, "Hid", false, false, false, false, "NotNeeded")]
        // A running trace proves the access.
        [InlineData(true, "Listening", false, false, false, false, "Ready")]
        [InlineData(true, "Trace", null, false, null, false, "Ready")]
        // The permission missing: setup, whatever the group says.
        [InlineData(true, "NoAccess", false, true, true, true, "NeedsSetup")]
        [InlineData(true, "Unknown", false, false, true, true, "NeedsSetup")]
        // The permission there (or Windows' default rule): the group decides.
        [InlineData(true, "Unknown", true, true, true, true, "Ready")]
        [InlineData(true, "Unknown", true, false, true, false, "NeedsSignOut")]
        [InlineData(true, "NoAccess", true, false, false, true, "NeedsSetup")] // set up before, but the account isn't in the group
        [InlineData(true, "Unknown", true, false, null, true, "NeedsSignOut")] // the group unreadable: the last setup's word
        [InlineData(true, "Unknown", true, false, null, false, "NeedsSetup")]
        // The rule unreadable: in the group and the daemon refused means the permission is missing.
        [InlineData(true, "NoAccess", null, true, true, true, "NeedsSetup")]
        [InlineData(true, "Failed", null, true, true, true, "Ready")]
        [InlineData(true, "Unknown", null, true, true, true, "Ready")]
        [InlineData(true, "Unknown", null, false, true, true, "NeedsSignOut")]
        public void WhereThingsStand(bool needsTrace, string daemon, bool? allows, bool tokenReady, bool? member, bool setupDone, string expected) =>
            Assert.Equal(expected, PowerButtonAccess.State(needsTrace, Enum.Parse<Daemon>(daemon), allows, tokenReady, member, setupDone).ToString());

        [Fact]
        public void PowerShellAcceptsEveryScript()
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (var script in new[]
            {
                PowerButtonAccess.SetupScript(Player, grant: true), PowerButtonAccess.SetupScript(Player, grant: false),
                PowerButtonAccess.GrantScript(), PowerButtonAccess.RevokeScript(),
                PowerButtonAccess.HandoffScript(Player, grant: true), PowerButtonAccess.HandoffScript(Player, grant: false),
                PowerButtonAccess.HandoffScript(null, grant: true),
            })
                Assert.Equal("", LegionScriptsTests.ParseErrors(script));
        }
    }
}
