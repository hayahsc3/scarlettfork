using Scarlett.Services;
using Scarlett.Services.Sleep;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;
using S = Scarlett.Services.Sleep.PanelOffSetupScript;

namespace Scarlett.Tests
{
    public sealed class PanelOffSetupScriptTests
    {
        private const string Source = @"C:\Program Files\WindowsApps\Scarlett_1.0.0.0_x64__abc\Assets\VirtualDisplay";
        private const string User = @"HANDHELD\player";
        private const string BodyFile = @"C:\Users\player\AppData\Local\Packages\Scarlett_abc\LocalState\virtual-display\setup.ps1";
        private const string Player = "S-1-5-21-1111111111-2222222222-3333333333-1001";

        private static string Body(int width = 1920, int height = 1080, string user = User, string source = Source) =>
            S.SetupBody(source, user, width, height) ?? throw new InvalidOperationException("no body");

        private static string Standalone => S.SetupScript(BodyFile, S.Sha256(Body()))!;
        private static string RideAlong => S.RideAlongScript(BodyFile, S.Sha256(Body()))!;

        [Fact]
        public void TheSetUpPinsTheThreeFilesAndTheSigner()
        {
            string body = Body();
            Assert.Contains("2CB2BBF71A3174BC37E5E12BE245EB8B767B6B3AAC0AB2B36DA55CCC61F943B9", body);
            Assert.Contains("EE3501E3120210E16CF198B57CAC55B23F4AD41A58F597199D99C47D6A5F5AC8", body);
            Assert.Contains("B0E39E6EA01171F1DCA7B047D09100400F40883CE6A4FE1B37EB80AC095D7828", body);
            Assert.Contains("$thumbprint = '3CF8CF26D8BA266C3A483AB7D26D4A818E317D76'", body);
            Assert.Contains("Get-AuthenticodeSignature", body);
        }

