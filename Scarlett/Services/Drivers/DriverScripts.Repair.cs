using System;

namespace Scarlett.Services.Drivers
{
    internal static partial class DriverScripts
    {
        /// <summary>
        /// Deletes a device's own graphics driver and installs the maker's again, for a damaged one (asked for by the user
        /// 2026-12-22). One elevated script that needs nothing from Scarlett once it has started, since the screen can be
        /// black and Scarlett gone meanwhile.
        /// <para>
        /// Before anything is removed: the maker's package copied and checked, a copy of the driver in use kept, the
        /// package unpacked and its display driver found, naming this device, with every signature in it valid. Any of
        /// these missing ends it with nothing changed (codes 10 to 14 and 50 to 55).
        /// </para>
        /// <para>
        /// Removed: only packages of the display class, by AMD, whose INF names this device, and none another graphics
        /// device uses. The stored copies not in use go first and the one in use last, so Windows can't fall back on one of
        /// them in between. Lenovo's extension package (its screen tuning for this handheld) and AMD's component packages are
        /// of other classes and stay in Windows' store, where Windows applies them again with the new driver; the package's
        /// display driver also names them, so a missing one comes back. The package's other parts (audio) aren't touched, because its display driver is installed with
        /// pnputil and not by its installer. If that leaves the device without a working driver, the kept copy goes back.
        /// </para>
        /// <para>
        /// A restart asked for halfway doesn't end it: the new driver is added all the same. Where Windows then only puts it
        /// on the device at the restart, the script ends with code 56; the driver is in Windows' store and the only one of
        /// AMD's for this device, and Scarlett reads the device after the restart and offers the kept copy if it doesn't work.
        /// </para>
        /// Null when a value can't safely go into a script.
        /// </summary>
        internal static string? Repair(DriverPackage package, InstalledDevice device, string downloaded, Guid run, string holdFile)
        {
            if (package.Source != DriverSource.Lenovo || package.Kind != DriverKind.Graphics || package.Sha256 is not { } sha || !Hex64.IsMatch(sha)) return null;
            if (Quoted(downloaded) is not { } file || Quoted(holdFile) is not { } hold || ItemHeader(new DriverOffer(package, device)) is not { } header) return null;
            return Folders(run) + header + $$"""
                $item = 'repair'
                $hold = {{hold}}
                $display = '4d36e968-e325-11ce-bfc1-08002be10318'

                """ + RepairFunctions + "try {\n" + CheckedCopy(package, sha, file) + RepairSteps;
        }

        private const string RepairFunctions = """
            # Before anything is removed: nothing has changed, and nothing of this is left behind.
            function Stop-Repair([int]$code, [string]$why) {
                Result "failed=$why"
                Result "end=$code"
                if ($script:copy) { Remove-Item -LiteralPath $script:copy.dir -Recurse -Force -ErrorAction SilentlyContinue }
                if ($stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
                exit $code
            }
            # The INF has a line for this device: one of its IDs, whole, at the end of the line.
            function Names([string]$inf) {
                $text = [IO.File]::ReadAllText($inf)
                foreach ($id in $ids) { if ($text -match ('(?im),[ \t]*' + [regex]::Escape($id) + '[ \t]*(;.*)?\r?$')) { return $true } }
                return $false
            }
            # A driver package of the display class, as its INF says.
            function Shows([string]$inf) { [IO.File]::ReadAllText($inf) -match "(?im)^[ \t]*ClassGUID[ \t]*=[ \t]*\{$display\}" }
            # On a driver of the maker's, without a problem.
            function Works($state) { $null -ne $state -and $state.problem -eq 0 -and $state.inf -like 'oem*.inf' }
            # The new driver is in Windows' store and only the restart is missing. Not for a driver that is on and fails.
            function Waits($state) { $script:due -and $script:added -and ($null -eq $state -or $state.problem -in -1, 14, 21, 38 -or $state.inf -notlike 'oem*.inf') }
            # This attempt put its driver on the device: Windows took it, and the device has its version, or a restart is due first.
            function Fits($state, [string]$want) {
                if (-not $script:placed -or $null -eq $state -or $state.inf -notlike 'oem*.inf') { return $false }
                if ($script:due) { return ($state.problem -in 0, 14) }
                return ($state.problem -eq 0 -and $state.version -eq $want)
            }
            # Up to a minute by the clock: the device is away while its driver changes.
            function Wait-Fits([string]$want) {
                $clock = [Diagnostics.Stopwatch]::StartNew()
                $now = Look $device
                while ($clock.Elapsed.TotalSeconds -lt 60 -and -not (Fits $now $want)) { Start-Sleep -Seconds 2; $now = Look $device }
                Result "now=$($now.version)"
                Result "problem=$($now.problem)"
                return $now
            }
            # Installs a driver from its INF, by force if Windows doesn't choose it itself. Never throws.
            function Put([string]$inf, [string]$id, [string]$want) {
                $script:placed = $false
                try {
                    & pnputil.exe /add-driver $inf /install | Out-Null
                    Result "add=$LASTEXITCODE"
                    # 259: added, and no device took it by itself.
                    if ($LASTEXITCODE -in 0, 259, 3010) { $script:added = $true }
                    if ($LASTEXITCODE -in 0, 3010) { $script:placed = $true }
                    if ($LASTEXITCODE -eq 3010) { $script:due = $true }
                    & pnputil.exe /scan-devices | Out-Null
                    if ($script:placed) {
                        $now = Wait-Fits $want
                        if (Fits $now $want) { return $now }
                    }
                    $forced = InstallKept $id $inf
                    Result "force=$forced"
                    if ($forced -isnot [string]) { $script:placed = $true; $script:added = $true }
                    if ($forced -eq 3010) { $script:due = $true }
                    return (Wait-Fits $want)
                } catch { Result "error=$($_.Exception.Message)"; return (Look $device) }
            }
            $script:due = $false
            $script:added = $false
            $script:placed = $false
            $script:copy = $null
            $stage = $null

            """;

