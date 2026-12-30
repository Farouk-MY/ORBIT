# ORBIT — Final UX and Voice Design

Requirements: FR-U01–U07, FR-V01–V14.

## 1. Visual references

![Owner's reference](../assets/orbit-ui-reference-original.webp)

![Generated concept](../assets/orbit-ui-concept-generated.png)

The owner's reference is the primary contract for shape: a frosted outer capsule, a dark inner core holding an iridescent orb and a white waveform, one control on the left and two switches on the right.

| Reference element | ORBIT meaning |
|---|---|
| Left house icon | Open Mission Control |
| Dark core with orb and waveform | State and voice level |
| Upper switch | Microphone / wake listening |
| Lower switch | Gaming Mode |

Settings, collapse and close appear on hover or keyboard focus only.

Changes to the generated concept:

| In the concept | Decision | Reason |
|---|---|---|
| Capsule about 45% of screen width | 360 × 72 logical px maximum | "Compact"; a laptop at 125% scaling has little room |
| Agent panel always visible | On demand only | Conflicts with the clutter rule |
| ORBIT in the taskbar | Tray only | Background product |
| Agent status shown by green dots | Shape plus label plus colour | Colour alone is not accessible |
| Second large microphone button in the middle | Orb is the button | Duplicate control |
| Third-party app logos | Illustration only; never ship them | Trademarks |

## 2. Placement

- Default: hidden when idle (tray icon only). Optional 44 px resting orb.
- On wake: top-centre of the monitor with the foreground window, 8 px below the edge.
- A top-centre capsule covers browser tabs and title bars. So it auto-collapses to the orb 4 s after it stops needing attention, can be dragged anywhere, and remembers the position per monitor.
- Never takes focus (no-activate window), never appears in Alt-Tab, passes clicks through transparent areas, hides over exclusive fullscreen.
- Glass effect: start with a tinted translucent surface with a highlight border. Real desktop blur behind a pill shape is a Phase 0 spike (P0-06), not a promise.

## 3. States

| State | Visual (motion + shape) | Sound | Short label |
|---|---|---|---|
| Idle | Hidden or still orb | — | — |
| Wake detected | One ring pulse | Soft tick | — |
| Listening | Waveform follows your voice | Ack phrase | Listening |
| Thinking | Orb slow rotation | — | Thinking |
| Speaking | Waveform follows ORBIT | Voice | — |
| Executing | Arc orbiting the orb | Optional tick on completion of a step | Verb + object |
| Waiting approval | Capsule grows a card; orb holds still with a badge | Two-note chime | Needs you |
| Interrupted / paused | Pause glyph in orb | Low tone | Paused |
| Error | Broken ring | Error tone | What failed |
| Completed | Ring closes to a check | Done tone | Done / Partial / Unverified |
| Muted | Slashed microphone | — | Muted |

Never show invented percentages.

## 4. Conversation design

- **Acknowledge** instantly with cached audio, then think.
- **Persona** is configurable: title ("sir", "monsieur", name, none), voice, speed, language. Never hardcode "sir".
- **Reply language** follows the last utterance unless pinned.
- **Progress**: speak at mission start, on a needed decision, and at the end. Add one update only if silence exceeds 20 s on a task you are waiting for.
- **Uncertainty**: ask one short question. Read back paths, recipients and amounts before acting.
- **Honesty**: "I could not verify it" is a normal ending.
- **Quiet mode**: captions instead of speech.

### Interruption types

| You do | Effect | Mission |
|---|---|---|
| Speak over ORBIT | Speech stops at once | Continues; foreground actions wait at the next safe point |
| "استنى" / "wait" | Pause | Paused, resumable |
| "لا، اعملها هكا" / a correction | Steer | Replanned from current verified state |
| "Cancel that" | Cancel mission | Uncommitted Change Set discarded |
| "Stop everything", stop hotkey, tray Stop | Emergency stop | All missions, leases and injected input halted |
| Move mouse or type during foreground control | Takeover | Lease revoked; resumes only when you say so |

Default stop hotkey proposal: Ctrl+Alt+Backspace (configurable; check for conflicts in P0-09).

## 5. Approvals

A card under the capsule shows the action, target and exact parameters. Low-risk items may be approved by voice. High-risk items (send, delete permanently, buy, publish, push, install, security settings) require a click, keyboard confirmation or Windows Hello. ORBIT says why.

## 6. Mission Control

Opened from the left button, tray or voice. Views: mission timeline and task graph, agent lanes, approvals, Receipts, skills, memory, permissions, cost and resources, data-flow log, settings. It is a management surface, not the main way to talk.

## 7. First run

1. Plain statement of what is heard, when, and where it goes.
2. Pick microphone; test level; test speakers or headphones.
3. Wake phrase calibration (five repetitions plus 30 s of room noise) — or choose push-to-talk only.
4. Language, voice, acknowledgment.
5. Provider keys and monthly spending cap.
6. Start with Windows: yes or no, with no preselected default.
7. A safe first task, then try "stop".

## 8. Accessibility

Full keyboard path, screen-reader names, reduced motion, high contrast, mirrored layout for Arabic, no colour-only meaning, captions on request.
