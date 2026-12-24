# Development only. Installs the current Debug build next to any other Scarlett as its own app,
# "Scarlett Legion Preview", and opens it pretending to be a Legion Go (see Scarlett/Services/DevPreview.cs).
# Nothing is sent to hardware in this mode. Run on the Windows machine, from the repository folder, after:
#   dotnet build Scarlett\Scarlett.csproj -c Debug -p:Platform=ARM64     (or x64)
# Usage: scripts\preview-device.ps1 [-Product 83N0] [-Platform ARM64] [-Fresh]
#   -Product  Lenovo's product id: 83E1 Legion Go, 83N0 Legion Go 2, 83L3 Legion Go S
#   -Fresh    forget the preview's settings first, so first-run setup shows again
param(
    [string]$Product = '83N0',
    [ValidateSet('ARM64', 'x64')][string]$Platform = 'ARM64',
    [switch]$Fresh
)
$ErrorActionPreference = 'Stop'
$name = 'ScarlettLegionPreview'
$rid = if ($Platform -eq 'ARM64') { 'win-arm64' } else { 'win-x64' }
$src = Join-Path (Get-Location) "Scarlett\bin\$Platform\Debug\net9.0-windows10.0.26100.0\$rid"
if (-not (Test-Path (Join-Path $src 'AppxManifest.xml'))) { throw "No build at $src" }

Get-Process Scarlett -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "*Scarlett-Legion-Preview*" } | Stop-Process -Force

# A fresh layout folder each time: the registered app never locks the build folder, and Windows
# never sees the same version with a changed manifest.
$root = Join-Path $env:LOCALAPPDATA 'Scarlett-Legion-Preview'
New-Item -ItemType Directory -Force $root | Out-Null
$n = 1 + [int](Get-Content "$root\counter" -ErrorAction SilentlyContinue)
$dst = Join-Path $root $n
robocopy $src $dst /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy failed ($LASTEXITCODE)" }

$manifest = Join-Path $dst 'AppxManifest.xml'
[xml]$m = Get-Content $manifest
$v = [version]$m.Package.Identity.Version
$m.Package.Identity.Name = $name
$m.Package.Identity.Version = '{0}.{1}.{2}.{3}' -f $v.Major, $v.Minor, $v.Build, $n
$m.Package.Properties.DisplayName = 'Scarlett Legion Preview'
$m.Package.Applications.Application.VisualElements.DisplayName = 'Scarlett Legion Preview'
$m.Save($manifest)

Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ForceApplicationShutdown
Set-Content "$root\counter" $n
$package = Get-AppxPackage $name
Get-ChildItem $root -Directory | Where-Object { $_.Name -ne "$n" } |
    ForEach-Object { Remove-Item $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }

$state = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\LocalState"
New-Item -ItemType Directory -Force $state | Out-Null
if ($Fresh) { Remove-Item (Join-Path $state 'scarlett-settings.json'), (Join-Path $state 'scarlett-settings.json.bak') -ErrorAction SilentlyContinue }
Set-Content (Join-Path $state 'dev-device') $Product

Start-Process explorer.exe "shell:AppsFolder\$($package.PackageFamilyName)!App"
"previewing $Product as $($package.PackageFamilyName) v$($package.Version)"
