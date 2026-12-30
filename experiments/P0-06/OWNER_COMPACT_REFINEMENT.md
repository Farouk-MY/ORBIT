# ORBIT — Owner-Requested Compact Capsule Refinement (Post P0-06)

**Branch:** `feat/p0-06-wpf-tauri-comparison`
**Parent Baseline Commit:** `bfb1650` *(completed P0-06 benchmark & `D-007` recommendation — preserved untouched)*
**Date:** `2026-12-30`
**Scope:** Visual size reduction only across both `experiments/P0-06/orbit-tauri-poc/` and `experiments/P0-06/orbit-wpf-poc/`. No `P0-05`, `P0-09`, `P0-07`, or approved architecture documents (`docs/`) were modified, and historical `benchmarks/raw-results.json` / `comparison.md` remain intact.

---

## 1. Owner Visual Feedback

After launching the P0-06 prototypes on the live Windows 11 desktop (`1920 × 1080 @ 125%` DPI), the owner reported that the `360 × 110` logical px capsule (`450 × 138` physical px on screen) appeared **too large and obtrusive** on the desktop, and requested a compact, unobtrusive floating pill closer in scale to SkyDive while preserving ORBIT's exact visual identity and proportions.

---

## 2. Original vs Compact Dimensions

| Property | Original P0-06 (`bfb1650`) | Compact Refinement | Change |
|---|---:|---:|---|
| **Capsule Logical Size** | `360.0 × 110.0` px (`R = 55.0`) | **`260.0 × 80.0` px (`R = 40.0`)** | `-27.78%` width · `-27.27%` height · **`-47.47%` area** |
| **Capsule Physical Size (`125%` / `120 DPI`)** | `450 × 138` px *(verified crop)* | **`325 × 100` px** *(verified crop)* | Exact `1.25×` DPI scaling |
| **Aspect Ratio (`W : H`)** | `3.2727 : 1` *(ref `3.2674 : 1`)* | **`3.2500 : 1`** | `-0.69%` delta (proportions preserved) |
| **Transparent Host Window (Logical)** | `420.0 × 170.0` px | **`300.0 × 120.0` px** | `-28.57%` width · `-29.41%` height · **`-49.58%` area** |
| **Transparent Host Window (Live OS `HWND`)** | `525 × 213` px *(nominal)* | **`375 × 150` px** *(verified via `GetWindowRect`)* | Identical in both WPF & Tauri |
| **Capsule Origin Inside Window** | `(30.0, 30.0)` | **`(20.0, 24.0)`** | `24 px` top room prevents clipping hover bar & popover |

---

## 3. Proportional Implementation Changes (Both Apps Identical)

The entire internal composition was scaled proportionally (`~0.722–0.727×`) with small optical adjustments so strokes stay crisp at `125%` DPI:

- **Dark Plum Core:** `(96.3, 14.1, 167.5 × 82.2)` → **`(69.5, 10.2, 121.0 × 59.8, R = 29.9)`**.
- **Orb Chrome Ring & Living Sphere:** Center `(98.9, 40.2)`, chrome ring `r = 22.55` (`Ø 45.1`), sphere `r = 20.70` (`Ø 41.4`), fixed upper glass gloss `(cx, cy - 9.9, 14.25 × 7.7)`.
- **7-Bar Waveform:** Width adjusted to a crisp **`2.0 px`** (`r = 1.0` round caps), centered on `y = 40.15`, rest heights `[3.9, 9.5, 19.0, 26.4, 10.5, 21.2, 10.5]`, clamped to **`[2.2, 37.8]`**, `Listening`/`Speaking` gain `32.0 × level`, `Thinking` `3.6 + 13.1 × max(0, sin)`.
- **Left Mission Control House Icon:** Scaled isotropically by `80/110` around capsule `(37.05, 40.98)`; accessible hit area **`38 × 38` px**.
- **Right Switches:** Upper outline mic switch `(208.2, 26.1, 26.6 × 12.3, stroke 1.25 px, knob r = 3.75)`; lower filled white gaming switch `(208.5, 42.3, 26.0 × 11.7, cut-out knob r = 3.65)`. Both retain generous non-overlapping **`34 × 16` px** hit targets.
- **Hover/Focus Secondary Micro-Pill & Mock Popover:** Relocated cleanly inside the `24 px` top margin (`66 × 18` at `y = 3`, 3 buttons `22 × 18`; popover `170 × 18` at `(20, 3)`) so **nothing clips** inside `300 × 120`.
- **Collapsed Orb Pod & Micro-Motion:** Contracts smoothly to `56 × 56` (`50 × 50` dark core) around `(98.9, 40.2)`; show travel `-8.5 px`, error shake `±2.2 px`, ripple travel `16 px`, outer hairline `1.0 px`.

