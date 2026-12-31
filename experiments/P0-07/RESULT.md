# ORBIT P0-07 — Persistent Windows Desktop Shell (`RESULT.md`)

- **Spike ID:** `P0-07`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Date:** `2026-12-31`
- **Overall Verdict:** **`PASS WITH DOCUMENTED LIMITATIONS`** *(all core shell lifecycle, single-instance, tray, global hotkey, `WS_EX_NOACTIVATE`, transparent click-through, Gaming Mode `D-021`, WebView2 `TrySuspend`, startup opt-in, `.NET 10` Named Pipe ACL/authority boundary, and `0`-orphan shutdown checks verified; multi-monitor, `100%` DPI, exclusive D3D fullscreen game, OS sleep/wake, and unobstructed tray/Mission-Control/Settings screenshots are explicitly marked `NOT AVAILABLE` / `NOT TESTED` / `NOT CAPTURED`)*

---

## 1. Objective

Transition ORBIT's approved `220 × 68` logical px compact floating capsule (`P0-06` PR #1 merged at `2204d55`) into a persistent Windows 11 desktop shell built on **Tauri 2 + React + TypeScript** (with targeted Rust/Win32 integration) and a hardened local **.NET 10 Named Pipe IPC** contract/stub—without connecting the microphone, wake word, ASR, TTS, AI orchestration, or autonomous automation engines.

## 2. Scope

- **Included:** Single-instance lifecycle & state machine, Rust-owned System Tray, global hotkey (`Ctrl+Alt+O`) with conflict handling & Emergency-Stop exclusion (`Ctrl+Alt+Backspace`), `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` non-activating overlay + `WM_MOUSEACTIVATE -> MA_NOACTIVATE`, analytic transparent-margin click-through, non-activating drag + work-area bounds clamping/persistence, passive fullscreen suppression, real Gaming Mode (`D-021`), `ICoreWebView2_3::TrySuspend` / `Resume` lifecycle, on-demand activating Mission Control & Settings windows, opt-in current-user Windows autostart (`HKCU\...\Run`, off by default), `.NET 10` Named Pipe contract & local test stub (`9/9` security tests), Tauri capability audit, live verification harness, and process-tree benchmarks.
- **Excluded (Preserved Untouched):** `P0-05` (closed), `P0-09` (deferred; `M1–M3` not run), `P0-06` historical benchmarks & WPF prototype (`experiments/P0-06/`), microphone capture, wake word, ASR, TTS, LLM orchestration, R3 authorization, desktop automation, and installers.

## 3. Architecture Implemented

```text
experiments/P0-07/
├── orbit-shell/                        # Tauri 2.13.1 + React 19 + TypeScript (4.81 MB Release exe)
│   ├── src/
│   │   ├── CapsuleShellApp.tsx         # 220×68 compact capsule (reuses P0-06 shaders + focus-safe clicks)
│   │   ├── MissionControlView.tsx      # On-demand activating read/intent dashboard window
│   │   ├── SettingsView.tsx            # On-demand shortcut, autostart, Gaming Mode & diagnostics window
│   │   ├── types.ts                    # Typed OrbitVisualState + payload validation + guardian gate
│   │   └── capsule{CanvasRenderer,MotionEngine}.ts, voiceSignal.ts
│   └── src-tauri/
│       ├── capabilities/{capsule,mission-control,settings}.json  # Least-privilege per-window ACLs
│       └── src/
│           ├── lib.rs                  # Lifecycle state machine, commands, window builders, shutdown
│           ├── lifecycle.rs            # State transitions, guardian authority check, bounds clamping
│           ├── shortcut.rs             # Accelerator validator (blocks Ctrl+Alt+Backspace & OS combos)
│           ├── tray.rs                 # Rust-owned TrayIconBuilder & synced CheckMenuItems
│           ├── win32_overlay.rs        # WS_EX_NOACTIVATE/TOOLWINDOW, WndProc, hit-test, fullscreen
│           ├── webview_lifecycle.rs    # ICoreWebView2_3::TrySuspend / Resume / IsSuspended
│           └── ipc_client.rs           # Length-prefixed SID-scoped Named Pipe client (SQOS Identify)
├── orbit-core-ipc-stub/                # .NET 10.0 local IPC contract, ACL pipe host & 9/9 self-tests
├── orbit-focus-probe/                  # .NET 10 WinForms separate-process focus/click/hotkey probe
├── benchmarks/{methodology.md,raw-results.json,scripts/*.ps1}
├── evidence/{dotnet_ipc_selftests.json,live_verification_report.json,07_*,08_*}
└── manual-tests/results.md
```

