# ORBIT — Decisions and Open Questions

Status: **Owner** = you stated it. **Proposed** = recommendation awaiting your approval. **Spike** = decided by Phase 0 data.

## 1. Decisions

| ID | Decision | Status |
|---|---|---|
| D-001 | Voice-first; text is a fallback | Owner |
| D-002 | Wake phrase "Orbit"; compare with "Hey Orbit" before fixing the default | Owner + Spike P0-02 |
| D-003 | sherpa-onnx open-vocabulary wake and stop words; openWakeWord challenger; no Porcupine unless paid | Proposed, P0-02 |
| D-004 | Voice Front / Mission Core split; provider chosen by bake-off | Proposed, P0-04 |
| D-005 | Local stop keyword and Broker-owned hotkey that work offline | Proposed |
| D-006 | Voice must NEVER approve R3 actions. Authorization remains under the Policy Broker. | Owner (Confirmed) |
| D-007 | Tauri 2 + React + TypeScript desktop UI shell (Compact Capsule, Mission Control, Settings, with Rust/Win32 native integration where justified) + .NET 10 Core and Policy Broker over local Named Pipes; Native WPF capsule retained in `experiments/P0-06/orbit-wpf-poc/` as completed comparison prototype (subject to re-evaluation if measured production behavior changes materially) | Owner + Spike P0-06 |
| D-008 | C# / .NET 10 for resident, broker, core and workers; TypeScript for Mission Control | Proposed |
| D-009 | Separate shell, broker, core and workers | Proposed |
| D-010 | ACL named pipes with per-launch secret | Proposed |
| D-011 | Own deterministic scheduler; agent framework only if it earns its place | Spike P0-12 |
| D-012 | Windows UIA behind an adapter; background input driver only after audit | Spike P0-08 |
| D-013 | Playwright with a dedicated agent profile | Proposed |
| D-014 | Window-scoped capture, off by default | Proposed |
| D-015 | MXC process container for code; no reliance on session isolation | Proposed, P0-13 |
| D-016 | SQLite + FTS5; Credential Manager; no vector DB at start | Proposed |
| D-017 | MCP with allow-list and pinning | Proposed |
| D-018 | Multi-vendor Model Gateway with dated price sheet | Owner + Proposed |
| D-019 | API → file → DOM → UIA → keyboard → vision → coordinates | Owner |
| D-020 | One foreground lease; no automatic retake | Proposed |
| D-021 | Gaming Mode disables the wake word by default. Push-to-Talk remains available. (No hooks or overlay.) | Owner (Confirmed) |
| D-022 | Suppress wake and speech during calls | Proposed |
| D-023 | Release the microphone on lock and idle | Proposed |
| D-024 | Built-in or wired mic by default, not a Bluetooth mic | Proposed |
| D-025 | Self-evolution = reviewed patch pipeline with protected paths | Owner + Proposed |
| D-026 | OV certificate or Store for signing | Deferred to P8 |
| D-027 | "ORBIT" is a codename. Other AI assistants already use the name [S-46][S-47] and there are trademark filings [S-48] | Proposed |
| D-028 | Antigravity reads `AGENTS.md`, `.agents/rules`, `.agents/skills`; no legacy workflows; Request Review preset | Proposed |

### D-007 Resolution Note (2026-12-31, post-P0-06)

- **Selected direction:** **Tauri 2 + React + TypeScript** for the desktop UI shell (with targeted Rust/Windows API integration for native shell lifecycle) paired with **.NET 10** for the Core and Policy Broker over local Named Pipes.
- **Supporting P0-06 evidence (`experiments/P0-06/RESULT.md`, `experiments/P0-06/D007_RECOMMENDATION.md`, PR #1 merged at `2204d55`):** On the target Windows 11 `26H2` machine (`i5-12450H`, Intel UHD Graphics + RTX 4060 Laptop, `125%` DPI), Tauri 2 (`v2.13.1`, Edge WebView2 `159.0.4402.78`) achieved `562.0 ms` warm startup p50, `105.92 MB` static-rest / `97.30 MB` 5-minute idle Private Working Set (`0.026%` CPU, `3.65 MB` for the Rust host process itself), and `9.23%` Speaking `60 fps` iGPU (`0 MB` dGPU VRAM), while unifying Capsule and Mission Control in one React + TypeScript UI stack.
- **Why default hardware-rendered WPF was not selected on this machine:** Default hardware-rendered WPF (`.NET 10`) measured `348.72 MB` static-rest and `414.54 MB` 5-minute idle Private Working Set because Intel 12th-Gen+ integrated GPUs omit native Direct3D 9 drivers, routing WPF's D3D9Ex renderer through Intel's `igd9trinity64.dll` D3D9-on-12 translation layer (`322.03 MB` WDDM shared GPU memory).
- **Preservation & scope qualification:** The completed WPF prototype (`experiments/P0-06/orbit-wpf-poc/`) and all P0-06 benchmark artifacts remain preserved. Shell-only P0-06 measurements do **not** establish that the whole ORBIT application satisfies its `PERF-*` gates. `D-007` remains eligible for future re-evaluation (including `RenderMode.SoftwareOnly` WPF or alternative WebView lifecycle policies) if measured production behavior changes materially.

## 2. Open questions

| ID | Question | Why it matters | If unanswered |
|---|---|---|---|
| Q-01 | Windows 11 edition and build? (`winver`) | Isolation and audio APIs | Resolved via `P0-01`: Windows 11 Pro `26H2` (Build `26300.10253`, 64-bit) |
| Q-02 | Monthly API budget? | Voice provider choice | Cap $20, **[Estimate]** |
| Q-03 | Which three languages matter most at first? | Test set, provider | Derja, French, English |
| Q-04 | Mostly speakers or headphones? | Echo cancellation priority | Speakers (harder case) |
| Q-05 | Hours per week available? | Schedule | 15 |
| Q-06 | What must never leave the laptop? | Privacy rules | Credentials, personal documents, banking |
| Q-07 | May voice approve R2 actions? | Convenience vs safety | No until you enable it |
| Q-08 | Top five apps after files, browser and Excel? | Adapter order | VS Code, terminal, Git, Word, mail |
| Q-09 | Personal, academic or commercial product? | Licences, name, signing, legal | Personal |
| Q-10 | Which games, if any, for the voice companion? | Gaming rules | None |
