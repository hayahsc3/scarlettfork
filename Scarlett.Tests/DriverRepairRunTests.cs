using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The graphics driver's repair, the one script that takes a working driver off the device, run for real by PowerShell in a
    /// temporary folder. Windows' driver store, the device and the maker's package are functions of the test's, which note what
    /// the script asks for; <see cref="HarmlessScript"/> refuses anything else.
    /// </summary>
    public sealed class DriverRepairRunTests
    {
        private const string Device = ElevatedScripts.DriverDevice, Id = @"PCI\VEN_1002&DEV_150E", OtherId = @"PCI\VEN_1002&DEV_7480";
        private const string DisplayClass = "4d36e968-e325-11ce-bfc1-08002be10318", SoundClass = "4d36e96c-e325-11ce-bfc1-08002be10318";
        private const string Amd = "Advanced Micro Devices, Inc.";

        /// <summary>The packages in Windows' store, oem42.inf in use. Only the first two are AMD's display drivers for this device alone.</summary>
        private static readonly (string Name, string Provider, string Class, string[] Ids)[] Store =
        {
            ("oem40.inf", Amd, DisplayClass, new[] { Id }),
            ("oem42.inf", Amd, DisplayClass, new[] { Id }),
            ("oem44.inf", Amd, DisplayClass, new[] { OtherId }),
            ("oem45.inf", "Somebody Else", DisplayClass, new[] { Id }),
            ("oem46.inf", Amd, SoundClass, new[] { Id }),
            ("oem47.inf", Amd, DisplayClass, new[] { Id, OtherId }), // the other graphics device uses this one
            ("oem49.inf", Amd, DisplayClass, new[] { Id + "&SUBSYS_1" }),
        };

        private static string Inf(string deviceClass, params string[] ids) =>
            $"[Version]\r\nClassGUID = {{{deviceClass}}}\r\nDriverVer = 01/02/2026,32.0.1.2\r\n[SourceDisksFiles]\r\nnew.sys = 1\r\n[Models]\r\n" + string.Concat(ids.Select(i => $"%Name% = Install, {i}\r\n"));

        /// <summary>What the script can do to the device, as functions. Which of them goes wrong is in $wrong, set in front of the script.</summary>
        private static string Stubs()
        {
            string stored = string.Join("\n", Store.Select(d => $"[pscustomobject]@{{ Driver = '{d.Name}'; ProviderName = '{d.Provider}'; Version = '1'; OriginalFileName = (Join-Path $global:test 'store\\{d.Name}') }}"));
            return $$"""
                $global:test = Split-Path $env:ProgramFiles
                $global:on = 'oem42.inf'
                $global:onVersion = '32.0.1.1'
                function Checkpoint-Computer { }
                # It waits for the device by the clock: a repair that never sees it would go round for a minute.
                function Start-Sleep { $global:slept++; if ($global:slept -gt 50) { exit 96 } }
                function Add-Type { }
                function taskkill.exe { exit 93 }
                function New-Object {
                    if ($args[0] -eq 'IO.DriveInfo') { [pscustomobject]@{ AvailableFreeSpace = 100GB } }
                    elseif ($args[0] -eq 'Threading.Mutex') { [pscustomobject]@{} | Add-Member ScriptMethod WaitOne { $true } -PassThru }
                    else { exit 94 }
                }
                function Get-AuthenticodeSignature { [pscustomobject]@{ Status = 'Valid'; SignerCertificate = [pscustomobject]@{ Subject = 'CN=AMD, O=Advanced Micro Devices Inc., C=US' } } }
                function Get-CimInstance([string]$Class, [string]$Filter) {
                    if ($Filter -ne 'DeviceID=''{{Device.Replace(@"\", @"\\")}}''') { exit 92 }
                    if ($Class -eq 'Win32_PnPSignedDriver') { [pscustomobject]@{ InfName = $global:on; DeviceName = 'AMD Radeon'; DriverVersion = $global:onVersion } }
                    else { [pscustomobject]@{ HardwareID = @('{{Id}}'); CompatibleID = @('PCI\VEN_1002'); ConfigManagerErrorCode = 0 } }
                }
                function Get-WindowsDriver {
                    {{stored}}
                }
                function Get-PnpDevice { [pscustomobject]@{ InstanceId = '{{Device}}' }; [pscustomobject]@{ InstanceId = '{{OtherId}}\6&1' } }
                function Get-PnpDeviceProperty([string]$InstanceId) { [pscustomobject]@{ Data = $(if ($InstanceId -eq '{{Device}}' -or $global:wrong -eq 'shared') { 'oem42.inf' } else { 'oem47.inf' }) } }
                function Start-Process {
                    if ("$args" -notlike '*/EXTRACT=YES*') { exit 95 }
                    New-Item -ItemType Directory -Path $open -Force | Out-Null
                    foreach ($f in @('new.inf', 'new.cat', 'new.sys')) { Copy-Item -LiteralPath (Join-Path $global:test "package\$f") -Destination (Join-Path $open $f) }
                    [pscustomobject]@{ ExitCode = $(if ($global:wrong -eq 'not unpacked') { 1 } else { 0 }); Handle = 1 } | Add-Member ScriptMethod WaitForExit { $true } -PassThru
                }
                function pnputil.exe {
                    Add-Content -LiteralPath (Join-Path $global:test 'pnputil.txt') -Value "$args"
                    if (@('/export-driver', '/delete-driver', '/add-driver', '/scan-devices') -notcontains $args[0]) { exit 91 }
                    $global:LASTEXITCODE = 0
                    if ($args[0] -eq '/export-driver') {
                        if ($args[2] -ne $dir) { exit 95 }
                        Copy-Item -LiteralPath (Join-Path $global:test 'store\oem42.inf') -Destination (Join-Path $dir 'oem42.inf')
                    }
                    elseif ($args[0] -eq '/delete-driver' -and $args[1] -eq 'oem42.inf') {
                        if ($global:wrong -eq 'not removed') { $global:LASTEXITCODE = 5 } else { $global:on = 'display.inf'; $global:onVersion = '10.0' }
                    }
                    elseif ($args[0] -eq '/add-driver' -and $args[1] -notlike '*\open\new.inf') { $global:on = 'oem42.inf'; $global:onVersion = '32.0.1.1' }
                    elseif ($args[0] -eq '/add-driver' -and $global:wrong -eq 'refused') { $global:LASTEXITCODE = 1 }
                    elseif ($args[0] -eq '/add-driver') { $global:on = 'oem48.inf'; $global:onVersion = '32.0.1.2' }
                }
                """;
        }

        [FactOnWindows]
        public void ARepairDeletesOnlyThisDevicesDriversAndNoneBeforeAllIsReady()
        {
            var cases = new[]
            {
                new Case("nothing", 0, Removes: true, Keeps: false),
                new Case("refused", 21, Removes: true, Keeps: true),       // the kept copy is back on the device
                new Case("not removed", 54, Removes: true, Keeps: false),  // still in use, and works
                new Case("held", 55, Removes: false, Keeps: false),        // Scarlett asked it to stop
                new Case("shared", 53, Removes: false, Keeps: false),      // another graphics device uses the same driver
                new Case("not unpacked", 50, Removes: false, Keeps: false),
            };
            try
            {
                var ran = HarmlessScript.RunInFolders(Stubs(), cases.Select(c => (c.Root, c.Script())).ToArray());
                Assert.All(cases.Zip(ran), c => c.First.Check(c.Second.Code, c.Second.Output));
            }
            finally { foreach (var c in cases) c.Dispose(); }
        }

        /// <summary>One repair in a folder of its own.</summary>
        /// <param name="GoesWrong">What does, or "nothing".</param>
        /// <param name="Removes">The deleting had begun: AMD's other display driver for this device, then the one in use. Otherwise nothing was deleted.</param>
        /// <param name="Keeps">This run's copy of the driver that was in use is still there.</param>
        private sealed class Case(string GoesWrong, int Code, bool Removes, bool Keeps) : ScriptFolder
        {
            private const string Backups = "Scarlett/DriverBackups/20260101-000000-0000000";
            private static readonly string[] Stay = { Backups + "2/backup.json", Backups + "3/backup.json", Backups + "4/backup.json" };

            internal string Root => _root;
            private string Download => Path.Combine(_root, "Downloads", "driver.exe");
            public override string ToString() => $"what goes wrong: {GoesWrong}";

            /// <summary>Fills the folder; the script to run in it.</summary>
            internal string Script()
            {
                AddDriverFolders();
                Add(Backups + "1/backup.json", Manifest(Device, "32.0.1.1")); // the driver in use, kept before
                Add(Stay[0], Manifest(Device, "31.0.0.1"));
                Add(Stay[1], Manifest(OtherId + @"\6&1", "32.0.1.1"));
                Add(Stay[2], "{ not json");
                Add("../Downloads/driver.exe", "an installer");
                foreach (var d in Store) Add("../store/" + d.Name, Inf(d.Class, d.Ids));
                Add("../package/new.inf", Inf(DisplayClass, Id));
                Add("../package/new.cat");
                Add("../package/new.sys");
                string hold = Path.Combine(_root, "Downloads", "hold.txt");
                if (GoesWrong == "held") File.WriteAllText(hold, "");
                return $"$global:wrong = '{GoesWrong}'\n" + ElevatedScripts.DriverRepair(Download, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Download))), hold);
            }

            internal void Check(int exit, string output)
            {
                string result = $"Scarlett/DriverResults/{ElevatedScripts.Run:D}.txt", said = string.Join("\n", File.ReadAllLines(Path.Combine(ProgramFiles, result)));
                Assert.True(exit == Code, $"exit code {exit} instead of {Code}: {output}\n{said}");
                string log = Path.Combine(_root, "pnputil.txt");
                var asked = File.Exists(log) ? File.ReadAllLines(log) : Array.Empty<string>();
                Assert.Equal(Removes ? new[] { "/delete-driver oem40.inf", "/delete-driver oem42.inf /uninstall /force" } : Array.Empty<string>(),
                    asked.Where(a => a.StartsWith("/delete-driver", StringComparison.Ordinal)));
                if (Removes) Assert.StartsWith("/export-driver oem42.inf", asked[0]);
                var files = Files();
                var made = files.Where(f => f.StartsWith("Scarlett/DriverBackups/", StringComparison.Ordinal) && !Regex.IsMatch(f, "/(20260101-000000-|note)")).ToList();
                Assert.Equal(Keeps ? new[] { "backup.json", "oem42.inf" } : Array.Empty<string>(), made.Select(f => f.Split('/')[^1]).OrderBy(f => f, StringComparer.Ordinal));
                // The earlier copy of the same driver goes once this run has its own, and not before.
                bool copied = asked.Any(a => a.StartsWith("/export-driver", StringComparison.Ordinal));
                Assert.Equal(Sorted(SomebodyElses.Concat(Stay).Append(result).Concat(copied ? Array.Empty<string>() : new[] { Backups + "1/backup.json" })), files.Except(made));
                Assert.True(File.Exists(Download), "The app's own download went with the checked copy.");
            }
        }
    }
}
