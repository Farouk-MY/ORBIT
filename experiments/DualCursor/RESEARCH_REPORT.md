# ORBIT Dual Cursor — Primary-Source Research Report

- **Date:** `2026-12-31`
- **Status:** Isolated Research & Architecture Spike (`experiments/DualCursor/` on branch `feat/dual-cursor-research`; **NOT** integrated into `orbit-shell` / `P0-07`)
- **Scope:** Evaluate genuinely independent computer-control pointer designs on Windows 11 without kernel drivers, elevation, or global `SendInput` hijacking.

---

## 1. Evidence Classification Discipline

1. **[PUBLIC — OpenAI]** — Explicitly documented on OpenAI's official pages.
2. **[MICROSOFT — DOCS]** — Documented Win32 / Windows Driver / UI Automation behavior on Microsoft Learn.
3. **[OBSERVED — LOCAL]** — Directly measured in `experiments/DualCursor/` on Windows 11 Pro `26H2` (`Build 26300`, `1920 × 1080 @ 125%` DPI).
4. **[DEDUCTION]** — Engineering conclusion drawn strictly from documented OS constraints.
5. **[UNKNOWN]** — Proprietary internal details not publicly disclosed; **never assumed or presented as fact**.

---

## 2. OpenAI Skydive: Documented Facts vs. Unknown Internals

| Aspect | Classification | Finding |
|---|---|---|
| Live desktop video feed (not stop-and-start screenshots) | **[PUBLIC — OpenAI]** | Skydive streams a live desktop view (`https://openai.com/index/meet-skydive/`). |
| Visible real-time agent cursor | **[PUBLIC — OpenAI]** | Displays and moves its own cursor in real time (`https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows`). |
| Immediate user priority / interruption | **[PUBLIC — OpenAI]** | Moving the physical mouse or typing interrupts/overrides Skydive. |
| Stop controls & pacing | **[PUBLIC — OpenAI]** | Stop button in UI, `Escape` twice within 1 s (documented for macOS), `Action speed` (`Balanced` / `Deliberate`). |
| High-stakes pause | **[PUBLIC — OpenAI]** | Pauses before destructive/external actions (e.g., deleting files, sending messages). |
| Windows OS support | **[PUBLIC — OpenAI]** | Lists Windows 10 (`2004` / Build `19041+`) and Windows 11. |
| **Underlying Windows input mechanism** | **[UNKNOWN]** | OpenAI does **not** disclose whether Skydive uses a virtual driver, `SendInput` + overlay, UI Automation, or internal accessibility APIs. We make **no claim** about its proprietary internals. |

---

## 3. Fundamental Windows Cursor Constraint

**[MICROSOFT — DOCS] / [DEDUCTION]:** Standard Windows desktop sessions expose **one global system-tracked cursor** per desktop (`about-mouse-input`). Multiple mice merge into that single cursor. Neither user-mode apps nor kernel virtual HID mouse drivers (`VHF` + `KMDF`) create a second independent native Windows desktop cursor.

Achievable cleanly in pure user-mode without drivers or elevation:
- **Pointer A (User Cursor):** The unmodified native Windows system cursor.
- **Pointer B (ORBIT Agent Cursor):** Independent `(AgentX, AgentY)` coordinate/trajectory state rendered in a non-activating, click-through overlay (`WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED`), executing real target-bound **UI Automation** patterns (and later browser DOM/API adapters) **without moving Pointer A**.

---

## 4. Corrected Windows Input-Origin & Monitoring API Facts (`[MICROSOFT — DOCS]`)

