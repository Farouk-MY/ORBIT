# ORBIT — Additional Capabilities

Cost: S ≤ 1 dev-week, M 2–4, L 5+. All **[Estimate]**.

| # | Capability | Problem solved | How it works | Feasibility | Cost | Main risk | When |
|---|---|---|---|---|---|---|---|
| I-01 | Call-aware auto-mute | ORBIT waking during meetings | Detect another app capturing audio | High | S | Missed apps | P2 (MVP) |
| I-02 | Self-diagnosis by voice | "Why did that fail?" | Summarise structured logs | High | S | Leaking content in speech | P3A (MVP) |
| I-03 | "Undo that" | Fear of letting it act | Revert the last Change Set | High for files | S | Over-promising for external actions | P3A (MVP) |
| I-04 | Voice Receipt | No time to read | One-sentence result plus doubts | High | S | Omitting a failure | P3A (MVP) |
| I-05 | Point-and-say | Describing things aloud is slow | UIA element under pointer at wake | High | M | Wrong element | P3B |
| I-06 | Dictation into any field | Typing | Speech to focused control | High | M | Wrong field | P3B |
| I-07 | Teach by narration | Writing automations is hard | Events + your spoken labels | Medium | L | Capturing private data | P5 |
| I-08 | Offline skills | Outages and cost | Local grammar runs verified skills | Medium-high | M | Stale skill | P5 |
| I-09 | File and schedule triggers | Repetitive chores | Event starts an approved skill | High | M | Unattended mistakes | P5 |
| I-10 | Visual task timeline | Trust and debugging | Action log as a replayable view | High | M | Sensitive content in history | P4 |
| I-11 | Agent peer review | Quality | Verifier or second agent reviews artifacts | High | S after P4 | Cost without benefit | P4 |
| I-12 | Voice project standup | Losing context | Summaries from project memory and Git | Medium | M | Stale memory | P5 |
| I-13 | Phone approvals | Away from desk | Companion app signs a specific approval | Medium | L | New remote attack surface | P8 or later |
| I-14 | Local workflow analytics | Not knowing what to automate | Suggest a skill after repeats, silently in a list | Medium | M | Feels like surveillance | P7, opt-in |
| I-15 | Context-aware suggestions | Missed help | Only on request or in the list; never unprompted speech | Medium | M | Annoyance, privacy | P7, opt-in |
| I-16 | Adapter SDK | Extensibility | Public manifest and test harness | High | L | Support burden | P8 |
| I-17 | Skill marketplace | Reuse | Signed, reviewed packages | Medium | L+ | Supply chain | After 1.0 |
| I-18 | Agent marketplace | Unclear | — | — | — | Novelty without a problem | Not planned |

Dynamic resource management is the governor (FR-G05), and cross-device work beyond approvals is out of scope before 1.0.
