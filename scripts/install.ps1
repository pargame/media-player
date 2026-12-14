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
if ($Source) {
    $Source = (Resolve-Path $Source).Path
    $appName = (Get-ChildItem $Source -Filter *.exe | Where-Object Name -ne 'createdump.exe' | Select-Object -First 1).BaseName
    if (-not $appName) { throw "No app found in $Source" }
}
else {
    $root = Split-Path $PSScriptRoot -Parent
    $project = Join-Path $root 'src\MediaPlayer.App\MediaPlayer.App.csproj'
    $appName = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1
}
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
    robocopy $From $Destination /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy to $Destination failed (robocopy $LASTEXITCODE)" }
    # Files extracted from a downloaded zip carry the internet zone mark; clear it so Windows does not warn on every start.
    Get-ChildItem $Destination -Recurse -File | Unblock-File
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
# On first install, open this app's page in Settings > Default apps so the user can pick it.
if (-not $previous) { Start-Process "ms-settings:defaultapps?registeredAppUser=$([uri]::EscapeDataString($name))" }
exit 0
