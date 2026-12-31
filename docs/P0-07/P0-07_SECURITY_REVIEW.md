# ORBIT P0-07 — Security and Capabilities Review

- **Date:** `2026-12-31`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Reviewed Targets:**
  - `experiments/P0-07/orbit-shell/src-tauri/tauri.conf.json`
  - `experiments/P0-07/orbit-shell/src-tauri/capabilities/{capsule,mission-control,settings}.json`
  - `experiments/P0-07/orbit-shell/src-tauri/src/{lib,lifecycle,shortcut,tray,win32_overlay,webview_lifecycle,ipc_client}.rs`
  - `experiments/P0-07/orbit-shell/src/{types,CapsuleShellApp,MissionControlView,SettingsView}.tsx`
  - `experiments/P0-07/orbit-core-ipc-stub/{IpcContracts,SecureNamedPipeHost,SelfTests}.cs`

---

## 1. Per-Window Capability & Permission Audit (`Part N`)

Tauri v2 denies IPC plugin permissions by default unless explicitly listed in a capability file matching the calling window's label. No wildcard window targets (`"*"`) and no broad plugin `default` sets are enabled.

| Capability File | Target Window Label | Granted Tauri Permissions | Why Each Permission Is Required |
|---|---|---|---|
| `capabilities/capsule.json` | `"main"` (Non-activating floating capsule) | `core:event:allow-listen`, `core:event:allow-unlisten` | Allows the capsule React view to subscribe to host-emitted `orbit://shell-snapshot` updates and clean up on unmount. Denies `core:event:allow-emit`, `core:window:allow-close`, `fs:*`, `shell:*`, `global-shortcut:*`, and `autostart:*`. |
| `capabilities/mission-control.json` | `"mission-control"` (On-demand Mission Control window) | `core:event:allow-listen`, `core:event:allow-unlisten`, `core:window:allow-close` | Allows listening to `orbit://shell-snapshot` and closing the Mission Control window cleanly via its `Close Window` button without affecting the resident shell. |
| `capabilities/settings.json` | `"settings"` (On-demand Settings window) | `core:event:allow-listen`, `core:event:allow-unlisten`, `core:window:allow-close` | Allows listening to `orbit://shell-snapshot` and closing the Settings window. Shortcut reconfiguration and Windows startup mutations route exclusively through input-validated Rust commands rather than exposing raw `global-shortcut:allow-register` or `autostart:allow-enable` permissions to WebView JS. |

### Explicitly Excluded Plugins & APIs
- **No `tauri-plugin-shell` / `tauri-plugin-opener`:** Zero arbitrary process spawning or external URL execution from WebViews.
- **No `tauri-plugin-fs`:** Frontend cannot choose or read/write arbitrary filesystem paths. `shell-settings.json` and CLI-authorized `--telemetry-file` / `--evidence-dir` paths are controlled exclusively inside Rust (`save_evidence_png` enforces `.png` extension, alphanumeric/underscore/hyphen characters only, and blocks `..` traversal).
- **No remote network, cloud API, telemetry, or microphone permissions:** Zero `http`/`fetch` egress (`connect-src ipc: http://ipc.localhost` only) and zero `navigator.mediaDevices` calls.

---

## 2. Content Security Policy (`tauri.conf.json`)

```text
default-src 'self';
script-src 'self';
style-src 'self' 'unsafe-inline';
img-src 'self' data: blob:;
font-src 'self';
connect-src ipc: http://ipc.localhost;
object-src 'none';
base-uri 'none';
frame-ancestors 'none'
```

