# ORBIT P0-06 — WPF vs Tauri 2 Desktop Shell Comparison (`RESULT.md`)

**Spike ID:** `P0-06`
**Decision Informed:** `D-007` *(Desktop Shell Technology — remains **`PROPOSED`** pending owner decision)*
**Date Executed:** `2026-12-30`
**Overall Spike Execution Status:** **`PASS`** *(post-reboot cold start and multi-scale display switching recorded as **`NOT MEASURED`** per safety rules)*

> **Evidence Classification Key:** Claims below explicitly distinguish **Measured** (instrumented QPC/Stopwatch/PDH/pixel data), **Observed** (qualitative visual/interaction behavior), **Inferred** (architectural deduction from measurements), and **Unknown** (not tested in P0-06). Only allowed statuses (**`PASS`**, **`FAIL`**, **`PARTIAL`**, **`NOT RUN`**, **`NOT MEASURED`**) are used.

---

## 1. Objective, Scope & Hard Boundaries

- **Objective:** Build ORBIT's floating desktop capsule (`360 × 110` logical px inside a `420 × 170` logical px frameless transparent always-on-top window) twice from the same visual reference (`assets/UI.webp`) and deterministic `60 Hz` voice-envelope tracks (`experiments/P0-06/motion/voice-envelope.json`), verify visual and motion parity, benchmark both under identical `ABAB` Release conditions on the target Windows 11 machine, and provide raw evidence for **`D-007`**.
  - **Candidate A:** `experiments/P0-06/orbit-tauri-poc/` — **Tauri 2 (`v2.13.1`) + React 19 + TypeScript + HTML5 2D Canvas**
  - **Candidate B:** `experiments/P0-06/orbit-wpf-poc/` — **Native WPF on .NET 10 (`net10.0-windows`, `DrawingContext` + `WriteableBitmap`, zero NuGet packages)**
- **Strict Isolation Verified (`PASS`):**
  - Zero microphone capture, wake word, VAD, ASR, TTS, Policy Broker, Mission Core, desktop automation, input injection, global hooks, real Gaming Mode detection, tray icon, network/cloud calls, or installer bundling.
  - All UI controls mutate local mock state only; all voice motion replays `voice-envelope.json`.
  - `experiments/P0-05/` and `experiments/P0-09/` remain `100%` untouched (`git diff main -- experiments/P0-05 experiments/P0-09` is empty).

---

## 2. Repository, Branch & Commit Lineage

| Item | Value |
|---|---|
| Repository | `https://github.com/Farouk-MY/ORBIT.git` |
| Base branch & commit | `main` @ `dddf64395504f03d14010946f6646e9a1bf5a354` |
| Feature branch | `feat/p0-06-wpf-tauri-comparison` |
| Commit 1 (Tauri scaffold) | `ef2388c` — `chore(p0-06): add Tauri 2 React TypeScript scaffold` |
| Commit 2 (Tauri capsule + shared spec/motion) | `b64e412` — `feat(p0-06): implement reference capsule in Tauri` |
| Commit 3 (WPF .NET 10 capsule) | `4fee4b7` — `feat(p0-06): add equivalent WPF capsule prototype` |
| Commit 4 (Visual parity & benchmark evidence) | `62057c5` — `test(p0-06): add visual parity and performance evidence` |
| Commit 5 (Documentation & `D-007` recommendation) | Recorded by this commit (`docs(p0-06): document comparison and D-007 recommendation`) |

---

## 3. Machine Environment & Verified Toolchain Versions

Sanitized machine metadata: [machine.json](benchmarks/machine.json).

| Component | Measured / Verified Value |
|---|---|
| OS | Windows 11 Pro `26H2` (Build `26300.10253`, 64-bit, German OS counter locale) |
| CPU | 12th Gen Intel Core i5-12450H (`8` physical cores, `12` logical processors) |
| RAM | `31.71 GiB` usable (`34,046,554,112` bytes) |
| GPUs | `phys_0`: Intel UHD Graphics (`31.0.101.5592`) · `phys_1`: NVIDIA GeForce RTX 4060 Laptop GPU (`32.0.16.2147`) |
| Display | `1920 × 1080` primary monitor at `125%` scale (`120 DPI`); power plan `Balanced` (`AC` plugged in) |
| .NET SDK / Runtime | `.NET SDK 10.0.405` (`Microsoft.NETCore.App` / `Microsoft.WindowsDesktop.App 10.0.16`), `0` NuGet packages |
| Rust & MSVC | `rustc 1.101.0 (4fe83d837 2026-12-22)`, `cargo 1.101.0` (`stable-x86_64-pc-windows-msvc`), VS Build Tools 2026 (`MSVC 14.51.36231`), Windows SDK `10.0.26100.0` |
| Tauri / WebView2 | `tauri v2.13.1`, `tauri-runtime-wry v2.14.0`, `wry v0.58.3`, `tao v0.38.1`, `webview2-com v0.39.1`, `window-vibrancy v0.8.1`, Edge WebView2 Runtime `159.0.4402.78` |
| Frontend / Node | `node v24.18.0`, `npm 11.6.2`, `react 19.1.0`, `react-dom 19.1.0`, `typescript ~6.0.3`, `vite 8.4.6`, `@tauri-apps/api 2.10.1`, `@tauri-apps/cli 2.10.1` |

