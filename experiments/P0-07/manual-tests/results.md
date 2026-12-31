# ORBIT P0-07 — Live Desktop & Manual Verification Results

- **Date:** `2026-12-31`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Machine:** Windows 11 Pro `26H2` (Build `26300.10253`, x64), Intel Core i5-12450H (`12` logical CPUs), `31.71 GiB` RAM, single display `1920 × 1080 @ 125%` DPI (`120 DPI`)
- **Primary Evidence Files:**
  - [live_verification_report.json](../evidence/live_verification_report.json)
  - [dotnet_ipc_selftests.json](../evidence/dotnet_ipc_selftests.json)
  - [raw-results.json](../benchmarks/raw-results.json)

> **Privacy & Honesty Note:** During automated screenshot capture, the owner had an unrelated fullscreen media player window active on the desktop. Screenshots that overlapped personal desktop content or the IPC stub console were inspected and **deleted before committing** (never published). Unobstructed screenshots are kept only where verified clean (`07_maximized_window_not_suppressed.png`, `08_borderless_fullscreen_suppressed.png`). Checks that could not be visually captured unobstructed or lack hardware are marked **`NOT CAPTURED`**, **`NOT AVAILABLE`**, or **`NOT TESTED`** accurately.

---

## 1. Automated & Live-Desktop Verification Matrix

