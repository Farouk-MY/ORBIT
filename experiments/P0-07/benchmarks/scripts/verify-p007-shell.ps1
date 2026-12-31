$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..\..")).Path
$shellExe = Join-Path $repoRoot "experiments\P0-07\orbit-shell\src-tauri\target\release\orbit-shell.exe"
$ipcStubExe = Join-Path $repoRoot "experiments\P0-07\orbit-core-ipc-stub\bin\Release\net10.0-windows\Orbit.P007.CoreIpcStub.exe"
$probeExe = Join-Path $repoRoot "experiments\P0-07\orbit-focus-probe\bin\Release\net10.0-windows\Orbit.P007.FocusProbe.exe"
$evidenceDir = Join-Path $repoRoot "experiments\P0-07\evidence"
New-Item -ItemType Directory -Force -Path $evidenceDir | Out-Null

$tempDir = Join-Path $env:TEMP "orbit_p007_verify"
if (Test-Path $tempDir) { Remove-Item -Recurse -Force $tempDir }
New-Item -ItemType Directory -Force -Path $tempDir | Out-Null

Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;

public static class P007Win32 {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowW(string lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    public static IntPtr FindVisibleWindowByPidAndTitle(uint targetPid, string titleContains) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) => {
            if (!IsWindowVisible(h)) return true;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            if (pid == targetPid) {
                var sb = new System.Text.StringBuilder(256);
                GetWindowTextW(h, sb, 256);
                if (sb.ToString().IndexOf(titleContains, StringComparison.OrdinalIgnoreCase) >= 0) {
                    found = h;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_NOACTIVATE = 0x08000000L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_APPWINDOW  = 0x00040000L;

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP   = 0x0004;
    public const uint KEYEVENTF_KEYUP      = 0x0002;

    public static void ClickAt(int x, int y) {
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(70);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(35);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public static void DragFromTo(int x1, int y1, int x2, int y2) {
        SetCursorPos(x1, y1);
        System.Threading.Thread.Sleep(80);
        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(80);
        int steps = 12;
        for (int i = 1; i <= steps; i++) {
            int cx = x1 + ((x2 - x1) * i) / steps;
            int cy = y1 + ((y2 - y1) * i) / steps;
            SetCursorPos(cx, cy);
            System.Threading.Thread.Sleep(18);
        }
        System.Threading.Thread.Sleep(60);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public static void PressCtrlAltKey(byte vk) {
        const byte VK_CONTROL = 0x11;
        const byte VK_MENU = 0x12;
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(25);
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(35);
        keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        System.Threading.Thread.Sleep(20);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }
}
"@

[P007Win32]::SetProcessDPIAware() | Out-Null

function Capture-ScreenRegion([int]$x, [int]$y, [int]$w, [int]$h, [string]$outFile) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($x, $y, 0, 0, (New-Object System.Drawing.Size($w, $h)))
    $g.Dispose()
    $bmp.Save($outFile, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

function Read-JsonRetry([string]$path, [int]$timeoutMs = 5000) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        if (Test-Path $path) {
            try {
                $raw = Get-Content -LiteralPath $path -Raw -ErrorAction Stop
                if ($raw.Trim().Length -gt 2) {
                    return ($raw | ConvertFrom-Json -ErrorAction Stop)
                }
            } catch {}
        }
        Start-Sleep -Milliseconds 60
    }
    throw "Timed out waiting for valid JSON at $path"
}

function Get-ForegroundIdentity() {
    $fg = [P007Win32]::GetForegroundWindow()
    $pidOut = [uint32]0
    [P007Win32]::GetWindowThreadProcessId($fg, [ref]$pidOut) | Out-Null
    return [ordered]@{
        hwnd = $fg.ToInt64()
        pid  = [int]$pidOut
    }
}

$results = [ordered]@{
    executed_at_utc = [DateTimeOffset]::UtcNow.ToString("O")
    tests           = [ordered]@{}
    focus_trials    = @()
}

$runRegPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

try {
    # Clean any stale instances
    Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub", "Orbit.P007.FocusProbe" -ErrorAction SilentlyContinue | Stop-Process -Force

    # -------------------------------------------------------------------------
    # TEST 1: Pre-registered Global Hotkey Conflict Handling + Offscreen Bounds Clamping
    # -------------------------------------------------------------------------
    $conflictProbeFile = Join-Path $tempDir "hotkey_conflict_probe.json"
    $conflictProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "hold-hotkey", "--vk", "79", "--hold-ms", "6500", "--status-file", $conflictProbeFile) -PassThru
    $conflictSnap = Read-JsonRetry $conflictProbeFile
    Start-Sleep -Milliseconds 150

    $offscreenSettings = Join-Path $tempDir "settings_offscreen.json"
    @{
        schema_version = 1
        global_shortcut = "Ctrl+Alt+O"
        capsule_x = 9500
        capsule_y = 4200
        saved_dpi = 120
        gaming_mode = $false
        hide_capsule_in_gaming_mode = $true
        suppress_on_fullscreen = $true
        start_collapsed = $false
        voice_input_requested = $true
    } | ConvertTo-Json | Set-Content -LiteralPath $offscreenSettings -Encoding UTF8

    $telem1 = Join-Path $tempDir "telemetry_conflict.json"
    $shell1 = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $offscreenSettings, "--telemetry-file", $telem1, "--automation-harness") -PassThru
    Start-Sleep -Milliseconds 1800
    $snapConflict = Read-JsonRetry $telem1

    $results.tests["hotkey_conflict_detected_gracefully"] = [ordered]@{
        passed = (-not $snapConflict.shortcut.is_registered) -and ($snapConflict.shortcut.status_kind -eq "conflict_or_failed") -and (-not $shell1.HasExited)
        external_holder_registered = $conflictSnap.registered
        shell_shortcut_status = $snapConflict.shortcut.status_kind
        shell_error_reported = [bool]$snapConflict.shortcut.last_error
    }

    $results.tests["offscreen_bounds_clamped_on_startup"] = [ordered]@{
        passed = ($snapConflict.capsule_x -ge 0 -and $snapConflict.capsule_x -le 1920) -and ($snapConflict.capsule_y -ge 0 -and $snapConflict.capsule_y -le 1080)
        requested_x = 9500
        requested_y = 4200
        clamped_x = $snapConflict.capsule_x
        clamped_y = $snapConflict.capsule_y
        dpi = $snapConflict.capsule_dpi
    }

    Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
    $shell1.WaitForExit(5000) | Out-Null
    $conflictProc.WaitForExit(7000) | Out-Null
    Start-Sleep -Milliseconds 400

    # -------------------------------------------------------------------------
    # TEST 2: Primary Shell Launch + .NET 10 Named Pipe IPC Stub + Emergency Stop Independence
    # -------------------------------------------------------------------------
    $ipcSummaryFile = Join-Path $tempDir "ipc_stub_serve.json"
    $ipcProc = Start-Process -FilePath $ipcStubExe -ArgumentList @("--serve", "--duration-seconds", "180", "--json-out", $ipcSummaryFile) -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 500

    $mainSettings = Join-Path $tempDir "settings_main.json"
    $telemMain = Join-Path $tempDir "telemetry_main.json"
    $shellMain = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $mainSettings, "--telemetry-file", $telemMain, "--automation-harness") -PassThru
    Start-Sleep -Milliseconds 2000
    $snap = Read-JsonRetry $telemMain