---

## 4. `ui-ux-pro-max` Skill Audit & Application

- **Discovery:** Found globally at `%USERPROFILE%\.agents\skills\ui-ux-pro-max\SKILL.md`. Audited bundled `scripts/search.py` and `scripts/core.py` read-only (confirmed pure Python stdlib local CSV BM25 search, zero network/system writes). Executed 9 targeted stack/domain queries (`--stack react`, `--stack wpf`, `--domain style`, `--domain ux`, `--domain icons`); raw outputs archived in [ui_ux_pro_max_queries.txt](results/ui_ux_pro_max_queries.txt).
- **Adopted Guidance:**
  - *React (`--stack react`) & Canvas performance:* Drive `60 fps` voice animation via `useRef` + `requestAnimationFrame` + HTML5 2D Canvas, never `useState` per frame; never animate CSS `backdrop-filter`, `filter`, `box-shadow`, or layout `width`/`height`.
  - *WPF (`--stack wpf`):* Custom `FrameworkElement.OnRender(DrawingContext)` with pre-frozen `Brush`/`Pen`/`BitmapSource` resources (`Freeze()`), zero `DropShadowEffect`/`BlurEffect`, and `PerMonitorV2` DPI awareness in `app.manifest`.
  - *WCAG 2.2 Accessibility (`--domain ux`, `--domain icons`):* Semantic `role="switch"` / `ToggleButton` with `aria-checked`, high-contrast `#7DD3FC` keyboard focus ring (`≥ 4.8:1`), auto-reveal secondary toolbar on focus so focus is never obscured, `Alt+Arrow` keyboard window movement (`16 logical px` step) as a non-pointer drag alternative, `prefers-reduced-motion` / `ClientAreaAnimation` support, and `< 3 Hz` flash safety (`0 Hz` flashing).
- **Rejected Guidance (and Why):**
  - *Design-system generator (`--design-system` / `--persist`):* Rejected per Section 6 because `assets/UI.webp` already defines ORBIT's exact visual identity, palette, and layout.
  - *Mobile app rules (`44pt`/`48dp` mobile touch minimums, safe-area notches, bottom navigation bars):* Rejected where they would distort `UI.webp`'s exact `16.1–16.9 px` visual switches (hit boxes were expanded invisibly to `42 × 21.5` logical px with zero overlap while keeping exact `UI.webp` visual proportions).

---

## 5. Visual Reference Verification & Shared Design Specification

- **Reference Asset (`PASS`):** `assets/UI.webp` verified (`2048 × 1228`, `35,326` bytes, SHA-256 `2a7642b92e84db95e439059c2902a749d8bdaba5b3edb1bb0fde08b7fa15b20d`) and copied byte-identically to [reference/UI.webp](reference/UI.webp).
- **Shared Spec:** [reference/UI_DESIGN_SPEC.md](reference/UI_DESIGN_SPEC.md) locks all coordinates in logical DIPs inside an identical `420 × 170` host window (capsule at `(30, 30)`, `360 × 110`, `R = 55`; dark plum core `(96.3, 14.1, 167.5 × 82.2)`; metallic chrome bezel `(105.9, 24.3, Ø 62)`; living sphere `Ø 56.9` at `(136.9, 55.3)`; 7 round-capped bars `w = 2.5` centered on `y = 55.2` with rest heights `[5.3, 13.1, 26.1, 36.3, 14.5, 29.2, 14.5]`; left house icon `(31.6, 37.6, 39.4 × 37.5)` with cut-out pill slot; upper outline mic switch ON and lower filled white gaming switch OFF).

---

## 6. Implementation Summary & Windows Desktop Behavior Matrix

