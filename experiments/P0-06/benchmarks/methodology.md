# ORBIT P0-06 — Comparative Benchmark Methodology (Locked Pre-Measurement)

**Status:** Locked prior to comparative measurements (per Section 14).
**Scope:** Fair, repeatable Windows 11 comparison between:
- **Candidate A:** `orbit-tauri-poc` (Tauri 2 + React + TypeScript + WebView2)
- **Candidate B:** `orbit-wpf-poc` (Native WPF on .NET 10)

Neither candidate connects to a microphone, ASR, TTS, Policy Broker, worker, or network service. Both replay `motion/voice-envelope.json` using identical time-based formulas and dimensions (`360 × 110` logical px capsule inside an identical `420 × 170` logical px transparent host window).

---

## 1. Test Machine & Controlled Conditions

Recorded in `benchmarks/machine.json` (sanitized; zero usernames or device serial numbers):
- **OS:** Windows 11 Pro `26H2` (Build `26300.10253`)
- **CPU:** 12th Gen Intel Core i5-12450H (`8` physical cores, `12` logical processors)
- **RAM:** `32 GB` (`31.71 GiB` usable)
- **GPUs:** Intel UHD Graphics (`31.0.101.5592`) + NVIDIA GeForce RTX 4060 Laptop GPU (`32.0.16.2147`)
- **Display:** `1920 × 1080` primary display at `125%` scale (`120 DPI`)
- **Execution hygiene:**
  - **Release builds only** (`npm run tauri build -- --no-bundle` vs `dotnet build -c Release`).
  - **One candidate running at a time**, alternating execution order (`A, B, A, B`) across multi-run suites to cancel thermal/background drift.
  - Same frost class compared in the primary benchmark (both **Simulated Frost**, since CSS `backdrop-filter` cannot blur the desktop behind WebView2; any working native OS backdrop is measured and reported separately).
  - Do not terminate owner applications; record background system CPU/RAM baseline before each block and do no other interactive work during sampling.

---

## 2. Process-Tree Accounting Rules

1. **Process-tree discovery:**
   - Include the root executable PID plus **every descendant process** resolved recursively via `Win32_Process.ParentProcessId` (parent-chain walk, never matching `msedgewebview2.exe` by name globally, because Windows widgets/other apps run their own WebView2 trees).
2. **Memory metrics (headline vs breakdown):**
   - **Headline metrics:** Sum of **Private Bytes** (`WorkingSetPrivate` / `PrivateMemorySize64`) and **Private Working Set** (`Process\Working Set - Private` performance counter) across the candidate's process tree, plus per-process breakdown.
   - Ordinary `WorkingSet64` is recorded only as supplementary context and **never** summed as a headline figure because shared DLL pages (`ntdll`, `user32`, `EdgeWebView`) double-count across child processes.
3. **CPU metric:**
   - Sampled at `1.0 s` intervals over each steady-state window:
     $$\text{CPU \% (whole machine)} = \frac{\Delta \text{TotalProcessorTime}_{\text{tree}}}{\Delta t_{\text{wall}} \times 12} \times 100$$
4. **GPU metric:**
   - Sampled per PID in the candidate's process tree via Windows performance counters (`\GPU Engine(pid_<PID>_*)\Utilization Percentage` and `\GPU Process Memory(pid_<PID>_*)\Local Usage` / `Dedicated Usage`, handling localized German Windows counter names via `PdhLookupPerfNameByIndex` or english counter API `PdhAddEnglishCounterW`!).

---

## 3. Timing Boundaries & Caveats

| Metric | Start Boundary | End Boundary | Sample Count | Caveat / Interpretation |
|---|---|---|---:|---|
| **Cold startup** | Post-reboot first launch `Stopwatch.GetTimestamp()` in launcher | First rendered frame + interactive timestamp | Owner post-reboot script (`benchmarks/scripts/run-cold-start.ps1`) | Requires OS reboot between runs (forbidden for agent); marked **NOT MEASURED** until owner runs post-reboot script. Warm runs are never labeled cold. |
| **Warm startup** | Parent launcher QPC immediately before `Process.Start` | App writes `first_frame_utc_ms` / `interactive_utc_ms` (`Stopwatch`/UTC epoch) in `--bench` JSON | **12** alternating runs (`6×` ABAB pairs; ≥10 required) | WPF `ContentRendered` + first `DrawingContext` pass and Tauri `requestAnimationFrame` ×2 + `invoke` ready are analogous but not identical OS presentation events; reported with this caveat and cross-checked against external `MainWindowHandle` visibility polling. |
| **Show latency** | Command timestamp before `Show()` / `window.show()` | Next rendered frame callback after visibility = visible | **35** iterations (≥30 required) | Measures visibility + render cadence latency. |
| **Hide latency** | Command timestamp before `Hide()` / `window.hide()` | Completion of hide call + frame loop quiescence | **35** iterations (≥30 required) | Verifies frame loop stops (`0` ticks while hidden). |
| **Expand / Collapse** | Command timestamp starting 280 ms morph | Completion of morph (`t >= 280 ms`) + final frame | **35** pairs each (≥30 required) | Measures transition duration accuracy and frame pacing during morph. |
| **Motion parity** | Fixed demo timestamps (`t = 0.0, 0.5, 1.0, 2.5, 5.0, 10.5, 14.0 s`) | Logged 7 bar heights `h_0..h_6` in `--bench` JSON | Deterministic single pass | Must match within **±0.5 logical px** between WPF and Tauri (Section 9.8). |

