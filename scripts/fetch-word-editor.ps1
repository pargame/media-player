# Builds the Word (DOCX) editor that the app shows in a WebView2: web/word-editor bundles docx-editor.dev (Apache-2.0,
# github.com/eigenpal/docx-editor) with React into Destination. npm ci installs the exact versions in package-lock.json,
# whose integrity hashes npm checks. Needs Node.js.
# Comments stay ASCII because Windows PowerShell 5.1 reads BOM-less scripts in the ANSI code page.
param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$project = Join-Path (Split-Path $PSScriptRoot -Parent) 'web\word-editor'
Push-Location $project
try {
    # Install only when the lock file changed since the last install; a rebuild after a source edit just bundles again.
    $installed = Join-Path $project 'node_modules\.package-lock.json'
    if (-not (Test-Path $installed) -or (Get-Item 'package-lock.json').LastWriteTimeUtc -gt (Get-Item $installed).LastWriteTimeUtc) {
        npm.cmd ci --no-audit --no-fund
        if ($LASTEXITCODE -ne 0) { throw 'npm ci failed' }
    }
    npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'word editor build failed' }
}
finally {
    Pop-Location
}
$built = Join-Path (Split-Path $PSScriptRoot -Parent) 'vendor\editors\word'
if ((Resolve-Path $built).Path -ne (Resolve-Path $Destination -ErrorAction SilentlyContinue).Path) {
    throw "build.mjs writes to $built; pass that folder as -Destination"
}