## 4. Research Findings

Full research & citations are recorded in [docs/P0-07/P0-07_RESEARCH_AND_ARCHITECTURE.md](../../docs/P0-07/P0-07_RESEARCH_AND_ARCHITECTURE.md) and [docs/P0-07/P0-07_DECISIONS.md](../../docs/P0-07/P0-07_DECISIONS.md). Key findings confirmed empirically during implementation:
1. **Tauri 2 embedded frontend build:** `cargo build --release` omits Tauri's `custom-protocol` feature; production Release binaries must be built via `npx tauri build --no-bundle`, and secondary window routes work reliably with URL hash fragments (`index.html#mission-control`, `index.html#settings`).
2. **UI-thread ownership on Windows:** Calling Win32 `ShowWindow`/`SetWindowPos`/`SetWindowLongPtrW` from background threads or calling `WebviewWindowBuilder::build()` synchronously inside a `WM_COPYDATA` single-instance callback deadlocks the event loop; routing Win32 updates via `run_on_main_thread` and spawning secondary window creation off `WM_COPYDATA` eliminated deadlocks completely.
3. **`.NET 10` `NamedPipeServerStreamAcl.Create` + drain behavior:** Passing `PipeOptions.CurrentUserOnly` alongside an explicit `PipeSecurity` throws `ArgumentException`; using a protected `PipeSecurity` DACL (current user SID `Allow` + `NetworkSid` `Deny`) enforces the boundary cleanly. Calling `WaitForPipeDrain()` before `Disconnect()` prevents Windows from discarding unread response bytes (`0x800700E9`).
4. **Windows 11 `WS_MAXIMIZE` detection:** Modern Electron/custom-titlebar apps may maximize without `WS_CAPTION` (and auto-hide taskbar makes `rcWork == rcMonitor`); treating any `WS_MAXIMIZE` window as `MaximizedDesktopWindow` prevents false fullscreen suppression.
5. **Decisions reconciled (`2026-12-31`):** `docs/FINAL_DECISIONS_AND_OPEN_QUESTIONS.md` and `docs/P0-07/P0-07_DECISIONS.md` now consistently mark **`D-006`** and **`D-021`** as **Owner (Confirmed)** matching `STATUS.md`. **`D-010` determination:** Per-launch ephemeral IPC secret binding is classified as a **prerequisite for future production Core integration** (the `P0-07` IPC host is a contract stub, not the production Core/Policy Broker).

## 5. Source Links and Versions Checked (`2026-12-31`)

- `tauri 2.13.1`, `tray-icon 0.27.0`, `wry 0.58.3`, `webview2-com 0.39.1`, `windows 0.62.2`, `rustc 1.101.0`, Edge WebView2 `159.0.4402.78`, `.NET SDK 10.0.405`
- `tauri-plugin-single-instance 2.5.5` — https://v2.tauri.app/plugin/single-instance/
- `tauri-plugin-global-shortcut 2.4.1` — https://v2.tauri.app/plugin/global-shortcut/
- `tauri-plugin-autostart 2.7.0` — https://v2.tauri.app/plugin/autostart/
- System Tray — https://v2.tauri.app/learn/system-tray/
- Capabilities & Security — https://v2.tauri.app/security/capabilities/
- Win32 `WS_EX_NOACTIVATE` / `SetWindowPos` / `SHQueryUserNotificationState` — https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles · https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos
- WebView2 `ICoreWebView2_3::TrySuspend` — https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2_3
- `.NET` `NamedPipeServerStreamAcl.Create` — https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.namedpipeserverstreamacl.create

## 6. Components Created or Reused

