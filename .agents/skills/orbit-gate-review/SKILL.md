---
name: orbit-gate-review
description: Prepare an ORBIT phase gate review (G0 to G8) before asking the owner to approve the next phase.
---

# Gate review procedure

1. List the phase's requirement IDs from `docs/FINAL_PHASED_ROADMAP.md`.
2. For each: passed, failed or not tested, with the test name or log path.
3. Run the phase's benchmarks; report against the gates, including failures.
4. Run the security tests that apply.
5. List known defects, skipped items and new risks.
6. Recommend go, go with exceptions, or no-go. Then stop and wait.
