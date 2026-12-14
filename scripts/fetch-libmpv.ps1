# Downloads x64 libmpv-2.dll from a shinchiro/mpv-winbuild-cmake release into Destination.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Tag = 'latest'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$api = 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases'
$url = if ($Tag -eq 'latest') { "$api/latest" } else { "$api/tags/$Tag" }
$release = Invoke-RestMethod $url -Headers @{ 'User-Agent' = 'media-player-build' }

# mpv-dev-x86_64-<date> is the generic build; the -v3 variant requires AVX2.
$asset = $release.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d' } | Select-Object -First 1
if (-not $asset) { throw "release $($release.tag_name) has no mpv-dev-x86_64 asset" }

$work = Join-Path ([IO.Path]::GetTempPath()) ("libmpv-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $archive = Join-Path $work $asset.name
    Invoke-WebRequest $asset.browser_download_url -OutFile $archive -UseBasicParsing
    $extract = Join-Path $work 'x'
    New-Item -ItemType Directory -Path $extract | Out-Null
    tar -xf $archive -C $extract
    if ($LASTEXITCODE -ne 0) { throw "failed to extract $($asset.name)" }

    $dll = Get-ChildItem $extract -Recurse -Filter 'libmpv-2.dll' | Select-Object -First 1
    if (-not $dll) { throw "libmpv-2.dll not found in $($asset.name)" }

    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Copy-Item $dll.FullName $Destination -Force
    Set-Content -Path (Join-Path $Destination 'VERSION.txt') -Value $asset.name -Encoding ascii
    Write-Host "libmpv: $($asset.name) -> $Destination"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