---

## 4. Identical `--bench` & Steady-State Sampling Protocol

1. **Automated `--bench <out.json>` sequence (latency, motion parity & frame cadence):**
   - Launch → record `process_entry`, `first_frame`, `interactive` → 35× (`hide` → 80 ms pause → `show` → 80 ms pause) → 35× (`collapse` → 320 ms → `expand` → 320 ms) → step through deterministic envelope timestamps for `Idle`, `Listening`, `Thinking`, `Speaking`, `Error`, `Paused`, and `GamingMode` logging exact 7-bar heights and frame intervals (`dt_ms` p50, p95, max) → clean close (`exit code 0`).
2. **Steady-state resource profile (`benchmarks/scripts/measure-resources.ps1`):**
   - Sample tree Private Working Set, Private Bytes, CPU %, GPU Engine %, and GPU Dedicated/Local Memory at `1 Hz` across:
     1. Warm-up idle (`15 s` calm idle at 30 fps)
     2. Static rest pose (`>15 s` without interaction → verify **0 frame ticks** and static CPU/GPU)
     3. Hidden state (`15 s` → verify **0 frame ticks**)
     4. Active `Listening` (`20 s` at 60 fps)
     5. Active `Thinking` (`15 s` at 60 fps)
     6. Active `Speaking` (`20 s` at 60 fps)
     7. Mock `Gaming Mode` (`15 s` at 30 fps bars-only)
     8. Long idle soak: **5 minutes** and **10 minutes** static idle check for memory drift / leaks.
3. **Stability & lifecycle stress (`benchmarks/scripts/run-stability.ps1`):**
   - 20× show/hide, 20× expand/collapse, 10× full state transitions, 5× normal close/reopen, and 3× forced termination (`Stop-Process -Force`) verifying **0 orphan child processes** (critical for WebView2 child trees) and **< 5% sustained memory growth** post-GC/settle.

---

## 5. Relationship to Official ORBIT Targets & PROPOSED D-007 Comparison Criteria

### Official whole-ORBIT budgets (`docs/FINAL_PERFORMANCE_AND_GAMING_MODE.md`)
- **`PERF-08` (Idle with wake word — whole ORBIT):** Target `150 MB / 0.5% CPU` · Gate `250 MB / 1.0% CPU`
- **`PERF-09` (Idle without wake word — whole ORBIT):** Target `100 MB` · Gate `180 MB`
- **`PERF-10` (Gaming Mode — whole ORBIT):** Target `120 MB / 0.3% CPU / 0 GPU` · Gate `180 MB / 0.5% CPU / any GPU inference`
- **`PERF-01` (Wake phrase end → capsule visible, p95):** Target `300 ms` · Gate `500 ms`

> **Rule:** Shell-only measurements are reported as **percentage of whole-ORBIT budget consumed** (leaving headroom for `orbit-broker` + wake-word model in `PERF-08`/`PERF-09`/`PERF-10`), never declared an official whole-ORBIT `PERF` pass on their own.

### Transparent Comparison Criteria for D-007 (**PROPOSED** — locked pre-benchmark, not owner-approved gates)

1. **Resident memory budget share (`PROPOSED`):**
   - Because `orbit-broker` (~25–35 MB .NET process) and `sherpa-onnx` wake-word (~35–60 MB) must share `PERF-08` (`150 MB` target / `250 MB` gate) and `PERF-09` (`100 MB` target / `180 MB` gate), a resident shell consuming **> 110 MB** idle Private Working Set leaves tight or negative headroom against the `100–150 MB` targets unless WebView suspension/destruction on hide brings hidden idle below **60 MB**.
   - **Decisive memory difference (`PROPOSED`):** ≥ `60 MB` lower steady-state Private Working Set while visible-idle, OR ≥ `80 MB` lower Private Working Set while hidden/Gaming Mode.
2. **Show latency (`PROPOSED`):**
   - To leave ≥ `200 ms` for wake detection + IPC inside `PERF-01` (`300 ms` target / `500 ms` gate), capsule show-to-rendered p95 should be **≤ 80 ms** (decisive difference if one candidate exceeds `150 ms` p95 on show or wake-from-hidden).
3. **Static idle & Gaming Mode quiescence (`PROPOSED`):**
   - Static idle (>15 s) and Hidden must average **≤ 0.15% CPU** and **0 frame callbacks/s**.
4. **Visual & motion fidelity (`PROPOSED`):**
   - Both candidates must match `assets/UI.webp` within **±1 logical px** geometry, pass the **±0.5 px** bar-height parity check, hold crisp rounded pill edges with **zero rectangular bleed artifacts**, and sustain **~60 fps** active animation without visible stutter.
