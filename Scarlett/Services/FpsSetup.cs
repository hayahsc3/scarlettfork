using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services
{
    /// <summary>How the frame counter's one-time setup ended (<see cref="FpsService.SetupAsync"/>).</summary>
    public enum FpsSetupResult
    {
        /// <summary>The frame counter works now: the trace could be started right after the setup.</summary>
        Ready,
        /// <summary>The trace is still refused, but the account is in "Performance Log Users": it counts from the next sign-in.</summary>
        NeedsSignOut,
        /// <summary>The admin prompt was turned down (or closed): nothing was changed.</summary>
        Declined,
        /// <summary>The prompt was approved, but the trace is still refused and the account is not in the group (or the script could not run).</summary>
        Failed,
    }

    /// <summary>Why the frame counter's setup failed, as far as it can be told: each has its own words for the player.</summary>
    public enum FpsSetupProblem
    {
        None,
        /// <summary>The approved command never ran, or was ended before it was done: security software or a policy.</summary>
        Stopped,
        /// <summary>It ran, but Windows refused to change its trace permissions even to an administrator.</summary>
        Refused,
        /// <summary>The permissions are in place, and Windows still refuses the trace.</summary>
        StillRefused,
        /// <summary>Not about access: Windows has no room for another trace, or something else holds Scarlett's.</summary>
        Busy,
        /// <summary>Anything else; the Windows error says what.</summary>
        Other,
    }

    /// <summary>How a setup ended, and for one that failed why (<paramref name="Error"/>: Windows' number for it, 0 when there is none).</summary>
    public readonly record struct FpsSetupOutcome(FpsSetupResult Result, FpsSetupProblem Problem = FpsSetupProblem.None, int Error = 0);

    /// <summary>
    /// What the elevated script said about itself (<see cref="FpsSetup.ReportFragment"/>): the steps that worked and, for one
    /// that didn't, PowerShell's name for the failure and Windows' number. No names, no messages: it goes in the log.
    /// </summary>
    /// <param name="Text">All of it, for the log.</param>
    /// <param name="Rules">How each of the four trace rules went: "ok", or the step and the failure. One "start …" more when Windows' key for them couldn't be made.</param>
    internal sealed record FpsSetupReport(string Text, IReadOnlyList<string> Rules)
    {
        /// <summary>All four trace rules allow the player.</summary>
        public bool RulesInPlace => Rules.Count == 1 + FrameEvents.ProviderGuids.Count && Rules.All(r => r == "ok");

        /// <summary>
        /// Windows refused a change: a rule could be read and built but not written (or didn't stay), or access was denied
        /// outright. A rule that couldn't be made sense of is not that.
        /// </summary>
        public bool Refused => Rules.Any(r => r.StartsWith("write ", StringComparison.Ordinal) || r.StartsWith("check ", StringComparison.Ordinal)
            || r.StartsWith("start ", StringComparison.Ordinal) || r.EndsWith(" 80070005", StringComparison.Ordinal) || r.EndsWith(" 8013150A", StringComparison.Ordinal));

        /// <summary>The account is in the group, as far as the script could tell.</summary>
        public bool GroupOk => Text.Split(';').Contains("group=ok");

        /// <summary>The report of the run <paramref name="run"/>, or null when the value is missing or is an earlier run's.</summary>
        public static FpsSetupReport? Read(string? value, string run)
        {
            if (value == null || run.Length == 0 || !value.StartsWith("run=" + run + ";", StringComparison.Ordinal)) return null;
            string text = value[(value.IndexOf(';') + 1)..];
            string rules = text.Split(';').FirstOrDefault(p => p.StartsWith("trace=", StringComparison.Ordinal))?["trace=".Length..] ?? "";
            return new(text, rules.Split(',', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    /// <summary>
    /// The pure part of the frame counter's setup: the script run as administrator, what its end means, and the status
    /// the overlay settings show. Kept apart from <see cref="FpsService"/> so it can be checked without Windows.
    /// </summary>
    internal static class FpsSetup
    {
        /// <summary>
        /// "Performance Log Users": its members may trace under Windows' default rule, from their next sign-in. Enhanced
        /// sleep needs it; for the frame counter it is the fallback when the trace's own rules couldn't be written.
        /// </summary>
        internal const string PerfLogUsers = "S-1-5-32-559";

        /// <summary>The setup script's exit code when everything it was asked to do is done (the account is in the group).</summary>
        internal const int MemberExit = 0;
        /// <summary>The setup script's exit code when the account is still not in the group at the end.</summary>
        internal const int NotMemberExit = 3;
        /// <summary>
        /// The setup script's exit code when the account is in the group but Enhanced sleep's permission to follow the
        /// power button (PowerButtonAccess, asked for on some ROG Allys) could not be given. The frame counter is set up.
        /// </summary>
        internal const int GrantFailedExit = 4;
        /// <summary>The setup script's exit code when neither the group nor the power button permission worked.</summary>
        internal const int NeitherExit = 5;

        /// <summary>Windows' ERROR_CANCELLED: the admin prompt was answered No (or closed).</summary>
        internal const int PromptDeclined = 1223;

        private static readonly Regex SidPattern = new(@"^S-1-\d+(-\d+)+$", RegexOptions.CultureInvariant);

        /// <summary>Whether this is a security identifier as Windows writes one (nothing else ever goes into the script).</summary>
        internal static bool IsSid(string? sid) => sid != null && SidPattern.IsMatch(sid);

        /// <summary>
        /// Adds the player's account, by its security identifier, to "Performance Log Users", then checks that it is
        /// there, leaving <c>$memberOk</c> true or false and <c>$memberWhy</c> with what went wrong (<see cref="WhyFragment"/>).
        /// A fragment, part of a larger elevated script: it never exits and never throws, so what follows it still runs.
        /// The identifier comes from the app, unelevated: the elevated session may be another account (a standard user
        /// approving the prompt with an administrator's password), and it is the player who needs to be in the group. An
        /// account already there is left as it is. Membership is read through the WinNT provider by identifier, which
        /// neither depends on the group's name in the Windows language nor fails on members Get-LocalGroupMember can't
        /// resolve (Microsoft Entra accounts); Add-LocalGroupMember is tried first and the WinNT provider after it. Where
        /// that provider can't be read (PowerShell's constrained language mode allows no .NET calls), Windows' own word on
        /// the add counts. The whole script is PowerButtonAccess.SetupScript; the device-control handoff carries it too.
        /// </summary>
        internal static string MemberFragment(string playerSid)
        {
            if (!IsSid(playerSid)) throw new ArgumentException("Not a security identifier: " + playerSid, nameof(playerSid));
            return $$"""
                $memberOk = $false
                try {
                {{WhyFragment}}
                    $memberWhy = 'not there'
                    $player = '{{playerSid}}'
                    $memberAdded = $false
                    $groupName = $null
                    try {
                        $groupSid = New-Object System.Security.Principal.SecurityIdentifier('{{PerfLogUsers}}')
                        $groupName = $groupSid.Translate([System.Security.Principal.NTAccount]).Value.Split('\')[-1]
                    } catch { $memberWhy = Get-ScarlettWhy $_ }
                    # True or false; nothing when the group can't be read this way.
                    function Test-Member {
                        try {
                            $group = [ADSI]('WinNT://' + $env:COMPUTERNAME + '/' + $groupName + ',group')
                            foreach ($member in @($group.Invoke('Members'))) {
                                $bytes = $member.GetType().InvokeMember('objectSid', 'GetProperty', $null, $member, $null)
                                if ((New-Object System.Security.Principal.SecurityIdentifier($bytes, 0)).Value -eq $player) { return $true }
                            }
                            return $false
                        } catch { return $null }
                    }
                    if (-not (Test-Member)) {
                        try { Add-LocalGroupMember -SID '{{PerfLogUsers}}' -Member $player; $memberAdded = $true }
                        catch {
                            $memberWhy = Get-ScarlettWhy $_
                            if ($memberWhy -like 'MemberExists*') { $memberAdded = $true }
                            else { try { ([ADSI]('WinNT://' + $env:COMPUTERNAME + '/' + $groupName + ',group')).Add('WinNT://' + $player); $memberAdded = $true } catch { } }
                        }
                    }
                    $memberNow = Test-Member
                    if ($null -eq $memberNow) { $memberOk = $memberAdded } else { $memberOk = $memberNow }
                    if ($memberOk) { $memberWhy = 'ok' }
                } catch { $memberOk = $false }
                """;
        }

        /// <summary>
        /// <c>Get-ScarlettWhy</c>: a failure as the report carries it (<see cref="FpsSetupReport"/>), PowerShell's name for
        /// it and Windows' number, such as <c>System.UnauthorizedAccessException 80070005</c>. Never the message: that is in the
        /// player's language and can hold an account or computer name.
        /// </summary>
        internal const string WhyFragment = """
            function Get-ScarlettWhy($failure) {
                $id = (([string]$failure.FullyQualifiedErrorId) -split ',')[0] -replace '[^A-Za-z0-9. ]', ''
                if ($id -match '^.{61}') { $id = $id -replace '^(.{60}).*$', '$1' }
                return ($id + ' ' + ('{0:X8}' -f [int]$failure.Exception.HResult))
            }
            """;

        /// <summary>
        /// Windows' default trace rule as Windows ships it, for a Windows where it is missing from the registry: what
        /// applies to an identifier without a rule of its own. Only ever the base of a rule for one of our four
        /// identifiers; never written as the default.
        /// </summary>
        internal const string ShippedDefaultRule =
            "01000480040100001401000000000000140000000200f00009000000000014000018000001010000000000010000000000001400ff0f1200"
            + "01010000000000051200000000001400ff0f120001010000000000051300000000001400ff0f120001010000000000051400000000001800"
            + "ff0f12000102000000000005200000002002000000001800e50e00000102000000000005200000002f020000000018000400000001020000"
            + "00000005200000002e0200000000180000180000010200000000000f02000000010000000000380000180000010a00000000000f03000000"
            + "00040000edbcf6bb8f9c42393f0e01deb04f76a20d37b90053696b202bf740740bc1c2f90102000000000005200000002002000001020000"
            + "000000052000000020020000";

        /// <summary>
        /// Lets the player's account run the frame counter's trace at once (<see cref="FrameEvents"/>), leaving
        /// <c>$traceOk</c> true only when all four rules allow it at the end, and <c>$traceWhy</c> with how each went.
        /// Windows keeps a trace access rule per identifier, as a binary security descriptor under
        /// HKLM\SYSTEM\CurrentControlSet\Control\WMI\Security, and applies a change to one at once; a change to the default
        /// rule only counts after a restart, so the default rule is never touched. For the session's identifier
        /// (<see cref="FrameEvents.SessionRights"/>) and each provider's (<see cref="FrameEvents.ProviderRights"/>): the
        /// rule it has, or else a copy of the default rule (which is what applies to it now, and keeps everyone the default
        /// allows; <see cref="ShippedDefaultRule"/> where Windows has lost it), gets one allow entry for the player with
        /// exactly those rights. An existing rule that already allows the player is left as it is. The new rule is built in
        /// full and checked (it reads back as a rule and allows the player) before it is written in one go, then read
        /// again; one that doesn't read back right is put back as it was (or removed, when there was none).
        /// The rule is read and extended as plain bytes, not through .NET's classes: PowerShell's constrained language mode
        /// (an App Control or AppLocker policy) refuses those even to an administrator, and allows this.
        /// A fragment, part of a larger elevated script: it never exits and never throws, and one rule failing doesn't
        /// stop the others. Nothing compiled, nothing downloaded. The identifier comes from the app, unelevated, as for
        /// <see cref="MemberFragment"/>, which comes before it (<see cref="WhyFragment"/>).
        /// </summary>
        internal static string TraceFragment(string playerSid)
        {
            if (!IsSid(playerSid)) throw new ArgumentException("Not a security identifier: " + playerSid, nameof(playerSid));
            return $$"""
                $traceOk = $false
                try {
                    $traceWhy = @()
                    $ftKey = 'HKLM:\SYSTEM\CurrentControlSet\Control\WMI\Security'
                    $ftPlayer = [byte[]]@({{SidBytes(playerSid)}})
                    $ftDefault = '{{FrameEvents.DefaultRuleGuid}}'
                    # A number of 2 or 4 bytes, low byte first; and back.
                    function Read-ScarlettNumber([byte[]]$bytes, [int]$at, [int]$size) {
                        $number = 0
                        for ($i = $size - 1; $i -ge 0; $i--) { $number = $number * 256 + $bytes[$at + $i] }
                        return $number
                    }
                    function Get-ScarlettBytes([int]$number, [int]$size) {
                        for ($i = 0; $i -lt $size; $i++) { [byte](($number -shr (8 * $i)) -band 255) }
                    }
                    # Where the rule's allow list starts and ends, and whether it allows the player these rights already.
                    function Read-ScarlettFrameRule([byte[]]$bytes, [int]$rights) {
                        if ($bytes.Count -lt 20 -or $bytes[0] -ne 1 -or ($bytes[3] -band 128) -eq 0) { throw 'not a rule' }
                        $start = Read-ScarlettNumber $bytes 16 4
                        # No list at all: everyone is allowed.
                        if (($bytes[2] -band 4) -eq 0 -or $start -eq 0) { return @{ Start = 0; End = 0; Allows = $true } }
                        if ($start -lt 20 -or $start + 8 -gt $bytes.Count) { throw 'not a rule' }
                        $allows = $false
                        $at = $start + 8
                        $count = Read-ScarlettNumber $bytes ($start + 4) 2
                        for ($entry = 0; $entry -lt $count; $entry++) {
                            if ($at + 8 -gt $bytes.Count) { throw 'not a rule' }
                            $size = Read-ScarlettNumber $bytes ($at + 2) 2
                            if ($size -lt 8 -or $at + $size -gt $bytes.Count) { throw 'not a rule' }
                            # An allow entry (0) for the player, that isn't only for what's below (inherit only, 8).
                            if ($bytes[$at] -eq 0 -and ($bytes[$at + 1] -band 8) -eq 0 -and $size -eq 8 + $ftPlayer.Count) {
                                $same = ((Read-ScarlettNumber $bytes ($at + 4) 2) -band $rights) -eq $rights
                                for ($i = 0; $same -and $i -lt $ftPlayer.Count; $i++) { $same = $bytes[$at + 8 + $i] -eq $ftPlayer[$i] }
                                if ($same) { $allows = $true }
                            }
                            $at += $size
                        }
                        # The size the list gives itself must hold its entries, and end within the rule.
                        $listEnd = $start + (Read-ScarlettNumber $bytes ($start + 2) 2)
                        if ($listEnd -lt $at -or $listEnd -gt $bytes.Count) { throw 'not a rule' }
                        return @{ Start = $start; End = $at; Allows = $allows }
                    }
                    # The same rule with one more entry at the end of its list: the player, exactly these rights.
                    function Add-ScarlettFrameEntry([byte[]]$bytes, [int]$rights) {
                        $rule = Read-ScarlettFrameRule $bytes $rights
                        $start = $rule.Start
                        $listEnd = $start + (Read-ScarlettNumber $bytes ($start + 2) 2)
                        $size = 8 + $ftPlayer.Count
                        if ($rule.End - $start + $size -gt 65535) { throw 'the rule is full' }
                        $entry = @(0, 0) + @(Get-ScarlettBytes $size 2) + @(Get-ScarlettBytes $rights 4) + @($ftPlayer)
                        $head = @($bytes[0..($rule.End - 1)])
                        $new = $head + $entry
                        if ($listEnd -lt $bytes.Count) { $new += @($bytes[$listEnd..($bytes.Count - 1)]) }
                        $new = [byte[]]$new
                        # The list is longer now and holds one more; what lies behind it moved.
                        $length = @(Get-ScarlettBytes ($rule.End - $start + $size) 2)
                        $count = @(Get-ScarlettBytes ((Read-ScarlettNumber $bytes ($start + 4) 2) + 1) 2)
                        $new[$start + 2] = $length[0]; $new[$start + 3] = $length[1]
                        $new[$start + 4] = $count[0]; $new[$start + 5] = $count[1]
                        foreach ($field in 4, 8, 12) {
                            $offset = Read-ScarlettNumber $bytes $field 4
                            if ($offset -ge $listEnd) {
                                $moved = @(Get-ScarlettBytes ($offset + $new.Count - $bytes.Count) 4)
                                for ($i = 0; $i -lt 4; $i++) { $new[$field + $i] = $moved[$i] }
                            }
                        }
                        return , $new
                    }
                    # The value as bytes, or nothing when there is none.
                    function Get-ScarlettFrameRule([string]$name) {
                        if (@((Get-Item -LiteralPath $ftKey).Property) -notcontains $name) { return $null }
                        $value = (Get-ItemProperty -LiteralPath $ftKey -Name $name).$name
                        if ($value -isnot [byte[]]) { throw 'the rule is not binary' }
                        return , $value
                    }
                    try { if (-not (Test-Path -LiteralPath $ftKey)) { New-Item -Path $ftKey | Out-Null } }
                    catch { $traceWhy += ('start ' + (Get-ScarlettWhy $_)) }
                    $ftRules = [ordered]@{
                        '{{FrameEvents.SessionGuid}}' = {{FrameEvents.SessionRights}}
                        '{{FrameEvents.DxgiGuid}}' = {{FrameEvents.ProviderRights}}
                        '{{FrameEvents.D3D9Guid}}' = {{FrameEvents.ProviderRights}}
                        '{{FrameEvents.DxgKrnlGuid}}' = {{FrameEvents.ProviderRights}}
                    }
                    $ftAllowed = 0
                    foreach ($ftName in @($ftRules.Keys)) {
                        $ftRights = [int]$ftRules[$ftName]
                        $ftOld = $null
                        $ftWrote = $false
                        $ftStep = 'read'
                        try {
                            $ftOld = Get-ScarlettFrameRule $ftName
                            $ftBase = $ftOld
                            # No rule of its own: the default applies, and a change to the default only counts after a restart.
                            if ($null -eq $ftBase) { $ftBase = Get-ScarlettFrameRule $ftDefault }
                            if ($null -eq $ftBase) { $ftBase = [byte[]]@({{HexBytes(ShippedDefaultRule)}}) }
                            $ftStep = 'build'
                            $ftAllows = (Read-ScarlettFrameRule $ftBase $ftRights).Allows
                            if ($null -eq $ftOld -or -not $ftAllows) {
                                $ftNew = $ftBase
                                if (-not $ftAllows) { $ftNew = Add-ScarlettFrameEntry $ftBase $ftRights }
                                if (-not (Read-ScarlettFrameRule $ftNew $ftRights).Allows) { throw 'the new rule did not come out right' }
                                $ftStep = 'write'
                                $ftWrote = $true
                                Set-ItemProperty -LiteralPath $ftKey -Name $ftName -Value ([byte[]]$ftNew) -Type Binary
                            }
                            $ftStep = 'check'
                            $ftNow = Get-ScarlettFrameRule $ftName
                            if ($null -eq $ftNow -or -not (Read-ScarlettFrameRule $ftNow $ftRights).Allows) { throw 'the rule does not allow the player' }
                            $ftAllowed++
                            $traceWhy += 'ok'
                        } catch {
                            $traceWhy += ($ftStep + ' ' + (Get-ScarlettWhy $_))
                            if ($ftWrote) {
                                try {
                                    if ($null -eq $ftOld) { Remove-ItemProperty -LiteralPath $ftKey -Name $ftName }
                                    else { Set-ItemProperty -LiteralPath $ftKey -Name $ftName -Value ([byte[]]$ftOld) -Type Binary }
                                } catch { }
                            }
                        }
                    }
                    $traceOk = $ftAllowed -eq $ftRules.Count
                } catch { $traceOk = $false }
                """;
        }

        /// <summary>A security identifier as the bytes Windows keeps it in, as numbers with commas between for a script.</summary>
        internal static string SidBytes(string sid)
        {
            string[] parts = sid.Split('-'); // S, revision, authority, then each part of the account's number
            var bytes = new List<byte> { byte.Parse(parts[1], CultureInfo.InvariantCulture), checked((byte)(parts.Length - 3)) };
            ulong authority = ulong.Parse(parts[2], CultureInfo.InvariantCulture);
            for (int shift = 40; shift >= 0; shift -= 8) bytes.Add((byte)(authority >> shift));
            for (int i = 3; i < parts.Length; i++)
            {
                uint part = uint.Parse(parts[i], CultureInfo.InvariantCulture);
                for (int shift = 0; shift < 32; shift += 8) bytes.Add((byte)(part >> shift));
            }
            return string.Join(",", bytes);
        }

        private static string HexBytes(string hex) => string.Join(",", Convert.FromHexString(hex));

        /// <summary>Under HKLM\SOFTWARE\Scarlett, which only an administrator can write: what the last setup said about itself.</summary>
        internal const string ReportKey = @"SOFTWARE\Scarlett", ReportValue = "FrameSetupReport";

        /// <summary>A mark for one run of the script (<see cref="ReportFragment"/>).</summary>
        internal static string NewRun() => Guid.NewGuid().ToString("N")[..8];

        /// <summary>
        /// Leaves the script's account of itself where the app reads it (<see cref="FpsSetupReport"/>): an elevated command's
        /// output can't be read back, and its exit code says little. <paramref name="run"/> marks this run, so an earlier
        /// one's is never taken for it. After the other fragments; never exits, never throws.
        /// </summary>
        internal static string ReportFragment(string run)
        {
            if (!run.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Not a run's mark: " + run, nameof(run));
            return $$"""
                try {
                    if (-not (Test-Path -LiteralPath 'HKLM:\{{ReportKey}}')) { New-Item -Path 'HKLM:\{{ReportKey}}' | Out-Null }
                    Set-ItemProperty -LiteralPath 'HKLM:\{{ReportKey}}' -Name '{{ReportValue}}' -Value ('run={{run}};mode=' + $ExecutionContext.SessionState.LanguageMode + ';group=' + $memberWhy + ';trace=' + ($traceWhy -join ',') + ';power=' + $grantOk)
                } catch { }
                """;
        }

        /// <summary>Windows' errors that mean there is no room for one more trace (or trace buffer), and that ours exists already.</summary>
        internal const int NoSystemResources = 1450, AlreadyExists = 183;

        /// <summary>
        /// What a setup run comes to, the reason included. <paramref name="traceError"/>: what the app's probe of the trace
        /// said afterwards (0: it works). A probe that failed for another reason than access decides before the group does:
        /// a sign-out wouldn't help with that.
        /// </summary>
        internal static FpsSetupOutcome Outcome(int? startError, int? exitCode, FpsSetupReport? report, int traceError, bool? memberNow)
        {
            var result = Result(startError, exitCode, traceError == 0, memberNow);
            if (result is FpsSetupResult.Declined or FpsSetupResult.Ready) return new(result);
            if (traceError != AccessDenied) return Untraceable(traceError);
            return result == FpsSetupResult.Failed ? Failure(startError, exitCode, report) : new(result);
        }

        /// <summary>
        /// Why a setup whose <see cref="Result"/> is Failed did, the trace still being refused (5).
        /// </summary>
        private static FpsSetupOutcome Failure(int? startError, int? exitCode, FpsSetupReport? report)
        {
            // -1: Scarlett itself couldn't put the command together or start it, with no word from Windows.
            if (startError is int error) return error > 0 ? new(FpsSetupResult.Failed, FpsSetupProblem.Stopped, error) : new(FpsSetupResult.Failed, FpsSetupProblem.Other);
            if (report != null)
                return new(FpsSetupResult.Failed, report.RulesInPlace ? FpsSetupProblem.StillRefused : report.Refused ? FpsSetupProblem.Refused : FpsSetupProblem.Other, AccessDenied);
            // One of the script's own exit codes: it came to its end, but could leave no report either.
            bool ended = exitCode is MemberExit or NotMemberExit or GrantFailedExit or NeitherExit;
            return new(FpsSetupResult.Failed, ended ? FpsSetupProblem.Refused : FpsSetupProblem.Stopped, exitCode ?? 0);
        }

        /// <summary>Windows' ERROR_ACCESS_DENIED: what an account without the trace's rights gets.</summary>
        internal const int AccessDenied = 5;

        /// <summary>The trace fails for a reason that has nothing to do with access: no setup would help.</summary>
        internal static FpsSetupOutcome Untraceable(int traceError) =>
            new(FpsSetupResult.Failed, traceError is NoSystemResources or AlreadyExists ? FpsSetupProblem.Busy : FpsSetupProblem.Other, traceError);

        /// <summary>
        /// What a setup run means. <paramref name="startError"/>: the Windows error when the elevated script could not
        /// be started (null when it started). <paramref name="exitCode"/>: its exit code when it ran. <paramref name="mayTrace"/>:
        /// the app's probe of the trace afterwards, which decides whatever the script says. <paramref name="memberNow"/>:
        /// the app's own unelevated reading of the group, when it could tell; otherwise the script's word for it.
        /// </summary>
        internal static FpsSetupResult Result(int? startError, int? exitCode, bool mayTrace, bool? memberNow = null)
        {
            if (startError == PromptDeclined) return FpsSetupResult.Declined;
            if (mayTrace) return FpsSetupResult.Ready;
            // The group only needs a sign-out; a power button permission that failed alongside is not the frame counter's failure.
            bool memberByScript = startError == null && exitCode is MemberExit or GrantFailedExit;
            return (memberNow ?? memberByScript) ? FpsSetupResult.NeedsSignOut : FpsSetupResult.Failed;
        }

        /// <summary>
        /// ok (this account may trace now: the reader runs, or a probe passed) / signin (it may not yet, but the account
        /// is in the group: it counts from the next sign-in, and one more approval turns it on now) / setup (the one-time
        /// step is needed). <paramref name="member"/>: whether the account is in the group, when that could be read;
        /// otherwise whether a setup worked before (<paramref name="setupDone"/>).
        /// </summary>
        internal static string Status(bool mayTrace, bool? member, bool setupDone) =>
            mayTrace ? "ok" : (member ?? setupDone) ? "signin" : "setup";
    }
}
