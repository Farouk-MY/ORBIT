# ORBIT — Final Compact UI Polish (`220 × 68`) & Owner-Provided Orb References

**Branch:** `feat/p0-06-wpf-tauri-comparison`
**Previous Milestone Commit:** `52db575` *(260 × 80 compact refinement — preserved untouched in `screenshots/compact/` & `results/compact/`)*
**Original P0-06 Baseline Commit:** `bfb1650` *(`360 × 110` ABAB benchmark, `RESULT.md`, and `D007_RECOMMENDATION.md` — preserved untouched)*
**Date:** `2026-12-31`
**Scope:** UI-only visual refinement across both `experiments/P0-06/orbit-tauri-poc/` and `experiments/P0-06/orbit-wpf-poc/`. Zero microphone, wake word, ASR, TTS, Policy Broker, Guardian engine, tray lifecycle, global hotkeys, or `P0-07` work was added. **`D-007` remains `PROPOSED`**.

---

## 1. Dimensions Progression (`1920 × 1080 @ 125%` / `120 DPI`)

| Dimension | Original P0-06 (`bfb1650`) | Previous Compact (`52db575`) | Final Compact (`220 × 68`) | Reduction vs Original |
|---|---:|---:|---:|---:|
| **Capsule Logical Size** | `360.0 × 110.0` (`R = 55`) | `260.0 × 80.0` (`R = 40`) | **`220.0 × 68.0` (`R = 34`)** | `-38.9%` W · `-38.2%` H · **`-62.22%` area** |
| **Capsule Physical Size (`125%`)** | `450 × 138` px | `325 × 100` px | **`275 × 85` px** *(exact crop)* | `-62.2%` screen area |
| **Aspect Ratio (`W : H`)** | `3.2727 : 1` *(ref `3.2674 : 1`)* | `3.2500 : 1` | **`3.2353 : 1`** | `-1.0%` delta vs ref |
| **Transparent Host Window (Logical)** | `420.0 × 170.0` | `300.0 × 120.0` | **`260.0 × 100.0`** | `-38.1%` W · `-41.2%` H · **`-63.6%` area** |
| **Live OS `HWND` (`GetWindowRect`)** | `525 × 213` px *(nominal)* | `375 × 150` px | **`325 × 125` px** *(both apps)* | Exact `1.25×` DPI scaling |
| **Capsule Origin in Window** | `(30.0, 30.0)` | `(20.0, 24.0)` | **`(20.0, 20.0)`** | Zero clipping of shadow, hover bar, or popover |

Area reduction vs previous `260 × 80` compact version: **`-28.08%`**.
True 1:1 progression screenshot: [screenshots/final-ui/size_progression_360_260_220.png](screenshots/final-ui/size_progression_360_260_220.png).

---

## 2. Owner-Provided Orb Reference Images (Verified, Untouched)

All four images were found in `assets/` (note exact original filename spelling `ListningColor.jpg`), opened with Pillow, hashed, and inspected visually at high resolution without modifying any original file:

| Required State | Exact Path | Format & Mode | Dimensions | Size | SHA-256 | Dominant Palette & Visual Character |
|---|---|---|---|---:|---|---|
| **Listening** | `assets/ListningColor.jpg` | JPEG `RGB` | `1600 × 1200` | `56,746` B | `83380cfbfcb8b9b4371c1c8fc0b74d998323a0c2070e861beee0a6d6d8d0fbf5` | Obsidian-black hollow glass bubble (`#000000`), electric cyan/teal rim crescents (`#34BDCB`), deep cobalt refraction sweeps (`#012349`, `#01082F`), razor-thin curved glass seams, crisp white-cyan top/right specular glints |
| **Thinking** | `assets/ThinkingColor.jpg` | JPEG `RGB` | `1517 × 1517` | `67,001` B | `f117514c0b48650d8014677805312a411b0409ca92388818b177687e4bd0b386` | Luminous violet plasma nebula (`#6C11D9`, `#24006B`, `#1A014D`), swirling amethyst ridge filaments, bright incandescent white-lavender focal core at center, crisp glowing violet rim |
| **Speaking** | `assets/SpeakingColor.jpg` | JPEG `RGB` | `3840 × 2160` | `174,652` B | `fbd18423e4631e404749cb2dd68f4ef03bd811d6cb98b5fe6a5ef58f19c0a8d7` | Deep dark-navy hollow sphere (`#031215`, `#010608`), silky lime/emerald/cyan/royal-blue perimeter wave ribbons (`#2D997D`, `#14513E`, `#0A2C28`) with fine micro-mesh sheen |
| **Executing** | `assets/ExecutingColor.jpg` | JPEG `RGB` | `800 × 1422` | `141,064` B | `67e986c90c4c9fef98705e9adbd4fb853b5b93636d77e14556a6d66ef410fe65` | Molten solar-amber convection core (`#B45C11` → incandescent yellow-white filaments) framed inside a dark-bronze etched mechanical ring housing (`#100704`, `#1E0D05`, `#301409`) |

*Original `Idle` orb source remains `assets/UI.webp` (`2048 × 1228`, SHA-256 `2a7642b92e84db95e439059c2902a749d8bdaba5b3edb1bb0fde08b7fa15b20d`).*

