# ORBIT — Computer Control Architecture

Requirements: FR-E01–E15, SR-01–03, SR-08.

## 1. Routing ladder

Pick the first rung that can do the action **and be verified**.

1. Application API or official integration
2. File or document library
3. Browser DOM and accessibility tree (Playwright)
4. Windows UI Automation patterns
5. Keyboard shortcut or command line
6. Vision (screenshot grounding)
7. Coordinate click, only with a fresh window and element check

The route and reason are logged (FR-E01).

## 2. Action contract

Every action carries: mission and agent IDs; target (path, window handle plus process, URL); precondition; effect class (read, reversible write, external, destructive); idempotency key; postcondition; timeout.

Loop: **observe → authorise (Broker) → act → verify → record.** Wait for conditions, never fixed sleeps. Two failed attempts on the same state means change route or ask.

## 3. Background and foreground

| Mode | How | Limits |
|---|---|---|
| Headless | Files, APIs, CLI | None on the desktop |
| Browser | Dedicated profile and contexts | Not your logged-in personal session |
| Background UIA | Invoke and Value patterns on a chosen window | Coverage varies per app; some controls need focus |
| Background input driver | Cua Driver candidate [S-07] | Reported gaps with Electron typing and scrolling on Windows [S-08]; audit before use |
| Foreground | Synthetic input on the visible desktop | One lease at a time |

Windows session isolation (MXC) is **not** a usable second desktop for GUI automation on current evidence: policies do not restrict it the way a sandbox would and community testing found UI Automation largely empty [S-05][S-06]. Re-check at each phase gate.

## 4. Foreground lease

`lease = {agent, window, expected-state hash, expiry ≤ 10 s, renewable}`

- Granted only by the Broker.
- Any physical keyboard or mouse input revokes it at once. Distinguishing physical from injected input (low-level hooks or raw input) is a P0-09 spike.
- ORBIT never retakes control by itself.
- A visible border or badge shows when ORBIT drives.
- No lease over a fullscreen game, the secure desktop, or an elevated window.

## 5. Emergency stop

Sources: hotkey (registered by the Broker), local stop keyword, tray, capsule. The Broker revokes all leases and tokens, then tells workers to cancel. It does not depend on the core, a model or the network (NFR-01).

## 6. Seeing the screen

- Default: no capture.
- Capture the target window only, with Windows.Graphics.Capture, for the duration of a step; DXGI Desktop Duplication is the fallback.
- Exclude password managers, banking and owner-listed apps; blur detected secret fields.
- "Look at my screen" is an explicit, visible, time-boxed request.
- Vision grounding goes through the Model Gateway. Candidates: Claude computer-use toolset, OpenAI computer use, Gemini computer use (desktop environment supported per docs [S-45]). Measure on real ORBIT tasks; vendor benchmark scores are not the selection criterion.

## 7. Point-and-say and dictation

At wake time, record the element under the pointer (UIA) and the foreground window. "Explain this", "rename this one" resolve from that snapshot, not from a later one. Dictation types into the focused field, previews long text, and refuses password fields.

## 8. Guide mode

Highlights and arrows drawn on a click-through overlay, with spoken explanation and no input. Disabled in games.

## 9. Coordinates and displays

Per-monitor DPI awareness from the first build; store element identity, not pixels; re-resolve after window move, resize or theme change.

## 10. Honest limits

UAC and secure desktop, elevated windows, DRM surfaces, CAPTCHAs, some games and custom-drawn canvases are handed back to the user with a plain explanation.

Long computer-use tasks still fail often: the best official binary score seen on OSWorld 2.0 was about 44% [S-11], and the benchmark is not Windows-native [S-10]. That is why ORBIT prefers deterministic routes and checks every result.
