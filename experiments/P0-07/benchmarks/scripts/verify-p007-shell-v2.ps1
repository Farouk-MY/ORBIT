$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..\..")).Path
$shellExe = Join-Path $repoRoot "experiments\P0-07\orbit-shell\src-tauri\target\release\orbit-shell.exe"
$ipcStubExe = Join-Path $repoRoot "experiments\P0-07\orbit-core-ipc-stub\bin\Release\net10.0-windows\Orbit.P007.CoreIpcStub.exe"
$probeExe = Join-Path $repoRoot "experiments\P0-07\orbit-focus-probe\bin\Release\net10.0-windows\Orbit.P007.FocusProbe.exe"
$evidenceV2 = Join-Path $repoRoot "experiments\P0-07\evidence\v2"
New-Item -ItemType Directory -Force -Path $evidenceV2 | Out-Null

$tempDir = Join-Path $env:TEMP "orbit_p007_verify_v2"
if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class P007V2Win32 {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int X, int Y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_APPWINDOW  = 0x00040000L;

    public static IntPtr FindWin(uint pid, string contains) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) => {
            if (!IsWindowVisible(h)) return true;
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid) {
                var sb = new StringBuilder(256); GetWindowTextW(h, sb, 256);
                if (sb.ToString().IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0) { found = h; return false; }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static void ClickAt(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(60);
        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(35);
        mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
    }

    public static void PressCtrlAltKey(byte vk) {
        keybd_event(0x11, 0, 0, UIntPtr.Zero);
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(25);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(35);
        keybd_event(vk, 0, 0x0002, UIntPtr.Zero);
        System.Threading.Thread.Sleep(20);
        keybd_event(0x12, 0, 0x0002, UIntPtr.Zero);
        keybd_event(0x11, 0, 0x0002, UIntPtr.Zero);
    }
}
"@
[P007V2Win32]::SetProcessDPIAware() | Out-Null

function Save-PrintWindow([IntPtr]$hwnd, [string]$outPath) {
    if ($hwnd -eq [IntPtr]::Zero) { return $false }
    $r = New-Object P007V2Win32+RECT
    if (-not [P007V2Win32]::GetWindowRect($hwnd, [ref]$r)) { return $false }
    $w = $r.Right - $r.Left
    $h = $r.Bottom - $r.Top
    if ($w -le 0 -or $h -le 0) { return $false }
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $hdc = $g.GetHdc()
    $ok = [P007V2Win32]::PrintWindow($hwnd, $hdc, 2)
    $g.ReleaseHdc($hdc)
    $g.Dispose()
    if ($ok) { $bmp.Save($outPath, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    return $ok
}

function Read-JsonRetry([string]$path, [int]$timeoutMs = 6000) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        if (Test-Path $path) {
            try {
                $raw = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
                if ($raw.Trim().Length -gt 2) { return ($raw | ConvertFrom-Json -ErrorAction Stop) }
            } catch {}
        }
        Start-Sleep -Milliseconds 60
    }
    throw "Timed out waiting for JSON at $path"
}

function Get-Fg() {
    $h = [P007V2Win32]::GetForegroundWindow()
    $p = [uint32]0
    [P007V2Win32]::GetWindowThreadProcessId($h, [ref]$p) | Out-Null
    return [ordered]@{ hwnd = $h.ToInt64(); pid = [int]$p }
}

$report = [ordered]@{
    run_id          = "p0-07-v2-reconciliation"
    executed_at_utc = [DateTimeOffset]::UtcNow.ToString("O")
    tests           = [ordered]@{}
    screenshots     = [ordered]@{}
}

$runRegPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

