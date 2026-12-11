# Lenovo Legion Go diagnostics for Scarlett (Legion Go, Legion Go 2 and Legion Go S).
# Scarlett's Legion support was written without a device. This collects the facts it needs from a real one: the
# device's identity, how it sleeps, what Lenovo's firmware interface offers and reports, and which bytes the Legion
# and back buttons change in the controller's reports. Everything goes into one text file on your Desktop, to attach to
# https://github.com/Eltarras/scarlett/issues/11.
#
# READ-ONLY: this script changes nothing on the device.
#   - Firmware (WMI): only queries and Get*/Is* methods. It never calls a Set* method (no SetSmartFanMode,
#     SetFeatureValue, Fan_Set_* or lighting calls); Invoke-LenovoGet refuses any other method name.
#   - Controllers: it only reads the input reports they send anyway. It sends no output or feature reports.
#   - It does not start, stop or reconfigure services or processes, changes no registry value, and only asks
#     powercfg to list (/a and /q). The one file it creates is its own report.
#   - It leaves out your user name, computer name, serial numbers and UUIDs.
#
# Run it from PowerShell (Windows PowerShell 5.1 or PowerShell 7):
#   powershell -ExecutionPolicy Bypass -File .\legion-diagnostics.ps1 [-NoCapture]
#   -NoCapture   skip the guided button recording, so it can run unattended
# An administrator PowerShell can read more of the firmware; without one it still runs, with fewer answers.
# Most useful: run it once on battery and once plugged in. The firmware reports different ranges for each.
#
# Where the feature ids and controller layouts come from (facts only; no code from these projects is used):
#   https://docs.kernel.org/wmi/devices/lenovo-wmi-gamezone.html
#   https://docs.kernel.org/wmi/devices/lenovo-wmi-other.html
#   https://github.com/Valkirie/HandheldCompanion/tree/main/HandheldCompanion/Devices/Lenovo
#   https://github.com/hhd-dev/hhd/tree/master/src/hhd/device/legion_go
#   https://github.com/ShadowBlip/InputPlumber/tree/main/src/drivers
param([switch]$NoCapture)

$ErrorActionPreference = 'Stop'
$started = Get-Date
$lines = New-Object System.Collections.Generic.List[string]

# Personal names never reach the report, whatever a section prints.
$private = @($env:USERPROFILE, $env:USERNAME, $env:COMPUTERNAME, $env:USERDOMAIN) |
    Where-Object { $_ -and $_.Length -ge 3 } | Sort-Object Length -Descending
function Clean([string]$text) {
    foreach ($p in $private) { $text = $text -replace ('(?<![A-Za-z0-9])' + [regex]::Escape($p) + '(?![A-Za-z0-9])'), '<hidden>' }
    $text
}
function Say([string]$text = '') { $text = Clean $text; $lines.Add($text); $text | Out-Host }
function Tell([string]$text = '') { $text | Out-Host }   # console only, not in the report

function Section([string]$title, [scriptblock]$body) {
    Say ''
    Say ('== ' + $title + ' ' + ('=' * [Math]::Max(3, 72 - $title.Length)))
    try { & $body } catch { Say "  (section stopped early: $($_.Exception.Message))" }
}

# One labelled line; a failure prints its error and the script goes on.
function Item([string]$label, [scriptblock]$read) {
    try { $value = (& $read) -join ' ' } catch { $value = "error: $($_.Exception.Message)" }
    Say ('  {0,-34} {1}' -f ($label + ':'), $value)
}