### Modified Source Files
- **Tauri 2 (`experiments/P0-06/orbit-tauri-poc/`):** `src-tauri/tauri.conf.json`, `src-tauri/src/lib.rs`, `src/App.css`, `src/capsuleMotionEngine.ts`, `src/capsuleCanvasRenderer.ts`, `src/App.tsx`.
- **Native WPF (`experiments/P0-06/orbit-wpf-poc/`):** `MainWindow.xaml`, `MainWindow.xaml.cs`, `CapsuleMotionEngine.cs`, `CapsuleCanvasElement.cs`.
- **Shared Spec (`experiments/P0-06/reference/UI_DESIGN_SPEC.md`):** Added Section 6 while preserving Sections 1–5 (original reference dimensions).

---

## 4. Visual Verification & Parity Screenshots (`1920 × 1080 @ 125%` DPI)

| Screenshot | Path | Verified Finding |
|---|---|---|
| **Before vs After (True 1:1 Scale)** | [screenshots/compact/before_vs_after_comparison.png](screenshots/compact/before_vs_after_comparison.png) | Clear `~28%` linear / `47.5%` area reduction on both stacks |
| **Side-by-Side WPF vs Tauri** | [screenshots/compact/side_by_side_wpf_vs_tauri.png](screenshots/compact/side_by_side_wpf_vs_tauri.png) | Visually indistinguishable across Normal & Hover/Focus rows |
| **50% WPF-over-Tauri Overlay** | [screenshots/compact/parity_compact_overlay_50pct.png](screenshots/compact/parity_compact_overlay_50pct.png) | **`MAE = 3.612 / 255`**, **`93.45%`** pixels within `≤ 8 / 255` RGB |
| **Tauri Compact Normal** | [screenshots/compact/tauri/01_idle_rest.png](screenshots/compact/tauri/01_idle_rest.png) | `375 × 150` px window; zero shadow/border clipping |
| **Tauri Compact Secondary + Focus** | [screenshots/compact/tauri/02_hover_focus.png](screenshots/compact/tauri/02_hover_focus.png) | `66 × 18` micro-pill & `#7DD3FC` focus ring cleanly inside bounds |
| **WPF Compact Normal** | [screenshots/compact/wpf/01_idle_rest.png](screenshots/compact/wpf/01_idle_rest.png) | `375 × 150` px window; zero shadow/border clipping |
| **WPF Compact Secondary + Focus** | [screenshots/compact/wpf/02_hover_focus.png](screenshots/compact/wpf/02_hover_focus.png) | `66 × 18` micro-pill & `#7DD3FC` focus ring cleanly inside bounds |
| **Additional States (Collapsed / Speaking / Checker)** | `screenshots/compact/{tauri,wpf}/04_collapsed.png`, `07_speaking.png`, `09_transparency_checker.png` | Crisp `R = 40` pill transparency, `Ø 56` collapsed pod, readable 7-bar wave |

---

## 5. Build, Live `HWND` & Smoke Benchmark Results

