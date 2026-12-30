# ORBIT — Final Planning Package

Date: 25 December 2026. Stage: planning. **No product code exists. Nothing here was tested on your laptop.**

## Executive summary

- **What:** a Windows 11, voice-first desktop intelligence. Say the wake phrase, talk naturally, it works beside you, shows what changed and proves what it verified.
- **Feasible:** yes, as a hybrid: local wake, control, policy and data; cloud voice and reasoning. Not feasible: every app, four real mice, full autonomy, or beating well-funded voice products at raw latency.
- **MVP:** voice + files + browser + PDF + Excel + email draft, with undo and Receipts. No mouse control, one agent.
- **Effort [Estimate]:** 18–28 developer-weeks to MVP, roughly 11–17 months at 15 hours a week.
- **Biggest risks:** Tunisian Arabic recognition, scope versus one developer, big vendors shipping the same features, spoken-command safety.
- **Main architecture change:** the always-resident part is a small native .NET process, not a web-view app; React is used for Mission Control only. A spike (P0-06) confirms or reverses this.

## Decisions waiting for you

1. Voice alone never approves sending, deleting, buying, publishing or installing (D-006).
2. Native .NET shell instead of Tauri, subject to the spike (D-007).
3. Wake word off by default while gaming; push-to-talk stays (D-021).
4. Your Windows edition and build, monthly API budget and weekly hours (Q-01, Q-02, Q-05).

## Read in this order

| # | File | Contents |
|---|---|---|
| 1 | [docs/FINAL_PRODUCT_VISION.md](docs/FINAL_PRODUCT_VISION.md) | Vision, market, differentiators |
| 2 | [docs/FINAL_PRODUCT_REQUIREMENTS.md](docs/FINAL_PRODUCT_REQUIREMENTS.md) | 78 requirements with phases |
| 3 | [docs/FINAL_UX_AND_VOICE_DESIGN.md](docs/FINAL_UX_AND_VOICE_DESIGN.md) | Capsule, states, conversation |
| 4 | [docs/FINAL_WAKE_WORD_AND_REALTIME_AUDIO_ARCHITECTURE.md](docs/FINAL_WAKE_WORD_AND_REALTIME_AUDIO_ARCHITECTURE.md) | Audio, wake word, voice providers, Derja |
| 5 | [docs/FINAL_COMPUTER_CONTROL_ARCHITECTURE.md](docs/FINAL_COMPUTER_CONTROL_ARCHITECTURE.md) | Routes, lease, stop, screen |
| 6 | [docs/FINAL_MULTI_AGENT_ARCHITECTURE.md](docs/FINAL_MULTI_AGENT_ARCHITECTURE.md) | Agents and scheduling |
| 7 | [docs/FINAL_MEMORY_AND_SELF_LEARNING.md](docs/FINAL_MEMORY_AND_SELF_LEARNING.md) | Memory, skills, assisted evolution |
| 8 | [docs/FINAL_SYSTEM_ARCHITECTURE.md](docs/FINAL_SYSTEM_ARCHITECTURE.md) | Processes, IPC, data, failures |
| 9 | [docs/FINAL_TECHNOLOGY_STACK.md](docs/FINAL_TECHNOLOGY_STACK.md) | Decision matrix, stack, cost |
| 10 | [docs/FINAL_SECURITY_AND_PRIVACY.md](docs/FINAL_SECURITY_AND_PRIVACY.md) | Approvals, threats, privacy |
| 11 | [docs/FINAL_PERFORMANCE_AND_GAMING_MODE.md](docs/FINAL_PERFORMANCE_AND_GAMING_MODE.md) | All numeric targets |
| 12 | [docs/FINAL_INTEGRATIONS_AND_SKILLS.md](docs/FINAL_INTEGRATIONS_AND_SKILLS.md) | Application coverage |
| 13 | [docs/FINAL_INNOVATIONS_BACKLOG.md](docs/FINAL_INNOVATIONS_BACKLOG.md) | Added ideas, costed |
| 14 | [docs/FINAL_PHASED_ROADMAP.md](docs/FINAL_PHASED_ROADMAP.md) | Phases, MVP, gates |
| 15 | [docs/FINAL_BENCHMARKS_AND_ACCEPTANCE_CRITERIA.md](docs/FINAL_BENCHMARKS_AND_ACCEPTANCE_CRITERIA.md) | Metrics, suites, demo |
| 16 | [docs/FINAL_RISK_REGISTER.md](docs/FINAL_RISK_REGISTER.md) | 20 risks |
| 17 | [docs/FINAL_PHASE0_TEST_PLAN.md](docs/FINAL_PHASE0_TEST_PLAN.md) | What to prove first |
| 18 | [docs/FINAL_DECISIONS_AND_OPEN_QUESTIONS.md](docs/FINAL_DECISIONS_AND_OPEN_QUESTIONS.md) | Decisions, questions |
| 19 | [docs/FINAL_ANTIGRAVITY_MASTER_INSTRUCTIONS.md](docs/FINAL_ANTIGRAVITY_MASTER_INSTRUCTIONS.md) | Step-by-step execution and gates |
| — | [docs/RESEARCH_SOURCES.md](docs/RESEARCH_SOURCES.md), [CHANGELOG.md](CHANGELOG.md) | Sources; what changed |

## Structure

```
AGENTS.md            rules Antigravity always loads
STATUS.md            current phase and approvals
README.md  CHANGELOG.md
.agents/rules/       two rule files
.agents/skills/      spike and gate-review procedures
assets/              the two UI images
docs/                the documents above
```

## Start

Follow Part A of the Antigravity instructions. The first message asks for a plan only.