    # Trigger IPC Ping to confirm live .NET 10 Named Pipe connection
    Start-Process -FilePath $shellExe -ArgumentList @("--ping-ipc") -Wait | Out-Null
    Start-Sleep -Milliseconds 350
    $snap = Read-JsonRetry $telemMain

    $results.tests["dotnet10_named_pipe_live_connection"] = [ordered]@{
        passed = [bool]$snap.ipc.connected
        rtt_ms = $snap.ipc.last_ping_rtt_ms
        last_core_message = $snap.ipc.last_core_message
    }

    # Verify Ctrl+Alt+Backspace (VK_BACK = 0x08 = 8) remains FREE for Policy Broker Emergency Stop!
    $estopFile = Join-Path $tempDir "estop_probe.json"
    Start-Process -FilePath $probeExe -ArgumentList @("--mode", "probe-hotkey", "--vk", "8", "--status-file", $estopFile) -Wait | Out-Null
    $estopSnap = Read-JsonRetry $estopFile
    $results.tests["emergency_stop_hotkey_unclaimed_by_shell"] = [ordered]@{
        passed = [bool]$estopSnap.registered
        vk_back_available = $estopSnap.registered
    }

    # Verify Single-Instance 2nd Launch Forwarding
    $beforeAct = $snap.second_instance_activations
    Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
    Start-Sleep -Milliseconds 350
    $snap = Read-JsonRetry $telemMain
    $shellProcCount = @(Get-Process -Name "orbit-shell" -ErrorAction SilentlyContinue).Count