---

## 3. Procedural Translation into Both Renderers (No Pasted JPEGs)

None of the reference JPEGs are displayed directly inside the UI. Both **Tauri 2 (`src/capsuleCanvasRenderer.ts` — HTML5 2D Canvas `128 × 128` `ImageData`)** and **Native WPF (`CapsuleCanvasElement.cs` — `128 × 128` `WriteableBitmap`)** implement the **exact same analytic per-pixel orb shaders**, bezel overlays, and cross-fade logic (`300 ms` smoothstep blend across `previousState → currentState`):

1. **Idle (`1`):** Unchanged original `UI.webp` multicolor liquid-wave orb (`Catmull-Rom` 11-point wave + Gaussian warm/cool fields + fixed upper glass gloss).
2. **Listening (`2` / hold `Space`):** Pure obsidian-black hollow interior (`smoothStep(0.32, 0.92, rad)` masking interior sweeps away from center), vivid cyan & royal-blue outer crescent lobes, emerald-teal lower-left refraction, razor-thin curved glass seams, crisp cyan-white rim glints, inward cyan ripple rings, cool cyan outer bezel ring & dark-core glow, and subtle voice-reactive pulse (`scale = 1 + 0.032·level + 0.012·sin(2π·0.85t)`).
3. **Thinking (`3`):** Rotating royal-indigo field (`0.48 rad/s`) overlaid with three-frequency ridge-noise amethyst filaments, broad glowing violet nebula mid-cloud, bright white-lavender central focal core, luminous violet rim line, subtle calm breathing (`±1.4%`), orbiting violet-white bezel highlight (`1.8 s`/turn), and lighter glass sheen (`0.10` vs `0.22`) so the core stays vivid.
4. **Speaking (`4` / `S`):** Deep dark-navy hollow interior (`smoothStep(0.38, 0.98, rad)`) ringed by flowing lime, emerald, cyan, and royal-blue wave ribbons with a subtle diagonal micro-mesh shimmer, amplitude-modulated directly by the `orbit` voice envelope (`energy = 0.84 + 0.40·level`, `scale = 1 + 0.055·level`), emerald-aqua core glow, and outward aqua ripple rings.
5. **Executing (`6` / `E`):** Molten solar-amber convection core with dual-frequency organic plasma filaments and dark ember pockets, superheated golden sun limb, slowly rotating pre-computed **`256 × 256` dark-bronze segmented precision ring** (`8.0 s`/turn, 4 machined notches + 12 radial ticks + inner amber seam glow), warm-tinted `#FFE9C7` waveform bars pulsing in a controlled sweeping wave, and warm orange dark-core glow.
6. **Error / Paused (`5` / `Shift+5`):** Retained existing `65%` desaturated orb + soft `#E2C36A` amber ring (`Error` triggers one `300 ms` `±1.85 px` damped horizontal shake).

- **Reduced motion (`prefers-reduced-motion` / `!ClientAreaAnimation`):** Freezes shader time `t = 0`, stops rotating rings/shimmer/shake, and renders static state color identity at `0` ticks/sec.

---

## 4. Demo Keyboard Shortcuts (Identical in Both Prototypes)

| Input | Action (Mock UI State Only) |
|---|---|
| `1` | `Idle` (original multicolor orb) |
| `2` | `Listening` (`ListningColor.jpg` recreation) |
| `3` | `Thinking` (`ThinkingColor.jpg` recreation) |
| `4` or `S` | `Speaking` (`SpeakingColor.jpg` recreation) |
| `5` / `Shift+5` | `Error` (with damped shake) / `Paused` |
| `6` or `E` | `Executing` (`ExecutingColor.jpg` recreation + rotating bronze ring) |
| Hold `Space` | Mock talk (`Listening`) → release: `Thinking` (`2 s`) → `Speaking` (`5 s`) → `Idle` |
| `D` / `--demo` | `18.5 s` loop: `Idle` (`2.5 s`) → `Listening` (`4.5 s`) → `Thinking` (`3.0 s`) → `Executing` (`3.5 s`) → `Speaking` (`5.0 s`) |
| `Alt + Arrows` | Nudge window position by `16 logical px` (`Alt + Home` resets top-center in WPF) |
| `Esc` | Close mock popover, or quit application |

---

## 5. Visual Verification & Parity Results (`125%` / `120 DPI`)

- **Owner Reference vs Rendered Orbs (Tauri 2 & WPF) & Full `220 × 68` Capsule:** [screenshots/final-ui/orb_reference_vs_rendered.png](screenshots/final-ui/orb_reference_vs_rendered.png)
- **Side-by-Side All 7 States (Tauri 2 vs WPF):** [screenshots/final-ui/side_by_side_all_states.png](screenshots/final-ui/side_by_side_all_states.png)
- **True 1:1 Size Progression (`360×110` → `260×80` → `220×68`):** [screenshots/final-ui/size_progression_360_260_220.png](screenshots/final-ui/size_progression_360_260_220.png)
- **50% WPF-over-Tauri Exact Idle Overlay:** [screenshots/final-ui/parity_final_overlay_50pct.png](screenshots/final-ui/parity_final_overlay_50pct.png)
- **Collapsed & Checker Transparency:** [screenshots/final-ui/tauri/04_collapsed.png](screenshots/final-ui/tauri/04_collapsed.png), [screenshots/final-ui/tauri/10_transparency_checker.png](screenshots/final-ui/tauri/10_transparency_checker.png)