### 6.1 Candidate A — Tauri 2 + React + TypeScript (`orbit-tauri-poc`)
- **Hardening applied:** Removed template `greet` command and uninstalled `@tauri-apps/plugin-opener` from `package.json`, `Cargo.toml`, and `capabilities/default.json`; restricted permissions strictly to `9` `core:window:allow-*` window operations; enforced restrictive CSP (`default-src 'self'; connect-src ipc: http://ipc.localhost; object-src 'none'`); locked `write_host_report` and `save_screenshot_png` to CLI paths passed at process launch so frontend JS can never choose arbitrary filesystem paths.
- **Renderer:** `src/capsuleMotionEngine.ts` + `src/capsuleCanvasRenderer.ts` render the capsule, 4-layer ambient shadow, simulated frost + procedural noise grain, dark plum core, `256 × 256` 4-lobe brushed chrome bezel, `128 × 128` Catmull-Rom liquid-wave iridescent orb shader, radial glows, clipped ripples, and 7 waveform bars onto a single HiDPI `<canvas>`, overlaid by transparent semantic `<button>` / `role="switch"` hit targets.

### 6.2 Candidate B — Native WPF on .NET 10 (`orbit-wpf-poc`)
- **Architecture:** `Orbit.P006.Wpf.csproj` (`net10.0-windows`, `Nullable=enable`, `TreatWarningsAsErrors=true`, `0` NuGet dependencies) with `app.manifest` (`PerMonitorV2`).
- **Renderer:** `CapsuleCanvasElement.cs` overrides `OnRender(DrawingContext)` using pre-frozen static `LinearGradientBrush`, `RadialGradientBrush`, `ImageBrush` (`64 × 64` frost grain), `256 × 256` frozen `Pbgra32` chrome bezel `BitmapSource`, and a `128 × 128` `WriteableBitmap` evaluating the exact same analytic Catmull-Rom liquid-wave sphere equations as TypeScript. `CompositionTarget.Rendering` attaches dynamically only when `GetTargetFps() > 0` and detaches completely (`0` ticks/sec) when hidden or after `15 s` of static rest.

### 6.3 Windows Behavior Classification (Section 10 Requirement)

| Windows Desktop Behavior | Native WPF (.NET 10) | Tauri 2 (React + TS + WebView2) | Notes |
|---|---|---|---|
| Frameless window (`WindowStyle=None` / `decorations: false`) | **Implemented** | **Implemented** | Clean in both |
| Per-pixel transparent outer margin (`R = 55` pill silhouette) | **Implemented** | **Implemented** | WPF `AllowsTransparency`; Tauri `transparent: true` + `shadow: false` |
| Always-on-top (`Topmost` / `alwaysOnTop`) | **Implemented** | **Implemented** | Clean in both |
| Taskbar exclusion (`ShowInTaskbar=False` / `skipTaskbar: true`) | **Implemented** | **Implemented** | Clean in both |
| Pointer drag + `Alt+Arrow` keyboard drag | **Implemented** | **Implemented** | `DragMove()` vs `startDragging()` + `setPosition()` |
| Show / Hide + `0`-tick frame-loop detachment | **Implemented** | **Implemented** | Verified `0` ticks in `--bench` |
| Collapse (`360×110` → `Ø 76` orb) / Expand (`280 ms` morph) | **Implemented** | **Implemented** | Smooth in both (`3.2 ms` vs `16.6 ms` trigger latency) |
| Native pill-clipped OS desktop blur (Acrylic / Mica) | **Not supported** *(bleeds full `HWND` rect)* | **Not supported** *(bleeds full `HWND` rect; CSS `backdrop-filter` does not blur OS desktop)* | Windows 11 DWM limitation across both stacks (§10) |
| `PerMonitorV2` crisp rendering at `125%` (`120 DPI`) | **Implemented** | **Implemented** | Multi-monitor live drag across mixed DPIs **NOT MEASURED** (single `125%` display) |
| Non-activating overlay (`WS_EX_NOACTIVATE`) & tray/global hotkey lifecycle | **Deferred to P0-07** *(Needs Win32 `WindowInteropHelper` workaround)* | **Deferred to P0-07** *(Needs native Rust Win32 `HWND` style workaround)* | Out of P0-06 scope per Section 1 & Section 8 |

---

## 7. Build, Smoke & Motion Parity Results

