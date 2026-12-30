# ORBIT — Change Log

Compares `ORBIT_Antigravity_Planning_Pack.zip` (24 Dec) with this package. The original ZIP was not modified. Its documents are superseded; do not mix them into the new project folder.

## 1. Review of the original pack

**Completeness:** every file in its document map and both images were present. The full 18-section research report was not inside (only a summary); it was compared with the report delivered on 24 December in this project. The pack contained no source links.

### Defects and contradictions

| # | Finding | Where | Fix |
|---|---|---|---|
| 1 | Diagram sent typed text through the wake-word detector and omitted the approval path to the Broker | 05 | New diagrams |
| 2 | "Start with Windows" opt-in versus "starts automatically subject to settings" | 02 vs owner brief | Explicit first-run choice |
| 3 | Idle memory goals sit badly with a WebView2 shell that stays alive | 05, 07, 08 | Native shell proposal, spike |
| 4 | "Distinguish interruption from cancel" with no design | 02 | Interruption types table |
| 5 | Agent roles differed from the earlier report | 04 | Pack's roles kept (they match the concept image) |
| 6 | Handoff relied on pasting a prompt and asked for nine more overlapping documents | 13 | `AGENTS.md`, rules, skills, one set of documents |
| 7 | UX spec dropped the reference's home button and two switches | 01 | Mapped to Mission Control, Mic, Gaming |
| 8 | Concept image conflicts with the spec: permanent agent panel, taskbar icon, colour-only status, very wide capsule | assets | Listed with decisions |

### Missing requirements now added

Echo cancellation; pre-roll; voice-activity detection; self-trigger suppression; local stop word; stop hotkey; spoken-command spoofing and approval rules; call, lock and idle suppression; sleep and battery effects; Bluetooth microphone behaviour; game audio triggering the wake word; voice architecture choice and cost; numeric latency targets; first-run setup; code signing; Smart App Control; IPC and data model; development-agent permissions; name conflict; requirement IDs and traceability; effort estimates.

## 2. Changes from the 24 December report

| Topic | Before | Now | Why |
|---|---|---|---|
| Shell | Tauri 2 + React | .NET/WPF capsule, React only in Mission Control (proposed) | Voice-first resident process; memory evidence |
| Voice | Phase 5 add-on | Phase 2 and the centre of the design | Owner clarification |
| Idle budget | ≤ 200 MB | 150 MB target, 250 MB gate, all processes | Realistic split |
| Stop latency | ≤ 200 ms | 100 ms target, 200 ms hard gate | Safety |
| Signing | "Signed installer" | OV certificate or Store | Artifact Signing not open to individuals in Tunisia |
| Gemini computer use | Not researched | Documented as candidate | Gap closed in part |
| Dev environment | Not covered | Antigravity rules, skills, permissions | Owner's tool |

## 3. File mapping

| Original | Final |
|---|---|
| 00 charter | Vision, Requirements |
| 01 UX | UX and Voice |
| 02 voice | Wake word and audio |
| 03 capabilities | Computer control, Integrations |
| 04 multi-agent | Multi-agent |
| 05 architecture | System architecture, Technology stack |
| 06 security | Security and privacy |
| 07 performance | Performance and Gaming |
| 08 candidates and Phase 0 | Technology stack, Phase 0 plan |
| 09 roadmap | Phased roadmap |
| 10 benchmarks | Benchmarks |
| 11 research baseline | Research sources |
| 12 decisions | Decisions and questions |
| 13 handoff, START_HERE | Antigravity instructions, `AGENTS.md`, `.agents/` |

## 4. Preserved

Routing ladder, deterministic Broker, lanes, single foreground lease, Change Sets, Receipts, skill compiler, gaming restrictions, demo scenario, agent names, "no code before approval".
