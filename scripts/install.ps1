# Installs the app for the current user, registers it as a default-app candidate,
# adds a Start menu shortcut and an entry in Settings > Apps. Run with -Uninstall to undo everything.
#   From the repository : builds with dotnet publish, then installs.
#   From a release zip  : -Source points at the already published app folder (see scripts/package.ps1).
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param(
    [string]$Destination,
    [string]$Source,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
# Up to 1.3.1 the app was MediaPlayer.exe, installed and registered under that name (see the migration below).
$legacyName = 'MediaPlayer'
if ($Source) {
    $Source = (Resolve-Path $Source).Path
    # Release zips also carry an empty MediaPlayer.exe only so that the 1.3.1 updater accepts them; skip it.
    $appName = (Get-ChildItem $Source -Filter *.exe | Where-Object { $_.Name -ne 'createdump.exe' -and $_.Length -gt 0 } | Select-Object -First 1).BaseName
    if (-not $appName) { throw "No app found in $Source" }
}
else {
    $root = Split-Path $PSScriptRoot -Parent
    $project = Join-Path $root 'src\RoboaViewer.App\RoboaViewer.App.csproj'
    $appName = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1
}
# Installing moves a MediaPlayer.exe install over to this name. The old updater passes the old folder as -Destination;
# install to this name's own folder instead.
$legacyKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$legacyName"
$legacyDir = if ($appName -ne $legacyName) { (Get-ItemProperty $legacyKey -ErrorAction SilentlyContinue).InstallLocation }
$fromLegacyUpdater = $legacyDir -and $Destination -and $Destination.TrimEnd('\') -eq $legacyDir.TrimEnd('\')
if ($fromLegacyUpdater) { $Destination = $null }
if (-not $Destination) { $Destination = Join-Path $env:LOCALAPPDATA "Programs\$appName" }
$exe = Join-Path $Destination "$appName.exe"
$programs = [Environment]::GetFolderPath('Programs')
$capsKey = "HKCU:\Software\$appName\Capabilities"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appName"

function Get-DisplayName {
    (Get-ItemProperty $capsKey -ErrorAction SilentlyContinue).ApplicationName
}

function Stop-Installed {
    Get-Process $appName -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($Destination, [StringComparison]::OrdinalIgnoreCase) } |
        Stop-Process -Force
}

function Invoke-App([string]$Switch) {
    $p = Start-Process $exe -ArgumentList $Switch -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "$appName $Switch failed with exit code $($p.ExitCode)" }
}

function Copy-App([string]$From) {
    Stop-Installed
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    $skip = if ($appName -ne $legacyName) { @('/XF', "$legacyName.exe") } else { @() }
    robocopy $From $Destination /MIR @skip /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy to $Destination failed (robocopy $LASTEXITCODE)" }
    # Files extracted from a downloaded zip carry the internet zone mark; clear it so Windows does not warn on every start.
    Get-ChildItem $Destination -Recurse -File | Unblock-File
}

# Removes the MediaPlayer.exe install: its file types (the new app registers the same ProgIDs again right after,
# so default-app choices stay), its Settings > Apps entry and its folder.
function Remove-Legacy {
    if (-not $legacyDir) { return }
    Get-Process $legacyName -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith($legacyDir, [StringComparison]::OrdinalIgnoreCase) } |
        Stop-Process -Force
    $legacyExe = Join-Path $legacyDir "$legacyName.exe"
    if (Test-Path $legacyExe) { Start-Process $legacyExe -ArgumentList '--unregister' -Wait }
    Remove-Item $legacyKey -Recurse -ErrorAction SilentlyContinue
    if ($legacyDir.TrimEnd('\') -ne $Destination.TrimEnd('\')) {
        # The old updater started from the old folder; a process's current folder cannot be deleted.
        Set-Location $env:TEMP
        [Environment]::CurrentDirectory = $env:TEMP
        Remove-Item $legacyDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($Uninstall) {
    $name = Get-DisplayName
    Stop-Installed
    if (Test-Path $exe) { Invoke-App '--unregister' }
    if ($name) { Remove-Item (Join-Path $programs "$name.lnk") -ErrorAction SilentlyContinue }
    Remove-Item $uninstallKey -Recurse -ErrorAction SilentlyContinue
    Set-Location $env:TEMP
    Remove-Item $Destination -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Removed $Destination"
    exit 0
}

if ($Source) {
    if ($Source.TrimEnd('\') -ne $Destination.TrimEnd('\')) { Copy-App $Source }
}
else {
    $staging = Join-Path ([IO.Path]::GetTempPath()) ("$appName-publish-" + [guid]::NewGuid())
    try {
        dotnet publish $project -c Release -o $staging --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
        Copy-Item $PSCommandPath (Join-Path $staging 'install.ps1')
        Copy-App $staging
    }
    finally {
        Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Remove-Legacy
$previous = Get-DisplayName
Invoke-App '--register'
$name = Get-DisplayName
if ($previous -and $previous -ne $name) { Remove-Item (Join-Path $programs "$previous.lnk") -ErrorAction SilentlyContinue }

$shell = New-Object -ComObject WScript.Shell
$link = $shell.CreateShortcut((Join-Path $programs "$name.lnk"))
$link.TargetPath = $exe
$link.WorkingDirectory = $Destination
$link.Save()

# Settings > Apps entry. The installed copy of this script does the uninstall.
$installed = Join-Path $Destination 'install.ps1'
New-Item $uninstallKey -Force | Out-Null
$version = (Get-Item $exe).VersionInfo
$entry = @{
    DisplayName     = $name
    DisplayIcon     = "`"$exe`",0"
    DisplayVersion  = $version.FileVersion
    Publisher       = $version.CompanyName
    InstallLocation = $Destination
    UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installed`" -Uninstall -Source `"$Destination`""
}
foreach ($key in $entry.Keys) { Set-ItemProperty $uninstallKey -Name $key -Value $entry[$key] }
Set-ItemProperty $uninstallKey -Name NoModify -Value 1 -Type DWord
Set-ItemProperty $uninstallKey -Name NoRepair -Value 1 -Type DWord
$size = (Get-ChildItem $Destination -Recurse -File | Measure-Object Length -Sum).Sum
Set-ItemProperty $uninstallKey -Name EstimatedSize -Value ([int]($size / 1KB)) -Type DWord

Write-Host "Installed to $Destination"
# The old updater restarts the old exe, which is gone now, so start the new one here. Its $OpenPath (the file the user
# was opening) is visible through PowerShell's dynamic scoping because the updater runs this script with &.
if ($fromLegacyUpdater) {
    $open = Get-Variable OpenPath -ValueOnly -ErrorAction SilentlyContinue
    if ($open) { Start-Process $exe -ArgumentList ('"' + $open + '"') } else { Start-Process $exe }
    exit 0
}
# On first install, open this app's page in Settings > Default apps so the user can pick it.
# A moved MediaPlayer.exe install keeps the user's picks, so it is not a first install.
if (-not $previous -and -not $legacyDir) { Start-Process "ms-settings:defaultapps?registeredAppUser=$([uri]::EscapeDataString($name))" }
exit 0
