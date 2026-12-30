# ORBIT — Phased Roadmap

Unit: **dev-week** = 40 focused hours, one developer with AI assistance. All durations **[Estimate]** with wide error. Phases follow the owner's proposed order; Phase 3 is split so the MVP arrives before general desktop control.

| Phase | Name | Dev-weeks |
|---|---|---|
| 0 | Validation, spikes, decisions | 3–5 |
| 1 | Trusted core and foundation | 3–5 |
| 2 | Voice-first experience | 6–9 |
| 3A | Files, browser, documents (**MVP**) | 6–9 |
| 3B | Native desktop control | 6–10 |
| 4 | Multi-agent | 5–8 |
| 5 | Memory and skills | 6–10 |
| 6 | Gaming and resources | 2–4 |
| 7 | Advanced intelligence, assisted evolution | 6–10 |
| 8 | Ecosystem and release | 8–12 |

**MVP (phases 0–3A) is 18–28 dev-weeks.** At about 15 hours a week that is roughly 11–17 months. If that is too long, cut scope inside 2 and 3A, not the Broker, the stop path or verification.

Early milestone **M2.0** inside Phase 2: push-to-talk → spoken conversation → open an app → stop. Demo it before adding the wake word.

Every phase ends with tests, a demo, updated documents and **owner approval** (gates G0–G8).

---

## Phase 0 — Validation and spikes (gate G0)

- **Goal:** replace assumptions with measurements on the laptop.
- **Deliverables:** inventory, spike results, dated provider and price sheet, updated decisions and risks, implementation plan for Phase 1.
- **Technical:** disposable code in `experiments/` only, after approval.
- **Depends on:** owner approval of the spike list; API keys and a spend cap.
- **Tests:** [FINAL_PHASE0_TEST_PLAN.md](FINAL_PHASE0_TEST_PLAN.md).
- **Acceptance:** core spikes (P0-01…07, 09, 14) have results; D-004 and D-007 decided.
- **Risks:** endless comparison; time-box each spike.
- **Deferred:** all product code.

## Phase 1 — Trusted core (gate G1)

- **Goal:** nothing can act except through a Broker that can stop everything.
- **Deliverables:** solution skeleton, Broker, tokens, approvals, audit, stop hotkey, IPC, tray, settings, secret storage, Model Gateway with two providers, spend caps, logs.
- **Technical:** .NET processes and contracts from [FINAL_SYSTEM_ARCHITECTURE.md](FINAL_SYSTEM_ARCHITECTURE.md).
- **Depends on:** G0.
- **Tests:** unit and contract tests for policy; parameter-swap, ACL, tamper and cap tests.
- **Acceptance:** all listed requirements pass; no code path produces a side effect without a token.
- **Risks:** over-engineering policy before real actions exist.
- **Deferred:** voice, capsule, adapters beyond a test stub.
- **Requirements:** SR-01, SR-02, SR-03, SR-06, SR-07, SR-08, SR-09, SR-12, NFR-01, NFR-03, NFR-05, NFR-07

## Phase 2 — Voice-first experience (gate G2)

- **Goal:** talk to ORBIT naturally and safely.
- **Deliverables:** audio pipeline, echo cancellation, wake and stop words, push-to-talk, capsule with all states, Voice Front adapter, barge-in and interruption types, first-run setup, call and lock suppression, app launch.
- **Technical:** [audio architecture](FINAL_WAKE_WORD_AND_REALTIME_AUDIO_ARCHITECTURE.md), [UX](FINAL_UX_AND_VOICE_DESIGN.md).
- **Depends on:** G1; P0-02…07.
- **Tests:** BM-V1…V5, overlay behaviour matrix, audio replay attack, sleep check.
- **Acceptance:** PERF-01…04, 08, 13 gates; stop (PERF-05, 06) proven on the test harness; owner uses it for a week.
- **Risks:** Derja quality, echo on speakers, wake false accepts.
- **Deferred:** file and web tasks, speaker verification, custom voices.
- **Requirements:** FR-V01, FR-V02, FR-V03, FR-V04, FR-V05, FR-V06, FR-V07, FR-V08, FR-V09, FR-V10, FR-V11, FR-V12, FR-V13, FR-V14, FR-U01, FR-U02, FR-U03, FR-U04, FR-U06, FR-U07, FR-E06, SR-04, SR-10, SR-11, NFR-08

## Phase 3A — Files, browser, documents: MVP (gate G3A)