- **Tauri 2 Build (`PASS`):** `tsc && vite build` succeeded in `159 ms` (`0` errors); `tauri build --no-bundle` succeeded in `3m 22s` (`0` warnings, `0` errors; log: [tauri_build.log](results/tauri_build.log)).
- **WPF .NET 10 Build (`PASS`):** `dotnet build -c Debug` and `dotnet build -c Release --no-restore` succeeded with `0` warnings and `0` errors (`TreatWarningsAsErrors=true`; log: [wpf_build.log](results/wpf_build.log)).
- **Final Motion Constants & Deterministic Numerical Parity (`PASS`):**
  - Both engines consume [voice-envelope.json](motion/voice-envelope.json) (`seed = 20261230`, `60 Hz`, `960` samples/track, attack `τ = 40 ms`, release `τ = 180 ms`) using the exact equations in [UI_DESIGN_SPEC.md](reference/UI_DESIGN_SPEC.md) §4.
  - Across all `8` fixed benchmark snapshots (`Idle t=0`, `Idle t=1.0s`, `Listening t=0.5s`, `Listening t=2.5s`, `Thinking t=0.6s`, `Speaking t=1.5s`, `Speaking t=4.0s`, `Error t=0.4s`), **maximum bar-height difference between WPF and Tauri is `0.000 logical px`** (requirement: `≤ ±0.5 px`), **maximum orb-scale difference is `0.0000`**, and **maximum wave-spline anchor difference is `0.0000`** ([visual_parity_metrics.json](results/visual_parity_metrics.json)).
  - Synchronized 4-frame motion strips (Tauri top row, WPF bottom row):
    - `Listening`: [parity_strip_listening.png](screenshots/parity_strip_listening.png)
    - `Thinking`: [parity_strip_thinking.png](screenshots/parity_strip_thinking.png)
    - `Speaking`: [parity_strip_speaking.png](screenshots/parity_strip_speaking.png)

---

## 8. Visual Parity Assessment Against `assets/UI.webp`

- **Three-Way Rest Comparison (`UI.webp` vs Tauri 2 vs WPF):** [parity_rest_3way.png](screenshots/parity_rest_3way.png)
- **50% Reference Overlays:** [wpf/10_reference_overlay_50pct.png](screenshots/wpf/10_reference_overlay_50pct.png) and [tauri/10_reference_overlay_50pct.png](screenshots/tauri/10_reference_overlay_50pct.png)
- **50% Direct WPF-over-Tauri Overlay:** [parity_wpf_vs_tauri_overlay_50pct.png](screenshots/parity_wpf_vs_tauri_overlay_50pct.png)
- **Quantitative Pixel Comparison (`450 × 138` physical px @ `125%` DPI):**
  - **WPF vs Tauri 2 rest render** (*Measured*): Mean Absolute RGB Error = **`6.506 / 255` (`2.55%`)**, with **`85.48%`** of pixels matching within `≤ 8 / 255` RGB units.
  - Geometry alignment across outer pill, dark core, chrome bezel, sphere, 7 bars, house icon, and both switches matches `assets/UI.webp` within **`< 1.0 logical px`** (*Measured* & *Observed* in 50% overlays).

### Element-by-Element Visual & Interaction Parity Checklist (Section 13)

| Element / State | Native WPF (.NET 10) | Tauri 2 (React + TS) | Equivalent? | Observed Deviation |
|---|---|---|---|---|
| Outer capsule (`360 × 110`, `R = 55`) | `DrawingContext.DrawRoundedRectangle` | Canvas 2D `roundRect(30,30,360,110,55)` | **Yes (`PASS`)** | `< 0.5 px` AA edge difference |
| Simulated frost + rim + noise | Frozen `LinearGradientBrush` + `64×64` `ImageBrush` | Canvas gradient + `64×64` procedural noise pattern | **Yes (`PASS`)** | Visually indistinguishable |
| Dark plum core (`167.5 × 82.2`, `R = 41.1`) | `#2D1320..#28131F` + `#441E34` right lift | Identical linear + radial plum stops | **Yes (`PASS`)** | None |
| Metallic chrome ring (`Ø 62` at `136.9, 55.3`) | `256×256` 4-lobe brushed bezel `BitmapSource` | Identical `256×256` 4-lobe bezel `ImageData` | **Yes (`PASS`)** | None |
| Iridescent liquid-wave orb (`Ø 56.9` + gloss) | `128×128` Catmull-Rom Gaussian shader + gloss ellipse | Identical `128×128` Catmull-Rom shader + gloss ellipse | **Yes (`PASS`)** | `0.000` wave delta |
| 7-bar symmetric waveform (`w = 2.5`, round caps) | Rest `[5.3..14.5]`, `y = 55.2`, clamped `[3, 52]` | Identical coordinates, heights & caps | **Yes (`PASS`)** | `0.000 px` height delta |
| Left Mission Control house + pill cut-out | Bezier `StreamGeometry` minus `(40.8, 60.8, 20.8×6.9)` | Identical Bezier path + `evenodd` pill cut-out | **Yes (`PASS`)** | None |
| Upper switch (`Outline`, rest ON right) | `1.35 px` stroke, `r = 5.1` knob, `220 ms` overshoot | Identical stroke, knob & cubic-bezier overshoot | **Yes (`PASS`)** | None |
| Lower switch (`Filled white`, rest OFF left) | Solid white `#F7F7F9` minus `r = 5.0` cut-out knob | Identical `evenodd` white pill minus `r = 5.0` cut-out | **Yes (`PASS`)** | None |
| Typography (mock popover only; zero text at rest) | `Segoe UI Variable Text` / `Segoe UI` | Identical `Segoe UI Variable Text` CSS stack | **Yes (`PASS`)** | None |
| Hover / Focus secondary micro-pill (`Settings/Collapse/Hide`) | `(254, -14, 78×22)`, `150 ms` fade + `4 px` slide + `#7DD3FC` focus ring | Identical micro-pill, icons, animation & `#7DD3FC` focus ring | **Yes (`PASS`)** | None |
| States: `Idle`, `Listening`, `Thinking`, `Speaking`, `Error/Paused`, `Collapsed` | Verified in `screenshots/wpf/01..09.png` | Verified in `screenshots/tauri/01..09.png` | **Yes (`PASS`)** | Synchronized across all states |
| Second display DPI scale (e.g., `100%` or `150%`) | `PerMonitorV2` declared (`125%` verified) | Chromium `devicePixelRatio` (`125%` verified) | **NOT MEASURED** | Display scale not modified per §0 |

