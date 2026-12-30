# ORBIT — Memory, Skill Learning and Assisted Self-Evolution

Requirements: FR-M01–M06, FR-S01–S04.

Terms: **memory** stores facts, **skill learning** improves workflows, **assisted maintenance** proposes code patches. None of them trains a model.

## 1. Memory types

| Type | Example | Written by | Expiry |
|---|---|---|---|
| Preferences | Reply language, output folder | User or confirmed correction | Until deleted |
| Vocabulary | Project and app names for recognition | User or confirmed | Until deleted |
| Project | Build and test commands | Verified mission | With project |
| Task history | Missions and Receipts | System | 90 days default |
| Checkpoints | Resume state | System | 7 days |
| App knowledge | Element selectors per app version | Verified mission | On version change |
| Lessons | "Export button moved" | Failure plus confirmation | On version change |
| Skills | Versioned workflows | Promotion | Until deprecated |

Every record has source, time, confidence and scope (global, project, agent). SQLite with full-text search; add embeddings only if retrieval tests show a need.

## 2. Safety of memory

- Content from web pages, documents, email or screen never creates a preference or instruction (FR-M06).
- Secrets and password fields are never stored.
- View, edit, export, delete from Mission Control or by voice ("forget that").

## 3. Teach by demonstration and narration

1. You say "watch me". A clear recording indicator appears.
2. ORBIT records UI Automation events, browser actions and file changes — not continuous video.
3. You narrate ("now I move the screenshots into assets"); narration labels intent and variables.
4. "Done." ORBIT shows the extracted steps and asks which values change each time.
5. It dry-runs on a copy, then asks before saving.

Password fields and excluded apps are not recorded.

## 4. Skill format

| Field | Content |
|---|---|
| id, version, title, voice aliases | Identity |
| parameters | Names, types, defaults |
| preconditions | App and version, files, sign-in state |
| permissions | Least set needed |
| steps | Route, semantic selector, action, expected state |
| postconditions | Machine checks |
| recovery | Per-step fallback or stop |
| fixtures, stats | Tests, success and failure counts |

## 5. Lifecycle

Draft → dry run → tested → approved → active → **untested** (app changed) → repaired or retired.

On a failed assertion the skill stops; a model may propose a repair; a repair to a risky skill needs review. Verified skills replay without planning calls, which should be faster and cheaper. **[Hypothesis — measure in BM-S2]**

## 6. Assisted self-evolution (Phase 7)

```mermaid
flowchart LR
  A[Diagnose from logs and benchmarks] --> B[Proposal]
  B --> C[Separate clone in sandbox]
  C --> D[Static checks and tests]
  D --> E[Benchmark vs stable]
  E --> F[Diff and notes]
  F --> G{Human review}
  G -- approve --> H[CI builds and signs]
  H --> I[Staged update with rollback]
  G -- reject --> J[Record lesson]
```

**Protected paths** — the pipeline cannot modify: Policy Broker, permission rules, audit, emergency stop, updater and signing, security tests, benchmark definitions and fixtures. Changes there are human-authored in a separate reviewed release. The agent never holds signing keys, and it cannot change the yardstick it is measured with.
