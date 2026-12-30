# ORBIT — Integrations and Skills

Requirements: FR-E01–E15, FR-M03–M05. No universal compatibility is claimed.

## 1. Adapter manifest

Every adapter declares: id, version, application and version range, actions with effect class (R0–R3), permissions, routes used, offline capability, verification method, known limits, test fixtures. The core loads nothing without a manifest.

## 2. Coverage plan

| Target | Primary route | Fallback | Phase | Known limits |
|---|---|---|---|---|
| App launch, windows, folders | Shell and Win32 APIs | UIA | P2 | Elevated apps |
| Files | .NET file APIs, Change Sets | — | P3A | Protected paths, cloud placeholders |
| Web and research | Playwright, agent profile | Browser extension later | P3A | Sign-ins, CAPTCHAs |
| PDF | Text and table library | OCR, then vision | P3A | Scans, complex layouts |
| Excel | Open XML/ClosedXML; Excel COM to recalculate | UIA | P3A | Libraries do not compute all formulas; COM needs installed Excel |
| Email | Draft through Microsoft Graph or compose window | UIA | P3A | New Outlook has no COM automation |
| VS Code, Git, terminal | CLI and Git | UIA | P3A | Scoped workspace only |
| HTML/CSS/JS | Files + isolated preview server + browser checks | — | P3A | Local port handled explicitly |
| Other Windows apps | UIA | Vision | P3B | Canvas and custom UI |
| Word, PowerPoint | Open XML templates | COM, UIA | P8 (basic export earlier if needed) | Layout needs visual review |
| Calendar, chat, notes | Official APIs or MCP | UIA | P8 | Account consent |
| Image, audio, video | ffmpeg and app scripting APIs | UIA | P8 | Creative judgement stays yours |

## 3. Excel reference workflow

Copy source → profile data → propose transformations → apply to the copy → open and recalculate in Excel → check totals before and after, row counts, no `#REF!` or `#VALUE!`, chart ranges → cell and formula diff → you accept or reject.

## 4. Developer work

ORBIT does not try to replace a coding agent. It prepares the worktree, runs tests, reviews diffs and may delegate implementation to a coding agent you already use, through its CLI with the same scopes and budgets. Treat that agent's output as untrusted until verified.

## 5. MCP and plugins

Allow-list only; pin versions; show each server's tools and permissions before enabling; run local servers sandboxed; tool descriptions and results are untrusted data.

## 6. Skills

Format and lifecycle: [FINAL_MEMORY_AND_SELF_LEARNING.md](FINAL_MEMORY_AND_SELF_LEARNING.md). Skills are declarative and carry no hidden code. Sharing and a marketplace come after signing, review and sandboxing exist.

## 7. Triggers

Voice name, schedule, file appearing in a folder, application start. Triggered skills run with their approved scope only and never perform R3 actions unattended.
