# Builds a release zip that installs on any 64-bit Windows 10/11 PC without the .NET SDK or runtime.
#   dist\RoboaEditor.zip
#     install.cmd   double-click to install (runs app\install.ps1 -Source app)
#     README.txt    install / uninstall notes for people
#     app\          self-contained publish output, plus install.ps1 for uninstalling later
#   dist\RoboaEditor.exe
#     portable single file: the same app and plugins bundled into one exe that unpacks itself on first run
# The file names carry no version: the portable exe updates itself in place and keeps the name it was downloaded with,
# so a versioned name would go stale, and a fixed name gives a stable releases/latest/download link.
# The version comes from Directory.Build.props unless -Version is given.
param([string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\RoboaEditor.App\RoboaEditor.App.csproj'
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
$appName = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup.AssemblyName | Where-Object { $_ } | Select-Object -First 1
$dist = Join-Path $root 'dist'
$name = $appName
$staging = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zip -Force -ErrorAction SilentlyContinue
$app = Join-Path $staging 'app'

dotnet publish $project -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $app --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force

Copy-Item (Join-Path $PSScriptRoot 'install.ps1') (Join-Path $app 'install.ps1')
# An installed copy's updater only takes a zip whose app folder holds install.ps1 and an exe named after that copy:
# MediaPlayer.exe up to 1.3.1, RoboaViewer.exe up to 1.17. Empty files of those names let old installs update;
# install.ps1 neither copies nor runs them, and moves the install over to the current name.
foreach ($legacyName in @('MediaPlayer', 'RoboaViewer')) {
    if ($appName -ne $legacyName) { New-Item (Join-Path $app "$legacyName.exe") -ItemType File | Out-Null }
}
Copy-Item (Join-Path $PSScriptRoot 'release-readme.txt') (Join-Path $staging 'README.txt')
Set-Content (Join-Path $staging 'install.cmd') -Encoding Ascii -Value @(
    '@echo off',
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0app\install.ps1" -Source "%~dp0app"',
    'if errorlevel 1 pause'
)

Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($staging, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
Remove-Item $staging -Recurse -Force
Write-Host "Packaged $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"

$single = Join-Path $dist "$name-single"
$exe = Join-Path $dist "$name.exe"
Remove-Item $single -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $exe -Force -ErrorAction SilentlyContinue
dotnet publish $project -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $single --nologo -v q `
    -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (single file) failed' }
Move-Item (Join-Path $single "$appName.exe") $exe
Remove-Item $single -Recurse -Force
Write-Host "Packaged $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"
exit 0