# "HID\VID_17EF&PID_6182&MI_02&COL01\8&abc&0&0000" -> "HID\VID_17EF&PID_6182&MI_02&COL01" (drops the instance part,
# which can hold a serial number).
function HardwareId([string]$instanceId) { (($instanceId -split '\\') | Select-Object -First 2) -join '\' }

function Format-Value($value) {
    if ($null -eq $value) { return '(none)' }
    if ($value -is [array]) { return '[' + (($value | ForEach-Object { "$_" }) -join ' ') + ']' }
    if ($value -is [byte] -or $value -is [int16] -or $value -is [uint16] -or $value -is [int] -or
        $value -is [uint32] -or $value -is [int64] -or $value -is [uint64]) { return '{0} (0x{0:X})' -f $value }
    "$value"
}

# --- HID helper: device list, capabilities and input-report reading. Opens devices for reading only. ---------------
$helperSource = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ScarlettDiag
{
    [StructLayout(LayoutKind.Sequential)]
    public struct HiddAttributes { public int Size; public ushort VendorId, ProductId, VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HidpCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)] public ushort[] Counts;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, SystemStatusFlag; public int LifeTime, FullLifeTime; }

    public static class Native
    {
        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HiddAttributes a);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder text, int bytes);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_Interface_List_Size(out int length, ref Guid guid, string deviceId, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_Interface_List(ref Guid guid, string deviceId, char[] list, int length, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool ReadFile(SafeFileHandle h, IntPtr buffer, int length, IntPtr done, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out int done, bool wait);
        [DllImport("kernel32.dll")] public static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);
        [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out PowerStatus status);
    }

    public class HidInfo { public string Path, Id, Product, Error; public int Vid, Pid, Version, UsagePage, Usage, InputLength, OutputLength, FeatureLength; }
    public class Report { public int Reader; public long Ms; public byte[] Data; }

    public static class Hid
    {
        public const uint GenericRead = 0x80000000, ShareMode = 3, OpenExisting = 3, Overlapped = 0x40000000;

        // Every present HID collection of the given vendors (hex, e.g. "17EF"), with its capabilities.
        // Opened with access 0: enough to read attributes and capabilities, never to send anything.
        public static List<HidInfo> Find(string[] vendors)
        {
            var result = new List<HidInfo>();
            Guid guid; Native.HidD_GetHidGuid(out guid);
            int length;
            if (Native.CM_Get_Device_Interface_List_Size(out length, ref guid, null, 0) != 0 || length <= 1) return result;
            var buffer = new char[length];
            if (Native.CM_Get_Device_Interface_List(ref guid, null, buffer, length, 0) != 0) return result;
            foreach (string path in new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string upper = path.ToUpperInvariant();
                bool wanted = false;
                foreach (string v in vendors) if (upper.Contains("VID_" + v)) wanted = true;
                if (!wanted) continue;
                var info = new HidInfo();
                info.Path = path;
                string[] parts = upper.Split('#');
                info.Id = parts.Length > 1 ? parts[1] : upper;
                result.Add(info);
                using (SafeFileHandle h = Native.CreateFile(path, 0, ShareMode, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero))
                {
                    if (h.IsInvalid) { info.Error = "could not open (Windows error " + Marshal.GetLastWin32Error() + ")"; continue; }
                    var a = new HiddAttributes(); a.Size = Marshal.SizeOf(typeof(HiddAttributes));
                    if (Native.HidD_GetAttributes(h, ref a)) { info.Vid = a.VendorId; info.Pid = a.ProductId; info.Version = a.VersionNumber; }
                    var name = new StringBuilder(128);
                    if (Native.HidD_GetProductString(h, name, 256)) info.Product = name.ToString();
                    IntPtr data;
                    if (!Native.HidD_GetPreparsedData(h, out data)) { info.Error = "no report descriptor"; continue; }
                    HidpCaps caps;
                    if (Native.HidP_GetCaps(data, out caps) == 0x110000)
                    {
                        info.UsagePage = caps.UsagePage; info.Usage = caps.Usage;
                        info.InputLength = caps.InputReportByteLength; info.OutputLength = caps.OutputReportByteLength;
                        info.FeatureLength = caps.FeatureReportByteLength;
                    }
                    else info.Error = "capabilities not readable";
                    Native.HidD_FreePreparsedData(data);
                }
            }
            return result;
        }

        public static string Hex(byte[] data) { return data == null ? "" : BitConverter.ToString(data).Replace('-', ' '); }

        // { AC line (0 battery, 1 plugged in, 255 unknown), battery percent (255 unknown) }, or null.
        public static int[] Power()
        {
            PowerStatus s;
            return Native.GetSystemPowerStatus(out s) ? new int[] { s.AcLine, s.BatteryPercent } : null;
        }

        // Whether two reports differ in any byte not marked as noise.
        public static bool Differs(byte[] previous, byte[] current, bool[] noise)
        {
            if (previous == null || previous.Length != current.Length) return true;
            for (int i = 0; i < current.Length; i++)
                if (previous[i] != current[i] && (noise == null || i >= noise.Length || !noise[i])) return true;
            return false;
        }

        public static void MarkNoise(byte[] previous, byte[] current, bool[] noise)
        {
            if (previous == null || previous.Length != current.Length) return;
            for (int i = 0; i < current.Length && i < noise.Length; i++) if (previous[i] != current[i]) noise[i] = true;
        }

        // Reads input reports from all readers for the given time. Never blocks longer than that.
        public static List<Report> Capture(HidReader[] readers, int milliseconds)
        {
            var reports = new List<Report>();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < milliseconds && reports.Count < 50000)
            {
                var waits = new List<WaitHandle>();
                for (int i = 0; i < readers.Length; i++) if (readers[i].Start()) waits.Add(readers[i].Done);
                if (waits.Count == 0) break;
                long left = milliseconds - clock.ElapsedMilliseconds;
                if (left <= 0) break;
                if (WaitHandle.WaitAny(waits.ToArray(), (int)Math.Min(left, 100)) == WaitHandle.WaitTimeout) continue;
                for (int i = 0; i < readers.Length; i++)
                {
                    byte[] data = readers[i].Finish();
                    if (data == null) continue;
                    var r = new Report(); r.Reader = i; r.Ms = clock.ElapsedMilliseconds; r.Data = data;
                    reports.Add(r);
                }
            }
            return reports;
        }
    }

    // Which values each byte position took, per kind of report.
    public sealed class Seen
    {
        readonly Dictionary<string, bool[][]> map = new Dictionary<string, bool[][]>();

        public void Add(string key, byte[] data)
        {
            bool[][] s;
            if (!map.TryGetValue(key, out s))
            {
                s = new bool[data.Length][];
                for (int i = 0; i < s.Length; i++) s[i] = new bool[256];
                map.Add(key, s);
            }
            for (int i = 0; i < data.Length && i < s.Length; i++) s[i][data[i]] = true;
        }

        public string[] Keys() { return new List<string>(map.Keys).ToArray(); }

        // Bytes that took values never seen at rest, e.g. "byte 18: 80 (at rest 00)". Noisy bytes are left out.
        public string NewValues(string key, Seen rest, bool[] noise)
        {
            bool[][] mine, theirs;
            if (!map.TryGetValue(key, out mine)) return "";
            if (rest == null || !rest.map.TryGetValue(key, out theirs)) return "this report was not seen at rest";
            var text = new StringBuilder();
            for (int i = 0; i < mine.Length; i++)
            {
                if (noise != null && i < noise.Length && noise[i]) continue;
                var fresh = new List<string>(); var before = new List<string>();
                for (int v = 0; v < 256; v++)
                {
                    bool atRest = i < theirs.Length && theirs[i][v];
                    if (mine[i][v] && !atRest) fresh.Add(v.ToString("X2"));
                    if (atRest) before.Add(v.ToString("X2"));
                }
                if (fresh.Count == 0) continue;
                if (text.Length > 0) text.Append("; ");
                text.Append("byte " + i + ": " + string.Join(" ", fresh.ToArray()) + " (at rest " + string.Join(" ", before.ToArray()) + ")");
            }
            return text.ToString();
        }
    }

    // One HID collection opened for reading input reports, with one overlapped read kept running.
    public sealed class HidReader : IDisposable
    {
        public readonly HidInfo Info;
        public string Error;
        public readonly ManualResetEvent Done = new ManualResetEvent(false);
        SafeFileHandle handle; IntPtr buffer, overlapped; bool pending; int length;

        public HidReader(HidInfo info) { Info = info; length = info.InputLength; }

        public bool Open()
        {
            handle = Native.CreateFile(Info.Path, Hid.GenericRead, Hid.ShareMode, IntPtr.Zero, Hid.OpenExisting, Hid.Overlapped, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int e = Marshal.GetLastWin32Error();
                Error = e == 5 ? "access denied (Windows keeps keyboards and mice to itself, or another app holds it)"
                      : e == 32 ? "in use by another app" : "Windows error " + e;
                return false;
            }
            buffer = Marshal.AllocHGlobal(length);
            overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
            return true;
        }

        // Starts a read unless one is running. False once the device has stopped answering.
        public bool Start()
        {
            if (Error != null) return false;
            if (pending) return true;
            var o = new NativeOverlapped();
            o.EventHandle = Done.SafeWaitHandle.DangerousGetHandle();
            Marshal.StructureToPtr(o, overlapped, false);
            if (!Native.ReadFile(handle, buffer, length, IntPtr.Zero, overlapped))
            {
                int e = Marshal.GetLastWin32Error();
                if (e != 997) { Error = "read failed (Windows error " + e + ")"; return false; }
            }
            pending = true;
            return true;
        }

        // The report the running read got, or null while it is still waiting.
        public byte[] Finish()
        {
            if (!pending) return null;
            int n;
            if (!Native.GetOverlappedResult(handle, overlapped, out n, false))
            {
                int e = Marshal.GetLastWin32Error();
                if (e == 996) return null;
                pending = false; Error = "read failed (Windows error " + e + ")"; return null;
            }
            pending = false;
            var data = new byte[n];
            Marshal.Copy(buffer, data, 0, n);
            return data;
        }

        public void Dispose()
        {
            if (pending) { int n; Native.CancelIoEx(handle, overlapped); Native.GetOverlappedResult(handle, overlapped, out n, true); pending = false; }
            if (handle != null) handle.Dispose();
            if (buffer != IntPtr.Zero) { Marshal.FreeHGlobal(buffer); buffer = IntPtr.Zero; }
            if (overlapped != IntPtr.Zero) { Marshal.FreeHGlobal(overlapped); overlapped = IntPtr.Zero; }
            Done.Dispose();
        }
    }
}
'@