    $results.tests["single_instance_second_launch_forwarding"] = [ordered]@{
        passed = ($shellProcCount -eq 1) -and ($snap.second_instance_activations -gt $beforeAct)
        orbit_shell_process_count = $shellProcCount
        activations_before = $beforeAct
        activations_after = $snap.second_instance_activations
    }

    # Inspect Win32 WS_EX_NOACTIVATE & WS_EX_TOOLWINDOW (Alt+Tab exclusion) on exact capsule HWND
    $capHwnd = [IntPtr]::new([int64]$snap.capsule_hwnd)
    if ($capHwnd -eq [IntPtr]::Zero) {
        $capHwnd = [P007Win32]::FindWindowW($null, "ORBIT Capsule")
    }
    $exStyle = [P007Win32]::GetWindowLongPtr($capHwnd, [P007Win32]::GWL_EXSTYLE).ToInt64()
    $hasNoActivate = ($exStyle -band [P007Win32]::WS_EX_NOACTIVATE) -ne 0
    $hasToolWindow = ($exStyle -band [P007Win32]::WS_EX_TOOLWINDOW) -ne 0
    $hasAppWindow  = ($exStyle -band [P007Win32]::WS_EX_APPWINDOW) -ne 0

    $results.tests["win32_noactivate_and_alttab_toolwindow_styles"] = [ordered]@{
        passed = ($capHwnd -ne [IntPtr]::Zero) -and $hasNoActivate -and $hasToolWindow -and (-not $hasAppWindow)
        hwnd = $capHwnd.ToInt64()
        ex_style_hex = ("0x{0:X8}" -f $exStyle)
        ws_ex_noactivate = $hasNoActivate
        ws_ex_toolwindow = $hasToolWindow
        ws_ex_appwindow = $hasAppWindow
    }

    # Capture System Tray corner evidence
    $primaryBounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    Capture-ScreenRegion ($primaryBounds.Right - 420) ($primaryBounds.Bottom - 80) 420 80 (Join-Path $evidenceDir "10_system_tray_region.png")

    # -------------------------------------------------------------------------
    # TEST 3: Separate-Process Foreground Focus Preservation + Transparent Click-Through + Controls
    # -------------------------------------------------------------------------
    $scale = [double]$snap.capsule_dpi / 96.0
    $capX = [int]$snap.capsule_x
    $capY = [int]$snap.capsule_y
    $capW = [int][Math]::Round(260.0 * $scale)
    $capH = [int][Math]::Round(100.0 * $scale)

    $fgProbeFile = Join-Path $tempDir "fg_probe.json"
    $probeX = [Math]::Max(0, $capX - 35)
    $probeY = [Math]::Max(0, $capY - 2)
    $fgProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "foreground-target", "--x", "$probeX", "--y", "$probeY", "--w", "410", "--h", "210", "--hold-ms", "60000", "--status-file", $fgProbeFile) -PassThru
    Start-Sleep -Milliseconds 1200
    $fgSnap = Read-JsonRetry $fgProbeFile
    [P007Win32]::SetForegroundWindow([IntPtr]::new([int64]$fgSnap.hwnd)) | Out-Null
    # Wait for capsule auto-restore if a user fullscreen window was active during Test 2
    Start-Sleep -Milliseconds 1200
    $snapVisCheck = Read-JsonRetry $telemMain
    if (-not $snapVisCheck.capsule_visible) {
        Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
        Start-Sleep -Milliseconds 900
    }
    # Ensure external foreground probe window holds foreground before starting click-through/focus trials!
    [P007Win32]::SetForegroundWindow([IntPtr]::new([int64]$fgSnap.hwnd)) | Out-Null
    Start-Sleep -Milliseconds 350

    # Screenshot 01: Capsule Visible Idle over External Foreground Window
    Capture-ScreenRegion $probeX $probeY 410 210 (Join-Path $evidenceDir "01_capsule_visible_idle.png")

    # 3A: Click Transparent Bottom-Left Outer Corner (lx=6, ly=92) -> Hits FocusProbe blue client area (below titlebar!), passes click through AND preserves foreground!
    $clicksBefore = [int](Read-JsonRetry $fgProbeFile).clicks_received
    $fgBeforeCorner = Get-ForegroundIdentity
    $cornerScreenX = $capX + [int][Math]::Round(6.0 * $scale)
    $cornerScreenY = $capY + [int][Math]::Round(92.0 * $scale)
    [P007Win32]::ClickAt($cornerScreenX, $cornerScreenY)
    Start-Sleep -Milliseconds 350
    $fgAfterCorner = Get-ForegroundIdentity
    $clicksAfter = [int](Read-JsonRetry $fgProbeFile).clicks_received