---

## 9. Frosted-Glass Investigation Findings (Section 12)

Photographic comparison matrix: [parity_frosted_glass_matrix.png](screenshots/parity_frosted_glass_matrix.png) (individual captures in `screenshots/wpf/frost_*.png` and `screenshots/tauri/frost_*.png`).

1. **Simulated Frost (`--frost simulated`, Default in Both — `PASS`):** Preserves a razor-clean `R = 55` pill silhouette with `100%` true desktop transparency across the outer `30 px` shadow/glow margin ([wpf/09_transparency_checker.png](screenshots/wpf/09_transparency_checker.png), [tauri/09_transparency_checker.png](screenshots/tauri/09_transparency_checker.png)). *Note:* Simulated frost is translucent milky glass + directional sheen + fine grain, **not** a Gaussian blur of live desktop pixels.
2. **Native Windows 11 DWM Acrylic / Composition Blur / Mica (`FAIL` for pill-shaped margin window in BOTH stacks):**
   - **WPF `DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW`** ([frost_dwmacrylic.png](screenshots/wpf/frost_dwmacrylic.png)) and **`SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)`** ([frost_wincompblur.png](screenshots/wpf/frost_wincompblur.png)) genuinely blur the desktop behind the window, **but** DWM applies the blur to the **entire `420 × 170` rectangular `HWND`**, producing an unsightly translucent box outside the `R = 55` capsule pill.
   - **Tauri `Effect::Acrylic`** ([frost_acrylic.png](screenshots/tauri/frost_acrylic.png)) and **`Effect::Mica`** ([frost_mica.png](screenshots/tauri/frost_mica.png)) exhibit the **exact same full-`HWND` rectangular bleed** (Mica fills the entire `420 × 170` rectangle with dark opaque wallpaper-tinted material).
3. **WebView2 CSS `backdrop-filter: blur(16px)` ([frost_css_backdrop.png](screenshots/tauri/frost_css_backdrop.png)) (`FAIL` for OS desktop blur):** Tested over an external WinForms high-contrast pink/cyan checker window behind the transparent Tauri `HWND`: Chromium/Blink's compositor does **not** have access to DWM desktop pixels underneath a transparent `HWND`, so external desktop pixels remain completely unblurred (`0 px` blur radius).

---

## 10. Benchmark Summary & Mandatory 20-Row Comparison Table

Full methodology: [benchmarks/methodology.md](benchmarks/methodology.md) · Raw JSON: [benchmarks/raw-results.json](benchmarks/raw-results.json) · Detailed tables & per-process breakdowns: [benchmarks/comparison.md](benchmarks/comparison.md).

### Key Empirical Discovery: Intel 12th-Gen+ D3D9-on-12 (`igd9trinity64.dll`) Memory Tax on Hardware WPF
Out-of-the-box hardware-rendered WPF consumed **`348.72 MB` Private Working Set at static rest (`414.54 MB` at 5-min idle)**—`3.3×–4.3×` **higher** than Tauri 2's 7-process WebView2 tree (**`105.92 MB` at static rest / `97.30 MB` at 5-min idle**). Module inspection and a three-mode isolation test proved why: Intel removed native D3D9 drivers on 12th-Gen+ GPUs, so WPF's Direct3D 9Ex engine loads Intel's D3D9-to-D3D12 translation stack (`igc1464.dll` `63.0 MB` + `igd9trinity64.dll` `21.2 MB`) and maps **`322.03 MB` of WDDM shared GPU memory** into user-mode Private Working Set (even on an empty 1-`Border` opaque `Window` = `365.05 MB` Private Bytes). Forcing `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly` eliminates D3D9 device creation (`352.70 MB → 61.58 MB` inside `pwsh.exe`, `-303.5 MB`), whereas Tauri 2's WebView2 uses native **Direct3D 11** (`24.96–41.14 MB` shared GPU memory) out of the box.

