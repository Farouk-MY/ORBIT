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

### `PHYSICAL PASS` (Owner-Attended `--interactive-demo`, `2026-12-31T13:21:35Z`)
- Raw evidence: [physical_takeover_log.json](evidence/physical_takeover_log.json)
- Raw Input totals recorded during attended run: `RawMouseEvents = 2,696`, `RawTouchpadEvents = 681`, `RawZeroDeviceHandleEvents = 430` *(confirms Microsoft's `hDevice == 0` Precision Touchpad documentation on laptop hardware)*, `RawKeyboardEvents = 4`.
- **`9` real physical takeover transitions recorded (`0` missed, `0` auto-resumes):**
  - Precision Touchpad (`RawInput_PrecisionTouchpad_DeviceHandlePresent`): `0.1666 ms`, `0.2774 ms`
  - Physical Keyboard (`RawInput_Keyboard_DeviceHandlePresent`): `0.0050 ms`, `0.3220 ms`
  - Physical Mouse (`RawInput_Mouse_DeviceHandlePresent`): `0.0238 ms`
  - Supplemental `WH_MOUSE_LL` (`Derived_NotMarkedInjected_PossiblePhysical`): `0.0108 ms`, `0.0237 ms`, `0.0639 ms`, `0.1063 ms`
- **Physical Latency Summary (`n = 9`):** p50 = **`0.0639 ms`**, p95 = **`0.3220 ms`**, max = **`0.3220 ms`** (target: p95 `<= 50 ms`, max `<= 100 ms`).

### `NOT TESTED` (Specific Individual Sub-Gesture Tags Not Logged Separately)
- Individual sub-gesture labels within `DC-P01..DC-P10` (e.g. physical side-button `DC-P06` if hardware lacks side buttons, or separate double-click vs wheel tags) were not tagged individually in the interactive log JSON beyond device/source family.

### `FAIL` / `BLOCKED BY ENVIRONMENT`
- None in the automated suite. Generic drag-and-drop on non-UIA/custom Canvas apps is intentionally **unsupported** (fails closed to Guide Mode / Copy Card).

---

## 3. Forbidden Pattern Audit

- `SendInput`: **0 calls** in `experiments/DualCursor/` source code.
- `mouse_event`: **0 calls** in `experiments/DualCursor/` source code.
- `SetCursorPos`: **0 calls** in `experiments/DualCursor/` source code.
- `LLMHF_PHYSICAL_UNINJECTED`: **0 occurrences** (removed completely).
- `VHF` / `KMDF` driver code or elevation: **0**.
