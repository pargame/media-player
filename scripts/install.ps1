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
# Earlier names of the app, oldest first: MediaPlayer.exe up to 1.3.1, RoboaViewer.exe up to 1.17.
# Each was installed and registered under its own name (see the migration below).
$legacyNames = @('MediaPlayer', 'RoboaViewer')
if ($Source) {
    $Source = (Resolve-Path $Source).Path
    # Release zips also carry empty exes with the earlier names only so that old updaters accept them; skip them.
    $appName = (Get-ChildItem $Source -Filter *.exe | Where-Object { $_.Name -ne 'createdump.exe' -and $_.Length -gt 0 } | Select-Object -First 1).BaseName
    if (-not $appName) { throw "No app found in $Source" }
}
else {
    $root = Split-Path $PSScriptRoot -Parent
    $project = Join-Path $root 'src\RoboaEditor.App\RoboaEditor.App.csproj'
    $appName = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1
}
# Installing moves installs under an earlier name over to this name. An old updater passes the old folder as
# -Destination; install to this name's own folder instead.
$legacy = @(foreach ($legacyName in $legacyNames) {
    if ($legacyName -eq $appName) { continue }
    $key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$legacyName"
    $dir = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation
    if ($dir) { [pscustomobject]@{ Name = $legacyName; Key = $key; Dir = $dir } }
})
$fromLegacyUpdater = $Destination -and ($legacy | Where-Object { $Destination.TrimEnd('\') -eq $_.Dir.TrimEnd('\') })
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
    $skip = @('/XF') + @($legacyNames | Where-Object { $_ -ne $appName } | ForEach-Object { "$_.exe" })
    robocopy $From $Destination /MIR @skip /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy to $Destination failed (robocopy $LASTEXITCODE)" }
    # Files extracted from a downloaded zip carry the internet zone mark; clear it so Windows does not warn on every start.
    Get-ChildItem $Destination -Recurse -File | Unblock-File
}

# Removes installs under earlier names: their file types (the new app registers the same ProgIDs again right after,
# so default-app choices stay), their Start menu shortcut, their Settings > Apps entry and their folder.
function Remove-Legacy {
    foreach ($old in $legacy) {
        Get-Process $old.Name -ErrorAction SilentlyContinue |
            Where-Object { $_.Path -and $_.Path.StartsWith($old.Dir, [StringComparison]::OrdinalIgnoreCase) } |
            Stop-Process -Force
        $oldName = (Get-ItemProperty "HKCU:\Software\$($old.Name)\Capabilities" -ErrorAction SilentlyContinue).ApplicationName
        $oldExe = Join-Path $old.Dir "$($old.Name).exe"
        if ((Test-Path $oldExe) -and (Get-Item $oldExe).Length -gt 0) { Start-Process $oldExe -ArgumentList '--unregister' -Wait }
        if ($oldName) { Remove-Item (Join-Path $programs "$oldName.lnk") -ErrorAction SilentlyContinue }
        Remove-Item $old.Key -Recurse -ErrorAction SilentlyContinue
        Remove-Item "HKCU:\Software\$($old.Name)" -Recurse -ErrorAction SilentlyContinue
        if ($old.Dir.TrimEnd('\') -ne $Destination.TrimEnd('\')) {
            # The old updater started from the old folder; a process's current folder cannot be deleted.
            Set-Location $env:TEMP
            [Environment]::CurrentDirectory = $env:TEMP
            Remove-Item $old.Dir -Recurse -Force -ErrorAction SilentlyContinue
        }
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
# The old updater restarts the old exe, which is gone now, so start the new one here. Its $OpenPath (the files the user
# had open, joined with | since 1.14) is visible through PowerShell's dynamic scoping because the updater runs this
# script with &.
if ($fromLegacyUpdater) {
    $open = Get-Variable OpenPath -ValueOnly -ErrorAction SilentlyContinue
    $files = @("$open".Split('|') | Where-Object { $_ } | ForEach-Object { '"' + $_ + '"' })
    if ($files.Count) { Start-Process $exe -ArgumentList $files } else { Start-Process $exe }
    exit 0
}
# On first install, open this app's page in Settings > Default apps so the user can pick it.
# A moved install keeps the user's picks, so it is not a first install.
if (-not $previous -and -not $legacy) { Start-Process "ms-settings:defaultapps?registeredAppUser=$([uri]::EscapeDataString($name))" }
exit 0
