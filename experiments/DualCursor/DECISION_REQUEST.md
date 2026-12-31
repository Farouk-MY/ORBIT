# ORBIT Dual Cursor — Owner Decision Request

- **Date:** `2026-12-31`
- **Branch:** **`feat/dual-cursor-research`** *(strictly separate from merged `P0-07` PR #2; NOT merged into `main`)*

---

## 1. Proposed Owner Decision

Adopt **Approach F — Hybrid User-Mode, UIA-first, Independent Visual Agent Cursor** as ORBIT's future computer-control pointer direction (not yet integrated into `orbit-shell` or Phase 1).

## 2. What Is Supported Today (Proven in Isolated PoC)

- Independent cyan/teal visual Agent Cursor (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED`, `0x080800A8`) moving smoothly at `59.4–60.3 Hz` (`60 Hz`) and `116.1–119.7 Hz` (`120 Hz`) with **`0 px`** drift on the user's real Windows cursor.
- Target-bound separate-process **UI Automation** (`Invoke`, `Toggle`, `Value`, `Scroll`) verified externally (`3/3` repeatable Release runs, `0` warnings/`0` errors, `0` orphans).
- Fail-closed **Guide Mode / Copy Card** behavior when targeting custom non-UIA Canvas controls or stale/invalid HWNDs (zero `SendInput` fallback).
- Primary **Raw Input** passive monitor (`Mouse`, `Keyboard`, `Precision Touchpad` all registered on dedicated `HWND_MESSAGE` thread, conservative `hDevice == 0` handling) + supplemental dedicated-thread `WH_MOUSE_LL` (`CallNextHookEx` always) + 7-state `IInputArbitrator` with epoch cancellation, Gaming Mode suspension, logical-only flag clearing, and **no auto-resume**.

## 3. What Is NOT Supported or NOT Yet Proven

- **Not a second native Windows kernel cursor:** Windows exposes one system-tracked cursor per desktop.
- **No universal drag-and-drop or custom Canvas actuation:** Apps without UIA/DOM/API exposure fail closed to Guide Mode / Copy Card.
- **Attended physical mouse, Precision Touchpad, and keyboard takeover (`DC-P01..DC-P10`)** remain **`NOT TESTED`** until the owner runs `--interactive-demo` physically (internal simulated latency `0.46–0.52 ms` is never conflated with physical proof).
- **No Broker/IPC production integration:** Remains an isolated research spike until authorized in a future milestone after Gate `G0`.

## 4. Why Approach F Is Safer Than `SendInput` / `VHF`

- Leaves Pointer A (the user's real Windows cursor) completely unmodified during normal operation.
- Avoids `SendInput` cross-window focus-switch leakage (`P0-09`).
- Requires **zero kernel drivers**, **zero WHQL signing**, **zero `bcdedit` changes**, **zero admin elevation**, and **zero new NuGet packages**.
- Respects UIPI and Policy Broker authorization boundaries (`D-006`).

## 5. Future Extension Paths (Not Implemented)

1. Playwright / CDP DOM adapter for browsers.
2. Native app/file APIs (Office, VS Code, Git).
3. Interactive Guide Card UI with one-click copyable instructions.
4. Core IPC wiring under Policy Broker capability tokens after Gate `G0`.