- **Goal:** useful work by voice, in the background, with proof.
- **Deliverables:** planner and task contracts, Change Sets and undo, browser lane, PDF, Excel, email draft, developer flow, verifier, Receipts, basic Mission Control.
- **Technical:** routes 1–3 of the ladder.
- **Depends on:** G2; P0-10, 11.
- **Tests:** ORBIT-Win11 file, browser and Office tasks; injection suite; kill-and-resume.
- **Acceptance:** BM-T1, BM-T2, BM-X1, BM-X2 gates; the MVP demo passes.
- **Risks:** false success, document edge cases, scope growth.
- **Deferred:** mouse and keyboard control, more than one agent.
- **Requirements:** FR-U05, FR-E01, FR-E02, FR-E03, FR-E04, FR-E05, FR-E07, FR-E08, FR-E12, FR-E13, SR-05, NFR-02

## Phase 3B — Native desktop control (gate G3B)

- **Goal:** controlled interaction with real Windows apps.
- **Deliverables:** UIA worker, coverage matrix, capture, vision fallback, foreground lease and takeover, guide mode, dictation, point-and-say.
- **Depends on:** G3A; P0-08, 09.
- **Tests:** focus, DPI, multi-monitor, takeover mid-typing, elevated windows.
- **Acceptance:** PERF-06 hard gate; native task subset meets BM-T1 on covered apps.
- **Risks:** UIA gaps, wrong-window actions.
- **Deferred:** background input drivers until audited.
- **Requirements:** FR-E09, FR-E10, FR-E11, FR-E14, FR-E15

## Phase 4 — Multi-agent (gate G4)

- **Goal:** real parallel work without collisions.
- **Deliverables:** supervisor, scheduler, lanes, agent configuration, mini-panel, timeline, voice routing.
- **Depends on:** G3B (headless and browser lanes could start after G3A if 3B slips, with owner approval).
- **Tests:** race, deadlock, cancel, crash, budget; single versus multi comparison.
- **Acceptance:** BM-M1.
- **Risks:** cost and complexity without speedup.
- **Deferred:** multiple desktops, agent marketplace.
- **Requirements:** FR-A01, FR-A02, FR-A03, FR-A04, FR-A05, FR-A06, FR-A07

## Phase 5 — Memory and skills (gate G5)

- **Goal:** repeated work gets reliable and cheap.
- **Deliverables:** typed memory and editor, correction learning, demonstration recorder, compiler, replay, triggers, offline grammar.
- **Depends on:** G3A (G3B for UI demonstrations).
- **Tests:** replay regression, poisoning, version change, network off.
- **Acceptance:** BM-S1, BM-S2 reported.
- **Risks:** UI drift, private data in recordings.
- **Deferred:** skill sharing.
- **Requirements:** FR-M01, FR-M02, FR-M03, FR-M04, FR-M05, FR-M06, NFR-04

## Phase 6 — Gaming and resources (gate G6)

- **Goal:** unnoticeable while you play. Resource budgets are already checked from Phase 1.
- **Deliverables:** detection, Gaming Mode, governor, frame-time A/B report.
- **Depends on:** G2; may run earlier in parallel.
- **Tests:** PresentMon A/B, no-injection and no-hook verification.
- **Acceptance:** PERF-10, PERF-12.
- **Risks:** anti-cheat, false detection.
- **Deferred:** any game control.
- **Requirements:** FR-G01, FR-G02, FR-G03, FR-G04, FR-G05

## Phase 7 — Advanced intelligence and assisted evolution (gate G7)

- **Goal:** ORBIT proposes improvements that you accept or reject.
- **Deliverables:** diagnosis, sandboxed patch pipeline, comparison reports, opt-in suggestions.
- **Depends on:** G5 and a stable benchmark suite.
- **Tests:** protected-path bypass, benchmark tampering, rollback.
- **Risks:** gaming the metric, weakened safety.
- **Deferred:** auto-merge — permanently.
- **Requirements:** FR-S01, FR-S02, FR-S03, FR-S04

## Phase 8 — Ecosystem, optimisation, release (gate G8)

- **Goal:** installable, updatable, supportable.
- **Deliverables:** installer, signing, updates, migrations, more adapters, adapter SDK, security review, documentation, name clearance.
- **Depends on:** earlier gates.
- **Tests:** install, upgrade, rollback, clean-machine run.
- **Acceptance:** no open critical findings.
- **Risks:** signing cost, support load, naming conflict.
- **Requirements:** NFR-06
