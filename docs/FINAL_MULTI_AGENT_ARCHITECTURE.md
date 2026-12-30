# ORBIT — Multi-Agent Architecture

Requirements: FR-A01–A07. Phase 4. Earlier phases run one agent.

## 1. What "multiple agents" means

| Thing | Possible? |
|---|---|
| Several named agents with separate context and budget | Yes |
| Several processes, browser contexts and Git worktrees at once | Yes |
| Several cursor graphics | Yes, but cosmetic |
| Several independent mice on one interactive desktop | No; one input channel |
| Several interactive desktops on this laptop | Not reliably today (see computer control §3) |

## 2. Default agents (all editable)

| Agent | Role | Lane | Default permissions |
|---|---|---|---|
| Ahmed | Research and browsing | Browser context | Read web, write own notes |
| Farouk | Development | Git worktree, sandbox | Read and write in worktree |
| Aziz | Analysis, data and tests | Headless test workspace | Execute in sandbox, no secrets |
| Mustafa | Verification and security review | Read-only snapshot | Read only |

One agent shares the owner's first name, so the audit log always records actor type (human or agent).

## 3. Supervisor, scheduler, verifier

- **Supervisor** (model): turns a mission into a DAG of task contracts.
- **Scheduler** (deterministic code): dependencies, resource claims, concurrency, budgets, retries, cancellation.
- **Verifier**: deterministic checks first; a second model only where no check exists, and its opinion is labelled as opinion.

Task contract: IDs, role, inputs and output schema, workspace, claimed resources with TTL, allowed tools and scopes, budget (time, steps, tokens, money), preconditions, postcondition checker, dependencies, cancel behaviour.

## 4. Communication

Agents exchange typed artifacts (finding, patch, test report, question) through the mission store, not chat histories. Artifacts from untrusted sources keep a taint label.

## 5. Conflicts and failure

- Locks acquired in a fixed order with expiry; no hold-and-wait across lanes.
- Files: one writer per path; code merges through Git.
- Clipboard is never used to pass data between agents.
- Loop guard: repeated (state, action) pairs, maximum handoffs and retries.
- A failed task is reassigned once with the failure evidence, then escalated to the user.
- After a crash, verify external state before repeating anything.

## 6. Voice with many agents

Only ORBIT speaks by default. Agent results queue and are summarised, never talked over each other. "Ask Farouk for status", "Stop Aziz", "Give this to Ahmed" are routed by name. Optional distinct voices are off by default.

## 7. When parallelism helps

Upper bound with 4 agents, ignoring overhead (Amdahl):

| Parallel share of work | Maximum speedup |
|---|---|
| 30% | 1.29× |
| 60% | 1.82× |
| 80% | 2.5× |

Real results are lower and cost more. Default is one agent; fan out only when the DAG has independent branches and the budget allows.

## 8. Model choice by role

Set per agent through the gateway: stronger model for Supervisor and repair, mid model for execution, small or local model for routing and summaries. Choice is configuration, not code.

## 9. Example

"Prepare this app feature": Ahmed gathers requirements → Farouk implements in a worktree → Aziz runs tests on the merged branch while Mustafa reviews a read-only snapshot → deterministic build and tests → Receipt and diff → your approval before commit or push.