- **Reused from `P0-06` (`11fecb0`):** `capsuleCanvasRenderer.ts`, `capsuleMotionEngine.ts`, `voiceSignal.ts`, `voice-envelope.json`, capsule icons, and exact `220 × 68` visual proportions (`260 × 100` host window).
- **Created for `P0-07`:** `orbit-shell` persistent host/UI, `orbit-core-ipc-stub` (`.NET 10`), `orbit-focus-probe` (`.NET 10` WinForms test probe), `verify-p007-shell.ps1`, `run-p007-benchmarks.ps1`, and `docs/P0-07/*.md`.

## 7. Features Implemented

Every visible control executes a real shell action or honestly states disconnected status:
- **Capsule House** → opens/reuses activating Mission Control window.
- **Capsule Orb / Waveform** → non-activating; displays `"Voice engine not connected yet (P0-07)"` (or expands when collapsed).
- **Capsule Mic Switch** → persists `voice_input_requested` boolean & reports disconnected voice engine (zero mic APIs).
- **Capsule Gaming Switch** → toggles real shell Gaming Mode (`D-021`), synced with Tray & Settings, hides capsule & runs `TrySuspend`.
- **Secondary Settings / Collapse / Close (`×`)** → opens Settings; toggles `220×68 ↔ Ø48` pod; hides to System Tray without exiting.
- **System Tray** → `Show Capsule`, `Hide Capsule`, `Open Mission Control`, `Settings`, `Gaming Mode (D-021)`, `Start with Windows` (off by default), `Exit ORBIT`.
- **Global Shortcut** → `Ctrl+Alt+O` default, conflict-safe, reconfigurable in Settings, unregistered on exit, `Ctrl+Alt+Backspace` strictly protected.
- **Local `.NET 10` Named Pipe IPC** → ACL-protected user-SID pipe, `64 KiB` length-prefixed JSON, intent allowlist only, disconnect-tolerant.

## 8. Features Deliberately Deferred

Wake-word detection, live microphone/WASAPI capture, Silero VAD / ASR integration, TTS, cloud/local LLM orchestration, real Policy Broker enforcement & R3 approval dialogs, Guardian engine, autonomous desktop/browser control, installer/code signing, and `P0-09` physical `M1–M3` checks.

## 9. Build Results

| Target | Command | Result | Warnings / Errors |
|---|---|---|---|
| TypeScript & Vite | `npm run typecheck` & `npm run build` | **`PASS`** (`137 ms`) | `0` errors |
| Tauri 2 Release (`orbit-shell.exe`) | `npx tauri build --no-bundle` | **`PASS`** (`4.81 MB`) | `0` warnings / `0` errors |
| Rust Unit Tests | `cargo test` | **`PASS`** (`8/8`) | `0` failed |
| `.NET 10` IPC Stub (`Orbit.P007.CoreIpcStub`) | `dotnet build -c Release` | **`PASS`** | `0` warnings / `0` errors (`TreatWarningsAsErrors=true`) |
| `.NET 10` Focus Probe (`Orbit.P007.FocusProbe`) | `dotnet build -c Release` | **`PASS`** | `0` warnings / `0` errors (`TreatWarningsAsErrors=true`) |

## 10. Test Results

- **Rust unit tests (`8/8 PASS`):** lifecycle state machine, `guardian` authority gate, off-screen/missing-monitor bounds clamping, `Ctrl+Alt+O` acceptance, `Ctrl+Alt+Backspace` block, unmodified/OS combo block, analytic pill/collapsed/secondary hit-test SDF, IPC frame codec.
- **`.NET 10` IPC security/contract self-tests (`9/9 PASS` — [dotnet_ipc_selftests.json](evidence/dotnet_ipc_selftests.json)):** `SR01` protected SID DACL + `NetworkSid` deny, `SR02` all 6 valid UI intents, `SR03` deterministic rejection of `ApproveR3` / `ForceAuthorizeAction` / `BypassBroker` / `OverridePolicy` (`ERR_AUTHORITY_VIOLATION_DENIED`), `SR04` unknown intent & non-intent kind rejection, `SR05` malformed JSON fail-closed, `SR06` schema mismatch, `SR07` oversized `> 64 KiB` disconnect, `SR08` zero-length disconnect, `SR09` abrupt client abort & server recovery.
- **Live Windows desktop verification (`verify-p007-shell.ps1`):** Full breakdown in [manual-tests/results.md](manual-tests/results.md) and [live_verification_report.json](evidence/live_verification_report.json). All functional gates passed (`hotkey conflict`, `off-screen clamp`, `live .NET 10 PingAck 4.36–8.75 ms`, `Ctrl+Alt+Backspace free`, `single-instance 1 proc`, `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW = 0x080801B8`, `transparent margin click-through 0→1`, `7/7 focus preservation`, `TrySuspend 20/20`, `close-to-tray`, `Mission Control & Settings opening`, `shortcut reconfig`, `HKCU Run opt-in/removal`, `maximized vs borderless suppression`, `position persistence`, `hotkey unregister`, `0 orphans`).