$hidReady = $false
try {
    if (-not ('ScarlettDiag.Hid' -as [type])) { Add-Type -TypeDefinition $helperSource -ErrorAction Stop }
    $hidReady = $true
} catch { $hidProblem = $_.Exception.Message }

$elevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

Tell 'Scarlett Legion diagnostics. This only reads: it changes nothing on your device.'
if (-not $elevated) {
    Tell 'Tip: run it from an administrator PowerShell (right-click Start, Terminal (Admin)) for more firmware answers.'
}
Tell 'Most useful: run it once on battery and once plugged in.'
$capture = $false
if (-not $NoCapture) {
    try {
        $answer = Read-Host 'At the end, record button presses? About a minute; you press buttons when asked. (Y/N)'
        $capture = $answer -match '^\s*[yY]'
    } catch { $capture = $false }
}

Say 'Scarlett Legion Go diagnostics'
Say ('Run at {0:yyyy-MM-dd HH:mm} local time, PowerShell {1}, administrator: {2}' -f $started, $PSVersionTable.PSVersion, $(if ($elevated) { 'yes' } else { 'no' }))

# --- 1. Device ------------------------------------------------------------------------------------------------------
Section 'Device' {
    Item 'Manufacturer / model' { $c = Get-CimInstance Win32_ComputerSystem; "$($c.Manufacturer) / $($c.Model)" }
    Item 'Product name / version' { $p = Get-CimInstance Win32_ComputerSystemProduct; "$($p.Name) / $($p.Version)" }
    Item 'BIOS version / date' { $b = Get-CimInstance Win32_BIOS; '{0} / {1:yyyy-MM-dd}' -f $b.SMBIOSBIOSVersion, $b.ReleaseDate }
    Item 'Baseboard' { $b = Get-CimInstance Win32_BaseBoard; "$($b.Manufacturer) $($b.Product)" }
    Item 'Registry BIOS (Scarlett reads)' {
        $r = Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
        "SystemManufacturer=$($r.SystemManufacturer) SystemProductName=$($r.SystemProductName) SystemFamily=$($r.SystemFamily) BaseBoardManufacturer=$($r.BaseBoardManufacturer) BIOSVersion=$($r.BIOSVersion)"
    }
    Item 'Windows' {
        $o = Get-CimInstance Win32_OperatingSystem
        $v = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        "$($o.Caption) $($v.DisplayVersion), build $($o.BuildNumber).$($v.UBR), $($o.OSArchitecture)"
    }
    Item 'Administrator' { if ($elevated) { 'yes' } else { 'no (an administrator PowerShell gives more firmware answers)' } }
    Item 'Legion apps (Store)' {
        $found = @(Get-AppxPackage -Name '*Legion*' -ErrorAction Stop | ForEach-Object { "$($_.Name) $($_.Version)" })
        if ($found) { $found -join '; ' } else { 'none found for this user' }
    }
    Item 'Legion apps (installed programs)' {
        $keys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
                'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
                'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
        $found = @(Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like '*Legion*' } |
            ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" } | Sort-Object -Unique)
        if ($found) { $found -join '; ' } else { 'none found' }
    }
    Item 'Service DAService' {
        $s = Get-Service DAService -ErrorAction SilentlyContinue
        if ($s) { "$($s.Status), start type $($s.StartType)" } else { 'not installed' }
    }
    foreach ($name in 'LegionSpace', 'LSDaemon', 'LegionGoQuickSettings') {
        Item "Process $name" { if (Get-Process -Name $name -ErrorAction SilentlyContinue) { 'running' } else { 'not running' } }
    }
}