    $results.focus_trials += [ordered]@{
        target = "transparent_outer_corner_(6,92)"
        fg_before = $fgBeforeCorner
        fg_after  = $fgAfterCorner
        focus_preserved = ($fgAfterCorner.hwnd -eq $fgBeforeCorner.hwnd)
        underlying_clicks_before = $clicksBefore
        underlying_clicks_after  = $clicksAfter
        click_passed_through = ($clicksAfter -gt $clicksBefore)
    }
    $results.tests["transparent_margin_click_through"] = [ordered]@{
        passed = ($clicksAfter -gt $clicksBefore) -and ($fgAfterCorner.hwnd -eq $fgBeforeCorner.hwnd)
        clicks_before = $clicksBefore
        clicks_after = $clicksAfter
    }

    # 3B: Click Orb Center (lx=103.75, ly=54.25)
    $fgBeforeOrb = Get-ForegroundIdentity
    $orbX = $capX + [int][Math]::Round(103.75 * $scale)
    $orbY = $capY + [int][Math]::Round(54.25 * $scale)
    [P007Win32]::SetCursorPos($orbX, $orbY) | Out-Null
    Start-Sleep -Milliseconds 220
    # Screenshot 02: Hover reveals secondary controls bar
    Capture-ScreenRegion $probeX $probeY 410 210 (Join-Path $evidenceDir "02_capsule_hover_secondary_controls.png")
    [P007Win32]::ClickAt($orbX, $orbY)
    Start-Sleep -Milliseconds 250
    $fgAfterOrb = Get-ForegroundIdentity
    $results.focus_trials += [ordered]@{
        target = "orb_center"
        fg_before = $fgBeforeOrb
        fg_after = $fgAfterOrb
        focus_preserved = ($fgAfterOrb.hwnd -eq $fgBeforeOrb.hwnd)
    }

    # 3C: Click Waveform Area (lx=148, ly=54.2)
    $fgBeforeWave = Get-ForegroundIdentity
    $waveX = $capX + [int][Math]::Round(148.0 * $scale)
    $waveY = $capY + [int][Math]::Round(54.2 * $scale)
    [P007Win32]::ClickAt($waveX, $waveY)
    Start-Sleep -Milliseconds 220
    $fgAfterWave = Get-ForegroundIdentity
    $results.focus_trials += [ordered]@{
        target = "waveform_area"
        fg_before = $fgBeforeWave
        fg_after = $fgAfterWave
        focus_preserved = ($fgAfterWave.hwnd -eq $fgBeforeWave.hwnd)
    }

    # 3D: Click Microphone Switch (lx=207.3, ly=47.3) -> toggles voice_input_requested + honest banner
    $micBefore = [bool](Read-JsonRetry $telemMain).voice_input_requested
    $fgBeforeMic = Get-ForegroundIdentity
    $micX = $capX + [int][Math]::Round(207.3 * $scale)
    $micY = $capY + [int][Math]::Round(47.3 * $scale)
    [P007Win32]::ClickAt($micX, $micY)
    Start-Sleep -Milliseconds 320
    $fgAfterMic = Get-ForegroundIdentity
    $snapAfterMic = Read-JsonRetry $telemMain
    Capture-ScreenRegion $probeX $probeY 410 210 (Join-Path $evidenceDir "03_capsule_mic_honest_status.png")

    $results.focus_trials += [ordered]@{
        target = "microphone_switch"
        fg_before = $fgBeforeMic
        fg_after = $fgAfterMic
        focus_preserved = ($fgAfterMic.hwnd -eq $fgBeforeMic.hwnd)
        mic_pref_toggled = ($snapAfterMic.voice_input_requested -ne $micBefore)
    }

    # 3E: Click Secondary Collapse (lx=198, ly=10) -> Collapses to Ø48 pod without stealing focus!
    [P007Win32]::SetCursorPos($waveX, $waveY) | Out-Null
    Start-Sleep -Milliseconds 180
    $fgBeforeCollapse = Get-ForegroundIdentity
    $colX = $capX + [int][Math]::Round(198.0 * $scale)
    $colY = $capY + [int][Math]::Round(10.0 * $scale)
    [P007Win32]::ClickAt($colX, $colY)
    Start-Sleep -Milliseconds 420
    $fgAfterCollapse = Get-ForegroundIdentity
    $snapCollapsed = Read-JsonRetry $telemMain
    Capture-ScreenRegion $probeX $probeY 410 210 (Join-Path $evidenceDir "04_capsule_collapsed_pod.png")

