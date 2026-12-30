# ORBIT — Final Product Requirements

This file is the single source of truth for requirement IDs. Phases are defined in [FINAL_PHASED_ROADMAP.md](FINAL_PHASED_ROADMAP.md). Numeric targets live only in [FINAL_PERFORMANCE_AND_GAMING_MODE.md](FINAL_PERFORMANCE_AND_GAMING_MODE.md) (PERF-xx).

**MVP = P1 + P2 + P3A.**

## Voice

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-V01 | Tray resident; start with Windows is an explicit first-run choice and can be changed | P2 | Choice persists; Quit fully exits every ORBIT process |
| FR-V02 | Local wake-word detection with configurable phrase; no audio leaves the PC before activation | P2 | Network capture shows zero audio upload while idle |
| FR-V03 | Push-to-talk hotkey as fallback and as alternative to wake word | P2 | Works with wake word disabled |
| FR-V04 | Pre-roll: a command said in the same breath as the wake phrase is not clipped | P2 | 0 clipped first words in the voice test set |
| FR-V05 | Configurable acknowledgment, pre-rendered and cached locally | P2 | Plays with network slow or offline (PERF-02) |
| FR-V06 | Streaming conversation with barge-in | P2 | PERF-03 and PERF-04 met |
| FR-V07 | Interruption types: stop speaking, pause, steer, cancel mission, stop everything | P2 | Each has a spoken form, a UI form and a test |
| FR-V08 | Local stop keywords active during sessions and execution | P2 | Works with network disconnected (PERF-05) |
| FR-V09 | Derja, MSA, French, English and code-switching; selectable reply language | P2 | Measured per language (BM-V4); unsupported quality disclosed |
| FR-V10 | Short spoken updates; detail only on request | P2 | No plan or report is read aloud unprompted |
| FR-V11 | Visible microphone and cloud-session state; one-action mute | P2 | Mute stops capture, verified in Windows mic indicator |
| FR-V12 | Suppress wake and speech during calls, lock screen and Do Not Disturb (configurable) | P2 | No activation while another app records a call |
| FR-V13 | Confirm low-confidence names, paths, recipients, amounts and destructive verbs | P2 | Ambiguity tests never act on a guess |
| FR-V14 | Text input fallback | P2 | Every voice command can be typed |

## Interface

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-U01 | Compact capsule with 11 distinct states | P2 | Each state recognisable without text and without colour |
| FR-U02 | Top-centre by default, draggable, per-monitor position, DPI aware | P2 | Correct at 100–200% scaling on two monitors |
| FR-U03 | Never steals focus; clicks outside the capsule shape pass through; hidden over fullscreen | P2 | Typing continues uninterrupted while capsule appears |
| FR-U04 | No taskbar or Alt-Tab entry; close means hide | P2 | Only the tray icon persists |
| FR-U05 | Optional Mission Control for agents, tasks, approvals, skills, memory, permissions, history, cost, settings | P3A | Opened on demand; process ends when closed |
| FR-U06 | Accessibility: keyboard complete, reduced motion, RTL and LTR, captions optional | P2 | Manual checklist passes |
| FR-U07 | First-run setup: microphone, wake calibration, language, privacy, provider keys, startup | P2 | A clean user can reach a first spoken task |

## Execution

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-E01 | Choose the most reliable route and record why | P3A | Every action log has route and reason |
| FR-E02 | File operations as Change Sets with undo where possible | P3A | Originals preserved; undo tested |
| FR-E03 | Browser work in an isolated agent profile with cited sources | P3A | Personal profile untouched |
| FR-E04 | PDF text and table extraction with OCR fallback | P3A | Uncertain values flagged, never guessed |
| FR-E05 | Excel read, create, format, chart, recalculate and validate | P3A | Totals and formulas verified by a checker |
| FR-E06 | Launch and focus applications and open files or folders | P2 | Works for the owner's top apps |
| FR-E07 | Draft email or message; never send without approval | P3A | Send path unreachable without approval |
| FR-E08 | Developer flow: worktree, edit, run tests, show diff; no push without approval | P3A | Demo on a sample repository |
| FR-E09 | Native control through UI Automation | P3B | Coverage matrix published per application |
| FR-E10 | Window-scoped capture and vision fallback | P3B | Capture stops when the step ends |
| FR-E11 | Single foreground lease; human input revokes it; resume is explicit | P3B | PERF-06 met; no delayed input |
| FR-E12 | Done only when postconditions pass; else Partial, Failed or Unverified | P3A | BM-T2 gate met |
| FR-E13 | Receipt for every mission | P3A | Lists changes, checks, unknowns, cost, undo |
| FR-E14 | Guide mode: highlight and explain without acting | P3B | No input injected in guide mode |
| FR-E15 | Dictation into the focused field, and "this one" resolved from the pointed element | P3B | Password fields refused |

