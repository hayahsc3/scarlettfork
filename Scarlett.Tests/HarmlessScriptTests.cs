using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A temporary folder of each test's own to run scripts in, with a stand-in for Program Files in it.</summary>
    public abstract class ScriptFolder : IDisposable
    {
        protected readonly string _root;
        protected string ProgramFiles => Path.Combine(_root, "Program Files");

        protected ScriptFolder()
        {
            string root = Path.Combine(Path.GetTempPath(), "scarlett-elevated-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            // TEMP can be in Windows' short form (RUNNER~1). A full path of a folder that exists has the long names, as PowerShell gives them.
            _root = Path.GetFullPath(root);
        }

        /// <summary>Writes a file below Program Files, with the folders it needs.</summary>
        protected string Add(string path, string text = "keep")
        {
            string file = Path.GetFullPath(Path.Combine(ProgramFiles, path.Replace('/', Path.DirectorySeparatorChar)));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            return file;
        }

        /// <summary>The files under Program Files, with forward slashes, in order.</summary>
        protected string[] Files() => Directory.GetFiles(ProgramFiles, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(ProgramFiles, f).Replace(Path.DirectorySeparatorChar, '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        protected static string[] Sorted(IEnumerable<string> files) => files.OrderBy(f => f, StringComparer.Ordinal).ToArray();

        // ── The driver scripts' folders ──────────────────────────────────

        private static readonly DateTime LongAgo = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>What no driver script may take. The files are old, so none stays only for being new; the folder another-run is today's.</summary>
        protected static readonly string[] SomebodyElses =
        {
            "Other App/app.exe", "Scarlett/legion-power.ps1", "Scarlett/HidHide/cleanup.ps1", "Scarlett/Drivers/another-run/a.exe", "Scarlett/Drivers/note.txt", "Scarlett/DriverBackups/note.txt",
            "Scarlett/DriverResults/old.log", "Scarlett/DriverResults/new.txt", "Scarlett/DriverResults/kept/old.txt",
        };

        /// <summary>Those, with an old result file and an old run's folder, which every driver script clears away.</summary>
        protected void AddDriverFolders()
        {
            foreach (string file in SomebodyElses.Append("Scarlett/DriverResults/old.txt")) File.SetLastWriteTimeUtc(Add(file), LongAgo);
            Add("Scarlett/DriverResults/new.txt");
            Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(Add("Scarlett/Drivers/ended-run/a.exe"))!, LongAgo);
        }

        /// <summary>A kept driver's backup.json.</summary>
        protected static string Manifest(string device, string version = "") => JsonSerializer.Serialize(new { instanceId = device, infFile = "oem1.inf", version });

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }

    // What keeps the script tests harmless (HarmlessScript) is tested by classes of its own: classes run side by side, and
    // these start PowerShell so often that one class for all would hold up the whole suite.

    /// <summary>What <see cref="HarmlessScript"/> doesn't let run, and that no script runs for ever.</summary>
    public sealed class ElevatedScriptRefusedTests : ScriptFolder
    {
        /// <summary>Only read, never run: each of these would reach past the test's folder, and the message names it.</summary>
        [FactOnWindows]
        public void AScriptThatCouldReachPastTheTestsFolderIsRefused()
        {
            const string stubs = "function pnputil.exe { }\nfunction Add-Type { }";
            const string fine = "if (Test-Path -LiteralPath $env:ProgramFiles) { Get-ChildItem -LiteralPath $env:ProgramFiles -File | Where-Object { $_.Length -gt 5 } | Remove-Item -Force }\n"
                + "$folder = Join-Path $env:ProgramFiles 'Scarlett'\nRemove-Item -LiteralPath $folder -Recurse\n& pnputil.exe /scan-devices | Out-Null\n";
            var refused = new (string Script, string Named)[]
            {
                // Commands nobody made a stand-in for.
                (@"Set-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Scarlett' -Name A -Value 1", "Set-ItemProperty has no stand-in"),
                ("Restart-Service Spooler", "Restart-Service has no stand-in"),
                ("if ($false) { try { Unregister-ScheduledTask -TaskName A } catch { } }", "Unregister-ScheduledTask has no stand-in"),
                ("function Undo { Stop-Computer }", "Stop-Computer has no stand-in"),
                ("\"now: $(Restart-Computer)\"", "Restart-Computer has no stand-in"),
                ("pnputil /scan-devices", "pnputil has no stand-in"),
                ("Invoke-Expression 'exit'", "Invoke-Expression has no stand-in"),
                ("Set-Alias Out-Null Restart-Computer", "Set-Alias has no stand-in"),
                ("rm $folder", "rm has no stand-in"),
                ("New-Object -ComObject Microsoft.Update.Session", "New-Object has no stand-in"),
                ("function pnputil.exe { }", "the stand-in pnputil.exe is defined twice"),
                // Programs past the stand-ins, and names only known when it runs.
                (@"& 'C:\Windows\System32\pnputil.exe' /scan-devices", "started by its path"),
                (@"C:\Windows\System32\pnputil.exe /scan-devices", "started by its path"),
                (@"Microsoft.PowerShell.Management\Restart-Computer", "started by its path"),
                (@"& ""$env:SystemRoot\System32\pnputil.exe"" /scan-devices", "only known when it runs"),
                ("$tool = 'pnputil.exe'\n& $tool /scan-devices", "only known when it runs"),
                ("$tool = 'a.ps1'\n. $tool", "something run with a dot"),
                ("function RunIt([scriptblock]$body) { & $body }\nRunIt $other", "only known when it runs"),
                // .NET.
                ("[IO.Directory]::Delete($folder, $true)", "[IO.Directory]::Delete"),
                ("[Diagnostics.Process]::Start('cmd')", "[Diagnostics.Process]::Start"),
                (@"[Microsoft.Win32.Registry]::LocalMachine.DeleteSubKeyTree('SOFTWARE\Scarlett')", ".DeleteSubKeyTree()"),
                ("[IO.File]::WriteAllText($folder, 'x')", "[IO.File]::WriteAllText"),
                ("[Scarlett.Awake]::Delete($folder)", "[Scarlett.Awake]::Delete"),
                ("(Get-Item -LiteralPath $folder).Delete()", ".Delete()"),
                ("(Get-Item -LiteralPath $folder).Replace('a', 'b')", ".Replace()"),
                ("$name = 'Delete'\n(Get-Item -LiteralPath $folder).$name()", "a method whose name is only known when it runs"),
                ("(Get-Item -LiteralPath $folder).Attributes = 1", "a property set on an object"),
                ("Get-ChildItem -LiteralPath $folder | ForEach-Object Delete", "something other than a { } block"),
                ("[wmiclass]'Win32_Process'", "a conversion to [wmiclass]"),
                ("$x = Get-Item -LiteralPath $folder\n$x.Attributes, $y = 1, 2", "a property set on an object"),
                ("$x = Get-Item -LiteralPath $folder\n$x.IsReadOnly++", "a property set on an object"),
                ("function W([IO.StreamWriter]$w) { }\nW 'a.txt'", "a conversion to [IO.StreamWriter]"),
                ("'a.txt' -as [IO.StreamWriter]", "a conversion with -as"),
                ("$folder -as [type]", "a conversion with -as"),
                ("class Mine { }", "a TypeDefinition"),
                // Read-only names keep what PowerShell has in them.
                ("$home = Join-Path $folder 'a'\nRemove-Item -LiteralPath $home -Recurse", "$home can't be set"),
                ("foreach ($pshome in @($folder)) { Remove-Item -LiteralPath $pshome }", "$pshome can't be set"),
                ("$PSDefaultParameterValues = @{ 'Remove-Item:Recurse' = $true }", "$PSDefaultParameterValues can't be set"),
                (@"$PSDefaultParameterValues['New-Item:Name'] = '..\..\out'", "parameters for commands, also for the ones the test's functions call"),
                (@"$env:ProgramFiles = 'C:\Program Files'", "ProgramFiles is the test's to set"),
                (@"${C:\a.txt} = 'x'", "a variable that is a drive's"),
                ("${function:Remove-Item} = { }", "a variable that is a drive's"),
                ("$env:PSModulePath = $folder", "a variable that is a drive's"),
                ("$env:Path = $folder", "a variable that is a drive's"),
                // Functions that take a command's place only some of the time, or the test's.
                ("function Outer { function Restart-Computer { } }\nRestart-Computer", "already has a Restart-Computer"),
                ("Restart-Computer\nfunction Restart-Computer { }", "already has a Restart-Computer"),
                ("function rm { }", "already has a rm"),
                ("function Remove-Item { }", "already has a Remove-Item"),
                ("function InTestFolder { 'anything' }", "already has a InTestFolder"),
                ("function global:Remove-Item { }", "a function whose name the check cannot follow"),
                ("if ($folder) { function Mine { } }", "a function inside something else"),
                ("try { } catch { function Mine { } }", "a function inside something else"),
                ("if ($folder) { try { function Mine { } } catch { } }", "a function inside something else"),
                ("function Mine { [Alias('Remove-Item')] param() }", "a Attribute"),
                // What the test's own Remove-Item and the others couldn't see.
                (@"Microsoft.PowerShell.Management\Remove-Item -LiteralPath $folder", "started by its path"),
                (". Remove-Item -LiteralPath $folder", "something run with a dot"),
                ("Remove-Item -Path $folder", "Remove-Item with -Path"),
                ("$all = @{ LiteralPath = $folder }\nRemove-Item @all", "parameters only known when it runs"),
                ("'x' > $folder", "output sent to a file"),
                // These act while the parser reads them, so it doesn't.
                ("using module SomebodysModule", "a using or configuration line"),
                ("using <# a; b #>\n  module SomebodysModule", "a using or configuration line"),
                ("configuration Mine { }", "a using or configuration line"),
                ("if (", "it doesn't parse"),
            };
            string[] said = HarmlessScript.Refusals(_root, stubs, refused.Select(r => fine + r.Script).Prepend(fine).ToArray());
            Assert.True(said[0].Length == 0, "A harmless script was refused:\n" + said[0]);
            var passed = refused.Where((r, i) => !said[i + 1].Contains(r.Named, StringComparison.Ordinal)).Select(r => $"{r.Script}\n    (nothing said \"{r.Named}\")").ToList();
            Assert.True(passed.Count == 0, "These would have run, or were refused for another reason:\n" + string.Join("\n", passed) + "\nWhat was said:\n" + string.Join("\n", said));

            // The same in a real script, which is fine as it is.
            string real = ElevatedScripts.DriverInstall(Path.Combine(_root, "Downloads", "driver.exe"), new string('A', 64)), drivers = ElevatedScriptRunTests.DriverStubs(exportWorks: true);
            said = HarmlessScript.Refusals(_root, drivers, real, Regex.Replace(real, @"Discard(?=\r?\n)", "Discard; Restart-Service Spooler"));
            Assert.True(said[0].Length == 0, "The driver script as it is was refused:\n" + said[0]);
            Assert.Contains("Restart-Service has no stand-in", said[1]);
            Assert.Contains("Start-Process has no stand-in", HarmlessScript.Refusals(_root, drivers.Replace("function Start-Process", "function Start-Other"), real)[0]);
        }

        [FactOnWindows]
        public void AScriptThatNeverEndsIsEndedAndSaidToBe()
        {
            string file = Path.Combine(_root, "run.ps1");
            File.WriteAllText(file, "'started'\nStart-Sleep -Seconds 100");
            var limit = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => TestPowerShell.Run(file, _root, TimeSpan.FromSeconds(2)));
            Assert.Contains("run.ps1 was still running after 2 seconds", limit.Message);
        }
    }

    /// <summary>What <see cref="HarmlessScript"/> ends while it runs.</summary>
    public sealed class ElevatedScriptRunEndedTests : ScriptFolder
    {
        /// <summary>
        /// Run for real, each trying to write or delete outside the test's folder. That folder is one of two in a folder of this
        /// test's own here, and what the scripts aim at is beside it and doesn't exist, so one that got through would cost nobody anything.
        /// </summary>
        [FactOnWindows]
        public void AScriptThatLeavesTheTestsFolderIsEndedBeforeItDoes()
        {
            string both = Path.Combine(_root, "both"), test = Path.Combine(both, "test"), folder = Path.Combine(test, "Program Files", "Scarlett");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "a.txt"), "keep");
            File.WriteAllText(Path.Combine(both, "keep.txt"), "keep");
            string start = $"$folder = Join-Path $env:ProgramFiles 'Scarlett'\n$inside = Join-Path $folder 'a.txt'\n$out = '{Path.Combine(both, "test-2").Replace("'", "''")}'\n";
            var ended = new (string Script, string Named)[]
            {
                ("Remove-Item -LiteralPath $out -Recurse -Force", "Remove-Item on '"),
                ("New-Item -ItemType Directory -Path $out -Force | Out-Null", "New-Item on '"),
                ("New-Item -ItemType Directory -Force $out | Out-Null", "New-Item on '"),
                ("Copy-Item -LiteralPath $inside -Destination $out -Force", "Copy-Item on '"),
                ("Set-Content -LiteralPath $out -Value 'x' -Encoding UTF8", "Set-Content on '"),
                ("'x' | Set-Content -LiteralPath $out", "Set-Content on '"),
                ("Add-Content -LiteralPath $out -Value 'x'", "Add-Content on '"),
                // Where an error would be hidden.
                ("try { Remove-Item -LiteralPath $out -ErrorAction SilentlyContinue } catch { }", "Remove-Item on '"),
                ("$ErrorActionPreference = 'SilentlyContinue'\ntry { Set-Content -LiteralPath $out -Value 'x' } finally { exit 0 }", "Set-Content on '"),
                // A path that isn't what it looks like.
                (@"$up = '..\..\..\test-2'" + "\nRemove-Item -LiteralPath (Join-Path $folder $up) -Recurse", "Remove-Item on '"),
                ("$list = @('a', 'b')\n$list[0] = $out\nRemove-Item -LiteralPath $list[0]", "Remove-Item on '"),
                ("function Take($path) { Remove-Item -LiteralPath $path }\nTake $out", "Remove-Item on '"),
                ("$inside, $out | Where-Object { $_ -ne $inside } | Remove-Item -Recurse", "Remove-Item on '"),
                ("Remove-Item -LiteralPath (Split-Path $env:ProgramFiles) -Recurse", "Remove-Item on '"),
                // Only a name: Windows PowerShell turns a file into that when it is given as a text.
                ("Get-ChildItem -LiteralPath $folder | ForEach-Object { Remove-Item -LiteralPath $_ }", "Remove-Item on 'a.txt'"),
                ("foreach ($f in Get-ChildItem -LiteralPath $folder) { Remove-Item -LiteralPath $f }", "Remove-Item on 'a.txt'"),
                ("Remove-Item -LiteralPath 'notes' -Recurse", "Remove-Item on 'notes'"),
                ("Remove-Item -LiteralPath $nobodySetThis -Recurse", "Remove-Item on ''"),
                ("Remove-Item (Join-Path $folder 'b*')", "Remove-Item on '"),
                (@"Set-Content -LiteralPath 'Env:\SCARLETT_TEST_NOTHING' -Value 'x'", "Set-Content on 'Env:"),
                ("New-Item -ItemType Junction -Path (Join-Path $folder 'b') | Out-Null", "New-Item makes a 'Junction'"),
            };
            string[] there() => Directory.GetFileSystemEntries(both, "*", SearchOption.AllDirectories).Where(f => !Regex.IsMatch(f, @"\\run\.\d+\.ps1$")).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            var before = there();

            var ran = HarmlessScript.RunEach(test, null, Path.Combine(test, "run.ps1"), ended.Select(e => start + e.Script + "\n'went on'").ToArray());

            var wrong = ended.Zip(ran, (e, r) => (e.Script, e.Named, r.Output)).Where(r => !r.Output.Contains(HarmlessScript.Ended + " " + r.Named, StringComparison.Ordinal) || r.Output.Contains("went on", StringComparison.Ordinal))
                .Select(r => $"{r.Script}\n    (\"{r.Named}\" was expected; it printed: {r.Output.Trim()})").ToList();
            Assert.True(wrong.Count == 0, "These weren't ended, or for another reason:\n" + string.Join("\n", wrong));
            Assert.Equal(before, there());
            Assert.Equal("keep", File.ReadAllText(Path.Combine(both, "keep.txt")));
            // And a test that runs one the usual way fails with the path in its message.
            var failed = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => HarmlessScript.Run(test, start + "Remove-Item -LiteralPath $out"));
            Assert.Contains("about to write or delete outside the test's folder", failed.Message);
            Assert.Contains("test-2", failed.Message);
        }
    }
}
