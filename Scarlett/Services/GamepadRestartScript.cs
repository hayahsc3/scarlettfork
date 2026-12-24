using Scarlett.Services.Devices;

namespace Scarlett.Services
{
    /// <summary>
    /// The scripts <see cref="GamepadRestart"/> runs elevated (the setup's Step function comes from the elevated runner).
    /// Pure, so the tests can hold the Ally's to the text it always had.
    /// </summary>
    internal static class GamepadRestartScript
    {
        internal const string RestartTask = "ScarlettRestartController", OffTask = "ScarlettControllerOff", OnTask = "ScarlettControllerOn";

        /// <summary>Switches the gamepad on (in case it was left off) and removes the three tasks.</summary>
        internal static string Remove => $$"""
            Start-ScheduledTask -TaskName '{{OnTask}}' -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
            foreach ($t in '{{RestartTask}}', '{{OffTask}}', '{{OnTask}}') { Unregister-ScheduledTask -TaskName $t -Confirm:$false -ErrorAction SilentlyContinue }
            exit 0
            """;

        /// <summary>
        /// Finds the gamepad's HID collection (IG_ in its id: the XInput gamepad) on the handheld's controller
        /// (<paramref name="ids"/>), takes the USB interface above it, refuses an interface the handheld keeps on
        /// (<see cref="GamepadInterfaceIds.KeepInterfaces"/>), and registers three tasks that restart, disable and enable
        /// that interface with pnputil, elevated, for this user; the enable task also at each sign-in. The tasks hold that
        /// interface's instance id as found now. For the Ally (its parent is the interface, nothing kept) the script is the
        /// one it always was, character for character.
        /// conhost --headless: no console window flashes over the game when they run.
        /// </summary>
        internal static string Setup(string user, GamepadInterfaceIds ids, string restartTask, string offTask, string onTask)
        {
            string quotedUser = user.Replace("'", "''");
            string parent = ids.ThroughXusb
                ? $$"""
                    $parent = $null
                    $node = $pad.InstanceId
                    foreach ($hop in 1..{{ids.ParentHops}}) {
                        $node = (Get-PnpDeviceProperty -InstanceId $node -KeyName 'DEVPKEY_Device_Parent').Data
                        if (-not $node) { break }
                        if ($node -match '{{ids.UsbPattern}}') { $parent = $node; break }
                    }
                    if (-not $parent) { Step 'no-gamepad'; exit 2 }
                    """
                : $$"""
                    $parent = (Get-PnpDeviceProperty -InstanceId $pad.InstanceId -KeyName 'DEVPKEY_Device_Parent').Data
                    if (-not $parent -or $parent -notmatch '{{ids.UsbPattern}}') { Step 'no-gamepad'; exit 2 }
                    """;
            if (ids.KeepPattern is string keep) parent += $$"""

                if ($parent -match '{{keep}}') { Step 'shared-interface'; exit 2 }
                """;
            return $$"""
                $ErrorActionPreference = 'Stop'
                Step 'find'
                $pad = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match '{{ids.HidPattern}}' } | Select-Object -First 1
                if (-not $pad) { Step 'no-gamepad'; exit 2 }
                {{parent}}
                Step "found $parent"
                $principal = New-ScheduledTaskPrincipal -UserId '{{quotedUser}}' -LogonType Interactive -RunLevel Highest
                $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
                function Pnp($verb) { New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless pnputil.exe /$verb `"$parent`"" }
                Register-ScheduledTask -TaskName '{{restartTask}}' -Action (Pnp 'restart-device') -Principal $principal -Settings $settings -Force | Out-Null
                Register-ScheduledTask -TaskName '{{offTask}}' -Action (Pnp 'disable-device') -Principal $principal -Settings $settings -Force | Out-Null
                $logon = New-ScheduledTaskTrigger -AtLogOn -User '{{quotedUser}}'
                Register-ScheduledTask -TaskName '{{onTask}}' -Action (Pnp 'enable-device') -Trigger $logon -Principal $principal -Settings $settings -Force | Out-Null
                exit 0
                """;
        }
    }
}
