# ORBIT — Antigravity Master Instructions

This replaces the earlier paste-in handoff. Antigravity loads `AGENTS.md` and `.agents/rules/*.md` automatically and finds skills in `.agents/skills/` [S-15]. Legacy workflows stopped working in October 2026, so none are used [S-17]. Product behaviour can change; if the app differs from this file, follow the app's current docs and record the difference.

## Part A — What you do (owner)

### A1. Prepare the folder
1. Unzip the package into a new, empty folder, for example `C:\dev\orbit`. Its root must contain `AGENTS.md` and `.agents\` (hidden folders included).
2. In that folder: `git init`, then commit everything as "planning baseline".
3. Do not put API keys in this folder.

### A2. Set Antigravity up safely
- Open the folder as a project and trust only this workspace.
- Permission preset: **Request Review** (the default) [S-16].
- Do not use **Turbo**. Do not use **Remote Agents** for this project: their default is Turbo [S-16].
- For Phases 0 and 1 do not use `/goal`, `/swarm`, `/teamwork`, `/schedule` or automations.
- Optional ask and deny rules. On Windows shells commands need an exact or `regex:` match [S-16], so check these against the current docs:

```
Ask:  command(regex:git push( .*)?)
Deny: command(regex:Remove-Item .*-Recurse.*)
Deny: command(regex:Set-ExecutionPolicy( .*)?)
Deny: command(regex:reg (add|delete)( .*)?)
Deny: command(regex:.*-Verb RunAs.*)
```

Rules like these are a seatbelt. The real control is reading what you approve.

- The terminal sandbox has no network by default [S-16]. Installs, audio and UI Automation tests will need to run outside it, so expect prompts. Never approve an elevated command.

### A3. Check the rules loaded
Ask: "List every rule and skill you loaded for this project." You should see `AGENTS.md`, `orbit-security-invariants`, `orbit-engineering-standards`, `orbit-phase0-plan`, `orbit-gate-review`. A rule file with bad frontmatter is silently ignored [S-15].

### A4. First message

```
/plan
You are starting work on ORBIT. Read AGENTS.md, README.md, STATUS.md and every file
in docs/, and view both images in assets/.
Do not write code, install anything or change settings.
Produce an implementation plan containing:
1. Your understanding of ORBIT in 10 lines.
2. Conflicts, gaps or outdated claims you found, with file and section.
3. A Phase 0 plan: spike order, what each needs (packages, keys, cost, time), and
   what you will ask me to run myself.
4. Only the decisions you cannot settle safely without me.
5. Risks you would add.
Then stop and wait.
```

### A5. Review the plan
Reject it if it: starts coding; skips reading images or documents; changes owner decisions silently; installs before approval; drops voice-first; invents measurements; or proposes a driver, service or elevation without justification.

### A6. Approve precisely
"Approved: Phase 0, spikes P0-01, P0-02, P0-03. Spend cap $___. Nothing else." A vague "go on" is not approval of a phase.

## Part B — What Antigravity does

1. Read everything listed in A4.
2. Verify the machine with the read-only commands in the Phase 0 plan.
3. Check versions, licences and prices against current official docs; update `docs/RESEARCH_SOURCES.md`.
4. Review the architecture; propose changes as decision entries, not silent edits.
5. Present dependencies and installation requirements, with size and licence.
6. List risks and open decisions.
7. Define the first spikes and stop.

After approval, for each task: small plan → implement → test → show evidence → update docs and `STATUS.md` → commit on a branch. Done means the test ran and passed, with output shown. If it was not run, say so.

## Part C — Approval gates

| Gate | Before | Evidence required |
|---|---|---|
| G0 | Phase 1 | Spike results, decisions D-004 and D-007, Phase 1 plan |
| G1 | Phase 2 | Broker tests, stop test, audit sample |
| G2 | Phase 3A | Voice benchmarks, a week of owner use |
| G3A | Phase 3B | MVP demo, BM-T1, T2, X1, X2 |
| G3B | Phase 4 | Coverage matrix, takeover latency |
| G4 | Phase 5 | BM-M1 |
| G5 | Phase 6–7 | Skill benchmarks |
| G6 | — | Frame-time report |
| G7 | Phase 8 | Protected-path and rollback tests |
| G8 | Release | Security review, install and upgrade tests |

## Part D — Always stop and ask

Before: installing software; anything needing administrator rights; changing Windows settings, startup entries or security; spending money; sending data to a new provider; deleting outside the project; pushing or publishing; editing Broker, audit, stop, updater or security tests; adding a dependency with a non-permissive or unclear licence.

## Part E — Between sessions

At the end of a session update `STATUS.md`: phase, done with evidence, failed, next step, open questions. Start the next session by reading it.
