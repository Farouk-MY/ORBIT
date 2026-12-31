# ORBIT Dual Cursor — Final Prototype Verification Results

- **Date:** `2026-12-31`
- **Environment:** Windows 11 Pro `26H2` (Build `26300`), `.NET SDK 10.0.405` (`0` new NuGet packages), `1920 × 1080 @ 125%` DPI (`120 DPI`), non-elevated
- **Build Result:** `Orbit.DualCursor.TargetApp` & `Orbit.DualCursor.Poc` — **`0` warnings / `0` errors** (`TreatWarningsAsErrors=true`), **`0` new dependencies**, **`0` kernel drivers**, **`0` orphans**.
- **Repeatable Run Evidence (3 independent Release runs, historical `auto_verify_results.json` preserved):**
  - [20261231_024534_run1/auto_verify_results.json](evidence/runs/20261231_024534_run1/auto_verify_results.json)
  - [20261231_024534_run2/auto_verify_results.json](evidence/runs/20261231_024534_run2/auto_verify_results.json)
  - [20261231_024534_run3/auto_verify_results.json](evidence/runs/20261231_024534_run3/auto_verify_results.json)
- **Clean Renders (`evidence/v2/`):**
  - [target_app_after_uia.png](evidence/v2/target_app_after_uia.png)
  - [agent_cursor_active.png](evidence/v2/agent_cursor_active.png)
  - [agent_cursor_guide.png](evidence/v2/agent_cursor_guide.png)
  - [agent_cursor_paused_takeover.png](evidence/v2/agent_cursor_paused_takeover.png)
  - [agent_cursor_stopped.png](evidence/v2/agent_cursor_stopped.png)

---

## 1. API Monitoring & Overlay Verification (All 3 Runs)

| Property | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| `AllAutomatedPassed` | **`true`** (`10/10`) | **`true`** (`10/10`) | **`true`** (`10/10`) |
| `OverlayExStyleHex` | `0x080800A8` | `0x080800A8` | `0x080800A8` |
| `RawInput` (Mouse / Keyboard / PTP `0x0D/0x05`) | **`True / True / True`** | **`True / True / True`** | **`True / True / True`** |
| Supplemental `WH_MOUSE_LL` (dedicated thread) | **`True`** | **`True`** | **`True`** |
| `RawDroppedPackets` | `0` | `0` | `0` |
| `60 Hz` trajectory (drift) | `59.4 Hz`, p50 `15.14 ms`, p95 `26.98 ms` (`0 px`) | `59.7 Hz`, p50 `14.05 ms`, p95 `28.24 ms` (`0 px`) | `60.3 Hz`, p50 `15.71 ms`, p95 `28.76 ms` (`0 px`) |
| `120 Hz` trajectory (drift) | `116.1 Hz`, p50 `9.41 ms`, p95 `16.10 ms` (`0 px`) | `119.7 Hz`, p50 `7.02 ms`, p95 `14.15 ms` (`0 px`) | `117.5 Hz`, p50 `7.21 ms`, p95 `17.21 ms` (`0 px`) |
| Simulated Takeover (detect / trans / qCancel / total) | `0.3923 / 0.3938 / 0.3987 / 0.5135 ms` | `0.3941 / 0.3951 / 0.4013 / 0.5181 ms` | `0.3666 / 0.3672 / 0.3717 / 0.4633 ms` |
| Post-run orphans | `0` | `0` | `0` |

---

## 2. Test Matrix Separated by Evidence Category

### `AUTOMATED PASS` (`3/3` runs)
- `UIA_InvokePattern_Button` (`externalVerified=True`, `0 px` user cursor drift, `UIA_Invoke`)
- `UIA_TogglePattern_CheckBox` (`Off → On`, `externalVerified=True`, `0 px` drift, `UIA_Toggle`)
- `UIA_ValuePattern_TextInput` (`readBackLen=33`, `externalVerified=True`, `0 px` drift, `UIA_Value`)
- `UIA_ScrollPattern_ListBox` (`TopIdx 0 → 7`, `externalVerified=True`, `0 px` drift)
- `Negative_CustomCanvas_FailClosed_GuideMode` (`Delivered=false`, `GuideMode_UnsupportedTarget`, zero `SendInput`, `0 px` drift)
- `Negative_StaleTarget_TargetMismatch` (`Delivered=false`, `TargetMismatch`)
- `NoAutoResume_AfterTakeover` (`TryBeginAction` returned `false`)
- `GamingMode_SuspendsAndRequiresExplicitResume` (`blockedWhileGaming=True`, `resumedAfterClear=True`)
- `EmergencyStop_ReleasesFlagsAndStops` (`Stopped`, zero held flags, zero `SendInput`)
- `Simulated_Takeover_QueueCancel_EpochRace` *(SIMULATED internal trigger — NOT physical hardware proof)*: `staleDequeued=False`, queue cleared `5 → 0`, logical drag flag cleared cleanly, `total = 0.4633–0.5181 ms`

### `PHYSICAL PASS`
- *(None yet — unattended automation cannot generate real human mouse, touchpad, or keyboard events.)*

### `NOT TESTED` (Requires Attended Owner Execution)
- `DC-P01..DC-P10` Physical mouse takeover (move, left/right/double click, wheel, side button, drag, hold, pending UIA, no auto-resume)
- Precision Touchpad physical takeover (`hDevice == 0` conservative handling ready & registered `True`)
- Physical keyboard takeover (ordinary key, modifier, typing, Escape, consecutive keys; Raw Input keyboard registered `True`)
- **Command to execute attended test:**
  `experiments\DualCursor\Orbit.DualCursor.Poc\bin\Release\net10.0-windows\Orbit.DualCursor.Poc.exe --interactive-demo`
  Click **Start Sweep (4s)**, interact physically with mouse/touchpad/keyboard, then click **Save Log JSON**.

### `FAIL` / `BLOCKED BY ENVIRONMENT`
- None in the automated suite. Generic drag-and-drop on non-UIA/custom Canvas apps is intentionally **unsupported** (fails closed to Guide Mode / Copy Card).

---

## 3. Forbidden Pattern Audit

- `SendInput`: **0 calls** in `experiments/DualCursor/` source code.
- `mouse_event`: **0 calls** in `experiments/DualCursor/` source code.
- `SetCursorPos`: **0 calls** in `experiments/DualCursor/` source code.
- `LLMHF_PHYSICAL_UNINJECTED`: **0 occurrences** (removed completely).
- `VHF` / `KMDF` driver code or elevation: **0**.