## 11. Manual Verification Evidence

- Clean screenshots retained: [07_maximized_window_not_suppressed.png](evidence/07_maximized_window_not_suppressed.png), [08_borderless_fullscreen_suppressed.png](evidence/08_borderless_fullscreen_suppressed.png).
- Note: `01`–`06`, `09`, `10` were removed prior to commit because the owner's active fullscreen media player or stub console overlapped the captured regions (see [manual-tests/results.md](manual-tests/results.md)).

## 12. Performance Results (`benchmarks/raw-results.json`, `125%` DPI, `12` Logical CPUs)

> **Scope Warning:** Measurements below cover the **shell (and optional IPC stub) only** — they do **not** represent whole-application ORBIT `PERF-*` gate compliance.

| Measurement | Scope Category | Procs | Private WS (p50) | Private Bytes (p50) | CPU % (p50 / p95) |
|---|---|---:|---:|---:|---:|
| Warm startup (`n=5`, `first_frame` / `interactive`) | Shell boot | `7` | — | — | `374.49 ms` / `387.40 ms` p50 |
| `20`-cycle Hide / `TrySuspend` / Resume / Show | Shell transitions | `7` | — | — | Hide `1.80 ms` · Resume **`0.235 ms`** · Show `1.41 ms` (`20/20` `isSuccessful=true`) |
| Visible Idle (`>15 s` quiesced) | `shell_host_only` | `1` | `3.42 MB` | `5.36 MB` | `0.000%` / `0.000%` |
| Visible Idle (`>15 s` quiesced) | `complete_shell_process_tree` | `7` | **`15.53 MB`** | `152.07 MB` | `0.000%` / `0.000%` |
| Hidden After `TrySuspend` (`IsSuspended=true`) | `complete_shell_process_tree` | `7` | **`15.57 MB`** | `152.09 MB` | `0.000%` / `0.000%` |
| Gaming Mode (`D-021`, capsule hidden) | `complete_shell_process_tree` | `7` | **`20.54 MB`** | `151.38 MB` | `0.000%` / `0.128%` |
| Resumed Visible Idle | `complete_shell_process_tree` | `7` | `42.84 MB` | `152.12 MB` | `0.000%` / `0.129%` |
| Mission Control Open | `complete_shell_process_tree` | `8` | `83.44 MB` | `204.08 MB` | `0.000%` / `0.129%` |
| Mission Control Closed (recovered) | `complete_shell_process_tree` | `7` | `69.17 MB` | `177.04 MB` | `0.000%` / `0.258%` |
| Shell Tree + `.NET 10` IPC Stub Connected | `shell_tree_plus_dotnet_ipc_stub` | `8` | **`86.20 MB`** | `187.52 MB` | `1.537%` / `1.786%` *(transient during ping)* |
| `5-Minute` (`300 s`) Hidden / Suspended Soak | `complete_shell_process_tree` | `7` | `66.18 → 7.91 → 16.59 MB` | — | `0.000%`–`0.017%` (`0.237 ms` resume) |
| Post-Exit Orphan Check | All P0-07 processes | **`0`** | — | — | `zero_orphans = true` |

