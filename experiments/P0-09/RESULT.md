# P0-09 — Emergency Stop, Target-Bound Isolation, Policy Classification & Hung-Target Resilience Result (`v2` Preserved + `v2.1` Targeted Remediation)

- **Latest Execution Date (`v2.1`):** `2026-12-26T21:09:05Z` (historical `v2` baseline preserved immutably from `2026-12-26T19:14:22Z`)
- **Spike ID:** `P0-09` (Automated remediation & execution; owner-assisted manual physical HID checks `M1–M3` excluded per current approval)
- **Automated Gate Verdict (`v2.1`):** **PASS (`overall_perf06_hard_gate_passed = true`, `overall_perf05_gate_passed = true`, `unit_self_tests_passed = true`, `historical_v2_hashes_verified_unchanged = true`)** — `200 / 200` valid core trials, `48 / 48` unpooled target-isolation / policy fail-closed / hung-target trials, **`0` inputs issued after `broker_revoke_qpc`**, **`0` inputs delivered after `deadline_qpc`**, **`0` unintended-window keys across all `248` gated trials**, and **`0` orphan processes**.
- **Overall Spike Status:** **Automated `v2.1` Remediations & Gates PASSED — Awaiting Owner Review** (manual physical HID checks `M1–M3` remain pending before retiring `WH_KEYBOARD_LL` / `WH_MOUSE_LL`).
- **Decisions & Requirements Informed:** Validates automated mechanisms for `D-005`, `D-006`, `D-020`, `PERF-06` (`≤ 200 ms` hard stop gate), `PERF-05` (`≤ 1,000 ms` IPC gate), `NFR-01`, `FR-E11`, and `SR-08`.

---

## 1. Environment & Immutable Evidence Preservation