### 20-Dimension Comparison Table (Section 16)

| Dimension | Native WPF (.NET 10, Default HW) | Tauri 2 (React + TS + WebView2) | Better | Evidence |
|---|---|---|---|---|
| **Cold startup** | `NOT MEASURED` *(no OS reboot)* | `NOT MEASURED` *(no OS reboot)* | **Unknown** | Script ready: [run-cold-start.ps1](benchmarks/scripts/run-cold-start.ps1) |
| **Warm startup** *(Launcher → 1st frame)* | p50 **`616.0 ms`** (min `591`, p95 `669`, max `674`) | p50 **`562.0 ms`** (min `489`, p95 `587`, max `603`) | **Tauri 2 (`-54 ms`)** | `10` ABAB pairs ([raw-results.json](benchmarks/raw-results.json)) |
| **First visible UI** *(Internal entry → 1st frame)* | p50 **`484.6 ms`** (p95 `541.7 ms`) | p50 **`530.0 ms`** (p95 `560.5 ms`) | **WPF (`-45.4 ms` in-proc)** | Launcher favors Tauri; post-CLR entry favors WPF |
| **Interactive** *(Launcher → interactive)* | p50 **`629.0 ms`** (p95 `684.0 ms`) | p50 **`569.0 ms`** (p95 `601.0 ms`) | **Tauri 2 (`-60 ms`)** | `10` ABAB pairs ([comparison.md](benchmarks/comparison.md) §1) |
| **Private Bytes** *(Tree p50)* | Static `371.6 MB` · 5m **`439.6 MB`** · Speak `419.8 MB` | Static **`163.2 MB`** · 5m **`151.7 MB`** · Speak **`176.5 MB`** *(Listen peak `301.3 MB`)* | **Tauri 2 (`2.4×–2.9×` lower)** | Index-paired tree sum ([comparison.md](benchmarks/comparison.md) §2, §4) |
| **Private Working Set** *(Tree p50)* | Static `348.7 MB` · 5m **`414.5 MB`** *(166% of `PERF-08` gate!)* | Static **`105.9 MB`** · 5m **`97.3 MB`** *(38.9% of `PERF-08` gate; Listen peak `215.5 MB`)* | **Tauri 2 (`-317.2 MB` at 5m)** | Hardware WPF hits `322 MB` Intel D3D9-on-12 tax |
| **Idle CPU** *(Whole machine, 12 threads)* | Hidden **`0.000%`** · Static `0.011%` · 5m **`0.000%`** | Hidden `0.140%` · Static `0.145%` · 5m **`0.026%`** | **WPF (`0.000%` literal zero)** | Both `< 0.15%` & `0` render ticks ([comparison.md](benchmarks/comparison.md) §2, §4) |
| **Animation CPU** *(Active 60 fps / Gaming 30 fps)* | `3.36%–3.51%` (p95 `5.19%–5.57%`) · Gaming **`1.68%`** | **`3.12%–3.35%`** (p95 **`3.50%–3.77%`**) · Gaming `1.94%` | **Slight Tauri 2 (tighter 60fps p95)** | [comparison.md](benchmarks/comparison.md) §2 |
| **GPU** *(Utilization & VRAM)* | Idle `0%` · 60fps `13.8%–14.5%` iGPU · `322–331 MB` shared · `0` dGPU | Idle `0%` · 60fps **`9.2%–13.1%` iGPU** · **`25–41 MB` shared** · `0` dGPU | **Tauri 2 (`-33%` Speaking iGPU, `-295 MB` shared)** | Neither wakes RTX 4060 dGPU ([comparison.md](benchmarks/comparison.md) §2) |
| **Show latency** *(35 iters × 10 runs)* | 10-run median p50 **`28.69 ms`** (p95 `37.78 ms`) | 10-run median p50 **`25.00 ms`** (p95 `34.30 ms`) | **Tauri 2 (`-3.7 ms`, nearly tied)** | Both `< 8%` of `PERF-01` `500 ms` gate |
| **Hide latency** *(35 iters × 10 runs)* | 10-run median p50 **`17.09 ms`** (p95 `32.45 ms`) | 10-run median p50 **`9.80 ms`** (p95 `14.20 ms`) | **Tauri 2 (`-7.3 ms`)** | Both detach render loop (`0` hidden ticks) |
| **Expand / Collapse** *(35 iters × 10 runs)* | Collapse **`3.18 ms`** · Expand **`4.42 ms`** | Collapse `16.60 ms` · Expand `16.60 ms` | **WPF (`4×–5×` faster sync)** | Both `< 17 ms` (1 VSync frame) |
| **Transparency** *(Outside `R = 55` pill)* | True per-pixel desktop transparency (`AllowsTransparency`) | True per-pixel desktop transparency (`transparent: true`) | **Tie (`PASS`)** | [09_transparency_checker.png](screenshots/tauri/09_transparency_checker.png) |
| **Frost** *(Pill interior)* | Simulated frost clean; native DWM/WinComp bleeds full `HWND` rect | Simulated frost clean; native Acrylic/Mica bleeds rect; CSS `backdrop-filter` no OS blur | **Tie (Simulated Frost in both)** | [parity_frosted_glass_matrix.png](screenshots/parity_frosted_glass_matrix.png) |
| **Visual fidelity** *(vs `assets/UI.webp`)* | `< 1 logical px` alignment; crisp vector + `128×128` orb | `< 1 logical px` alignment; `85.48%` pixels within `8/255` of WPF | **Tie (`PASS`)** | [parity_rest_3way.png](screenshots/parity_rest_3way.png) |
| **Animation quality** *(60 fps active)* | `dt` p50 `16.69 ms` (`p95 17.77 ms`); `0.000 px` bar parity | `dt` p50 `16.70 ms` (`p95 17.00 ms`); `0.000 px` bar parity | **Slight Tauri 2 (tighter `dt` p95)** | [visual_parity_metrics.json](results/visual_parity_metrics.json) |
| **DPI behavior** *(`125%` / `120 DPI`)* | Crisp `PerMonitorV2` vector scaling | Crisp `devicePixelRatio = 1.25` Canvas scaling | **Tie at `125%`** *(multi-DPI `NOT MEASURED`)* | Observed in `450 × 138` exact captures |
| **Stability** *(Stress + Reopen + Forced Kill)* | `20/20` stress `PASS`, `3/3` reopen, **`0` orphans**, `1` proc | `20/20` stress `PASS`, `3/3` reopen, **`0` orphans**, `7` (`11` peak) procs | **Slight WPF (1 proc, no transient spike)** | [comparison.md](benchmarks/comparison.md) §5 |
| **Release footprint** | **`0.26 MB`** framework-dep (`139.89 MB` self-contained) | **`4.17 MB`** exe (uses Win 11 Edge WebView2) | **WPF (`0.26 MB` w/ shared .NET 10)** | [comparison.md](benchmarks/comparison.md) §5 |
| **Dependency complexity** | **`.NET 10` only (`0` NuGet packages)** | **Rust (`Cargo.lock`) + npm (`React 19`, `Vite 8`) + WebView2** | **WPF (single toolchain)** | `Orbit.P006.Wpf.csproj` vs `Cargo.toml` + `package.json` |

