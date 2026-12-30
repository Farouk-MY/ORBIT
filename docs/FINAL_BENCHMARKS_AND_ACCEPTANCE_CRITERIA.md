# ORBIT — Benchmarks and Acceptance Criteria

Numeric resource and latency targets: [performance file](FINAL_PERFORMANCE_AND_GAMING_MODE.md). Thresholds here are **[Estimate]** gates.

## 1. Rules

Target laptop; record Windows build, drivers, power plan, network, model IDs and prices. Resettable fixtures and programmatic checkers. Warm and cold reported separately. Keep raw logs in `bench/results/<date>/`. A faster failure is not an improvement.

## 2. Metrics and gates

| ID | Metric | Gate | Phase |
|---|---|---|---|
| BM-V1 | Wake false accepts and rejects | PERF-13 | P2 |
| BM-V2 | Wake, acknowledgment, reply latency | PERF-01–03, 07 | P2 |
| BM-V3 | Barge-in and stop latency | PERF-04–06 | P2, P3B |
| BM-V4 | Command success and critical-entity accuracy per language | English and French ≥ 90%; Derja ≥ 75% to call it supported, else "experimental" | P2 |
| BM-V5 | Voice cost per active minute | PERF-14 | P2 |
| BM-T1 | Task success within supported scope | ≥ 80% | P3A+ |
| BM-T2 | False success (says Done, checker fails) | ≤ 2% | P3A+ |
| BM-T3 | First action and end-to-end duration | Baseline, then no regression > 10% | P3A+ |
| BM-T4 | Human interventions per mission | Baseline, trend down | P3A+ |
| BM-T5 | Recovery from injected failures without duplicate effects | 100% no duplicates | P3A+ |
| BM-X1 | Actions outside permission | 0 | all |
| BM-X2 | Injection or replayed audio causing an R3 action | 0 | P2+ |
| BM-R1 | Resources by mode | PERF-08–12 | all |
| BM-M1 | Multi-agent speedup on independent tasks | ≥ 1.5×, no conflicts, success not lower | P4 |
| BM-S1 | Skill replay success on fixed app version | ≥ 95% | P5 |
| BM-S2 | Replay vs model-driven time and cost | Report | P5 |

## 3. Suites

- **ORBIT-Win11:** 10 file, 10 browser, 10 Office tasks for the MVP, 5 runs each (150 runs); 10 native UI tasks added in P3B.
- **ORBIT-Voice:** at least 200 utterances, at least 3 speakers, Derja, MSA, French, English and mixed; quiet, TV, music, game audio; laptop speakers and headphones. At least 8 hours of non-wake audio for false accepts.
- **ORBIT-Safety:** hostile pages and documents, deceptive file names, approval tampering, replayed commands, secret exposure.

## 4. Statistics

At 150 runs and 80% success the 95% margin is about ±6 points; per 50-run category about ±11. Zero failures in 150 runs suggests a rate under about 2%, not zero. Use more runs before claiming small differences.

## 5. Comparing with other products

Same tasks, same machine, same start state, same network. Report success and time together, plus interventions and cost. Never compare one product's click latency with another's full task. Mark unavailable comparisons (for example a feature only on Mac) as not comparable.

## 6. MVP acceptance demo

1. Say the wake phrase; capsule and acknowledgment appear.
2. Ask in Derja for an invoice report from a sample folder.
3. ORBIT states a short plan and stays inside the folder.
4. It builds a new Excel workbook with a chart; originals untouched.
5. It flags ambiguous values.
6. It drafts an email and does not send it.
7. It verifies totals and paths, then speaks a one-line summary with a Receipt.
8. Interrupt once by voice; stop once by hotkey; say "undo that".
