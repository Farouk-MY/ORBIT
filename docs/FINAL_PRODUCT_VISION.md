# ORBIT — Final Product Vision

Status: final planning draft for owner approval (25 Dec 2026). "ORBIT" is an internal codename (see D-027).

## 1. One sentence

ORBIT is a Windows resident you talk to, which does real work beside you, shows what it changed, proves what it verified, and gets cheaper and faster at work you repeat.

## 2. The experience

1. Windows starts. ORBIT sits in the tray, if you chose that at first run.
2. You say the wake phrase. A small capsule appears near the top of the screen and a short cached voice answers ("Yes sir", "Oui monsieur", "تفضل", or your own).
3. You speak in Derja, Arabic, French, English or a mix.
4. ORBIT starts working while still talking with you. You can interrupt, correct, pause or stop at any moment.
5. It ends with one spoken sentence and an optional Receipt.

Example requests:

- "Orbit, افتح المشروع وشوف علاش الـtests تفشل، أصلح المشكلة وورّيني شنوّة تبدّل."
- "Orbit, اجمع الفواتير من هذا المجلد، حضّرلي Excel فيه chart، وعلّمني بالقيم اللي موش متأكد منها."
- "Orbit, research the latest Flutter guidance and compare the sources."
- "Orbit, خلّي أحمد يحلل الـbackend وفاروق يخدم الـfrontend، وبعد عزيز يختبر ومصطفى يعمل security review."
- "Orbit, وقف كل شيء، باش نلعب."

The "Iron Man assistant" feeling comes from four measurable things, not from persona: fast acknowledgment, natural interruption, awareness of what you are pointing at or working in, and honest reports.

## 3. Market reality (why the vision is adjusted)

| Product | What it already offers | What this means for ORBIT |
|---|---|---|
| OpenAI Skydive (Windows since 18 Dec 2026) [S-01] | Voice, live screen, its own cursor, approvals | "Talks and clicks" is not a differentiator. Do not race it on live-screen latency |
| Windows Copilot [S-43] | Opt-in "Hey Copilot"; local file actions announced as coming to Copilot+ PCs | The OS vendor is moving into the same space |
| Gemini desktop [S-44] | Computer use in its own virtual display (reported for Mac) | "Keeps your cursor free" will not stay unique |

## 4. Differentiators

1. **Work beside me** — background routes first; your input always wins and control is never silently retaken.
2. **Change Sets** — see the diff before it is committed; undo where technically possible.
3. **Verified Receipts** — "Done" only when a check passed.
4. **Skill replay** — a successful workflow becomes a tested deterministic skill.
5. **Lanes with separated privileges** — agents are a safety and parallelism mechanism, not just names.
6. **Your choice of providers**, local state, and a measured Tunisian Arabic experience.

No single item is new on its own. The bet is that the combination, done reliably, is worth switching for. This is a hypothesis to test with daily use after the MVP.

## 5. Principles

1. Voice first; text is a fallback for precision, silence and accessibility.
2. The voice talks; the Policy Broker decides; workers act; the Verifier checks.
3. A model is never the security boundary.
4. Quiet by default: no cloud audio before activation, no continuous screen capture, no GPU use when idle.
5. Say what cannot be done.
6. Every performance claim needs a measurement on the target laptop.

## 6. First user

The owner: developer and power user on Windows 11 (i5-12450H, 32 GB, RTX 4060 8 GB). Build for one real user first; generalise later.

## 7. Not promised

Control of every application or secure surface; four physical mice; unrestricted autonomy; perfect Derja recognition; full offline conversation; self-modification of protected components; "1000× faster" than anything; control of competitive games.

## 8. Success

After four weeks of daily use: the owner chooses voice for at least a defined set of recurring tasks, false "Done" reports stay under the gate in BM-T2, and the laptop's sleep, battery and games behave as before.

## 9. Terms

**Voice Front** conversational model or pipeline that speaks and listens. **Mission** a user goal. **Task** a step owned by one agent. **Lane** an execution environment. **Lease** exclusive right to drive the visible desktop. **Change Set** staged modifications. **Receipt** evidence-backed result. **Skill** versioned tested workflow. **Broker** deterministic authorisation process.

Sources: [RESEARCH_SOURCES.md](RESEARCH_SOURCES.md).