### Visual & Shader Parity Summary (`results/final-ui/final_ui_parity_summary.json`)

| State | WPF vs Tauri MAE (`0–255` RGB) | Pixels Within `≤ 8 / 255` | Assessment |
|---|---:|---:|---|
| **Idle** *(exact `275 × 85` capsule)* | **`3.800`** | **`92.12%`** | **`PASS`** |
| **Idle** *(full `325 × 125` window)* | `4.818` | `82.05%` | **`PASS`** |
| **Hover / Secondary** | `4.775` | `81.60%` | **`PASS`** *(zero clipping)* |
| **Listening** | `4.924` | `81.91%` | **`PASS`** *(refined hollow obsidian center)* |
| **Thinking** | `4.945` | `81.74%` | **`PASS`** *(matches violet plasma core)* |
| **Speaking** | `4.974` | `81.70%` | **`PASS`** *(refined dark center + perimeter ribbons)* |
| **Executing** | `4.904` | `82.08%` | **`PASS`** *(matches molten core + bronze ring)* |
| **Paused** | `4.911` | `81.91%` | **`PASS`** |

*Note on the remaining `~4.8` full-window MAE:* Comes purely from minor linear/radial gradient dithering differences between WPF's `DrawingContext` and Chromium's Canvas 2D on the Aurora test backdrop; the orb geometry, colors, and capsule elements align identically.

---

## 6. Build, Smoke Benchmark & Quiescence Results

| Check | Native WPF (`.NET 10`) | Tauri 2 (`React + TS + WebView2`) | Status |
|---|---|---|---|
| **Builds** | `Debug` (`3.20 s`) + `Release` (`1.43 s`): `0` warnings, `0` errors | `tsc && vite build` (`131 ms`) + `tauri build --no-bundle` (`1m 21s`): `0` errors | **`PASS`** |
| **Live `HWND` (`GetWindowRect`)** | `325 × 125` phys (`260 × 100` logical @ `120 DPI`) | `325 × 125` phys (`260 × 100` logical @ `120 DPI`) | **`PASS`** |
| **Exact Capsule Crop** | `275 × 85` phys (`220 × 68` logical @ `125%`) | `275 × 85` phys (`220 × 68` logical @ `125%`) | **`PASS`** |
| **Motion Parity (`9` snapshots incl. `Executing`)** | Max bar-height delta: **`0.000 logical px`** | Max bar-height delta: **`0.000 logical px`** | **`PASS`** |
| **Zero-Tick Quiescence** | Hidden `120 ms`: **`0`** · Static rest `250 ms`: **`0`** (`loop_attached = false`) | Hidden `120 ms`: **`0`** · Static rest `250 ms`: **`0`** (`loop_attached = false`) | **`PASS`** |
| **Active Frame Cadence (`--bench`)** | `dt` p50 **`15.62 ms`** | `dt` p50 **`13.90 ms`** *(2nd VSync on `144 Hz` panel)* | **`PASS`** |
| **Show / Hide / Collapse / Expand p50** | `25.30` / `13.27` / `1.69` / `2.28 ms` | `19.90` / `8.60` / `6.90` / `7.00 ms` | **`PASS`** |
| **Stress (`20×` show/hide + `20×` morph + `10` states)** | `exit = 0`, `crashed = false`, `+9.58%` pre-GC | `exit = 0`, `crashed = false`, `+42.69%` JS heap (`3.31 → 4.73 MB` pre-GC) | **`PASS`** |
| **5 s Static-Rest Idle CPU / PrivBytes** | **`0.000%` CPU** · `370.85 MB` (`1` proc) | **`0.130%` CPU** · `166.71 MB` (`7` procs) | **`PASS`** |
| **Orphan Processes After Exit** | **`0`** | **`0`** | **`PASS`** |

---

## 7. Remaining Limitations

- **UI-Only Scope:** All switches, buttons, states, and voice curves remain mock/synthetic. No real audio, wake word, Broker, Guardian engine, tray icon, or `WS_EX_NOACTIVATE` focus preservation is implemented.
- **Shader Iteration vs Raster Detail:** Because `220 × 68` renders the orb at `Ø 35.2 logical px` (`44 phys px` @ `125%`), microscopic JPEG filament noise from `3840 × 2160` references is intentionally abstracted into smooth, crisp radial/wave curves so it stays legible without pixel shimmer.
- **Multi-DPI & Cold Start:** Second display scale (`100%` / `150%`) and post-reboot cold start remain **`NOT MEASURED`**.
- **Historical Data:** Original `360 × 110` `ABAB` benchmarks (`benchmarks/raw-results.json`), `RESULT.md`, `D007_RECOMMENDATION.md`, `P0-05`, and `P0-09` remain completely untouched.
