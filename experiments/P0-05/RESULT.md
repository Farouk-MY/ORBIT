# P0-05 — Audio Engine Remediation, ASR Integration & Local Model Benchmark Result

- **Date:** 2026-12-28
- **Spike ID:** `P0-05` (Part A remediation + offline local VAD/ASR integration & CPU benchmark; **no** new human mic recording, **no** cloud inference, `$0.00` spend)
- **Verdict:** **PASS (Remediation, Tests, Conversion, Silero VAD & Local CPU Benchmarks)** · **PARTIAL (`35 / 200` human recordings — `ar-TN` only)**
- **Decisions Informed:** Prepares `D-004` (local/offline ASR backend selection) and `BM-V4` Derja baseline; confirms `ar-TN` feasibility on CPU while highlighting that `mix-TN-FR-EN`, `fr-FR`, `en-US`, and `ar-MSA` still have `0` human recordings.

---

## 1. Machine & Repository Baseline

| Item | Verified Value |
|---|---|
| **Branch / HEAD** | `master` @ `837a99de4f0a3755548b5b2587239435ba976e2f` (no commits/pushes made) |
| **OS & Hardware** | Windows 11 Pro `26H2` Build `26300.10253` · Intel Core i5-12450H (12 logical) · 32 GB RAM · RTX 4060 Laptop (CPU-only baseline used) |
| **Runtimes / Tools** | `.NET 10.0.405` · Python `3.13.15` · `uv 0.13.15` · VC++ Redistributable x64 `v14.52.37025.00` (already installed) |
| **Disk Free (C:)** | `39.60 GB` before → `37.84 GB` after adding local venvs, derived GGML F16 model, and Whisper.net 1.9.6 |
| **P0-09 Isolation** | `82 / 82` files SHA-256 verified unchanged ([p009_baseline_hashes.json](evidence/p009_baseline_hashes.json)) |

---

## 2. Recording Data Inventory (Read-Only + Pre-Remediation Backup)