| Test Area | Requirement | Result | Measured Evidence & Run Reference |
|---|---|---|---|
| Builds & Static Checks | `AC-01` (`O1`) | **`PASS`** | `tsc --noEmit` `0` errors; `vite build` `137 ms`; `npx tauri build --no-bundle` `0` warnings / `0` errors (`4.81 MB` exe); `cargo test` **`8/8 PASS`**; `.NET 10` `Orbit.P007.CoreIpcStub` & `FocusProbe` `0` warnings / `0` errors |
| Single-Instance & 2nd Launch | `AC-02` (`O2`, `O5`) | **`PASS`** | `orbit_shell_process_count = 1`; second launch (`--show`, `--mission-control`, `--settings`, `--exit`) forwarded cleanly (`activations: 1 → 2`) |
| System Tray Residency & Close-to-Tray | `AC-02` (`O2`) | **`PASS`** | Capsule `×` Close hides to tray without terminating ORBIT (`focus_preserved = true`, recovered via `--show`); tray icon/menu created in Rust independently of WebView suspension |
| Tray Context Menu Visual Capture | `O8` | **`NOT CAPTURED`** | Windows native tray popup requires owner visual click; skipped while personal fullscreen window was active |
| Global Hotkey Default (`Ctrl+Alt+O`) | `AC-03` (`O3`) | **`PASS`** | Registered on startup; toggled hide/suspend & show/resume from external foreground window (`focus_preserved = true`, `TrySuspend isSuccessful = true`, `resume_latency_ms = 0.201–0.369 ms`) |
| Hotkey Conflict Handling | `AC-03` (`O3`) | **`PASS`** | External `FocusProbe` pre-registered `Ctrl+Alt+O`; shell reported `conflict_or_failed` with explicit `ERR_SHORTCUT_CONFLICT` without crashing or stealing the hotkey |
| Hotkey Reconfiguration | `AC-03` (`O3`) | **`PASS`** | Reconfigured `Ctrl+Alt+O → Ctrl+Shift+O → Ctrl+Alt+O` cleanly (`is_registered = true`) |
| Emergency-Stop Independence (`Ctrl+Alt+Backspace`) | `AC-03` (`O3`, `A2`) | **`PASS`** | Blocked by `shortcut.rs` unit test (`ERR_RESERVED_EMERGENCY_STOP`); external `RegisterHotKey(VK_BACK)` probe returned `registered = true` while shell was running |
| Hotkey Unregister on Exit | `AC-03` (`O3`) | **`PASS`** | External `RegisterHotKey(VK_O)` probe succeeded (`registered = true`) after graceful `--exit` |
| `WS_EX_NOACTIVATE` & `WS_EX_TOOLWINDOW` (Alt+Tab Exclusion) | `AC-04` (`O4`) | **`PASS`** | Verified on live capsule `HWND`: `ex_style_hex = 0x080801B8` (`WS_EX_NOACTIVATE = true`, `WS_EX_TOOLWINDOW = true`, `WS_EX_APPWINDOW = false`) |
| Transparent Outer-Margin Click-Through | `AC-04` (`O4`) | **`PASS`** *(Run `task-1907`)* | Clicked `(6, 92)` logical px outside pill; underlying separate-process `FocusProbe` received **`clicks: 0 → 1`** with `focus_preserved = true` *(In later `task-1967`, owner's fullscreen window blocked `FocusProbe` visibility)* |
| Focus Preservation Across All Capsule Controls | `AC-04` (`O4`) | **`PASS`** | `7/7` trials preserved foreground `HWND` & `PID` (`transparent_outer_corner`, `orb_center`, `waveform_area`, `microphone_switch`, `secondary_collapse_and_orb_expand`, `non_activating_capsule_drag` `797 → 842`, `gaming_mode_switch_on`) |
| Mic Switch Honest Status | `AC-04` (`A4`, `K`) | **`PASS`** | `mic_pref_toggled = true`; displays `"Voice engine not connected yet"`; zero microphone APIs called |
| Collapse / Expand (`220×68 ↔ Ø48`) | `AC-04` (`K`) | **`PASS`** | `collapsed_ok = true`, `expanded_ok = true`, `focus_preserved = true` |
| Mission Control & Settings Windows | `AC-04` (`K1`, `K2`) | **`PASS`** *(Screenshots partial)* | Both windows opened via `EnumWindows` PID check (`mission_control_open = true`, `settings_open = true`), closing left ORBIT running. Unobstructed `06_settings_window.png` was visually confirmed (`818 × 772`) prior to overwrite; committed copies of `05`/`06` removed to exclude user fullscreen video content → **`NOT CAPTURED` in repo** |
| Gaming Mode (`D-021`) | `AC-06` (`J1`) | **`PASS`** | Capsule switch enabled Gaming Mode, hid capsule & triggered `TrySuspend`, kept tray/hotkey active, and restored cleanly on `--gaming-off` |
| WebView2 `ICoreWebView2_3::TrySuspend` | `AC-06` (`J2`) | **`PASS`** | **`20/20`** consecutive cycles in `raw-results.json` reported `hr=S_OK, isSuccessful=true, IsSuspended=true`; `resume_ms` p50 **`0.235 ms`** |
| Windows Startup Opt-In (`HKCU\...\Run`) | `AC-06` (`L`) | **`PASS`** | Verified `default_off = true` → enabled (`HKCU Run` entry present) → disabled (`HKCU Run` entry removed). Final live check confirmed **`HKCU Run ORBIT.P007.Shell present: False`** |
| Maximized vs Borderless Fullscreen Suppression | `AC-05` (`I4`) | **`PASS`** *(Split across runs)* | Run `task-1926`/`task-1967`: `maximized_desktop_window` kept capsule visible (**[07_maximized_window_not_suppressed.png](../evidence/07_maximized_window_not_suppressed.png)**); `borderless_fullscreen` suppressed capsule (**[08_borderless_fullscreen_suppressed.png](../evidence/08_borderless_fullscreen_suppressed.png)**). Run `task-1907` verified `auto_restored_after_fullscreen = true` when no user fullscreen window was covering the screen |
| Exclusive D3D Fullscreen Game Detection | `I4` | **`NOT TESTED`** | Only passive `SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN`) code path implemented; no live exclusive-D3D game launched in `P0-07` |
| Off-Screen Bounds Clamping & Persistence | `AC-05` (`I3`, `O7`) | **`PASS`** | Saved `(9500, 4200)` clamped to `(1595, 955) @ 120 DPI`; dragged position `(842, 35)` persisted and restored identically after restart |
| Display `125%` DPI Verification | `AC-05` (`O7`) | **`PASS`** | All live tests and screenshots executed at `1920 × 1080 @ 125%` (`120 DPI`) |
| Display `100%` DPI / Live Resolution Switch | `O7` | **`NOT TESTED`** | Machine-wide display settings were not mutated |
| Second Monitor / Multi-Monitor Unplug | `O7` | **`NOT AVAILABLE`** | Single-monitor laptop hardware; clamping logic verified by Rust unit test `p007_bounds_clamping_recovers_offscreen_and_missing_monitor_positions` |
| Physical Sleep / Resume Cycle | `O5` | **`NOT TESTED`** | OS sleep/wake cycle requires attended owner trigger |
| `.NET 10` Named Pipe IPC & Authority Boundary | `AC-07` (`M`) | **`PASS`** | **`9/9`** C# security/contract self-tests `PASS` (incl. `SR01` ACL & `SR03` rejecting `ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`); live shell ↔ stub round-trip `PingAck` **`4.361–8.745 ms` RTT**, `0` rejections |
| Graceful Shutdown & Zero Orphans | `AC-02` (`O5`, `O6`) | **`PASS`** | `orbit_shell_remaining = 0`, `dotnet_stub_remaining = 0`, `zero_orphans = true` |