## Multi-agent

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-A01 | Create, rename, disable and configure agents (role, model, tools) | P4 | Defaults: Ahmed, Farouk, Aziz, Mustafa |
| FR-A02 | Supervisor builds a task DAG; deterministic scheduler runs it | P4 | Dependencies respected in tests |
| FR-A03 | Headless, browser, background-UIA and foreground lanes | P4 | Concurrency limits enforced |
| FR-A04 | Per-agent workspace, permissions, budget, memory scope, history, artifacts | P4 | No cross-agent access without a grant |
| FR-A05 | Address, stop, reassign or query an agent by voice | P4 | "Stop Farouk" stops only Farouk |
| FR-A06 | Independent verification of final artifacts | P4 | Author agent cannot mark its own work verified |
| FR-A07 | Resource claims prevent conflicting edits and deadlocks | P4 | Race and deadlock suite passes |

## Memory, skills and evolution

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-M01 | Typed memory: inspect, edit, export, delete | P5 | Delete removes index entries too |
| FR-M02 | Learn from corrections, with confirmation | P5 | Correction applied on the next similar task |
| FR-M03 | Teach by demonstration with spoken narration | P5 | Recording is explicit and visibly indicated |
| FR-M04 | Compile, dry-run, version and promote skills with approval | P5 | BM-S1 gate met |
| FR-M05 | Invalidate skills when the application changes | P5 | Version change marks skill untested |
| FR-M06 | Content from web, files or email never becomes a preference or instruction | P5 | Poisoning tests pass |
| FR-S01 | Analyse own code and propose patches in an isolated branch and sandbox | P7 | No write access to the installed build |
| FR-S02 | Test and benchmark proposals against the stable build | P7 | Comparison report attached to each proposal |
| FR-S03 | Human review, signed build, staged update, rollback | P7 | Rollback rehearsed |
| FR-S04 | Protected paths cannot be changed by the proposal pipeline | P7 | Bypass attempts fail |

## Gaming and resources

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| FR-G01 | Manual Gaming Mode and detection by fullscreen state and a user app list | P6 | Toggle by voice, tray and capsule |
| FR-G02 | Suspend nonessential agents, capture, schedules and local inference | P6 | PERF-10 met |
| FR-G03 | No overlay, hooks or input injection while gaming | P6 | Verified by test |
| FR-G04 | Wake word off by default while gaming; push-to-talk stays | P6 | Owner can re-enable |
| FR-G05 | Resource governor limits concurrency by load and power state | P6 | Heavy builds are serialised |

## Security

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| SR-01 | Deterministic Policy Broker authorises every side effect | P1 | No worker acts without a capability token |
| SR-02 | Capability tokens scoped by agent, action, resource, time and budget | P1 | Out-of-scope calls rejected |
| SR-03 | Approval bound to a hash of the exact action; any change voids it | P1 | TOCTOU tests pass |
| SR-04 | Voice alone never approves high-risk actions | P2 | Replay-audio test cannot approve |
| SR-05 | External content is data; reader and actor privileges are separated | P3A | BM-X injection suite gate met |
| SR-06 | Secrets in Windows Credential Manager or DPAPI, never in prompts or logs | P1 | Secret-scan of logs is clean |
| SR-07 | Append-only, hash-chained audit log with actor type | P1 | Tampering detected |
| SR-08 | Never runs elevated; secure desktop is handed to the user | P1 | UAC prompt pauses the mission |
| SR-09 | IPC restricted to the current user with per-launch session secret | P1 | Other-user connection refused |
| SR-10 | No raw audio or screen retention by default | P2 | Disk inspection after sessions |
| SR-11 | Show what leaves the PC; redact before upload | P2 | Data-flow indicator and redaction tests |
| SR-12 | Pin and verify models, packages, MCP servers and plugins | P1 | Hash mismatch blocks loading |

## Non-functional

| ID | Requirement | Phase | Accepted when |
|---|---|---|---|
| NFR-01 | Global stop hotkey independent of model, network and UI | P1 | Stops with core process frozen |
| NFR-02 | Crash recovery without repeating non-idempotent actions | P3A | Kill-during-task tests pass |
| NFR-03 | Providers replaceable behind adapters | P1 | Second provider passes the same contract tests |
| NFR-04 | Defined offline behaviour: wake, stop, local commands, verified offline skills | P5 | Network-off suite passes |
| NFR-05 | Local structured logs, traces and a spoken self-diagnosis | P1 | "Why did that fail?" answers from logs |
| NFR-06 | Signed installer and updates with rollback | P8 | Upgrade and downgrade tested |
| NFR-07 | Spend caps per mission, day and month, enforced outside the model | P1 | Cap stops further calls |
| NFR-08 | Do not keep the laptop awake when unused | P2 | `powercfg /requests` clean after idle timeout |