---

## 11. Document Conflicts Identified (Reported Without Editing `docs/`)

1. **Capsule Height Conflict (`FINAL_UX_AND_VOICE_DESIGN.md` §1 vs `assets/UI.webp`):** `docs/FINAL_UX_AND_VOICE_DESIGN.md` §1 states `360 × 72 logical px maximum`. Measuring `assets/UI.webp` yields an outer capsule pill of `1833 × 561 px` (`3.2674 : 1`), which requires **`360 × 110` logical px** (`3.2727 : 1`) so the circular orb (`Ø 62`), house icon, and stacked switches are not crushed vertically. Both P0-06 prototypes use **`360 × 110` logical px** per owner prompt §7.
2. **D-007 Memory Hypothesis Conflict (`FINAL_DECISIONS_AND_OPEN_QUESTIONS.md` `D-007` vs Measured Reality):** `D-007`'s rationale assumed a native WPF capsule would have minimal RAM footprint relative to Tauri 2 + WebView2. On modern Intel 12th-Gen+ Windows 11 hardware, default hardware-rendered WPF allocates **`348.7–414.5 MB` Private Working Set** (`322 MB` Intel `igd9trinity64.dll` D3D9-on-12 shared GPU memory) versus **`97.3–105.9 MB`** for Tauri 2 (unless WPF is explicitly locked to `RenderMode.SoftwareOnly`).

---

## 12. Engineering Issues Encountered & Fixes Applied

