# Downloads the Hangul (HWP/HWPX) editor that the app shows in a WebView2: the rhwp-studio build shipped in rhwp's
# Chrome extension (MIT, github.com/edwardkim/rhwp) and the @rhwp/editor bridge from npm (MIT). Every file is pinned
# by version and hash; a download that does not match is refused.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$downloads = @(
    @{ Name = 'studio.zip'; Url = 'https://github.com/edwardkim/rhwp/releases/download/v0.9.0/rhwp-chrome-0.9.0.zip';
       Sha256 = 'db24306cc91e7fdf876f393ca3f2235f97546fc6413f6074223362b69d96820f' },
    @{ Name = 'editor.tgz'; Url = 'https://registry.npmjs.org/@rhwp/editor/-/editor-0.9.2.tgz';
       Sha256 = '1f3a7fc71c0e4aaa078377cf45468274dcab6e79239bff762d95e1fd9245032a' },
    @{ Name = 'LICENSE'; Url = 'https://raw.githubusercontent.com/edwardkim/rhwp/v0.9.0/LICENSE';
       Sha256 = '1c3a7d5643b163a3ead4965e1bea33b832caee5bfca265efe42afcd7bc696b5b' }
)

$work = Join-Path ([IO.Path]::GetTempPath()) ("hangul-editor-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach ($d in $downloads) {
        $file = Join-Path $work $d.Name
        Invoke-WebRequest $d.Url -OutFile $file -UseBasicParsing -Headers @{ 'User-Agent' = 'roboa-editor-build' }
        $hash = (Get-FileHash $file -Algorithm SHA256).Hash
        if ($hash -ne $d.Sha256) { throw "$($d.Url): SHA-256 $hash does not match the pinned $($d.Sha256)" }
    }

    $out = Join-Path $work 'out'
    Expand-Archive (Join-Path $work 'studio.zip') -DestinationPath $out
    # Parts that only make sense inside a browser extension. sw\ and wasm\ (a second copy of the 27 MB engine) serve its
    # background worker; the editor page loads the engine from assets\.
    foreach ($name in @('manifest.json', 'background.js', 'content-script.js', 'content-script.css', 'options.html', 'options.js', '_locales', 'sw', 'wasm')) {
        Remove-Item (Join-Path $out $name) -Recurse -Force -ErrorAction SilentlyContinue
    }
    $npm = Join-Path $work 'npm'
    New-Item -ItemType Directory -Path $npm | Out-Null
    # Windows' own tar; a tar from another toolchain on PATH may not understand drive letters.
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xzf (Join-Path $work 'editor.tgz') -C $npm
    if ($LASTEXITCODE -ne 0) { throw 'failed to extract editor.tgz' }
    $bridge = Join-Path $out 'roboa-editor-bridge'
    New-Item -ItemType Directory -Path $bridge | Out-Null
    Copy-Item (Join-Path $npm 'package\*.js') $bridge
    Copy-Item (Join-Path $npm 'package\LICENSE') (Join-Path $bridge 'LICENSE')
    Copy-Item (Join-Path $work 'LICENSE') (Join-Path $out 'LICENSE-rhwp.txt')
    Set-Content (Join-Path $out 'VERSION.txt') -Encoding ascii -Value 'rhwp-studio 0.9.0 (rhwp-chrome-0.9.0.zip), @rhwp/editor 0.9.2'

    Remove-Item $Destination -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path (Split-Path $Destination -Parent) | Out-Null
    Move-Item $out $Destination
    Write-Host "hangul editor -> $Destination"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
