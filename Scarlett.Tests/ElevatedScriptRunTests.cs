using Scarlett.Services.Devices;
using Scarlett.Services.Drivers;
using Scarlett.Services.Sleep;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The administrator scripts' folder deletions, run for real by PowerShell in a temporary folder that stands in for Program
    /// Files, with somebody else's files beside what should go. They run with the rights the tests have, which on GitHub are an
    /// administrator's. So what would touch the device (drivers, restore points, the installer) is replaced first by functions of
    /// the same name, and <see cref="HarmlessScript"/> refuses a script with anything else in it and ends one that leaves the folder.
    /// </summary>
    public sealed class ElevatedScriptRunTests : ScriptFolder
    {
        /// <summary>Checks a script and runs it; returns its exit code and what it printed.</summary>
        private (int Code, string Output) Run(string script, string? stubs = null, string? at = null) => HarmlessScript.Run(_root, script, stubs, at);

        // ── Drivers ──────────────────────────────────────────────────────

        /// <summary>Stands in for everything the driver scripts do to the device. The export leaves one file, or fails.</summary>
        internal static string DriverStubs(bool exportWorks) => $$"""
            function Checkpoint-Computer { }
            function Get-CimInstance([string]$Class, [string]$Filter) {
                if ($Class -eq 'Win32_PnPSignedDriver') { [pscustomobject]@{ InfName = 'oem42.inf'; DeviceName = 'AMD Radeon'; DriverVersion = '32.0.1.1' } }
                else { [pscustomobject]@{ HardwareID = @('PCI\VEN_1002&DEV_150E') } }
            }
            function New-Object { if ($args[0] -ne 'Threading.Mutex') { exit 94 }; [pscustomobject]@{} | Add-Member ScriptMethod WaitOne { $true } -PassThru }
            function Start-Sleep { $global:slept++; if ($global:slept -gt 50) { exit 96 } }
            function pnputil.exe { if ($args[0] -ne '/export-driver' -or $args[2] -ne $dir) { exit 95 }; Set-Content -LiteralPath (Join-Path $dir 'oem42.inf') -Value 'PCI\VEN_1002&DEV_150E'; $global:LASTEXITCODE = {{(exportWorks ? 0 : 5)}} }
            function Get-AuthenticodeSignature { [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{ Subject = 'CN=ASUSTeK, O=ASUSTeK Computer Inc., C=TW' } } }
            function Start-Process { [pscustomobject]@{ ExitCode = 0 } }
            function Add-Type { exit 97 }
            """;

        [FactOnWindows]
        public void InstallingADriverTakesOnlyItsCopyOldResultsAndTheSameDevicesBackup()
        {
            AddDriverFolders();
            const string same = "Scarlett/DriverBackups/20260101-000000-00000001", other = "Scarlett/DriverBackups/20260101-000000-00000002",
                garbled = "Scarlett/DriverBackups/20260101-000000-00000003", bare = "Scarlett/DriverBackups/20260101-000000-00000004";
            Add(same + "/backup.json", Manifest(ElevatedScripts.DriverDevice));
            Add(same + "/oem1.inf");
            Add(other + "/backup.json", Manifest(@"PCI\VEN_14C3&DEV_0616\4&2"));
            Add(other + "/oem2.inf");
            Add(garbled + "/backup.json", "{ not json");
            Add(bare + "/oem3.inf");
            string download = Add("../Downloads/driver.exe", "an installer");

            var (code, output) = Run(ElevatedScripts.DriverInstall(download, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(download)))), DriverStubs(exportWorks: true));

            Assert.True(code == 0, output);
            string result = $"Scarlett/DriverResults/{ElevatedScripts.Run:D}.txt";
            Assert.Contains("0=0", File.ReadAllLines(Path.Combine(ProgramFiles, result)));
            var files = Files();
            // The new backup's folder has a name of its own each time.
            var made = files.Where(f => f.StartsWith("Scarlett/DriverBackups/", StringComparison.Ordinal) && !Regex.IsMatch(f, "/(20260101-000000-|note)")).ToList();
            Assert.Equal(new[] { "backup.json", "oem42.inf" }, made.Select(f => f.Split('/')[^1]).OrderBy(f => f, StringComparer.Ordinal));
            Assert.Equal(Sorted(SomebodyElses.Concat(new[] { other + "/backup.json", other + "/oem2.inf", garbled + "/backup.json", bare + "/oem3.inf", result })),
                files.Except(made).ToArray());
            Assert.True(File.Exists(download), "The app's own download went with the checked copy.");
        }

        [FactOnWindows]
        public void ABackupWindowsCouldNotMakeGoesWithoutTheOtherDevices()
        {
            AddDriverFolders();
            const string other = "Scarlett/DriverBackups/20260101-000000-00000002";
            Add(other + "/backup.json", Manifest(@"PCI\VEN_14C3&DEV_0616\4&2"));
            string download = Add("../Downloads/driver.exe", "an installer");

            var (code, output) = Run(ElevatedScripts.DriverInstall(download, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(download)))), DriverStubs(exportWorks: false));

            Assert.True(code == 0, output);
            string result = $"Scarlett/DriverResults/{ElevatedScripts.Run:D}.txt";
            Assert.Contains("0.backup=failed 5", File.ReadAllLines(Path.Combine(ProgramFiles, result)));
            Assert.Equal(Sorted(SomebodyElses.Append(other + "/backup.json").Append(result)), Files());
        }

        [FactOnWindows]
        public void ADownloadThatChangedIsRefusedAndOnlyItsCopyGoes()
        {
            AddDriverFolders();
            string download = Add("../Downloads/driver.exe", "not what was checked");

            var (code, output) = Run(ElevatedScripts.DriverInstall(download, new string('A', 64)), DriverStubs(exportWorks: true));

            Assert.True(code == 0, output);
            string result = $"Scarlett/DriverResults/{ElevatedScripts.Run:D}.txt";
            Assert.Contains("0=12", File.ReadAllLines(Path.Combine(ProgramFiles, result)));
            Assert.Equal(Sorted(SomebodyElses.Append(result)), Files());
        }

        [FactOnWindows]
        public void PuttingBackADriverThatIsntKeptDeletesOnlyOldResults()
        {
            AddDriverFolders();
            var (code, output) = Run(ElevatedScripts.DriverPutBack, DriverStubs(exportWorks: true));
            Assert.True(code == 41, $"exit code {code}: {output}");
            Assert.Equal(Sorted(SomebodyElses.Append($"Scarlett/DriverResults/{ElevatedScripts.Run:D}.txt")), Files());
        }

        // ── The screen-off set-up and HidHide ────────────────────────────

        private const string LogAndFail = "function Log($text) { }\nfunction Fail($code, $why) { \"failed: $why\" }\n";

        /// <summary>The line of a script that starts like this, alone.</summary>
        private static string Line(string script, string start) => script.Split('\n').Select(l => l.Trim()).First(l => l.StartsWith(start, StringComparison.Ordinal));

        /// <summary>The lines from one to another, both included; nothing in them may reach beyond the folder.</summary>
        private static string Part(string script, string first, string last)
        {
            int from = script.IndexOf(first, StringComparison.Ordinal);
            Assert.True(from >= 0, $"The script has no \"{first}\" any more; this test runs the part from there.");
            int to = script.IndexOf(last, from, StringComparison.Ordinal);
            Assert.True(to >= 0, $"The script has no \"{last}\" after \"{first}\" any more.");
            int end = script.IndexOf('\n', to);
            string part = script[from..(end < 0 ? script.Length : end)];
            Assert.DoesNotMatch(@"HKLM|HKCU|Cert:|pnputil|ScheduledTask|Start-Process|Registry", part);
            return part + "\n";
        }

        private static string PanelOffRemoval()
        {
            string script = PanelOffSetupScript.RemoveScript();
            return LogAndFail + Line(script, "$folder = ") + "\n"
                + Part(script, "if (Test-Path -LiteralPath $folder) { Remove-Item", "if ((Test-Path -LiteralPath $parent)");
        }

        [FactOnWindows]
        public void RemovingTheScreenOffSetUpTakesOnlyItsFolder()
        {
            foreach (string file in new[] { "Other App/app.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay2/a.txt", "Scarlett/HidHide/cleanup.ps1", "VirtualDisplay/a.txt" }) Add(file);
            Add("Scarlett/VirtualDisplay/switch.ps1");
            Add("Scarlett/VirtualDisplay/more/a.txt");
            var (code, output) = Run(PanelOffRemoval());
            Assert.True(code == 0 && !output.Contains("failed", StringComparison.Ordinal), output);
            Assert.Equal(Sorted(new[] { "Other App/app.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay2/a.txt", "Scarlett/HidHide/cleanup.ps1", "VirtualDisplay/a.txt" }), Files());
        }

        [FactOnWindows]
        public void ScarlettsFolderGoesWithTheLastThingInIt()
        {
            Add("Other App/app.exe");
            Add("Scarlett/VirtualDisplay/switch.ps1");
            var (code, output) = Run(PanelOffRemoval());
            Assert.True(code == 0 && !output.Contains("failed", StringComparison.Ordinal), output);
            Assert.Equal(new[] { "Other App" }, Directory.GetDirectories(ProgramFiles).Select(d => Path.GetFileName(d)));
        }

        [FactOnWindows]
        public void AFailedScreenOffSetUpTakesBackItsFilesButNotItsLogs()
        {
            foreach (string file in new[] { "Other App/app.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay/setup.log", "Scarlett/VirtualDisplay/setup.old.log" }) Add(file);
            Add("Scarlett/VirtualDisplay/MttVDD.dll");
            Add("Scarlett/VirtualDisplay/more/setup.txt");
            string script = PanelOffSetupScript.SetupBody(@"C:\Assets", @"HANDHELD\player", 1920, 1080)!;
            var (code, output) = Run(Line(script, "$folder = ") + "\n" + Part(script, "Get-ChildItem -LiteralPath $folder -Force", "Remove-Item"));
            Assert.True(code == 0, output);
            Assert.Equal(Sorted(new[] { "Other App/app.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay/setup.log", "Scarlett/VirtualDisplay/setup.old.log" }), Files());
        }

        [FactOnWindows]
        public void TheHidHideCleanUpTakesOnlyTheFolderItIsIn()
        {
            foreach (string file in new[] { "Other App/app.exe", "HidHide/HidHideCLI.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay/switch.ps1" }) Add(file);
            Add("Scarlett/HidHide/setup.log");
            string script = HidHideSetupScript.CleanupScript;
            var (code, output) = Run(Line(script, "$folder = ") + "\n" + Part(script, "Remove-Item -LiteralPath $folder", "if ((Test-Path -LiteralPath $parent)"),
                at: Path.Combine(ProgramFiles, "Scarlett", "HidHide", "cleanup.ps1"));
            Assert.True(code == 0, output);
            Assert.Equal(Sorted(new[] { "Other App/app.exe", "HidHide/HidHideCLI.exe", "Scarlett/legion-power.ps1", "Scarlett/VirtualDisplay/switch.ps1" }), Files());
        }
    }
}