    # Click collapsed Orb to expand back
    [P007Win32]::ClickAt($orbX, $orbY)
    Start-Sleep -Milliseconds 420
    $snapExpanded = Read-JsonRetry $telemMain

    $results.focus_trials += [ordered]@{
        target = "secondary_collapse_and_orb_expand"
        fg_before = $fgBeforeCollapse
        fg_after = $fgAfterCollapse
        focus_preserved = ($fgAfterCollapse.hwnd -eq $fgBeforeCollapse.hwnd)
        collapsed_ok = [bool]$snapCollapsed.capsule_collapsed
        expanded_ok = (-not [bool]$snapExpanded.capsule_collapsed)
    }

    # 3F: Non-activating Drag + Persistence check
    $fgBeforeDrag = Get-ForegroundIdentity
    [P007Win32]::DragFromTo($waveX, $waveY, ($waveX + 45), ($waveY + 25))
    Start-Sleep -Milliseconds 350
    $fgAfterDrag = Get-ForegroundIdentity
    $snapDragged = Read-JsonRetry $telemMain
    $results.focus_trials += [ordered]@{
        target = "non_activating_capsule_drag"
        fg_before = $fgBeforeDrag
        fg_after = $fgAfterDrag
        focus_preserved = ($fgAfterDrag.hwnd -eq $fgBeforeDrag.hwnd)
        moved_x_from = $capX
        moved_x_to = $snapDragged.capsule_x
    }
    $capX = [int]$snapDragged.capsule_x
    $capY = [int]$snapDragged.capsule_y

    # 3G: Global Hotkey Ctrl+Alt+O from External Foreground App -> Hides & Shows without focus steal!
    $fgBeforeHk = Get-ForegroundIdentity
    [P007Win32]::PressCtrlAltKey(0x4F) # 'O' -> Hide & TrySuspend
    Start-Sleep -Milliseconds 700
    $snapHiddenHk = Read-JsonRetry $telemMain
    $fgDuringHiddenHk = Get-ForegroundIdentity

    [P007Win32]::PressCtrlAltKey(0x4F) # 'O' -> Show & Resume
    Start-Sleep -Milliseconds 600
    $snapShownHk = Read-JsonRetry $telemMain
    $fgAfterHk = Get-ForegroundIdentity

    $results.tests["global_hotkey_toggle_and_webview2_trysuspend"] = [ordered]@{
        passed = (-not $snapHiddenHk.capsule_visible) -and $snapShownHk.capsule_visible -and ($fgDuringHiddenHk.hwnd -eq $fgBeforeHk.hwnd) -and ($fgAfterHk.hwnd -eq $fgBeforeHk.hwnd)
        hidden_lifecycle = $snapHiddenHk.lifecycle_state
        trysuspend_attempts = $snapShownHk.webview_suspend.attempts
        trysuspend_successes = $snapShownHk.webview_suspend.successes
        trysuspend_last_is_successful = $snapShownHk.webview_suspend.last_is_successful
        resume_latency_ms = $snapShownHk.webview_suspend.last_resume_latency_ms
        focus_preserved = ($fgAfterHk.hwnd -eq $fgBeforeHk.hwnd)
    }

    # 3H: Click Gaming Mode Switch (lx=207.3, ly=61.4) -> Enables Gaming Mode & hides capsule without focus steal!
    $fgBeforeGaming = Get-ForegroundIdentity
    $gamX = $capX + [int][Math]::Round(207.3 * $scale)
    $gamY = $capY + [int][Math]::Round(61.4 * $scale)
    [P007Win32]::ClickAt($gamX, $gamY)
    Start-Sleep -Milliseconds 850
    $fgAfterGaming = Get-ForegroundIdentity
    $snapGamingOn = Read-JsonRetry $telemMain

    # Exit Gaming Mode via CLI/Tray forwarder and capture resumed capsule
    Start-Process -FilePath $shellExe -ArgumentList @("--gaming-off") -Wait | Out-Null
    Start-Sleep -Milliseconds 600
    $snapGamingOff = Read-JsonRetry $telemMain
    Capture-ScreenRegion $probeX $probeY 440 230 (Join-Path $evidenceDir "09_resumed_after_suspend_and_gaming.png")

    $results.focus_trials += [ordered]@{
        target = "gaming_mode_switch_on"
        fg_before = $fgBeforeGaming
        fg_after = $fgAfterGaming
        focus_preserved = ($fgAfterGaming.hwnd -eq $fgBeforeGaming.hwnd)
        gaming_mode_activated = [bool]$snapGamingOn.gaming_mode
        capsule_hidden_in_gaming_mode = (-not [bool]$snapGamingOn.capsule_visible)
        gaming_mode_restored = (-not [bool]$snapGamingOff.gaming_mode) -and [bool]$snapGamingOff.capsule_visible
    }