**Interpretation vs `P0-06`:** Compared to `P0-06`'s `97.30 MB` 5-min idle Private WS (`105.92 MB` static rest), `P0-07`'s `TrySuspend` + Windows working-set trimming reduced resident physical **Private Working Set** to **`7.91–16.59 MB`** during the 5-minute hidden soak while keeping **committed virtual memory (Private Bytes)** flat at `~151–152 MB` (`~3.4–3.9 MB` WS for `orbit-shell.exe` alone, and `~6.9 MB` WS delta for the `.NET 10` stub). Note: `hidden_soak.post_soak_visible` read `false` because the owner's fullscreen media player triggered immediate passive suppression after `--show`.

## 13. Security Review

Full audit: [docs/P0-07/P0-07_SECURITY_REVIEW.md](../../docs/P0-07/P0-07_SECURITY_REVIEW.md). Zero wildcard capability grants, zero `fs`/`shell`/`http`/`opener` plugins, strict CSP (`connect-src ipc: http://ipc.localhost`), window-role guards on sensitive Rust commands, `guardian` state gated, `Ctrl+Alt+Backspace` hard-blocked, protected current-user SID Named Pipe DACL + `NetworkSid` deny, `SECURITY_IDENTIFICATION` SQOS, and `64 KiB` bounded framing.

## 14. Known Limitations

- Private Bytes (virtual commit) of the suspended WebView2 tree stays at `~151–152 MB` even when Private Working Set trims to `~8–16.6 MB`.
- `100%` DPI scale, live display-resolution change, physical OS sleep/wake, and real exclusive-D3D game fullscreen (`QUNS_RUNNING_D3D_FULL_SCREEN`) are **`NOT TESTED`**.
- Physical second-monitor unplugging is **`NOT AVAILABLE`** (single display; unit-tested synthetically).
- Unobstructed screenshots of the System Tray popup, Mission Control, and Settings windows are **`NOT CAPTURED`** in the committed evidence directory due to the owner's active fullscreen window.
- No real `.NET 10` Core/Broker policy engine exists yet (`orbit-core-ipc-stub` is a P0-07 contract host stub only).

## 15. Open Risks

- Same-user malware risk (`T15`, out of scope per `FINAL_SECURITY_AND_PRIVACY.md` §8): same-SID processes can access user-scoped pipes; Phase 1 must add per-launch ephemeral launch secrets (`D-010`) and process-token verification.
- Future Chromium/WebView2 runtime updates could alter `WS_EX_NOACTIVATE` or `TrySuspend` behavior; keep `verify-p007-shell.ps1` as a regression gate on runtime bumps.
- Real voice/audio capture and `P0-09` physical `M1–M3` validation remain prerequisites before Gate `G0` / Phase 1 product code.

## 16. Git Commit Hashes and Pull Request URL

