using System;
using System.Globalization;
using System.Linq;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The steps of the screen-off set-up, in order. Each is the script's exit code when it fails (and its name, in lower
    /// case, what the set-up records as its result), so the log says where it stopped.
    /// </summary>
    internal enum PanelOffSetupStep
    {
        Done = 0,
        /// <summary>Not a 64-bit Windows on x64: the bundled driver is built for nothing else. Nothing changed.</summary>
        Architecture = 10,
        /// <summary>Someone else's virtual display of the same kind is here (<see cref="PanelOffSetupRules.Foreign"/>). Nothing changed.</summary>
        Foreign = 11,
        Marker = 12,
        Folder = 13,
        Copy = 14,
        /// <summary>A copied file isn't the pinned one, or the catalog isn't signed by the pinned signer.</summary>
        Verify = 15,
        Settings = 16,
        Certificate = 17,
        Package = 18,
        Device = 19,
        Driver = 20,
        Appear = 21,
        /// <summary>
        /// The desktop couldn't be put on the built-in panel only, so the virtual display was left on (it is off again
        /// after the next restart): disabling it then would be vetoed by Windows and need a restart anyway.
        /// </summary>
        Layout = 22,
        Disable = 23,
        Switch = 24,
        Tasks = 25,
        Record = 26,
        /// <summary>The set-up's own script, as the app wrote it, didn't match the text the app gave its hash of, or didn't run.</summary>
        Script = 28,
        Unexpected = 29,
    }

    /// <summary>The steps of the removal; each is its exit code when it fails (the removal goes on with the rest where it safely can).</summary>
    internal enum PanelOffRemoveStep
    {
        Done = 0,
        /// <summary>The virtual display is on and the desktop couldn't be put back on the built-in panel only: nothing was removed.</summary>
        Layout = 40,
        Tasks = 41,
        Device = 42,
        Package = 43,
        Registry = 44,
        Folder = 45,
        Certificate = 46,
        Marker = 47,
        Unexpected = 49,
    }

    /// <summary>
    /// The PowerShell of the screen-off set-up (<see cref="PanelOffSetup"/>): the set-up itself, its removal, the switch
    /// script the two scheduled tasks run, and the driver's settings file. Windows PowerShell 5.1, run elevated in the
    /// signed-in user's desktop session. Free of Windows calls so the texts can be checked anywhere.
    /// <para>
    /// Everything the elevated part uses comes from a folder only administrators can write to: the driver files are
    /// copied there from the app's package and checked against pinned hashes and the pinned signer before anything uses
    /// them, and the switch script the tasks run lives there too (the experiment's ran from a folder any program could
    /// change, behind tasks that run with full rights). The set-up's own body is too long for a command line, so the
    /// app writes it to its folder and the elevated command runs it only after checking the very bytes it read against
    /// the hash of the text the app built.
    /// </para>
    /// </summary>
    internal static class PanelOffSetupScript
    {
        /// <summary>Scarlett's marker of the set-up, and where it records what it did (64-bit view of HKLM).</summary>
        public const string MarkerKey = @"SOFTWARE\Scarlett\VirtualDisplay";
        /// <summary>The driver's own key: its REG_SZ VDDPATH names the folder its settings file is read from.</summary>
        public const string VendorKey = @"SOFTWARE\MikeTheTech\VirtualDisplayDriver";
        public const string DriverVersionValue = "DriverVersion", LayoutValue = "Layout", ResultValue = "Result", CertificateAddedValue = "CertificateAdded";
        /// <summary>What <see cref="ResultValue"/> holds after a set-up that finished; otherwise the failed step's name.</summary>
        public const string ResultOk = "ok";
        /// <summary>Under Program Files, where only administrators can write.</summary>
        public const string FolderUnderProgramFiles = @"Scarlett\VirtualDisplay";

        /// <summary>The thumbprint of the certificate MttVDD.cat (26.12.3) is signed with: CN=SignPath Foundation.</summary>
        public const string SignerThumbprint = "3CF8CF26D8BA266C3A483AB7D26D4A818E317D76";

        /// <summary>The bundled files (Assets\VirtualDisplay) and their SHA-256, as released in 26.12.3.</summary>
        internal static readonly (string Name, string Sha256)[] Files =
        {
            ("MttVDD.inf", "2CB2BBF71A3174BC37E5E12BE245EB8B767B6B3AAC0AB2B36DA55CCC61F943B9"),
            ("MttVDD.cat", "EE3501E3120210E16CF198B57CAC55B23F4AD41A58F597199D99C47D6A5F5AC8"),
            ("MttVDD.dll", "B0E39E6EA01171F1DCA7B047D09100400F40883CE6A4FE1B37EB80AC095D7828"),
        };

        /// <summary>The virtual monitor's one mode when the built-in panel's can't be read.</summary>
        public const int FallbackWidth = 1920, FallbackHeight = 1080;
        public const int MinWidth = 640, MaxWidth = 7680, MinHeight = 480, MaxHeight = 4320;
        /// <summary>The virtual monitor's refresh rate: nobody looks at it, so the lowest common one.</summary>
        public const int RefreshRate = 60;

        /// <summary>The longest user name or folder path taken into a script.</summary>
        private const int MaxText = 400;

        // ── Inputs ────────────────────────────────────────────────────────

        /// <summary>A size the virtual monitor can take.</summary>
        public static bool ValidSize(int width, int height) =>
            width is >= MinWidth and <= MaxWidth && height is >= MinHeight and <= MaxHeight;

        /// <summary>
        /// A user name for the tasks' principal (DOMAIN\name, as WindowsIdentity gives it): no control characters and
        /// no double quotes, which no Windows account name has. Single quotes are escaped where it goes in.
        /// </summary>
        public static bool ValidUser(string? user) =>
            !string.IsNullOrWhiteSpace(user) && user.Length <= MaxText && user.All(c => !char.IsControl(c) && c != '"');

        /// <summary>An absolute Windows folder path (drive or UNC) without characters a Windows path can't have.</summary>
        public static bool ValidFolder(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > MaxText) return false;
            bool drive = path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) && path.Length > 2;
            if (!drive && !unc) return false;
            return path.All(c => !char.IsControl(c) && c is not ('"' or '*' or '?' or '<' or '>' or '|'))
                && path.IndexOf(':', 2) < 0;
        }

        /// <summary>
        /// A value inside a single-quoted PowerShell string. PowerShell takes the typographic single quotes as quotes
        /// too, so each kind is doubled.
        /// </summary>
        internal static string Quote(string value)
        {
            var text = new System.Text.StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B') text.Append(c);
                text.Append(c);
            }
            return text.ToString();
        }

        /// <summary>The step a set-up or removal exit code names, for the log.</summary>
        public static string StepName(int? exitCode)
        {
            if (exitCode is not { } code) return "none";
            if (code == 0) return "done";
            if (code is >= 10 and < 40 && Enum.IsDefined(typeof(PanelOffSetupStep), code)) return Name((PanelOffSetupStep)code);
            if (code is >= 40 and < 60 && Enum.IsDefined(typeof(PanelOffRemoveStep), code)) return ((PanelOffRemoveStep)code).ToString().ToLowerInvariant();
            return "exit " + code.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>A set-up step's name as the script records it.</summary>
        public static string Name(PanelOffSetupStep step) => step.ToString().ToLowerInvariant();

        // ── The set-up ────────────────────────────────────────────────────

        /// <summary>
        /// The set-up itself: the definition of <c>Invoke-ScarlettPanelOffSetup</c>, which takes a hashtable and leaves
        /// the failed step's code in its <c>Code</c> (<see cref="PanelOffSetupStep"/>; 0 when done). It never exits and
        /// never throws out, and records its outcome under <see cref="MarkerKey"/>. With the switch script, the Windows
        /// calls and the settings file in it, it is far longer than a command line can carry, so the app writes it to a
        /// file and runs it through <see cref="SetupScript"/> or <see cref="RideAlongScript"/>, which check it. Null when
        /// an input isn't safe to put in a script.
        /// </summary>
        /// <param name="sourceFolder">The app's own Assets\VirtualDisplay. Only the verified copies are used.</param>
        /// <param name="user">The signed-in user (DOMAIN\name): the tasks run as them, elevated.</param>
        /// <param name="width">The built-in panel's width, the virtual monitor's one mode.</param>
        /// <param name="height">The built-in panel's height.</param>
        public static string? SetupBody(string sourceFolder, string user, int width, int height) => SetupFunction(sourceFolder, user, width, height);

        /// <summary>
        /// The set-up on its own, as the command line: runs the body (<see cref="SetupBody"/>) the app wrote to
        /// <paramref name="bodyFile"/>, and ends with <c>exit</c> and the failed step's code, 0 when done. Null when the
        /// path or the hash can't go into a script.
        /// </summary>
        /// <param name="bodyFile">Where the app wrote the body (its own folder, which any of its processes can change).</param>
        /// <param name="bodySha256">The body's SHA-256 (<see cref="Sha256"/>), taken from the text in the app.</param>
        public static string? SetupScript(string bodyFile, string bodySha256) =>
            Loader(bodyFile, bodySha256) is { } loader ? loader + "\nexit $scarlettPanelRun.Code\n" : null;

        /// <summary>
        /// The set-up as a part of another elevated script: it never throws out, never ends the script and never
        /// changes its exit code (its own outcome is recorded in the registry, under <see cref="MarkerKey"/>). Null
        /// when the path or the hash can't go into a script.
        /// </summary>
        public static string? RideAlongScript(string bodyFile, string bodySha256) =>
            Loader(bodyFile, bodySha256) is { } loader
                ? "# Download mode's screen-off set-up, riding along: never part of this script's result.\n" + loader
                : null;

        /// <summary>
        /// Reads the body into memory once, checks those very bytes against the hash the app took of the text, and only
        /// then runs them: a file the app's folder holds could be changed by any program of the user's, but not
        /// between the check and the run. Leaves the outcome in <c>$scarlettPanelRun.Code</c>
        /// (<see cref="PanelOffSetupStep.Script"/> when the file doesn't match or doesn't run).
        /// </summary>
        private static string? Loader(string bodyFile, string bodySha256)
        {
            if (!ValidFolder(bodyFile) || bodySha256.Length != 64 || !bodySha256.All(Uri.IsHexDigit)) return null;
            return $$"""
                $scarlettPanelRun = @{ Code = {{(int)PanelOffSetupStep.Script}} }
                try {
                    $scarlettPanelBytes = [IO.File]::ReadAllBytes('{{Quote(bodyFile)}}')
                    $scarlettPanelHash = -join ([Security.Cryptography.SHA256]::Create().ComputeHash($scarlettPanelBytes) | ForEach-Object { $_.ToString('X2') })
                    if ($scarlettPanelHash -eq '{{bodySha256.ToUpperInvariant()}}') {
                        . ([scriptblock]::Create((New-Object System.Text.UTF8Encoding($false)).GetString($scarlettPanelBytes)))
                        $scarlettPanelRun.Code = {{(int)PanelOffSetupStep.Unexpected}}
                        Invoke-ScarlettPanelOffSetup $scarlettPanelRun | Out-Null
                    }
                } catch { }
                """;
        }

        /// <summary>The SHA-256 of a text as UTF-8 without a byte order mark (as the app writes the body), in upper-case hex.</summary>
        public static string Sha256(string text) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new System.Text.UTF8Encoding(false).GetBytes(text)));

        private static string? SetupFunction(string sourceFolder, string user, int width, int height)
        {
            if (!ValidFolder(sourceFolder) || !ValidUser(user) || !ValidSize(width, height)) return null;
            string steps = string.Join("; ", Enum.GetValues<PanelOffSetupStep>()
                .Where(s => s is not (PanelOffSetupStep.Done or PanelOffSetupStep.Script or PanelOffSetupStep.Unexpected))
                .Select(s => $"'{Name(s)}' = {(int)s}"));
            string pinned = string.Join("; ", Files.Select(f => $"'{f.Name}' = '{f.Sha256}'"));
            string w = width.ToString(CultureInfo.InvariantCulture), h = height.ToString(CultureInfo.InvariantCulture);
            return $$"""
                function Invoke-ScarlettPanelOffSetup($run) {
                    $ErrorActionPreference = 'Stop'
                    $steps = @{ {{steps}} }
                    $source = '{{Quote(sourceFolder)}}'
                    $user = '{{Quote(user)}}'
                    $folder = Join-Path $env:ProgramFiles '{{FolderUnderProgramFiles}}'
                    $markerKey = 'HKLM:\{{MarkerKey}}'
                    $vendorKey = 'HKLM:\{{VendorKey}}'
                    $thumbprint = '{{SignerThumbprint}}'
                    $pinned = @{ {{pinned}} }
                    $taskNames = @('{{PanelOffRules.OnTask}}', '{{PanelOffRules.OffTask}}')
                    $pending = New-Object System.Collections.Generic.List[string]
                    $logFile = $null
                    function Log([string]$text) {
                        $line = '{0:yyyy-MM-dd HH:mm:ss.fff}  {1}' -f (Get-Date), $text
                        if ($logFile) { Add-Content -LiteralPath $logFile -Value $line -ErrorAction SilentlyContinue } else { $pending.Add($line) }
                    }
                {{DeviceHelpers}}
                {{InstallHelpers}}
                    # What this run added, so a failure takes back exactly that.
                    $did = @{ Folder = $false; VendorKey = $false; VddPath = $false; VddOld = $null; Certificate = $false; Packages = @(); Device = $null; LeaveDevice = $false; Tasks = $null }
                    function Undo {
                        if ($null -ne $did.Tasks) {
                            foreach ($name in $taskNames) { Unregister-ScheduledTask -TaskName $name -TaskPath '\' -Confirm:$false -ErrorAction SilentlyContinue }
                            foreach ($name in @($did.Tasks.Keys)) {
                                $old = $did.Tasks[$name]
                                try { Register-ScheduledTask -Xml $old.Xml -TaskName $name -TaskPath $old.Path -Force | Out-Null; Log "put the earlier task $name back" }
                                catch { Log "the earlier task $name was not put back: $($_.Exception.Message)" }
                            }
                        }
                        if ($did.LeaveDevice) { Log 'the device stays as it is (off again after the next restart); the rest stays with it'; return }
                        if ($did.Device) {
                            if (Retire $did.Device) { Log "removed the device $($did.Device) again" }
                            else { Log "the device $($did.Device) was NOT removed; the rest stays with it"; return }
                        }
                        foreach ($package in $did.Packages) { Native 'pnputil.exe' @('/delete-driver', $package, '/uninstall') | Out-Null }
                        if ($did.Certificate) {
                            Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPublisher\$thumbprint" -ErrorAction SilentlyContinue
                            Remove-ItemProperty -LiteralPath $markerKey -Name '{{CertificateAddedValue}}' -ErrorAction SilentlyContinue
                            Log 'took the signer off the trusted publishers again'
                        }
                        if ($did.VddPath) {
                            if ($null -ne $did.VddOld) { Set-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH' -Value $did.VddOld }
                            else { Remove-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH' -ErrorAction SilentlyContinue }
                        }
                        if ($did.VendorKey) { RemoveEmptyKey $vendorKey; RemoveEmptyKey (Split-Path $vendorKey) }
                        if ($did.Folder) {
                            # The log stays, so the failure can be read; the removal takes the folder.
                            Get-ChildItem -LiteralPath $folder -Force | Where-Object { $_.Name -notlike 'setup*.log' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
                        }
                    }
                    $current = 'architecture'
                    try {
                        Log "screen-off set-up: driver {{PanelOffSetupRules.DriverVersion}}, layout {{PanelOffSetupRules.Layout}}, for $user, {{w}} x {{h}}"
                        if (-not [Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') { throw "not an x64 Windows ($env:PROCESSOR_ARCHITECTURE)" }
                        Add-Type -TypeDefinition '{{Quote(Native)}}'

                        $current = 'foreign'
                        $markerBefore = Test-Path -LiteralPath $markerKey
                        $tasksBefore = @(TasksThere | ForEach-Object { $_.TaskName } | Select-Object -Unique).Count -eq 2
                        $devices = @(Vdd)
                        if ($devices.Count -gt 0 -and -not $markerBefore -and -not $tasksBefore) { throw "a $vddId device Scarlett did not set up is here ($($devices[0].InstanceId)); it is left alone" }

                        # The marker before anything else: a run cut short is still known as Scarlett's.
                        $current = 'marker'
                        EnsureKey $markerKey
                        Remove-ItemProperty -LiteralPath $markerKey -Name '{{DriverVersionValue}}', '{{LayoutValue}}' -ErrorAction SilentlyContinue
                        Set-ItemProperty -LiteralPath $markerKey -Name '{{ResultValue}}' -Value 'running' -Type String

                        $current = 'folder'
                        if (Test-Path -LiteralPath $folder) {
                            if ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "$folder is a link; not using it" }
                        } else {
                            New-Item -ItemType Directory -Path $folder -Force | Out-Null
                            $did.Folder = $true
                        }
                        # Only administrators and SYSTEM may change what the elevated tasks run; everyone else may only read it.
                        $code = Native 'icacls.exe' @($folder, '/inheritance:r', '/grant:r', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-32-545:(OI)(CI)RX')
                        if ($code -ne 0) { throw "icacls gave code $code" }
                        $logFile = Join-Path $folder 'setup.log'
                        if ((Test-Path -LiteralPath $logFile) -and (Get-Item -LiteralPath $logFile).Length -gt 262144) { Move-Item -LiteralPath $logFile -Destination (Join-Path $folder 'setup.old.log') -Force }
                        Add-Content -LiteralPath $logFile -Value $pending.ToArray()
                        $pending.Clear()

                        $current = 'copy'
                        foreach ($name in @($pinned.Keys)) {
                            $from = Join-Path $source $name
                            if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { throw "$from is missing" }
                            Copy-Item -LiteralPath $from -Destination (Join-Path $folder $name) -Force
                        }

                        # Only the copies count from here: the app's own folder may be one any program can change.
                        $current = 'verify'
                        foreach ($name in @($pinned.Keys)) {
                            $hash = (Get-FileHash -LiteralPath (Join-Path $folder $name) -Algorithm SHA256).Hash
                            if ($hash -ne $pinned[$name]) { throw "the copy of $name has SHA-256 $hash, not the pinned one" }
                        }
                        $signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $folder 'MttVDD.cat')
                        if ($signature.Status -ne 'Valid') { throw "the catalog's signature is $($signature.Status): $($signature.StatusMessage)" }
                        if (-not $signature.SignerCertificate -or $signature.SignerCertificate.Thumbprint -ne $thumbprint) { throw "the catalog is signed by $($signature.SignerCertificate.Subject), not the pinned signer" }
                        Log "the copies match the pinned hashes; the catalog is signed by $($signature.SignerCertificate.Subject)"

                        $current = 'settings'
                        [IO.File]::WriteAllText((Join-Path $folder 'vdd_settings.xml'), '{{Quote(SettingsXml(width, height))}}', (New-Object System.Text.UTF8Encoding($false)))
                        if (-not (Test-Path -LiteralPath $vendorKey)) { EnsureKey $vendorKey; $did.VendorKey = $true }
                        $did.VddOld = (Get-Item -LiteralPath $vendorKey).GetValue('VDDPATH')
                        $did.VddPath = $true
                        Set-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH' -Value $folder -Type String
                        if ((Get-Item -LiteralPath $vendorKey).GetValue('VDDPATH') -ne $folder) { throw 'VDDPATH did not read back' }
                        Log "settings written ({{w}} x {{h}} at {{RefreshRate}} Hz); VDDPATH is $folder (was $($did.VddOld))"

                        # The signer as a trusted publisher: Windows then installs the driver without asking.
                        $current = 'certificate'
                        $certPath = "Cert:\LocalMachine\TrustedPublisher\$thumbprint"
                        if (Test-Path -LiteralPath $certPath) { Log 'the signer is a trusted publisher already' }
                        else {
                            $store = New-Object System.Security.Cryptography.X509Certificates.X509Store([System.Security.Cryptography.X509Certificates.StoreName]::TrustedPublisher, [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
                            $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
                            try { $store.Add($signature.SignerCertificate) } finally { $store.Close() }
                            $did.Certificate = $true
                            if (-not (Test-Path -LiteralPath $certPath)) { throw 'the certificate did not read back' }
                            Set-ItemProperty -LiteralPath $markerKey -Name '{{CertificateAddedValue}}' -Value 1 -Type DWord
                            Log 'added the signer to the trusted publishers'
                        }

                        $current = 'package'
                        $packagesBefore = @(MttPackages)
                        $code = Native 'pnputil.exe' @('/add-driver', (Join-Path $folder 'MttVDD.inf'))
                        if ($code -ne 0 -and $code -ne 259 -and $code -ne 3010) { throw "pnputil /add-driver gave code $code" }
                        $packagesNow = @(MttPackages)
                        $did.Packages = @($packagesNow | Where-Object { $packagesBefore -notcontains $_ })
                        if ($packagesNow.Count -eq 0) { throw 'the driver package is not in the driver store' }
                        Log "driver packages: $($packagesNow -join ', ') (added now: $($did.Packages -join ', '))"

                        $current = 'device'
                        $inf = Join-Path $folder 'MttVDD.inf'
                        $device = @(Vdd) | Select-Object -First 1
                        $install = $true
                        if (-not $device) {
                            $createError = $null
                            try { Log "created the device node $([ScarlettVdd]::CreateNode($vddId))" } catch { $createError = $_.Exception.Message }
                            # Whatever happened, a node that is there now is this run's (there was none before).
                            $sw = [Diagnostics.Stopwatch]::StartNew()
                            do {
                                $device = @(Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $vddId }) | Select-Object -First 1
                                if ($device -or $createError) { break }
                                Start-Sleep -Milliseconds 250
                            } while ($sw.ElapsedMilliseconds -lt 5000)
                            if ($device) { $did.Device = $device.InstanceId }
                            if ($createError) { throw $createError }
                            if (-not $device) { throw 'the new device node did not show' }
                        } else {
                            $version = (Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_DriverVersion' -ErrorAction SilentlyContinue).Data
                            Log "the device $($device.InstanceId) is here already ($(VddState $device), driver $version)"
                            $install = $version -ne '{{PanelOffSetupRules.DriverVersion}}'
                        }
                        $id = $device.InstanceId
                        if ($install) {
                            $current = 'driver'
                            if ((VddState $device) -eq 'absent') {
                                # No device node since boot: as the switch's -On does, clear the flag and let the root enumerator create it.
                                Log "cleared the disabled flag: $([ScarlettVdd]::SetDisabledFlag($id, $false))"
                                Native 'pnputil.exe' @('/scan-devices', '/instanceid', 'HTREE\ROOT\0') | Out-Null
                                Log "the device is $(WaitVdd $id @('on', 'off') 10000)"
                            }
                            $reboot = [ScarlettVdd]::InstallDriver($vddId, $inf)
                            Log "installed the driver on $id (restart asked for: $reboot)"
                        }

                        # Windows may move or extend the desktop onto the new monitor by itself as it appears.
                        $current = 'appear'
                        $wanted = @('on', 'off', 'absent')
                        if ($install) { $wanted = @('on', 'off') }
                        $state = WaitVdd $id $wanted 20000
                        Log "the device $id is $state; layout $([ScarlettVdd]::Layout())"
                        if ($wanted -notcontains $state) { throw "the device is $state" }
                        # From here a restart always comes back with it off, whatever else happens.
                        $flag = [ScarlettVdd]::SetDisabledFlag($id, $true)
                        Log "marked disabled at the next start: $flag"
                        if ($flag -like 'failed*') { throw $flag }

                        if ($state -eq 'on') {
                            # Never disabled unless the desktop is verified on the built-in panel only: Windows vetoes
                            # disabling the display the desktop is on, and the device then needs a restart.
                            $current = 'layout'
                            Start-Sleep -Seconds 2
                            if (-not (BuiltInOnly)) {
                                $did.LeaveDevice = $true
                                throw "the desktop is not on the built-in panel only (layout $([ScarlettVdd]::Layout())); the virtual display stays on until the next restart"
                            }
                            $current = 'disable'
                            $code = Native 'pnputil.exe' @('/disable-device', $id)
                            $state = WaitVdd $id @('off') 15000
                            if ($state -ne 'off') { $did.LeaveDevice = $true; throw "the device is $state after pnputil /disable-device (code $code)" }
                        }
                        Log "the device $id is off; layout $([ScarlettVdd]::Layout())"

                        $current = 'switch'
                        $switchFile = Join-Path $folder 'switch.ps1'
                        [IO.File]::WriteAllText($switchFile, '{{Quote(SwitchScript)}}', (New-Object System.Text.UTF8Encoding($false)))
                        $parseErrors = $null
                        [void][System.Management.Automation.Language.Parser]::ParseFile($switchFile, [ref]$null, [ref]$parseErrors)
                        if ($parseErrors) { throw "switch.ps1 does not parse: $($parseErrors[0].Message)" }

                        # The tasks replace any of the same names (the experiment's, set up by hand).
                        $current = 'tasks'
                        $saved = @{}
                        $did.Tasks = $saved
                        foreach ($task in @(TasksThere)) {
                            $saved[$task.TaskName] = @{ Path = $task.TaskPath; Xml = (Export-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath) }
                            Unregister-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -Confirm:$false
                            Log "unregistered the earlier task $($task.TaskPath)$($task.TaskName)"
                        }
                        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
                        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
                        foreach ($name in $taskNames) {
                            $switchArgument = '-Off'
                            if ($name -eq '{{PanelOffRules.OnTask}}') { $switchArgument = '-On' }
                            # conhost --headless: no console window flashes up when a task runs.
                            $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$switchFile`" $switchArgument"
                            Register-ScheduledTask -TaskName $name -TaskPath '\' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
                            $check = Get-ScheduledTask -TaskName $name -TaskPath '\'
                            if (-not $check -or -not $check.Actions[0].Arguments.Contains($switchFile)) { throw "the task $name did not read back" }
                        }
                        Log "registered $($taskNames -join ' and ') for $user"

                        $current = 'record'
                        Set-ItemProperty -LiteralPath $markerKey -Name '{{DriverVersionValue}}' -Value '{{PanelOffSetupRules.DriverVersion}}' -Type String
                        Set-ItemProperty -LiteralPath $markerKey -Name '{{LayoutValue}}' -Value {{PanelOffSetupRules.Layout}} -Type DWord
                        Set-ItemProperty -LiteralPath $markerKey -Name '{{ResultValue}}' -Value '{{ResultOk}}' -Type String
                        Log 'done'
                        $run.Code = 0
                    } catch {
                        $why = $_.Exception.Message
                        $failed = $steps[$current]
                        if ($null -eq $failed) { $failed = {{(int)PanelOffSetupStep.Unexpected}} }
                        $run.Code = $failed
                        Log "FAILED at the step '$current' (code $failed): $why"
                        # Refused before anything was created: nothing to undo or record.
                        if ($current -ne 'architecture' -and $current -ne 'foreign') {
                            try { Undo } catch { Log "undoing stopped: $($_.Exception.Message)" }
                            try {
                                EnsureKey $markerKey
                                Remove-ItemProperty -LiteralPath $markerKey -Name '{{DriverVersionValue}}', '{{LayoutValue}}' -ErrorAction SilentlyContinue
                                Set-ItemProperty -LiteralPath $markerKey -Name '{{ResultValue}}' -Value $current -Type String
                            } catch { Log "the failure was not recorded: $($_.Exception.Message)" }
                        }
                    }
                }
                """;
        }

        // ── The removal ───────────────────────────────────────────────────

        /// <summary>
        /// Removes what the set-up added, standalone: exits with the first failed step's code
        /// (<see cref="PanelOffRemoveStep"/>), 0 when everything is gone. Refuses to start while the virtual display is
        /// on and the desktop can't be put back on the built-in panel only. Devices and the driver package go only when
        /// the set-up's marker or the tasks say they are Scarlett's; the certificate only when the set-up added it; the
        /// marker last, and only when everything else is gone (so a later removal can finish the job). Logs to the
        /// approving account's temporary folder, as Scarlett's own folder goes.
        /// </summary>
        public static string RemoveScript() => $$"""
            function Invoke-ScarlettPanelOffRemove($run) {
                $ErrorActionPreference = 'Stop'
                $run.Code = 0
                $folder = Join-Path $env:ProgramFiles '{{FolderUnderProgramFiles}}'
                $markerKey = 'HKLM:\{{MarkerKey}}'
                $vendorKey = 'HKLM:\{{VendorKey}}'
                $thumbprint = '{{SignerThumbprint}}'
                $taskNames = @('{{PanelOffRules.OnTask}}', '{{PanelOffRules.OffTask}}')
                $logFile = Join-Path $env:TEMP 'scarlett-virtual-display-removal.log'
                function Log([string]$text) {
                    $line = '{0:yyyy-MM-dd HH:mm:ss.fff}  {1}' -f (Get-Date), $text
                    Add-Content -LiteralPath $logFile -Value $line -ErrorAction SilentlyContinue
                }
                function Fail([int]$code, [string]$why) {
                    Log "FAILED (code $code): $why"
                    if ($run.Code -eq 0) { $run.Code = $code }
                }
            {{DeviceHelpers}}
            {{InstallHelpers}}
                try {
                    Set-Content -LiteralPath $logFile -Value 'screen-off removal' -ErrorAction SilentlyContinue
                    Add-Type -TypeDefinition '{{Quote(Native)}}'
                    $marker = Test-Path -LiteralPath $markerKey
                    $tasks = @(TasksThere)
                    $ours = $marker -or $tasks.Count -gt 0
                    $devices = @(Vdd)
                    Log "marker: $marker; tasks: $($tasks.Count); devices: $($devices.Count)"

                    # A running virtual display goes only with the desktop on the built-in panel only: Windows vetoes
                    # removing the display the desktop is on, and the device then needs a restart.
                    if ($ours -and @($devices | Where-Object { (VddState $_) -eq 'on' }).Count -gt 0 -and -not (BuiltInOnly)) {
                        Fail {{(int)PanelOffRemoveStep.Layout}} 'the virtual display is on and the desktop could not be put back on the built-in panel only; nothing was removed'
                        return
                    }

                    # The tasks first, so nothing switches the device on while it goes.
                    foreach ($task in $tasks) {
                        try { Unregister-ScheduledTask -TaskName $task.TaskName -TaskPath $task.TaskPath -Confirm:$false; Log "removed the task $($task.TaskName)" }
                        catch { Fail {{(int)PanelOffRemoveStep.Tasks}} "the task $($task.TaskName) was not removed: $($_.Exception.Message)" }
                    }

                    if (-not $ours) {
                        if ($devices.Count -gt 0) { Log 'the device here is not one Scarlett set up; left alone' }
                    } else {
                        $left = $false
                        foreach ($d in $devices) {
                            if (Retire $d.InstanceId) { Log "removed the device $($d.InstanceId)" }
                            else { $left = $true; Fail {{(int)PanelOffRemoveStep.Device}} "the device $($d.InstanceId) was not removed" }
                        }
                        # A device still here keeps its driver, its settings and the marker, for the next try.
                        if ($left) { return }
                        try {
                            foreach ($package in @(MttPackages)) {
                                $code = Native 'pnputil.exe' @('/delete-driver', $package, '/uninstall')
                                if ($code -ne 0 -and $code -ne 3010) { Fail {{(int)PanelOffRemoveStep.Package}} "the driver package $package was not deleted (code $code)" }
                            }
                        } catch { Fail {{(int)PanelOffRemoveStep.Package}} $_.Exception.Message }
                    }

                    try {
                        if (Test-Path -LiteralPath $vendorKey) {
                            $path = (Get-Item -LiteralPath $vendorKey).GetValue('VDDPATH')
                            if ($path -is [string] -and $path.TrimEnd('\') -ieq $folder.TrimEnd('\')) { Remove-ItemProperty -LiteralPath $vendorKey -Name 'VDDPATH'; Log 'removed VDDPATH' }
                            RemoveEmptyKey $vendorKey
                            RemoveEmptyKey (Split-Path $vendorKey)
                        }
                    } catch { Fail {{(int)PanelOffRemoveStep.Registry}} $_.Exception.Message }

                    try {
                        if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
                        if (Test-Path -LiteralPath $folder) { Fail {{(int)PanelOffRemoveStep.Folder}} "$folder is still there" } else { Log "removed $folder" }
                        # Program Files\Scarlett holds other helpers on some devices: it goes only when empty.
                        $parent = Split-Path $folder
                        if ((Test-Path -LiteralPath $parent) -and @(Get-ChildItem -LiteralPath $parent -Force).Count -eq 0) { Remove-Item -LiteralPath $parent -Force }
                    } catch { Fail {{(int)PanelOffRemoveStep.Folder}} $_.Exception.Message }

                    try {
                        if ($marker -and (Get-Item -LiteralPath $markerKey).GetValue('{{CertificateAddedValue}}') -eq 1) {
                            $certPath = "Cert:\LocalMachine\TrustedPublisher\$thumbprint"
                            if (Test-Path -LiteralPath $certPath) { Remove-Item -LiteralPath $certPath }
                            if (Test-Path -LiteralPath $certPath) { Fail {{(int)PanelOffRemoveStep.Certificate}} 'the certificate is still there' } else { Log 'took the signer off the trusted publishers' }
                        }
                    } catch { Fail {{(int)PanelOffRemoveStep.Certificate}} $_.Exception.Message }

                    if ($marker -and $run.Code -eq 0) {
                        try { Remove-Item -LiteralPath $markerKey -Recurse -Force; Log 'removed the marker' }
                        catch { Fail {{(int)PanelOffRemoveStep.Marker}} $_.Exception.Message }
                    }
                } catch { Fail {{(int)PanelOffRemoveStep.Unexpected}} $_.Exception.Message }
            }
            $scarlettPanelRun = @{ Code = {{(int)PanelOffRemoveStep.Unexpected}} }
            try { Invoke-ScarlettPanelOffRemove $scarlettPanelRun | Out-Null } catch { }
            exit $scarlettPanelRun.Code
            """;

        // ── The switch the tasks run ──────────────────────────────────────

        /// <summary>
        /// switch.ps1, which the tasks run elevated in the signed-in desktop session: <c>-On</c> enables the device and
        /// marks it disabled at the next start again (so every restart comes back with it off; after a restart it has
        /// no device node, and the root enumerator is asked to create one); <c>-Off</c> puts the desktop on the
        /// built-in panel only first and refuses to disable the device otherwise, because Windows vetoes disabling the
        /// display the desktop is on and the device then needs a restart. Its log is started afresh past 256 KB.
        /// </summary>
        internal static string SwitchScript => $$"""
            # Scarlett: switches the virtual display ({{PanelOffRules.HardwareId}}) on or off for download mode's screen-off.
            # Run only by the scheduled tasks {{PanelOffRules.OnTask}} (-On) and {{PanelOffRules.OffTask}} (-Off), elevated, in
            # the signed-in desktop session. Written by Scarlett's set-up; Scarlett's removal deletes it.
            param([switch]$On, [switch]$Off)
            $ErrorActionPreference = 'Continue'
            $logFile = Join-Path $PSScriptRoot 'switch.log'
            try {
                if ((Test-Path -LiteralPath $logFile) -and (Get-Item -LiteralPath $logFile).Length -gt 262144) {
                    Move-Item -LiteralPath $logFile -Destination (Join-Path $PSScriptRoot 'switch.old.log') -Force
                }
            } catch { }
            function Log([string]$text) {
                $line = '{0:yyyy-MM-dd HH:mm:ss.fff}  {1}' -f (Get-Date), $text
                Add-Content -LiteralPath $logFile -Value $line -ErrorAction SilentlyContinue
            }
            Add-Type -TypeDefinition '{{Quote(Native)}}'
            {{DeviceHelpers}}

            $device = @(Vdd) | Select-Object -First 1
            if (-not $device) { Log "no $vddId device; nothing to do"; exit 2 }
            $id = $device.InstanceId
            $state = VddState $device

            if ($On) {
                if ($state -ne 'on') {
                    Log "on: cleared the disabled flag: $([ScarlettVdd]::SetDisabledFlag($id, $false))"
                    $code = Native 'pnputil.exe' @('/enable-device', $id)
                    if ($code -ne 0) {
                        # No device node since boot: let the root enumerator create it now that the flag is clear.
                        Native 'pnputil.exe' @('/scan-devices', '/instanceid', 'HTREE\ROOT\0') | Out-Null
                    }
                    Log "on: the device is $(WaitVdd $id @('on') 10000)"
                } else { Log 'on: already on' }
                Log "on: marked disabled at the next start: $([ScarlettVdd]::SetDisabledFlag($id, $true))"
                Log "on: the device is now $(VddState (VddById $id)); layout $([ScarlettVdd]::Layout())"
                exit 0
            }

            if ($Off) {
                if ($state -eq 'off' -or $state -eq 'absent') { Log "off: already off ($state)"; exit 0 }
                if (-not (BuiltInOnly)) {
                    Log "off: REFUSED: the layout is $([ScarlettVdd]::Layout()), not 1 (built-in panel only); disabling now could be vetoed by Windows and need a restart"
                    exit 3
                }
                Native 'pnputil.exe' @('/disable-device', $id) | Out-Null
                Log "off: the device is now $(WaitVdd $id @('off') 10000); layout $([ScarlettVdd]::Layout())"
                exit 0
            }

            Log 'usage: switch.ps1 -On | -Off'
            exit 1
            """;

        // ── Pieces ────────────────────────────────────────────────────────

        /// <summary>
        /// The device and layout helpers shared by the set-up, the removal and the switch (each defines <c>Log</c> first).
        /// States: missing, absent (no device node since boot), off (disabled), on, or "problem N".
        /// </summary>
        private static string DeviceHelpers => $$"""
            $vddId = '{{PanelOffRules.HardwareId}}'
            function Vdd { @(Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.HardwareID -contains $vddId }) }
            function VddById([string]$id) { Get-PnpDevice -InstanceId $id -ErrorAction SilentlyContinue | Select-Object -First 1 }
            function VddState($d) {
                if (-not $d) { return 'missing' }
                $problem = [int]$d.ConfigManagerErrorCode
                if ($problem -eq 22) { return 'off' }
                if ($d.Present -eq $false -or $problem -eq 45) { return 'absent' }
                if ($d.Status -eq 'OK') { return 'on' }
                "problem $problem"
            }
            function WaitVdd([string]$id, [string[]]$wanted, [int]$ms) {
                $sw = [Diagnostics.Stopwatch]::StartNew()
                do {
                    $now = VddState (VddById $id)
                    if ($wanted -contains $now) { break }
                    Start-Sleep -Milliseconds 250
                } while ($sw.ElapsedMilliseconds -lt $ms)
                $now
            }
            function Native([string]$program, [string[]]$arguments) {
                $ErrorActionPreference = 'Continue'
                $text = (& $program @arguments 2>&1 | Out-String).Trim() -replace '\s+', ' '
                $result = $LASTEXITCODE
                Log ('{0} {1}: code {2} ({3})' -f $program, ($arguments -join ' '), $result, $text)
                $result
            }
            function BuiltInOnly {
                $layout = [ScarlettVdd]::Layout()
                for ($attempt = 1; $layout -ne 1 -and $attempt -le 2; $attempt++) {
                    $result = [ScarlettVdd]::Apply(1)
                    $sw = [Diagnostics.Stopwatch]::StartNew()
                    do { Start-Sleep -Milliseconds 250; $layout = [ScarlettVdd]::Layout() } while ($layout -ne 1 -and $sw.ElapsedMilliseconds -lt 2500)
                    Log "asked for 'built-in panel only' (result $result): layout now $layout"
                }
                $layout -eq 1
            }
            """;

        /// <summary>The helpers the set-up and the removal share (not the switch).</summary>
        private static string InstallHelpers => """
            function EnsureKey([string]$path) {
                if (Test-Path -LiteralPath $path) { return }
                EnsureKey (Split-Path $path)
                New-Item -Path $path | Out-Null
            }
            function RemoveEmptyKey([string]$path) {
                if (-not (Test-Path -LiteralPath $path)) { return }
                $key = Get-Item -LiteralPath $path
                if ($key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0) { Remove-Item -LiteralPath $path }
            }
            function TasksThere { @(foreach ($name in $taskNames) { Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue }) }
            function MttPackages { @(Get-WindowsDriver -Online | Where-Object { (Split-Path $_.OriginalFileName -Leaf) -ieq 'MttVDD.inf' } | ForEach-Object { $_.Driver }) }
            function Retire([string]$id) {
                $d = VddById $id
                if (-not $d) { return $true }
                if ((VddState $d) -eq 'on') {
                    if (-not (BuiltInOnly)) { Log "the device $id is on and the desktop is not on the built-in panel only; left on"; return $false }
                    Native 'pnputil.exe' @('/disable-device', $id) | Out-Null
                    if ((WaitVdd $id @('off') 15000) -ne 'off') { return $false }
                }
                (Native 'pnputil.exe' @('/remove-device', $id)) -eq 0
            }
            """;

        /// <summary>
        /// The Windows calls the scripts make, compiled by Add-Type (Windows PowerShell 5.1's compiler: C# 5, so no
        /// newer syntax): the display layout, the "disabled at next start" flag, and creating the device node and
        /// installing the driver on it, as Device Manager's "Add legacy hardware" does (Windows has no tool for it).
        /// It goes inside a single-quoted string (quoted as any value is), so it keeps clear of single quotes all the same.
        /// </summary>
        internal static string Native => """
            using System;
            using System.ComponentModel;
            using System.Runtime.InteropServices;
            using System.Text;

            public static class ScarlettVdd
            {
                [StructLayout(LayoutKind.Sequential)]
                struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

                static Guid displayClass = new Guid("4D36E968-E325-11CE-BFC1-08002BE10318");

                [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
                [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
                [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);
                [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, string enumerator, IntPtr hwnd, uint flags);
                [DllImport("setupapi.dll", SetLastError = true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid cls, IntPtr hwnd);
                [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, uint flags, ref SP_DEVINFO_DATA data);
                [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid cls, string description, IntPtr hwnd, uint flags, ref SP_DEVINFO_DATA data);
                [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint prop, out uint type, byte[] buffer, uint size, out uint needed);
                [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint prop, byte[] buffer, uint size);
                [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref SP_DEVINFO_DATA data);
                [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, uint size, out uint needed);
                [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
                [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string inf, uint flags, out bool reboot);

                static SP_DEVINFO_DATA NewData()
                {
                    SP_DEVINFO_DATA data = new SP_DEVINFO_DATA();
                    data.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    return data;
                }

                static Exception Failed(string what)
                {
                    int error = Marshal.GetLastWin32Error();
                    return new Exception(what + " failed: " + new Win32Exception(error).Message + " (" + error + ")");
                }

                // The layout: 1 built-in only, 2 duplicate, 4 extend, 8 second screen only; 0 when it cannot be read.
                public static uint Layout()
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        uint paths, modes;
                        if (GetDisplayConfigBufferSizes(4, out paths, out modes) != 0) return 0;
                        IntPtr p = Marshal.AllocHGlobal((int)Math.Max(1u, paths) * 72), m = Marshal.AllocHGlobal((int)Math.Max(1u, modes) * 64);
                        try
                        {
                            uint topology;
                            int error = QueryDisplayConfig(4, ref paths, p, ref modes, m, out topology);
                            if (error == 0) return topology;
                            if (error != 122) return 0;
                        }
                        finally { Marshal.FreeHGlobal(p); Marshal.FreeHGlobal(m); }
                    }
                    return 0;
                }

                // Switches the layout as Win+P does: 0 on success, else a Windows error code.
                public static int Apply(uint topology) { return SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | 0x80); }

                // Sets or clears CONFIGFLAG_DISABLED in the ConfigFlags of the device, read when the device next starts (at boot).
                // Works for a device without a device node too, so every device Windows has a record of is listed.
                public static string SetDisabledFlag(string instanceId, bool disabled)
                {
                    IntPtr set = SetupDiGetClassDevsW(ref displayClass, null, IntPtr.Zero, 0);
                    if (set == new IntPtr(-1)) return "failed: SetupDiGetClassDevs " + Marshal.GetLastWin32Error();
                    try
                    {
                        SP_DEVINFO_DATA data = NewData();
                        if (!SetupDiOpenDeviceInfoW(set, instanceId, IntPtr.Zero, 0, ref data)) return "failed: SetupDiOpenDeviceInfo " + Marshal.GetLastWin32Error();
                        byte[] buffer = new byte[4];
                        uint type, needed, flags = 0;
                        if (SetupDiGetDeviceRegistryPropertyW(set, ref data, 0x0A, out type, buffer, 4, out needed)) flags = BitConverter.ToUInt32(buffer, 0);
                        if (disabled) flags |= 1; else flags &= ~1u;
                        if (!SetupDiSetDeviceRegistryPropertyW(set, ref data, 0x0A, BitConverter.GetBytes(flags), 4)) return "failed: setting ConfigFlags " + Marshal.GetLastWin32Error();
                        return "ConfigFlags now 0x" + flags.ToString("X");
                    }
                    finally { SetupDiDestroyDeviceInfoList(set); }
                }

                // A root-enumerated device node of the Display class with the given hardware id, registered with Plug and
                // Play (it has no driver yet: InstallDriver gives it one). Returns its instance id.
                public static string CreateNode(string hardwareId)
                {
                    IntPtr set = SetupDiCreateDeviceInfoList(ref displayClass, IntPtr.Zero);
                    if (set == new IntPtr(-1)) throw Failed("SetupDiCreateDeviceInfoList");
                    try
                    {
                        SP_DEVINFO_DATA data = NewData();
                        if (!SetupDiCreateDeviceInfoW(set, "Display", ref displayClass, null, IntPtr.Zero, 1, ref data)) throw Failed("SetupDiCreateDeviceInfo");
                        byte[] ids = Encoding.Unicode.GetBytes(hardwareId + "\0\0");
                        if (!SetupDiSetDeviceRegistryPropertyW(set, ref data, 1, ids, (uint)ids.Length)) throw Failed("setting the hardware id");
                        if (!SetupDiCallClassInstaller(0x19, set, ref data)) throw Failed("registering the device");
                        StringBuilder id = new StringBuilder(400);
                        uint needed;
                        if (!SetupDiGetDeviceInstanceIdW(set, ref data, id, (uint)id.Capacity, out needed)) throw Failed("reading the new device id");
                        return id.ToString();
                    }
                    finally { SetupDiDestroyDeviceInfoList(set); }
                }

                // Installs the INF on every present device with the hardware id, even over a newer driver. True when
                // Windows asks for a restart.
                public static bool InstallDriver(string hardwareId, string inf)
                {
                    bool reboot;
                    if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, inf, 1, out reboot)) throw Failed("installing the driver");
                    return reboot;
                }
            }
            """;

        /// <summary>
        /// The driver's settings (vdd_settings.xml): one monitor with exactly one mode, the built-in panel's size at
        /// <see cref="RefreshRate"/> Hz, its logging off and its HDR and EDID features off; the rest as the driver ships.
        /// </summary>
        internal static string SettingsXml(int width, int height)
        {
            string w = width.ToString(CultureInfo.InvariantCulture), h = height.ToString(CultureInfo.InvariantCulture);
            string hz = RefreshRate.ToString(CultureInfo.InvariantCulture);
            return $$"""
                <?xml version="1.0" encoding="utf-8"?>
                <vdd_settings>
                    <monitors>
                        <count>1</count>
                    </monitors>
                    <gpu>
                        <friendlyname>default</friendlyname>
                    </gpu>
                    <global>
                        <g_refresh_rate>{{hz}}</g_refresh_rate>
                    </global>
                    <resolutions>
                        <resolution>
                            <width>{{w}}</width>
                            <height>{{h}}</height>
                            <refresh_rate>{{hz}}</refresh_rate>
                        </resolution>
                    </resolutions>
                    <logging>
                        <SendLogsThroughPipe>false</SendLogsThroughPipe>
                        <logging>false</logging>
                        <debuglogging>false</debuglogging>
                    </logging>
                    <colour>
                        <SDR10bit>false</SDR10bit>
                        <HDRPlus>false</HDRPlus>
                        <ColourFormat>RGB</ColourFormat>
                    </colour>
                    <cursor>
                        <HardwareCursor>true</HardwareCursor>
                        <CursorMaxX>128</CursorMaxX>
                        <CursorMaxY>128</CursorMaxY>
                        <AlphaCursorSupport>true</AlphaCursorSupport>
                        <XorCursorSupportLevel>2</XorCursorSupportLevel>
                    </cursor>
                    <edid>
                        <CustomEdid>false</CustomEdid>
                        <CustomDisplayId>false</CustomDisplayId>
                        <PreventSpoof>false</PreventSpoof>
                        <EdidCeaOverride>false</EdidCeaOverride>
                    </edid>
                    <iddcx>
                        <D3D12SwapChain>true</D3D12SwapChain>
                        <VirtualI2c>false</VirtualI2c>
                        <StaticDesktopReencodeFrameCount>0</StaticDesktopReencodeFrameCount>
                    </iddcx>
                    <edid_integration>
                        <enabled>false</enabled>
                        <auto_configure_from_edid>false</auto_configure_from_edid>
                        <edid_profile_path>EDID/monitor_profile.xml</edid_profile_path>
                        <override_manual_settings>false</override_manual_settings>
                        <fallback_on_error>true</fallback_on_error>
                    </edid_integration>
                    <hdr_advanced>
                        <hdr10_static_metadata>
                            <enabled>false</enabled>
                            <max_display_mastering_luminance>1000.0</max_display_mastering_luminance>
                            <min_display_mastering_luminance>0.05</min_display_mastering_luminance>
                            <max_content_light_level>1000</max_content_light_level>
                            <max_frame_avg_light_level>400</max_frame_avg_light_level>
                        </hdr10_static_metadata>
                        <color_primaries>
                            <enabled>false</enabled>
                            <red_x>0.640</red_x>
                            <red_y>0.330</red_y>
                            <green_x>0.300</green_x>
                            <green_y>0.600</green_y>
                            <blue_x>0.150</blue_x>
                            <blue_y>0.060</blue_y>
                            <white_x>0.3127</white_x>
                            <white_y>0.3290</white_y>
                        </color_primaries>
                        <color_space>
                            <enabled>false</enabled>
                            <gamma_correction>2.2</gamma_correction>
                            <primary_color_space>sRGB</primary_color_space>
                            <enable_matrix_transform>false</enable_matrix_transform>
                        </color_space>
                    </hdr_advanced>
                    <auto_resolutions>
                        <enabled>false</enabled>
                        <source_priority>manual</source_priority>
                        <edid_mode_filtering>
                            <min_refresh_rate>24</min_refresh_rate>
                            <max_refresh_rate>240</max_refresh_rate>
                            <exclude_fractional_rates>false</exclude_fractional_rates>
                            <min_resolution_width>640</min_resolution_width>
                            <min_resolution_height>480</min_resolution_height>
                            <max_resolution_width>7680</max_resolution_width>
                            <max_resolution_height>4320</max_resolution_height>
                        </edid_mode_filtering>
                        <preferred_mode>
                            <use_edid_preferred>false</use_edid_preferred>
                            <fallback_width>{{w}}</fallback_width>
                            <fallback_height>{{h}}</fallback_height>
                            <fallback_refresh>{{hz}}</fallback_refresh>
                        </preferred_mode>
                    </auto_resolutions>
                    <color_advanced>
                        <bit_depth_management>
                            <auto_select_from_color_space>false</auto_select_from_color_space>
                            <force_bit_depth>8</force_bit_depth>
                            <fp16_surface_support>true</fp16_surface_support>
                        </bit_depth_management>
                        <color_format_extended>
                            <sdr_white_level>80.0</sdr_white_level>
                        </color_format_extended>
                    </color_advanced>
                </vdd_settings>
                """;
        }
    }
}
