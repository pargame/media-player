# Publishes the app for the current user, registers it as a default-app candidate,
# and adds a Start menu shortcut. Run with -Uninstall to undo everything.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param(
    [string]$Destination,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\MediaPlayer.App\MediaPlayer.App.csproj'
$appName = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1
if (-not $Destination) { $Destination = Join-Path $env:LOCALAPPDATA "Programs\$appName" }
$exe = Join-Path $Destination "$appName.exe"
$programs = [Environment]::GetFolderPath('Programs')
$capsKey = "HKCU:\Software\$appName\Capabilities"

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

if ($Uninstall) {
    $name = Get-DisplayName
    Stop-Installed
    if (Test-Path $exe) { Invoke-App '--unregister' }
    if ($name) { Remove-Item (Join-Path $programs "$name.lnk") -ErrorAction SilentlyContinue }
    Remove-Item $Destination -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "Removed $Destination"
    return
}

$staging = Join-Path ([IO.Path]::GetTempPath()) ("$appName-publish-" + [guid]::NewGuid())
try {
    dotnet publish $project -c Release -o $staging --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

    Stop-Installed
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    robocopy $staging $Destination /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "copy to $Destination failed (robocopy $LASTEXITCODE)" }
}
finally {
    Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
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

Write-Host "Installed to $Destination"
# On first install, open this app's page in Settings > Default apps so the user can pick it.
if (-not $previous) { Start-Process "ms-settings:defaultapps?registeredAppUser=$([uri]::EscapeDataString($name))" }