- Blocks all remote scripts, iframes, plugins, and external HTTP/WebSocket connections (`connect-src` restricted strictly to Tauri's internal IPC bridge).

---

## 3. Frontend-to-Rust Command Exposure & Role Enforcement

Every `#[tauri::command]` exposed by `src-tauri/src/lib.rs` was audited for window-role scoping, input validation, and authority boundaries:

| Rust Command | Window Role Gate | Validation & Safety Boundary |
|---|---|---|
| `get_shell_snapshot` | All 3 local windows | Read-only snapshot; contains no secrets or raw OS handles. |
| `record_capsule_boot_mark` | `"main"` boot timing | Records `"first_frame"` and `"interactive"` once; ignores unknown strings. |
| `set_secondary_toolbar_revealed` | `"main"` hover state | Updates boolean flag used only by the capsule cursor hit-test margin. |
| `begin_capsule_drag` / `nudge_capsule_position` | Restricted to `window.label() == "main"` | Moves `"main"` via `SetWindowPos(..., SWP_NOACTIVATE)` and clamps inside monitor `rcWork`. |
| `restore_default_capsule_position` | Restricted to `"settings"` or `"mission-control"` | Resets capsule to primary monitor top-center (`rcWork`). |
| `set_capsule_collapsed` / `set_capsule_visibility` | Local shell UI | Mutates capsule visual layout/visibility only; forwards non-authoritative `SetCapsuleVisibility` intent. |
| `set_voice_input_requested` | Local shell UI | Persists requested boolean preference and reports `"Voice engine not connected yet"`; opens zero audio devices. |
| `set_gaming_mode` | Local shell UI | Toggles shell-level Gaming Mode (`D-021`); forwards non-authoritative `SetGamingMode` intent. |
| `update_visibility_preferences` | Restricted to `window.label() == "settings"` | Persists boolean `hide_capsule_in_gaming_mode` and `suppress_on_fullscreen`. |
| `update_global_shortcut` | Restricted to `window.label() == "settings"` | Validates via `validate_shell_shortcut`: requires modifier, rejects `Ctrl+Alt+Backspace` (`ERR_RESERVED_EMERGENCY_STOP`) and reserved OS shortcuts, never overwrites existing external hotkeys. |
| `set_autostart_enabled` | Restricted to `window.label() == "settings"` | Toggles current-user `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` only; off by default; zero elevation. |
| `open_mission_control` / `open_settings` | Local shell UI | Creates or focuses single-instance secondary window using fixed internal URL `index.html?view=...`. |
| `request_demo_visual_state` | Local shell UI | Validates `OrbitVisualState`; **deterministically rejects `"guardian"`** (`ERR_GUARDIAN_SOURCE_REQUIRED`) unless driven by an authorized Core source; tags state as `demo_preview`. |
| `ping_core_ipc` | Local shell UI | Sends fixed `Ping` intent with `2,000 ms` timeout; accepts no arbitrary payload from JS. |
| `save_evidence_png` | Disabled unless `--evidence-dir` passed on host CLI | Rejects path separators, `..`, and non-`.png` filenames. |

---

## 4. Frontend Event Payload Validation

- In `src/types.ts`, `isValidShellSnapshot(candidate)` validates incoming `orbit://shell-snapshot` payloads before updating React state and enforces defense-in-depth rejection if `visual_state === "guardian"` without `visual_state_source === "core_ipc_authorized"`.

---

## 5. Local `.NET 10` Named Pipe IPC Security (`Part M2`, `Part M3`, `D-010`)

- **Endpoint:** `\\.\pipe\Orbit.Core.P007.v1.<CurrentUserSid>`
- **Server ACL (`SecureNamedPipeHost.cs`):**
  1. Protected `PipeSecurity` DACL (`SetAccessRuleProtection(isProtected: true, preserveInheritance: false)`) grants `PipeAccessRights.FullControl` **only** to `WindowsIdentity.GetCurrent().User` (note: `.NET` `NamedPipeServerStreamAcl.Create` throws `ArgumentException` if `PipeOptions.CurrentUserOnly` is passed simultaneously with an explicit `PipeSecurity`, so `PipeSecurity` enforces the current-user SID allowlist directly while `.NET` test clients also verify server ownership via `PipeOptions.CurrentUserOnly`). Per-launch ephemeral secret binding (`D-010`) is tracked as a mandatory follow-up before production Core integration.
  2. Explicit `AccessControlType.Deny` rule for `WellKnownSidType.NetworkSid` (`S-1-5-2`), preventing remote/SMB network access.
- **Client SQOS (`ipc_client.rs`):** Rust client opens the pipe with `SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION`, preventing a peer process from impersonating the client token beyond identity verification.
- **Framing & DoS Bounds:** `uint32` little-endian length prefix strictly bounded to `1..=65,536` bytes (`64 KiB`) with `2,000 ms` read/write timeouts on both sides. Zero-length, oversized, truncated, or malformed JSON frames fail closed immediately.
- **Authority Boundary (`SR-01`, `D-006`):**
  - Permitted intents: `Ping`, `GetCoreStatus`, `OpenMissionControl`, `SetGamingMode`, `SetCapsuleVisibility`, `VoiceInputRequested`.
  - Prohibited commands (`ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`, `MintCapabilityToken`, `ExecuteSideEffect`) do not exist in `ShellUserIntent` and are deterministically rejected with `ERR_AUTHORITY_VIOLATION_DENIED` by `IntentPolicyValidator` (verified by automated test `SR03_D006_ForbiddenAuthorityCommands_DeterministicallyRejected`).
- **Residual Local Risk (`docs/FINAL_SECURITY_AND_PRIVACY.md` §6 `T15` / §8):** Same-user malware running under the identical Windows user SID can connect to user-scoped pipes or synthesize input; ORBIT mitigates cross-user and network attacks via SID DACL + `NetworkSid` deny + `CurrentUserOnly`, never elevates (`UAC`), opens zero network ports, and stores zero secrets in logs or settings.

---

## 6. Emergency Stop & Safety Invariant Independence (`Part A2`)

- `orbit-shell` registers zero low-level keyboard or mouse hooks (`WH_KEYBOARD_LL` / `WH_MOUSE_LL`).
- `Ctrl+Alt+Backspace` is hard-blocked in `shortcut.rs` (`p007_shortcut_blocks_emergency_stop_ctrl_alt_backspace`) so the shell can never claim or interfere with the Policy Broker Emergency Stop hotkey validated in `P0-09`.
- Hiding, suspending (`ICoreWebView2_3::TrySuspend`), or terminating `orbit-shell` has zero effect on the independent Policy Broker architecture.