# --- 2. Sleep and power button --------------------------------------------------------------------------------------
Section 'Sleep and power button' {
    Say '  powercfg /a (sleep states, including hibernate):'
    try { powercfg /a 2>&1 | ForEach-Object { if ("$_".Trim()) { Say "    $_" } } } catch { Say "    error: $($_.Exception.Message)" }

    Say ''
    try {
        $devices = @(Get-PnpDevice -PresentOnly -ErrorAction Stop | Where-Object {
            $_.InstanceId -match 'ACPI000E|PNP0C0C|PNP0C40' -or $_.FriendlyName -match 'Portable Device Control|System Control' })
        $alarm = @($devices | Where-Object { $_.InstanceId -match 'ACPI000E' })
        Say ('  ACPI Time and Alarm device (ACPI000E): ' + $(if ($alarm) { 'present' } else { 'not found' }))
        Say '  Power button related devices:'
        foreach ($d in $devices) { Say ('    {0,-44} {1,-8} {2}' -f (HardwareId $d.InstanceId), $d.Status, $d.FriendlyName) }
        if (-not $devices) { Say '    none found' }
    } catch { Say "  devices: error: $($_.Exception.Message)" }

    foreach ($action in 'PBUTTONACTION', 'LIDACTION') {
        Say ''
        Say "  powercfg /q SCHEME_CURRENT SUB_BUTTONS $($action):"
        try {
            powercfg /q SCHEME_CURRENT SUB_BUTTONS $action 2>&1 | ForEach-Object { if ("$_".Trim()) { Say "    $("$_".Trim())" } }
        } catch { Say "    error: $($_.Exception.Message)" }
    }

    Say ''
    Say '  Last 30 Kernel-Power events 42, 107, 506, 507, 555, 566 (42 sleep, 107 resume, 506/507 Modern Standby in/out):'
    try {
        $filter = @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Power'; Id = 42, 107, 506, 507, 555, 566 }
        foreach ($e in Get-WinEvent -FilterHashtable $filter -MaxEvents 30 -ErrorAction Stop) {
            $x = [xml]$e.ToXml()
            $fields = @($x.Event.EventData.Data | Where-Object { $_ } | ForEach-Object { "$($_.GetAttribute('Name'))=$($_.InnerText)" })
            if (-not $fields -and $x.Event.UserData) {
                $fields = @($x.Event.UserData.FirstChild.ChildNodes | ForEach-Object { "$($_.LocalName)=$($_.InnerText)" })
            }
            Say ('    {0:yyyy-MM-dd HH:mm:ss}  {1,3}  {2}' -f $e.TimeCreated, $e.Id, ($fields -join ' '))
        }
    } catch { Say "    $($_.Exception.Message)" }
}

