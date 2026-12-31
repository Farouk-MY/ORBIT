# ORBIT Dual Cursor — Final Approach F Architecture

- **Date:** `2026-12-31`
- **Status:** Isolated PoC Architecture (`experiments/DualCursor/` on `feat/dual-cursor-research`)
- **Authorization Boundary:** Targeting how an action reaches a control (UIA / DOM / API) **never** authorizes the action. Production ORBIT requires Broker-issued capability tokens (`D-006`) for every side effect.

---

## 1. System Diagram

```mermaid
flowchart LR
    Planner["ORBIT Planner (Future)"] -->|"ActionIntent"| Broker["Policy Broker (Sole Authority, D-006)"]
    Broker -->|"CapabilityToken"| Arb["IInputArbitrator (State Machine + Epoch + Queue)"]

    subgraph DualCursor["Dual Cursor Subsystem — User-Mode (Zero Drivers / Zero SendInput)"]
        Arb --> Coord["Agent Coordinate & Trajectory Model"]
        Coord --> Overlay["Click-Through Overlay (WS_EX_NOACTIVATE | TOOLWINDOW | TRANSPARENT | LAYERED)"]
        Arb --> UIA["UIA Adapter (Invoke / Toggle / Value / Scroll) + Target Resolver"]
        Arb --> Guide["Fail-Closed Guide Mode / Copy Card"]
        Raw["RawInputMonitor (Primary, Dedicated HWND_MESSAGE Thread: Mouse + Kbd + PTP)"] -->|"Conservative Signal (incl. hDevice==0)"| Arb
        Hook["PassiveMouseMonitor (Supplemental Dedicated Thread, CallNextHookEx)"] -->|"Derived Flag Signal"| Arb
    end

    UIA -->|"Verified PID+HWND+Element (0 px User Cursor Move)"| Target["Target App"]
    UIA -->|"No Supported Pattern / Stale Element"| Guide
    User["Physical Mouse / Touchpad / Keyboard"] -->|"Normal OS Input (Never Blocked)"| Target
    EStop["Emergency Stop (Independent)"] -->|"Direct Stop"| Arb
    Gaming["Gaming Mode (D-021)"] -->|"Suspend + Block Resume"| Arb
```

---

## 2. Core Components

| Component | File | Responsibility & Safety Boundary |
|---|---|---|
| `InputArbitrator` | `InputArbitrator.cs` | 7-state machine (`Idle`, `AgentActive`, `UserTakeover`, `AgentPaused`, `Stopping`, `Stopped`, `Faulted`), atomic epoch counter, queued action cancellation, Gaming Mode suspension, logical-only flag clearing (**zero** synthetic `SendInput` releases), 7-stage QPC latency timestamps, **no auto-resume**. |
| `RawInputMonitor` | `RawInputMonitor.cs` | Primary passive monitor on a dedicated `HWND_MESSAGE` Win32 thread registering Mouse (`0x01/0x02`), Keyboard (`0x01/0x06`), and Precision Touchpad (`0x0D/0x05`) with `RIDEV_INPUTSINK`. Treats `hDevice == 0` conservatively (never discarded). Zero I/O/UI/UIA on message thread. |
| `PassiveMouseMonitor` | `PassiveMouseMonitor.cs` | Supplemental `WH_MOUSE_LL` on a dedicated message-loop thread. Uses only documented `LLMHF_INJECTED` / `LLMHF_LOWER_IL_INJECTED` (derived label `Derived_NotMarkedInjected_PossiblePhysical`, never alleging physical proof). Always calls `CallNextHookEx`. |
| `UiaTargetBackend` | `UiaTargetBackend.cs` | Target identity validation (`IsWindow`, `PID`, element lookup), epoch check immediately before pattern dispatch, real `Invoke`/`Toggle`/`Value`/`Scroll` patterns, `InFlightAtInterruption_Delivered` honesty if interrupted mid-COM call, fail-closed `GuideMode_UnsupportedTarget` & `TargetMismatch`. |
| `AgentOverlayWindow` | `AgentOverlayWindow.cs` | Non-activating, click-through transparent layered window (`0x080800A8`). Visual states: `ORBIT` (cyan/teal active + pulse ring), `ORBIT · DRAG` (held dot), `GUIDE MODE` (purple), `PAUSED · USER` (amber), `STOPPED` (slate), `FAULTED` (red). Never claims success when unsupported. |

---

## 3. Input-Origin Confidence Model

| Source Signal | Derived Confidence | Action Taken |
|---|---|---|
| `RawInput_Mouse_DeviceHandlePresent` / `Keyboard` | Unverified handle (no native injected bit in `RAWINPUTHEADER`) | Trigger conservative takeover |
| `RawInput_*_ZeroDeviceHandle_ConservativeTakeover` | Ambiguous (`hDevice == 0`; PTP or synthetic) | Trigger conservative takeover (never ignored) |
| `Derived_NotMarkedInjected_PossiblePhysical` | Derived (`LLMHF_INJECTED == 0`; not conclusive hardware proof) | Trigger supplemental fast takeover |
| `Derived_LLMHF_INJECTED` / `LOWER_IL` | Flagged injected | Do **not** treat as physical human input |
| `IMO_HARDWARE_OR_UIACCESS` (`TargetApp`) | May be hardware **or** `UIAccess=TRUE` injection | Log transparently; never claim sole physical proof |

---

## 4. Arbitration & In-Flight Semantics

1. Every new dispatch checks `TryDequeueForDispatch(expectedEpoch)` and `isEpochCurrent()` right before calling the UIA provider.
2. When user input arrives, state atomically moves `AgentActive → UserTakeover → AgentPaused`, epoch increments, pending queue clears, active `CancellationTokenSource` cancels, and only agent-owned logical flags clear (**zero** fake `SendInput` button releases).
3. **In-flight UIA call honesty:** A COM/UIA call already sent cross-process cannot be undone or rolled back; we mark it `InFlightAtInterruption_Delivered`, stop all subsequent work, never schedule dependent steps, and require **explicit resume**.
4. **Gaming Mode (`D-021`):** `SetGamingModeSuspended(true)` cancels queued work, enters `AgentPaused`, blocks `TryExplicitResume` until cleared, and still requires explicit resume afterward.

---

## 5. Future Extension Points (Not Implemented Here)

- `IBrowserDomAdapter` (Playwright / CDP for web apps)
- `IAppNativeApiAdapter` (Office/VS Code/Git/file APIs)
- `IGuideCardPresenter` (interactive copyable user action cards)
- Production Core IPC (`AgentCursorStateUpdated`, `AgentCursorUserTakeover`, `AgentCursorExplicitResume`, `AgentCursorStop`) behind Policy Broker capability tokens.
