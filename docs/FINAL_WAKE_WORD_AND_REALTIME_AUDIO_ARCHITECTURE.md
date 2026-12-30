# ORBIT — Wake Word and Real-Time Audio Architecture

Requirements: FR-V01–V13, NFR-08, SR-04, SR-10. Targets: PERF-01…07, 13, 14.

## 1. Pipeline

```mermaid
flowchart LR
  MIC[Selected microphone<br/>WASAPI] --> AEC[Echo cancellation]
  SPK[Speaker loopback reference] --> AEC
  AEC --> BUF[Ring buffer 2 s<br/>memory only]
  BUF --> VAD[Voice activity]
  VAD --> KWS[Keyword spotter<br/>wake and stop]
  KWS -- wake --> ACK[Cached acknowledgment + capsule]
  KWS -- wake --> VF[Voice Front session]
  BUF -- pre-roll --> VF
  KWS -- stop --> BRK[Policy Broker: halt]
  VF <--> CORE[Mission core]
  VF --> SPK
```

The audio pipeline lives in the resident `orbit-shell` process. Raw audio stays in memory and is overwritten.

## 2. Wake word

| Engine | Fit | Licence and cost | Verdict |
|---|---|---|---|
| sherpa-onnx keyword spotting | Open vocabulary: a typed phrase works without training, so the phrase is user-configurable | Apache-2.0, free [S-21] | **Primary candidate** |
| Custom openWakeWord model | Needs training per phrase | Code Apache-2.0; shipped models CC BY-NC-SA (non-commercial) [S-19]; check training-data licence too [S-20] | Challenger |
| Porcupine | Mature | Free tier reported ended 30 June 2026 [S-18] | Only if the owner will pay |

**About the phrase "Orbit".** It is short, an everyday English word and close to French "orbite". Short phrases tend to trigger more false accepts. Keep "Orbit" as the owner's target, test it against "Hey Orbit" in P0-02, and choose with data (D-002). Agent names are never wake words.

## 3. Echo cancellation (required for barge-in)

Without it ORBIT hears itself on laptop speakers and interrupts or commands itself.

1. Try the Windows communications capture path and read which audio effects are actually active; support depends on the driver [S-35][S-36].
2. Otherwise run WebRTC AEC3 with the speaker loopback as reference.
3. With headphones detected, bypass.
4. Test that the communications path does not lower the volume of music or games (Windows can duck other audio).

While ORBIT is speaking, transcripts that match its own output are discarded as a second guard.

## 4. Pre-roll and turn detection

- Keep 2 s of audio so "Orbit open Chrome" in one breath is complete.
- Voice activity detection gates the keyword spotter and endpointing.
- Endpointing follows the provider's turn detection, with a local silence fallback.

## 5. When the microphone is off

| Condition | Default |
|---|---|
| Muted by user | Capture stream closed |
| Screen locked or lid closed | Closed |
| User idle 10 min | Closed, so the laptop can sleep; reopens on input [S-37] |
| Battery saver | Wake word off, push-to-talk on |
| Another app recording (call, meeting) | Wake and speech suppressed |
| Do Not Disturb | Captions instead of speech |
| Gaming Mode | Wake word off, push-to-talk on (teammates and game audio can trigger it) |

An open capture stream can stop Windows from sleeping. Verify with `powercfg /requests` (P0-14). Windows will also show its microphone-in-use indicator while wake listening is on; that is expected and honest.

## 6. Devices

- Default capture is the **built-in or wired microphone**. Opening a Bluetooth headset microphone usually switches it to the hands-free profile and degrades playback.
- Handle unplug, default-device change and permission denial. Never silently switch to another microphone.

## 7. Voice Front / Mission Core split

The voice model converses. It does not operate the computer.

| Voice Front may call | It may never |
|---|---|
| `start_mission(text)`, `steer`, `pause`, `cancel`, `get_status`, `answer_approval(low_risk_only)` | Run files, shell, browser, input, or grant permissions |

This gives early spoken responses while work runs, lets the voice and planner use different vendors, and limits the damage from injected audio. GPT-Live's "client delegation" follows the same pattern [S-22]; OpenAI's docs also warn that a spoken refusal does not stop a tool from running [S-23], which is why the Broker decides.

Both the provider's input transcript and the resulting mission text are logged and shown for consequential requests, because a speech-to-speech model can act on something it misheard.

## 8. Voice adapters and providers

| Adapter | Candidate | Published price (check again at build time) | Notes |
|---|---|---|---|
| A. Full duplex with delegation | GPT-Live 1.x [S-22][S-24] | about $0.05 per active minute, plus backend model [S-25] | Billed by session time [S-24]; close idle sessions |
| B. Native audio live | Gemini Live [S-26] | about $0.005/min in, $0.018/min out before history re-billing | 70+ languages claimed; the Duplex variant is reported as English-optimised |
| C. Cascade | Streaming STT → planner → streaming TTS | STT about $0.002–0.004/min [S-34] plus LLM and TTS | Most controllable; Azure lists `ar-TN` recognition and two Tunisian voices [S-32][S-33] |

No provider is chosen yet (D-004). P0-04 runs the same test set on all three.

### Estimated monthly voice cost

Assumption: 30 active minutes a day, 22 days (660 min). **[Estimate]**, excludes planner tokens.

| Path | About |
|---|---|
| Gemini Live, half listening half speaking | $8 floor; history re-billing adds more |
| A small realtime model at ~$0.021/min cached [S-27] | $14 |
| GPT-Live at $0.05/min | $33 |

Waiting for the wake word costs nothing in the cloud.

## 9. Tunisian Arabic

This is the largest product risk in voice.

- A community model card reports Whisper large-v3 above 50% word error on Derja and its own fine-tune near 32%, self-reported [S-29].
- A small open voice-agent test reported 67% success on Derja against 100% on French and English [S-31].
- Research corpora exist for evaluation [S-30]. Code-switching results for other Arabic dialects do not transfer automatically [S-28].

Design consequences: build a Derja evaluation set from the owner's own commands before choosing a provider; bias recognition with a personal vocabulary (project names, apps, people); always confirm consequential entities; allow pinning French or English for precise commands. A local fine-tuned model is an offline experiment, not the MVP path.

## 10. Offline behaviour

Wake, push-to-talk, stop, mute, Gaming Mode, open-application commands and verified deterministic skills should work without network, using a small local command grammar. Free conversation needs the cloud.

## 11. Session lifecycle

```mermaid
stateDiagram-v2
  [*] --> Armed
  Armed --> Listening: wake or push-to-talk
  Listening --> Thinking: end of turn
  Thinking --> Speaking
  Speaking --> Listening: barge-in or follow-up
  Speaking --> Armed: 8 s silence, close cloud session
  Thinking --> Executing: mission started
  Executing --> Speaking: update or result
  Executing --> Armed: no conversation, mission continues
  Armed --> Muted: mute
  Muted --> Armed: unmute
```

A running mission does not keep a paid voice session open.

## 12. Failure behaviour

| Failure | Behaviour |
|---|---|
| Provider or network down | Cached phrase says so; offline commands remain |
| Microphone lost | Tray warning; no silent fallback |
| Wake engine crash | Restart once, then push-to-talk with warning |
| Spending cap reached | Voice switches to cheapest allowed path or push-to-talk and says so |
