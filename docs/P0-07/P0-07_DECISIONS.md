# ORBIT P0-07 — Architectural & Governance Decisions

- **Date:** `2026-12-31`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Scope:** Phase 0 Spike `P0-07` (Persistent Windows Desktop Shell Lifecycle)

---

## 1. Finalized Project Decision (`D-007`)

- **Decision `D-007` (Confirmed by Owner + Spike `P0-06`):**
  - **Selected UI Shell:** **Tauri 2 + React + TypeScript** (with targeted Rust / Win32 native integration for tray residency, global hotkeys, `WS_EX_NOACTIVATE` focus preservation, analytic cursor hit-testing, fullscreen suppression, and `ICoreWebView2_3::TrySuspend`).
  - **Core & Policy Broker:** **.NET 10** over ACL-hardened local Windows Named Pipes.
  - **Preserved Prototype:** Native WPF capsule remains intact in `experiments/P0-06/orbit-wpf-poc/` alongside all historical `P0-06` evidence (`PR #1` merged at `2204d55af819c9c638aa4f4c038a34b61e60a9c6`). Re-evaluation remains open if measured production behavior changes materially.

---

## 2. Recorded Document Governance Discrepancy (`Part A2` Compliance)

During inspection of [STATUS.md](../../STATUS.md) and [FINAL_DECISIONS_AND_OPEN_QUESTIONS.md](../FINAL_DECISIONS_AND_OPEN_QUESTIONS.md), the following status-column discrepancy was identified and intentionally **not** silently rewritten (per `Part A2`):

| Decision ID | `STATUS.md` Record | `docs/FINAL_DECISIONS_AND_OPEN_QUESTIONS.md` Table Text | Enforced `P0-07` Behavior (Stricter Safety Rule) |
|---|---|---|---|
| **`D-006`** | **Confirmed (Yes)** — Voice must NEVER approve R3 actions | `Proposed — confirm` | **Strictly enforced (`D-006` = YES):** Voice never approves R3 actions; `P0-07` implements zero voice/R3 approval commands and explicitly rejects authoritative UI IPC messages. |
| **`D-021`** | **Confirmed (Yes)** — Gaming Mode disables wake word by default; Push-to-Talk remains available | `Proposed — confirm` | **Strictly enforced (`D-021` = YES):** Gaming Mode is a real shell state that hides/suppresses the capsule overlay by default, installs zero global keyboard/mouse hooks, and documents wake-word-off / PTT-only target semantics without claiming audio engine connection. |

---

## 3. P0-07 Scoped Engineering Decisions

| ID | Topic | Selected Design | Rationale |
|---|---|---|---|
| `P007-D01` | Phase 0 directory placement | `experiments/P0-07/orbit-shell/` and `experiments/P0-07/orbit-core-ipc-stub/`; specs in `docs/P0-07/` | Complies strictly with `AGENTS.md` Hard Rule 2 (*"No product code before gate G0. Phase 0 code is disposable and lives in `experiments/`"*) and `Part Q`. |
| `P007-D02` | Visual capsule baseline | Exact `220 × 68` logical px capsule inside `260 × 100` logical px transparent window from `P0-06` commit `11fecb0` | Preserves owner-approved compact proportions, original `UI.webp` `Idle` orb, and procedural shaders for `Listening`, `Thinking`, `Speaking`, and `Executing`. |
| `P007-D03` | Multi-window strategy | Resident `"main"` non-activating capsule + lazy on-demand activating `"mission-control"` and `"settings"` windows | Avoids paying extra WebView2 memory/processes during normal resident idle or Gaming Mode while allowing natural keyboard input in Settings and Mission Control. |
| `P007-D04` | Tray ownership & Close semantics | Rust-owned `TrayIconBuilder`; capsule `×` Close hides to tray (`RunningHidden`); only Tray `Exit ORBIT` terminates app | Keeps tray alive when WebView is hidden/suspended and prevents accidental shell termination when dismissing the floating capsule. |
| `P007-D05` | Global hotkey mechanism | `tauri-plugin-global-shortcut 2.4.1` (`RegisterHotKey`), default `Ctrl+Alt+O`, configurable in Settings; `Ctrl+Alt+Backspace` explicitly blocked | Uses standard OS registered hotkeys (no `WH_KEYBOARD_LL`), detects conflicts without overwriting other apps' shortcuts, and preserves `P0-09` Broker Emergency Stop independence. |
| `P007-D06` | Focus preservation & Alt+Tab exclusion | Win32 `WS_EX_NOACTIVATE \| WS_EX_TOOLWINDOW` (no `WS_EX_APPWINDOW`), `WM_MOUSEACTIVATE -> MA_NOACTIVATE` subclass, `SW_SHOWNOACTIVATE` / `SWP_NOACTIVATE`, custom non-activating Rust drag, and React `onMouseDown` `preventDefault` | Prevents focus theft across show/hide, clicks, switches, and dragging while omitting the mini-capsule from Alt+Tab and taskbar. |
| `P007-D07` | Transparent margin click-through | Rust `30 Hz` analytic rounded-pill + secondary-bar SDF hit-tester toggling `WS_EX_TRANSPARENT` (`set_ignore_cursor_events`), paused (`0 Hz`) when hidden | Preserves anti-aliased pill borders and soft shadows (unlike 1-bit `SetWindowRgn`) while passing outer transparent clicks directly to underlying apps. |
| `P007-D08` | Hidden WebView2 lifecycle | `ICoreWebView2Controller::put_IsVisible(FALSE)` + `ICoreWebView2_3::TrySuspend` via `with_webview` (`webview2-com 0.39.1`), recording live callback `isSuccessful` & `IsSuspended` telemetry | Reuses `wry 0.58.3`'s exact `webview2-com` version with zero extra crates and records verified runtime outcome rather than assuming suspension succeeded. |
| `P007-D09` | Local `.NET 10` IPC | `\\.\pipe\Orbit.Core.P007.v1.<UserSid>` with `CurrentUserOnly` + explicit current-user SID allow & `NetworkSid` deny `PipeSecurity`, `uint32` length-prefixed UTF-8 JSON (`≤ 64 KiB`, `2 s` timeout), intent allowlist only | Satisfies `D-010`, `Part M2`, and `Part M3`; proves UI cannot send authoritative commands (`ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`). |
| `P007-D10` | Disconnected engine honesty | Mic switch persists `voice_input_requested` preference and explicitly displays `"Voice engine not connected yet (P0-07 shell only)"`; `"guardian"` orb state rejected unless source tag is authorized Core host | Satisfies `Part A3`, `Part A4`, and `Part E2`: every control works meaningfully without faking microphone capture, AI execution, or Guardian protection. |