| API / Struct | Documented Constants / Fields | Exact Meaning & Critical Limitations |
|---|---|---|
| `MSLLHOOKSTRUCT` (`WH_MOUSE_LL`) | **`LLMHF_INJECTED`** (`0x1`), **`LLMHF_LOWER_IL_INJECTED`** (`0x2`) | Only these two flags are documented. **There is NO Windows constant named `LLMHF_PHYSICAL_UNINJECTED`** (removed from our PoC). An unflagged event (`flags & LLMHF_INJECTED == 0`) is a derived signal — **not** conclusive proof of physical hardware. |
| `INPUT_MESSAGE_ORIGIN_ID` (`GetCurrentInputMessageSource`) | `IMO_UNAVAILABLE` (`0x0`), **`IMO_HARDWARE`** (`0x1`), `IMO_INJECTED` (`0x2`), `IMO_SYSTEM` (`0x4`) | Valid only while dispatching queued window messages. **Microsoft documents that `IMO_HARDWARE` can refer to hardware input OR input injected by an app with `UIAccess = TRUE`.** Do not treat `IMO_HARDWARE` alone as conclusive physical human proof. |
| Raw Input (`WM_INPUT`, `RAWINPUTHEADER`, `GetRawInputData`) | `RIM_TYPEMOUSE`, `RIM_TYPEKEYBOARD`, `RIM_TYPEHID`, `hDevice` | **Primary passive monitor** (`RIDEV_INPUTSINK` on dedicated `HWND_MESSAGE` thread). Covers mouse, keyboard, and Precision Touchpad (`0x0D/0x05`). **`RAWINPUTHEADER` has no native injected flag**, and **`hDevice` can be `0` (`NULL`) for Precision Touchpads** — never discard `hDevice == 0`; trigger takeover conservatively. |
| Low-level hooks (`WH_MOUSE_LL`, `WH_KEYBOARD_LL`) | `CallNextHookEx`, timeout removal warning | Supplemental fast signal only on a **dedicated message-loop thread**. Callback must stay minimal (zero I/O, zero UI, zero UIA, zero blocking locks) and always call `CallNextHookEx`. Windows can silently remove slow hooks. |

---

## 5. Approaches Evaluated (`A–F`)

| Approach | Summary | Decision |
|---|---|---|
| **A. `SendInput` / `MOUSEINPUT`** | Warps the single shared user cursor; blocked by UIPI; cross-window leakage risk (`P0-09`) | **Rejected as primary** (forbidden in Dual Cursor PoC) |
| **B. Raw Input (`WM_INPUT`)** | Passive device monitor (mouse, keyboard, PTP); read-only; no native injected flag | **Adopted as primary passive monitor** |
| **C. Virtual HID Framework (`VHF` + `KMDF`)** | Kernel driver; WHQL signing/`testsigning` + admin elevation; **still feeds the single OS cursor** | **Rejected** (no driver/elevation permitted) |
| **D. Microsoft UI Automation** | Programmatic `Invoke`, `Toggle`, `Value`, `Selection`, `Scroll` — **0 px user cursor movement** | **Adopted as primary desktop actuator** |
| **E. Independent Agent Coordinate/Overlay** | Software `(AgentX, AgentY)` + click-through visual pointer | **Adopted as visual/state layer** (must pair with real backend) |
| **F. Hybrid User-Mode Architecture** | **E + D + B (+ supplemental `WH_MOUSE_LL`) + `IInputArbitrator` + fail-closed Guide Mode / Copy Card** | **RECOMMENDED** |

---

## 6. Official Sources Verified (`2026-12-31`)

1. OpenAI — *Meet Skydive*: https://openai.com/index/meet-skydive/
2. OpenAI Help — *Using Skydive on Mac and Windows*: https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows
3. `MSLLHOOKSTRUCT`: https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-msllhookstruct
4. `INPUT_MESSAGE_ORIGIN_ID`: https://learn.microsoft.com/en-us/windows/win32/api/winuser/ne-winuser-input_message_origin_id
5. `GetCurrentInputMessageSource`: https://learn.microsoft.com/en-us/windows/desktop/api/winuser/nf-winuser-getcurrentinputmessagesource
6. Raw Input & `RAWINPUTHEADER`: https://learn.microsoft.com/en-us/windows/win32/inputdev/about-raw-input · https://learn.microsoft.com/en-us/windows/desktop/api/winuser/ns-winuser-rawinputheader
7. `LowLevelMouseProc` / `LowLevelKeyboardProc`: https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelmouseproc · https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc
8. About Mouse Input: https://learn.microsoft.com/en-us/windows/win32/inputdev/about-mouse-input
9. Virtual HID Framework (`VHF`): https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/virtual-hid-framework--vhf-
10. UI Automation Control Patterns: https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-controlpatternsoverview
