# ORBIT P0-06 — Evidence-Based Architecture Recommendation for `D-007`

**Decision ID:** `D-007` *(Desktop Shell Technology: Native WPF Capsule + WebView2 Mission Control vs. Tauri 2 + React + TypeScript Shell)*
**Current Governance Status:** **`PROPOSED` (OPEN — Not Approved; Awaits Owner Decision)**
**Primary Evidence:** [RESULT.md](RESULT.md) · [benchmarks/comparison.md](benchmarks/comparison.md) · [benchmarks/raw-results.json](benchmarks/raw-results.json)

---

## 1. Recommendation Outcome

- **Recommended Option:** **Recommend Tauri 2 (`Tauri 2 + React + TypeScript` unified UI shell for the Floating Capsule and on-demand Mission Control, communicating over local authenticated IPC with the `.NET 10` Policy Broker, Mission Core, and Workers)** — i.e., **retain the owner's baseline architecture and do NOT adopt `D-007`'s proposal to replace the Tauri 2 capsule with a default hardware-rendered WPF process**, *subject to one mandatory `P0-07` lifecycle requirement*: **suspend or destroy the capsule WebView (`ICoreWebView2_3::TrySuspend()` or WebView teardown leaving the `3.65 MB` Rust host resident) whenever the capsule is hidden for Gaming Mode (`PERF-10`) or sleep/no-wake idle (`PERF-09`)**.
- **Documented Conditional Fallback:** If the owner decides against maintaining a minimal Rust/Cargo host crate (`~270 LOC`), **Native WPF on .NET 10 is viable ONLY if explicitly locked to CPU software rasterization (`RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`)** for the `420 × 170` capsule—never in default WPF hardware D3D9 mode, which consumes `348.7–414.5 MB` Private Working Set (`166%–230%` of ORBIT's whole-system `PERF-08`/`PERF-09` hard gates) on Intel 12th-Gen+ GPUs.
- **Confidence Level:** **Medium-High** *(high confidence in the measured hardware-rendered reversal on Intel 12th-Gen+ Windows 11; medium confidence on hidden/Gaming Mode target margins until WebView2 suspend/teardown or standalone `WPF SoftwareOnly` is measured in `P0-07`)*.

> **Governance Invariant:** Per `AGENTS.md` Hard Rule 8 and P0-06 §1/§16, **`D-007` remains `PROPOSED`**. No project architecture document or decision log has been altered.

---

## 2. Summary of Decisive Measured Evidence

`D-007` was originally proposed on indirect third-party estimates assuming a plain WPF capsule would consume `~30–50 MB` RAM while Tauri 2 + WebView2 would consume `~100–180 MB`. Direct `ABAB` Release measurements on the target machine (`i5-12450H`, Intel UHD + RTX 4060, Windows 11 `26H2`, `125%` DPI) demonstrated the opposite for standard hardware-accelerated builds:

1. **Resident Memory (`PERF-08` `150 MB` target / `250 MB` gate):**
   - **Tauri 2 (`7` processes):** **`105.92 MB`** Private Working Set at `10 s` static rest and **`97.30 MB` (5 min) / `97.55 MB` (10 min)** during the idle soak (`38.9%` of the `250 MB` `PERF-08` gate; Rust host process itself is **`3.65 MB`**). *Caveat:* One fresh launch (`Listening`) briefly spawned `4` transient WebView2 utility workers (`11` procs, `215.49 MB` Private WS) before settling back to `7` procs (`117.85–119.66 MB` in `Thinking`/`Speaking`).
   - **Native WPF (`.NET 10`, `1` process, Default Hardware Mode):** **`348.72 MB`** Private Working Set at `10 s` static rest and **`414.54 MB` (5 min) / `414.65 MB` (10 min)** during the idle soak (**`317.24 MB` higher than Tauri 2**, exceeding ORBIT's entire `250 MB` `PERF-08` hard gate by `165.8%` in the shell alone).
   - **Root Cause Proven:** Intel 12th-Gen+ GPUs lack native hardware D3D9 drivers; WPF's Direct3D 9Ex renderer loads Intel's `igd9trinity64.dll` D3D9-on-12 translation stack (`322.03 MB` WDDM shared GPU memory), whereas WebView2 uses native Direct3D 11 (`24.96–41.14 MB` shared GPU memory).
2. **Startup & Show/Hide Responsiveness (`PERF-01` `300 ms` target / `500 ms` gate):**
   - **Tauri 2** launched faster end-to-end (`562.0 ms` vs `616.0 ms` p50, `-54.0 ms`), showed slightly faster (`25.00 ms` vs `28.69 ms` p50), and hid faster (`9.80 ms` vs `17.09 ms` p50).
   - **WPF** morphed faster synchronously inside an already-visible window (`3.18 ms` vs `16.60 ms` collapse trigger p50), though `16.60 ms` is a single `60 Hz` VSync frame and visually instantaneous.
3. **CPU, GPU & Gaming Safety (`PERF-08` / `PERF-10`):**
   - Both candidates detached their frame loops completely (`0` ticks/sec when hidden or in static rest `> 15 s`), kept the discrete **NVIDIA RTX 4060 GPU at `0.00 MB` dedicated VRAM** (all rendering on `phys_0` iGPU), and consumed near-zero 5-minute idle CPU (**WPF `0.000%`** vs **Tauri `0.026%`**).
   - During active `60 fps` voice animation (`Speaking`/`Thinking`), **Tauri 2 used `33%–36%` less iGPU (`9.23%` vs `13.81%–14.47%`)** and tighter frame-interval p95 (`17.00 ms` vs `17.77 ms`) at slightly lower mean CPU (`3.12%–3.35%` vs `3.36%–3.51%`).

---

## 3. Fourteen-Dimension Engineering Trade-Off Analysis

| # | Dimension | Assessment (WPF vs Tauri 2) |
|---|---|---|
| 1 | **Footprint (RAM & Disk)** | **RAM favors Tauri 2 out of the box** (`97.3 MB` vs `414.5 MB` 5m Private WS; WPF needs `SoftwareOnly` to reach `~30–45 MB`). **Disk delta favors WPF** if `.NET 10 Desktop` is already installed (`0.26 MB` vs `4.17 MB`), though `4.17 MB` is negligible. |
| 2 | **Startup** | **Tauri 2 wins warm end-to-end launch** (`562 ms` vs `616 ms` p50); post-reboot cold start remains `Unknown` (`NOT MEASURED`). |
| 3 | **Windows Integration** | **WPF has direct in-process `.NET` P/Invoke / `CsWin32` parity** with the Broker/Core; Tauri 2 requires small Rust `windows-sys` / `tao` wrappers (`~30–80 LOC`) for custom Win32 styles like `WS_EX_NOACTIVATE` in `P0-07`. |
| 4 | **Window Management** | Both support frameless, always-on-top, non-taskbar, programmatic positioning, show/hide, and drag cleanly (`PASS` in both). |
| 5 | **Transparency & Frost** | **Tied.** Both achieve clean per-pixel transparency with **Simulated Frost**, and both hit the exact same Windows 11 DWM full-`HWND` rectangular bleed with native Acrylic/Mica. |
| 6 | **Animation** | **Tied on fidelity (`0.000 px` parity, `59.9 fps` p50); slight Tauri 2 edge on GPU efficiency & `dt` p95** (`9.2%` iGPU / `17.0 ms` p95 vs `13.8%` iGPU / `17.8 ms` p95). |
| 7 | **UI Design Freedom** | **Strong Tauri 2 advantage.** Rich cards, micro-typography, SVG icons, Copy/Guide cards, R2/R3 approval drawers, and CSS/Canvas shaders are dramatically faster to iterate in React/TS/CSS than custom `DrawingContext` / XAML templates. |
| 8 | **Accessibility** | Both pass keyboard traversal, high-contrast focus rings, `Alt+Arrow` drag alternatives, and reduced-motion rules. Web ARIA (`role="switch"`, live regions) in React is more familiar to web engineers than WPF `AutomationPeer`s. |
| 9 | **Developer Workflow** | **Strong Tauri 2 advantage for this owner.** Vite HMR (`< 200 ms`) + TypeScript + React matches the owner's daily stack, vs XAML/C# rebuild cycles and low-level `DrawingContext` vector math. |
| 10 | **Build Reliability** | **WPF builds faster cleanly** (`~2–4 s` `dotnet build` vs `3m 22s` cold Cargo `--release`, `~5–10 s` incremental Rust / `159 ms` Vite). Both produced `0` warnings and `0` errors with pinned lockfiles. |
| 11 | **Packaging & Distribution** | Both rely on Windows 11 preinstalled Edge WebView2 (since Mission Control uses React/WebView2 even under `D-007`) plus `.NET 10` for Core/Broker. Choosing WPF eliminates only the `4.17 MB` Tauri host binary, not WebView2 itself. |
| 12 | **Security Boundary** | In ORBIT, **the UI shell never authorizes side effects** (`orbit-security-invariants.md`). WPF reduces language runtimes (`C#` only for capsule), whereas Tauri 2 isolates UI rendering in a sandboxed Chromium renderer with strict CSP and capability-gated IPC, and keeps Emergency Stop (`WH_KEYBOARD_LL` / hotkey) in the separate `.NET 10` Broker/Guardian where WebView hangs cannot block it (`P0-09 Suite D`). |
| 13 | **Reliability & Lifecycle** | **Slight WPF process-simplicity advantage** (`1` OS process vs `7` WebView2 processes, `11` transient peak in `Listening`), though Tauri 2 passed `20/20` stress cycles, `3/3` reopens, and `3/3` `Stop-Process -Force` parent kills with **`0` orphaned child processes**. |
| 14 | **Long-Term Maintainability** | **Tauri 2 unifies `100%` of ORBIT's UI in React + TypeScript** (one component library, one token file, one accessibility model across Capsule and Mission Control), whereas `D-007` splits UI engineering across **two different UI frameworks** (WPF XAML/`DrawingContext` for Capsule + React/TS/WebView2 for Mission Control). |

---

## 4. Whole-ORBIT Architecture Fit

1. **Integration with `.NET 10` Policy Broker & Mission Core:**
   - ORBIT's multi-process security architecture already places the **UI Shell in a separate untrusted OS process** communicating over versioned, schema-validated Named Pipe / local IPC messages with the `.NET 10` Policy Broker and Mission Core (verified in `P0-09 Suite D`, where freezing `DummyShell` had zero effect on `< 3 ms` Broker emergency stop).
   - Because the Capsule ↔ Core/Broker boundary is **already an out-of-process IPC contract**, making the UI shell Tauri 2 + React/TS adds zero extra IPC hops for normal voice state updates (`Idle` / `Listening` / `Thinking` / `Speaking` / R2-R3 approval cards): either the thin Rust host (`~270 LOC`) forwards Named Pipe frames to the frontend or connects directly over a local Broker-authenticated pipe.
2. **Polyglot Cost (`C# + Rust + TypeScript`) vs Split-UI Cost (`C# + WPF/XAML + TypeScript/React`):**
   - Under `D-007`, ORBIT *still* ships TypeScript + React + WebView2 for Mission Control, *plus* WPF/XAML/`DrawingContext` for the Capsule (`2` UI frameworks).
   - Under Tauri 2, ORBIT has **one UI framework (`React + TypeScript`)** and a tiny, rarely changed Rust window-host layer (`src-tauri/src/lib.rs`), while all business logic, audio/ASR (`P0-05`), Policy Broker, and UIA/Win32 automation (`P0-09`) remain `100%` in **C# / .NET 10**.
3. **Alignment with Owner's Skills:**
   - The owner's background is **React, TypeScript, Flutter, and Kotlin**. Maintaining custom `60 fps` capsule animations, R2/R3 approval drawers, Guide Mode overlays, and Mission Control in one React + TypeScript codebase maximizes owner velocity and code auditability.
4. **Resident Capsule vs Tight `PERF-09` (`100 MB`) / `PERF-10` (`120 MB`) Targets:**
   - While Tauri 2's live `97.3 MB` 5-minute idle footprint passes the `PERF-08` (`250 MB`), `PERF-09` (`180 MB`), and `PERF-10` (`180 MB`) **hard gates**, keeping a live `~97–105 MB` WebView2 tree open when hidden leaves almost no room under the `100 MB` (`PERF-09`) and `120 MB` (`PERF-10`) **stretch targets** once `.NET` Broker (`~25–35 MB`) is added.
   - Fortunately, `raw-results.json` proved that **`orbit-tauri-poc.exe` itself uses only `3.65 MB` Private Working Set**! Therefore, in **`P0-07`**, suspending (`TrySuspend()`) or destroying the hidden capsule WebView during Gaming Mode / sleep—and resuming or recreating it on wake/PTT—can collapse hidden shell RAM from `~105 MB` toward `~5–15 MB` while keeping Mission Control lazy-loaded on demand.

---

## 5. Risks, Unknowns & What Evidence Would Reverse This Recommendation

### Remaining Risks & Unknowns
- **Cold-boot WebView2 startup (`Unknown` / `NOT MEASURED`):** First post-reboot launch before `msedgewebview2.exe` pages are in the Windows standby list was not measured (script provided: `benchmarks/scripts/run-cold-start.ps1`).
- **Transient WebView2 sub-process spikes:** Observed once during `Listening` (`7 → 11` processes, `215.49 MB` Private WS) before settling back to `7` processes (`97.3–119.7 MB`).
- **WebView2 `TrySuspend()` / lazy-recreate wakeup latency (`Unknown` until `P0-07`):** Must stay inside `PERF-01` (`300 ms` target / `500 ms` gate) if WebView suspension is used for Gaming Mode.

### What Would Reverse This Recommendation Toward WPF (`.NET 10`)
This recommendation should switch to **Native WPF on .NET 10 (with mandatory `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`)** if **any** of the following occur:
1. **`P0-07` Lifecycle Finding:** WebView2 cannot be suspended/trimmed below `~40 MB` when hidden for Gaming Mode without pushing wake-to-visible latency (`PERF-01`) above `300–500 ms`, **AND** a standalone `WPF SoftwareOnly` capsule benchmark confirms `≤ 45 MB` Private Working Set with `≤ 4%` active `60 fps` CPU on this machine.
2. **Post-Reboot Cold Start Finding:** Owner runs `run-cold-start.ps1` after reboot and Tauri 2 / WebView2 cold launch is unacceptably slow compared to `.NET 10` WPF.
3. **Owner Toolchain Preference:** The owner prefers eliminating Rust/Cargo entirely so every desktop process (Shell, Broker, Core, Workers) builds exclusively with `dotnet build`.

---

## 6. Recommended Next Phase 0 Step (Do Not Start Without Approval)

1. **Owner Decision on `D-007`** (confirm Tauri 2 + React/TS baseline, request a short follow-up `WPF SoftwareOnly` vs `Tauri WebView2 Suspend` micro-test in `P0-07`, or choose WPF `SoftwareOnly`), alongside reviewing the backed-up `P0-09` physical `M1/M2` artifacts discovered prior to Gate A.
2. **Next Dependent Shell/UX Spike — `P0-07` (Tray Residency, Global Hotkey, `WS_EX_NOACTIVATE` Focus Preservation & Hidden/Gaming-Mode Memory Lifecycle):** Validates that waking/showing the capsule never steals foreground focus from the active app and measures hidden/Gaming-Mode RAM recovery.
3. **Gate `G0` Reminder:** Per `FINAL_PHASED_ROADMAP.md`, Gate `G0` still requires the remaining approved Phase 0 core spikes (`P0-02`, `P0-03`, `P0-04`, `P0-07`, `P0-08`, `P0-09` closure, etc.), confirmed `D-004` and `D-007`, a Phase 1 execution plan, and explicit owner approval before any product code is written.