# --- 3. Lenovo firmware ---------------------------------------------------------------------------------------------
$wmiInstances = @{}
$wmiMethods = @{}

# Calls one Lenovo WMI method that only reads. Anything not named Get*/Is*/*_Get_* is refused.
function Invoke-LenovoGet([string]$class, [string]$method, [hashtable]$arguments = @{}) {
    if ($method -notmatch '^(Get|Is)|_Get_') { throw "refused: $method is not a read" }
    if (-not $wmiMethods.ContainsKey($class)) { return 'class not offered by this firmware' }
    if ($wmiMethods[$class] -notcontains $method) { return 'method not offered by this firmware' }
    if (-not $wmiInstances.ContainsKey($class)) {
        $wmiInstances[$class] = Get-CimInstance -Namespace root\WMI -ClassName $class -ErrorAction Stop | Select-Object -First 1
    }
    $instance = $wmiInstances[$class]
    if (-not $instance) { return 'no instance visible to this process (an administrator PowerShell may see it)' }
    $result = Invoke-CimMethod -InputObject $instance -MethodName $method -Arguments $arguments -ErrorAction Stop
    $parts = foreach ($p in $result.PSObject.Properties) { if ($p.Name -ne 'PSComputerName') { "$($p.Name)=$(Format-Value $p.Value)" } }
    $parts -join ', '
}

