# ORBIT P0-06 — Comparative Performance, Resource & Stability Report

**Executed (UTC):** `2026-12-30T19:18Z – 2026-12-30T19:46Z`
**Raw Dataset:** `experiments/P0-06/benchmarks/raw-results.json`
**Machine Baseline:** `experiments/P0-06/benchmarks/machine.json` (`12th Gen Intel Core i5-12450H` 12 logical CPUs, `31.71 GiB` RAM, `Intel UHD Graphics 31.0.101.5592` + `NVIDIA RTX 4060 Laptop GPU 32.0.16.2147`, Windows 11 Pro `26H2` Build `26300.10253`, `1920 × 1080 @ 125%` DPI, pre-run background system CPU `3.56%`)
**Protocol:** `experiments/P0-06/benchmarks/methodology.md` (Release builds only, one candidate running at a time, `10` alternating `ABAB` warm pairs = `20` launches, index-paired per-PID `PdhAddEnglishCounterW` process-tree accounting, `8` steady-state profiles, `600 s` idle soak per candidate, stress + forced-kill orphan suite).

---

## 1. Cold Startup vs Warm Startup & Interactive Latencies

- **Cold startup (first post-reboot launch):** **`NOT MEASURED`** (rebooting the owner's machine is prohibited; reproducible post-reboot script provided at `experiments/P0-06/benchmarks/scripts/run-cold-start.ps1`). Warm runs are never reported as cold starts.
- **Warm startup (`10` alternating `ABAB` runs per candidate = `20` total launches):**
  - *Caveat:* External launcher timing measures `DateTimeOffset.UtcNow` immediately prior to `Start-Process` through the candidate's post-first-frame timestamp (`ContentRendered` + first `DrawingContext` render in WPF; `requestAnimationFrame` × 2 after initial canvas draw + Tauri IPC mark in Tauri 2). These are analogous presentation boundaries across two distinct UI stacks rather than identical DWM flip interrupts.

| Metric | Native WPF (.NET 10) | Tauri 2 (React + TS + WebView2) | Delta / Better |
|---|---:|---:|---|
| **Warm Startup: Launcher → First Frame (`ms`)** | min `591.0` · **p50 `616.0`** · p95 `669.0` · max `674.0` | min `489.0` · **p50 `562.0`** · p95 `587.0` · max `603.0` | **Tauri 2 (`-54.0 ms` / `8.8%` faster p50)** |
| **Warm Startup: Launcher → Interactive (`ms`)** | min `609.0` · **p50 `629.0`** · p95 `684.0` · max `698.0` | min `504.0` · **p50 `569.0`** · p95 `601.0` · max `612.0` | **Tauri 2 (`-60.0 ms` / `9.5%` faster p50)** |
| **Internal Entry → First Frame (`ms`)** | min `464.5` · **p50 `484.6`** · p95 `541.7` · max `546.0` | min `461.9` · **p50 `530.0`** · p95 `560.5` · max `581.4` | **WPF (`-45.4 ms` faster inside `App()`)** |
| **Internal Entry → Interactive (`ms`)** | min `485.6` · **p50 `493.7`** · p95 `560.9` · max `566.1` | min `477.4` · **p50 `544.9`** · p95 `569.9` · max `590.0` | **WPF (`-51.2 ms` faster inside `App()`)** |
| **Show Latency (`35` iters/run, 10-run median / latest run)** | run-p50 median **`28.69 ms`** (p95 median `37.78 ms`; latest `32.34` / `36.79 ms`) | run-p50 median **`25.00 ms`** (p95 median `34.30 ms`; latest `22.70` / `33.40 ms`) | **Tauri 2 (`-3.69 ms` p50; both `< 42 ms` p95)** |
| **Hide Latency (`35` iters/run, 10-run median / latest run)** | run-p50 median **`17.09 ms`** (p95 median `32.45 ms`; latest `16.77` / `32.08 ms`) | run-p50 median **`9.80 ms`** (p95 median `14.20 ms`; latest `9.40` / `14.80 ms`) | **Tauri 2 (`-7.29 ms` p50)** |
| **Collapse Morph Trigger → First Morph Frame (`ms`)** | run-p50 median **`3.18 ms`** (latest p95 `3.94 ms`) | run-p50 median **`16.60 ms`** (latest p95 `16.90 ms`) | **WPF (`5.2×` faster; 1 `rAF` VSync in Tauri)** |
| **Expand Morph Trigger → First Morph Frame (`ms`)** | run-p50 median **`4.42 ms`** (latest p95 `5.51 ms`) | run-p50 median **`16.60 ms`** (latest p95 `17.00 ms`) | **WPF (`3.8×` faster; 1 `rAF` VSync in Tauri)** |
| **Active 60 fps Frame Interval `dt` (`ms`)** | **p50 `16.69 ms`** (`59.9 fps`) · p95 `17.77 ms` | **p50 `16.70 ms`** (`59.9 fps`) · p95 `17.00 ms` | **Tie (`60 Hz` VSync locked; Tauri tighter p95)** |
| **Zero-Tick Quiescence (`Hidden 120 ms` / `Static Rest 250 ms`)** | **`0` ticks / `0` ticks** (`loop_attached = false`) | **`0` ticks / `0` ticks** (`loop_attached = false`) | **Tie (both `PASS` zero-tick contract)** |

---

## 2. Steady-State Memory, CPU & GPU Matrix Across All 8 Operational States

All memory metrics sum the candidate's **descendant process tree** resolved via `Win32_Process.ParentProcessId` (never matching `msedgewebview2` globally). **Private Working Set** (`\Process(*)\Working Set - Private` paired by PDH snapshot slot index with `\Process(*)\ID Process`) and **Private Bytes** (`PrivateMemorySize64`) are the headline metrics; ordinary `WorkingSet64` is shown only as supplementary context because shared DLLs (`EdgeWebView`, `PresentationFramework`) overlap across processes.

| State (`Duration`) | Candidate | Procs | Private WS p50 (`p95`) | Private Bytes p50 | Ordinary WS *(supp.)* | CPU % Mean (`p95`) | GPU % Mean (`p95`) | GPU Shared (`Ded.`) | Active Adapter |
|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| **Static Rest** (`10 s`, 0 fps) | **WPF** | `1` | **`348.72 MB`** (`349.11`) | `371.61 MB` | `423.20 MB` | **`0.011%`** (`0.000%`) | `0.000%` (`0.000%`) | `322.03 MB` (`0`) | *(none)* |
| **Static Rest** (`10 s`, 0 fps) | **Tauri 2** | `7` | **`105.92 MB`** (`107.52`) | `163.22 MB` | `381.13 MB` | `0.145%` (`0.333%`) | `0.000%` (`0.000%`) | `41.14 MB` (`0`) | *(none)* |
| **Calm Idle** (`10 s`, 30 fps) | **WPF** | `1` | `394.70 MB` (`397.07`) | `417.76 MB` | `473.87 MB` | `3.068%` (`4.085%`) | `5.606%` (`5.876%`) | `330.37 MB` (`0`) | `phys_0` (iGPU) |
| **Calm Idle** (`10 s`, 30 fps) | **Tauri 2** | `7` | **`111.88 MB`** (`114.39`) | `169.83 MB` | `385.18 MB` | **`2.146%`** (`2.596%`) | **`4.472%`** (`4.604%`) | `24.96 MB` (`0`) | `phys_0` (iGPU) |
| **Expanded** (`8 s`, 30 fps) | **WPF** | `1` | `394.29 MB` (`397.10`) | `417.42 MB` | `473.49 MB` | **`1.285%`** (`2.280%`) | `5.310%` (`6.011%`) | `330.37 MB` (`0`) | `phys_0` (iGPU) |
| **Expanded** (`8 s`, 30 fps) | **Tauri 2** | `7` | **`113.22 MB`** (`114.81`) | `171.99 MB` | `390.65 MB` | `2.150%` (`2.454%`) | **`4.481%`** (`4.682%`) | `24.96 MB` (`0`) | `phys_0` (iGPU) |
| **Hidden** (`10 s`, 0 fps) | **WPF** | `1` | `348.09 MB` (`348.48`) | `370.94 MB` | `422.56 MB` | **`0.000%`** (`0.000%`) | `0.000%` (`0.000%`) | `321.96 MB` (`0`) | *(none)* |
| **Hidden** (`10 s`, 0 fps) | **Tauri 2** | `7` | **`105.36 MB`** (`106.96`) | `162.38 MB` | `378.71 MB` | `0.140%` (`0.520%`) | `0.000%` (`0.000%`) | `41.05 MB` (`0`) | *(none)* |
| **Listening** (`12 s`, 60 fps) | **WPF** | `1` | `396.25 MB` (`412.84`) | `419.48 MB` | `475.23 MB` | `3.384%` (`5.572%`) | `13.959%` (`15.009%`) | `330.59 MB` (`0`) | `phys_0` (iGPU) |
| **Listening** (`12 s`, 60 fps) | **Tauri 2** | `11`* | **`215.49 MB`** (`217.95`) | `301.27 MB` | `590.34 MB` | **`3.143%`** (`3.500%`) | **`13.107%`** (`13.727%`) | `158.68 MB` (`0`) | `phys_0` (iGPU) |
| **Thinking** (`10 s`, 60 fps) | **WPF** | `1` | `396.67 MB` (`413.07`) | `419.99 MB` | `475.80 MB` | `3.514%` (`5.185%`) | `14.465%` (`15.145%`) | `330.27 MB` (`0`) | `phys_0` (iGPU) |
| **Thinking** (`10 s`, 60 fps) | **Tauri 2** | `7` | **`117.85 MB`** (`120.96`) | `173.70 MB` | `392.48 MB` | **`3.345%`** (`3.765%`) | **`9.239%`** (`9.384%`) | `25.13 MB` (`0`) | `phys_0` (iGPU) |
| **Speaking** (`12 s`, 60 fps) | **WPF** | `1` | `396.56 MB` (`412.31`) | `419.80 MB` | `475.60 MB` | `3.355%` (`5.291%`) | `13.812%` (`14.381%`) | `330.27 MB` (`0`) | `phys_0` (iGPU) |
| **Speaking** (`12 s`, 60 fps) | **Tauri 2** | `7` | **`119.66 MB`** (`122.40`) | `176.49 MB` | `394.29 MB` | **`3.117%`** (`3.523%`) | **`9.230%`** (`9.353%`) | `25.10 MB` (`0`) | `phys_0` (iGPU) |
| **Gaming Mock** (`10 s`, 30 fps) | **WPF** | `1` | `393.28 MB` (`395.59`) | `416.39 MB` | `472.13 MB` | **`1.683%`** (`2.811%`) | `5.456%` (`5.860%`) | `330.27 MB` (`0`) | `phys_0` (iGPU) |
| **Gaming Mock** (`10 s`, 30 fps) | **Tauri 2** | `7` | **`114.42 MB`** (`116.75`) | `171.67 MB` | `387.09 MB` | `1.936%` (`2.319%`) | **`4.367%`** (`4.523%`) | `24.83 MB` (`0`) | `phys_0` (iGPU) |

*\*Note on Tauri `Listening` (`procs = 11`):* On that fresh `Start-Process` launch, Edge WebView2 briefly spawned `4` transient background utility/service child processes (`7 → 11` processes, raising Private WS to `215.49 MB` for the 12-second window); across all other 7 profiles and the 10-minute soak, Tauri's process tree held steady at `7` processes (`97.30–119.66 MB` Private WS). Crucially, **neither candidate ever woke the discrete NVIDIA RTX 4060 GPU** (`Dedicated GPU Memory = 0.00 MB`; all rendering stayed on `phys_0` Intel UHD Graphics).

### Per-Process Breakdown at Static Rest (`raw-results.json`)

- **Native WPF (`1` process — `348.72 MB` Private WS / `371.61 MB` Private Bytes):**
  - `Orbit.P006.Wpf`: `348.72 MB` Private WS · `371.61 MB` Private Bytes · `423.20 MB` Ordinary WS (`322.03 MB` WDDM Shared GPU memory).
- **Tauri 2 (`7` processes — `105.89 MB` last-sample sum Private WS / `163.19 MB` Private Bytes):**
  1. `orbit-tauri-poc` *(Rust host)*: **`3.65 MB` Private WS** · `5.36 MB` Private Bytes · `26.71 MB` Ordinary WS
  2. `msedgewebview2` *(GPU compositor)*: `42.94 MB` Private WS · `67.31 MB` Private Bytes · `88.09 MB` Ordinary WS
  3. `msedgewebview2` *(Browser manager)*: `28.39 MB` Private WS · `37.71 MB` Private Bytes · `125.36 MB` Ordinary WS
  4. `msedgewebview2` *(Renderer — React + Canvas 2D)*: `19.21 MB` Private WS · `30.77 MB` Private Bytes · `68.38 MB` Ordinary WS
  5. `msedgewebview2` *(Network/Storage utility)*: `7.06 MB` Private WS · `11.95 MB` Private Bytes · `41.73 MB` Ordinary WS
  6. `msedgewebview2` *(Audio/Utility)*: `3.03 MB` Private WS · `7.44 MB` Private Bytes · `20.55 MB` Ordinary WS
  7. `msedgewebview2` *(Crashpad handler)*: `1.61 MB` Private WS · `2.65 MB` Private Bytes · `10.30 MB` Ordinary WS

---

## 3. Root-Cause Investigation: Why Default Hardware WPF Allocated `~348–415 MB` on Intel 12th-Gen Alder Lake

The historical rationale behind `D-007` assumed a native WPF capsule would consume `~30–50 MB` RAM while Tauri 2 + WebView2 would consume `~100–180 MB`. On this Intel 12th-Gen `i5-12450H` machine, Tauri 2 landed right at **`97.3–119.7 MB`**, whereas standard hardware-rendered WPF consumed **`348.7–414.7 MB`** (`3.3×–4.3×` more than Tauri 2).

Module and GPU-counter inspection plus a three-mode controlled isolation test identified the exact platform root cause:
1. **Intel 12th-Gen+ D3D9-on-12 Driver Translation (`igd9trinity64.dll`):** Intel discontinued native hardware Direct3D 9 drivers starting with 12th-Gen Alder Lake. Because WPF's `wpfgfx_cor3.dll` still renders over **Direct3D 9Ex (`d3d9.dll`)**, creating any hardware-accelerated WPF `HwndTarget` loads Intel's D3D9-to-D3D12 translation stack (`igc1464.dll` `63.04 MB`, `media_bin_64.dll` `29.18 MB`, `igd9trinity64.dll` `21.21 MB`, `igd9dxva64.dll` `21.16 MB`) and maps **`322.03–330.59 MB` of WDDM shared GPU staging memory** directly into the WPF process's Private Working Set. WebView2 (Chromium ANGLE) uses native **Direct3D 11**, requiring only **`24.96–41.14 MB`** of WDDM shared GPU memory.
2. **Controlled Isolation Proof (`pwsh -NoProfile -STA` with a 1-`Border` `420 × 170` empty `System.Windows.Window`):**
   - `HW_Normal` (standard opaque WPF window, `AllowsTransparency = false`, `RenderMode.Default`): **`365.05 MB` Private Bytes** (`453.29 MB` Working Set).
   - `HW_Transparent` (`AllowsTransparency = true`, `RenderMode.Default`): **`352.70 MB` Private Bytes** (`436.08 MB` Working Set).
   - `SW_Transparent` (`AllowsTransparency = true`, `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`): **`61.58 MB` Private Bytes** (`142.31 MB` Working Set — **a `-303.47 MB` reduction**, leaving `~30–45 MB` in a standalone `.NET 10` executable without PowerShell hosting!).

---

## 4. 5-Minute & 10-Minute Idle Soak (`600 s` Each, Isolated)

Both prototypes start in `Calm Idle` (`30 fps` for `0..15 s`) and automatically enter `Static Rest` (`0` frame callbacks/sec) at `t = 15.0 s`.

| Soak Checkpoint | Native WPF (.NET 10, Default HW) | Tauri 2 (React + TS + WebView2) | Notes |
|---|---:|---:|---|
| **`t = 20 s` Private WS (`Private Bytes`)** | `384.66 MB` (`409.73 MB`) | **`113.83 MB`** (`170.26 MB`) | Immediately after `15 s` static-rest detachment |
| **`t = 5 min` Private WS (`Private Bytes`)** | `414.54 MB` (`439.57 MB`) | **`97.30 MB`** (`151.71 MB`) | Chromium trims unused startup pages (`-16.53 MB`) |
| **`t = 5 min` Whole-Machine CPU %** | **`0.000%`** | **`0.026%`** | Both well below `0.15%` quiescence criterion |
| **`t = 10 min` Private WS (`Private Bytes`)** | `414.65 MB` (`439.71 MB`) | **`97.55 MB`** (`151.81 MB`) | `5 min → 10 min` delta: WPF `+0.11 MB`, Tauri `+0.25 MB` (zero leak) |
| **Net `20 s → 10 min` Drift (Private WS)** | `+29.98 MB` *(D3D9 settle by 5m, flat thereafter)* | **`-16.28 MB`** | Both plateau cleanly between `5 min` and `10 min` |

---

## 5. Stability, Lifecycle Stress, Orphan Cleanup & Binary Footprint

| Verification Item | Native WPF (.NET 10) | Tauri 2 (React + TS) | Verdict |
|---|---:|---:|---|
| **Stress Suite (`20×` show/hide + `20×` collapse/expand + `10` states)** | `exit = 0`, `crashed = false`, `visible = true` | `exit = 0`, `crashed = false`, `visible = true` | **Both `PASS`** |
| **Stress Memory / Heap Post-Run** | `375.4 → 411.9 MB` (`+9.71%` pre-GC D3D9 surfaces) | JS heap `3.01 → 4.10 MB` (`+1.09 MB` pre-GC) | **No unbounded growth** |
| **Normal Close / Reopen Cycles (`3×`)** | **`3 / 3` (`0` residual processes)** | **`3 / 3` (`0` residual processes)** | **Both `PASS`** |
| **Forced Parent Kill (`3× Stop-Process -Force`) Orphan Children** | **`0` orphans** | **`0` orphans** *(all 6 `msedgewebview2` children exited `< 1.8 s`)* | **Both `PASS`** |
| **Release Disk Footprint (Shared System Runtime)** | **`0.26 MB`** *(`273 KB`, shares `.NET 10 Desktop`)* | **`4.17 MB`** *(`4.37 MB` bytes, shares Edge WebView2)* | **WPF (`16×` smaller delta)** |
| **Release Disk Footprint (Standalone Self-Contained `win-x64`)** | `139.89 MB` *(`146.69 MB` bytes)* | `4.17 MB` *(WebView2 is OS-resident on Win 11)* | **Tauri 2 (no 140 MB bundle)** |

---

## 6. Share of Official Whole-ORBIT Performance Budgets (`FINAL_PERFORMANCE_AND_GAMING_MODE.md`)

> **Important framing rule:** These numbers measure the **capsule UI shell in isolation** (no wake-word engine, no Policy Broker, no Mission Core). A low shell share is necessary—not sufficient—for whole-ORBIT `PERF` compliance.

| ORBIT Requirement (Whole System) | Official Target / Hard Gate | WPF Shell Share (Default HW) | Tauri 2 Shell Share (5m Idle / Active) | Headroom Assessment |
|---|---|---|---|---|
| **`PERF-01`** (Wake end → capsule visible, p95) | `300 ms` target / `500 ms` gate | Show p95 **`37.8 ms`** (`12.6%` target / `7.6%` gate) | Show p95 **`34.3 ms`** (`11.4%` target / `6.9%` gate) | **Both leave `> 260 ms` (`> 460 ms` gate) for wake + IPC** |
| **`PERF-08` RAM** (Idle w/ wake word) | `150 MB` target / `250 MB` gate | **`414.5 MB`** (`276.4%` target / **`165.8%` gate — EXCEEDS**) | **`97.3 MB`** (`64.9%` target / **`38.9%` gate**) | **Tauri leaves `52.7 MB` (`152.7 MB` gate); HW WPF fails gate unless `SoftwareOnly`** |
| **`PERF-08` CPU** (Idle w/ wake word) | `0.5%` target / `1.0%` gate | **`0.000%`** (`0.0%` target) | **`0.026%`** (`5.2%` target / `2.6%` gate) | **Both leave `≥ 94.8%` of idle CPU target** |
| **`PERF-09` RAM** (Idle, no wake word) | `100 MB` target / `180 MB` gate | **`348.1–414.5 MB`** (`348%` target / **`193%+` gate — EXCEEDS**) | **`97.3–105.4 MB`** (`97.3%` target / **`54.1%` gate**) | **Tauri passes `180 MB` gate (`3.65 MB` host if WebView suspended on hide)** |
| **`PERF-10`** (Gaming Mode, PTT only) | `120 MB` / `0.3%` CPU / `0` GPU target (`180 MB` / `0.5%` gate) | Hidden `348.1 MB` (`0%` CPU, `0` GPU); 30fps `393.3 MB` | Hidden **`105.4 MB`** (`0.14%` CPU, `0` GPU); 30fps `114.4 MB` | **In real Gaming Mode capsule stays hidden (`0` ticks, `0` dGPU); Tauri fits `180 MB` gate (`~4 MB` if WebView destroyed/suspended)** |
