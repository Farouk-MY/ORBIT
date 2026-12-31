# ORBIT P0-07 — Pre-Implementation Test Matrix & Acceptance Criteria

- **Date:** `2026-12-31`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Rule:** Every criterion below requires reproducible automated or scripted live-desktop evidence. Statuses in `RESULT.md` must use **`PASS`**, **`FAILED`**, **`NOT TESTED`**, **`NOT AVAILABLE`**, or **`BLOCKED`** accurately—never `PASS` without recorded output.

---

## 1. Acceptance Gates by Stage (`Part O1–O8`)

### AC-01 — Build & Static Verification (`Part O1`)
- `npm ci` / dependency validation and `npx tsc --noEmit` succeed with `0` errors.
- `npm run build` (Vite production bundle) succeeds with `0` errors.
- `cargo test` and `cargo build --release` succeed for `experiments/P0-07/orbit-shell/src-tauri` with warnings kept visible and `0` errors.
- `dotnet build -c Release` and `dotnet test -c Release` succeed for `experiments/P0-07/orbit-core-ipc-stub` on `.NET 10` (`net10.0-windows`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `0` warnings, `0` errors).

### AC-02 — System Tray & Single-Instance Lifecycle (`Part F`, `Part H`, `Part O2`, `Part O5`)
- First launch creates exactly `1` `orbit-shell` host process and `1` System Tray icon (`ORBIT`).
- Launching a second `orbit-shell.exe` process exits the second process immediately without creating a duplicate tray icon or duplicate WebView tree, and forwards its activation intent (`--show` or `--mission-control`) to the primary instance.
- Tray actions `Show Capsule`, `Hide Capsule`, `Open Mission Control`, `Settings`, `Gaming Mode`, `Start with Windows`, and `Exit ORBIT` each execute their real shell behavior.
- Clicking the capsule's secondary `×` Close button (or sending `WM_CLOSE` to `"main"`) hides the capsule to the System Tray (`RunningHidden` / `Suspended`) without exiting ORBIT; `Show Capsule` or global shortcut restores it.
- Tray `Exit ORBIT` performs graceful shutdown leaving **`0` `orbit-shell.exe` and `0` `msedgewebview2.exe` orphan processes**.

### AC-03 — Global Shortcut & Emergency-Stop Independence (`Part G`, `Part O3`)
- Default `Ctrl+Alt+O` registers at startup when free and toggles capsule visibility while an external application holds foreground focus, **without stealing focus** from that application.
- **Conflict handling:** When another local window pre-registers the configured hotkey before ORBIT (or before Settings applies it), ORBIT does **not** crash and does **not** overwrite the external registration; it records and displays a clear conflict error in Settings and Mission Control.
- **Reconfiguration:** Changing the global shortcut in Settings (e.g. `Ctrl+Alt+O` → `Ctrl+Shift+O` and back) unregisters the old hotkey and registers the new one cleanly.
- **Emergency-stop protection:** Attempting to configure `Ctrl+Alt+Backspace` as the shell shortcut is rejected (`ERR_RESERVED_EMERGENCY_STOP`), and while `orbit-shell` is running (visible, hidden, or Gaming Mode), an external probe confirms `Ctrl+Alt+Backspace` remains free for the Policy Broker Emergency Stop.
- Exiting ORBIT unregisters the shell hotkey (`RegisterHotKey` probe succeeds externally after exit).

### AC-04 — Non-Activating Overlay, Focus Preservation & Hit-Testing (`Part I`, `Part O4`)
- `"main"` `HWND` has `WS_EX_NOACTIVATE` (`0x08000000`) and `WS_EX_TOOLWINDOW` (`0x00000080`) set and `WS_EX_APPWINDOW` (`0x00040000`) cleared (excluded from `Alt+Tab` and taskbar).
- With a separate external test window in the foreground (`HWND_EXT`, `PID_EXT`), `GetForegroundWindow()` is recorded **before and after** real cursor clicks on:
  1. Orb center,
  2. Waveform area,
  3. Microphone switch (toggles preference + displays honest `"Voice engine not connected yet"` status),
  4. Gaming Mode switch (toggles real Gaming Mode),
  5. Secondary Collapse/Expand control (`220 × 68 ↔ Ø 48`),
  6. Secondary Close-to-tray (`×`) control,
  7. Transparent outer corner `(win_x + 5, win_y + 5)` — verifying both **foreground preservation** (`HWND_EXT` unchanged) **and** **click-through delivery** (underlying external window records the click!).
