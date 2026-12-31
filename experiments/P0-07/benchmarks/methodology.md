# ORBIT P0-07 — Persistent Desktop Shell Benchmark Methodology

- **Date:** `2026-12-31`
- **Branch:** `feat/p0-07-tauri-shell-lifecycle`
- **Target Binary:** `experiments/P0-07/orbit-shell/src-tauri/target/release/orbit-shell.exe` (`Release`, `lto = true`, `codegen-units = 1`, `opt-level = 3`, `strip = true`)
- **Optional Local IPC Stub:** `experiments/P0-07/orbit-core-ipc-stub/bin/Release/net10.0-windows/Orbit.P007.CoreIpcStub.exe` (`.NET 10.0`, `Release`)

---

## 1. Measurement Scope Categories (`Part O6` Separation Rule)

Every reported memory, CPU, and process-count number in `raw-results.json` and `RESULT.md` is explicitly tagged with one of three non-overlapping categories:

1. **`shell_host_only`:** Only the root `orbit-shell.exe` Rust/Win32 native host process (`1` OS process).
2. **`complete_shell_process_tree`:** `orbit-shell.exe` **plus every descendant `msedgewebview2.exe` child/grandchild process** belonging to its process tree (browser, GPU, renderer, and utility subprocesses).
3. **`shell_tree_plus_dotnet_ipc_stub`:** `complete_shell_process_tree` **plus** `Orbit.P007.CoreIpcStub.exe` while actively connected over `\\.\pipe\Orbit.Core.P007.v1.<UserSid>`.

> **Scope Warning (`Part B3`, `Part J3`, `Part O6`):** None of these three categories represents the full future ORBIT application (which will add the resident Policy Broker, wake-word / Silero VAD / ASR pipeline, and on-demand workers). Shell-only and shell+stub numbers must **never** be presented as proof that the complete ORBIT product already passes whole-system `PERF-08`, `PERF-09`, or `PERF-10` gates.

---

## 2. Localized Windows PDH Collection Method (Index-Paired Per-PID)

This machine uses a **German** Windows OS performance-counter locale and runs multiple `msedgewebview2` instances inside a single process tree. To prevent localized counter failures and prevent duplicate `msedgewebview2` instance names from overwriting one another in dictionary lookups:

1. Counters are added exclusively via Win32 **`PdhAddEnglishCounterW`** (`pdh.dll`):
   - `\Process(*)\ID Process`
   - `\Process(*)\Working Set - Private`
   - `\Process(*)\Private Bytes`
   - `\Process(*)\% Processor Time`
2. Each `PdhCollectQueryData` snapshot retrieves `PDH_FMT_COUNTERVALUE_ITEM_W` arrays of identical cardinality and pairs `pidItems[i]`, `wsPrivateItems[i]`, `privateBytesItems[i]`, and `cpuItems[i]` **by array slot index `i`**, filtering strictly to the recursive descendant PID set of `orbit-shell.exe` (via `Win32_Process` `ParentProcessId` closure).
3. Whole-machine CPU percentage is normalized by `Environment.ProcessorCount` (`12` logical processors on the Intel Core i5-12450H): `raw_proc_time_sum / 12.0`.

---

## 3. Benchmarked Lifecycle States & Repetitions (`Part J3`, `Part O6`)

1. **Warm Startup (`n = 5` runs):** External process spawn timestamp to capsule `first_frame` and `interactive` telemetry marks (`ms`), plus total wall time to initial telemetry flush.
2. **Show / Hide / `TrySuspend` / `Resume` Transitions (`n = 20` cycles):** Measures `last_hide_latency_ms`, `ICoreWebView2_3::TrySuspend` completion (`is_successful` and `IsSuspended`), `last_resume_latency_ms` (`ICoreWebView2_3::Resume` + `SetIsVisible(true)`), and `last_show_latency_ms` (`SW_SHOWNOACTIVATE`).
3. **Visible Idle (`15 s` settled static rest, `15` PDH samples @ `1 Hz`):** Capsule visible at primary top-center after `> 15 s` idle quiescence (`0` RAF ticks/sec).
4. **Hidden Idle After `TrySuspend` (`20 s` settled, `15` PDH samples @ `1 Hz`):** Capsule hidden to System Tray with `ICoreWebView2Controller::put_IsVisible(FALSE)` + `ICoreWebView2_3::TrySuspend` completed and `30 Hz` cursor hit-test thread parked on `Condvar`.
5. **Gaming Mode (`D-021`) (`20 s` settled, `15` PDH samples @ `1 Hz`):** Gaming Mode enabled (`capsule_visible == false`, tray & global shortcut active).
6. **Resumed Visible Idle (`15 s` settled, `12` PDH samples @ `1 Hz`):** Capsule restored from Gaming Mode / suspended state to verify clean wakeup without memory leak or zombie renderers.
7. **Mission Control Open (`15 s` settled, `12` PDH samples @ `1 Hz`):** Both `"main"` capsule and `"mission-control"` window active simultaneously.
8. **Mission Control Closed (`15 s` settled, `12` PDH samples @ `1 Hz`):** `"mission-control"` destroyed while `"main"` remains resident, measuring WebView2 memory reclamation after closing secondary UI.
9. **Shell + `.NET 10` Named Pipe IPC Stub Active (`15 s` settled, `12` PDH samples @ `1 Hz`):** Both `orbit-shell.exe` and `Orbit.P007.CoreIpcStub.exe --serve` running and exchanging `Ping` / `GetCoreStatus` intents.
10. **`5-Minute` (`300 s`) Hidden / Suspended Idle Soak (`20` PDH samples @ `15 s` intervals):** Verifies zero memory leak, zero CPU creep, and instant responsiveness when resumed after 5 minutes in the tray.
11. **Orphan Process Verification:** After Tray `Exit ORBIT` (`--exit`), enumerates all running processes to confirm `0` remaining `orbit-shell.exe`, `0` child `msedgewebview2.exe`, and `0` `Orbit.P007.CoreIpcStub.exe` processes.