        private const string RepairSteps = """
            # Awake until this script ends, even if Scarlett closes.
            try {
                $temp = $env:TEMP, $env:TMP
                $env:TEMP = $staging; $env:TMP = $staging
                Add-Type -Namespace Scarlett -Name Awake -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);'
                [void][Scarlett.Awake]::SetThreadExecutionState([uint32]2147483649)
            } catch { Result 'awake=failed' } finally { $env:TEMP, $env:TMP = $temp }
            # The package unpacked, the copy of the driver in use and Windows' own.
            if ((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($root))).AvailableFreeSpace -lt 8GB) { Stop-Repair 51 'room' }

            $filter = "DeviceID='" + $device.Replace('\', '\\') + "'"
            $entity = Get-CimInstance Win32_PnPEntity -Filter $filter | Select-Object -First 1
            $present = Get-CimInstance Win32_PnPSignedDriver -Filter $filter | Select-Object -First 1
            $ids = @(@($entity.HardwareID) + @($entity.CompatibleID) | Where-Object { $_ -match '&DEV_' })
            if ($ids.Count -eq 0 -or $present.InfName -notlike 'oem*.inf') { Stop-Repair 52 'no driver of the maker in use' }

            # AMD's display drivers in Windows' store that name this device.
            $stored = @(Get-WindowsDriver -Online | Where-Object {
                $_.ProviderName -like 'Advanced Micro Devices*' -and (Shows $_.OriginalFileName) -and (Names $_.OriginalFileName) })
            if (@($stored | Where-Object { $_.Driver -eq $present.InfName }).Count -ne 1) { Stop-Repair 52 "$($present.InfName) isn't AMD's display driver for this device" }
            # Other graphics devices, connected or not (an external one): their driver stays.
            $chip = ($device.Split('&') | Select-Object -First 2) -join '&'
            $shown = @(Get-PnpDevice -Class Display)
            if (@($shown | Where-Object { $_.InstanceId -eq $device }).Count -ne 1) { Stop-Repair 1 'the graphics devices could not be read' }
            $others = @($shown | Where-Object { -not $_.InstanceId.StartsWith($chip, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object {
                (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data } | Where-Object { $_ })
            if ($others -contains $present.InfName) { Stop-Repair 53 'another graphics device uses it' }
            $old = @($stored | Where-Object { $_.Driver -ne $present.InfName -and $others -notcontains $_.Driver })

            # Unpacked only: Lenovo's own switch for it. The folder must not be there yet.
            $open = Join-Path $stage 'open'
            $unpack = Start-Process -FilePath $file -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /EXTRACT=YES /DIR=`"$open`"" -PassThru -WindowStyle Hidden
            $null = $unpack.Handle # or its exit code isn't kept
            if (-not $unpack.WaitForExit(600000)) { & taskkill.exe /PID $unpack.Id /T /F | Out-Null; Stop-Repair 50 'unpacking took too long' }
            if ($unpack.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $open)) { Stop-Repair 50 "not unpacked ($($unpack.ExitCode))" }
            $found = @(Get-ChildItem -LiteralPath $open -Recurse -Filter *.inf -File | Where-Object {
                (Shows $_.FullName) -and (Names $_.FullName) })
            if ($found.Count -ne 1) { Stop-Repair 50 "$($found.Count) display drivers for this device in the package" }
            $new = $found[0]
            $text = [IO.File]::ReadAllText($new.FullName)
            $exact = $ids | Where-Object { $text.IndexOf($_, [StringComparison]::OrdinalIgnoreCase) -ge 0 } | Select-Object -First 1
            if ($text -notmatch '(?im)^[ \t]*DriverVer[ \t]*=[ \t]*[^,\r\n]+,[ \t]*([\d.]+)') { Stop-Repair 50 'no version in the package' }
            $want = $Matches[1]
            # Whole: every file the INF installs is there.
            if ($text -notmatch '(?ims)^\[SourceDisksFiles\][ \t]*\r?\n(.*?)(^\[|\z)') { Stop-Repair 50 'no file list in the package' }
            $needs = @($Matches[1] -split "`n" | ForEach-Object { ($_ -split ';')[0] } | Where-Object { $_ -match '=' } | ForEach-Object { ($_ -split '=')[0].Trim().Trim('"') })
            $has = @(Get-ChildItem -LiteralPath $new.DirectoryName -Recurse -File | ForEach-Object { $_.Name })
            $missing = @($needs | Where-Object { $has -notcontains $_ })
            if ($needs.Count -eq 0 -or $missing.Count -gt 0) { Stop-Repair 50 "files missing in the package: $($missing.Count) of $($needs.Count)" }
            $catalogs = @(Get-ChildItem -LiteralPath $new.DirectoryName -Recurse -Filter *.cat -File)
            if ($catalogs.Count -eq 0 -or @($catalogs | Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -ne 'Valid' }).Count -gt 0) { Stop-Repair 50 'a signature in the package' }

            $script:copy = KeepCopy $device $present @($entity.HardwareID) $title $version
            if (-not $script:copy) { Stop-Repair 52 'no copy of the driver in use' }
            # Copies earlier repairs left (a restart finished them) of this same driver: one is enough while it works.
            if ($present -and (Look $device).problem -eq 0) {
                foreach ($d in @(Get-ChildItem -LiteralPath $backups -Directory -ErrorAction SilentlyContinue | Where-Object { $_.FullName -ne $script:copy.dir })) {
                    try {
                        $m = Get-Content -LiteralPath (Join-Path $d.FullName 'backup.json') -Raw | ConvertFrom-Json
                        if ($m.instanceId -eq $device -and $m.version -eq $present.DriverVersion) { Remove-Item -LiteralPath $d.FullName -Recurse -Force }
                    } catch { }
                }
            }
            RestorePoint "Scarlett: before repairing the graphics driver"
            if (Test-Path -LiteralPath $hold) { Stop-Repair 55 'held' }
            } catch { Stop-Repair 1 "$($_.Exception.Message)" }

            # From here on something is removed: every way out below ends with a driver installed, or says there is none.
            Result 'installing=1'
            foreach ($o in $old) { try { & pnputil.exe /delete-driver $o.Driver | Out-Null; Result "removed $($o.Driver) $($o.Version)=$LASTEXITCODE" } catch { Result "removed $($o.Driver)=error" } }
            $gone = -1
            try { & pnputil.exe /delete-driver $present.InfName /uninstall /force | Out-Null; $gone = $LASTEXITCODE } catch { Result "error=$($_.Exception.Message)" }
            Result "removed $($present.InfName) $($present.DriverVersion)=$gone"
            if ($gone -eq 3010) { $script:due = $true }
            elseif ($gone -ne 0 -and (Works (Look $device))) { Stop-Repair 54 "pnputil $gone" }

            $code = 22
            $now = Put $new.FullName $exact $want
            if (Fits $now $want) { $code = 0 }
            # The kept copy would be refused the same way, and could be chosen over the new one at the restart.
            elseif (Waits $now) { $code = 56 }
            else {
                Result 'putback=1'
                $now = Put $script:copy.inf $script:copy.hardwareId ([string]$present.DriverVersion)
                if (Fits $now ([string]$present.DriverVersion)) { $code = 21 }
            }
            Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
            if ($script:due) { if ($code -eq 0) { $code = 3010 } elseif ($code -eq 21) { $code = 23 } }
            # The copy stays for Put back until the new driver is known to work.
            if ($code -eq 0) { Remove-Item -LiteralPath $script:copy.dir -Recurse -Force -ErrorAction SilentlyContinue }
            Result "end=$code"
            exit $code

            """;
    }
}