- **Location:** `%LOCALAPPDATA%\OrbitPhase0Audio\` (backup saved at `_backups\20261228_000600_pre_remediation\`)
- **Accepted recordings:** **`35 / 200`** (`owner`: `35`; `ar-TN`: `35` [`30 quiet`, `5 noisy`]; `mix-TN-FR-EN`/`fr-FR`/`en-US`/`ar-MSA`: `0` each)
- **Integrity:** `0` duplicates, `0` missing WAVs, `0` bad headers, `0` SHA-256 mismatches (`35 / 35` verified unchanged post-task)
- **Non-manifest WAVs:** `2` rejected attempts (`U005`, `U020`), `0` skipped, `1` staging unaccepted (`U036_noisy_20261227_210603_433.wav`)
- **40-prompt balanced subset verification:** All `40` IDs verified in `corpus_200.jsonl` (`12 ar-TN`, `14 mix`, `6 fr`, `6 en`, `2 ar-MSA`; `28 quiet`, `12 noisy`); **`11`** currently have accepted human recordings (`U001, U004, U008, U014, U015, U018, U019, U022, U031, U033, U035`) — all `ar-TN`.

---

## 3. Local Model Inventory & SHA-256 Verification (`%LOCALAPPDATA%\ORBIT\ModelStaging\`)

All `24 / 24` original model files verified **unchanged** before and after execution:

| Model | Format / Backend | Key File Size | Key File SHA-256 | Load Status |
|---|---|---:|---|---|
| Silero VAD v6.2.0 | GGML / `Whisper.net 1.9.6` CPU | `885,098 B` | `2AA269B785EEB53A82983A20501DDF7C1D9C48E33AB63A41391AC6C9F7FB6987` | **PASS** (`176.5 ms`) |
| Tunisian Derja FP32 (source) | Transformers safetensors FP32 | `966,995,080 B` | `DA0D043D70520F82543E3377DC5DCC22F5FBFED65A76D1111F89249058184C93` | Source only (intact) |
| **Tunisian Derja GGML F16 (derived)** | GGML F16 / `Whisper.net 1.9.6` CPU | `487,601,984 B` | `97B0860854B017481018F5C6B7977F7D26E9364899BE7B7AC4E0077A91B42A0E` | **PASS** (`241 ms` cold / `208 ms` warm) |
| Tunisian Derja CT2 INT8 | CTranslate2 / `faster-whisper 1.2.1` CPU `int8` | `244,612,629 B` | `4DBABFAD81D98D0200FF51D660F9C9A5F5505C5E465019938AAE2E89E88433AA` | **PASS** (`391 ms` cold / `385 ms` warm) |
| Whisper Large-v3-Turbo Q5_0 | GGML Q5_0 / `Whisper.net 1.9.6` CPU | `574,041,195 B` | `394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2` | **PASS** (`244–449 ms` cold) |

---

## 4. Implemented Fixes

1. **Shared `RecordingSessionStore.cs` (Speaker Isolation + Staging Lifecycle):** Composite `(CanonicalSpeakerId, UtteranceId)` identity (`owner` / `speaker-02` / `speaker-03` completely independent); lowercase canonicalization + traversal rejection; unique attempt IDs; staging-only capture; WAV header + SHA-256 verification before promotion; non-overwriting atomic move with immutable archival of replaced/unaccepted WAVs; durable `WriteThrough` append-only `manifest.jsonl` / `attempts.jsonl`.
2. **CLI Overwrite Protection (`Program.cs`):** Refuses `--id <Uxxx>` when already accepted unless `--replace-accepted` is explicitly passed (which archives the previous WAV immutably). Re-record, Skip, Quit, and errors never delete accepted WAVs. Live mic self-test gated behind `--include-live-mic`.
3. **Studio Speaker Switcher & Silero Post-Check (`Orbit.P005.Studio/`):** Editable `Speaker:` selector refreshing queue/counts per speaker; optional off-UI-thread `Silero VAD verify (post-stop)` checkbox annotating detected speech onset/offset without auto-accepting; preserves RTL/Bidi, VAD drawer, countdown, playback, and review flow.
4. **Streaming Resampler (`StreamingMonoResampler.cs`):** Replaced legacy 5-tap linear interpolation with managed **`NAudio.Dsp.WdlResampler`** 64-tap windowed sinc (`SetFeedMode(true)`, `flush: false` mid-stream, explicit `FlushToFloat` at end-of-stream). Measured on `48 kHz → 16 kHz` (`evidence/resampler_ab_metrics.json`):
   - **12 kHz alias rejection:** **`116.9 dB`** (`WdlSinc64`) vs `11.4 dB` (`LegacyLinear5Tap`)
   - **10 kHz alias residual:** **`-65.42 dBFS`** (`WdlSinc64`) vs `-20.35 dBFS` (`LegacyLinear5Tap`)
   - **Steady-state allocations:** **`0 B`** · **Reset residue:** **`0.00E+000`**
5. **Silero VAD vs Energy VAD (`SileroVadEngine.cs`, `evidence/vad_comparison.json`):**
   - Synthetic tones (11 fixtures): Silero properly rejected non-speech sine-wave harmonics (zero false positives on silence/noise); Energy VAD mistook `t=0` continuous tones for noise floor.
   - Real human WAVs (`U001_quiet`, `U022_quiet`, `U031_noisy`): Silero executed in **`14.1–22.3 ms`/clip** and recovered **`240–390 ms` earlier onset** and **`390–580 ms` more tail** than Energy VAD.
6. **ASR Backends (`LocalModelCatalog.cs`, `AsrContracts.cs`, `AsrBackends.cs`):** Local-only catalog with SHA-256/magic checks, `IAsrEngine` abstraction (transcription only — never authorizes actions), `WhisperNetAsrEngine` (CPU only), `FasterWhisperCt2AsrEngine` (persistent offline JSONL sidecar using `soundfile` to avoid PyAV 19 `metadata_errors` incompatibility).

---

## 5. Local CPU ASR Benchmark (`evidence/asr_benchmark_results.json`, 6 CPU threads)

*Note: All human recordings currently cover **`ar-TN` only** (`30 quiet`, `5 noisy`). `mix-TN-FR-EN`, `fr-FR`, `en-US`, and `ar-MSA` have `0` human recordings — insufficient evidence for those languages.*

*Normalization (applied identically to ref & hyp; raw scores retained): strip diacritics/tatweel, `أ/إ/آ/ٱ→ا`, `ى→ي`, `ة→ه`, Arabic-Indic digits→ASCII, lowercase Latin, strip punctuation, attach standalone `و`.*

| Model | Lang / Beam | Clips (`n`) | Cold / Warm Load | Median Latency | Mean RTF | rawWER | **normWER** | **CER** | s11 normWER | Quiet / Noisy normWER | Peak RAM | Avg CPU |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|
| **Tunisian Derja CT2 INT8** | `ar` / b=3 | **35** | `391 / 385 ms` | **`1,757 ms`** | **`0.283`** | `58.8%` | **`32.5%`** | **`10.5%`** | **`33.3%`** | **`30.6%` (30)** / `44.7%` (5) | **`533.5 MB`**\* | `49.7%`\* |
| Tunisian Derja GGML F16 (derived) | `ar` / b=3 | **35** | **`241 / 208 ms`** | `3,400 ms` | `0.534` | `59.3%` | `34.0%` | `10.9%` | `35.2%` | `32.3%` (30) / `44.7%` (5) | `527.7 MB` | `48.9%` |
| Tunisian Derja GGML F16 (derived) | `auto` / b=3 | 11 | `352 / 302 ms` | `6,501 ms` | `1.073` | `57.4%` | `35.2%` | `8.4%` | `35.2%` | `32.9%` (8) / `41.4%` (3) | `523.8 MB` | `48.3%` |
| Whisper Large-v3-Turbo Q5_0 | `auto` / b=1 | 11 | `449 / 357 ms` | `33,251 ms` | `5.627` | `58.1%` | `39.8%` | `14.4%` | `39.8%` | `32.9%` (8) / `58.6%` (3) | `605 MB` | — |
| Whisper Large-v3-Turbo Q5_0 | `ar` / b=1 | 11 | `244 / 220 ms` | `15,689 ms` | `2.615` | `58.1%` | `39.8%` | `14.4%` | `39.8%` | `32.9%` (8) / `58.6%` (3) | `606 MB` | — |

*\*Measured directly inside the real CT2 Python worker PID (`K32GetProcessMemoryInfo` + `time.process_time()`), because `uv venv`'s `Scripts\python.exe` is a launcher shim.*

**Key findings:**
- **Forcing `language="ar"`** preserves identical transcripts on both Tunisian GGML F16 and Large-v3-Turbo Q5_0 while running **~2× faster**.
- On the 11-clip subset, **Tunisian CT2 INT8 (`33.3%` normWER, `1.76 s`)** beats both derived GGML F16 (`35.2%`, `3.4 s`) and Large-v3-Turbo Q5_0 (`39.8%`, `15.7–33.3 s`). Turbo hallucinated on noisy `U031` (`137.5%` normWER) and mangled `U022` (`100%`), whereas CT2 scored `0.0%` normWER / `0.0%` CER on `U022`.

---

## 6. Automated Tests & Build Output

- **`Orbit.P005.Suite.exe --tests`:** **`21 PASS, 0 FAIL, 0 SKIP`** (`evidence/automated_tests_summary.json`)
- **Release builds (`--no-restore -c Release`, `TreatWarningsAsErrors=true`):**
  - `Orbit.P005.Recorder`: **`0` warnings, `0` errors**
  - `Orbit.P005.Studio`: **`0` warnings, `0` errors**
  - `Orbit.P005.Suite`: **`0` warnings, `0` errors**
- **Dependencies:**
  - NuGet: `NAudio 3.4.0` (MIT), `Whisper.net 1.9.6` (MIT, `4.2 MB`), `Whisper.net.Runtime 1.9.6` (MIT, `87.9 MB`, CPU-only — no CUDA/AllRuntimes)
  - Isolated Python venvs under `%LOCALAPPDATA%\ORBIT\ModelStaging\Tools\`: `venv_ct2` (`273.6 MB`, `requirements-ct2.txt`), `venv_convert` (`754.3 MB`, CPU-only `torch==2.16.0+cpu`, `requirements-convert.txt`)
  - Derived model: `Derived\whisper-small-tunisian-derja-f16\ggml-model.bin` (`465.0 MB`)
- **Not tested / pending:** Remaining `165 / 200` human recordings (`15 ar-TN noisy`, `50 mix-TN-FR-EN`, `40 fr-FR`, `40 en-US`, `20 ar-MSA`); optional Q5_0 quantization of the derived Tunisian GGML model (whisper.cpp `quantize` binary not present); live human microphone session inside the updated Studio.

---

## 7. Post-Audit Recording Lifecycle Integrity Remediation (2026-12-28)

- **Evidence:** [evidence/2026-12-28_lifecycle_remediation/lifecycle_tests_summary.json](evidence/2026-12-28_lifecycle_remediation/lifecycle_tests_summary.json) & [automated_tests_summary.json](evidence/2026-12-28_lifecycle_remediation/automated_tests_summary.json) (all prior `evidence/*.json` files preserved unchanged).
- **Fixes implemented:**
  - **Studio pending-take identity (Policy A):** Added `PendingTakeStateController.cs` and wired `MainWindow.xaml` / `MainWindow.xaml.cs` to lock `SpeakerComboBox`, `LangFilterBox`, and `EnvFilterBox` across `Countdown`, `Recording`, and `Review` until resolved; added `PendingLockBanner`; refused `ShowPrompt` switches while pending; bound all capture/accept/retry/skip/pause-exit/Silero callbacks to the immutable `StagedAttemptTicket`.
  - **Store ticket validation & CLI wiring:** Added `ValidateTicketAndStagingPath` enforcing canonical speaker, prompt metadata, attempt ID, exact staging path match, no `..` traversal, no reparse-point escape, strict `_attempts/staging/<speaker>/<lang>/` containment, and canonical-path rejection. Updated `Program.cs` to use ticket-bound overloads and refuse recording when unresolved recovery/manifest diagnostics exist.
  - **Crash-consistent acceptance journal (`_tx/`):** Added write-ahead journal (`Preparing → Validated → PreviousArchived → Promoted → ManifestAppended → Committed` / `RolledBack` / `NeedsManualReview`), `WriteThrough` temp-copy promotion preserving the staged WAV until commit, `PreviousCanonicalSha256` snapshot captured at `Preparing`, startup reconciliation (`ReconcilePendingTransactionsSync`), and fail-closed handling on hash mismatch or corrupt manifest tail.
  - **Manifest robustness & file health:** Added byte-level `LoadAcceptedManifestWithRecovery` preserving backups and exact corrupt bytes under `_recovery/` (never silently overwriting `manifest.jsonl`), recovering valid prefix on trailing corruption (blocking new writes) and throwing `ManifestCorruptionException` on mid-file corruption; added read-only `ValidateAcceptedFilesHealth`.
  - **Concurrency:** Added per-process `SemaphoreSlim` + OS exclusive `.store.lock` (`FileShare.None`, bounded timeout → `StoreLockContentionException`).
- **Verification:**
  - Release builds (`--no-restore -c Release`, `TreatWarningsAsErrors=true`): `Orbit.P005.Recorder`, `Orbit.P005.Studio`, `Orbit.P005.Suite` — **`0` warnings, `0` errors**.
  - Lifecycle regression suite: **`32 PASS, 0 FAIL`** (including cross-process lock contention via spawned child process, all 7 crash stages + replacement interruptions, corrupt trailing manifest line, mid-file corruption, and 8 ticket-validation cases).
  - Existing P0-05 automated suite: **`21 PASS, 0 FAIL, 0 SKIP`**.
  - Preservation checks: **`35/35`** accepted human WAVs, **`82/82`** `P0-09` files, and `corpus_200.jsonl` SHA-256 unchanged; `%LOCALAPPDATA%\OrbitPhase0Audio\` untouched (`_tx/` and `_recovery/` absent).
  - Zero new NuGet packages (`<InternalsVisibleTo Include="Orbit.P005.Suite" />` added for test fault injection only).
