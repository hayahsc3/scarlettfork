using Scarlett.Services;
using Scarlett.Services.Reports;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A frame counter setup that was approved and still failed: the script runs where PowerShell is restricted, says which
    /// step failed, and the player is told the reason that fits. Until 0.2.8 every failure read as "Windows didn't give your
    /// account access", and neither the log nor a report said more.
    /// </summary>
    public sealed class FpsSetupReasonTests
    {
        private const string Player = "S-1-5-21-1004336348-1177238915-682003330-1001";
        private const string Entra = "S-1-12-1-1234567890-1234567891-1234567892-1234567893";
        private const string Key = @"HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security";

        private static FpsSetupReport Report(string trace) => FpsSetupReport.Read($"run=abc12345;mode=FullLanguage;group=ok;trace={trace};power=True", "abc12345")!;

        // ── The reason ────────────────────────────────────────────────────

        [Fact]
        public void ACommandThatNeverRanWasStopped()
        {
            // Constrained language mode, or security software ending it: PowerShell exits 1 and there is no report.
            Assert.Equal(new(FpsSetupResult.Failed, FpsSetupProblem.Stopped, 1), FpsSetup.Outcome(null, 1, null, 5, false));
            // Windows wouldn't start it: a virus was found (225), a policy (1260), App Control (4551).
            foreach (int error in new[] { 225, 1260, 4551 })
                Assert.Equal(new(FpsSetupResult.Failed, FpsSetupProblem.Stopped, error), FpsSetup.Outcome(error, null, null, 5, false));
            // Scarlett's own trouble before anything was started isn't blamed on the device.
            Assert.Equal(FpsSetupProblem.Other, FpsSetup.Outcome(-1, null, null, 5, false).Problem);
        }

        [Fact]
        public void ARefusedChangeAndARefusalAfterItAreToldApart()
        {
            const string refused = "write System.Security.SecurityException 80070005";
            Assert.Equal(FpsSetupProblem.Refused, FpsSetup.Outcome(null, 3, Report($"{refused},{refused},{refused},{refused}"), 5, false).Problem);
            Assert.Equal(FpsSetupProblem.Refused, FpsSetup.Outcome(null, 3, Report($"ok,ok,ok,{refused}"), 5, false).Problem);
            Assert.Equal(FpsSetupProblem.Refused, FpsSetup.Outcome(null, 3, Report("start PathNotFound 80131501"), 5, false).Problem);
            Assert.Equal(FpsSetupProblem.StillRefused, FpsSetup.Outcome(null, 3, Report("ok,ok,ok,ok"), 5, false).Problem);
            // A rule nobody could make sense of: Windows refused nothing.
            Assert.Equal(FpsSetupProblem.Other, FpsSetup.Outcome(null, 3, Report("ok,read the rule is not binary 80131501,ok,build not a rule 80131501"), 5, false).Problem);
            Assert.Equal(FpsSetupProblem.Refused, FpsSetup.Outcome(null, 3, Report("read System.UnauthorizedAccessException 80070005,ok,ok,ok"), 5, false).Problem);
            // It ran to its end, but couldn't write its report either.
            Assert.Equal(FpsSetupProblem.Refused, FpsSetup.Outcome(null, 3, null, 5, false).Problem);
        }

        [Fact]
        public void AFailureThatIsNotAboutAccessIsNeverCalledOne()
        {
            Assert.Equal(new(FpsSetupResult.Failed, FpsSetupProblem.Busy, 1450), FpsSetup.Untraceable(1450));
            Assert.Equal(FpsSetupProblem.Busy, FpsSetup.Untraceable(183).Problem);
            Assert.Equal(new(FpsSetupResult.Failed, FpsSetupProblem.Other, 87), FpsSetup.Untraceable(87));
            Assert.Equal(FpsSetupProblem.Busy, FpsSetup.Outcome(null, 0, Report("ok,ok,ok,ok"), 1450, memberNow: true).Problem);
            // Refused before, no room after: the account is in the group by then, and a sign-out still wouldn't help.
            Assert.Equal(FpsSetupResult.Failed, FpsSetup.Outcome(null, 0, null, 1450, memberNow: true).Result);
            Assert.Equal(FpsSetupResult.NeedsSignOut, FpsSetup.Outcome(null, 0, null, 5, memberNow: true).Result);
            Assert.Equal(FpsSetupResult.Ready, FpsSetup.Outcome(1, null, null, 0, memberNow: null).Result);
            Assert.Equal(FpsSetupResult.Declined, FpsSetup.Outcome(FpsSetup.PromptDeclined, null, null, 5, memberNow: false).Result);
        }

        [Fact]
        public void OnlyThisRunsReportCounts()
        {
            Assert.Null(FpsSetupReport.Read(null, "abc12345"));
            Assert.Null(FpsSetupReport.Read("run=zzz;trace=ok,ok,ok,ok", "abc12345"));
            Assert.Null(FpsSetupReport.Read("run=;trace=ok,ok,ok,ok", ""));
            Assert.True(Report("ok,ok,ok,ok").RulesInPlace);
            Assert.False(Report("ok,ok,ok").RulesInPlace);
            Assert.False(Report("").RulesInPlace);
        }

        [Fact]
        public void TheReportCarriesNoNamesAndSurvivesAProblemReport()
        {
            string script = PowerButtonAccess.SetupScript(Player, grant: true, run: "abc12345");
            Assert.DoesNotContain("Message", FpsSetup.WhyFragment);
            Assert.DoesNotContain(".Name", FpsSetup.WhyFragment);
            Assert.DoesNotContain("Exception.Message", script);
            string line = "[FPS] setup script: mode=ConstrainedLanguage;group=MethodInvocationNotSupportedInConstrainedLanguage 80131501;trace=write System.UnauthorizedAccessException 80070005,ok,ok,ok;power=True";
            Assert.Equal(line, new ReportScrubber(Array.Empty<ReportScrubber.Personal>()).Scrub(line));
            Assert.Throws<ArgumentException>(() => FpsSetup.ReportFragment("a'; exit; '"));
            Assert.DoesNotContain(FpsSetup.ReportValue, PowerButtonAccess.SetupScript(Player, grant: true));
            Assert.DoesNotContain(FpsSetup.ReportValue, PowerButtonAccess.HandoffScript(Player, grant: true));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheHandoffsPartReportsWithoutBecomingPartOfItsResult(bool grant)
        {
            string script = PowerButtonAccess.HandoffScript(Player, grant, "abc12345");
            int trace = script.IndexOf("$traceOk = $ftAllowed", StringComparison.Ordinal), report = script.IndexOf(FpsSetup.ReportValue, StringComparison.Ordinal);
            Assert.True(trace > 0 && trace < report, $"trace {trace}, report {report}");
            Assert.EndsWith("} catch { }", script.Trim());
            Assert.DoesNotMatch(@"\bexit\b", script);
            // Without a player there is nothing to report on.
            Assert.DoesNotContain(FpsSetup.ReportValue, PowerButtonAccess.HandoffScript(null, grant, "abc12345"));
        }

        [Fact]
        public void TheReportSaysWhetherTheGroupWorked()
        {
            Assert.True(Report("ok,ok,ok,ok").GroupOk);
            Assert.False(FpsSetupReport.Read("run=abc12345;mode=FullLanguage;group=PrincipalNotFound 80131501;trace=ok;power=True", "abc12345")!.GroupOk);
        }

        // ── The command ───────────────────────────────────────────────────

        [Theory]
        [InlineData("a b", "\"a b\"")]
        [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
        [InlineData(@"C:\a\b", @"""C:\a\b""")]
        [InlineData(@"C:\a\", @"""C:\a\\""")]
        [InlineData("x\\\"y", "\"x\\\\\\\"y\"")]
        [InlineData("one\ntwo", "\"one\ntwo\"")]
        public void AnArgumentIsQuotedAsWindowsProgramsReadIt(string argument, string expected) =>
            Assert.Equal(expected, ElevatedCommand.Quote(argument));

        [Fact]
        public void TheSetupGoesAsReadableText()
        {
            foreach (bool grant in new[] { false, true })
            {
                string? arguments = ElevatedCommand.Readable(PowerButtonAccess.SetupScript(Player, grant, run: "abc12345"));
                Assert.NotNull(arguments);
                Assert.Contains("Add-LocalGroupMember", arguments);
                Assert.DoesNotContain("FromBase64String", arguments);
                Assert.DoesNotContain("GZipStream", arguments);
            }
            // With the screen-off set-up riding along too, so the checked file is only ever a fallback here.
            string part = PanelOffSetupScript.RideAlongScript(@"C:\Users\Player\AppData\Local\Packages\Scarlett\LocalState\body.ps1", new string('A', 64))!;
            Assert.NotNull(ElevatedCommand.Readable(PowerButtonAccess.SetupScript(Player, grant: true, part, "abc12345")));
            Assert.Null(ElevatedCommand.Readable(new string('x', ElevatedCommand.MaxArguments)));
        }

        // ── The rules, by the script itself on a scratch key ──────────────

        [Fact]
        public void AnIdentifierBecomesTheBytesWindowsKeeps()
        {
            Assert.Equal("1,2,0,0,0,0,0,5,32,0,0,0,47,2,0,0", FpsSetup.SidBytes("S-1-5-32-559"));
            Assert.Equal("1,1,0,0,0,0,0,18,1,0,0,0", FpsSetup.SidBytes("S-1-18-1"));
            if (!OperatingSystem.IsWindows()) return;
            foreach (string text in new[] { Player, Entra, "S-1-5-32-559" })
            {
                var sid = new SecurityIdentifier(text);
                var bytes = new byte[sid.BinaryLength];
                sid.GetBinaryForm(bytes, 0);
                Assert.Equal(string.Join(",", bytes), FpsSetup.SidBytes(text));
            }
        }

        /// <summary>
        /// The trace part, run (not elevated) against a key of the test's own under HKCU, in PowerShell's full and constrained
        /// language modes: the rules it leaves are the ones .NET builds, and it says how each went.
        /// </summary>
        [TheoryOnWindows]
        [InlineData("FullLanguage")]
        [InlineData("ConstrainedLanguage")]
        public void TheScriptExtendsRulesAsWindowsWouldInEitherLanguageMode(string mode)
        {
            string name = "ScarlettTest-" + Guid.NewGuid().ToString("N");
            byte[] shipped = Convert.FromHexString(FpsSetup.ShippedDefaultRule);
            // A denial, and an entry for the player that isn't enough. (The shipped rule has its owner and group behind the list.)
            byte[] own = Bytes($"O:BAG:SYD:(D;;0x80;;;AN)(A;;0x1;;;{Player})(A;;0x120fff;;;BA)");
            byte[] allowed = Bytes($"O:BAG:BAD:(A;;0x120fff;;;BA)(A;;0x80;;;{Player})");
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\" + name))
            {
                try
                {
                    key.SetValue(FrameEvents.DxgiGuid, own, Microsoft.Win32.RegistryValueKind.Binary);
                    key.SetValue(FrameEvents.D3D9Guid, allowed, Microsoft.Win32.RegistryValueKind.Binary);
                    key.SetValue(FrameEvents.DxgKrnlGuid, "not a rule");
                    // No default rule either: the one Windows ships stands in for it.
                    string output = RunOn(name, mode);
                    Assert.Equal("ok,ok,ok,read the rule is not binary 80131501|False", output);
                    Assert.Equal(Extended(shipped, FrameEvents.SessionRights), Canonical((byte[])key.GetValue(FrameEvents.SessionGuid)!));
                    Assert.Equal(Extended(own, FrameEvents.ProviderRights), Canonical((byte[])key.GetValue(FrameEvents.DxgiGuid)!));
                    Assert.Equal(allowed, (byte[])key.GetValue(FrameEvents.D3D9Guid)!);
                    Assert.Equal("not a rule", key.GetValue(FrameEvents.DxgKrnlGuid));
                    Assert.Null(key.GetValue(FrameEvents.DefaultRuleGuid));
                }
                finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\" + name); }
            }
        }

        /// <summary>A rule with an audit list and an empty list, one with room to spare in its list, and two whose sizes are wrong.</summary>
        [FactOnWindows]
        public void UnusualRulesAreExtendedAndBrokenOnesLeftAlone()
        {
            string name = "ScarlettTest-" + Guid.NewGuid().ToString("N");
            byte[] audited = Bytes("O:BAG:SYD:S:(AU;SAFA;0x80;;;WD)"), plain = Bytes("O:BAG:SYD:(A;;0x120fff;;;BA)");
            int list = BitConverter.ToInt32(plain, 16), size = BitConverter.ToUInt16(plain, list + 2);
            Assert.Equal(plain.Length, list + size); // the list comes last
            byte[] Sized(byte[] rule, int newSize) { var copy = (byte[])rule.Clone(); BitConverter.TryWriteBytes(copy.AsSpan(list + 2), (ushort)newSize); return copy; }
            byte[] roomy = Sized(plain.Concat(new byte[8]).ToArray(), size + 8), tooSmall = Sized(plain, size - 4), tooLarge = Sized(plain, size + 4);
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\" + name);
            try
            {
                key.SetValue(FrameEvents.SessionGuid, audited, Microsoft.Win32.RegistryValueKind.Binary);
                key.SetValue(FrameEvents.DxgiGuid, roomy, Microsoft.Win32.RegistryValueKind.Binary);
                key.SetValue(FrameEvents.D3D9Guid, tooSmall, Microsoft.Win32.RegistryValueKind.Binary);
                key.SetValue(FrameEvents.DxgKrnlGuid, tooLarge, Microsoft.Win32.RegistryValueKind.Binary);
                Assert.Equal("ok,ok,build not a rule 80131501,build not a rule 80131501|False", RunOn(name, "ConstrainedLanguage"));
                Assert.Equal(Extended(audited, FrameEvents.SessionRights), Canonical((byte[])key.GetValue(FrameEvents.SessionGuid)!));
                Assert.Equal(Extended(plain, FrameEvents.ProviderRights), Canonical((byte[])key.GetValue(FrameEvents.DxgiGuid)!));
                Assert.Equal(tooSmall, (byte[])key.GetValue(FrameEvents.D3D9Guid)!);
                Assert.Equal(tooLarge, (byte[])key.GetValue(FrameEvents.DxgKrnlGuid)!);
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(@"Software\" + name); }
        }

        /// <summary>The trace part on the test's own key: what it says of the four rules, and whether all are in place.</summary>
        private static string RunOn(string name, string mode) => Run(
            $"$ErrorActionPreference = 'Stop'\n$ExecutionContext.SessionState.LanguageMode = '{mode}'\n" + FpsSetup.WhyFragment + "\n"
            + FpsSetup.TraceFragment(Player).Replace(Key, @"HKCU:\Software\" + name) + "\n$traceWhy -join ','\n[string]$traceOk");

        /// <summary>Line breaks, quotes, backslashes and the exit code survive the way the setup is really started.</summary>
        [FactOnWindows]
        public void PowerShellRunsTheReadableCommandAndKeepsItsExitCode()
        {
            const string script = """"
                $ErrorActionPreference = 'Stop'
                # a comment ends with its line
                function Say($what) { return "<$what>" }
                $path = 'C:\a b\'
                Write-Output (Say "$path|é|""x""")
                exit 7
                """";
            Assert.Equal(TestPowerShell.Program, ElevatedCommand.PowerShell, ignoreCase: true);
            var (code, output, _) = TestPowerShell.Run(
                new ProcessStartInfo(ElevatedCommand.PowerShell, ElevatedCommand.Readable(script)!) { StandardOutputEncoding = System.Text.Encoding.Latin1, WorkingDirectory = AppContext.BaseDirectory },
                "The readable command", TestPowerShell.Limit);
            Assert.Equal(7, code);
            Assert.StartsWith(@"<C:\a b\|", output);
            Assert.EndsWith("|\"x\">", output.Trim());
        }

        private static byte[] Bytes(string sddl) => Bytes(new RawSecurityDescriptor(sddl));

        private static byte[] Bytes(RawSecurityDescriptor rule)
        {
            var bytes = new byte[rule.BinaryLength];
            rule.GetBinaryForm(bytes, 0);
            return bytes;
        }

        /// <summary>The rule with an allow entry for the player at the end, as .NET builds it.</summary>
        private static byte[] Extended(byte[] rule, int rights)
        {
            var sd = new RawSecurityDescriptor(rule, 0);
            sd.DiscretionaryAcl!.InsertAce(sd.DiscretionaryAcl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, rights, new SecurityIdentifier(Player), false, null));
            return Canonical(Bytes(sd));
        }

        /// <summary>.NET may lay the parts of a rule out in another order; both sides are compared as Windows reads them.</summary>
        private static byte[] Canonical(byte[] rule) => Bytes(new RawSecurityDescriptor(rule, 0));

        /// <summary>Runs a script that works on a key of the test's own: one that still names the device's rules never starts.</summary>
        private static string Run(string script)
        {
            Assert.DoesNotContain("HKLM", script, StringComparison.OrdinalIgnoreCase);
            string folder = Path.Combine(Path.GetTempPath(), "scarlett-rules-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string file = Path.Combine(folder, "rules.ps1");
                File.WriteAllText(file, script, new System.Text.UTF8Encoding(true));
                string output = TestPowerShell.Run(file, folder, TestPowerShell.Limit).Output;
                return string.Join("|", output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            finally { Directory.Delete(folder, recursive: true); }
        }
    }
}
