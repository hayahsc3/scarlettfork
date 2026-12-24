using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Scripts run as administrator go in through a file, which the command line checks before it runs it. They used to go
    /// on the command line, compressed: 0.2.1's and 0.2.6's longest handoffs came over Windows' 32,767 characters, and
    /// Microsoft Defender blocked 0.2.8's as malware (issue #394). Each time no admin prompt showed.
    /// </summary>
    public sealed class ElevatedCommandTests
    {
        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        private const string Family = "ScarlettWidget_33vtajdqryaqa";

        /// <summary>The longest handoff there is: to Scarlett, G-Helper switched off, and all the access Enhanced sleep asks for.</summary>
        private static string LongestHandoff() =>
            // Stands in for ArmouryCrateServices.StepPrologue, which isn't in the test project (about 330 characters).
            new string('#', 400) + "\n"
            + ArmouryCrateScripts.ChangeScript(false, ArmouryCrateScripts.SlotScript(true, widgetInstalled: true, Family),
                GHelperScripts.Off(Sid) + "\n" + PowerButtonAccess.HandoffScript(Sid, grant: true));

        /// <summary>
        /// The handoff to Scarlett on a Legion Go 2, put together as LegionSpace.SetEnabledAsync does: the helper with the
        /// Go 2's settings, the Game Bar slot change, and the longest ride-along (G-Helper switched off, the frame counter's
        /// access, Performance Log Users and the power button permission), under a long account name. The prologue stands
        /// in for ArmouryCrateServices.StepPrologue (not in the test project) with the longest nonce.
        /// </summary>
        private static string LegionHandoff()
        {
            const string prologue = """
                function Step($s) {
                    try {
                        if (-not (Test-Path 'HKLM:\SOFTWARE\Scarlett')) { New-Item 'HKLM:\SOFTWARE\Scarlett' -Force -ErrorAction Stop | Out-Null }
                        Set-ItemProperty 'HKLM:\SOFTWARE\Scarlett' ControlSwitchStep "9223372036854775806 $s" -ErrorAction Stop
                    } catch { }
                }
                Step 'approved'

                """;
            var go2 = LegionModel.Models.Single(m => m.Id == "legion-go-2");
            string helper = LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, go2.MaxWatts, go2.FanCurveFloor));
            string others = GHelperScripts.Off(Sid) + "\n" + PowerButtonAccess.HandoffScript(Sid, grant: true);
            string change = LegionScripts.ChangeScript(false, @"LEGIONGO2-HOME\averylongusername2026x",
                @"C:\Program Files\Scarlett\legion-power.ps1", helper,
                "Step 'widget'; " + ArmouryCrateScripts.SlotScript(true, widgetInstalled: true, Family, makersWidget: null), others);
            return prologue + "Step 'maker-off'\n" + change;
        }

        private const string Hash = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        private const string ScriptFile = @"C:\Users\Player\AppData\Local\Packages\Scarlett\LocalState\elevated\a.ps1";

        /// <summary>A folder of its own for one test, gone afterwards.</summary>
        private sealed class TestFolder : IDisposable
        {
            public string Path { get; }
            public TestFolder(string name = "scripts") =>
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scarlett-elevated-" + Guid.NewGuid().ToString("N"), name);
            public void Dispose()
            {
                string root = System.IO.Path.GetDirectoryName(Path)!;
                if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            }
        }

        /// <summary>
        /// Runs the arguments with Windows PowerShell (not elevated) and returns its output, its errors and its exit code.
        /// By the command line the app builds, so <see cref="HarmlessScript"/> can't go in front: only for the scripts written
        /// out here, which print and end, never for one of the app's.
        /// </summary>
        private static (string Output, string Errors, int ExitCode) Run(string arguments)
        {
            var (code, output, errors) = TestPowerShell.Run(
                new ProcessStartInfo(TestPowerShell.Program, arguments) { StandardOutputEncoding = new System.Text.UTF8Encoding(false), WorkingDirectory = AppContext.BaseDirectory },
                "The command line", TestPowerShell.Limit);
            return (output.Trim(), errors, code);
        }

        /// <summary>
        /// What Defender took for malware was a hidden PowerShell unpacking Base64: none of the script is on the command
        /// line, in any form, and the command stays short and readable however long the script is.
        /// </summary>
        [Fact]
        public void TheCommandLineHoldsOnlyAShortReadableCheck()
        {
            string arguments = ElevatedCommand.Arguments(ScriptFile, Hash)!;
            Assert.True(arguments.Length < 1000, $"{arguments.Length} characters");
            Assert.Contains($"ReadAllBytes('{ScriptFile}')", arguments, StringComparison.Ordinal);
            Assert.Contains(Hash, arguments, StringComparison.Ordinal);
            foreach (string packed in new[] { "Base64", "GZip", "Compression", "EncodedCommand", "Bypass" })
                Assert.DoesNotContain(packed, arguments, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TheArgumentsAreOneQuotedCommand()
        {
            string arguments = ElevatedCommand.Arguments(ScriptFile, Hash)!;
            int start = arguments.IndexOf('"');
            Assert.EndsWith("-Command ", arguments.Substring(0, start), StringComparison.Ordinal);
            Assert.EndsWith("\"", arguments, StringComparison.Ordinal);
            string inside = arguments.Substring(start + 1, arguments.Length - start - 2);
            Assert.DoesNotContain('"', inside);
            Assert.DoesNotContain('\n', inside);
        }

        /// <summary>The bytes that are checked are the ones that run: the file is read once, before the check.</summary>
        [Fact]
        public void TheFileIsReadOnceAndCheckedBeforeItRuns()
        {
            string loader = ElevatedCommand.Loader(ScriptFile, Hash)!;
            int read = loader.IndexOf("ReadAllBytes", StringComparison.Ordinal);
            int check = loader.IndexOf($"if ($scarlettHash -eq '{Hash}') {{", StringComparison.Ordinal);
            int run = loader.IndexOf("[scriptblock]::Create", StringComparison.Ordinal);
            Assert.True(read > 0 && read < check && check < run);
            // Everything that runs the script is inside the branch for a matching hash.
            int start = loader.IndexOf(". $scarlettScript", StringComparison.Ordinal);
            Assert.True(run < start && start < loader.IndexOf('}', check));
            Assert.EndsWith($"}} else {{ exit {ElevatedCommand.MismatchExit} }}", loader, StringComparison.Ordinal);
            Assert.Equal(loader.IndexOf(ScriptFile, StringComparison.Ordinal), loader.LastIndexOf(ScriptFile, StringComparison.Ordinal));
        }

        [Fact]
        public void APathOrHashThatCantGoIntoAScriptIsRefused()
        {
            Assert.Null(ElevatedCommand.Arguments("a.ps1", Hash));
            Assert.Null(ElevatedCommand.Arguments("C:\\a\" ; exit 0 #.ps1", Hash));
            Assert.Null(ElevatedCommand.Arguments("C:\\a\n.ps1", Hash));
            Assert.Null(ElevatedCommand.Arguments(ScriptFile, "not a hash"));
            Assert.Null(ElevatedCommand.Arguments(ScriptFile, new string('\'', 64)));
            Assert.Contains("O''Neil", ElevatedCommand.Arguments(@"C:\Users\O'Neil\a.ps1", Hash)!, StringComparison.Ordinal);
        }

        [FactOnWindows]
        public void TheCheckParses()
        {
            Assert.Equal("", LegionScriptsTests.ParseErrors(ElevatedCommand.Loader(ScriptFile, Hash)!));
        }

        [Fact]
        public void OnlyARefusedStartOrAMissingOrChangedFileCountsAsBlocked()
        {
            Assert.True(ElevatedCommand.Blocked(5, null));      // access denied: Defender's block
            Assert.True(ElevatedCommand.Blocked(225, null));    // the file holds a virus
            Assert.True(ElevatedCommand.Blocked(1260, null));   // group policy
            Assert.False(ElevatedCommand.Blocked(1223, null));  // the prompt was declined
            Assert.False(ElevatedCommand.Blocked(2, null));
            Assert.False(ElevatedCommand.Blocked(null, null));

            Assert.True(ElevatedCommand.Blocked(null, ElevatedCommand.MismatchExit));
            Assert.False(ElevatedCommand.Blocked(null, 0));
            Assert.False(ElevatedCommand.Blocked(null, 1));     // the script ran and failed
        }

        /// <summary>The longest handoffs go into the file as they are, and the file goes when the run is over.</summary>
        [FactOnWindows]
        public void TheFileHoldsTheScriptUnchangedUntilItIsDisposed()
        {
            using var folder = new TestFolder();
            foreach (string script in new[] { LegionHandoff(), "# Ünïcödé → kept\r\n" + LongestHandoff() })
            {
                string file;
                using (var staged = ElevatedCommand.Stage(script, folder.Path)!)
                {
                    file = staged.File;
                    Assert.Equal(new System.Text.UTF8Encoding(false).GetBytes(script), File.ReadAllBytes(file));
                    Assert.True(staged.Arguments.Length < 1000, $"{staged.Arguments.Length} characters");
                }
                Assert.False(File.Exists(file));
            }
        }

        [FactOnWindows]
        public void AFileLeftBehindGoesTheNextDayAndARunningOneStays()
        {
            using var folder = new TestFolder();
            using var running = ElevatedCommand.Stage("exit 0", folder.Path)!;
            string old = Path.Combine(folder.Path, "old.ps1"), other = Path.Combine(folder.Path, "old.txt");
            foreach (string file in new[] { old, other })
            {
                File.WriteAllText(file, "");
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
            }
            using var next = ElevatedCommand.Stage("exit 0", folder.Path)!;
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(other));
            Assert.True(File.Exists(running.File));
        }

        /// <summary>Run (not elevated): a file another program changed, or removed, never runs.</summary>
        [FactOnWindows]
        public void AChangedOrMissingFileNeverRuns()
        {
            using var folder = new TestFolder();
            using var staged = ElevatedCommand.Stage("[Console]::Out.Write('ran'); exit 7", folder.Path)!;
            Assert.Equal(("ran", 7), (Run(staged.Arguments).Output, Run(staged.Arguments).ExitCode));

            File.AppendAllText(staged.File, " ");
            var changed = Run(staged.Arguments);
            Assert.Equal(("", ElevatedCommand.MismatchExit), (changed.Output, changed.ExitCode));

            File.Delete(staged.File);
            var missing = Run(staged.Arguments);
            Assert.Equal(("", ElevatedCommand.MismatchExit), (missing.Output, missing.ExitCode));
        }

        /// <summary>Run (not elevated): a profile folder can hold a space, an apostrophe, a dollar sign and any letter.</summary>
        [FactOnWindows]
        public void AnOddFolderNameWorks()
        {
            using var folder = new TestFolder("Zoë O'Neil’s $HOME `(1) Євген");
            using var staged = ElevatedCommand.Stage("[Console]::Out.Write('ran'); exit 7", folder.Path)!;
            var run = Run(staged.Arguments);
            Assert.True(run is { Output: "ran", ExitCode: 7 }, $"exit code {run.ExitCode}, stderr:\n{run.Errors}");
        }

        /// <summary>
        /// Run (not elevated): functions the script defines are there for the rest of it, its preference variables hold,
        /// and its exit code is PowerShell's, as the callers read it. With its streams redirected, Windows PowerShell writes
        /// anything besides output (such as progress while it prepares modules on a fresh machine) to stderr as CLIXML:
        /// only error records there fail the test.
        /// </summary>
        [FactOnWindows]
        public void PowerShellRunsTheScriptAndKeepsItsExitCode()
        {
            const string script = """
                $ErrorActionPreference = 'Stop'
                function Step($s) { [Console]::Out.Write("step $s;") }
                Step 'one'
                try { throw 'stop' } catch { Step 'caught' }
                if ($ErrorActionPreference -ne 'Stop') { exit 9 }
                exit 7
                """;
            using var folder = new TestFolder();
            using var staged = ElevatedCommand.Stage(script, folder.Path)!;
            var (output, errors, exitCode) = Run(staged.Arguments);
            Assert.True(!errors.Contains("S=\"Error\"", StringComparison.Ordinal), "PowerShell reported an error:\n" + errors);
            Assert.Equal("step one;step caught;", output);
            Assert.True(exitCode == 7, $"exit code {exitCode}, stderr:\n{errors}");
        }

        /// <summary>
        /// Run (not elevated): a script with both kinds of quote, a backslash before a quote, <c>$</c> that must not be
        /// expanded early, and text outside ASCII comes through as written, and its <c>exit 7</c> is PowerShell's code.
        /// </summary>
        [FactOnWindows]
        public void QuotesDollarsAndNonAsciiSurviveAndTheExitCodeReturns()
        {
            const string script = """
                $name = 'Zoë "quoted" \" end'
                $literal = '$notExpanded'
                $both = "it's $name; `$escaped"
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                [Console]::Out.Write(($name, $literal, $both, 'Ünïcödé → ✓') -join '|')
                exit 7
                """;
            using var folder = new TestFolder();
            using var staged = ElevatedCommand.Stage(script, folder.Path)!;
            var (output, errors, exitCode) = Run(staged.Arguments);
            Assert.True(!errors.Contains("S=\"Error\"", StringComparison.Ordinal), "PowerShell reported an error:\n" + errors);
            Assert.Equal("Zoë \"quoted\" \\\" end|$notExpanded|it's Zoë \"quoted\" \\\" end; $escaped|Ünïcödé → ✓", output);
            Assert.True(exitCode == 7, $"exit code {exitCode}, stderr:\n{errors}");
        }
    }
}
