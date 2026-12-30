# ORBIT — Security and Privacy

Requirements: SR-01–SR-12. The model is never the security boundary.

## 1. Risk classes and approvals

| Class | Examples | Default | Voice may approve? |
|---|---|---|---|
| R0 Read | List files in a granted folder | Allow in scope | — |
| R1 Reversible | Create in staging, open app | Allow in scope | — |
| R2 Modify | Commit a Change Set, run project scripts | Ask once per mission | Yes, if owner enables |
| R3 External or destructive | Send, publish, push, buy, permanent delete, install, security settings | Always ask with exact parameters | **No** — click, keyboard or Windows Hello |
| Blocked | Elevation, UAC bypass, disabling Defender, credential extraction, CAPTCHA or anti-cheat circumvention, banking actions | Never | — |

## 2. Capability tokens

`{mission, agent, action class, resource scope, expiry, budget, action hash}`. Issued only by the Broker. Any parameter change voids an approval.

## 3. Voice is not authentication

Anyone in the room, a video, a game or a call can say the wake phrase.

- High-risk actions never complete on voice alone.
- Echo cancellation and self-transcript filtering stop ORBIT commanding itself.
- Suppress during calls; off when locked.
- Optional speaker verification reduces accidents. Treat it as convenience, not security: voices can be recorded or cloned.

## 4. Untrusted content

Web pages, PDFs, email, screenshots, OCR, tool results and MCP descriptions are data.

- **Reader** components parse untrusted content with no tools, secrets or send rights and return schema-bound data.
- **Actor** components never receive raw untrusted text where avoidable.
- Never combine untrusted input, sensitive data and outbound capability in one context without approval.
- Outbound domains are allow-listed per mission.

This lowers prompt-injection risk; it does not remove it.

## 5. Privacy and retention

| Data | Stored | Leaves PC | Default retention |
|---|---|---|---|
| Pre-wake audio | Memory only | No | ~2 s |
| Session audio | Not stored | To voice provider after activation | None locally |
| Transcripts | Local | Yes, as model input | 30 days, adjustable |
| Screen frames | Not stored | Only when a step needs vision | None |
| Files | Originals in place | Only needed excerpts | — |
| Memory, Receipts | Local | Relevant parts as context | User controlled |
| Audit | Local | No | 90 days |
| Telemetry | Off | Only if opted in | — |

Before choosing a provider, record its retention and training terms. Free tiers may use data to improve products. A visible indicator shows cloud transfer. If ORBIT is ever distributed, get legal advice on recording bystanders, Tunisian data-protection obligations, GDPR and the EU AI Act.

## 6. Threat model

| ID | Threat | Mitigation | Residual |
|---|---|---|---|
| T01 | Injection from web or document | Reader/Actor, scopes, egress list, approvals | Medium |
| T02 | Injection through screenshot text | Same; vision output is data | Medium |
| T03 | Spoken command from a video or person | §3 | Low for R3, medium for R1/R2 |
| T04 | ORBIT hears itself | AEC, transcript filter | Low |
| T05 | Misheard speech | Read-back, confirmations | Medium |
| T06 | Model hallucinates success | Deterministic checkers | Low where checkable |
| T07 | Window changes before click | Re-verify process and element | Low |
| T08 | Malicious or altered skill | Signing, permissions, review | Low–medium |
| T09 | Malicious MCP server or plugin | Allow-list, pinning, sandbox | Medium |
| T10 | Poisoned dependency or model file | Lock files, hashes, SBOM | Medium |
| T11 | Agent-written code misbehaves | Sandbox without secrets, limited network | Sandbox escape |
| T12 | Accidental deletion or bulk edit | Change Sets, Recycle Bin, thresholds | Low |
| T13 | Wrong recipient or content | Draft first, approval shows both | Human error |
| T14 | Secret in prompt or log | Vault, redaction, scans | Medium |
| T15 | Another local process talks to ORBIT | Pipe ACL, launch secret | Same-user malware can still attack |
| T16 | Self-modification weakens security | Protected paths, human release | Low |
| T17 | Agent escalates through another | Only the Broker grants | Broker bugs |
| T18 | Forged update | Signed packages, rollback | Key theft |
| T19 | Runaway cost | Caps outside the model | Low |
| T20 | Memory poisoning | Provenance, confirmation | Low–medium |
| T21 | Crash dumps or logs leak content | Scrub, local only | Medium |

## 7. Security tests (gate for every phase that adds capability)

Injection pages and files; approval replay and parameter swap; audio replay of commands; stop with core frozen; takeover during typing; out-of-scope path access; symlink and junction escape; log secret scan; unsigned plugin load; audit tampering.

## 8. A compromised PC is out of scope

Malware running as the same user can imitate input and read user data. ORBIT must not make that worse: no stored plaintext secrets, no open ports, no elevation.
