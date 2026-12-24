using System;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// Where Enhanced sleep stands on a device whose power button only the kernel's power events show (an untrusted
    /// model, see <see cref="PowerButtonOwnership.IsTrusted"/>), as the Settings rows say it.
    /// </summary>
    internal enum PowerButtonAccessState
    {
        /// <summary>Nothing to set up: a model whose button raw input hears, or the daemon owns the button through raw input.</summary>
        NotNeeded,
        /// <summary>This sign-in may follow the power button.</summary>
        Ready,
        /// <summary>The one-time administrator approval is still needed (the group, the permission, or both).</summary>
        NeedsSetup,
        /// <summary>Approved; the account's group membership counts from the next sign-in.</summary>
        NeedsSignOut,
    }

    /// <summary>How the one-time setup ended, for Enhanced sleep (the frame counter reads it as <see cref="FpsSetupResult"/>).</summary>
    internal enum PowerButtonAccessResult
    {
        /// <summary>Both done: the account is in the group and the permission is in place.</summary>
        Done,
        /// <summary>The admin prompt was turned down (or closed): nothing was changed.</summary>
        Declined,
        /// <summary>The account is still not in "Performance Log Users" (the permission may or may not be in place).</summary>
        MembershipFailed,
        /// <summary>The account is in the group, but the permission to read Windows' power events could not be given.</summary>
        GrantFailed,
        /// <summary>The script could not start, or ended some other way.</summary>
        Failed,
    }

    /// <summary>
    /// The pure part of letting Enhanced sleep follow the power button on the ROG Allys without an Xbox button and the
    /// Legion Go line-up, where the button never reaches raw input and the daemon reads Windows' power events instead (Microsoft-Windows-Kernel-Power,
    /// <c>PowerButtonTrace</c>). Windows lets only SYSTEM and Administrators turn those events on. Its rule for
    /// them is a binary security descriptor in the registry (<see cref="SecurityKey"/>, value <see cref="ProviderValue"/>);
    /// one more entry in it, allowing "Performance Log Users" the right to turn the provider on (<see cref="EnableRight"/>),
    /// lets members of that group do it too, with no restart. The account must also be in that group, which counts from
    /// the next sign-in: the same membership the frame counter needs (<see cref="FpsSetup"/>), so one prompt sets up both.
    /// Kept apart from the code that runs it so the scripts and the state can be checked without an Ally.
    /// </summary>
    internal static class PowerButtonAccess
    {
        /// <summary>Microsoft-Windows-Kernel-Power: its events say when the power button slept or woke the device.</summary>
        internal const string ProviderValue = "331c3b3a-2005-44c2-ac5e-77220c37d6b4";
        /// <summary>Where Windows keeps each event provider's access rule (under HKLM).</summary>
        internal const string SecurityKey = @"SYSTEM\CurrentControlSet\Control\WMI\Security";
        /// <summary>WMIGUID_NOTIFICATION, the "turn this provider on" right (SDDL "LO").</summary>
        internal const int EnableRight = 0x80;
        /// <summary>Under HKLM\SOFTWARE\Scarlett: the rule as it was before Scarlett first changed it, saved once.</summary>
        internal const string SavedValue = "SavedKernelPowerSecurity";
        private const string SaveKey = @"SOFTWARE\Scarlett";

        // ── Scripts (run elevated) ────────────────────────────────────────

        /// <summary>
        /// Shared by the grant and the revoke fragments: <c>Test-ScarlettPowerGrant</c> says whether a rule (bytes) lets
        /// the group turn the provider on; <c>Test-ScarlettPowerEntry</c> whether it holds Scarlett's own entry (the group,
        /// exactly that right). A rule without a discretionary list allows everyone.
        /// </summary>
        private static string Helpers => $$"""
            $kpKey = 'HKLM:\{{SecurityKey}}'
            $kpName = '{{ProviderValue}}'
            $kpGroup = '{{FpsSetup.PerfLogUsers}}'
            function Test-ScarlettPowerAce($ace, [bool]$exact) {
                if ($ace -isnot [System.Security.AccessControl.CommonAce]) { return $false }
                if ($ace.AceQualifier -ne [System.Security.AccessControl.AceQualifier]::AccessAllowed) { return $false }
                if ($ace.SecurityIdentifier.Value -ne $kpGroup) { return $false }
                if ($exact) { return $ace.AccessMask -eq {{EnableRight}} }
                return ($ace.AccessMask -band {{EnableRight}}) -eq {{EnableRight}}
            }
            function Test-ScarlettPowerGrant([byte[]]$bytes) {
                $sd = [System.Security.AccessControl.RawSecurityDescriptor]::new($bytes, 0)
                if ($null -eq $sd.DiscretionaryAcl) { return $true }
                foreach ($ace in $sd.DiscretionaryAcl) { if (Test-ScarlettPowerAce $ace $false) { return $true } }
                return $false
            }
            function Test-ScarlettPowerEntry([byte[]]$bytes) {
                $sd = [System.Security.AccessControl.RawSecurityDescriptor]::new($bytes, 0)
                if ($null -eq $sd.DiscretionaryAcl) { return $false }
                foreach ($ace in $sd.DiscretionaryAcl) { if (Test-ScarlettPowerAce $ace $true) { return $true } }
                return $false
            }
            """;

        /// <summary>
        /// Lets "Performance Log Users" turn on Microsoft-Windows-Kernel-Power, leaving <c>$grantOk</c> true or false.
        /// A fragment: it never exits and never throws. When the provider has no rule of its own, Windows' default rule
        /// applies, which already allows the group: nothing is written. When an entry for the group already carries the
        /// right, nothing is written either. Otherwise the rule as it is now is saved once under HKLM\SOFTWARE\Scarlett
        /// (an earlier save is never overwritten), the new rule is built in full and checked (it reads back as a rule
        /// and allows the group), and only then written in one go. Any error before the write leaves the rule as it
        /// was; a rule that doesn't read back right after the write is put back as it was. Then the rule is read again
        /// and <c>$grantOk</c> says whether it allows the group.
        /// </summary>
        internal static string GrantFragment() => $$"""
            $grantOk = $false
            try {
            {{Helpers}}
                $kpItem = Get-Item -LiteralPath $kpKey
                $kpOld = $kpItem.GetValue($kpName)
                if ($null -eq $kpOld) {
                    # No rule of its own: Windows' default rule applies, and it allows the group already.
                    $grantOk = $true
                } else {
                    if ($kpItem.GetValueKind($kpName) -ne [Microsoft.Win32.RegistryValueKind]::Binary) { throw 'the rule is not binary' }
                    $kpOld = [byte[]]$kpOld
                    $kpWrote = $false
                    if (-not (Test-ScarlettPowerGrant $kpOld)) {
                        $kpSd = [System.Security.AccessControl.RawSecurityDescriptor]::new($kpOld, 0)
                        $kpSid = [System.Security.Principal.SecurityIdentifier]::new($kpGroup)
                        $kpAce = [System.Security.AccessControl.CommonAce]::new([System.Security.AccessControl.AceFlags]::None, [System.Security.AccessControl.AceQualifier]::AccessAllowed, {{EnableRight}}, $kpSid, $false, $null)
                        $kpSd.DiscretionaryAcl.InsertAce($kpSd.DiscretionaryAcl.Count, $kpAce)
                        $kpNew = New-Object byte[] $kpSd.BinaryLength
                        $kpSd.GetBinaryForm($kpNew, 0)
                        if ($kpNew.Length -lt 20 -or -not (Test-ScarlettPowerGrant $kpNew)) { throw 'the new rule did not come out right' }
                        if (-not (Test-Path -LiteralPath 'HKLM:\{{SaveKey}}')) { New-Item -Path 'HKLM:\{{SaveKey}}' -Force | Out-Null }
                        if ($null -eq (Get-Item -LiteralPath 'HKLM:\{{SaveKey}}').GetValue('{{SavedValue}}')) {
                            New-ItemProperty -LiteralPath 'HKLM:\{{SaveKey}}' -Name '{{SavedValue}}' -PropertyType Binary -Value $kpOld | Out-Null
                        }
                        Set-ItemProperty -LiteralPath $kpKey -Name $kpName -Value $kpNew -Type Binary
                        $kpWrote = $true
                    }
                    try { $grantOk = [bool](Test-ScarlettPowerGrant ([byte[]](Get-Item -LiteralPath $kpKey).GetValue($kpName))) } catch { $grantOk = $false }
                    if (-not $grantOk -and $kpWrote) {
                        try { Set-ItemProperty -LiteralPath $kpKey -Name $kpName -Value $kpOld -Type Binary } catch { }
                    }
                }
            } catch { $grantOk = $false }
            """;

        /// <summary>
        /// Takes back what <see cref="GrantFragment"/> gave: removes only the entries for "Performance Log Users" with
        /// exactly the enable right, and leaves every other entry as it is. Leaves <c>$revokeOk</c> true when no such
        /// entry is left. A fragment: never exits, never throws; the new rule is built and checked before it is written.
        /// No setting offers it yet.
        /// </summary>
        internal static string RevokeFragment() => $$"""
            $revokeOk = $false
            try {
            {{Helpers}}
                $kpItem = Get-Item -LiteralPath $kpKey
                $kpOld = $kpItem.GetValue($kpName)
                if ($null -eq $kpOld) {
                    $revokeOk = $true
                } else {
                    if ($kpItem.GetValueKind($kpName) -ne [Microsoft.Win32.RegistryValueKind]::Binary) { throw 'the rule is not binary' }
                    $kpOld = [byte[]]$kpOld
                    $kpSd = [System.Security.AccessControl.RawSecurityDescriptor]::new($kpOld, 0)
                    $kpRemoved = $false
                    if ($null -ne $kpSd.DiscretionaryAcl) {
                        for ($kpI = $kpSd.DiscretionaryAcl.Count - 1; $kpI -ge 0; $kpI--) {
                            if (Test-ScarlettPowerAce ($kpSd.DiscretionaryAcl[$kpI]) $true) { $kpSd.DiscretionaryAcl.RemoveAce($kpI); $kpRemoved = $true }
                        }
                    }
                    if ($kpRemoved) {
                        $kpNew = New-Object byte[] $kpSd.BinaryLength
                        $kpSd.GetBinaryForm($kpNew, 0)
                        if ($kpNew.Length -lt 20 -or (Test-ScarlettPowerEntry $kpNew)) { throw 'the new rule did not come out right' }
                        Set-ItemProperty -LiteralPath $kpKey -Name $kpName -Value $kpNew -Type Binary
                    }
                    try { $revokeOk = -not (Test-ScarlettPowerEntry ([byte[]](Get-Item -LiteralPath $kpKey).GetValue($kpName))) } catch { $revokeOk = $false }
                }
            } catch { $revokeOk = $false }
            """;

        /// <summary>
        /// The one-time setup, run elevated: the player into "Performance Log Users" (<see cref="FpsSetup.MemberFragment"/>),
        /// the frame counter's trace rules for the player (<see cref="FpsSetup.TraceFragment"/>) and, when <paramref name="grant"/>,
        /// the power button permission. Each is tried whatever the others did. Exits <see cref="FpsSetup.MemberExit"/>
        /// (all done), <see cref="FpsSetup.NotMemberExit"/> (the group failed), <see cref="FpsSetup.GrantFailedExit"/>
        /// (only the permission failed) or <see cref="FpsSetup.NeitherExit"/>. The trace rules don't change the exit
        /// code: the app probes the trace afterwards, which is the frame counter's answer.
        /// <paramref name="part"/> runs after all of that and before the exit: another set-up riding along in the same
        /// prompt (download mode's screen-off, PanelOffSetupScript.RideAlongScript), which never exits and never throws.
        /// Empty, the script is exactly what it was without it. With <paramref name="run"/> the script also leaves its account
        /// of itself (<see cref="FpsSetup.ReportFragment"/>).
        /// </summary>
        internal static string SetupScript(string playerSid, bool grant, string part = "", string run = "") => $$"""
            $ErrorActionPreference = 'Stop'
            {{FpsSetup.MemberFragment(playerSid)}}
            {{FpsSetup.TraceFragment(playerSid)}}
            {{(grant ? GrantFragment() : "$grantOk = $true")}}{{(run.Length > 0 ? "\n" + FpsSetup.ReportFragment(run) : "")}}{{(part.Length > 0 ? "\n" + part : "")}}
            if ($memberOk -and $grantOk) { exit {{FpsSetup.MemberExit}} }
            if ($memberOk) { exit {{FpsSetup.GrantFailedExit}} }
            if ($grantOk) { exit {{FpsSetup.NotMemberExit}} }
            exit {{FpsSetup.NeitherExit}}
            """;

        /// <summary>The grant on its own, as a script: exits 0 when the rule allows the group at the end, else <see cref="FpsSetup.GrantFailedExit"/>.</summary>
        internal static string GrantScript() => $$"""
            $ErrorActionPreference = 'Stop'
            {{GrantFragment()}}
            if ($grantOk) { exit 0 }
            exit {{FpsSetup.GrantFailedExit}}
            """;

        /// <summary>The revoke on its own, as a script: exits 0 when Scarlett's entry is gone at the end, else 1.</summary>
        internal static string RevokeScript() => $$"""
            $ErrorActionPreference = 'Stop'
            {{RevokeFragment()}}
            if ($revokeOk) { exit 0 }
            exit 1
            """;

        /// <summary>
        /// What the device-control handoff adds when Scarlett takes the device: the player into "Performance Log Users"
        /// and the frame counter's trace rules for the player (when <paramref name="playerSid"/> is one; read by the app,
        /// unelevated, as for the Game Bar slot) and, when
        /// <paramref name="grant"/>, the power button permission. It must never fail the handoff: the fragments catch
        /// their own errors, never exit, and the whole is wrapped once more. Empty when there is nothing to add.
        /// </summary>
        /// <param name="run">When given, the player's part leaves its account of itself under this mark
        /// (<see cref="FpsSetup.ReportFragment"/>): what goes wrong here shows nowhere else.</param>
        internal static string HandoffScript(string? playerSid, bool grant, string run = "")
        {
            bool member = FpsSetup.IsSid(playerSid);
            if (!member && !grant) return "";
            return $$"""
                # Frame counter and Enhanced sleep access: never part of the handoff's result.
                try {
                {{(member ? FpsSetup.MemberFragment(playerSid!) : "")}}
                {{(member ? FpsSetup.TraceFragment(playerSid!) : "")}}
                {{(grant ? GrantFragment() : "")}}
                {{(member && run.Length > 0 ? (grant ? "" : "$grantOk = 'not asked'\n") + FpsSetup.ReportFragment(run) : "")}}
                } catch { }
                """;
        }

        // ── What a run means, and where things stand ──────────────────────

        /// <summary>
        /// What a setup run means. <paramref name="startError"/>: the Windows error when the elevated script could not
        /// be started (null when it started). <paramref name="exitCode"/>: its exit code when it ran.
        /// </summary>
        internal static PowerButtonAccessResult Result(int? startError, int? exitCode)
        {
            if (startError == FpsSetup.PromptDeclined) return PowerButtonAccessResult.Declined;
            if (startError != null) return PowerButtonAccessResult.Failed;
            return exitCode switch
            {
                FpsSetup.MemberExit => PowerButtonAccessResult.Done,
                FpsSetup.GrantFailedExit => PowerButtonAccessResult.GrantFailed,
                FpsSetup.NotMemberExit or FpsSetup.NeitherExit => PowerButtonAccessResult.MembershipFailed,
                _ => PowerButtonAccessResult.Failed,
            };
        }

        /// <summary>
        /// Whether a rule (the registry value's bytes) lets "Performance Log Users" turn the provider on: an allow
        /// entry for the group with the enable right, or no discretionary list at all. <paramref name="exists"/> false:
        /// the provider has no rule of its own and Windows' default rule, which allows the group, applies. Null when
        /// the bytes don't read as a rule.
        /// </summary>
        internal static bool? Allows(byte[]? rule, bool exists)
        {
            if (!exists) return true;
            if (rule == null || rule.Length == 0) return null;
            try
            {
                var sd = new RawSecurityDescriptor(rule, 0);
                if (sd.DiscretionaryAcl == null) return true;
                var group = new SecurityIdentifier(FpsSetup.PerfLogUsers);
                foreach (var entry in sd.DiscretionaryAcl)
                    if (entry is CommonAce ace && ace.AceQualifier == AceQualifier.AccessAllowed && ace.SecurityIdentifier == group
                        && (ace.AccessMask & EnableRight) == EnableRight) return true;
                return false;
            }
            catch { return null; }
        }

        /// <summary>
        /// Whether the daemon has to read Windows' power events on this device: one of the handhelds whose button may only
        /// be seen that way (<paramref name="traceFamily"/>: IPowerButton.NeedsTraceFamily, the Allys and the Legion Go
        /// line-up) and whose button raw input is not known to hear (<see cref="PowerButtonOwnership.IsTrusted"/>), or the
        /// developer override.
        /// </summary>
        internal static bool NeedsTrace(bool traceFamily, bool? modelHasXboxButton, bool traceOverride) =>
            traceOverride || (traceFamily && !PowerButtonOwnership.IsTrusted(modelHasXboxButton, traceOverride));

        /// <summary>
        /// Where Enhanced sleep stands. <paramref name="needsTrace"/>: <see cref="NeedsTrace"/>. <paramref name="daemon"/>:
        /// the running daemon's state (Unknown when none runs). <paramref name="allows"/>: <see cref="Allows"/> (null when
        /// the rule couldn't be read). <paramref name="tokenReady"/>: this sign-in is in the group (or is an
        /// administrator's), as the frame counter's Ready. <paramref name="member"/>: whether the account is in the
        /// group now, when that could be read; otherwise <paramref name="setupDone"/> (a setup worked before).
        /// </summary>
        internal static PowerButtonAccessState State(bool needsTrace, PowerButtonDaemonState daemon, bool? allows, bool tokenReady,
            bool? member, bool setupDone)
        {
            if (!needsTrace || daemon == PowerButtonDaemonState.Hid) return PowerButtonAccessState.NotNeeded;
            // A trace that runs proves the access, whatever the rule reads as.
            if (daemon is PowerButtonDaemonState.Trace or PowerButtonDaemonState.Listening) return PowerButtonAccessState.Ready;
            if (allows == false) return PowerButtonAccessState.NeedsSetup;
            if (tokenReady)
                // The rule unreadable and the daemon refused: the permission is what is missing.
                return allows == null && daemon == PowerButtonDaemonState.NoAccess ? PowerButtonAccessState.NeedsSetup : PowerButtonAccessState.Ready;
            return (member ?? setupDone) ? PowerButtonAccessState.NeedsSignOut : PowerButtonAccessState.NeedsSetup;
        }
    }
}
