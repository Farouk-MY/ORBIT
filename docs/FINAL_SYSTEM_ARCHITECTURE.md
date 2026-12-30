# ORBIT — System Architecture

Shell technology is a proposal (D-007) pending the P0-06 spike.

## 1. Processes

| Process | Lifetime | Holds | Trust |
|---|---|---|---|
| `orbit-shell` | Resident | Tray, audio pipeline, wake word, capsule, Voice Front session | Handles untrusted audio; no execution rights |
| `orbit-broker` | Resident | Policy, tokens, leases, approvals, stop hotkey, audit | Small, deterministic, no model, no network |
| `orbit-core` | Starts on wake, exits when idle | Planner, supervisor, scheduler, memory, Model Gateway | Assume it can be fooled |
| Workers (files, browser, office, desktop, code) | On demand | One capability each | Act only with a valid token |
| Mission Control | Only while open | WebView2 UI | Read and request; no authority |

## 2. Components

```mermaid
flowchart TD
  YOU([You])
  subgraph Resident
    SH[orbit-shell<br/>tray, audio, capsule]
    BR[orbit-broker<br/>policy, leases, stop, audit]
  end
  subgraph OnDemand
    CO[orbit-core<br/>planner, scheduler, memory]
    MC[Mission Control]
    W1[Files and Office]
    W2[Browser]
    W3[Desktop UIA and input]
    W4[Code sandbox]
  end
  CLOUD[(Model providers)]
  EXT[Apps, web, documents<br/>untrusted]
  YOU -- voice --> SH
  YOU -- hotkey --> BR
  YOU -- approval click --> BR
  YOU -- text --> SH
  SH -- intent --> CO
  SH <--> CLOUD
  CO <--> CLOUD
  CO -- action request --> BR
  BR -- token --> W1 & W2 & W3 & W4
  W1 & W2 & W3 --> EXT
  EXT -- observations as data --> CO
  MC -- request --> BR
  MC -- read --> CO
```

Text input goes straight to the shell and core; it does not pass through the wake detector. Approval input reaches the Broker without passing through the core, so a manipulated model cannot forge it.

## 3. One mission, end to end

```mermaid
sequenceDiagram
  participant U as You
  participant S as Shell
  participant C as Core
  participant B as Broker
  participant W as Worker
  U->>S: "Orbit, make an invoice report"
  S->>U: capsule + cached "Yes sir"
  S->>C: intent + context snapshot
  C->>S: short plan to speak
  C->>B: request read(folder), write(staging)
  B->>W: capability token
  W->>C: results (untrusted data)
  C->>B: request commit
  B->>U: approval if needed
  U->>B: confirm
  B->>W: token bound to this exact action
  W->>C: postconditions
  C->>S: Receipt summary
  S->>U: "Done. Two values need your eyes."
```

## 4. IPC

Named pipes restricted to the current user's SID, plus a per-launch secret passed to child processes. Versioned JSON messages with schema validation and size limits. No listening network port.

| Message | From → to |
|---|---|
| `Intent`, `Steer`, `Cancel` | shell → core |
| `Say`, `Status`, `Card` | core → shell |
| `ActionRequest` → `Token` or `Denied` | core or worker ↔ broker |
| `ApprovalPrompt`, `ApprovalResult` | broker ↔ shell |
| `Halt` | broker → all |
| `AuditEvent` | all → broker |

## 5. Local data (SQLite)

`missions`, `tasks`, `actions`, `approvals`, `artifacts`, `receipts`, `memory`, `skills`, `skill_runs`, `agents`, `budgets`, `settings`, `audit` (hash-chained, written by the Broker only). Secrets are not in SQLite. Location: `%LOCALAPPDATA%\Orbit\`. Schema migrations are versioned and reversible.

## 6. Change Sets

Writes go to a staging area first. A Change Set records before and after hashes, a readable diff, commit and undo steps. Deletions go to the Recycle Bin or a backup. External effects (send, publish, buy) are never described as undoable.

## 7. Deployment

Per-user install, no Windows service, never elevated. Start-up through the user's startup entry only if chosen. Workers and browser runtimes are installed on demand where possible. Signed updates with rollback (Phase 8).

## 8. Failure paths

| Failure | Response |
|---|---|
| Core crashes | Broker expires tokens; shell reports; resume from checkpoint |
| Broker crashes | Everything stops (fail closed) |
| Shell crashes | Broker still serves the stop hotkey and halts input |
| Worker crashes | Release lease; verify state before retry |
| Provider fails | Retry with backoff; switch only if the privacy policy allows |
| Screen locked or UAC | Pause graphical work; ask the user |

## 9. Proposed repository layout (created only after approval)

```
orbit/
  AGENTS.md  .agents/  docs/  STATUS.md
  experiments/        # disposable Phase 0 spikes
  src/Orbit.Shell/  src/Orbit.Broker/  src/Orbit.Core/  src/Orbit.Contracts/
  src/Orbit.Workers.*/
  ui/mission-control/ # React + TypeScript
  tests/unit/  tests/integration/  tests/e2e/
  bench/              # fixtures, checkers, results
```

## 10. Testing and CI

Unit and contract tests run on hosted Windows runners. Audio, UI Automation, focus and overlay tests need a real interactive desktop: run them on the target laptop (manual or self-hosted runner), and record the OS build with each result.
