using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Windows PowerShell for the tests, with a time limit. Every test that starts PowerShell does it here.</summary>
    internal static class TestPowerShell
    {
        internal static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

        /// <summary>For the check: asking for a command PowerShell doesn't have makes it look through every module, which is slow the first time.</summary>
        internal static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(5);

        internal static readonly string Program = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

        /// <summary>Runs a script file, with the test's own folder as the current one: a relative path can't lead to anybody's files.</summary>
        internal static (int Code, string Output, string Errors) Run(string file, string folder, TimeSpan limit, params string[] arguments)
        {
            var start = new ProcessStartInfo(Program) { WorkingDirectory = folder };
            foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file }.Concat(arguments)) start.ArgumentList.Add(argument);
            return Run(start, Path.GetFileName(file), limit);
        }

        internal static (int Code, string Output, string Errors) Run(ProcessStartInfo start, string name, TimeSpan limit)
        {
            start.UseShellExecute = false;
            start.CreateNoWindow = start.RedirectStandardOutput = start.RedirectStandardError = true;
            // The build runs from PowerShell 7, whose module folders Windows PowerShell can't load from; without them it finds its own.
            start.Environment.Remove("PSModulePath");
            using var process = Process.Start(start)!;
            // Both streams at once: reading one to the end first could leave PowerShell stuck writing the other.
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            bool ended = process.WaitForExit((int)limit.TotalMilliseconds);
            if (!ended)
            {
                process.Kill(); // this one process, nothing it may have started and nothing else by its name
                process.WaitForExit(10_000);
            }
            // Something the script started can hold the streams open after it.
            bool read = Task.WaitAll(new Task[] { output, errors }, 10_000);
            string text = read ? output.Result + errors.Result : "(its output could not be read to the end)";
            Assert.True(ended, $"{name} was still running after {limit.TotalSeconds:0} seconds, so it was ended. It may be waiting for something that never comes. Its output:\n{text}");
            return (process.ExitCode, read ? output.Result : text, read ? errors.Result : "");
        }
    }

    /// <summary>
    /// Runs a script of the app's without letting it out of the test's folder. The tests run on GitHub as administrator, so a line
    /// added to a script later must stop the test, not happen. Two things see to that. While it runs, the commands that write or
    /// delete files are functions that look at the path they were really given and end the script when it isn't below the folder
    /// (<see cref="Guards"/>). Before it runs, PowerShell's own parser reads it, and anything those functions couldn't stop is
    /// refused (<see cref="Checker"/>): other commands without a stand-in, programs by their path, .NET calls, and names only
    /// known when it runs. Anything the check doesn't know is refused.
    /// </summary>
    internal static class HarmlessScript
    {
        /// <summary>What a script ended by <see cref="Guards"/> leaves in its output, before the command and the path.</summary>
        internal const string Ended = "Outside the test's folder:";

        private static readonly string[] Guarded = { "New-Item", "Copy-Item", "Set-Content", "Add-Content", "Remove-Item" };

        /// <summary>Checks a script and runs it with <paramref name="root"/>\Program Files as Program Files; its exit code and what it printed.</summary>
        /// <param name="stubs">Functions that stand in for the commands that would touch the device.</param>
        /// <param name="at">The file it runs from.</param>
        internal static (int Code, string Output) Run(string root, string script, string? stubs = null, string? at = null)
        {
            var (code, output) = RunEach(root, stubs, at ?? Path.Combine(root, "run.ps1"), script)[0];
            Assert.False(code == 99 || output.Contains(Ended, StringComparison.Ordinal), "The script was ended: it was about to write or delete outside the test's folder.\n" + output);
            return (code, output);
        }

        /// <summary>The same for several, also when the test's functions end one. None runs unless all may. Four at a time, from files of their own beside <paramref name="at"/>, so none may need what another did.</summary>
        internal static (int Code, string Output)[] RunEach(string root, string? stubs, string at, params string[] scripts)
        {
            OnlyIfHarmless(root, stubs, scripts);
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            if (scripts.Length == 1) return new[] { RunChecked(root, stubs, at, scripts[0]) };
            return scripts.Select((script, i) => (Script: script, File: Path.ChangeExtension(at, $"{i:000}.ps1"))).AsParallel().AsOrdered().WithDegreeOfParallelism(4)
                .Select(run => RunChecked(root, stubs, run.File, run.Script)).ToArray();
        }

        /// <summary>Several with the same stand-ins, each in a test folder of its own, so they can change files side by side. Checked together, since the check takes longer than a run.</summary>
        internal static (int Code, string Output)[] RunInFolders(string? stubs, params (string Root, string Script)[] runs)
        {
            OnlyIfHarmless(runs[0].Root, stubs, runs.Select(r => r.Script).ToArray());
            var ran = runs.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(r => RunChecked(r.Root, stubs, Path.Combine(r.Root, "run.ps1"), r.Script)).ToArray();
            foreach (var (code, output) in ran) Assert.False(code == 99 || output.Contains(Ended, StringComparison.Ordinal), "A script was ended: it was about to write or delete outside its folder.\n" + output);
            return ran;
        }

        private static void OnlyIfHarmless(string root, string? stubs, string[] scripts)
        {
            string refused = string.Join("\n", Refusals(root, stubs, scripts).Where(r => r.Length > 0));
            Assert.True(refused.Length == 0, "The script was not run: it does something here that could reach past the test's folder.\n" + refused
                + "\nGive the test a stand-in for it, or, when it can't change anything anywhere, add it to the lists in HarmlessScript.");
        }

        private static (int Code, string Output) RunChecked(string root, string? stubs, string file, string script)
        {
            File.WriteAllText(file, Guards(root) + Checked(script, stubs), new UTF8Encoding(true));
            var (code, output, errors) = TestPowerShell.Run(file, root, TestPowerShell.Limit);
            Assert.True(code != 98, "The stand-ins were not in place, so the script was not run.");
            return (code, output + errors);
        }

        /// <summary>What each script may not do here, by script; empty for one that may run. Nothing in them is run.</summary>
        internal static string[] Refusals(string root, string? stubs, params string[] scripts)
        {
            string folder = Path.Combine(root, "check-" + Guid.NewGuid().ToString("N")), toRead = Path.Combine(folder, "scripts"), guards = Guards(root);
            Directory.CreateDirectory(toRead);
            // One that could act while it is read isn't given to the parser at all.
            for (int i = 0; i < scripts.Length; i++) File.WriteAllText(Path.Combine(toRead, $"{i:000}.ps1"), guards + (ActsWhenRead(scripts[i]) ? "" : Checked(scripts[i], stubs)), new UTF8Encoding(true));
            string checker = Path.Combine(folder, "check.ps1");
            File.WriteAllText(checker, Checker, new UTF8Encoding(true));
            var (code, output, errors) = TestPowerShell.Run(checker, root, TestPowerShell.CheckLimit, "-Folder", toRead, "-Skip", $"{guards.Length}", "-StandIns", string.Join(",", StandIns(stubs).DefaultIfEmpty("none")));
            var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
            // Only a check that came to its end counts.
            Assert.True(code == 0 && lines.Count > 0 && lines[^1] == $"checked {scripts.Length}", $"The scripts could not be checked, so none was run (exit code {code}):\n{output}{errors}");
            Directory.Delete(folder, recursive: true);
            return scripts.Select((s, i) => ActsWhenRead(s) ? "a using or configuration line, which can act while the script is only read"
                : string.Join("\n", lines.Where(l => l.StartsWith($"{i:000}\t", StringComparison.Ordinal)).Select(l => l[4..]))).ToArray();
        }

        /// <summary>What PowerShell's parser says about a script, one mistake a line; empty when it reads it. The script isn't run.</summary>
        internal static string ParseErrors(string script)
        {
            Assert.False(ActsWhenRead(script), "The script has a using or configuration line, which can act while it is only read, so it wasn't.");
            string folder = Directory.CreateTempSubdirectory("scarlett-parse-").FullName, file = Path.Combine(folder, "script.ps1"), parser = Path.Combine(folder, "parse.ps1");
            try
            {
                File.WriteAllText(file, script, new UTF8Encoding(true));
                File.WriteAllText(parser, """
                    param([string]$File)
                    $errors = $null
                    [void][System.Management.Automation.Language.Parser]::ParseFile($File, [ref]$null, [ref]$errors)
                    $errors | ForEach-Object { "$($_.Extent.StartLineNumber): $($_.Message)" }
                    'read'
                    """);
                var (code, output, errors) = TestPowerShell.Run(parser, folder, TestPowerShell.Limit, "-File", file);
                Assert.True(code == 0 && output.TrimEnd().EndsWith("read", StringComparison.Ordinal), $"The script could not be read (exit code {code}):\n{output}{errors}");
                return output.TrimEnd()[..^4].Trim();
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        /// <summary>"using module" loads the module, and "configuration" others, while the parser reads the script. Looked for as text, with and without its comments.</summary>
        internal static bool ActsWhenRead(string script) => new[] { script, Regex.Replace(script, "<#.*?#>", " ", RegexOptions.Singleline) }
            .Any(s => Regex.IsMatch(s, @"\busing\b[^;'""]*?\b(module|assembly|namespace)\b|\bconfiguration\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

        private static string[] StandIns(string? stubs) => Regex.Matches(stubs ?? "", @"^function ([\w.-]+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToArray();

        /// <summary>What the check reads and what runs, after <see cref="Guards"/>: the stand-ins, a look that every one of them is in place, and the script.</summary>
        private static string Checked(string script, string? stubs) => $$"""
            {{stubs}}
            foreach ($name in @({{string.Join(", ", Guarded.Concat(StandIns(stubs)).Select(s => $"'{s}'"))}})) { if ((Get-Command $name -ErrorAction SilentlyContinue).CommandType -ne 'Function') { exit 98 } }

            """ + script;

        /// <summary>
        /// Goes in front of every script: the commands that write or delete files, with only the parameters the scripts use. Each
        /// works out the path it was given and hands it to PowerShell's own command, or ends the script with 99: not with an error,
        /// which a catch or -ErrorAction would hide.
        /// </summary>
        private static string Guards(string root) => $$"""
            $env:ProgramFiles = '{{Quoted(Path.Combine(root, "Program Files"))}}'
            function EndScript([string]$why) {
                [Console]::Error.WriteLine("{{Ended}} $why")
                exit 99
            }
            function InTestFolder([string]$command, [string]$path) {
                $full = ''
                # Only an absolute path on a drive, without wildcards. A file from Get-ChildItem given as text is only its name, as in the app.
                try { if ($path -match '^[A-Za-z]:\\[^:*?\[\]]+$') { $full = [IO.Path]::GetFullPath($path).TrimEnd('\') } } catch { $full = '' }
                # Windows drops dots and spaces at a name's end, so such a path may not be what it says.
                if ($full -match '[. ](\\|$)' -or -not $full.StartsWith('{{Quoted(root)}}\', [StringComparison]::OrdinalIgnoreCase)) { EndScript "$command on '$path'" }
                $full
            }
            function New-Item {
                [CmdletBinding(PositionalBinding = $false)]
                param([Parameter(Position = 0)][string]$Path, [string]$ItemType, [switch]$Force)
                $with = @{} + $PSBoundParameters
                $with['Path'] = InTestFolder 'New-Item' $Path
                if (@('File', 'Directory') -notcontains $ItemType) { EndScript "New-Item makes a '$ItemType', which can lead there" }
                Microsoft.PowerShell.Management\New-Item @with
            }
            function Copy-Item {
                [CmdletBinding(PositionalBinding = $false)]
                param([string]$LiteralPath, [string]$Destination, [switch]$Force)
                $with = @{} + $PSBoundParameters
                $with['Destination'] = InTestFolder 'Copy-Item' $Destination
                Microsoft.PowerShell.Management\Copy-Item @with
            }
            {{Writer("Set-Content")}}
            {{Writer("Add-Content")}}
            function Remove-Item {
                [CmdletBinding(PositionalBinding = $false)]
                param([Parameter(Position = 0)][string]$LiteralPath, [Parameter(ValueFromPipeline = $true)][object]$InputObject, [switch]$Recurse, [switch]$Force)
                process {
                    $path = $LiteralPath
                    if ($InputObject -is [IO.FileSystemInfo]) { $path = $InputObject.FullName } elseif ($null -ne $InputObject) { $path = "$InputObject" }
                    $with = @{} + $PSBoundParameters
                    $with.Remove('InputObject')
                    $with['LiteralPath'] = InTestFolder 'Remove-Item' $path
                    Microsoft.PowerShell.Management\Remove-Item @with
                }
            }

            """;

        /// <summary>For between single quotes. In full: TEMP can be in Windows' short form (RUNNER~1), and a folder that exists then gets its long names, as in the guards.</summary>
        private static string Quoted(string path) => Path.GetFullPath(path).Replace("'", "''");

        private static string Writer(string command) => $$"""
            function {{command}} {
                [CmdletBinding(PositionalBinding = $false)]
                param([Parameter(Position = 0)][string]$LiteralPath, [Parameter(Position = 1, ValueFromPipeline = $true)][object]$Value, [string]$Encoding)
                begin { $with = @{} + $PSBoundParameters; $with['LiteralPath'] = InTestFolder '{{command}}' $LiteralPath; $all = @() }
                process { $all += $Value }
                end { $with['Value'] = $all; Microsoft.PowerShell.Management\{{command}} @with }
            }
            """;

        private const string Checker = """
            param([string]$Folder, [int]$Skip, [string]$StandIns)
            $ErrorActionPreference = 'Stop'
            $stubs = @($StandIns -split ',' | Where-Object { $_ -ne 'none' })

            # The commands a script may use as they are, since they change nothing, with the parameters it may give them.
            $harmless = @{
                'Join-Path' = ''; 'Split-Path' = ''; 'Test-Path' = 'LiteralPath'; 'Get-Item' = 'LiteralPath Force'
                'Get-ChildItem' = 'LiteralPath Filter File Directory Force Recurse'; 'Get-Content' = 'LiteralPath Raw'
                'Get-FileHash' = 'LiteralPath Algorithm'; 'Select-String' = 'LiteralPath SimpleMatch Quiet'
                'Where-Object' = ''; 'ForEach-Object' = ''; 'Select-Object' = 'First'; 'Sort-Object' = 'Descending'; 'Out-Null' = ''; 'Add-Member' = 'PassThru'
                'ConvertFrom-Json' = ''; 'ConvertTo-Json' = ''; 'Get-Date' = ''; 'Get-Command' = ''
            }
            $methods = @('ToString', 'Substring', 'Trim', 'StartsWith', 'AddDays', 'Split', 'IndexOf', 'WaitOne', 'WaitForExit')
            $statics = @('[IO.Path]::GetFileName', '[IO.Path]::GetPathRoot', '[IO.File]::ReadAllText', '[regex]::Escape', '[Math]::Max', '[Math]::Min', '[Diagnostics.Stopwatch]::StartNew', '[guid]::NewGuid', '[Runtime.InteropServices.Marshal]::GetLastWin32Error')
            # From types the script itself compiles: with a stand-in for Add-Type there is no such type to call.
            if ($stubs -contains 'Add-Type') { $statics += '[ScarlettNewDev]::UpdateDriverForPlugAndPlayDevices', '[Scarlett.Awake]::SetThreadExecutionState' }
            $types = @('string', 'int', 'uint32', 'ordered', 'pscustomobject', 'void', 'ref')
            $never = @('TypeDefinitionAst', 'BaseCtorInvokeMemberExpressionAst', 'UsingStatementAst', 'ConfigurationDefinitionAst', 'DynamicKeywordStatementAst', 'AttributeAst')
            # Setting one of these fails, and the script goes on with what PowerShell has in it ($home: the user's folder).
            $fixed = @(Get-Variable | Where-Object { "$($_.Options)" -match 'ReadOnly|Constant' } | ForEach-Object { $_.Name }) + 'PSDefaultParameterValues'

            function Kind($a) { if ($null -eq $a) { '' } else { $a.GetType().Name } }

            function Refuse($a, [string]$why) {
                [Console]::Out.WriteLine("$case`tline $([Math]::Max(1, $a.Extent.StartLineNumber - $before)): ${why}: $(($a.Extent.Text -split "`r?`n")[0].Trim())")
            }

            # A variable's name without its scope.
            function Plain($v) { $v.VariablePath.UserPath -replace '^(script|global|local|private):', '' }

            function LeftNames($a) {
                switch (Kind $a) {
                    'VariableExpressionAst' { Plain $a }
                    'ConvertExpressionAst' { LeftNames $a.Child }
                    'ArrayLiteralAst' { foreach ($e in $a.Elements) { LeftNames $e } }
                }
            }

            function CheckSet($a, $names) {
                foreach ($n in $names) {
                    if ($fixed -contains $n) { Refuse $a "`$$n can't be set, so it keeps PowerShell's own value" }
                    if ($n -eq 'env:ProgramFiles') { Refuse $a 'ProgramFiles is the test''s to set' }
                }
            }

            function HasMember($a) { return $null -ne $a.Find({ param($x) $x -is [System.Management.Automation.Language.MemberExpressionAst] }, $true) }

            # "& $block": only a function's own [scriptblock] parameter, never set again, and only ever given a block written out.
            function IsOwnBlock($c) {
                $v = $c.CommandElements[0]
                if ($c.CommandElements.Count -ne 1 -or (Kind $v) -ne 'VariableExpressionAst') { return $false }
                $f = $c.Parent
                while ($f -and (Kind $f) -ne 'FunctionDefinitionAst') { $f = $f.Parent }
                if (-not $f) { return $false }
                $name = Plain $v
                if (@($f.Parameters | Where-Object { $_ -and (Plain $_.Name) -eq $name -and $_.StaticType -eq [scriptblock] -and -not $_.DefaultValue }).Count -ne 1) { return $false }
                foreach ($s in $all) { if ((Kind $s) -eq 'AssignmentStatementAst' -and @(LeftNames $s.Left) -contains $name) { return $false } }
                foreach ($call in $all) {
                    if ((Kind $call) -ne 'CommandAst' -or $call.GetCommandName() -ne $f.Name) { continue }
                    for ($i = 1; $i -lt $call.CommandElements.Count; $i++) {
                        if (@('ConstantExpressionAst', 'ScriptBlockExpressionAst') -notcontains (Kind $call.CommandElements[$i])) { return $false }
                    }
                }
                return $true
            }

            # Folders for temporary files, which no command here uses, and PowerShell's own modules, set in just these words.
            function IsHarmlessVariable($v) {
                @('env:ProgramFiles', 'env:TEMP', 'env:TMP') -contains $v.VariablePath.UserPath -or $v.Parent.Extent.Text -eq '$env:PSModulePath = Join-Path $PSHOME ''Modules'''
            }

            # At the top level, or in a try there, or straight in the block a top-level call of the script's own function is given (RunItem 0 { function Discard ... }).
            function AtTop($f) {
                $block = $f.Parent
                if ((Kind $block.Parent) -eq 'TryStatementAst' -and [object]::ReferenceEquals($block.Parent.Body, $block)) { $block = $block.Parent.Parent }
                if ((Kind $block) -ne 'NamedBlockAst') { return $false }
                $holder = $block.Parent.Parent
                if (-not $holder) { return $true }
                $call = $holder.Parent
                return ((Kind $call) -eq 'CommandAst' -and $own -contains $call.GetCommandName() -and (Kind $call.Parent.Parent) -eq 'NamedBlockAst' -and -not $call.Parent.Parent.Parent.Parent)
            }

            # Remembered: looking for a name PowerShell doesn't have is slow, and scripts share theirs.
            $looked = @{}
            function InPowerShell([string]$name) {
                if (-not $looked.ContainsKey($name)) { $looked[$name] = $null -ne (Get-Command $name -ErrorAction SilentlyContinue) }
                return $looked[$name]
            }

            function CheckFunction($f) {
                if ($stubs -contains $f.Name) { return } # counted below
                if ($f.IsWorkflow -or $f.Name -notmatch '^[A-Za-z][\w-]*$') { Refuse $f 'a function whose name the check cannot follow' }
                elseif ($guards.ContainsKey($f.Name) -or (InPowerShell $f.Name)) { Refuse $f "PowerShell or the test already has a $($f.Name), which would run wherever this one isn't in place" }
                if (-not (AtTop $f)) { Refuse $f 'a function inside something else, which is only there some of the time' }
            }

            function CheckCommand($c) {
                $name = $c.GetCommandName()
                if ("$($c.InvocationOperator)" -eq 'Dot') { Refuse $c 'something run with a dot'; return }
                if (-not $name) {
                    if (-not (IsOwnBlock $c)) { Refuse $c 'a command whose name is only known when it runs' }
                    return
                }
                if ($name -match '[\\/:]') { Refuse $c "$name is started by its path, past any stand-in"; return }
                if ($stubs -contains $name -or $own -contains $name) { return }
                if ($guards.ContainsKey($name)) { $takes = $guards[$name] }
                elseif ($harmless.ContainsKey($name)) { $takes = $harmless[$name] -split ' ' }
                else { Refuse $c "$name has no stand-in and isn't on the list of harmless commands"; return }
                foreach ($e in $c.CommandElements) {
                    if ((Kind $e) -eq 'CommandParameterAst' -and $e.ParameterName -ne 'ErrorAction' -and $takes -notcontains $e.ParameterName) { Refuse $c "$name with -$($e.ParameterName), which isn't on its list" }
                }
                # "ForEach-Object Delete" calls each one's Delete.
                if (@('Where-Object', 'ForEach-Object') -contains $name -and ($c.CommandElements.Count -ne 2 -or (Kind $c.CommandElements[1]) -ne 'ScriptBlockExpressionAst')) { Refuse $c "$name with something other than a { } block" }
            }

            function CheckCall($m) {
                if ((Kind $m.Member) -ne 'StringConstantExpressionAst') { Refuse $m 'a method whose name is only known when it runs'; return }
                $method = $m.Member.Value
                if ($m.Static) {
                    $call = "[$($m.Expression.TypeName.FullName)]::$method"
                    if ($statics -notcontains $call) { Refuse $m "$call isn't on the list of harmless .NET calls" }
                }
                # A file has a Replace too, so only this one, which no file could do.
                elseif ($methods -notcontains $method -and -not $m.Extent.Text.EndsWith(".Replace('\', '\\')")) { Refuse $m ".$method() isn't on the list of harmless .NET calls" }
            }

            $checked = 0
            foreach ($file in @(Get-ChildItem -LiteralPath $Folder -Filter *.ps1 -File | Sort-Object Name)) {
                $case = $file.BaseName
                $tokens = $null
                $faults = $null
                $tree = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$faults)
                $before = @([IO.File]::ReadAllText($file.FullName).Substring(0, $Skip) -split "`n").Count - 1
                foreach ($f in @($faults)) { if ($f) { [Console]::Out.WriteLine("$case`tline $($f.Extent.StartLineNumber - $before): it doesn't parse: $(($f.Message -split "`r?`n")[0])") } }
                # The test's own functions in front are the same for every script; everything after them is checked.
                $guards = @{}
                foreach ($f in $tree.FindAll({ param($x) $x -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $x.Extent.StartOffset -lt $Skip }, $true)) {
                    $guards[$f.Name] = @(@($f.Parameters) + @($f.Body.ParamBlock.Parameters) | Where-Object { $_ } | ForEach-Object { Plain $_.Name })
                }
                $all = @($tree.FindAll({ param($x) $x.Extent.StartOffset -ge $Skip }, $true))
                $own = @($all | Where-Object { (Kind $_) -eq 'FunctionDefinitionAst' } | ForEach-Object { $_.Name })
                # A stand-in the script defines again would no longer be the test's.
                foreach ($stub in $stubs) { if (@($own | Where-Object { $_ -eq $stub }).Count -gt 1) { Refuse $tree "the stand-in $stub is defined twice" } }
                if ($tree.ScriptRequirements) { Refuse $tree 'a #requires line' }
                foreach ($a in $all) {
                    $kind = Kind $a
                    if ($never -contains $kind) { Refuse $a "a $($kind -replace 'Ast$')" }
                    switch ($kind) {
                        'CommandAst' { CheckCommand $a }
                        'InvokeMemberExpressionAst' { CheckCall $a }
                        'FunctionDefinitionAst' { CheckFunction $a }
                        'FileRedirectionAst' { if ($a.Location.Extent.Text -ne '$null') { Refuse $a 'output sent to a file' } }
                        'VariableExpressionAst' {
                            if ($a.Splatted) { Refuse $a 'parameters only known when it runs' }
                            if ((Plain $a) -eq 'PSDefaultParameterValues') { Refuse $a 'parameters for commands, also for the ones the test''s functions call' }
                            if ($a.VariablePath.IsDriveQualified -and -not (IsHarmlessVariable $a)) { Refuse $a 'a variable that is a drive''s' }
                        }
                        'AssignmentStatementAst' {
                            if (HasMember $a.Left) { Refuse $a 'a property set on an object' }
                            CheckSet $a @(LeftNames $a.Left)
                        }
                        'ForEachStatementAst' { CheckSet $a @(Plain $a.Variable) }
                        'ParameterAst' { CheckSet $a @(Plain $a.Name) }
                        'UnaryExpressionAst' { if ("$($a.TokenKind)" -match 'PlusPlus|MinusMinus' -and (HasMember $a.Child)) { Refuse $a 'a property set on an object' } }
                        'TypeConstraintAst' {
                            $type = $a.TypeName.FullName
                            # A catch only names what it catches.
                            if ($types -notcontains $type -and (Kind $a.Parent) -ne 'CatchClauseAst' -and -not ($type -eq 'scriptblock' -and (Kind $a.Parent) -eq 'ParameterAst')) { Refuse $a "a conversion to [$type]" }
                        }
                        'BinaryExpressionAst' { if ("$($a.Operator)" -eq 'As' -and -not ($a.Right.Extent.Text -eq '[type]' -and (Kind $a.Left) -eq 'StringConstantExpressionAst')) { Refuse $a 'a conversion with -as' } }
                    }
                }
                $checked++
            }
            [Console]::Out.WriteLine("checked $checked")
            """;
    }
}