| Check | Native WPF (`.NET 10`) | Tauri 2 (`React + TS + WebView2`) | Status |
|---|---|---|---|
| **Builds** | `Debug` + `Release` (`--no-restore`): `0` warnings, `0` errors ([wpf_compact_build.log](results/compact/wpf_compact_build.log)) | `tsc && vite build` + `tauri build --no-bundle`: `0` errors ([tauri_compact_build.log](results/compact/tauri_compact_build.log)) | **`PASS`** |
| **Live OS `HWND` (`GetWindowRect`)** | **`375 × 150` phys (`300 × 120` logical @ `120 DPI`)**, top-left `(773, 10)` | **`375 × 150` phys (`300 × 120` logical @ `120 DPI`)**, top-left `(773, 10)` | **`PASS`** |
| **Exact Capsule Crop** | **`325 × 100` phys (`260 × 80` logical @ `125%`)** | **`325 × 100` phys (`260 × 80` logical @ `125%`)** | **`PASS`** |
| **Motion Parity (8 snapshots)** | Max bar-height delta vs Tauri: **`0.000 logical px`** | Max bar-height delta vs WPF: **`0.000 logical px`** | **`PASS`** |
| **Zero-Tick Quiescence** | Hidden `120 ms`: **`0`** · Static rest `250 ms`: **`0`** (`loop_attached = false`) | Hidden `120 ms`: **`0`** · Static rest `250 ms`: **`0`** (`loop_attached = false`) | **`PASS`** |
| **Active Frame Cadence (`--bench`)** | `dt` p50 **`16.90 ms`** (`p95 32.35 ms`, `n = 92`) | `dt` p50 **`13.90 ms`** (`p95 14.20 ms`, `n = 137`)* | **`PASS`** |
| **Show / Hide / Collapse / Expand p50** | `5.55` / `2.03` / `2.94` / `4.12 ms` | `13.40` / `7.20` / `7.00` / `6.90 ms` | **`PASS`** |
| **Stress Suite (`20×` show/hide + `20×` morph + `10` states)** | `exit = 0`, `crashed = false`, `375.3 → 410.8 MB` (`+9.46%`) | `exit = 0`, `crashed = false`, JS heap `3.29 → 3.90 MB` (`+18.59%`) | **`PASS`** |
| **5 s Static-Rest Idle CPU / PrivBytes** | **`0.026%` CPU** · `370.99 MB` (`1` proc) | **`0.130%` CPU** · `163.37 MB` (`7` procs) | **`PASS`** |
| **Orphan Processes After Exit** | **`0`** | **`0`** | **`PASS`** |

*\*Note on Tauri `dt` p50 `13.90 ms` (`~71.9 Hz`):* Verified via `Win32_VideoController`: the internal panel runs at **`144 Hz` (`6.94 ms`/VSync)**. The `12.5 ms` frame-gate threshold therefore passes every 2nd VSync tick (`2 × 6.94 ms = 13.89 ms`, `72 Hz`) in WebView2 `rAF`, explaining the `13.90 ms` cadence and `6.9–7.0 ms` 1-tick collapse/expand latencies. Raw files: [results/compact/](results/compact/).

---

## 6. Historical Evidence Preservation & Remaining Limitations

- **Preserved unchanged:** `benchmarks/raw-results.json`, `benchmarks/comparison.md`, `benchmarks/methodology.md`, `RESULT.md`, `D007_RECOMMENDATION.md`, and the original `screenshots/wpf/` + `screenshots/tauri/` captures remain intact as the `360 × 110` P0-06 baseline.
- **Not repeated:** The full 28-minute `ABAB` benchmark campaign was **not** rerun per §6; the compact smoke check confirms no regression in idle CPU, zero-tick quiescence, or memory class.
- **Deferred / Not in Scope:** Real tray residency, `WS_EX_NOACTIVATE` focus preservation, global hotkeys, and WebView2 `TrySuspend()` remain deferred to **`P0-07`** after owner approval. Secondary DPI scales (`100%`, `150%`) remain **`NOT MEASURED`**. **`D-007` remains `PROPOSED`**.
