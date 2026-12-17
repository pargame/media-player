# Builds the release: one portable exe that runs on any 64-bit Windows 10/11 PC without the .NET SDK or runtime.
#   dist\RoboaEditor.exe
#     the app, its plugins and the Hangul editor bundled into one exe that unpacks itself on first run
# The file name carries no version: the app updates itself in place and keeps the name it was downloaded with,
# so a versioned name would go stale, and a fixed name gives a stable releases/latest/download link.
# The version comes from Directory.Build.props unless -Version is given.
# -Channel alpha builds the pre-release app that scripts\alpha.ps1 puts on the desktop: dist\RoboaEditorAlpha.exe.
param([string]$Version, [string]$Channel)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'src\RoboaEditor.App\RoboaEditor.App.csproj'
if (-not $Version) {
    $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
$names = ([xml](Get-Content $project -Raw -Encoding UTF8)).Project.PropertyGroup | Where-Object { $_.AssemblyName }
$appName = ($names | Where-Object { [bool]$_.Condition -eq ($Channel -eq 'alpha') } | Select-Object -First 1).AssemblyName
$dist = Join-Path $root 'dist'
$single = Join-Path $dist "$appName-single"
$exe = Join-Path $dist "$appName.exe"
Remove-Item $single -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $exe -Force -ErrorAction SilentlyContinue
dotnet publish $project -c Release -r win-x64 --self-contained -p:Version=$Version -p:DebugType=none -o $single --nologo -v q `
    -p:Channel=$Channel "-p:BuildStamp=$(Get-Date -Format 'MM-dd HH:mm')" `
    -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:ReadyToRunPlugins=true
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish (single file) failed' }
Move-Item (Join-Path $single "$appName.exe") $exe
Remove-Item $single -Recurse -Force
Write-Host "Packaged $exe ($([math]::Round((Get-Item $exe).Length / 1MB)) MB)"
exit 0