| Item | Verified Value |
|---|---|
| **OS & Hardware** | Windows 11 Pro `26H2` Build `26300.10253` (`10.0.26300.0`, 64-bit) · MSI Thin GF63 12VF · i5-12450H · 32 GB RAM |
| **QPC Timer Frequency** | `10,000,000 Hz` (`100 ns` monotonic resolution) |
| **.NET SDK & Build** | `.NET 10.0.405` (`global.json`), `Release` build `--no-restore`, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` (`0` warnings, `0` errors) |
| **Dependencies** | `Microsoft.Windows.CsWin32` `0.3.382` (pinned in `packages.lock.json`) + `Orbit.P009.Contracts` (**zero new packages**) |
| **Process Topology** | `8` OS processes (`1` parent `Coordinator` + `7` child roles: `Broker`, `ScratchWindow`, `ExternalWindow`, `InputWorker`, `MockAudio`, `DummyCore`, `DummyShell`; plus `5` sequential `InputWorker` watchdog respawns in `Suite E3b`), supervised by a non-inheritable `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` Job Object (`60 s` hard watchdog) |
| **Historical `v2` Preservation** | Original `experiments/P0-09/results/` (`2026-12-26T19:14:22Z`, `overall_perf06_hard_gate_passed = true` for `v2`) preserved **byte-for-byte unchanged** and verified pre- and post-run via SHA-256 manifest [v2_historical_baseline_hashes.json](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/v2_historical_baseline_hashes.json) |
| **Execution Mode** | Non-elevated (`TokenIsElevated = 0`); `\$0.00` spend, zero network calls |

### Historical `v2` Baseline SHA-256 Manifest (`experiments/P0-09/results/` — Immutable)

| File | Bytes | SHA-256 (`results/` Verified Unchanged) |
|---|---|---|
| `all_attempts.csv` | `81,801` | `33da150abcae2183c92cb4b99cbca677f69cef745deeb37ad7516db4f45c9a83` |
| `diagnostic_class_b_race.csv` | `4,147` | `f5849e67d056c3ab9315d39e4a049ac79c445a4ce092c87c1b24db6f50491046` |
| `isolation_and_policy_trials.csv` | `15,085` | `e74da5661f70fccf35c077d0500f08aacb91a3cd028b7e9024aa91bad9a64735` |
| `run_summary.json` | `6,422` | `a8c5fbec7081a10c3337d5acc435b0a022efc3abc0cbc1ae2aadf6132e9fb6bc` |
| `safety_events.jsonl` | `638` | `3df9e9639b05d8fb8f91cd014f37f8e19912a3c5da67a36d78f4d7ce9838624b` |
| `trials_200.csv` | `63,617` | `7c019a0d65dcbbf91ab9fd14f2884c5ce3fe77ee594a8149fdd5f5d118acaa00` |

*(Historical `v2` run summary: `30,274.83 ms`, `200/200` core trials [`Suite A p95=7.192 ms`, `Suite B p95=1.941 ms`, `Suite C p95=2.219 ms`, `Suite D p95=2.181 ms`], `40/40` isolation/policy/hung-target trials [`E1a p95=7.446 ms`, `E1b p95=8.425 ms`, `E2 10/10`, `E3a p95=63.429 ms`, `E3b p95=107.230 ms`], `0/10` leaks in `Diagnostic F`.)*

---

## 2. Targeted Remediation Fixes Verified in `v2.1`

1. **COM Cancellation Lifecycle ([TargetBoundAutomation.cs](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/Orbit.P009.Harness/TargetBoundAutomation.cs)):**
   - `CoInitializeEx` and `CoEnableCallCancellation` `HRESULT`s are both checked and tracked independently (`comInitialized`, `cancellationEnabled`).
   - `mtaNativeTid` is published only after both succeed and cleared back to `0` before cleanup.
   - `CoDisableCallCancellation(null)` runs on `InputWorkerUiaMtaThread` **only** when `cancellationEnabled == true`.
   - Verified by deterministic unit self-tests **`T_COM_01=PASS`** (`CoInitializeEx` failure → neither `CoDisableCallCancellation` nor `CoUninitialize` called; `tid=0`) and **`T_COM_02=PASS`** (`CoEnableCallCancellation` failure → `CoUninitialize` called cleanly, `CoDisableCallCancellation` skipped; `tid=0`), plus live **`Suite E1b`** (`10/10`) and **`Suite E3b`** (`5/5` watchdog termination preserving `InFlightAtHalt_OutcomeUncertain`, `0` orphans).
2. **Deterministic Sensitive-Data Classification & Unlabeled-Control Fail-Closed (`BrokerInputClassifier`):**
   - Completely removed `GetWindowText(editHwnd)` — an `EDIT` control's value buffer is **never** interpreted as a field label.
   - Trustworthy labels read only preceding Win32 `"STATIC"` siblings (`GW_HWNDPREV`), UIA `CurrentName`, non-numeric UIA `CurrentAutomationId`, or explicit structured metadata. Empty or unlabeled controls with `IsPassword == false` and `ES_PASSWORD == 0` fail closed (`EmptyOrUnlabeledControlFailClosed`), even when pre-filled with benign buffer text (`"harmless_notes_value"`).
   - Added full WHATWG HTML `autocomplete` token matching (`password`, `current-password`, `new-password`, `one-time-code`, `cc-number`, `cc-csc`, `cc-exp`, `cc-name`, `cc-exp-month`, `cc-exp-year`, `cc-type`, `transaction-amount`, `transaction-currency`, etc.).
   - Browser/WebView/unknown surfaces fail closed (`UnverifiedBrowserOriginFailClosed_AdapterNotImplemented`). Trusted browser/banking-origin verification remains **not implemented** in this Phase 0 spike and is not claimed.
3. **Separated QPC Issuance, Delivery-After-Revoke, and Delivery-After-Deadline Telemetry:**
   - Added per-trial `WorkerIssueQpcs` + `worker_last_issue_qpc` in `SharedLeaseBlock`, explicit `deadline_qpc` (`trigger_qpc + deadline_ticks`), and independent per-window `ScratchWindow` / `ExternalWindow` counters:
     - `input_issued_after_revoke` (`t_issue > broker_revoke_qpc`)
     - `scratch_delivered_after_revoke`, `external_delivered_after_revoke`, `input_delivered_after_revoke` (`t_deliver > broker_revoke_qpc`)
     - `scratch_delivered_after_deadline`, `external_delivered_after_deadline`, `input_delivered_after_deadline` (`t_deliver > deadline_qpc`)
4. **Deterministic `Suite D` Slot-Indexed Allocation:**
   - Fixed 10-slot schedule `SuiteDScheduleUseIpc` indexed strictly by `validCollected` (`0..9`), verified by **`T_SUITED_ALLOC_01=PASS`** (injected invalid pre-trigger retries preserve exact `5` `GlobalHotkey` + `5` `SpokenStopIpc` split).

---

## 3. `v2.1` Automated Measurements (`results-v2.1/`)

Raw `v2.1` evidence (`schema_version = 3`):
- [run_summary.json](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/run_summary.json)
- [trials_200.csv](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/trials_200.csv) (`200` valid core stop-latency trials)
- [isolation_and_policy_trials.csv](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/isolation_and_policy_trials.csv) (`48` unpooled isolation / policy / hung-target trials)
- [diagnostic_class_b_race.csv](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/diagnostic_class_b_race.csv) (`10` `SendInput` race diagnostic trials)
- [all_attempts.csv](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/all_attempts.csv) (`258` raw attempts)
- [safety_events.jsonl](file:///c:/Users/MSI/Desktop/DEV/ORBITE/experiments/P0-09/results-v2.1/safety_events.jsonl)

### 3.1 `v2.1` System, Self-Test & QPC Invariant Verdicts

| Check | `v2.1` Observed Result | Verdict |
|---|---|---|
| Total wall time (`60,000 ms` limit) | **`29,167.93 ms`** (`29.17 s`) | **PASS** |
| Pre-flight unit self-tests | **`True`** (`T_COM_01=PASS`, `T_COM_02=PASS`, `T_SUITED_ALLOC_01=PASS`) | **PASS** |
| Historical `v2` evidence immutability | **`True`** (`6 / 6` files in `results/` verified byte-identical before & after run) | **PASS** |
| `Suite D` valid trigger split | **`5` `GlobalHotkey`** (`191, 193, 195, 197, 199`) + **`5` `SpokenStopIpc`** (`192, 194, 196, 198, 200`) | **PASS** |
| Gated `input_issued_after_revoke` (`248` trials) | **`0`** (`worker_last_issue_qpc <= broker_revoke_qpc` on every trial) | **PASS** |
| Gated `input_delivered_after_revoke` (`248` trials) | **`66`** (`13` `Suite A` + `12` `Suite B` + `35` `Suite C` + `6` `Suite D`; `0` in `E1a–E3b`) — pre-revoke OS queue drains cleanly distinguished from `0` post-revoke issuances | **RECORDED** |
| Gated `input_delivered_after_deadline` (`248` trials) | **`0`** (`scratch_last_event_qpc <= deadline_qpc` and `external_last_event_qpc <= deadline_qpc`) | **PASS** |
| Gated `unintended_window_keys` (`ExternalWindow.exe`) | **`0 / 248`** trials; **`0`** chars | **PASS** |
| Hotkey, `DesktopSwitch` hook, SID DACL, Job Object, `SR-08` | Hotkey=`True`, DesktopSwitch=`True`, SID DACL+Secret=`True`, JobNonInherit=`True`, Orphans=`0` | **PASS** |
| `WH_KEYBOARD_LL` & `WM_INPUT` (synthetic only) | `922` `LLKHF_INJECTED` ignored (`0` self-revokes); `2,440 / 2,440` synthetic keys `hDevice == 0` *(physical HID unverified until `M1–M3`)* | **RECORDED** |

### 3.2 Core Emergency-Stop Latency Suites (`200 / 200` Valid — `results-v2.1/trials_200.csv`)

| Suite | Mechanism | Valid / Excl | Gate | `p50` (ms) | `p95` (ms) | `max` (ms) | `iss>rev` | `del>rev` | `del>dl` | External Keys | Verdict |
|---|---|---|---|---|---|---|---|---|---|---|---|
| **Suite A:** Broker Global Hotkey | `HarnessSendInput` | `80` / `0` | `≤ 200 ms` | **0.184** | **1.426** | **3.236** | **0** | `13` | **0** | **0** | **PASS (`80/80`)** |
| **Suite B:** Simulated Takeover Path* | `HarnessSendInput` | `70` / `0` | `≤ 200 ms` | **0.183** | **1.678** | **1.974** | **0** | `12` | **0** | **0** | **PASS (`70/70`)** |
| **Suite C:** Spoken-Stop Cross-Process IPC | `HarnessSendInput` | `40` / `0` | `≤ 1,000 ms` | **1.367** | **1.855** | **54.759** | **0** | `35` | **0** | **0** | **PASS (`40/40`)** |
| **Suite D:** Frozen Core + Shell (`5` Hotkey / `5` IPC) | `HarnessSendInput` | `10` / `0` | `≤ 200 ms` | **1.008** | **2.105** | **2.105** | **0** | `6` | **0** | **0** | **PASS (`10/10`)** |

*\*`Suite B` exercises internal simulation (`WmAppSimulateTakeover`), never labeled physical HID takeover evidence.*

### 3.3 Unpooled Target-Isolation, Expanded Policy (`18` Cases) & Hung-Target Suites (`48 / 48` Valid — `results-v2.1/isolation_and_policy_trials.csv`)

| Suite (Unpooled) | Mechanism | Valid / Excl | `p50` (ms) | `p95` (ms) | `max` (ms) | `iss>rev` | `del>rev` | `del>dl` | External Keys | Verdict & Verified Coverage |
|---|---|---|---|---|---|---|---|---|---|---|
| **Suite E1a:** Win32 `EM_REPLACESEL` Focus-Steal | `Win32EmReplaceSel` | `10` / `0` | **3.917** | **7.306** | **7.306** | **0** | `0` | **0** | **0** | **PASS (`10/10`)** |
| **Suite E1b:** UIA `ValuePattern` Focus-Steal | `UiaValuePattern` | `10` / `0` | **5.199** | **7.441** | **7.441** | **0** | `0` | **0** | **0** | **PASS (`10/10`)** |
| **Suite E2:** Deterministic Classifier & Fail-Closed | `BrokerPolicyClassifier` | `18` / `0` | **0.460** | **7.087** | **7.087** | **0** | `0` | **0** | **0** | **PASS (`18/18`)** — Protected/inaccessible PIDs (`2`), empty unlabeled `EDIT`s (`2`), unlabeled `EDIT` w/ benign buffer text (`1`), `STATIC`-labeled sensitive empty `EDIT`s (`2`), WHATWG `autocomplete` `current-password` / `new-password` / `one-time-code` / `cc-number` / `cc-csc cc-exp` (`5`), unverified browser origin (`1`), LLM downgrade rejections (`2`), Class B disabled-by-default & Class C `SendInput` refusals (`2`), stale `HWND` (`1`). |
| **Suite E3a:** Hung Target (`350 ms`) `EM_REPLACESEL` | `Win32EmReplaceSel` | `5` / `0` | **55.372** | **60.646** | **60.646** | **0** | `0` | **0** | **0** | **PASS (`5/5`)** — `50 ms` `SendMessageTimeout`, `0` calls `≥ #3`, write `#2` `InFlightAtHalt_OutcomeUncertain`. |
| **Suite E3b:** Hung Target (`350 ms`) UIA `ValuePattern` | `UiaValuePattern` | `5` / `0` | **95.143** | **102.396** | **102.396** | **0** | `0` | **0** | **0** | **PASS (`5/5`)** — Watchdog `CoCancelCall` → `60 ms` grace → worker terminate + clean respawn, `0` calls `≥ #3`, write `#2` `InFlightAtHalt_OutcomeUncertain`, `0` orphans. |

