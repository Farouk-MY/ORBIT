# ORBIT — Performance, Resources and Gaming Mode

This file is the only place numeric performance targets are defined. **All are targets [Estimate], not measurements.** Phase 0 baselines may revise them, with owner approval.

## 1. Targets

| ID | Metric | Target | Gate (fail above) |
|---|---|---|---|
| PERF-01 | Wake phrase end → capsule visible, p95 | 300 ms | 500 ms |
| PERF-02 | Wake → cached acknowledgment audible, p95 | 400 ms | 700 ms |
| PERF-03 | End of your sentence → first spoken reply, p50 / p95 | 0.8 / 1.5 s | 1.2 / 2.5 s |
| PERF-04 | You start speaking → ORBIT stops talking, p95 | 200 ms | 350 ms |
| PERF-05 | Spoken "stop" → no more injected input, p95 | 700 ms | 1 s |
| PERF-06 | Stop hotkey or physical input → no more injected input, p95 | 100 ms | 200 ms (hard) |
| PERF-07 | Simple command (open app) → first visible action, p50 | 1.5 s | 3 s |
| PERF-08 | Idle with wake word: all ORBIT private working set / average total CPU | 150 MB / 0.5% | 250 MB / 1% |
| PERF-09 | Idle without wake word | 100 MB | 180 MB |
| PERF-10 | Gaming Mode: memory / CPU / GPU and VRAM | 120 MB / 0.3% / 0 | 180 MB / 0.5% / any GPU inference |
| PERF-11 | Active: one agent / four agents (excluding builds) | 1.2 / 3.5 GB | 2 / 5 GB |
| PERF-12 | Game 1% low frame time, ORBIT on vs off | within run-to-run noise | worse than 1% |
| PERF-13 | Wake: false accepts per hour / false rejects quiet, noisy | 0.2 / 5%, 10% | 0.5 / 8%, 15% |
| PERF-14 | Cloud voice cost per active minute | $0.02 | $0.07 |

Measure separately: wake latency, first reply, first action, task duration, success, resources, cost.

## 2. Latency design

Cached acknowledgment; open the provider session at wake while pre-roll buffers; stream both ways; Voice Front answers while the core plans; warm the core on wake; deterministic skills and local grammar skip the planner; prompt caching.

## 3. Modes

| Mode | Running | Stopped |
|---|---|---|
| Idle | Shell, broker, wake model | Core, workers, WebView, capture, GPU |
| Voice session | + cloud voice, core | Unneeded workers |
| Mission | + required workers | Idle workers exit |
| Multi-agent | + bounded parallel workers | Excess queued |
| Gaming | Shell, broker | Wake word (default), capture, inference, overlay, schedules |
| Battery saver | Push-to-talk | Wake word, background schedules |

## 4. Resource governor

Deterministic. Inputs: CPU, memory, VRAM, power source, fullscreen state, foreground app, your settings. Outputs: concurrency limits, one heavy build at a time, pause, resume, local-model permission.

## 5. Gaming Mode

- **Enter:** "Orbit, وقف كل شيء باش نلعب", capsule switch, tray, or detection (Windows fullscreen notification state, plus your game list).
- **Effect:** running missions pause at a safe point and are reported later; capsule and overlay hidden; no hooks, no input injection, no local inference; push-to-talk remains.
- **Voice companion (opt-in):** questions and answers only. Screen look only on explicit request, and only where the game's rules allow capture.
- **Anti-cheat:** hooks, overlays and synthetic input can be treated as cheating. ORBIT never automates competitive games. Any single-player control would need an official API or mod and a separate decision.
- **Exit:** manual or when the game closes; offers to resume.

## 6. Sleep and battery

Release the microphone on lock, lid close and idle so the laptop can sleep; wake word off on battery saver; measure with `powercfg /requests`, `powercfg /energy` and a battery report.

## 7. Measurement

Windows Performance Recorder and Analyzer, PresentMon, `nvidia-smi`, performance counters, audio loopback timing for voice latency, high-speed capture for stop latency. Record build, driver, power plan, network and model IDs with each run.
