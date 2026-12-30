---
name: orbit-phase0-plan
description: Plan or run an ORBIT Phase 0 feasibility spike and record its result. Use for any P0-xx task.
---

# Phase 0 spike procedure

1. Read `STATUS.md`; confirm this spike ID is approved. If not, plan only.
2. Read its row in `docs/FINAL_PHASE0_TEST_PLAN.md` and the related decision.
3. State packages, licences, keys, cost and anything the owner must run.
4. Write disposable code under `experiments/P0-xx/`.
5. Run it. Keep raw numbers.
6. Write `experiments/P0-xx/RESULT.md`: environment, method, data, verdict (pass, fail, inconclusive), decision affected, what was not tested.
7. Update `STATUS.md`. Propose decision changes; do not apply them silently.