- Deliberately activating actions (clicking capsule House button → `"mission-control"`, or Secondary Settings → `"settings"`) open/reuse single normal windows capable of receiving keyboard focus; closing either secondary window leaves ORBIT running.

### AC-05 — DPI, Dragging, Bounds Clamping & Fullscreen Suppression (`Part I3`, `Part I4`, `Part O7`)
- Verified on the owner machine's `1920 × 1080 @ 125%` DPI primary display (`260 × 100` logical px = `325 × 125` physical px). Multi-monitor physical tests marked `NOT AVAILABLE` if only one monitor is attached; `100%` DPI marked `NOT TESTED` unless testable without machine-wide display mutation.
- Dragging moves the capsule smoothly without stealing foreground focus, clamps within the monitor's usable work area (`rcWork`), persists coordinates to `%LOCALAPPDATA%\Orbit\P0-07\shell-settings.json`, and restores position across application restart (plus `Restore Default Position` resets to primary top-center).
- Off-screen / disappeared-monitor coordinates in `shell-settings.json` (e.g. `x = -4000, y = -2000` or `x = 9500, y = 4000`) automatically recover inside the primary monitor's `rcWork` on startup.
- **Fullscreen suppression:** A borderless fullscreen external window (`1920 × 1080` covering `rcMonitor`) automatically suppresses/hides the capsule without stealing focus, whereas a standard maximized window (`rcWork`) does **not** falsely suppress the capsule; closing/minimizing the fullscreen window restores the capsule automatically.

### AC-06 — Gaming Mode (`D-021`), Hidden WebView2 `TrySuspend`, and Startup Opt-In (`Part J`, `Part L`)
- Enabling Gaming Mode (from capsule switch, Tray, or Settings) synchronizes all three surfaces, hides/suppresses the capsule by default, keeps Tray and global hotkey operational, spawns zero extra processes, and displays honest `D-021` status (wake word disabled by default; audio/PTT engine not connected in `P0-07`).
- Hiding the capsule stops all frontend animation frames (`0` RAF ticks) and Rust hit-test timers, calls `ICoreWebView2Controller::put_IsVisible(FALSE)` + `ICoreWebView2_3::TrySuspend`, and records the exact `isSuccessful` boolean, `IsSuspended` query result, and `Resume()` latency (`ms`).
- `Start with Windows` is **`false` (unchecked) by default**, verified `true` in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` when explicitly enabled, verified removed (`false`) when disabled, and **left disabled (`false`)** after testing.

### AC-07 — `.NET 10` Named Pipe IPC & Security Audit (`Part M`, `Part N`)
- `.NET 10` stub binds `\\.\pipe\Orbit.Core.P007.v1.<UserSid>` with a protected `PipeSecurity` DACL granting `FullControl` only to the current user SID and explicitly denying `NetworkSid` (`S-1-5-2`) — `.NET` `NamedPipeServerStreamAcl.Create` cannot combine `PipeOptions.CurrentUserOnly` with an explicit `PipeSecurity` instance, while `.NET` test clients also use `PipeOptions.CurrentUserOnly`. Per-launch ephemeral secret binding (`D-010`) remains a required follow-up before production Core integration.
- Shell connects, exchanges versioned intents (`OpenMissionControl`, `SetGamingMode`, `SetCapsuleVisibility`, `VoiceInputRequested`, `Ping`), and survives stub offline/disconnect/restart without hanging.
- Malformed JSON, oversized frames (`> 64 KiB`), wrong schema versions, and forbidden authoritative commands (`ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`) are deterministically rejected and logged in automated tests.
- Per-window Tauri capability audit (`docs/P0-07/P0-07_SECURITY_REVIEW.md`) confirms least privilege across `"main"`, `"mission-control"`, and `"settings"`.

### AC-08 — Process-Tree Performance Benchmarks & Visual Evidence (`Part J3`, `Part O6`, `Part O8`)
- Index-paired per-PID `PdhAddEnglishCounterW` measurements recorded with explicit scope labels (`Shell Rust host only`, `Complete shell process tree`, `Shell tree + .NET 10 IPC stub`) across:
  - Startup & show/hide latency,
  - Visible idle,
  - Hidden idle (before/without `TrySuspend` vs after `TrySuspend`),
  - Gaming Mode,
  - Resume latency after hidden/suspended period,
  - Mission Control open vs closed,
  - `5-minute` hidden idle soak,
  - Process count and `0`-orphan shutdown verification.
- Screenshots captured under `experiments/P0-07/evidence/` covering capsule visible/collapsed, tray menu, Mission Control, Settings, Gaming Mode, focus preservation, fullscreen suppression, and resume from hidden/suspended state.
