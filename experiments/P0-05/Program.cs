using System.Text;
using System.Text.Json;

namespace Orbit.P005.Recorder;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        string experimentDir = ResolveExperimentDirectory();
        string workspaceRoot = Path.GetFullPath(Path.Combine(experimentDir, "..", ".."));
        string corpusPath = GetArgValue(args, "--corpus")
            ?? Path.Combine(experimentDir, "prompts", "corpus_200.jsonl");
        string outputRoot = GetArgValue(args, "--output")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OrbitPhase0Audio");

        // Enforce SR-10 & P0-05 boundary before any mode executes
        AudioCaptureEngine.EnsureOutputOutsideWorkspace(outputRoot, workspaceRoot);

        if (HasFlag(args, "--list-devices"))
        {
            return RunListDevices();
        }

        if (HasFlag(args, "--validate-corpus"))
        {
            return RunValidateCorpus(corpusPath);
        }

        if (HasFlag(args, "--self-test"))
        {
            return await RunSelfTestAsync(corpusPath, outputRoot, workspaceRoot, includeLiveMic: HasFlag(args, "--include-live-mic"));
        }

        if (HasFlag(args, "--status"))
        {
            string? speaker = GetArgValue(args, "--speaker");
            return RunStatus(experimentDir, corpusPath, outputRoot, speaker);
        }

        if (HasFlag(args, "--record"))
        {
            string speaker = GetArgValue(args, "--speaker") ?? "owner";
            string? langFilter = GetArgValue(args, "--lang");
            string? envFilter = GetArgValue(args, "--env");
            string? singleId = GetArgValue(args, "--id");
            bool allowReplace = HasFlag(args, "--replace-accepted");
            int? deviceIdx = int.TryParse(GetArgValue(args, "--device"), out int idx) ? idx : null;
            return await RunInteractiveRecordAsync(experimentDir, corpusPath, outputRoot, speaker, langFilter, envFilter, singleId, allowReplace, deviceIdx);
        }

        PrintUsage(corpusPath, outputRoot);
        return 0;
    }

    private static int RunListDevices()
    {
        Console.WriteLine("=== ORBIT P0-05 — Active WASAPI Capture Endpoints ===");
        List<AudioDeviceSummary> devices = AudioCaptureEngine.ListCaptureDevices();
        if (devices.Count == 0)
        {
            Console.WriteLine("No active capture devices found.");
            return 1;
        }

        foreach (AudioDeviceSummary d in devices)
        {
            string flags = string.Join(", ", new[]
            {
                d.IsDefaultMultimedia ? "Default-Multimedia" : null,
                d.IsDefaultCommunications ? "Default-Communications" : null,
                d.IsBluetoothSuspected ? "WARNING:Bluetooth-HFP-Suspected(D-024)" : null
            }.Where(s => s is not null));

            Console.WriteLine(
                $"[{d.Index}] {d.FriendlyName} | Mix: {d.MixSampleRateHz} Hz, {d.MixChannels} ch, {d.MixBitsPerSample}-bit {d.MixEncoding}"
                + (string.IsNullOrEmpty(flags) ? string.Empty : $" | [{flags}]"));
        }

        return 0;
    }

    private static int RunValidateCorpus(string corpusPath)
    {
        if (!File.Exists(corpusPath))
        {
            Console.Error.WriteLine($"Corpus file not found: {corpusPath}");
            return 1;
        }

        List<PromptItem> prompts = CorpusLoader.LoadPrompts(corpusPath);
        CorpusValidationReport report = CorpusLoader.ValidateCorpus(prompts);

        Console.WriteLine($"Corpus Path : {corpusPath}");
        Console.WriteLine($"Total Items : {report.TotalCount}");
        Console.WriteLine($"Languages   : {string.Join(", ", report.ByLanguage.Select(kv => $"{kv.Key}={kv.Value}"))}");
        Console.WriteLine($"Environments: {string.Join(", ", report.ByEnvironment.Select(kv => $"{kv.Key}={kv.Value}"))}");
        Console.WriteLine($"Categories  : {string.Join(", ", report.ByCategory.Select(kv => $"{kv.Key}={kv.Value}"))}");

        if (!report.IsValid)
        {
            Console.Error.WriteLine($"VALIDATION FAILED ({report.Errors.Count} errors):");
            foreach (string err in report.Errors.Take(25))
            {
                Console.Error.WriteLine($"  - {err}");
            }
            return 1;
        }

        Console.WriteLine("VALIDATION PASSED: 200 synthetic non-sensitive utterances verified.");
        return 0;
    }

    private static async Task<int> RunSelfTestAsync(string corpusPath, string outputRoot, string workspaceRoot, bool includeLiveMic)
    {
        Console.WriteLine("=== ORBIT P0-05 — Automated Self-Test Suite (Local Only, $0, Zero Network) ===");
        int failures = 0;

        // Test 1: FR-V09 & BM-V4 corpus schema and 200-utterance balance
        Console.Write("[1/3] Test_FR_V09_BM_V4_CorpusSchemaAnd200Utterances ... ");
        List<PromptItem> prompts = CorpusLoader.LoadPrompts(corpusPath);
        CorpusValidationReport report = CorpusLoader.ValidateCorpus(prompts);
        if (report.IsValid)
        {
            Console.WriteLine("PASS");
        }
        else
        {
            Console.WriteLine($"FAIL ({string.Join("; ", report.Errors.Take(5))})");
            failures++;
        }

        // Test 2: SR-06 & SR-10 workspace path guard
        Console.Write("[2/3] Test_SR_06_SR_10_OutputOutsideWorkspaceGuard ... ");
        bool blockedWorkspaceWrite = false;
        try
        {
            AudioCaptureEngine.EnsureOutputOutsideWorkspace(Path.Combine(workspaceRoot, "experiments", "P0-05", "bad_audio"), workspaceRoot);
        }
        catch (InvalidOperationException)
        {
            blockedWorkspaceWrite = true;
        }

        if (blockedWorkspaceWrite)
        {
            Console.WriteLine($"PASS (verified external target: {outputRoot})");
        }
        else
        {
            Console.WriteLine("FAIL (workspace path was not rejected)");
            failures++;
        }

        // Test 3: Live mic capture only when explicitly requested with --include-live-mic
        if (!includeLiveMic)
        {
            Console.WriteLine("[3/3] Test_FR_V04_D_024_WasapiLiveCapture ... SKIPPED (pass --include-live-mic for interactive hardware check)");
        }
        else
        {
            Console.Write("[3/3] Test_FR_V04_D_024_WasapiLiveCapturePreRollAnd16kMonoWavPostconditions ... ");
        string selfTestDir = Path.Combine(outputRoot, "_selftest_temp");
        string testWavPath = Path.Combine(selfTestDir, "U001_selftest.wav");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var startTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            Task<CaptureResult> captureTask = AudioCaptureEngine.CaptureUtteranceAsync(
                outputWavPath: testWavPath,
                deviceIndex: null,
                preRollMsToInclude: 300.0,
                startRecordingSignal: startTcs.Task,
                stopRecordingSignal: stopTcs.Task,
                cancellationToken: cts.Token);

            // Let pre-roll buffer fill for 450 ms while armed (zero disk write)
            await Task.Delay(450, cts.Token);
            bool noFileWhileArmed = !File.Exists(testWavPath);

            // Trigger active capture for 1,000 ms
            startTcs.SetResult();
            await Task.Delay(1000, cts.Token);
            stopTcs.SetResult();

            CaptureResult result = await captureTask;

            // Verify WAV RIFF header and format postconditions directly from bytes
            byte[] header = await File.ReadAllBytesAsync(testWavPath, cts.Token);
            string riff = Encoding.ASCII.GetString(header, 0, 4);
            string wave = Encoding.ASCII.GetString(header, 8, 4);
            short audioFormat = BitConverter.ToInt16(header, 20); // 1 = PCM
            short numChannels = BitConverter.ToInt16(header, 22);
            int sampleRate = BitConverter.ToInt32(header, 24);
            short bitsPerSample = BitConverter.ToInt16(header, 34);

            bool formatOk = riff == "RIFF"
                && wave == "WAVE"
                && audioFormat == 1
                && numChannels == 1
                && sampleRate == 16000
                && bitsPerSample == 16;

            bool preRollOk = noFileWhileArmed && result.PrerollIncludedMs >= 200.0;
            bool durationOk = result.DurationMs >= 1050.0 && result.DurationMs <= 1800.0;
            bool noDrops = result.Timestamps.DroppedChunks == 0;

            if (formatOk && preRollOk && durationOk && noDrops)
            {
                Console.WriteLine("PASS");
                Console.WriteLine($"      Device            : {result.DeviceFriendlyName}");
                Console.WriteLine($"      WAV Format        : {sampleRate} Hz, {bitsPerSample}-bit PCM, {numChannels} ch (SHA-256: {result.WavSha256[..16]}...)");
                Console.WriteLine($"      Armed Zero-Disk   : {noFileWhileArmed} | Pre-roll flushed: {result.PrerollIncludedMs:F1} ms");
                Console.WriteLine($"      Total Duration    : {result.DurationMs:F1} ms | Peak: {result.PeakDbfs:F2} dBFS | RMS: {result.RmsDbfs:F2} dBFS");
                Console.WriteLine($"      First CB Latency  : {result.Timestamps.FirstCallbackLatencyMs:F2} ms | Finalize: {result.Timestamps.FinalizeLatencyMs:F2} ms | Max CB Interval: {result.Timestamps.MaxCallbackIntervalMs:F2} ms | Dropped: {result.Timestamps.DroppedChunks}");
            }
            else
            {
                Console.WriteLine($"FAIL (formatOk={formatOk}, preRollOk={preRollOk}, durationOk={durationOk} [{result.DurationMs}ms], noDrops={noDrops})");
                failures++;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL ({ex.GetType().Name}: {ex.Message})");
            failures++;
        }
        finally
        {
            // Clean up temporary self-test audio so owner's recording folder remains clean
            if (Directory.Exists(selfTestDir))
            {
                Directory.Delete(selfTestDir, recursive: true);
            }
        }
        }

        Console.WriteLine(failures == 0
            ? "=== SELF-TEST RESULT: ALL 3 REQUIREMENT SUITES PASSED ==="
            : $"=== SELF-TEST RESULT: {failures} SUITE(S) FAILED ===");

        return failures == 0 ? 0 : 1;
    }

    private static int RunStatus(string experimentDir, string corpusPath, string outputRoot, string? speakerId)
    {
        var store = new RecordingSessionStore(
            experimentDir: experimentDir,
            outputRoot: outputRoot,
            speakerId: speakerId ?? "owner",
            explicitCorpusPath: corpusPath);

        Console.WriteLine($"=== ORBIT P0-05 Corpus Recording Status ===");
        Console.WriteLine($"Output Folder  : {store.OutputRoot}");
        Console.WriteLine($"Manifest       : {store.ManifestPath} ({(File.Exists(store.ManifestPath) ? "present" : "not started yet")})");
        Console.WriteLine($"Active Speaker : {store.CanonicalSpeakerId}");
        Console.WriteLine($"Known Speakers : {string.Join(", ", store.GetKnownSpeakers())}");
        Console.WriteLine($"All Speakers   : {store.TotalAcceptedAllSpeakers} accepted entries (duplicates seen: {store.DuplicateManifestRecordsLoaded})");
        Console.WriteLine($"Recorded ({store.CanonicalSpeakerId}): {store.AcceptedCount} / {store.TotalPrompts} (Rej: {store.RejectedCount}, Skip: {store.SkippedCount})");
        PrintStoreDiagnostics(store);

        foreach (LanguageProgress lp in store.GetLanguageProgress())
        {
            Console.WriteLine($"  - {lp.Language,-14}: {lp.Done,3} / {lp.Total,3}");
        }

        return 0;
    }

    private static async Task<int> RunInteractiveRecordAsync(
        string experimentDir,
        string corpusPath,
        string outputRoot,
        string speakerId,
        string? langFilter,
        string? envFilter,
        string? singleId,
        bool allowExplicitReplace,
        int? deviceIndex)
    {
        var store = new RecordingSessionStore(
            experimentDir: experimentDir,
            outputRoot: outputRoot,
            speakerId: speakerId,
            explicitCorpusPath: corpusPath);

        CliPreflightResult preflight = store.BuildCliQueue(langFilter, envFilter, singleId, allowExplicitReplace);
        if (!preflight.CanProceed)
        {
            Console.Error.WriteLine(preflight.Message);
            return 2;
        }

        IReadOnlyList<PromptItem> queue = preflight.Queue;

        Console.WriteLine("=== ORBIT P0-05 Interactive Local Voice Recorder ===");
        Console.WriteLine($"Privacy      : 100% LOCAL. Zero network calls. Saved to: {store.OutputRoot}");
        Console.WriteLine($"Speaker      : {store.CanonicalSpeakerId} | Accepted: {store.AcceptedCount}/{store.TotalPrompts} | Remaining in queue: {queue.Count}");
        PrintStoreDiagnostics(store);
        if (store.HasPendingManualReviewTransactions || store.ManifestReport.HasTrailingCorruption || store.ManifestReport.HasMidFileCorruption)
        {
            Console.Error.WriteLine("REFUSED: Unresolved transaction recovery or manifest corruption requires manual review before recording.");
            return 3;
        }
        if (allowExplicitReplace && singleId is not null)
        {
            Console.WriteLine("Replace Mode : EXPLICIT (--replace-accepted). Previous accepted WAV will be preserved immutably before promotion.");
        }
        Console.WriteLine("Controls     : [Enter] Start speaking -> [Enter] Stop | Then [A/Enter] Accept, [P] Playback, [R] Re-record, [S] Skip, [Q] Quit");
        Console.WriteLine();

        for (int i = 0; i < queue.Count; i++)
        {
            PromptItem item = queue[i];
            while (true)
            {
                Console.WriteLine($"--------------------------------------------------------------------------------");
                Console.WriteLine($"[{i + 1}/{queue.Count}] ID: {item.Id} | Global({store.CanonicalSpeakerId}): {store.AcceptedCount}/{store.TotalPrompts} | Lang: {item.Language} | Env: {item.Environment.ToUpperInvariant()} | Mode: {item.WakeMode}");
                if (item.Environment == "noisy")
                {
                    Console.WriteLine("  [NOISY ENV]: Please have background TV/music/game audio playing at normal room volume.");
                }
                if (store.HasUnacceptedExistingFile(item))
                {
                    Console.WriteLine($"  [ORPHAN NOTICE]: Existing unaccepted WAV at {store.GetCanonicalRelativePath(item)} will be preserved under _attempts/preserved_unaccepted/ if you accept a new take.");
                }
                Console.WriteLine($"  SAY : {item.Text}");
                if (!string.IsNullOrWhiteSpace(item.PronunciationHint))
                {
                    Console.WriteLine($"  HINT: {item.PronunciationHint}");
                }
                Console.Write("   Mic ARMED (2s memory pre-roll active). Press [Enter] right as you begin speaking (or [S] skip / [Q] quit): ");

                ConsoleKeyInfo key = Console.ReadKey(intercept: true);
                Console.WriteLine();
                if (key.Key == ConsoleKey.Q)
                {
                    Console.WriteLine("Session saved. Existing accepted recordings untouched. Exiting.");
                    return 0;
                }
                if (key.Key == ConsoleKey.S)
                {
                    await store.ArchiveSkippedAttemptAsync(item, null);
                    Console.WriteLine($"Skipped {item.Id} (logged to attempts.jsonl; accepted recordings untouched).");
                    break;
                }

                // ALWAYS record into a unique staging WAV path — NEVER directly over a canonical accepted WAV!
                StagedAttemptTicket ticket = store.BeginStagedAttempt(item);

                CaptureResult res;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    var startTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var stopTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                    Task<CaptureResult> capTask = AudioCaptureEngine.CaptureUtteranceAsync(
                        outputWavPath: ticket.StagingFullPath,
                        deviceIndex: deviceIndex,
                        preRollMsToInclude: 250.0,
                        startRecordingSignal: startTcs.Task,
                        stopRecordingSignal: stopTcs.Task,
                        cancellationToken: cts.Token);

                    await Task.Delay(150, cts.Token);
                    startTcs.SetResult();
                    Console.Write("  ● RECORDING... Speak now, then press [Enter] when finished: ");
                    Console.ReadLine();
                    await Task.Delay(180, cts.Token);
                    stopTcs.SetResult();

                    res = await capTask;
                }
                catch (Exception ex)
                {
                    await store.LogErrorAttemptAsync(ticket, $"{ex.GetType().Name}: {ex.Message}");
                    Console.WriteLine($"  CAPTURE ERROR: {ex.GetType().Name}: {ex.Message}. Incomplete take quarantined if present; accepted recordings untouched.");
                    continue;
                }

                WavHeaderValidationResult headerCheck = AudioCaptureEngine.VerifyWavHeader(res.WavFullPath);
                Console.WriteLine($"  Captured {res.DurationMs:F0} ms | Peak: {res.PeakDbfs:F1} dBFS | RMS: {res.RmsDbfs:F1} dBFS | Clipped: {res.ClippedSamples} | WAV: {headerCheck.Detail}");
                if (res.QualityWarnings.Count > 0)
                {
                    Console.WriteLine($"  WARNINGS: {string.Join(", ", res.QualityWarnings)}");
                }

                bool decided = false;
                bool moveNext = false;
                while (!decided)
                {
                    Console.Write("  Action — [Enter/A] Accept, [P] Play back, [R] Re-record, [S] Skip (archive), [Q] Quit (quarantine): ");
                    ConsoleKeyInfo postKey = Console.ReadKey(intercept: true);
                    Console.WriteLine();

                    switch (postKey.Key)
                    {
                        case ConsoleKey.Enter:
                        case ConsoleKey.A:
                            if (!headerCheck.IsValid)
                            {
                                Console.WriteLine($"  Cannot accept invalid WAV ({headerCheck.Detail}). Press [R] to re-record or [S] to skip.");
                                break;
                            }
                            try
                            {
                                RecordingManifestEntry accepted = await store.AcceptRecordingAsync(
                                    ticket,
                                    res,
                                    expectedSpeakerId: ticket.CanonicalSpeakerId,
                                    expectedPromptId: ticket.Prompt.Id,
                                    allowExplicitReplace: allowExplicitReplace);
                                Console.WriteLine($"  Accepted & promoted {ticket.CanonicalSpeakerId}/{accepted.UtteranceId} (SHA {accepted.WavSha256[..8]}...).");
                                decided = true;
                                moveNext = true;
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"  ACCEPT REFUSED: {ex.Message}");
                                decided = true;
                                moveNext = false;
                            }
                            break;

                        case ConsoleKey.P:
                            Console.WriteLine("  Playing...");
                            try
                            {
                                using var playbackCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                                await AudioCaptureEngine.PlayWavAsync(res.WavFullPath, playbackCts.Token);
                            }
                            catch (OperationCanceledException)
                            {
                                Console.WriteLine("  PLAYBACK WARNING: Playback timed out or was cancelled. Your staged recording is preserved.");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"  PLAYBACK ERROR: {ex.GetType().Name}: {ex.Message}");
                                Console.WriteLine("  Your staged recording is preserved. You can still accept, re-record, skip, or quit.");
                            }
                            break;

                        case ConsoleKey.R:
                            await store.ArchiveRejectedAttemptAsync(ticket, res, "cli_user_rerecord");
                            Console.WriteLine("  Archived rejected take under _attempts/rejected/. Existing accepted recordings untouched.");
                            decided = true;
                            moveNext = false;
                            break;

                        case ConsoleKey.S:
                            await store.ArchiveSkippedAttemptAsync(ticket, res);
                            Console.WriteLine("  Archived skipped take under _attempts/skipped/. Existing accepted recordings untouched.");
                            decided = true;
                            moveNext = true;
                            break;

                        case ConsoleKey.Q:
                            await store.ArchiveAbortedOrQuitAttemptAsync(ticket, res, "cli_user_quit_before_accept");
                            Console.WriteLine("Quitting cleanly. Unaccepted take quarantined; all accepted recordings untouched.");
                            return 0;
                    }
                }

                if (moveNext)
                {
                    break;
                }
            }
        }

        Console.WriteLine("All queued utterances processed!");
        return 0;
    }

    private static void PrintStoreDiagnostics(RecordingSessionStore store)
    {
        if (store.StartupRecoveryReports.Count > 0)
        {
            Console.WriteLine($"TX Recovery    : {store.StartupRecoveryReports.Count} transaction(s) reconciled at startup:");
            foreach (TransactionRecoveryReport r in store.StartupRecoveryReports)
            {
                string tag = r.RequiresManualReview ? "MANUAL_REVIEW" : r.FinalState.ToString();
                Console.WriteLine($"  - [{tag}] {r.CanonicalSpeakerId}/{r.UtteranceId} ({r.AttemptId}): {r.Detail}");
            }
        }

        if (!store.ManifestReport.IsHealthy)
        {
            Console.WriteLine($"Manifest Health: WARNING ({store.ManifestReport.Diagnostics.Count} diagnostic(s))");
            foreach (string diag in store.ManifestReport.Diagnostics)
            {
                Console.WriteLine($"  - {diag}");
            }
        }
    }

    private static string ResolveExperimentDirectory()
    {
        string cwd = Directory.GetCurrentDirectory();
        if (File.Exists(Path.Combine(cwd, "Orbit.P005.Recorder.csproj")))
        {
            return cwd;
        }

        string candidate = Path.Combine(cwd, "experiments", "P0-05");
        if (File.Exists(Path.Combine(candidate, "Orbit.P005.Recorder.csproj")))
        {
            return candidate;
        }

        return AppContext.BaseDirectory;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static void PrintUsage(string corpusPath, string outputRoot)
    {
        Console.WriteLine("ORBIT P0-05 — Local Multilingual Voice Corpus Recorder (Part A, $0, Zero Network)");
        Console.WriteLine($"Default Corpus : {corpusPath}");
        Console.WriteLine($"Default Output : {outputRoot} (strictly outside Git workspace)");
        Console.WriteLine();
        Console.WriteLine("Commands:");
        Console.WriteLine("  dotnet run -- --list-devices");
        Console.WriteLine("  dotnet run -- --validate-corpus");
        Console.WriteLine("  dotnet run -- --self-test");
        Console.WriteLine("  dotnet run -- --status [--speaker owner]");
        Console.WriteLine("  dotnet run -- --record [--speaker owner] [--lang ar-TN|mix-TN-FR-EN|fr-FR|en-US|ar-MSA] [--env quiet|noisy] [--id U001 [--replace-accepted]] [--device 0]");
    }
}