try {
    Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub", "Orbit.P007.FocusProbe" -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 250

    $ipcSummaryFile = Join-Path $tempDir "ipc_stub_serve.json"
    $ipcProc = Start-Process -FilePath $ipcStubExe -ArgumentList @("--serve", "--duration-seconds", "180", "--json-out", $ipcSummaryFile) -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 450

    $mainSettings = Join-Path $tempDir "settings_v2.json"
    $telemMain = Join-Path $tempDir "telemetry_v2.json"
    $shell = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $mainSettings, "--telemetry-file", $telemMain, "--automation-harness") -PassThru
    Start-Sleep -Milliseconds 2100
    $snap = Read-JsonRetry $telemMain

    Start-Process -FilePath $shellExe -ArgumentList @("--ping-ipc") -Wait | Out-Null
    Start-Sleep -Milliseconds 450
    $snap = Read-JsonRetry $telemMain
    $report.tests["dotnet10_ipc_ping"] = [ordered]@{
        passed = [bool]$snap.ipc.connected
        rtt_ms = $snap.ipc.last_ping_rtt_ms
        last_core_message = $snap.ipc.last_core_message
    }

    # Open Settings & Mission Control -> capture clean PrintWindow screenshots for all 4 Settings tabs!
    Start-Process -FilePath $shellExe -ArgumentList @("--settings") -Wait | Out-Null
    Start-Sleep -Milliseconds 2000
    $setHwnd = [P007V2Win32]::FindWin([uint32]$shell.Id, "Shell Settings")
    $fgSet = Get-Fg
    if ($setHwnd -ne [IntPtr]::Zero) {
        [P007V2Win32]::SetForegroundWindow($setHwnd) | Out-Null
        Start-Sleep -Milliseconds 250
        $fgSet = Get-Fg
        $rSet = New-Object P007V2Win32+RECT
        [P007V2Win32]::GetWindowRect($setHwnd, [ref]$rSet) | Out-Null
        $scale = [double]$snap.capsule_dpi / 96.0
        $navX = $rSet.Left + [int][Math]::Round(94.0 * $scale)
        $titleOffset = 32.0 * $scale # approx non-client titlebar height

        # General tab (default)
        $report.screenshots["settings_general"] = Save-PrintWindow $setHwnd (Join-Path $evidenceV2 "settings_general.png")

        # Click Shortcuts tab
        [P007V2Win32]::ClickAt($navX, $rSet.Top + [int][Math]::Round($titleOffset + 129.0 * $scale))
        Start-Sleep -Milliseconds 260
        $report.screenshots["settings_shortcuts"] = Save-PrintWindow $setHwnd (Join-Path $evidenceV2 "settings_shortcuts.png")

        # Click Gaming tab
        [P007V2Win32]::ClickAt($navX, $rSet.Top + [int][Math]::Round($titleOffset + 170.0 * $scale))
        Start-Sleep -Milliseconds 260
        $report.screenshots["settings_gaming"] = Save-PrintWindow $setHwnd (Join-Path $evidenceV2 "settings_gaming.png")

        # Click Advanced tab
        [P007V2Win32]::ClickAt($navX, $rSet.Top + [int][Math]::Round($titleOffset + 211.0 * $scale))
        Start-Sleep -Milliseconds 260
        $report.screenshots["settings_advanced"] = Save-PrintWindow $setHwnd (Join-Path $evidenceV2 "settings_advanced.png")

        [P007V2Win32]::PostMessageW($setHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    }
    $report.tests["settings_focus"] = [ordered]@{
        passed = ($setHwnd -ne [IntPtr]::Zero) -and ($fgSet.hwnd -eq $setHwnd.ToInt64())
        settings_hwnd = $setHwnd.ToInt64()
        fg_hwnd = $fgSet.hwnd
    }

    # Mission Control focus & PrintWindow
    Start-Process -FilePath $shellExe -ArgumentList @("--mission-control") -Wait | Out-Null
    Start-Sleep -Milliseconds 2000
    $mcHwnd = [P007V2Win32]::FindWin([uint32]$shell.Id, "Mission Control")
    $fgMc = Get-Fg
    if ($mcHwnd -ne [IntPtr]::Zero) {
        [P007V2Win32]::SetForegroundWindow($mcHwnd) | Out-Null
        Start-Sleep -Milliseconds 250
        $fgMc = Get-Fg
        $report.screenshots["mission_control"] = Save-PrintWindow $mcHwnd (Join-Path $evidenceV2 "mission_control.png")
        [P007V2Win32]::PostMessageW($mcHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    }
    $report.tests["mission_control_focus"] = [ordered]@{
        passed = ($mcHwnd -ne [IntPtr]::Zero) -and ($fgMc.hwnd -eq $mcHwnd.ToInt64())
        mission_control_hwnd = $mcHwnd.ToInt64()
        fg_hwnd = $fgMc.hwnd
    }

    Start-Sleep -Milliseconds 500
    $snap = Read-JsonRetry $telemMain

    # Foreground FocusProbe for click-through, collapse/expand, mic pref, Gaming Mode sync, hidden resume!
    $scale = [double]$snap.capsule_dpi / 96.0
    $capX = [int]$snap.capsule_x
    $capY = [int]$snap.capsule_y
    $fgProbeFile = Join-Path $tempDir "fg_probe_v2.json"
    $probeX = [Math]::Max(0, $capX - 35)
    $probeY = [Math]::Max(0, $capY - 2)
    $fgProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "foreground-target", "--x", "$probeX", "--y", "$probeY", "--w", "410", "--h", "210", "--hold-ms", "45000", "--status-file", $fgProbeFile) -PassThru
    Start-Sleep -Milliseconds 1200
    $fgSnap = Read-JsonRetry $fgProbeFile
    [P007V2Win32]::SetForegroundWindow([IntPtr]::new([int64]$fgSnap.hwnd)) | Out-Null
    Start-Sleep -Milliseconds 500
    Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
    Start-Sleep -Milliseconds 500
    [P007V2Win32]::SetForegroundWindow([IntPtr]::new([int64]$fgSnap.hwnd)) | Out-Null
    Start-Sleep -Milliseconds 300

    # Transparent margin click-through
    $clicksBefore = [int](Read-JsonRetry $fgProbeFile).clicks_received
    $fgBeforeCorner = Get-Fg
    [P007V2Win32]::ClickAt(($capX + [int][Math]::Round(6.0 * $scale)), ($capY + [int][Math]::Round(92.0 * $scale)))
    Start-Sleep -Milliseconds 350
    $fgAfterCorner = Get-Fg
    $clicksAfter = [int](Read-JsonRetry $fgProbeFile).clicks_received
    $report.tests["transparent_click_through"] = [ordered]@{
        passed = ($clicksAfter -gt $clicksBefore) -and ($fgAfterCorner.hwnd -eq $fgBeforeCorner.hwnd)
        clicks_before = $clicksBefore
        clicks_after = $clicksAfter
        focus_preserved = ($fgAfterCorner.hwnd -eq $fgBeforeCorner.hwnd)
    }

    # Capture Capsule via PrintWindow (clean window only — zero desktop background!)
    $capHwnd = [IntPtr]::new([int64]$snap.capsule_hwnd)
    $report.screenshots["capsule"] = Save-PrintWindow $capHwnd (Join-Path $evidenceV2 "capsule_printwindow.png")

    # Mic preference toggle (no real mic!)
    $micBefore = [bool](Read-JsonRetry $telemMain).voice_input_requested
    $fgBeforeMic = Get-Fg
    [P007V2Win32]::ClickAt(($capX + [int][Math]::Round(207.3 * $scale)), ($capY + [int][Math]::Round(47.3 * $scale)))
    Start-Sleep -Milliseconds 350
    $fgAfterMic = Get-Fg
    $snapMic = Read-JsonRetry $telemMain
    $report.tests["mic_preference_no_real_mic"] = [ordered]@{
        passed = ($snapMic.voice_input_requested -ne $micBefore) -and ($fgAfterMic.hwnd -eq $fgBeforeMic.hwnd)
        before = $micBefore
        after = [bool]$snapMic.voice_input_requested
        focus_preserved = ($fgAfterMic.hwnd -eq $fgBeforeMic.hwnd)
    }

    # Collapse / Expand
    $waveX = $capX + [int][Math]::Round(148.0 * $scale)
    $waveY = $capY + [int][Math]::Round(54.2 * $scale)
    [P007V2Win32]::SetCursorPos($waveX, $waveY) | Out-Null
    Start-Sleep -Milliseconds 200
    $fgBeforeCol = Get-Fg
    [P007V2Win32]::ClickAt(($capX + [int][Math]::Round(198.0 * $scale)), ($capY + [int][Math]::Round(10.0 * $scale)))
    Start-Sleep -Milliseconds 420
    $snapCol = Read-JsonRetry $telemMain
    $fgAfterCol = Get-Fg
    [P007V2Win32]::ClickAt(($capX + [int][Math]::Round(103.75 * $scale)), ($capY + [int][Math]::Round(54.25 * $scale)))
    Start-Sleep -Milliseconds 420
    $snapExp = Read-JsonRetry $telemMain
    $report.tests["capsule_collapse_expand"] = [ordered]@{
        passed = [bool]$snapCol.capsule_collapsed -and (-not [bool]$snapExp.capsule_collapsed) -and ($fgAfterCol.hwnd -eq $fgBeforeCol.hwnd)
        collapsed_ok = [bool]$snapCol.capsule_collapsed
        expanded_ok = (-not [bool]$snapExp.capsule_collapsed)
        focus_preserved = ($fgAfterCol.hwnd -eq $fgBeforeCol.hwnd)
    }

    # Gaming Mode sync
    $fgBeforeGam = Get-Fg
    [P007V2Win32]::ClickAt(($capX + [int][Math]::Round(207.3 * $scale)), ($capY + [int][Math]::Round(61.4 * $scale)))
    Start-Sleep -Milliseconds 700
    $snapGamOn = Read-JsonRetry $telemMain
    $fgAfterGam = Get-Fg
    Start-Process -FilePath $shellExe -ArgumentList @("--gaming-off") -Wait | Out-Null
    Start-Sleep -Milliseconds 650
    $snapGamOff = Read-JsonRetry $telemMain
    $report.tests["gaming_mode_sync"] = [ordered]@{
        passed = [bool]$snapGamOn.gaming_mode -and (-not [bool]$snapGamOn.capsule_visible) -and (-not [bool]$snapGamOff.gaming_mode) -and [bool]$snapGamOff.capsule_visible -and ($fgAfterGam.hwnd -eq $fgBeforeGam.hwnd)
        focus_preserved = ($fgAfterGam.hwnd -eq $fgBeforeGam.hwnd)
        gaming_on_hidden = (-not [bool]$snapGamOn.capsule_visible)
        gaming_off_restored = [bool]$snapGamOff.capsule_visible
    }

    # Hidden WebView2 TrySuspend + Resume
    Start-Process -FilePath $shellExe -ArgumentList @("--hide") -Wait | Out-Null
    Start-Sleep -Milliseconds 650
    $snapHid = Read-JsonRetry $telemMain
    Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
    Start-Sleep -Milliseconds 650
    $snapRes = Read-JsonRetry $telemMain
    $report.tests["hidden_webview2_resume"] = [ordered]@{
        passed = (-not [bool]$snapHid.capsule_visible) -and [bool]$snapHid.webview_suspend.is_currently_suspended -and [bool]$snapRes.capsule_visible -and (-not [bool]$snapRes.webview_suspend.is_currently_suspended)
        hidden_suspended = [bool]$snapHid.webview_suspend.is_currently_suspended
        resume_latency_ms = $snapRes.webview_suspend.last_resume_latency_ms
        resumed_visible = [bool]$snapRes.capsule_visible
    }

    if (-not $fgProc.HasExited) { Stop-Process -Id $fgProc.Id -Force -ErrorAction SilentlyContinue }

    # Fullscreen suppression & restoration
    $fsProbeFile = Join-Path $tempDir "fs_probe_v2.json"
    $fsProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "borderless-fullscreen", "--hold-ms", "3200", "--status-file", $fsProbeFile) -PassThru
    Start-Sleep -Milliseconds 1800
    $snapFs = Read-JsonRetry $telemMain
    $fsProc.WaitForExit(5000) | Out-Null
    Start-Sleep -Milliseconds 1800
    $snapAfterFs = Read-JsonRetry $telemMain
    $report.tests["fullscreen_suppression_and_restoration"] = [ordered]@{
        passed = [bool]$snapFs.fullscreen_suppressed -and (-not [bool]$snapFs.capsule_visible) -and [bool]$snapAfterFs.capsule_visible
        fs_kind = $snapFs.fullscreen_kind
        suppressed = [bool]$snapFs.fullscreen_suppressed
        restored_visible = [bool]$snapAfterFs.capsule_visible
        restored_kind = $snapAfterFs.fullscreen_kind
    }

    # Graceful exit & 0 orphans
    Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
    $shell.WaitForExit(6000) | Out-Null
    if (-not $ipcProc.HasExited) { Stop-Process -Id $ipcProc.Id -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 500
    $orph = @(Get-Process -Name "orbit-shell", "Orbit.P007.*" -ErrorAction SilentlyContinue).Count
    $report.tests["zero_orphans"] = [ordered]@{
        passed = ($orph -eq 0)
        remaining_processes = $orph
    }
} finally {
    Remove-ItemProperty -Path $runRegPath -Name "ORBIT.P007.Shell" -ErrorAction SilentlyContinue
    Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub", "Orbit.P007.FocusProbe" -ErrorAction SilentlyContinue | Stop-Process -Force
}

$allOk = $true
foreach ($k in $report.tests.Keys) {
    if (-not $report.tests[$k].passed) { $allOk = $false }
}
$report["all_passed"] = $allOk
$outPath = Join-Path $repoRoot "experiments\P0-07\evidence\live_verification_report_v2.json"
$report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outPath -Encoding UTF8
Write-Host "V2 live verification complete: all_passed=$allOk -> $outPath"
Get-Content -LiteralPath $outPath -Raw
