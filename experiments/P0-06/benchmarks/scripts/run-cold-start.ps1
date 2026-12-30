<#
.SYNOPSIS
  Owner-run post-reboot cold-start measurement script for ORBIT P0-06 (Section 14).
  Run immediately after a fresh Windows reboot, before launching browsers or other WebView2 apps.
  Reboot again before measuring the second candidate so neither benefits from warm OS file/DLL cache.

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File .\experiments\P0-06\benchmarks\scripts\run-cold-start.ps1 -Candidate wpf
  # Reboot Windows, then run:
  pwsh -ExecutionPolicy Bypass -File .\experiments\P0-06\benchmarks\scripts\run-cold-start.ps1 -Candidate tauri
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("wpf", "tauri")]
    [string]$Candidate
)

$ErrorActionPreference = "Stop"
$p006Root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

$exePath = if ($Candidate -eq "wpf") {
    Join-Path $p006Root "orbit-wpf-poc\bin\Release\net10.0-windows\Orbit.P006.Wpf.exe"
} else {
    Join-Path $p006Root "orbit-tauri-poc\src-tauri\target\release\orbit-tauri-poc.exe"
}

if (-not (Test-Path $exePath)) {
    throw "Release executable not found: $exePath"
}

$os = Get-CimInstance Win32_OperatingSystem
$uptimeMin = [math]::Round(((Get-Date) - $os.LastBootUpTime).TotalMinutes, 2)
$tmpOut = Join-Path $env:TEMP "orbit_p006_cold_${Candidate}_$([Guid]::NewGuid().ToString('N')).json"

$sw = [System.Diagnostics.Stopwatch]::StartNew()
$launchUtcMs = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
$proc = Start-Process -FilePath $exePath -ArgumentList @("--bench", "`"$tmpOut`"") -PassThru -Wait
$sw.Stop()

if ($proc.ExitCode -ne 0 -or -not (Test-Path $tmpOut)) {
    throw "Cold-start benchmark run failed (ExitCode=$($proc.ExitCode))."
}

$bench = Get-Content $tmpOut -Raw | ConvertFrom-Json
Remove-Item $tmpOut -Force -ErrorAction SilentlyContinue

$record = [ordered]@{
    recorded_at_utc = [DateTimeOffset]::UtcNow.ToString("o")
    candidate = $Candidate
    os_uptime_minutes = $uptimeMin
    launcher_to_first_frame_ms = ($bench.first_frame_utc_ms - $launchUtcMs)
    launcher_to_interactive_ms = ($bench.interactive_utc_ms - $launchUtcMs)
    internal_start_to_first_frame_ms = $bench.internal_start_to_first_frame_ms
    internal_start_to_interactive_ms = $bench.internal_start_to_interactive_ms
}

$historyFile = Join-Path $p006Root "benchmarks\cold-start-owner-results.json"
$existing = @()
if (Test-Path $historyFile) {
    $loaded = Get-Content $historyFile -Raw | ConvertFrom-Json
    $existing = @($loaded)
}
$existing += $record
[System.IO.File]::WriteAllText($historyFile, ($existing | ConvertTo-Json -Depth 5), [System.Text.UTF8Encoding]::new($false))

Write-Host "Recorded cold-start sample for '$Candidate' (OS uptime: $uptimeMin min):"
$record | Format-List
Write-Host "Saved to: $historyFile"
Write-Host "NOTE: Reboot Windows before recording the next cold-start sample."