    # 3I: Click Secondary Close (×) -> Hides to System Tray without terminating ORBIT!
    $waveX2 = $capX + [int][Math]::Round(148.0 * $scale)
    $waveY2 = $capY + [int][Math]::Round(54.2 * $scale)
    [P007Win32]::SetCursorPos($waveX2, $waveY2) | Out-Null
    Start-Sleep -Milliseconds 180
    $closeX = $capX + [int][Math]::Round(218.0 * $scale)
    $closeY = $capY + [int][Math]::Round(10.0 * $scale)
    $fgBeforeClose = Get-ForegroundIdentity
    [P007Win32]::ClickAt($closeX, $closeY)
    Start-Sleep -Milliseconds 700
    $fgAfterClose = Get-ForegroundIdentity
    $snapClosedToTray = Read-JsonRetry $telemMain

    # Restore via Show
    Start-Process -FilePath $shellExe -ArgumentList @("--show") -Wait | Out-Null
    Start-Sleep -Milliseconds 500
    $snapRestoredFromTray = Read-JsonRetry $telemMain

    $results.tests["close_button_hides_to_tray_and_recovers"] = [ordered]@{
        passed = (-not $shellMain.HasExited) -and (-not $snapClosedToTray.capsule_visible) -and $snapRestoredFromTray.capsule_visible -and ($fgAfterClose.hwnd -eq $fgBeforeClose.hwnd)
        focus_preserved = ($fgAfterClose.hwnd -eq $fgBeforeClose.hwnd)
    }

    # Check Mission Control window & Settings window (via EnumWindows by PID to avoid null-class FindWindow quirk)
    $houseX = $capX + [int][Math]::Round(51.3 * $scale)
    $houseY = $capY + [int][Math]::Round(54.8 * $scale)
    [P007Win32]::ClickAt($houseX, $houseY)
    Start-Sleep -Milliseconds 2200
    $snapMc = Read-JsonRetry $telemMain
    $mcHwnd = [P007Win32]::FindVisibleWindowByPidAndTitle([uint32]$shellMain.Id, "Mission Control")
    $fgWithMc = Get-ForegroundIdentity
    if ($mcHwnd -ne [IntPtr]::Zero) {
        $mcRect = New-Object P007Win32+RECT
        [P007Win32]::GetWindowRect($mcHwnd, [ref]$mcRect) | Out-Null
        $mcW = [Math]::Max(100, $mcRect.Right - $mcRect.Left)
        $mcH = [Math]::Max(100, $mcRect.Bottom - $mcRect.Top)
        Capture-ScreenRegion ([Math]::Max(0, $mcRect.Left)) ([Math]::Max(0, $mcRect.Top)) $mcW $mcH (Join-Path $evidenceDir "05_mission_control_window.png")
    }

    # Open Settings window too, capture screenshot, then close both secondary windows and verify ORBIT stays alive!
    Start-Process -FilePath $shellExe -ArgumentList @("--settings") -Wait | Out-Null
    Start-Sleep -Milliseconds 2200
    $snapSettings = Read-JsonRetry $telemMain
    $setHwnd = [P007Win32]::FindVisibleWindowByPidAndTitle([uint32]$shellMain.Id, "Shell Settings")
    $fgWithSettings = Get-ForegroundIdentity
    if ($setHwnd -ne [IntPtr]::Zero) {
        $sRect = New-Object P007Win32+RECT
        [P007Win32]::GetWindowRect($setHwnd, [ref]$sRect) | Out-Null
        $sW = [Math]::Max(100, $sRect.Right - $sRect.Left)
        $sH = [Math]::Max(100, $sRect.Bottom - $sRect.Top)
        Capture-ScreenRegion ([Math]::Max(0, $sRect.Left)) ([Math]::Max(0, $sRect.Top)) $sW $sH (Join-Path $evidenceDir "06_settings_window.png")
    }

    $results.tests["mission_control_and_settings_activating_windows"] = [ordered]@{
        passed = ($mcHwnd -ne [IntPtr]::Zero) -and ($setHwnd -ne [IntPtr]::Zero) -and [bool]$snapMc.mission_control_open -and [bool]$snapSettings.settings_open
        mission_control_hwnd = $mcHwnd.ToInt64()
        settings_hwnd = $setHwnd.ToInt64()
        mission_control_focused = ($fgWithMc.hwnd -eq $mcHwnd.ToInt64())
        settings_focused = ($fgWithSettings.hwnd -eq $setHwnd.ToInt64())
    }