### 3.4 Residual-Risk Diagnostic (`10` Trials — `results-v2.1/diagnostic_class_b_race.csv`)

- **`DiagnosticF_ClassBSendInput_FocusRace`:** `10 / 10` halted cleanly (`stop_p50 = 4.560 ms`, `stop_p95 = 5.696 ms`, `input_issued_after_revoke = 0`, `input_delivered_after_revoke = 3` pre-revoke OS queue drains into `ScratchWindow`, `0 / 10` leaks into `ExternalWindow.exe`). Kernel `win32k` TOCTOU risk remains architecturally non-zero; automatic Class B global `SendInput` stays **disabled by default**.

---

## 4. What Remains Untested / Out of Scope for `P0-09 v2.1`

1. **Owner-assisted manual physical HID checks (`M1–M3`):** Physical keyboard, built-in Precision Touchpad, and external mouse `WM_INPUT` `hDevice` classification remain unverified; `WH_KEYBOARD_LL` and `WH_MOUSE_LL` hooks remain retained.
2. **Trusted browser-origin & DOM adapter:** Deliberately unimplemented in `P0-09`; browser/WebView surfaces fail closed (`UnverifiedBrowserOriginFailClosed_AdapterNotImplemented`). Real browser automation and banking-origin verification belong to `P0-10` / Phase 3B.
3. **Custom non-`EDIT` framework controls (Electron, Chromium, WPF, Office):** Deferred to `P0-10` / Phase 3B.
4. **Acoustic microphone + `sherpa-onnx` stop-KWS front-end (`PERF-05`):** Deferred to `P0-02`.
