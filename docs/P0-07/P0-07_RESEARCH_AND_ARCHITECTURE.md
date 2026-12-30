# ORBIT P0-07 — Technical Research and Persistent Desktop Shell Architecture

- **Milestone:** Phase 0 — `P0-07` (Persistent Windows Desktop Shell Lifecycle)
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Date Checked:** `2026-12-31`
- **Target Machine & Installed Versions Verified:**
  - **OS:** Windows 11 Pro `26H2` (Build `26300.10253`, x64, primary display `1920 × 1080` at `125%` DPI / `120 DPI`)
  - **Rust Toolchain:** `rustc 1.101.0 (4fe83d837 2026-12-22)`, `cargo 1.101.0` (`stable-x86_64-pc-windows-msvc`)
  - **Tauri & WebView2:** `tauri 2.13.1`, `tauri-runtime-wry 2.14.0`, `wry 0.58.3`, `tao 0.38.1`, `tray-icon 0.27.0`, `webview2-com 0.39.1`, `windows 0.62.2`, Microsoft Edge WebView2 Runtime `159.0.4402.78`
  - **Tauri v2 Official Plugins (verified via `cargo info` & npm on `2026-12-31`):**
    - `tauri-plugin-single-instance 2.5.5` (`MIT OR Apache-2.0`, `rust-version = 1.90`)
    - `tauri-plugin-global-shortcut 2.4.1` (`MIT OR Apache-2.0`, `rust-version = 1.90`, `@tauri-apps/plugin-global-shortcut 2.4.1`)
    - `tauri-plugin-autostart 2.7.0` (`MIT OR Apache-2.0`, `rust-version = 1.90`, `@tauri-apps/plugin-autostart 2.7.0`)
  - **Frontend:** Node `v24.18.0`, React `19.1.0`, TypeScript `~6.0.3`, Vite `8.4.6`, `@tauri-apps/api 2.10.1`
  - **Core / IPC Runtime:** `.NET SDK 10.0.405` (`net10.0-windows`, pinned via `global.json` so `.NET 11.0.101` preview is not selected implicitly)

> **Evidence Rule:** Every section below cites official primary documentation (and explicitly labels any secondary practical notes or `UNVERIFIED` runtime details that require empirical validation during `P0-07` milestones). No Tauri v1 allowlist patterns are used.

---

## 0. Official Source Matrix (Checked `2026-12-31`)