    if (-not $fgProc.HasExited) { Stop-Process -Id $fgProc.Id -Force -ErrorAction SilentlyContinue }

    # -------------------------------------------------------------------------
    # TEST 4: Shortcut Reconfiguration (Ctrl+Alt+O -> Ctrl+Shift+O -> Ctrl+Alt+O) & Autostart Opt-In
    # -------------------------------------------------------------------------
    Start-Process -FilePath $shellExe -ArgumentList @("--test-shortcut", "Ctrl+Shift+O") -Wait | Out-Null
    Start-Sleep -Milliseconds 400
    $snapReconf = Read-JsonRetry $telemMain

    Start-Process -FilePath $shellExe -ArgumentList @("--test-shortcut", "Ctrl+Alt+O") -Wait | Out-Null
    Start-Sleep -Milliseconds 400
    $snapRestoredSc = Read-JsonRetry $telemMain

    $results.tests["shortcut_reconfiguration"] = [ordered]@{
        passed = ($snapReconf.shortcut.configured_shortcut -eq "Ctrl+Shift+O" -and $snapReconf.shortcut.is_registered) -and ($snapRestoredSc.shortcut.configured_shortcut -eq "Ctrl+Alt+O" -and $snapRestoredSc.shortcut.is_registered)
        reconfigured_to = $snapReconf.shortcut.configured_shortcut
        restored_to = $snapRestoredSc.shortcut.configured_shortcut
    }

    # Autostart: verify default OFF -> Enable (verify HKCU Run) -> Disable (verify removed!)
    $defaultReg = (Get-ItemProperty -Path $runRegPath -Name "ORBIT.P007.Shell" -ErrorAction SilentlyContinue)
    Start-Process -FilePath $shellExe -ArgumentList @("--test-autostart-enable") -Wait | Out-Null
    Start-Sleep -Milliseconds 450
    $snapAutoOn = Read-JsonRetry $telemMain
    $enabledReg = (Get-ItemProperty -Path $runRegPath -Name "ORBIT.P007.Shell" -ErrorAction SilentlyContinue)

    Start-Process -FilePath $shellExe -ArgumentList @("--test-autostart-disable") -Wait | Out-Null
    Start-Sleep -Milliseconds 450
    $snapAutoOff = Read-JsonRetry $telemMain
    $disabledReg = (Get-ItemProperty -Path $runRegPath -Name "ORBIT.P007.Shell" -ErrorAction SilentlyContinue)

    $results.tests["windows_startup_opt_in_and_left_disabled"] = [ordered]@{
        passed = ($null -eq $defaultReg) -and [bool]$snapAutoOn.autostart_enabled -and ($null -ne $enabledReg) -and (-not [bool]$snapAutoOff.autostart_enabled) -and ($null -eq $disabledReg)
        default_off = ($null -eq $defaultReg)
        hkcu_run_present_when_enabled = ($null -ne $enabledReg)
        hkcu_run_removed_when_disabled = ($null -eq $disabledReg)
    }