---

## 2. Clean Evidence Files Retained in Repository

- [07_maximized_window_not_suppressed.png](../evidence/07_maximized_window_not_suppressed.png) (`36,660` bytes) — Capsule + hover secondary bar cleanly visible above a maximized desktop window.
- [08_borderless_fullscreen_suppressed.png](../evidence/08_borderless_fullscreen_suppressed.png) (`815` bytes) — Borderless fullscreen probe window with capsule cleanly suppressed.
- [dotnet_ipc_selftests.json](../evidence/dotnet_ipc_selftests.json) — `9/9` `.NET 10` Named Pipe ACL, framing, and `D-006` authority-boundary tests.
- [live_verification_report.json](../evidence/live_verification_report.json) — Latest raw automated desktop-probe JSON output (note: `all_passed=false` solely because the owner's fullscreen media player held foreground during `task-1967`, triggering genuine `borderless_fullscreen` suppression).

## 3. Recommended Quick Attended Owner Spot-Check (Optional)

When no fullscreen video is playing, the owner can launch `orbit-shell.exe` directly and visually check:
1. Right-click the System Tray icon (`ORBIT`) and verify `Show Capsule`, `Hide Capsule`, `Open Mission Control`, `Settings`, `Gaming Mode (D-021)`, `Start with Windows` (unchecked), and `Exit ORBIT`.
2. Click the House icon to inspect Mission Control and press `Verify Guardian Authority Gate` (should reject cleanly).
3. Click `Exit ORBIT` and confirm `orbit-shell.exe` disappears cleanly from Task Manager.

---

## 4. `v2` Reconciliation & Redesigned Settings Evidence (`2026-12-31`)

Added without modifying historical `live_verification_report.json` or `raw-results.json`.

- **Primary `v2` Report:** [live_verification_report_v2.json](../evidence/live_verification_report_v2.json)
- **Clean `PrintWindow` Screenshots (`evidence/v2/` — zero desktop/media background):**
  - [settings_general.png](../evidence/v2/settings_general.png)
  - [settings_shortcuts.png](../evidence/v2/settings_shortcuts.png)
  - [settings_gaming.png](../evidence/v2/settings_gaming.png)
  - [settings_advanced.png](../evidence/v2/settings_advanced.png)
  - [mission_control.png](../evidence/v2/mission_control.png)
  - [capsule_printwindow.png](../evidence/v2/capsule_printwindow.png)
- **`v2` Live Check Results (`8/10 PASS`, `2` affected solely by active owner fullscreen window):**
  - `dotnet10_ipc_ping`: **`PASS`** (`4.645 ms`, `ack:PingAck`)
  - `mission_control_focus`: **`PASS`** (`fg_hwnd == mission_control_hwnd`)
  - `transparent_click_through`: **`PASS`** (`clicks: 0→1`, `focus_preserved = true`)
  - `mic_preference_no_real_mic`: **`PASS`** (`true→false`, `focus_preserved = true`)
  - `capsule_collapse_expand`: **`PASS`** (`collapsed_ok = true`, `expanded_ok = true`, `focus_preserved = true`)
  - `gaming_mode_sync`: **`PASS`** (`focus_preserved = true`, `gaming_on_hidden = true`, `gaming_off_restored = true`)
  - `hidden_webview2_resume`: **`PASS`** (`hidden_suspended = true`, `resume_latency_ms = 0.361 ms`, `resumed_visible = true`)
  - `zero_orphans`: **`PASS`** (`0` remaining)
  - `settings_focus`: **`BLOCKED` (environment)** — owner's fullscreen window remained active under Windows foreground-lock rules; all 4 tabs switched cleanly via UIA `InvokePattern` and captured via `PrintWindow`.
  - `fullscreen_suppression_and_restoration`: **`PARTIAL` (environment)** — probe window triggered `borderless_fullscreen` suppression (`suppressed = true`), and `restored_kind` remained `borderless_fullscreen` after probe exit because the owner's fullscreen window remained active underneath.
  - `300 s` hidden soak (`v2`, [raw-soak-v2.json](../benchmarks/raw-soak-v2.json)): **`PASS` with environment note** — `post_soak_resume_latency_ms = 0.311 ms`, **`post_soak_visible_at_350ms = true`**, then re-suppressed at `1250 ms` (`post_soak_fullscreen_suppressed_at_1250ms = true`, `borderless_fullscreen`), `0` orphans.
  - System Tray native popup visual capture: **`NOT CAPTURED`** (requires attended right-click).