Section 'Lenovo firmware (root\WMI)' {
    Item 'Power source now' {
        $text = @()
        if ($hidReady) {
            $s = [ScarlettDiag.Hid]::Power()
            if ($s) { $text += $(switch ($s[0]) { 0 { 'on battery' } 1 { 'plugged in' } default { 'AC state unknown' } }); $text += "battery $($s[1])%" }
        }
        $b = Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($b) { $text += "(Win32_Battery status $($b.BatteryStatus), $($b.EstimatedChargeRemaining)%)" }
        $text -join ', '
    }
    Say '  Capability values can differ on battery and plugged in; a second run the other way is welcome.'
    Say ''

    $classes = @(Get-CimClass -Namespace root\WMI -ClassName 'LENOVO*' -ErrorAction Stop | Sort-Object CimClassName)
    if (-not $classes) { Say '  No LENOVO_* classes found.'; return }
    Say '  LENOVO_* classes:'
    foreach ($c in $classes) {
        $methods = @($c.CimClassMethods)
        $wmiMethods[$c.CimClassName] = @($methods | ForEach-Object { $_.Name })
        if ($methods) {
            Say "    $($c.CimClassName)"
            foreach ($m in $methods) {
                $params = @($m.Parameters | ForEach-Object {
                    $dir = @(); if ($_.Qualifiers['In']) { $dir += 'in' }; if ($_.Qualifiers['Out']) { $dir += 'out' }
                    '{0} {1} {2}' -f ($dir -join '/'), $_.CimType, $_.Name })
                Say "      $($m.Name)($($params -join ', '))"
            }
        } else {
            $props = @($c.CimClassProperties | ForEach-Object { $_.Name } | Where-Object { $_ -ne 'InstanceName' })
            Say "    $($c.CimClassName)  (data: $($props -join ', '))"
        }
    }

    Say ''
    Say '  LENOVO_GAMEZONE_DATA:'
    Item '  GetSmartFanMode (1 Quiet 2 Balanced 3 Performance 255 Custom)' { Invoke-LenovoGet 'LENOVO_GAMEZONE_DATA' 'GetSmartFanMode' }
    foreach ($method in 'IsSupportSmartFan', 'GetCPUTemp', 'GetGPUTemp') {
        Item "  $method" { Invoke-LenovoGet 'LENOVO_GAMEZONE_DATA' $method }
    }

    Say ''
    Say '  LENOVO_OTHER_METHOD GetFeatureValue:'
    $features = New-Object System.Collections.Generic.List[object]
    foreach ($f in @(
            @(0x0102FF00, 'SPL, sustained limit (custom)'), @(0x0101FF00, 'sPPT, slow boost (custom)'),
            @(0x0103FF00, 'fPPT, fast boost (custom)'), @(0x0106FF00, 'cross-loading limit (custom)'),
            @(0x0104FF00, 'CPU temperature limit (custom)'), @(0x0105FF00, 'APU SPL (custom)'),
            @(0x0107FF00, 'PL1 duration (custom)'))) { $features.Add($f) }
    $modes = @{ 1 = 'Quiet'; 2 = 'Balanced'; 3 = 'Performance' }
    foreach ($mode in 1, 2, 3) {
        foreach ($f in @(@(0x0102, 'SPL'), @(0x0101, 'sPPT'), @(0x0103, 'fPPT'), @(0x0106, 'cross-loading'))) {
            $features.Add(@((($f[0] -shl 16) -bor ($mode -shl 8)), "$($f[1]) ($($modes[$mode]))"))
        }
    }
    foreach ($f in @(
            @(0x04020000, 'fan full speed'), @(0x04030001, 'fan 1 speed (RPM)'), @(0x04030002, 'fan 2 speed (RPM)'),
            @(0x03010001, 'charge mode: long life'), @(0x03010002, 'charge mode 2'), @(0x03020000, 'force discharge'),
            @(0x05040000, 'CPU temperature'), @(0x05050000, 'GPU temperature'))) { $features.Add($f) }
    foreach ($f in $features) {
        $id = [uint32]$f[0]
        try { $value = Invoke-LenovoGet 'LENOVO_OTHER_METHOD' 'GetFeatureValue' @{ IDs = $id } } catch { $value = "error: $($_.Exception.Message)" }
        Say ('    0x{0:X8}  {1,-32} {2}' -f $id, $f[1], $value)
    }

    foreach ($class in 'LENOVO_CAPABILITY_DATA_00', 'LENOVO_CAPABILITY_DATA_01', 'LENOVO_FAN_TABLE_DATA') {
        Say ''
        if (-not $wmiMethods.ContainsKey($class)) { Say "  $($class): not present"; continue }
        try {
            $rows = @(Get-CimInstance -Namespace root\WMI -ClassName $class -ErrorAction Stop)
            if ($rows.Count -and $rows[0].CimInstanceProperties['IDs']) { $rows = @($rows | Sort-Object { [uint64]$_.IDs }) }
            Say "  $($class) ($($rows.Count) rows):"
            if (-not $rows) { Say '    no rows visible (an administrator PowerShell may see them)' }
            foreach ($row in $rows) {
                $cells = foreach ($p in $row.CimInstanceProperties) {
                    if ($p.Name -eq 'InstanceName') { continue }
                    if ($p.Name -eq 'IDs' -and $null -ne $p.Value) { 'IDs=0x{0:X8}' -f [uint32]$p.Value }
                    else { "$($p.Name)=$(Format-Value $p.Value)" }
                }
                Say "    $($cells -join ' ')"
            }
        } catch { Say "    error: $($_.Exception.Message)" }
    }

    Say ''
    Item 'LENOVO_FAN_METHOD Fan_Get_Table (fan 1, sensor 0)' {
        Invoke-LenovoGet 'LENOVO_FAN_METHOD' 'Fan_Get_Table' @{ FanID = [uint32]1; SensorID = [uint32]0 }
    }
}