    # -------------------------------------------------------------------------
    # TEST 5: Maximized Window (Not Suppressed) vs Borderless Fullscreen (Suppressed & Auto-Restored)
    # -------------------------------------------------------------------------
    # Close Mission Control & Settings first so external window becomes foreground cleanly
    if ($mcHwnd -ne [IntPtr]::Zero) {
        [P007Win32]::PostMessageW($mcHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    }
    if ($setHwnd -ne [IntPtr]::Zero) {
        [P007Win32]::PostMessageW($setHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
    }
    Start-Sleep -Milliseconds 700
    $snapAfterSecondaryClose = Read-JsonRetry $telemMain

    $maxProbeFile = Join-Path $tempDir "max_probe.json"
    $maxProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "maximized-window", "--hold-ms", "2800", "--status-file", $maxProbeFile) -PassThru
    Start-Sleep -Milliseconds 1600
    $snapDuringMax = Read-JsonRetry $telemMain
    Capture-ScreenRegion ([Math]::Max(0, $capX - 40)) 0 420 180 (Join-Path $evidenceDir "07_maximized_window_not_suppressed.png")
    $maxProc.WaitForExit(5000) | Out-Null

    $fsProbeFile = Join-Path $tempDir "fs_probe.json"
    $fsProc = Start-Process -FilePath $probeExe -ArgumentList @("--mode", "borderless-fullscreen", "--hold-ms", "3000", "--status-file", $fsProbeFile) -PassThru
    Start-Sleep -Milliseconds 1700
    $snapDuringFs = Read-JsonRetry $telemMain
    Capture-ScreenRegion ([Math]::Max(0, $capX - 40)) 0 420 180 (Join-Path $evidenceDir "08_borderless_fullscreen_suppressed.png")
    $fsProc.WaitForExit(5000) | Out-Null
    Start-Sleep -Milliseconds 1500
    $snapAfterFs = Read-JsonRetry $telemMain

    $results.tests["fullscreen_suppression_and_maximized_distinction"] = [ordered]@{
        passed = ($snapDuringMax.fullscreen_kind -eq "maximized_desktop_window") -and [bool]$snapDuringMax.capsule_visible -and (-not [bool]$snapDuringFs.capsule_visible) -and [bool]$snapDuringFs.fullscreen_suppressed -and [bool]$snapAfterFs.capsule_visible -and (-not [bool]$snapAfterSecondaryClose.mission_control_open)
        maximized_classification = $snapDuringMax.fullscreen_kind
        maximized_kept_visible = [bool]$snapDuringMax.capsule_visible
        borderless_classification = $snapDuringFs.fullscreen_kind
        borderless_suppressed = [bool]$snapDuringFs.fullscreen_suppressed
        auto_restored_after_fullscreen = [bool]$snapAfterFs.capsule_visible
    }

    # -------------------------------------------------------------------------
    # TEST 6: Position Persistence Across Restart + Graceful Shutdown + Hotkey Unregister + 0 Orphans
    # -------------------------------------------------------------------------
    $savedXBeforeExit = $snapAfterFs.capsule_x
    $savedYBeforeExit = $snapAfterFs.capsule_y

    Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
    $shellMain.WaitForExit(6000) | Out-Null
    Start-Sleep -Milliseconds 600

    # Verify Ctrl+Alt+O is unregistered after exit!
    $postExitHkFile = Join-Path $tempDir "post_exit_hk.json"
    Start-Process -FilePath $probeExe -ArgumentList @("--mode", "probe-hotkey", "--vk", "79", "--status-file", $postExitHkFile) -Wait | Out-Null
    $postExitHk = Read-JsonRetry $postExitHkFile

    # Relaunch with same settings file to verify persisted position recovery
    $telemRestart = Join-Path $tempDir "telemetry_restart.json"
    $shellRestart = Start-Process -FilePath $shellExe -ArgumentList @("--settings-file", $mainSettings, "--telemetry-file", $telemRestart) -PassThru
    $snapRestart = Read-JsonRetry $telemRestart 10000
    Start-Process -FilePath $shellExe -ArgumentList @("--exit") -Wait | Out-Null
    $shellRestart.WaitForExit(6000) | Out-Null
    Start-Sleep -Milliseconds 700

    $orphanShells = @(Get-Process -Name "orbit-shell" -ErrorAction SilentlyContinue).Count

    $results.tests["position_persistence_hotkey_unregister_and_zero_orphans"] = [ordered]@{
        passed = ($postExitHk.registered) -and ($snapRestart.capsule_x -eq $savedXBeforeExit) -and ($snapRestart.capsule_y -eq $savedYBeforeExit) -and ($orphanShells -eq 0)
        hotkey_unregistered_on_exit = [bool]$postExitHk.registered
        persisted_x = $savedXBeforeExit
        restored_x = $snapRestart.capsule_x
        persisted_y = $savedYBeforeExit
        restored_y = $snapRestart.capsule_y
        orphan_orbit_shell_processes = $orphanShells
    }

} finally {
    # Hard safety cleanup: guarantee HKCU Run autostart entry is REMOVED and helper processes stopped!
    Remove-ItemProperty -Path $runRegPath -Name "ORBIT.P007.Shell" -ErrorAction SilentlyContinue
    Get-Process -Name "orbit-shell", "Orbit.P007.CoreIpcStub", "Orbit.P007.FocusProbe" -ErrorAction SilentlyContinue | Stop-Process -Force
}

$allTestsPassed = $true
foreach ($k in $results.tests.Keys) {
    if (-not $results.tests[$k].passed) { $allTestsPassed = $false }
}
foreach ($ft in $results.focus_trials) {
    if (-not $ft.focus_preserved) { $allTestsPassed = $false }
}
$results["all_passed"] = $allTestsPassed

$outReport = Join-Path $evidenceDir "live_verification_report.json"
$results | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $outReport -Encoding UTF8
Write-Host "Live verification complete: all_passed=$allTestsPassed -> $outReport"
if (-not $allTestsPassed) { exit 1 }