- Base `main` (post-`P0-06` merge PR #1): `2204d55af819c9c638aa4f4c038a34b61e60a9c6`
- `13b07df` — `docs(d-007): finalize Tauri 2 desktop shell selection post-P0-06`
- `235a3f5` — `docs(p0-07): add official technical research, architecture, and acceptance specs`
- `8a53842` — `feat(p0-07): implement persistent Tauri 2 desktop shell, tray, focus safety, and WebView2 suspend`
- `761bb29` — `feat(p0-07): add .NET 10 Named Pipe IPC stub, security review, and verification harnesses`
- Final verification/evidence/docs commit & P0-07 Pull Request URL: recorded in the PR and final owner handoff.

## 17. Recommended Next Milestone

Before entering Phase 1 product code (Gate `G0`), complete:
1. Quick attended owner spot-check of `orbit-shell.exe` tray menu + Mission Control + Settings when no fullscreen video is playing.
2. Owner review & decision on merging the `P0-07` PR into `main`.
3. Next highest-leverage Phase 0 validation spikes: **`P0-02` (wake/stop word)**, **`P0-03` (AEC/audio path)**, **`P0-04` (voice provider bake-off, completing multilingual `P0-05` set as needed)**, and closing deferred **`P0-09` physical `M1–M3`** review.

---

## 18. `v2` Settings Redesign & Reconciliation Addendum (`2026-12-31`)

Preserves all historical `v1` files (`evidence/live_verification_report.json`, `benchmarks/raw-results.json`, `evidence/07_*`, `evidence/08_*`) byte-for-byte unchanged.

- **Redesigned Settings Window (`SettingsView.tsx`, `ShellWindows.css`, `lib.rs`):**
  - Two-pane layout (`740 × 560` initial, `640 × 480` min) with compact left navigation rail (`General`, `Shortcuts`, `Gaming`, `Advanced`), accessible `role="switch"` toggle knobs with explicit `ON`/`OFF` labels, `ArrowUp`/`ArrowDown`/`Home`/`End` tab navigation, and `prefers-reduced-motion` support.
  - Inline **Record Shortcut** capture mode (`Shortcuts` tab) rendering keycaps (`Ctrl` + `Alt` + `O`), `Escape` cancel, optional manual text input, and strict delegation to Rust `update_global_shortcut` (preserving `Ctrl+Alt+Backspace` Emergency Stop protection and conflict handling).
  - Lifecycle hardening: unmount-safe `listen()` cleanup (immediately invokes late-resolving unlisten callback), `try/catch` initial snapshot load with retryable error banner, per-action `busy` lock preventing overlapping invocations, guarded `safeRefresh()`, and external shortcut sync.
- **Reconciled Security Docs (`docs/P0-07/`):** Updated `AC-07` in `P0-07_ACCEPTANCE_CRITERIA.md` and `P0-07_SECURITY_REVIEW.md` to document the protected `PipeSecurity` DACL accurately (`.NET` forbids combining `PipeOptions.CurrentUserOnly` with explicit `PipeSecurity`) and track `D-010` per-launch ephemeral secret binding as a pre-Core follow-up.
- **Fresh Builds & Tests (`v2`):** `tsc --noEmit` `0` errors · `vite build` `145 ms` · `cargo test` **`8/8 PASS`** · `npx tauri build --no-bundle` **`0` warnings / `0` errors** · `.NET 10` `CoreIpcStub` & `FocusProbe` **`0` warnings / `0` errors** · IPC self-tests **`9/9 PASS`**.
- **Clean `PrintWindow` Captures (`evidence/v2/`):** [settings_general.png](evidence/v2/settings_general.png), [settings_shortcuts.png](evidence/v2/settings_shortcuts.png), [settings_gaming.png](evidence/v2/settings_gaming.png), [settings_advanced.png](evidence/v2/settings_advanced.png), [mission_control.png](evidence/v2/mission_control.png), [capsule_printwindow.png](evidence/v2/capsule_printwindow.png).
- **`v2` Live Reconciliation ([live_verification_report_v2.json](evidence/live_verification_report_v2.json)):** `8/10 PASS` (`dotnet10_ipc_ping 4.645 ms`, `mission_control_focus`, `transparent_click_through 0→1`, `mic_preference_no_real_mic`, `capsule_collapse_expand`, `gaming_mode_sync`, `hidden_webview2_resume 0.361 ms`, `zero_orphans`); `settings_focus` (`BLOCKED` by active owner fullscreen window under Windows foreground-lock) and `fullscreen_suppression_and_restoration` (`PARTIAL` — stayed suppressed because owner fullscreen window remained active underneath).
- **`v2` `300 s` Hidden Idle Soak ([raw-soak-v2.json](benchmarks/raw-soak-v2.json)):** `initial_hidden_suspended = true`, `7` processes flat, `private_bytes_mb = 151.91–155.78 MB` (`168.39 MB` transient tick at `90 s`), `total_ws_mb` trimmed from `204.77 MB → 39.50 MB` (`150 s`) → `58.13 MB` (`300 s`) *(total WS incl. shared DLL pages; PDH Private WS in `raw-results.json` was `7.91–16.59 MB`)*. **Resolved `post_soak_visible` mystery:** `--show` resumed WebView2 in **`0.311 ms`** and set **`post_soak_visible_at_350ms = true`**; at `1250 ms` the passive fullscreen monitor detected the owner's active `borderless_fullscreen` window and faithfully re-suppressed (`post_soak_fullscreen_suppressed_at_1250ms = true`, `post_soak_visible_at_1250ms = false`). Post-exit orphans: **`0`**.
