# Builds the alpha app and puts it on the desktop, next to the released one. Nobody else gets it:
# it checks no releases and registers no file types, and it keeps its own settings and single instance.
# When the alpha is good, release the same commit with scripts\package.ps1.
param([string]$Destination = [Environment]::GetFolderPath('Desktop'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'package.ps1') -Channel alpha
$built = Join-Path $root 'dist\RoboaEditorAlpha.exe'
$target = Join-Path $Destination '로보아 에디터 알파.exe'
if (Test-Path -LiteralPath $target) {
    # A running exe cannot be overwritten but can be renamed. The app deletes the renamed one the next time it starts.
    try { Remove-Item -LiteralPath $target -Force }
    catch { Move-Item -LiteralPath $target -Destination "$target.$([guid]::NewGuid().ToString('N').Substring(0, 8)).old" }
}
Copy-Item -LiteralPath $built -Destination $target
# The first start unpacks the exe and has every part of it scanned, which takes a while. Do that now through the MCP server,
# which starts the whole app on a desktop nobody sees. That app closes by itself a minute later.
$start = New-Object Diagnostics.ProcessStartInfo $target, '--mcp'
$start.UseShellExecute = $false; $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true; $start.CreateNoWindow = $true
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"alpha","version":"1"}}}')
$null = $process.StandardOutput.ReadLine()
$process.StandardInput.WriteLine('{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_state","arguments":{}}}')
$null = $process.StandardOutput.ReadLine()
$process.StandardInput.Close(); $process.WaitForExit()
Write-Host "Placed $target (first start took $([math]::Round($clock.Elapsed.TotalSeconds, 1)) s)"
