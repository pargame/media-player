# Builds a release zip that installs on any 64-bit Windows 10/11 PC without the .NET SDK or runtime.
#   dist\Viewer-<version>-win-x64.zip
#     install.cmd   double-click to install (runs app\install.ps1 -Source app)
#     README.txt    install / uninstall notes for people
#     app\          self-contained publish output, plus install.ps1 for uninstalling later
# The version comes from Directory.Build.props unless -Version is given.
param([string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\MediaPlayer.App\MediaPlayer.App.csproj'
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
$dist = Join-Path $root 'dist'
$name = "Viewer-$Version-win-x64"
$staging = Join-Path $dist $name
$zip = Join-Path $dist "$name.zip"

Remove-Item $staging -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zip -Force -ErrorAction SilentlyContinue
$app = Join-Path $staging 'app'

dotnet publish $project -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $app --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item -Force

Copy-Item (Join-Path $PSScriptRoot 'install.ps1') (Join-Path $app 'install.ps1')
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
exit 0
