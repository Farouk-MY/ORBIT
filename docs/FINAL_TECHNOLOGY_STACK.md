# ORBIT — Technology Stack and Decision Matrix

Status: proposals until the Phase 0 gate. Versions marked with a source were seen on 24–25 Dec 2026; re-check all at install time and pin with lock files and hashes.

## 1. The main change: the resident shell

The earlier plan used Tauri 2 + React for the shell. Voice-first changes the priority: one process must be resident all day, show a capsule quickly and own the microphone.

Evidence (third-party app measurements, different apps, not ORBIT):

- A native Windows tray app idled near 23 MB private bytes [S-38].
- A Tauri app with its WebView2 alive in the tray measured about 140–240 MB private working set [S-39].
- Setting WebView2 to low memory while hidden reduced it substantially [S-40].
- Transparent WebView2 windows were reported fragile on a recent runtime [S-41].

### Weighted comparison (judgement scores 1–5, not measurements)

| Criterion | Weight | .NET native shell (WPF) + on-demand WebView2 | Tauri 2 + .NET core | Electron + Node | WinUI 3 |
|---|---|---|---|---|---|
| Idle footprint | 25 | 5 | 3 | 1 | 4 |
| Windows integration (audio, UIA, hotkeys, overlay) | 25 | 5 | 3 | 2 | 4 |
| Fit with owner's React/TS skills | 15 | 2 | 4 | 5 | 1 |
| Capsule design freedom | 15 | 4 | 4 | 4 | 3 |
| Moving parts (languages, IPC) | 10 | 4 | 2 | 3 | 4 |
| Maturity for overlay windows | 10 | 5 | 3 | 4 | 2 |
| **Weighted total (of 500)** | | **430** | **320** | **280** | **320** |

**Recommendation (D-007):** .NET shell, WPF capsule, WebView2 + React only for Mission Control. **Cost:** the owner must learn some C#/XAML, or lean on Antigravity for it. **Fallback:** Tauri 2 shell with the same .NET broker and core, chosen if P0-06 shows the WPF capsule cannot reach the visual quality wanted.

## 2. Stack

| Area | Choice | Fallback or challenger | Licence | Verify in |
|---|---|---|---|---|
| Runtime | .NET 10 LTS, C# | — | MIT | P0-01 |
| Capsule | WPF (+ SkiaSharp or Composition for the orb) | WinUI 3 (Windows App SDK 2.7.2 [S-13]); Tauri 2.13 [S-51] | MIT | P0-06 |
| Mission Control | WebView2 + React + TypeScript | — | MIT (React) | P3A |
| Audio I/O | WASAPI through NAudio or CsWin32 | — | MIT | P0-03 |
| Echo cancellation | Windows communications path | WebRTC AEC3 | BSD-style (WebRTC) | P0-03 |
| Voice activity | Silero VAD (ONNX) | WebRTC VAD | MIT | P0-02 |
| Wake and stop words | sherpa-onnx KWS | custom openWakeWord | Apache-2.0 | P0-02 |
| Voice Front | Adapter; provider open | 3 candidates | Commercial | P0-04 |
| Planner / execution models | Model Gateway, multi-vendor | — | Commercial | P0-18 |
| Agent loop | Microsoft Agent Framework for .NET (1.29 seen [S-14][S-50]) | Direct provider SDKs | MIT | P0-12 |
| Scheduling and policy | Own deterministic code | — | — | P1 |
| Browser | Playwright for .NET | Extension adapter later | Apache-2.0 | P0-10 |
| UI Automation | Windows UIA behind an adapter (evaluate FlaUI) | Cua Driver [S-07] | check each | P0-08 |
| Capture | Windows.Graphics.Capture | DXGI Duplication | OS | P0-08 |
| Excel / Office | Open XML SDK or ClosedXML; Excel COM to recalculate | Microsoft Graph for cloud files | MIT | P0-11 |
| PDF | PdfPig (check) + OCR | Vision model | Apache-2.0; avoid AGPL libraries | P0-11 |
| Sandbox | MXC process container [S-04] | No code execution | MIT | P0-13 |
| Tools | MCP 2026-07-28 with allow-list [S-12] | CLI adapters | open | P3A |
| Storage | SQLite + FTS5 | — | Public domain | P1 |
| Secrets | Credential Manager / DPAPI | — | OS | P1 |
| Logs and traces | Structured logs + OpenTelemetry, local only | — | Apache-2.0 | P1 |
| Installer and signing | Per-user installer, OV code-signing certificate | MSIX / Microsoft Store | — | P8 |

**Signing:** Azure Artifact Signing is limited to individuals in the USA and Canada [S-42]. From Tunisia, plan for an OV certificate (roughly $150–300 a year) or Store distribution. Smart App Control can block unsigned builds; check its state in P0-01.

**Rejected:** UI-TARS and Agent TARS as dependencies (repository archived [S-09]); Python as the resident runtime (footprint and packaging), though fine for evaluation scripts; a vector database at start; a proprietary foundation model; windows session isolation as a foundation [S-06].

## 3. Model Gateway

One interface for chat, tool calls, vision, computer use, speech. Each model is configuration with capabilities, price, data policy and region, in a dated file.

| Role | Need | Examples to benchmark |
|---|---|---|
| Voice Front | Latency, languages | GPT-Live, Gemini Live, cascade |
| Supervisor / repair | Reasoning | Claude Opus 5.6, or the equivalent from OpenAI or Google |
| Executor / computer use | Tool reliability | Claude Sonnet 5.6, or equivalent |
| Router / summary | Cheap, fast | Claude Haiku 5.5, a small competitor, or local ~9B |
| Local (optional) | Privacy, offline | Intent grammar, VAD, wake; a small LLM only after P0 |

Note: this package was prepared by an Anthropic model. Choose providers by your own benchmarks.

Illustrative planner cost **[Estimate]**: a 40-call mission with 30k cached, 3k new input and 400 output tokens per call on a $2/$10 model with $0.10 cache reads [S-49] is about $0.6; without caching about $2.8.

## 4. Local models on 8 GB VRAM

A 9B model at 4-bit needs around 6–7 GB, which leaves nothing for a game. Local models are on-demand and off in Gaming Mode. Do not use a small local model to authorise or to drive the desktop.