# --- 4. Controllers -------------------------------------------------------------------------------------------------
$legionCollection = 'VID_17EF&PID_(618[2-5]|61E[B-E])|VID_1A86&PID_E31[01]'
$hid = @()
Section 'Controllers' {
    Say '  Present devices with vendor 17EF (Lenovo) or 1A86 (Go S controls):'
    $devices = @(Get-PnpDevice -PresentOnly -ErrorAction Stop | Where-Object { $_.InstanceId -match 'VID_17EF|VID_1A86' } | Sort-Object InstanceId)
    foreach ($d in $devices) { Say ('    {0,-16} {1,-46} {2,-8} {3}' -f $d.Class, (HardwareId $d.InstanceId), $d.Status, $d.FriendlyName) }
    if (-not $devices) { Say '    none found' }

    # Enhanced sleep switches the XInput gamepad's USB interface off and on around a frozen game (Controller reconnect
    # after sleep: Gamepad only). It is the first MI_ interface above the gamepad's IG_ collection, and must never be one
    # Scarlett reads or writes the controller through: MI_01 to MI_03 on the Go and Go 2, MI_03 and MI_06 on the Go S.
    Say ''
    Say '  XInput gamepad collections (IG_) and the interface Scarlett would switch around sleep:'
    $pads = @($devices | Where-Object { $_.InstanceId -match '^HID\\.*&IG_' })
    foreach ($p in $pads) {
        $chain = @()
        $node = $p.InstanceId
        $switched = $null
        foreach ($hop in 1..3) {
            try { $node = (Get-PnpDeviceProperty -InstanceId $node -KeyName 'DEVPKEY_Device_Parent' -ErrorAction Stop).Data }
            catch { $chain += "unknown: $($_.Exception.Message)"; break }
            if (-not $node) { break }
            $chain += (HardwareId $node)
            if ($node -match '^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}&MI_[0-9A-F]{2}\\') { $switched = $node; break }
        }
        Say ('    {0}' -f (HardwareId $p.InstanceId))
        Say ('      parents, nearest first: {0}' -f ($chain -join ', '))
        if (-not $switched) { Say '      no USB interface found above it: Scarlett would set nothing up' }
        elseif ($switched -match '^USB\\VID_17EF.*&MI_0[123]\\' -or $switched -match '^USB\\VID_1A86.*&MI_0[36]\\') {
            Say "      $(HardwareId $switched) is one Scarlett keeps on: it would refuse to switch it" }
        else { Say "      Scarlett would switch $(HardwareId $switched)" }
    }
    if (-not $pads) { Say '    none found (DirectInput and FPS modes have no XInput gamepad)' }
    try {
        $off = Get-ScheduledTask -TaskName 'ScarlettControllerOff' -ErrorAction Stop
        Say "  Gamepad only is set up: the switch-off task runs $($off.Actions[0].Execute) $($off.Actions[0].Arguments)"
    } catch { Say '  Gamepad only is not set up (no ScarlettControllerOff task)' }

    Say ''
    if (-not $hidReady) { Say "  HID details unavailable: the helper did not load ($hidProblem)"; return }
    $script:hid = @([ScarlettDiag.Hid]::Find(@('17EF', '1A86')) | Where-Object { $_.Id -match $legionCollection } | Sort-Object Id)
    Say '  HID collections of the Legion controllers:'
    foreach ($h in $script:hid) {
        if ($h.Error) { Say "    $($h.Id): $($h.Error)"; continue }
        Say ('    {0}  usage page 0x{1:X4} usage 0x{2:X4}  input {3} output {4} feature {5} bytes  version 0x{6:X4}  "{7}"' -f
            $h.Id, $h.UsagePage, $h.Usage, $h.InputLength, $h.OutputLength, $h.FeatureLength, $h.Version, $h.Product)
    }
    if (-not $script:hid) { Say '    none found' }
}