        [Fact]
        public void ThePinnedHashesAreTheBundledFiles()
        {
            string? folder = AssetsFolder();
            if (folder == null) return; // run outside the repository
            foreach (var (name, sha256) in S.Files)
            {
                using var stream = File.OpenRead(Path.Combine(folder, name));
                Assert.Equal(sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)));
            }
        }

        [Fact]
        public void TheTasksAreTheOnesPanelOffRuns()
        {
            Assert.Equal("ScarlettVirtualDisplayOn", PanelOffRules.OnTask);
            Assert.Equal("ScarlettVirtualDisplayOff", PanelOffRules.OffTask);
            string body = Body();
            Assert.Contains($"$taskNames = @('{PanelOffRules.OnTask}', '{PanelOffRules.OffTask}')", body);
            Assert.Contains($"if ($name -eq '{PanelOffRules.OnTask}') {{ $switchArgument = '-On' }}", body);
            Assert.Contains("-LogonType Interactive -RunLevel Highest", body);
            Assert.Contains("-AllowStartIfOnBatteries", body);
            Assert.Contains("--headless powershell.exe -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File", body);
            Assert.Contains($"$taskNames = @('{PanelOffRules.OnTask}', '{PanelOffRules.OffTask}')", S.RemoveScript());
            Assert.Contains(PanelOffRules.HardwareId, S.SwitchScript);
        }

        [Fact]
        public void NothingUsesTheExperimentsFolder()
        {
            foreach (var script in new[] { Body(), S.SwitchScript, S.RemoveScript(), Standalone, RideAlong })
                Assert.DoesNotContain(@"C:\VirtualDisplayDriver", script, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Join-Path $env:ProgramFiles 'Scarlett\\VirtualDisplay'", Body());
        }

        [Fact]
        public void TheMarkerComesBeforeAnythingIsCreated()
        {
            string body = Body();
            int foreign = body.IndexOf("$current = 'foreign'", StringComparison.Ordinal);
            int marker = body.IndexOf("$current = 'marker'", StringComparison.Ordinal);
            int folder = body.IndexOf("$current = 'folder'", StringComparison.Ordinal);
            int device = body.IndexOf("CreateNode($vddId)", StringComparison.Ordinal);
            Assert.True(foreign > 0 && foreign < marker && marker < folder && folder < device);
        }

        [Theory]
        [InlineData(1920, 1080)]
        [InlineData(2560, 1600)]
        public void TheSettingsHoldOneMonitorWithThePanelsModeOnly(int width, int height)
        {
            var xml = XDocument.Parse(S.SettingsXml(width, height)).Root!;
            Assert.Equal("1", xml.Element("monitors")!.Element("count")!.Value);
            var resolution = Assert.Single(xml.Element("resolutions")!.Elements("resolution"));
            Assert.Equal(width.ToString(), resolution.Element("width")!.Value);
            Assert.Equal(height.ToString(), resolution.Element("height")!.Value);
            Assert.Equal("60", resolution.Element("refresh_rate")!.Value);
            Assert.Equal(new[] { "60" }, xml.Element("global")!.Elements("g_refresh_rate").Select(e => e.Value));
            Assert.Equal("false", xml.Element("logging")!.Element("logging")!.Value);
            Assert.Equal("false", xml.Element("logging")!.Element("debuglogging")!.Value);
            Assert.Equal("false", xml.Element("hdr_advanced")!.Element("hdr10_static_metadata")!.Element("enabled")!.Value);
            Assert.Equal("false", xml.Element("edid_integration")!.Element("enabled")!.Value);
            Assert.Equal("false", xml.Element("edid")!.Element("CustomEdid")!.Value);
            Assert.Contains($"<width>{width}</width>", Body(width, height));
        }

        [Fact]
        public void TheRideAlongNeverExits()
        {
            Assert.DoesNotMatch(@"\bexit\b", RideAlong);
            // The body's only exits are in the switch script it writes, which runs on its own.
            Assert.DoesNotMatch(@"\bexit\b", Body().Replace(S.Quote(S.SwitchScript), ""));
            Assert.Contains("try {", RideAlong);
            Assert.EndsWith("} catch { }", RideAlong.TrimEnd());
            Assert.EndsWith($"exit $scarlettPanelRun.Code", Standalone.TrimEnd());
        }

        [Fact]
        public void TheLoaderRunsTheBodyOnlyWhenItsHashMatches()
        {
            string hash = S.Sha256(Body());
            int check = Standalone.IndexOf($"if ($scarlettPanelHash -eq '{hash}')", StringComparison.Ordinal);
            int run = Standalone.IndexOf("[scriptblock]::Create", StringComparison.Ordinal);
            int read = Standalone.IndexOf("ReadAllBytes", StringComparison.Ordinal);
            Assert.True(read > 0 && read < check && check < run);
            Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", S.Sha256("abc"));
            Assert.Null(S.SetupScript(BodyFile, "not a hash"));
            Assert.Null(S.SetupScript("setup.ps1", hash));
        }

        [Fact]
        public void TheScriptsFitOnACommandLine()
        {
            Assert.NotNull(ElevatedCommand.Arguments(Standalone));
            Assert.NotNull(ElevatedCommand.Arguments(S.RemoveScript()));
            // Riding along in Enhanced sleep's own prompt, with the power button permission.
            Assert.NotNull(ElevatedCommand.Arguments(PowerButtonAccess.SetupScript(Player, grant: true, RideAlong)));
        }

        [Fact]
        public void RidingAlongLeavesTheAccessScriptAndItsExitCodesAlone()
        {
            string alone = PowerButtonAccess.SetupScript(Player, grant: true);
            Assert.Equal(alone, PowerButtonAccess.SetupScript(Player, grant: true, ""));
            string with = PowerButtonAccess.SetupScript(Player, grant: true, RideAlong);
            int grant = with.IndexOf("$grantOk = $false", StringComparison.Ordinal);
            int part = with.IndexOf(RideAlong, StringComparison.Ordinal);
            int firstExit = with.IndexOf("if ($memberOk -and $grantOk) { exit", StringComparison.Ordinal);
            Assert.True(grant > 0 && grant < part && part < firstExit);
            Assert.Equal(alone, with.Replace("\n" + RideAlong, ""));
        }

        [Fact]
        public void HostileInputsAreEscapedOrRefused()
        {
            Assert.Contains(@"$user = 'HANDHELD\O''Brien'", Body(user: @"HANDHELD\O'Brien"));
            Assert.Contains("$user = 'HANDHELD\\O\u2019\u2019Brien'", Body(user: "HANDHELD\\O\u2019Brien"));
            Assert.Contains(@"$source = 'C:\it''s\Assets\VirtualDisplay'", Body(source: @"C:\it's\Assets\VirtualDisplay"));
            Assert.Null(S.SetupBody(Source, "HANDHELD\\x\"; Remove-Item C:\\ #", 1920, 1080));
            Assert.Null(S.SetupBody(Source, "HANDHELD\\x\n$evil", 1920, 1080));
            Assert.Null(S.SetupBody(Source, "", 1920, 1080));
            Assert.Null(S.SetupBody(@"Assets\VirtualDisplay", User, 1920, 1080));
            Assert.Null(S.SetupBody("C:\\Assets\nVirtualDisplay", User, 1920, 1080));
            Assert.Null(S.SetupBody(@"C:\Assets\Virtual""Display", User, 1920, 1080));
            Assert.Null(S.SetupBody(Source, User, 0, 1080));
            Assert.Null(S.SetupBody(Source, User, 1920, 100000));
            Assert.Contains(@"ReadAllBytes('C:\it''s\setup.ps1')", S.SetupScript(@"C:\it's\setup.ps1", S.Sha256("x"))!);
        }

        [Fact]
        public void StepNamesForTheLog()
        {
            Assert.Equal("done", S.StepName(0));
            Assert.Equal("layout", S.StepName((int)PanelOffSetupStep.Layout));
            Assert.Equal("verify", S.StepName((int)PanelOffSetupStep.Verify));
            Assert.Equal("device", S.StepName((int)PanelOffRemoveStep.Device));
            Assert.Equal("exit 1", S.StepName(1));
            Assert.Equal("none", S.StepName(null));
            // Every step the body can record has its code in the body's table.
            string body = Body();
            foreach (var step in Enum.GetValues<PanelOffSetupStep>().Where(s => s is not (PanelOffSetupStep.Done or PanelOffSetupStep.Script or PanelOffSetupStep.Unexpected)))
                Assert.Contains($"'{S.Name(step)}' = {(int)step}", body);
            foreach (Match used in Regex.Matches(body, @"\$current = '([a-z]+)'"))
                Assert.True(Enum.TryParse<PanelOffSetupStep>(used.Groups[1].Value, ignoreCase: true, out _), used.Value);
        }

        [Fact]
        public void TheWindowsCallsStayInsideTheirQuotes()
        {
            // Add-Type gets them inside single-quoted strings; Windows PowerShell 5.1 compiles them as C# 5.
            Assert.DoesNotContain("$\"", S.Native);
            Assert.DoesNotContain("?.", S.Native);
            Assert.DoesNotContain("=>", S.Native);
            foreach (var script in new[] { Body(), S.SwitchScript, S.RemoveScript(), Standalone, RideAlong })
                Assert.True(script.All(c => c < 128), "PowerShell 5.1 reads a file without a byte order mark as the system code page: ASCII only");
        }

        [Fact]
        public void PowerShellAcceptsEveryScript()
        {
            if (!OperatingSystem.IsWindows()) return;
            foreach (var script in new[] { Body(), S.SwitchScript, S.RemoveScript(), Standalone, RideAlong,
                PowerButtonAccess.SetupScript(Player, grant: true, RideAlong) })
                Assert.Equal("", LegionScriptsTests.ParseErrors(script));
        }

        /// <summary>
        /// The Windows calls are C# that PowerShell 5.1 compiles when the set-up runs (Add-Type), which a parse of the
        /// script doesn't look into: compiled here the same way, and nothing in them is called.
        /// </summary>
        [Fact]
        public void PowerShellCompilesTheWindowsCalls()
        {
            if (!OperatingSystem.IsWindows()) return;
            string file = Path.Combine(Path.GetTempPath(), "scarlett-" + Guid.NewGuid().ToString("N") + ".cs");
            File.WriteAllText(file, S.Native, new System.Text.UTF8Encoding(true));
            try
            {
                string command = "try { Add-Type -Path '" + file + "'; [ScarlettVdd].GetMethods().Count -gt 0 } catch { $_.Exception.Message; $_.Exception.InnerException }";
                string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(command));
                using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                })!;
                // PowerShell writes its progress records to the error stream: read (so it can't fill up), not judged.
                var errors = process.StandardError.ReadToEndAsync();
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.True(output.Trim() == "True", output + errors.Result);
            }
            finally { File.Delete(file); }
        }

        private static string? AssetsFolder()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "Scarlett", "Assets", "VirtualDisplay");
                if (Directory.Exists(candidate)) return candidate;
            }
            return null;
        }
    }
}