1. **Missing Rust Toolchain at Initial Pre-Flight:** Paused cleanly after independent WPF/spec preparation; resumed once owner installed `rustup` (`rustc 1.101.0`, `stable-x86_64-pc-windows-msvc`).
2. **GUI Subsystem Asynchronous Process Return in PowerShell:** `WinExe` executables return immediately under `& $exe`; resolved via `ShutdownMode="OnMainWindowClose"` + `Start-Process -Wait -PassThru`.
3. **C# Lazy `beforefieldinit` Negative Internal Startup Timestamp:** Recording QPC in a static field initializer fired lazily after `Main`; moved `ProcessEntryQpc = Stopwatch.GetTimestamp()` into the `App()` constructor.
4. **Static-Rest Quiescence Step Clamping:** `Step(dt)` clamps `dt <= 0.100 s` for stability; updated `--bench` to step `155 × 0.100 s` (`15.5 s`) so static-rest detachment (`0` ticks in `250 ms`) is tested accurately in both candidates.
5. **60 Hz VSync Quantization Skipping:** Lowered the `60 fps` frame gate from `16.13 ms` to `12.5 ms` (`27.5 ms` for `30 fps`) in both candidates, locking active cadence at `16.69–16.70 ms` (`59.9 fps`).
6. **WPF `VisualBrush` Auto-Crop Zoom in Screenshots:** Fixed `Viewbox = new Rect(0, 0, Width, Height)` with `BrushMappingMode.Absolute` so `RenderTargetBitmap` preserves the exact `420 × 170` coordinate frame (`< 1 px` 50% overlay alignment).
7. **Localized German Windows Performance Counters & Duplicate `msedgewebview2` Base Names:** Used Win32 `PdhAddEnglishCounterW` (`pdh.dll`) and paired `\Process(*)\ID Process` with `\Process(*)\Working Set - Private` **by snapshot array slot index** rather than `szName` dictionary key (which initially undercounted duplicate `msedgewebview2` rows), then re-ran the full `28`-minute benchmark cleanly.

---

## 13. Limitations, Definition of Done & What Remains Outside P0-06

### Definition of Done Verification (Section 18)

| Criterion | Status | Evidence |
|---|---|---|
| Both prototypes build in Release, launch and close reliably | **`PASS`** | [wpf_build.log](results/wpf_build.log), [tauri_build.log](results/tauri_build.log), `3/3` reopen & `0` orphans |
| Exact `UI.webp` is visual source and shared design spec exists | **`PASS`** | SHA-256 verified; [UI_DESIGN_SPEC.md](reference/UI_DESIGN_SPEC.md) |
| Both show identical design, mock states, interactions & scripted sequence | **`PASS`** | Keys `1–5`, `Space`, `S`, `D`, `--demo`, `--bench`, `--stress` |
| Matched screenshots, 50% reference overlays & parity checklist exist | **`PASS`** | `screenshots/wpf/`, `screenshots/tauri/`, `screenshots/parity_*.png`, §8 table |
| Both meet §9.8 motion acceptance (`≤ ±0.5 px`) & `0`-tick static/hidden idle | **`PASS`** | `0.000 px` max diff; `0` hidden & static-rest ticks ([visual_parity_metrics.json](results/visual_parity_metrics.json)) |
| Startup, latency, memory, CPU & GPU recorded with raw evidence | **`PASS`** *(Cold start `NOT MEASURED`)* | [raw-results.json](benchmarks/raw-results.json), [comparison.md](benchmarks/comparison.md), [run-cold-start.ps1](benchmarks/scripts/run-cold-start.ps1) |
| Stability & forced-termination orphan tests executed | **`PASS`** | `20×` show/hide, `20×` morph, `10` states, `3×` forced kill (`0` orphans) |
| Zero microphone, ASR, Broker, or computer-control actions used | **`PASS`** | Verified in source & capability manifest |
| Zero `P0-05` or `P0-09` files modified | **`PASS`** | `git status` / `git diff main` clean outside `experiments/P0-06/` and `STATUS.md` |
| `RESULT.md` & `D007_RECOMMENDATION.md` complete; `D-007` remains `PROPOSED` | **`PASS`** | [D007_RECOMMENDATION.md](D007_RECOMMENDATION.md) |

### Remaining Unknowns / Outside P0-06
- **Post-reboot cold startup:** **`NOT MEASURED`** (owner can run `benchmarks/scripts/run-cold-start.ps1` after a reboot).
- **Dynamic multi-monitor mixed-DPI dragging:** **`NOT MEASURED`** (single `125%` monitor).
- **Tray residency, global activation hotkeys, `WS_EX_NOACTIVATE` focus preservation, and WebView2 `TrySuspend()` / teardown memory recovery when hidden or in Gaming Mode:** Deferred to **`P0-07`**.
- **Standalone `WPF RenderMode.SoftwareOnly` full 60 fps benchmark:** Controlled isolation proved `-303.5 MB` RAM savings on Intel 12th-Gen, but full `60 fps` CPU/latency benchmarking of a `SoftwareOnly` WPF build was outside the primary hardware-rendered comparison.