| # | Technology / API | Official Source URL | Version Checked | Windows Support & Deprecation Status |
|---|---|---|---|---|
| S1 | Tauri 2 System Tray (`TrayIconBuilder`, `MenuBuilder`) | https://v2.tauri.app/learn/system-tray/ | `tauri 2.13.1` (`tray-icon 0.27.0`) | Supported natively via Cargo feature `"tray-icon"`; current v2 API (replaces v1 `SystemTray`) |
| S2 | Tauri 2 Global Shortcut Plugin | https://v2.tauri.app/plugin/global-shortcut/ (`https://docs.rs/tauri-plugin-global-shortcut/2.4.1`) | `tauri-plugin-global-shortcut 2.4.1` (`MSRV 1.90`) | Supported on Windows via Win32 `RegisterHotKey`; current v2 stable (`3.0.0-alpha.3` excluded) |
| S3 | Tauri 2 Single Instance Plugin | https://v2.tauri.app/plugin/single-instance/ (`https://docs.rs/tauri-plugin-single-instance/2.5.5`) | `tauri-plugin-single-instance 2.5.5` (`MSRV 1.90`) | Supported on Windows (named mutex + hidden IPC window); current v2 stable |
| S4 | Tauri 2 Autostart Plugin | https://v2.tauri.app/plugin/autostart/ (`https://docs.rs/tauri-plugin-autostart/2.7.0`) | `tauri-plugin-autostart 2.7.0` (`MSRV 1.90`) | Supported on Windows via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; current v2 stable |
| S5 | Tauri 2 Window Customization & Cursor Ignore | https://v2.tauri.app/learn/window-customization/ | `tauri 2.13.1` | Supported (`decorations`, `transparent`, `alwaysOnTop`, `skipTaskbar`, `set_ignore_cursor_events`) |
| S6 | Tauri 2 Capabilities, Permissions & Security | https://v2.tauri.app/security/ · https://v2.tauri.app/security/capabilities/ · https://v2.tauri.app/security/permissions/ | `tauri 2.13.1` | Per-window label capability ACLs (`capabilities/*.json`); current v2 security model |
| S7 | Tauri `WebviewWindow::with_webview` | https://docs.rs/tauri/2.13.1/tauri/webview/struct.WebviewWindow.html#method.with_webview | `tauri 2.13.1` (`wry 0.58.3`) | Supported (`cargo` default `wry` backend); yields `PlatformWebview` exposing `controller()` |
| S8 | Win32 Extended Window Styles (`WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, `WS_EX_TRANSPARENT`) | https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles | Win32 / Windows 11 `26H2` (`SDK 10.0.26100.0`) | Stable Win32 desktop API; not deprecated |
| S9 | Win32 `SetWindowPos` (`SWP_NOACTIVATE`) & `WM_MOUSEACTIVATE` (`MA_NOACTIVATE`) | https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowpos · https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-mouseactivate | Win32 / Windows 11 `26H2` | Stable Win32 desktop API; not deprecated |
| S10 | Win32 `SHQueryUserNotificationState` & Multi-Monitor (`MonitorFromWindow`, `GetMonitorInfoW`) | https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shqueryusernotificationstate | Win32 / Windows 11 `26H2` | Stable Win32 API (`shell32.dll` / `user32.dll`); heuristic caveats documented in §10 |
| S11 | Win32 Named Pipes (`CreateNamedPipeW`, `PIPE_REJECT_REMOTE_CLIENTS`) | https://learn.microsoft.com/en-us/windows/win32/ipc/named-pipes | Win32 / Windows 11 `26H2` | Stable Win32 local IPC mechanism |
| S12 | `.NET` Named Pipes & `NamedPipeServerStreamAcl.Create` | https://learn.microsoft.com/en-us/dotnet/standard/io/how-to-use-named-pipes-for-network-interprocess-communication · https://learn.microsoft.com/en-us/dotnet/api/system.io.pipes.namedpipeserverstreamacl.create | `.NET 10.0` (`SDK 10.0.405`) | Supported inbox (`System.IO.Pipes.AccessControl`, zero NuGet dependencies) |
| S13 | WebView2 Win32 `ICoreWebView2_3::TrySuspend`, `Resume`, `get_IsSuspended` & `ICoreWebView2Controller::put_IsVisible` | https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2_3 · https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2 | WebView2 `159.0.4402.78` (`webview2-com 0.39.1`) | Stable since WebView2 `1.0.774.44`; best-effort asynchronous API requiring `IsVisible == FALSE` |

---

## 1. Tauri 2 Architecture for a Persistent Windows Shell

- **Finding (`S1`, `S5`, `S6`):** By default, a Tauri 2 application exits its event loop when its last visible window closes. To run as a persistent tray-resident desktop shell (`orbit-shell`), the Rust host intercepts `RunEvent::ExitRequested` (calling `api.prevent_exit()` unless an explicit `ShuttingDown` flag has been set by the Tray `Exit ORBIT` action or test harness shutdown command) and intercepts `WindowEvent::CloseRequested` on the `"main"` capsule window (calling `api.prevent_close()` and transitioning the capsule to `RunningHidden` instead of destroying the window).
- **Multi-window topology:**
  1. **`"main"` (Compact Floating Capsule):** Created at startup (`260 × 100` logical px frameless transparent window hosting the `220 × 68` capsule), `alwaysOnTop: true`, `skipTaskbar: true`, `focus: false`, hardened with Win32 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`. Kept alive across show/hide transitions so show latency stays `~10–30 ms` while `ICoreWebView2_3::TrySuspend` trims background renderer state when hidden.
  2. **`"mission-control"` (Mission Control Shell Window):** Normal activating desktop window (`920 × 620` logical px, standard titlebar/decorations, `skipTaskbar: false`, `alwaysOnTop: false`), created lazily on demand only when the user clicks the capsule House button, selects `Open Mission Control` from the tray, or invokes a second instance with `--mission-control`. Reused (`unminimize` + `show` + `set_focus`) if already open; destroyed cleanly when closed without terminating ORBIT.
  3. **`"settings"` (Settings Shell Window):** Normal activating desktop window (`640 × 560` logical px), created lazily on demand from the capsule secondary gear icon, tray `Settings`, or Mission Control `Settings` button, reused if already open, and closed without terminating ORBIT.
- **Architectural consequence:** Mission Control and Settings consume **zero WebView2 processes and zero RAM** at startup and during normal voice-first capsule use or Gaming Mode, while sharing the exact same single Vite React/TypeScript bundle (routed cleanly by window label / URL query `?view=capsule | mission-control | settings`).

---

## 2. System Tray Implementation Options

- **Options evaluated (`S1`):**
  1. **Rust-owned built-in Tauri 2 tray (`tauri` feature `"tray-icon"`, `TrayIconBuilder`, `MenuBuilder`, `MenuItemBuilder`, `CheckMenuItemBuilder`)** — runs inside the native `3.65 MB` Rust host process independently of any WebView renderer state.
  2. **Frontend JS `@tauri-apps/api/tray`** — requires granting tray creation/mutation permissions to a WebView and depends on the WebView staying unsuspended to build or update tray state.
- **Finding:** Option 1 (Rust-owned tray) guarantees the tray icon and context menu remain `100%` responsive even when the capsule WebView is hidden and suspended (`ICoreWebView2_3::TrySuspend`) or if a WebView renderer crashes.
- **Architectural consequence:** Implement the System Tray exclusively in Rust (`TrayIconBuilder::with_id("orbit-tray")`) with tooltip `"ORBIT Desktop Shell (Phase 0 — P0-07)"`, left-click toggling capsule visibility without stealing focus, and context menu items:
  - `Show Capsule`
  - `Hide Capsule`
  - `Open Mission Control`
  - `Settings`
  - `Gaming Mode` (check item synced with capsule switch and Settings)
  - `Start with Windows` (check item, **unchecked by default**, synced with `tauri-plugin-autostart` and Settings)
  - `Exit ORBIT` (sets explicit shutdown flag, unregisters hotkeys, closes IPC client, and exits cleanly).

---

## 3. Global Hotkey Options and Conflict Handling

- **Options evaluated (`S2`, `Part G`):**
  1. **`tauri-plugin-global-shortcut` (`v2.4.1`) managed from Rust** — wraps Win32 `RegisterHotKey` / `UnregisterHotKey` via `global-hotkey`, without installing a global `WH_KEYBOARD_LL` low-level hook.
  2. **Direct Win32 `RegisterHotKey` on a dedicated Win32 message window** — equivalent OS mechanism (`WM_HOTKEY`).
  3. **Low-level keyboard hook (`WH_KEYBOARD_LL`)** — rejected per `Part G` (*"Do not implement an uncontrolled low-level keyboard hook when the supported registered-hotkey API is sufficient"*) and `D-021` (Gaming Mode anti-cheat safety).
- **Finding (`S2`):** On Windows, `RegisterHotKey` fails atomically (returning an error rather than overwriting) when another process or the OS has already registered the same `(fsModifiers, vk)` pair. In `tauri-plugin-global-shortcut 2.4.1`, calling `app.global_shortcut().on_shortcut(shortcut, handler)` / `register(shortcut)` returns `Err(...)` on conflict.
- **Architectural consequence:**
  - Manage shortcut registration exclusively in Rust (`src-tauri`) rather than exposing `global-shortcut:allow-register` directly to untrusted WebView JS; Settings updates the shortcut via a validated Rust command (`update_global_shortcut`).
  - Default proposed shortcut: `Ctrl+Alt+O`.
  - **Conflict & safety guardrails:**
    - Explicitly block registering `Ctrl+Alt+Backspace` (reserved exclusively for the `.NET` Policy Broker Emergency Stop verified in `P0-09`) as well as single unmodified keys or reserved OS combos (`Alt+Tab`, `Ctrl+Alt+Delete`, `Win+L`).
    - On startup or reconfiguration, if registration returns `Err`, record structured conflict status (`Registered` vs `ConflictOrFailed` with human-readable error message) exposed to Settings and Mission Control without crashing or overwriting the existing owner's hotkey.
    - Before registering a replacement shortcut in Settings, unregister the prior ORBIT shortcut; if the new shortcut fails validation or registration, restore the previous valid shortcut or report clear conflict state.
    - Call `unregister_all()` during graceful `ShuttingDown`.

---

## 4. Single-Instance Behavior

- **Finding (`S3`):** `tauri-plugin-single-instance` (`v2.5.5`) must be registered as the **first** `.plugin(...)` on `tauri::Builder`. On Windows, it acquires a per-application named mutex + hidden Win32 IPC window derived from `tauri.conf.json` `identifier` (`com.faroukmessay.orbit.p007`). When a second executable launch occurs, the plugin forwards `(argv, cwd)` to the primary instance's callback and exits the second process before tray, global shortcut, or WebView initialization runs.
- **Architectural consequence:**
  - Primary instance inspects forwarded `argv`:
    - If `argv` contains `--mission-control`, opens/focuses the single `"mission-control"` window.
    - If `argv` contains `--settings`, opens/focuses the single `"settings"` window.
    - Otherwise (default second launch or `--show`), reveals the `"main"` capsule non-activating (`SWP_NOACTIVATE`) without creating a second tray icon, second WebView tree, or duplicate worker.
  - Increment a `second_instance_activations` counter in Rust state so automated tests can deterministically assert single-instance forwarding.

---

## 5. Startup Registration and Opt-In Behavior

- **Finding (`S4`):** `tauri-plugin-autostart` (`v2.7.0`) on Windows reads, writes, and deletes a value under `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`. This is strictly **current-user scoped**, requires **zero administrator/UAC elevation**, and supports optional CLI arguments (`Builder::new().args(["--autostart"])`).
- **Architectural consequence:**
  - **Off by default:** Neither setup nor launch ever calls `enable()`. At startup, Rust queries `app.autostart().is_enabled()` read-only to synchronize the Tray checkmark and Settings toggle.
  - Only explicit user action (Settings toggle or Tray `Start with Windows` item, routed through a validated Rust command `set_autostart_enabled(bool)`) calls `enable()` or `disable()`.
  - Passing `--autostart` in `.args(["--autostart"])` lets ORBIT distinguish OS login launches while `tauri-plugin-single-instance` guarantees duplicate login entries can never spawn two shells.
  - Verification test will check default `false`, test `enable()` (`is_enabled() == true` + `HKCU\...\Run` entry verified), test `disable()` (`is_enabled() == false` + registry value removed), and **leave autostart disabled (`false`)** at completion.

---

## 6. `WS_EX_NOACTIVATE` Implementation and Its Limitations

- **Finding (`S8`, `S9`, secondary WebView2 Win32 notes labeled accordingly):**
  - Win32 `WS_EX_NOACTIVATE` (`0x08000000`) prevents a top-level window from becoming the foreground window when clicked by the user or when other windows minimize/close.
  - Pairing `WS_EX_NOACTIVATE` with `WS_EX_TOOLWINDOW` (`0x00000080`) and clearing `WS_EX_APPWINDOW` (`0x00040000`) excludes the floating capsule from both the Windows taskbar and the `Alt+Tab` switcher (`S8`).
  - **Practical WebView2 limitation (secondary evidence + Win32 hierarchy rules; to be verified empirically in Milestone 3):**
    1. Tauri's `WebviewWindow::show()` can internally call activating window paths unless styled and shown carefully. Showing or repositioning the capsule from Rust should use Win32 `ShowWindow(hwnd, SW_SHOWNOACTIVATE)` and `SetWindowPos(hwnd, HWND_TOPMOST, ..., SWP_NOACTIVATE | ...)`.
    2. WebView2 creates child HWNDs (`Chrome_WidgetWin_0` / `Chrome_WidgetWin_1`) parented to the top-level Tauri `HWND`. When a user clicks inside the capsule, `WM_MOUSEACTIVATE` bubbles up to the top-level `HWND`, and Chromium may also attempt DOM `<button>` focus on `mousedown`.
- **Architectural consequence:**
  - Apply `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` (and strip `WS_EX_APPWINDOW`) to the `"main"` capsule `HWND` during `.setup()`.
  - Subclass the `"main"` `HWND` window procedure (`SetWindowLongPtrW(GWLP_WNDPROC)`) to return `MA_NOACTIVATE` (`3`) on `WM_MOUSEACTIVATE`.
  - In React capsule controls, call `e.preventDefault()` on `onMouseDown` so Chromium does not request native focus transfer when clicking capsule switches/buttons.
  - **Verification gate (`Part I1` / `O4`):** Log `GetForegroundWindow()` (`HWND` + `PID`) before and after clicking every capsule region (Orb, Waveform, House, Mic switch, Gaming Mode switch, Secondary controls, and outer transparent corners) while an external test window holds foreground focus.

---

## 7. Foreground Focus Preservation

- **Finding (`S8`, `S9`):** Distinct window roles require distinct focus policies:
  - **Non-activating interactions (must preserve external `GetForegroundWindow()`):** Global hotkey `Ctrl+Alt+O` show/hide, Tray `Show Capsule` / `Hide Capsule` / `Gaming Mode`, clicking capsule Orb, Waveform, Mic switch, Gaming Mode switch, Collapse/Expand, Close-to-tray (`×`), and dragging the capsule.
  - **Deliberately activating interactions (permitted to take foreground focus per `Part I1`):** Clicking the capsule House button (`Open Mission Control`), clicking Secondary Settings (`Open Settings`), or selecting `Open Mission Control` / `Settings` from the Tray. These open/focus normal decorated desktop windows (`"mission-control"` or `"settings"`), which lack `WS_EX_NOACTIVATE` so keyboard input works naturally (e.g., recording a custom global shortcut in Settings).

---

## 8. Window Z-Order, Dragging, Positioning, and Show/Hide Behavior

- **Finding (`S5`, `S9`, `docs/FINAL_UX_AND_VOICE_DESIGN.md`):**
  - Default capsule position: **top-center of the primary monitor** (`8` logical px below the monitor work-area top `rcWork.top`, matching `P0-06`).
  - **Dragging without activation:** Standard `WM_NCLBUTTONDOWN` (`HTCAPTION`) or Tauri `startDragging()` can interact unpredictably with `WS_EX_NOACTIVATE` or dynamic hit-testing. Implementing a lightweight Rust-driven non-activating drag (initiated by capsule `begin_capsule_drag`, tracking physical cursor delta via `GetCursorPos` and moving the window via `SetWindowPos(..., SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE)` until `VK_LBUTTON` releases) guarantees smooth DPI-exact movement with **zero focus stealing**.
  - **Persistence & bounds recovery:** Persist `{ x, y, monitor_width, monitor_height, dpi_scale }` in `%LOCALAPPDATA%\Orbit\P0-07\shell-settings.json`. On load, restore, or display change, verify the capsule rectangle intersects at least one active monitor's usable work area (`MonitorFromRect(..., MONITOR_DEFAULTTONEAREST)` → `GetMonitorInfoW` `rcWork`) and clamp `(x, y)` so the `220 × 68` pill can never land off-screen if a secondary monitor disappears or DPI/resolution changes. Settings provides a **Restore Default Position** action returning the capsule immediately to primary top-center.

---

## 9. Click-Through Transparent Areas and Interactive Hit Testing

- **Finding (`S5`, `S8`):**
  - The `"main"` host window is `260 × 100` logical px, while the visible capsule pill occupies `(20, 20, 220 × 68, R = 34)` (or `(79.7, 30.2, 48 × 48, R = 24)` when collapsed) plus the hover-revealed `60 × 16` secondary bar at `y = 2..18`. The outer `20 px` shadow margin (and the unused sides when collapsed) are visually transparent.
  - Using Win32 `SetWindowRgn` on a DirectComposition / WebView2 layered window forces 1-bit GDI clipping, destroying anti-aliased pill borders and soft ambient shadows.
  - Tauri 2's `WebviewWindow::set_ignore_cursor_events(true)` toggles Win32 `WS_EX_TRANSPARENT | WS_EX_LAYERED` cleanly while preserving full 8-bit alpha rendering. However, once `WS_EX_TRANSPARENT` is set, Windows routes mouse messages directly to underlying windows and **stops delivering `WM_MOUSEMOVE` to WebView2**, meaning pure React `onMouseEnter` cannot re-enable cursor events on its own.
- **Architectural consequence:**
  - Implement a **Rust analytic hit-test controller** (active **only** while `"main"` is in `RunningVisible` or `RunningCollapsed` and not actively dragging; **stopped at `0 Hz`** whenever hidden, suspended, or in Gaming Mode):
    - Polls `GetCursorPos` + `GetWindowRect` at `30 Hz` (`33 ms`); if the cursor is outside the `260 × 100` window bounding box, ensures `ignore_cursor_events == true` in `< 2 µs` without IPC.
    - When the cursor is inside the `260 × 100` box, converts `(cx, cy)` to window-local logical coordinates using the window's live DPI scale (`GetDpiForWindow(hwnd) / 96.0`) and evaluates the exact signed distance to:
      1. The active pill (`220 × 68, R = 34` when expanded; `48 × 48, R = 24` at `(103.7, 54.2)` when collapsed), **or**
      2. The secondary micro-bar zone (`60 × 18` above the pill when hovered/focused).
    - Calls `set_ignore_cursor_events(false)` inside the interactive silhouette and `set_ignore_cursor_events(true)` in the transparent outer margins.
  - **Verification gate (`Part I2` / `O4`):** Click an external underlying window directly through the capsule window's transparent top-left/bottom-right outer margin `(x + 6, y + 6)` and confirm the underlying window receives the click!

---

## 10. Fullscreen and Gaming Suppression

- **Finding (`S10`, `docs/FINAL_PERFORMANCE_AND_GAMING_MODE.md` §5):**
  - Win32 `SHQueryUserNotificationState` returns `QUNS_RUNNING_D3D_FULL_SCREEN` (`3`) for exclusive D3D fullscreen and `QUNS_BUSY` (`2`) / `QUNS_PRESENTATION_MODE` (`4`) for fullscreen/presentation states, **but** `QUNS_BUSY` is documented by Microsoft as a heuristic and does not always distinguish a maximized desktop app (`rcWork`) from a borderless fullscreen game (`rcMonitor`).
  - Combining deterministic foreground geometry (`GetForegroundWindow()` → skip desktop `Progman`/`WorkerW`/`Shell_TrayWnd` and ORBIT's own PID → `GetWindowRect(fg)` + `GetWindowLongPtrW(fg, GWL_STYLE)` compared against `MonitorFromWindow(fg, MONITOR_DEFAULTTONULL)` `MONITORINFO.rcMonitor` vs `rcWork`) with `SHQueryUserNotificationState` separates three distinct cases:
    1. **Maximized standard window:** Covers `rcWork` (leaves taskbar visible, or has `WS_MAXIMIZE | WS_CAPTION` within `rcWork` when taskbar is not covered) → **Do NOT suppress** capsule.
    2. **Borderless fullscreen window:** Non-desktop foreground window whose `RECT` covers `100%` of `rcMonitor` (`left <= rcMonitor.left && top <= rcMonitor.top && right >= rcMonitor.right && bottom >= rcMonitor.bottom`) on the capsule's monitor → **Suppress** capsule (`FullscreenSuppressed`), auto-restoring (`SW_SHOWNOACTIVATE`) when the user leaves fullscreen.
    3. **Exclusive D3D fullscreen:** `SHQueryUserNotificationState() == QUNS_RUNNING_D3D_FULL_SCREEN` → **Suppress** capsule. *(Note: On Windows 11 with DXGI Flip Model / Auto-HDR / Windowed Optimizations, many modern D3D11/D3D12 titles promote borderless windows rather than legacy exclusive fullscreen; we test borderless vs maximized deterministically and do **not** claim untested exclusive-fullscreen game coverage without running an actual exclusive-D3D title.)*
  - Importantly, fullscreen detection uses **passive user-mode Win32 queries only** (`1 Hz` while capsule is visible, `0 Hz` when hidden or manually in Gaming Mode) — **never** D3D/DXGI injection, hooks, or overlays that could trigger anti-cheat (`orbit-security-invariants.md`).

---

## 11. WebView2 Visibility and Memory Suspension

- **Finding (`S7`, `S13`):**
  - `ICoreWebView2_3::TrySuspend(handler)` (`webview2-com 0.39.1`, available on Edge WebView2 `159.0.4402.78`) asynchronously suspends a hidden WebView's script timers, animations, and backing memory optimizations.
  - **Mandatory API precondition (`S13`):** `ICoreWebView2Controller::put_IsVisible(FALSE)` **must** be set before calling `TrySuspend`; otherwise WebView2 immediately fails or returns `isSuccessful == FALSE`.
  - **Best-effort semantics (`S13`):** Microsoft documents that `TrySuspend` is best-effort (active indexedDB locks, audio, or pending navigations can cause `isSuccessful == FALSE`), and does not guarantee a fixed MB reduction across all `7` shared WebView2 browser/GPU/utility processes. Calling `ICoreWebView2_3::Resume()` + `put_IsVisible(TRUE)` synchronously wakes the WebView when shown again.
  - **Exact crate alignment verified in `Cargo.lock`:** `tauri 2.13.1` / `wry 0.58.3` already depends on `webview2-com 0.39.1` and `windows 0.62.2`. Using those exact crate versions inside `WebviewWindow::with_webview(|wv| ...)` avoids duplicate crate versions and guarantees layout-safe COM `Interface::cast::<ICoreWebView2_3>()`.
- **Architectural consequence:**
  - When the capsule hides (Tray `Hide`, capsule `×` Close, `Ctrl+Alt+O` toggle-off, or Gaming Mode ON):
    1. Frontend immediately stops `requestAnimationFrame` (`0` ticks/sec).
    2. Rust stops the `30 Hz` cursor hit-test timer (`0` ticks/sec).
    3. Rust hides the Win32 `HWND`, then invokes `with_webview` on the UI thread to call `controller.SetIsVisible(false)` followed by `webview3.TrySuspend(&handler)`, recording the actual `HRESULT`, `BOOL isSuccessful` callback value, and `webview3.IsSuspended()` postcondition in structured runtime telemetry (`WebViewSuspendOutcome`)!
  - When the capsule shows again:
    1. Rust calls `webview3.Resume()` + `controller.SetIsVisible(true)`, then shows the `HWND` with `SW_SHOWNOACTIVATE`, recording exact resume latency (`ms`).

---

## 12. Local .NET 10 IPC Architecture

- **Repository inspection finding (`Part D1`, `Part M`):**
  - Inspected the entire workspace (`STATUS.md`, `experiments/P0-05/`, `experiments/P0-06/`, `experiments/P0-09/`): **no product `.NET` Core or Policy Broker host exists yet** (`STATUS.md`: *"No product code exists"*). `experiments/P0-09/` contains an isolated Emergency Stop / UIA spike harness (`Orbit.P009.Contracts`, `Orbit.P009.Harness`) which is protected and out of scope (`Part A1`).
  - Therefore, per `Part M` (*"If it does not exist or is not yet approved for runtime integration, create a documented interface contract and a local test stub. Do not prematurely implement the whole Core"*), `P0-07` introduces a dedicated, clean `.NET 10` IPC contract + local test host stub under `experiments/P0-07/orbit-core-ipc-stub/`.
- **Transport & Security Design (`S11`, `S12`, `D-010`):**
  - **Pipe naming:** `\\.\pipe\Orbit.Core.P007.v1.<CurrentUserSid>` (scoped deterministically to the current Windows user SID).
  - **Explicit ACL & remote-client rejection (`S12`):** `.NET 10` server uses `NamedPipeServerStreamAcl.Create` with:
    - `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly` (enforces same-user connection boundary), **plus**
    - Explicit `PipeSecurity` granting `PipeAccessRights.ReadWrite` **only** to `WindowsIdentity.GetCurrent().User` (current user SID) and explicitly adding an `AccessControlType.Deny` rule for `WellKnownSidType.NetworkSid` (`S-1-5-2`, rejecting remote SMB/network pipe access equivalent to `PIPE_REJECT_REMOTE_CLIENTS`).
  - **Framing & limits:** 4-byte little-endian unsigned length prefix (`uint32`) followed by UTF-8 JSON envelope (`schema_version: "orbit.ipc.v1"`, `message_id`, `timestamp_utc_ms`, `kind: "intent" | "ack" | "rejection" | "status"`, `type`, `payload`). Strict maximum frame length **`65,536` bytes (`64 KiB`)** and bounded read/write timeouts (`2,000 ms`). Frames with `length == 0`, `length > 65536`, invalid UTF-8, wrong `schema_version`, or unknown fields fail closed immediately.
  - **Strict Authority Boundary (`Part A2`, `Part M3`):**
    - Permitted UI → Core user-intent types (`allowlist`): `Ping`, `GetCoreStatus`, `OpenMissionControl`, `SetGamingMode`, `SetCapsuleVisibility`, `VoiceInputRequested`.
    - Forbidden authoritative commands (`ApproveR3`, `ForceAuthorizeAction`, `BypassBroker`, `OverridePolicy`, capability-token minting, side-effect execution): **never implemented** in React or Rust, and explicitly **rejected** with ` AUTHORITY_VIOLATION_DENIED` by the `.NET 10` contract validator (verified by automated xUnit/unit tests!).
  - **Disconnection tolerance:** The Tauri shell starts and operates cleanly whether the `.NET 10` stub is offline, online, restarted, or disconnected mid-session, reporting honest live IPC connection state (`Disconnected — Core stub offline` vs `Connected to .NET 10 Core Stub`) in Settings and Mission Control.

---

## 13. Security Boundaries Between React, Rust, and .NET 10

| Layer | Trust Level | Permitted Responsibilities | Prohibited Responsibilities |
|---|---|---|---|
| **React / TypeScript WebView (`main`, `mission-control`, `settings`)** | Untrusted presentation surface | Render capsule/orb/waveform/Mission Control/Settings; send narrow typed UI intents via `invoke()` | Never authorize actions, never approve R3 (`D-006`), never access raw filesystem/shell/network, never register arbitrary global hooks, never claim disconnected voice/Guardian engines are active |
| **Tauri 2 Rust Host (`orbit-shell`)** | Local shell boundary (no execution/policy authority) | Single-instance lock, Tray, `RegisterHotKey` (`Ctrl+Alt+O`), Win32 `WS_EX_NOACTIVATE` & cursor hit-test, `TrySuspend`, local `shell-settings.json` persistence, Named Pipe client forwarding non-authoritative intents | Never mint Broker capability tokens, never override `Ctrl+Alt+Backspace` Emergency Stop, never elevate (`UAC`), never execute policy decisions |
| **`.NET 10` Core / Policy Broker (`orbit-core-ipc-stub` in P0-07; full Broker in Phase 1+)** | Authoritative policy & token boundary (Broker) | Validate pipe client SID/ACL & frame schema, reject authoritative/malformed UI payloads, preserve independent Broker Emergency Stop | Never trust UI state as proof of authorization |

- **Per-window Tauri v2 Capabilities (`S6`):**
  - Separate capability files (`capabilities/capsule.json`, `capabilities/mission-control.json`, `capabilities/settings.json`) grant each window label **only** the minimal core window/event permissions and typed Rust commands it needs—zero wildcards (`"*"`), zero `shell` plugin, zero `fs` plugin, zero `http` plugin, and strict CSP (`default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; connect-src ipc: http://ipc.localhost; object-src 'none'; base-uri 'none'; frame-ancestors 'none'`).

---

## 14. Error Recovery and Shutdown Behavior

- **Lifecycle State Machine (`Part H`):**
  `Stopped → Starting → RunningVisible ↔ RunningCollapsed ↔ RunningHidden → Suspending → Suspended → Resuming → RunningVisible | RunningCollapsed → ShuttingDown → Stopped` (with orthogonal flags `gaming_mode: bool`, `fullscreen_suppressed: bool`, and `ipc_state`).
- **Failure & Recovery Modes:**
  1. **Global hotkey conflict on startup:** Shell continues starting into `RunningVisible`, logs conflict, keeps Tray active, and surfaces actionable conflict banner in Settings & Mission Control.
  2. **Unexpected capsule window close (`Alt+F4` or `WM_CLOSE`):** `WindowEvent::CloseRequested` calls `api.prevent_close()` and transitions cleanly to `RunningHidden` → `Suspended` so ORBIT remains reachable from the Tray and `Ctrl+Alt+O`. If the WebView window were ever destroyed externally, Tray `Show Capsule` recreates the `"main"` window safely.
  3. **`.NET` Named Pipe unavailable / dropped:** Non-blocking reconnect backoff; zero UI freeze; honest `Disconnected` badge in Settings/Mission Control.
  4. **Graceful shutdown (`Exit ORBIT`):** Sets `shutting_down = true`, stops background hit-test/fullscreen/IPC threads via atomic cancellation + condition variable, calls `global_shortcut().unregister_all()`, closes secondary windows, removes tray icon, and exits with code `0` leaving **`0` orphaned `msedgewebview2.exe` processes**.

---

## 15. Testing Strategy and Risks

- **Automated + Scripted Live Desktop Verification (`Part O`):**
  1. **Unit & Contract Tests:** Rust unit tests (`cargo test`: lifecycle state machine transitions, shortcut conflict/forbidden-combo validator, monitor work-area bounds clamping, analytic pill/collapsed/secondary hit-test SDF, IPC frame codec) + `.NET 10` automated test suite (`dotnet test`: ACL creation, valid intent round-trip, oversized frame rejection, malformed JSON rejection, explicit rejection of `ApproveR3` / `ForceAuthorizeAction` / `BypassBroker` / `OverridePolicy`, disconnect/reconnect resilience).
  2. **Live Interactive Desktop Harness (`verify-p007-shell.ps1`):** Spawns a controlled external Win32 foreground reference window, launches the Release `orbit-shell.exe`, and programmatically verifies & logs:
     - Single tray icon / single-instance 2nd-launch forwarding (`0` duplicate processes),
     - `GetForegroundWindow()` (`HWND` + `PID`) **before and after** real mouse clicks on Orb, Waveform, House, Mic switch, Gaming switch, Collapse, Close-to-tray, and transparent outer corners (`(x+5, y+5)` verifying click-through delivery to the underlying window!),
     - `WS_EX_NOACTIVATE` and `WS_EX_TOOLWINDOW` style bitmask inspection on `"main"` (Alt+Tab exclusion),
     - Pre-registered hotkey conflict handling (external dummy window registers `Ctrl+Alt+O` first → `orbit-shell` detects conflict gracefully without crashing or stealing it; plus verification that `Ctrl+Alt+Backspace` remains completely free for Emergency Stop),
     - Borderless fullscreen vs maximized window suppression & auto-restore,
     - `Start with Windows` default `OFF` → `enable` (`HKCU\...\Run` verified) → `disable` (`HKCU\...\Run` verified absent at end!),
     - `ICoreWebView2_3::TrySuspend` actual `isSuccessful` & `IsSuspended` telemetry + resume latency,
     - Index-paired per-PID `PdhAddEnglishCounterW` process-tree CPU/RAM benchmarks (`visible idle`, `hidden idle`, `hidden after TrySuspend`, `Gaming Mode`, `Mission Control open/closed`, and `5-minute hidden soak`).
- **Key Risks & `UNVERIFIED` Items Flagged for Empirical Milestone Testing:**
  - **`UV-01` (`UNVERIFIED` until Milestone 3):** Whether clicking inside WebView2 child `Chrome_WidgetWin_1` on Edge `159.0.4402.78` ever bypasses top-level `WS_EX_NOACTIVATE` + `WM_MOUSEACTIVATE -> MA_NOACTIVATE`. *Experiment:* Milestone 3 real mouse-click test recording `GetForegroundWindow()` before/after every control click.
  - **`UV-02` (`UNVERIFIED` until Milestone 5):** Exact `BOOL isSuccessful` outcome and Private Working Set delta of `ICoreWebView2_3::TrySuspend()` on a frameless transparent Tauri 2 window on Windows 11 `26H2`. *Experiment:* Milestone 5 telemetry + Milestone 8 index-paired PDH measurements.
  - **`UV-03` (`NOT AVAILABLE` on single-display hardware unless second display attached):** Physical multi-monitor unplugging; bounds-clamping logic is unit-tested against synthetic disconnected monitor coordinates and marked accurately in `RESULT.md`.

---

## 16. Architecture Decision Summary for P0-07

1. **Workspace Layout (respecting `AGENTS.md` Hard Rule 2 — Phase 0 code lives in `experiments/`):**
   - `experiments/P0-07/orbit-shell/` — Tauri 2 (`v2.13.1`) + React 19 + TypeScript persistent desktop shell (`orbit-shell.exe`), reusing the approved `220 × 68` (`260 × 100` host window) capsule renderer, motion engine, and 4 procedural orb shaders from `P0-06` commit `11fecb0`.
   - `experiments/P0-07/orbit-core-ipc-stub/` — `.NET 10` (`net10.0-windows`, zero NuGet dependencies, `Nullable=enable`, `TreatWarningsAsErrors=true`) versioned Named Pipe contract library, ACL-hardened local test host stub, and automated contract/security test runner.
2. **Plugin & Crate Selection (Minimal Footprint):**
   - Built-in `tauri` `"tray-icon"` + `"image-png"` (Rust-owned system tray),
   - `tauri-plugin-single-instance = "2.5.5"`,
   - `tauri-plugin-global-shortcut = "2.4.1"`,
   - `tauri-plugin-autostart = "2.7.0"`,
   - `webview2-com = "0.39.1"` and `windows = "0.62.2"` (already present in `Cargo.lock` via `tauri`/`wry`, adding **zero** extra transitive runtime crates!).
3. **Strict Honesty & Safety Boundary:**
   - Every visible control performs a real shell action or displays an explicit `"Voice engine not connected yet (P0-07 shell only)"` status without accessing microphone, wake-word, ASR, TTS, AI, or automation APIs.
   - Policy Broker authority (`D-006`, `orbit-security-invariants.md`) and Emergency Stop independence (`Ctrl+Alt+Backspace`) remain `100%` intact.