# --- 5. Button capture ----------------------------------------------------------------------------------------------
Section 'Button capture' {
    if (-not $capture) { Say '  Skipped (-NoCapture, or answered No).'; return }
    if (-not $hidReady) { Say '  Skipped: the HID helper did not load.'; return }
    $targets = @($hid | Where-Object { -not $_.Error -and $_.InputLength -gt 0 -and (
        ($_.Id -match 'VID_17EF' -and $_.UsagePage -eq 0xFFA0 -and $_.Usage -eq 1) -or
        ($_.Id -match 'VID_1A86' -and $_.Id -match 'MI_0[256]')) })
    if (-not $targets) { Say '  No vendor collection of a Legion controller found; nothing to record.'; return }

    $readers = New-Object System.Collections.Generic.List[ScarlettDiag.HidReader]
    $labels = @()
    try {
        foreach ($t in $targets) {
            $r = [ScarlettDiag.HidReader]::new($t)
            if ($r.Open()) { $readers.Add($r); $labels += "r$($readers.Count)"; Say "  r$($readers.Count) = $($t.Id) (input $($t.InputLength) bytes)" }
            else { Say "  $($t.Id): could not open for reading: $($r.Error)"; $r.Dispose() }
        }
        if ($readers.Count -eq 0) { Say '  No collection could be opened (is Legion Space holding them?).'; return }

        $isGo = [bool]($targets | Where-Object { $_.Id -match 'VID_17EF' })
        $isGoS = [bool]($targets | Where-Object { $_.Id -match 'VID_1A86' })
        $press = 'for about a second, let go, then press it once more.'
        $steps = @(, @('rest', 'Put the device down and touch nothing (this measures sensor noise).'))
        foreach ($b in 'Legion L', 'Legion R') { $steps += , @($b, "Press and hold $b $press") }
        if ($isGo) { foreach ($b in 'Y1', 'Y2', 'Y3', 'M1', 'M2', 'M3') { $steps += , @($b, "Press and hold $b $press") } }
        if ($isGoS) {
            $steps += , @('Y1', "Press and hold Y1 (left back paddle) $press")
            $steps += , @('Y2', "Press and hold Y2 (right back paddle) $press")
            $steps += , @('touchpad', 'Touch the touchpad, slide your finger across it, then tap it once.')
        }
        $steps += , @('touch nothing', 'Touch nothing again.')

        Tell ''
        Tell "Button recording: $($steps.Count) steps of 4 seconds. If a button opens another window, just let it; the recording carries on."
        $array = $readers.ToArray()
        $noise = @{}; $last = @{}; $rest = $null
        $n = 0
        foreach ($step in $steps) {
            $n++
            Tell ''
            Tell "Step $n of $($steps.Count): $($step[1])"
            Tell '  Recording starts in 3 seconds...'
            Start-Sleep -Seconds 3
            Tell '  Recording now.'
            $reports = [ScarlettDiag.Hid]::Capture($array, 4000)
            Tell '  Done.'

            Say ''
            Say "  Step $n, $($step[0]): $($step[1])"
            $seen = New-Object ScarlettDiag.Seen
            $shown = 0; $total = 0
            foreach ($rep in $reports) {
                $total++
                $key = '{0}:{1:X2}:{2}' -f $rep.Reader, $rep.Data[0], $rep.Data.Length
                $seen.Add($key, $rep.Data)
                if ($step[0] -eq 'rest') {
                    if (-not $noise.ContainsKey($key)) {
                        $noise[$key] = New-Object bool[] $rep.Data.Length
                        Say ('    {0,5} ms  {1}  {2}' -f $rep.Ms, $labels[$rep.Reader], [ScarlettDiag.Hid]::Hex($rep.Data))
                    }
                    [ScarlettDiag.Hid]::MarkNoise($last[$key], $rep.Data, $noise[$key])
                } elseif ([ScarlettDiag.Hid]::Differs($last[$key], $rep.Data, $noise[$key])) {
                    if ($shown -lt 60) { Say ('    {0,5} ms  {1}  {2}' -f $rep.Ms, $labels[$rep.Reader], [ScarlettDiag.Hid]::Hex($rep.Data)) }
                    $shown++
                }
                $last[$key] = $rep.Data
            }
            if ($step[0] -eq 'rest') {
                $rest = $seen
                foreach ($key in $noise.Keys) {
                    $noisy = @(for ($i = 0; $i -lt $noise[$key].Length; $i++) { if ($noise[$key][$i]) { $i } })
                    Say "    noisy bytes at rest in $($key): $(if ($noisy) { $noisy -join ' ' } else { 'none' }) (ignored below)"
                }
                Say "    $total reports read"
            } else {
                Say ("    $total reports read, $shown changed" + $(if ($shown -gt 60) { ' (first 60 shown)' } else { '' }))
                foreach ($key in $seen.Keys()) {
                    $new = $seen.NewValues($key, $rest, $noise[$key])
                    if ($new) { Say "    new vs rest in $($key): $new" }
                }
            }
            foreach ($r in $readers) { if ($r.Error) { Say "    $($r.Info.Id): $($r.Error)" } }
        }
        Say ''
        Say '  Keys are reader:first byte (report id):length.'
    } finally {
        foreach ($r in $readers) { $r.Dispose() }
    }
}

# --- 6. What to do next ---------------------------------------------------------------------------------------------
Section 'What to do next' {
    Say '  Attach this file to https://github.com/Eltarras/scarlett/issues/11 and say which model you have.'
    Say '  A second run with the other power source (battery or plugged in) is welcome too.'
}

$name = 'scarlett-legion-diagnostics-{0:yyyyMMdd-HHmmss}.txt' -f $started
$folders = @([Environment]::GetFolderPath('Desktop'), (Get-Location).Path) | Where-Object { $_ -and (Test-Path $_) }
$saved = $null
foreach ($folder in $folders) {
    try { $path = Join-Path $folder $name; $lines | Out-File -FilePath $path -Encoding utf8 -Width 4096; $saved = $path; break } catch { }
}
Tell ''
if ($saved) { Tell "Saved: $saved" } else { Tell 'Could not save the report file; please copy the text above instead.' }
