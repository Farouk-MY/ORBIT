using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using Orbit.P005.Recorder;

namespace Orbit.P005.Suite;

public static class Program
{
    private static readonly string[] Subset40Ids =
    [
        "U001","U004","U008","U014","U015","U018","U019","U022","U031","U033","U035","U042",
        "U051","U054","U057","U061","U063","U064","U065","U067","U068","U071","U081","U092",
        "U093","U095","U104","U107","U112","U113","U136","U137","U141","U144","U152","U156",
        "U169","U173","U189","U190"
    ];

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string expDir = RecordingSessionStore.ResolveExperimentDirectory();
        string evidenceDir = Path.Combine(expDir, "evidence");
        Directory.CreateDirectory(evidenceDir);

        if (args.Length >= 4 && args[0] == "--hold-lock" && int.TryParse(args[3], out int holdMs))
        {
            return await LifecycleIntegrityTests.HoldLockHelperAsync(args[1], args[2], holdMs);
        }

        bool runLifecycleTests = args.Any(a => a is "--lifecycle-tests" or "--all");
        bool runTests = args.Length == 0 || args.Any(a => a is "--tests" or "--all");
        bool runBenchmark = args.Any(a => a is "--benchmark" or "--all");
        int maxClips = 0;
        string? onlyModel = null;
        string? onlyLang = null;
        int onlyBeam = 0;
        string? onlyIdsCsv = null;
        string? benchOutFile = null;
        string? lifecycleOutDir = null;
        string? testsOutDir = null;
        int threads = Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--max-clips" && int.TryParse(args[i + 1], out int mc)) maxClips = mc;
            else if (args[i] == "--threads" && int.TryParse(args[i + 1], out int th)) threads = Math.Clamp(th, 1, Environment.ProcessorCount);
            else if (args[i] == "--only-model") onlyModel = args[i + 1];
            else if (args[i] == "--lang") onlyLang = args[i + 1];
            else if (args[i] == "--beam" && int.TryParse(args[i + 1], out int bm)) onlyBeam = Math.Max(1, bm);
            else if (args[i] == "--ids") onlyIdsCsv = args[i + 1];
            else if (args[i] == "--bench-out") benchOutFile = args[i + 1];
            else if (args[i] == "--lifecycle-out") lifecycleOutDir = args[i + 1];
            else if (args[i] == "--tests-out") testsOutDir = args[i + 1];
        }

        int exitCode = 0;
        if (runLifecycleTests)
        {
            string subDir = lifecycleOutDir ?? Path.Combine(evidenceDir, "2026-12-28_lifecycle_remediation");
            exitCode |= await LifecycleIntegrityTests.RunAsync(expDir, subDir);
        }
        if (runTests)
        {
            string tOut = testsOutDir ?? evidenceDir;
            Directory.CreateDirectory(tOut);
            exitCode |= await RunAllAutomatedTestsAsync(expDir, tOut);
        }
        if (runBenchmark)
        {
            exitCode |= await RunLocalAsrBenchmarkAsync(expDir, evidenceDir, threads, maxClips, onlyModel, onlyLang, onlyBeam, onlyIdsCsv, benchOutFile);
        }
        return exitCode;
    }

    // =========================================================================
    // AUTOMATED TEST SUITE (Zero mic recording, zero cloud, temp fixtures only)
    // =========================================================================
    private sealed record TestCaseResult(string Name, string Status, string Detail);

    private static async Task<int> RunAllAutomatedTestsAsync(string expDir, string evidenceDir)
    {
        Console.WriteLine("=== ORBIT P0-05 — Automated Remediation & Integration Test Suite ===");
        var results = new List<TestCaseResult>();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"orbit_p005_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            // 1. Model Catalog Validation
            IReadOnlyList<AsrModelDescriptor> descs = LocalModelCatalog.GetDefaultDescriptors();
            var valResults = descs.Select(d => LocalModelCatalog.Validate(d)).ToList();
            LocalModelCatalog.WriteCatalogSnapshot(Path.Combine(evidenceDir, "model_catalog.json"), valResults);
            foreach (ModelValidationResult vr in valResults)
            {
                bool requiredSource = !vr.Descriptor.IsDerived;
                string status = vr.IsAvailableForLoad ? "PASS" : (requiredSource ? "FAIL" : "SKIP");
                results.Add(Record($"ModelCatalog_{vr.Descriptor.ModelId}", status, vr.StatusMessage));
            }

            // Missing model error check
            try
            {
                var fake = new AsrModelDescriptor
                {
                    ModelId = "nonexistent-test",
                    DisplayName = "Nonexistent",
                    RelativePath = "does_not_exist.bin",
                    KeyFileRelativePath = "does_not_exist.bin",
                    Format = "GGML",
                    Backend = nameof(AsrBackendKind.WhisperNetGgmlCpu),
                    LanguageHints = ["en"],
                    DefaultLanguage = "en",
                    License = "MIT",
                    SourceRepo = "none",
                    PinnedRevision = "none"
                };
                await using var eng = new WhisperNetAsrEngine(fake);
                await eng.LoadAsync(CancellationToken.None);
                results.Add(Record("ModelCatalog_MissingModelFailsClosed", "FAIL", "Did not throw on missing model"));
            }
            catch (InvalidOperationException ex)
            {
                results.Add(Record("ModelCatalog_MissingModelFailsClosed", "PASS", ex.Message));
            }

            // 2. Speaker Isolation Tests (3 isolated speakers + case normalization + legacy manifest + duplicate)
            await RunSpeakerIsolationTestsAsync(expDir, tempRoot, results);

            // 3. Recording Integrity & CLI --id Overwrite Protection Tests
            await RunRecordingIntegrityTestsAsync(expDir, tempRoot, results);

            // 4. Streaming Resampler Comparison & Correctness Tests (WdlSinc64 vs LegacyLinear5Tap)
            RunResamplerTests(evidenceDir, results);

            // 5. Silero VAD vs Energy VAD Evaluation Tests (11 synthetic acoustic conditions)
            await RunVadComparisonTestsAsync(evidenceDir, results);

            // 6. Playback Safety Tests (non-audible: invalid WAV, pre-cancelled token, missing file)
            await RunPlaybackSafetyTestsAsync(tempRoot, results);

            // 7. ASR Backend Contract / Invalid WAV / Model Switch Tests
            await RunAsrContractTestsAsync(tempRoot, results);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        int passed = results.Count(r => r.Status == "PASS");
        int failed = results.Count(r => r.Status == "FAIL");
        int skipped = results.Count(r => r.Status == "SKIP");

        var summary = new
        {
            executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            total = results.Count,
            passed,
            failed,
            skipped,
            results
        };
        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "automated_tests_summary.json"),
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine($"=== TEST SUMMARY: {passed} PASS, {failed} FAIL, {skipped} SKIP (Total {results.Count}) ===");
        return failed == 0 ? 0 : 1;
    }

    private static TestCaseResult Record(string name, string status, string detail)
    {
        Console.WriteLine($"[{status,-4}] {name}: {detail}");
        return new TestCaseResult(name, status, detail);
    }

    private static async Task RunSpeakerIsolationTestsAsync(string expDir, string tempRoot, List<TestCaseResult> results)
    {
        string outDir = Path.Combine(tempRoot, "speakers");
        var store = new RecordingSessionStore(expDir, outDir, speakerId: "Owner", enforceOutsideWorkspace: false);

        // Verify canonicalization
        bool canonOk = store.CanonicalSpeakerId == "owner"
            && RecordingSessionStore.CanonicalizeSpeakerId(" Speaker-02 ") == "speaker-02";
        bool travBlocked = false;
        try { _ = RecordingSessionStore.CanonicalizeSpeakerId("../evil"); } catch (ArgumentException) { travBlocked = true; }
        results.Add(Record("Speaker_CanonicalizationAndTraversalGuard", canonOk && travBlocked ? "PASS" : "FAIL",
            $"canonOk={canonOk}, travBlocked={travBlocked}"));

        // Accept U001 for owner
        PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
        CaptureResult capOwner = await CreateSyntheticStagedCaptureAsync(store, u001, freqHz: 440, durationMs: 1200);
        await store.AcceptRecordingAsync(u001, capOwner);
        string ownerWav = store.GetCanonicalFullPath(u001);
        string ownerHash = await RecordingSessionStore.ComputeFileSha256HexAsync(ownerWav);

        // Switch to speaker-02 -> U001 must still be pending!
        store.SetActiveSpeaker("speaker-02");
        bool s2Pending = !store.IsAccepted("U001") && store.AcceptedCount == 0 && store.GetPendingQueue("All", "All").Count == 200;
        CaptureResult capS2 = await CreateSyntheticStagedCaptureAsync(store, u001, freqHz: 550, durationMs: 1200);
        await store.AcceptRecordingAsync(u001, capS2);

        // Switch to speaker-03 -> U001 still pending, speaker-02=1, owner=1
        store.SetActiveSpeaker("Speaker-03");
        bool s3Pending = !store.IsAccepted("U001") && store.AcceptedCount == 0;
        store.SetActiveSpeaker("owner");
        bool ownerIntact = store.AcceptedCount == 1 && (await RecordingSessionStore.ComputeFileSha256HexAsync(ownerWav)) == ownerHash;
        store.SetActiveSpeaker("speaker-02");
        bool s2Intact = store.AcceptedCount == 1;

        results.Add(Record("Speaker_ThreeSpeakerCompositeKeyIsolation",
            s2Pending && s3Pending && ownerIntact && s2Intact ? "PASS" : "FAIL",
            $"s2Pending={s2Pending}, s3Pending={s3Pending}, ownerIntact={ownerIntact}, s2Intact={s2Intact}, allSpeakers={store.TotalAcceptedAllSpeakers}"));

        // Reload from disk & verify legacy case/duplicate manifest handling
        string dupLine = (await File.ReadAllLinesAsync(store.ManifestPath)).First();
        await File.AppendAllTextAsync(store.ManifestPath, dupLine.Replace("\"owner\"", "\"OWNER\"") + Environment.NewLine);
        var reloaded = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
        bool dupHandled = reloaded.DuplicateManifestRecordsLoaded == 1 && reloaded.AcceptedCount == 1 && reloaded.TotalAcceptedAllSpeakers == 2;
        results.Add(Record("Speaker_LegacyReloadAndDuplicateHandling", dupHandled ? "PASS" : "FAIL",
            $"duplicates={reloaded.DuplicateManifestRecordsLoaded}, owner={reloaded.AcceptedCount}, total={reloaded.TotalAcceptedAllSpeakers}"));
    }

    private static async Task RunRecordingIntegrityTestsAsync(string expDir, string tempRoot, List<TestCaseResult> results)
    {
        string outDir = Path.Combine(tempRoot, "integrity");
        var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
        PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
        PromptItem u002 = store.Prompts.First(p => p.Id == "U002");

        // Initial accepted take
        StagedAttemptTicket t1 = store.BeginStagedAttempt(u001);
        StagedAttemptTicket t2 = store.BeginStagedAttempt(u001);
        bool uniqueAttemptIds = t1.AttemptId != t2.AttemptId && t1.StagingFullPath != t2.StagingFullPath;
        results.Add(Record("Integrity_UniqueAttemptIds", uniqueAttemptIds ? "PASS" : "FAIL", $"{t1.AttemptId} vs {t2.AttemptId}"));

        CaptureResult cap1 = await CreateSyntheticStagedCaptureAsync(store, u001, 440, 1200, t1);
        await store.AcceptRecordingAsync(u001, cap1, t1.AttemptId, allowExplicitReplace: false);
        string acceptedPath = store.GetCanonicalFullPath(u001);
        string baselineHash = await RecordingSessionStore.ComputeFileSha256HexAsync(acceptedPath);

        // Attempt direct overwrite without replace flag -> MUST fail
        bool overwriteRefused = false;
        try
        {
            CaptureResult capBad = await CreateSyntheticStagedCaptureAsync(store, u001, 660, 1200);
            await store.AcceptRecordingAsync(u001, capBad, null, allowExplicitReplace: false);
        }
        catch (InvalidOperationException) { overwriteRefused = true; }

        // CLI --id refusal without --replace-accepted
        CliPreflightResult cliBlocked = store.BuildCliQueue(null, null, "U001", allowExplicitReplace: false);
        CliPreflightResult cliAllowed = store.BuildCliQueue(null, null, "U001", allowExplicitReplace: true);

        // Reject, Skip, Quit, Interrupted capture on staged files must NEVER touch accepted WAV
        CaptureResult rejCap = await CreateSyntheticStagedCaptureAsync(store, u001, 500, 1000);
        await store.ArchiveRejectedAttemptAsync(u001, rejCap, "test_reject");
        CaptureResult skipCap = await CreateSyntheticStagedCaptureAsync(store, u001, 510, 1000);
        await store.ArchiveSkippedAttemptAsync(u001, skipCap);
        StagedAttemptTicket quitTkt = store.BeginStagedAttempt(u001);
        CaptureResult quitCap = await CreateSyntheticStagedCaptureAsync(store, u001, 520, 1000, quitTkt);
        await store.ArchiveAbortedOrQuitAttemptAsync(u001, quitTkt.StagingFullPath, quitCap, "test_quit", quitTkt.AttemptId);

        // Invalid WAV header rejected & quarantined
        StagedAttemptTicket badTkt = store.BeginStagedAttempt(u002);
        await File.WriteAllBytesAsync(badTkt.StagingFullPath, Encoding.ASCII.GetBytes("NOT_A_WAV_FILE_DATA"));
        bool invalidHdrRejected = false;
        try
        {
            var fakeCap = MakeCaptureResult(badTkt.StagingFullPath, "deadbeef", 100);
            await store.AcceptRecordingAsync(u002, fakeCap, badTkt.AttemptId, allowExplicitReplace: false);
        }
        catch (InvalidDataException) { invalidHdrRejected = true; }

        // SHA-256 mismatch rejected & quarantined
        StagedAttemptTicket shaTkt = store.BeginStagedAttempt(u002);
        CaptureResult shaCap = await CreateSyntheticStagedCaptureAsync(store, u002, 440, 1000, shaTkt);
        bool shaMismatchRejected = false;
        try
        {
            await store.AcceptRecordingAsync(u002, shaCap with { WavSha256 = "0000000000000000" }, shaTkt.AttemptId, false);
        }
        catch (InvalidDataException) { shaMismatchRejected = true; }

        string afterHash = await RecordingSessionStore.ComputeFileSha256HexAsync(acceptedPath);
        bool hashPreserved = baselineHash == afterHash;

        // Explicit replacement preserves old accepted WAV immutably!
        StagedAttemptTicket repTkt = store.BeginStagedAttempt(u001);
        CaptureResult repCap = await CreateSyntheticStagedCaptureAsync(store, u001, 880, 1200, repTkt);
        await store.AcceptRecordingAsync(u001, repCap, repTkt.AttemptId, allowExplicitReplace: true);
        string replacedDir = Path.Combine(outDir, "_attempts", "replaced_accepted", "owner", "ar-TN");
        bool oldArchived = Directory.Exists(replacedDir) && Directory.GetFiles(replacedDir, "*.wav").Any(f =>
            f.Contains(baselineHash[..8], StringComparison.OrdinalIgnoreCase));

        bool allOk = overwriteRefused && !cliBlocked.CanProceed && cliAllowed.CanProceed
            && hashPreserved && invalidHdrRejected && shaMismatchRejected && oldArchived;
        results.Add(Record("Integrity_OverwriteCliIdRejectSkipQuitInvalidHeaderShaAndReplaceBackup",
            allOk ? "PASS" : "FAIL",
            $"overwriteRefused={overwriteRefused}, cliBlocked={!cliBlocked.CanProceed}, cliAllowed={cliAllowed.CanProceed}, hashPreserved={hashPreserved}, badHdr={invalidHdrRejected}, badSha={shaMismatchRejected}, oldArchived={oldArchived}"));
    }

    private sealed record ResamplerTestRow(
        string Case,
        string Mode,
        int InputFrames,
        int OutputSamples,
        int ExpectedSamples,
        double RmsDbfs,
        double PeakDbfs,
        double MaxChunkBoundaryStep,
        double ElapsedMs,
        long AllocBytesPerSteadyBlock);

    private static void RunResamplerTests(string evidenceDir, List<TestCaseResult> results)
    {
        var rows = new List<ResamplerTestRow>();
        var modes = new[] { StreamingResamplerMode.WdlSinc64, StreamingResamplerMode.LegacyLinear5Tap };

        foreach (StreamingResamplerMode mode in modes)
        {
            // 1. 48 kHz -> 16 kHz, 1 kHz in-band tone (1 s), irregular chunks
            rows.Add(EvalToneCase("48k_to_16k_1kHz_inband", mode, 48000, 1, 1000.0, 0.5f, 1.0, [480, 960, 333, 1024, 511]));
            // 2. 48 kHz -> 16 kHz, 12 kHz alias tone (ABOVE 8 kHz Nyquist -> must be strongly attenuated!)
            rows.Add(EvalToneCase("48k_to_16k_12kHz_alias", mode, 48000, 1, 12000.0, 0.5f, 1.0, [480, 960, 960]));
            // 3. 48 kHz -> 16 kHz, 10 kHz alias tone (ABOVE 8 kHz Nyquist)
            rows.Add(EvalToneCase("48k_to_16k_10kHz_alias", mode, 48000, 1, 10000.0, 0.5f, 1.0, [960]));
            // 4. 44.1 kHz -> 16 kHz, 1 kHz in-band tone
            rows.Add(EvalToneCase("44k1_to_16k_1kHz_inband", mode, 44100, 1, 1000.0, 0.5f, 1.0, [441, 882, 512]));
            // 5. 44.1 kHz -> 16 kHz, 12 kHz alias tone
            rows.Add(EvalToneCase("44k1_to_16k_12kHz_alias", mode, 44100, 1, 12000.0, 0.5f, 1.0, [882]));
            // 6. 48 kHz stereo -> mono 16 kHz (identical channels -> same level)
            rows.Add(EvalToneCase("48k_stereo_to_16k_mono_1kHz", mode, 48000, 2, 1000.0, 0.5f, 1.0, [960]));
            // 7. Silence (48 kHz -> 16 kHz)
            rows.Add(EvalToneCase("48k_to_16k_silence", mode, 48000, 1, 1000.0, 0.0f, 1.0, [960]));
            // 8. Very short clip (50 ms)
            rows.Add(EvalToneCase("48k_to_16k_short_50ms", mode, 48000, 1, 440.0, 0.5f, 0.05, [480]));
            // 9. Long clip (10 s)
            rows.Add(EvalToneCase("48k_to_16k_long_10s", mode, 48000, 1, 440.0, 0.3f, 10.0, [960]));
        }

        File.WriteAllText(
            Path.Combine(evidenceDir, "resampler_ab_metrics.json"),
            JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));

        ResamplerTestRow wdl1k = rows.First(r => r.Mode == "WdlSinc64" && r.Case == "48k_to_16k_1kHz_inband");
        ResamplerTestRow wdl12k = rows.First(r => r.Mode == "WdlSinc64" && r.Case == "48k_to_16k_12kHz_alias");
        ResamplerTestRow leg12k = rows.First(r => r.Mode == "LegacyLinear5Tap" && r.Case == "48k_to_16k_12kHz_alias");
        ResamplerTestRow wdl10k = rows.First(r => r.Mode == "WdlSinc64" && r.Case == "48k_to_16k_10kHz_alias");
        ResamplerTestRow leg10k = rows.First(r => r.Mode == "LegacyLinear5Tap" && r.Case == "48k_to_16k_10kHz_alias");

        double wdlReject12kDb = wdl1k.RmsDbfs - wdl12k.RmsDbfs;
        double legReject12kDb = rows.First(r => r.Mode == "LegacyLinear5Tap" && r.Case == "48k_to_16k_1kHz_inband").RmsDbfs - leg12k.RmsDbfs;
        bool aliasOk = wdlReject12kDb >= 40.0 && wdlReject12kDb > legReject12kDb + 20.0;
        bool countOk = Math.Abs(wdl1k.OutputSamples - wdl1k.ExpectedSamples) <= 64;
        bool steadyAllocOk = wdl1k.AllocBytesPerSteadyBlock == 0;

        results.Add(Record("Resampler_WdlSinc64_AliasRejectionAndCount",
            aliasOk && countOk ? "PASS" : "FAIL",
            $"12kHz reject: WDL={wdlReject12kDb:F1}dB vs Legacy={legReject12kDb:F1}dB; 10kHz: WDL={wdl10k.RmsDbfs:F1}dBFS vs Legacy={leg10k.RmsDbfs:F1}dBFS; samples={wdl1k.OutputSamples}/{wdl1k.ExpectedSamples}; boundaryStep={wdl1k.MaxChunkBoundaryStep:F4}; steadyAlloc={wdl1k.AllocBytesPerSteadyBlock}B (ok={steadyAllocOk})"));

        // Verify reset clears state cleanly
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        var rs = new StreamingMonoResampler(fmt, 16000, StreamingResamplerMode.WdlSinc64);
        var buf = new float[2048];
        var loud = new float[960];
        Array.Fill(loud, 0.8f);
        _ = rs.ProcessMonoFloatChunk(loud, buf);
        rs.Reset();
        var zeros = new float[960];
        int zOut = rs.ProcessMonoFloatChunk(zeros, buf);
        float maxAfterReset = 0f;
        for (int i = 0; i < zOut; i++) maxAfterReset = Math.Max(maxAfterReset, Math.Abs(buf[i]));
        results.Add(Record("Resampler_ResetClearsState", maxAfterReset < 1e-5f ? "PASS" : "FAIL", $"maxAfterReset={maxAfterReset:E2}"));
    }

    private static ResamplerTestRow EvalToneCase(
        string name,
        StreamingResamplerMode mode,
        int srcRate,
        int channels,
        double toneHz,
        float amp,
        double seconds,
        int[] chunkPattern)
    {
        int totalFrames = (int)Math.Round(srcRate * seconds);
        var fmt = WaveFormat.CreateIeeeFloatWaveFormat(srcRate, channels);
        var rs = new StreamingMonoResampler(fmt, 16000, mode);
        var allOut = new List<float>((int)(totalFrames * 16000.0 / srcRate) + 256);
        var boundarySteps = new List<double>();
        var scratch = new float[Math.Max(4096, totalFrames)];

        // Build interleaved byte source
        var raw = new byte[totalFrames * channels * 4];
        for (int f = 0; f < totalFrames; f++)
        {
            float s = amp == 0f ? 0f : amp * (float)Math.Sin(2.0 * Math.PI * toneHz * f / srcRate);
            for (int c = 0; c < channels; c++)
            {
                BitConverter.TryWriteBytes(raw.AsSpan((f * channels + c) * 4, 4), s);
            }
        }

        var sw = Stopwatch.StartNew();
        int framePos = 0;
        int patIdx = 0;
        long allocBeforeSteady = 0;
        long allocSteady = 0;
        int chunkNum = 0;
        while (framePos < totalFrames)
        {
            int chunkFrames = Math.Min(chunkPattern[patIdx % chunkPattern.Length], totalFrames - framePos);
            patIdx++;
            int byteOff = framePos * channels * 4;
            int byteLen = chunkFrames * channels * 4;

            if (chunkNum == 2) allocBeforeSteady = GC.GetAllocatedBytesForCurrentThread();
            int n = rs.ProcessChunkToFloat(raw.AsSpan(byteOff, byteLen), scratch);
            if (chunkNum == 2) allocSteady = GC.GetAllocatedBytesForCurrentThread() - allocBeforeSteady;
            chunkNum++;

            if (n > 0 && allOut.Count > 0)
            {
                boundarySteps.Add(Math.Abs(scratch[0] - allOut[^1]));
            }
            for (int i = 0; i < n; i++) allOut.Add(scratch[i]);
            framePos += chunkFrames;
        }
        int flushed = rs.FlushToFloat(scratch);
        for (int i = 0; i < flushed; i++) allOut.Add(scratch[i]);
        sw.Stop();

        double sumSq = 0.0;
        double peak = 0.0;
        // Skip first/last 5% edge transient when measuring tone RMS
        int skip = Math.Min(allOut.Count / 10, 400);
        int evalStart = skip;
        int evalEnd = Math.Max(evalStart + 1, allOut.Count - skip);
        for (int i = evalStart; i < evalEnd; i++)
        {
            double v = allOut[i];
            sumSq += v * v;
            if (Math.Abs(v) > peak) peak = Math.Abs(v);
        }
        double rms = Math.Sqrt(sumSq / Math.Max(1, evalEnd - evalStart));
        double rmsDb = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -120.0;
        double peakDb = peak > 1e-9 ? 20.0 * Math.Log10(peak) : -120.0;

        return new ResamplerTestRow(
            Case: name,
            Mode: mode.ToString(),
            InputFrames: totalFrames,
            OutputSamples: allOut.Count,
            ExpectedSamples: (int)Math.Round(seconds * 16000.0),
            RmsDbfs: Math.Round(rmsDb, 2),
            PeakDbfs: Math.Round(peakDb, 2),
            MaxChunkBoundaryStep: Math.Round(boundarySteps.Count > 0 ? boundarySteps.Max() : 0.0, 4),
            ElapsedMs: Math.Round(sw.Elapsed.TotalMilliseconds, 3),
            AllocBytesPerSteadyBlock: allocSteady);
    }

    private static async Task RunVadComparisonTestsAsync(string evidenceDir, List<TestCaseResult> results)
    {
        var rng = new Random(20261228);
        var fixtures = new List<(string Name, float[] Samples, bool ExpectSpeechNote)>
        {
            ("pure_silence_3s", new float[16000 * 3], false),
            ("continuous_speechlike_3s", MakeSpeechLikeSignal(3.0, 0.0, 3.0, 0.20f, 0.0f, rng), true),
            ("speech_then_silence_5s", MakeSpeechLikeSignal(5.0, 0.5, 2.5, 0.22f, 0.001f, rng), true),
            ("short_utterance_2s", MakeSpeechLikeSignal(2.0, 0.4, 0.9, 0.22f, 0.0f, rng), true),
            ("quiet_voice_4s", MakeSpeechLikeSignal(4.0, 0.5, 3.0, 0.04f, 0.0f, rng), true),
            ("loud_voice_4s", MakeSpeechLikeSignal(4.0, 0.5, 3.0, 0.70f, 0.0f, rng), true),
            ("background_noise_3s", MakeNoiseSignal(3.0, 0.05f, rng), false),
            ("speech_plus_noise_5s", MakeSpeechLikeSignal(5.0, 0.8, 3.5, 0.25f, 0.04f, rng), true),
            ("intermittent_speech_6s", MakeIntermittentSpeech(6.0, 0.22f, 0.002f, rng), true),
            ("long_lead_silence_6s", MakeSpeechLikeSignal(6.0, 3.0, 5.0, 0.22f, 0.0f, rng), true),
            ("long_trail_silence_6s", MakeSpeechLikeSignal(6.0, 0.5, 2.5, 0.22f, 0.0f, rng), true)
        };

        await using var silero = new SileroVadEngine();
        bool sileroLoaded = false;
        string sileroLoadMsg = string.Empty;
        try
        {
            await silero.LoadAsync();
            sileroLoaded = true;
            sileroLoadMsg = $"Loaded in {silero.LastLoadTimeMs:F1} ms ({silero.LastValidation?.StatusMessage})";
            results.Add(Record("VAD_Silero_LocalLoad", "PASS", sileroLoadMsg));
        }
        catch (Exception ex)
        {
            results.Add(Record("VAD_Silero_LocalLoad", "FAIL", $"{ex.GetType().Name}: {ex.Message}"));
        }

        var energySettings = new VadSettings();
        var rows = new List<object>();

        foreach ((string name, float[] samples, bool expectSpeech) in fixtures)
        {
            VadEvaluationResult energyRes = EnergyVadEvaluator.DetectSpeech(samples, energySettings);
            VadEvaluationResult? sileroRes = null;
            if (sileroLoaded)
            {
                sileroRes = await silero.DetectSpeechAsync(samples, threshold: 0.50f, minSpeechDurationMs: 250, minSilenceDurationMs: 500, speechPaddingMs: 150, threads: 2);
            }
            rows.Add(new
            {
                fixture = name,
                expected_speech_synthetic = expectSpeech,
                energy = energyRes,
                silero = sileroRes
            });
        }

        // Also test Silero on 3 real accepted human WAV copies (read-only!) for honest human vs synthetic check
        string realAudioRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitPhase0Audio");
        foreach (string id in new[] { "U001_quiet.wav", "U022_quiet.wav", "U031_noisy.wav" })
        {
            string p = Path.Combine(realAudioRoot, "owner", "ar-TN", id);
            if (!File.Exists(p)) continue;
            float[] samples = AudioSampleLoader.LoadMono16kFloat(p);
            VadEvaluationResult energyRes = EnergyVadEvaluator.DetectSpeech(samples, energySettings);
            VadEvaluationResult? sileroRes = sileroLoaded
                ? await silero.DetectSpeechAsync(samples, threshold: 0.50f, minSpeechDurationMs: 250, minSilenceDurationMs: 500, speechPaddingMs: 150, threads: 2)
                : null;
            rows.Add(new
            {
                fixture = $"real_human_{id}",
                expected_speech_synthetic = true,
                energy = energyRes,
                silero = sileroRes
            });
        }

        await File.WriteAllTextAsync(
            Path.Combine(evidenceDir, "vad_comparison.json"),
            JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));

        // Cancellation test
        if (sileroLoaded)
        {
            using var preCanceled = new CancellationTokenSource();
            preCanceled.Cancel();
            bool cancelOk = false;
            try { _ = await silero.DetectSpeechAsync(fixtures[1].Samples, cancellationToken: preCanceled.Token); }
            catch (OperationCanceledException) { cancelOk = true; }
            results.Add(Record("VAD_Silero_Cancellation", cancelOk ? "PASS" : "FAIL", $"cancelOk={cancelOk}"));
        }

        // Silence false-positive check
        var silenceEnergy = EnergyVadEvaluator.DetectSpeech(fixtures[0].Samples, energySettings);
        bool silenceClean = !silenceEnergy.SpeechDetected;
        if (sileroLoaded)
        {
            var silSilence = await silero.DetectSpeechAsync(fixtures[0].Samples);
            silenceClean = silenceClean && !silSilence.SpeechDetected;
            results.Add(Record("VAD_SilenceFalsePositiveCheck", silenceClean ? "PASS" : "FAIL",
                $"energy={silenceEnergy.SpeechDetected}, silero={silSilence.SpeechDetected}"));
        }
        else
        {
            results.Add(Record("VAD_Energy_SilenceCheck", silenceClean ? "PASS" : "FAIL", $"energy={silenceEnergy.SpeechDetected}"));
        }
    }

    private static async Task RunPlaybackSafetyTestsAsync(string tempRoot, List<TestCaseResult> results)
    {
        // Pre-cancelled playback must exit cleanly without touching speakers or throwing unobserved errors
        string validWav = Path.Combine(tempRoot, "valid_pb.wav");
        WriteToneWav(validWav, 16000, 1, 440, 0.2f, 0.5);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        bool canceledOk = false;
        try { await AudioCaptureEngine.PlayWavAsync(validWav, cts.Token); }
        catch (OperationCanceledException) { canceledOk = true; }
        results.Add(Record("Playback_PreCancelledSafe", canceledOk ? "PASS" : "FAIL", $"canceledOk={canceledOk}"));

        // Invalid WAV rejected safely
        string badWav = Path.Combine(tempRoot, "bad_pb.wav");
        await File.WriteAllTextAsync(badWav, "corrupt");
        bool badRejected = false;
        try { await AudioCaptureEngine.PlayWavAsync(badWav, CancellationToken.None); }
        catch (Exception) { badRejected = true; }
        results.Add(Record("Playback_InvalidWavThrowsHandled", badRejected ? "PASS" : "FAIL", $"badRejected={badRejected}"));

        // Missing file rejected safely
        bool missingRejected = false;
        try { await AudioCaptureEngine.PlayWavAsync(Path.Combine(tempRoot, "nope.wav"), CancellationToken.None); }
        catch (FileNotFoundException) { missingRejected = true; }
        results.Add(Record("Playback_MissingWavThrowsHandled", missingRejected ? "PASS" : "FAIL", $"missingRejected={missingRejected}"));
    }

    private static async Task RunAsrContractTestsAsync(string tempRoot, List<TestCaseResult> results)
    {
        string badWav = Path.Combine(tempRoot, "bad_asr.wav");
        await File.WriteAllTextAsync(badWav, "not wav");

        // Test Whisper.net Turbo invalid WAV rejection + local load
        ModelValidationResult turboVal = LocalModelCatalog.Validate(LocalModelCatalog.GetById(LocalModelCatalog.TurboModelId));
        if (turboVal.IsAvailableForLoad)
        {
            await using IAsrEngine turbo = AsrEngineFactory.Create(LocalModelCatalog.TurboModelId);
            await turbo.LoadAsync(CancellationToken.None);
            bool rejected = false;
            try { _ = await turbo.TranscribeAsync(new AsrRequest(badWav, "auto"), CancellationToken.None); }
            catch (InvalidDataException) { rejected = true; }
            results.Add(Record("ASR_Turbo_LoadAndRejectInvalidWav", rejected ? "PASS" : "FAIL",
                $"loaded={turbo.IsLoaded}, loadMs={turbo.LastLoadTimeMs:F1}, invalidRejected={rejected}"));
        }
        else
        {
            results.Add(Record("ASR_Turbo_LoadAndRejectInvalidWav", "SKIP", turboVal.StatusMessage));
        }

        // Test CT2 sidecar ping, local load, invalid WAV rejection, clean disposal
        ModelValidationResult ct2Val = LocalModelCatalog.Validate(LocalModelCatalog.GetById(LocalModelCatalog.TunisianCt2ModelId));
        if (ct2Val.IsAvailableForLoad && File.Exists(LocalModelCatalog.GetCt2PythonExe()))
        {
            await using var ct2 = new FasterWhisperCt2AsrEngine();
            try
            {
                await ct2.LoadAsync(CancellationToken.None);
                bool rejected = false;
                try { _ = await ct2.TranscribeAsync(new AsrRequest(badWav, "ar"), CancellationToken.None); }
                catch (InvalidDataException) { rejected = true; }
                results.Add(Record("ASR_CT2_LoadAndRejectInvalidWav", rejected ? "PASS" : "FAIL",
                    $"ct2={ct2.CTranslate2Version}, fw={ct2.FasterWhisperVersion}, loadMs={ct2.LastLoadTimeMs:F1}, invalidRejected={rejected}"));
            }
            catch (Exception ex)
            {
                results.Add(Record("ASR_CT2_LoadAndRejectInvalidWav", "FAIL", $"{ex.GetType().Name}: {ex.Message}"));
            }
        }
        else
        {
            results.Add(Record("ASR_CT2_LoadAndRejectInvalidWav", "SKIP", "CT2 model or venv_ct2 unavailable"));
        }
    }

    // =========================================================================
    // REPRODUCIBLE LOCAL ASR BENCHMARK (One model at a time, CPU baseline)
    // =========================================================================
    private sealed record ClipEvalRow(
        string UtteranceId,
        string Language,
        string Environment,
        bool InSubset40,
        double AudioDurationMs,
        double InferenceMs,
        double Rtf,
        string DetectedLanguage,
        string ReferenceRaw,
        string HypothesisRaw,
        string ReferenceNorm,
        string HypothesisNorm,
        int RawWerEdits,
        int RawRefWords,
        double RawWer,
        int NormWerEdits,
        int NormRefWords,
        double NormWer,
        int CerEdits,
        int CerRefChars,
        double Cer);

    private sealed record ModelBenchmarkSummary(
        string ModelId,
        string Backend,
        string RequestedLanguage,
        int BeamSize,
        string Device,
        string Status,
        string Error,
        int ClipsEvaluated,
        double ColdLoadMs,
        double WarmLoadMs,
        double TotalAudioSec,
        double TotalInferenceSec,
        double MeanRtf,
        double MedianInferenceMs,
        double CorpusRawWer,
        double CorpusNormWer,
        double CorpusCer,
        double Subset40NormWer,
        int Subset40Clips,
        double QuietNormWer,
        int QuietClips,
        double NoisyNormWer,
        int NoisyClips,
        double PeakWorkingSetMb,
        double AvgCpuPercent,
        double MaxCpuPercent,
        List<ClipEvalRow> Clips);

    private static async Task<int> RunLocalAsrBenchmarkAsync(
        string expDir,
        string evidenceDir,
        int threads,
        int maxClips,
        string? onlyModel,
        string? onlyLang,
        int onlyBeam,
        string? onlyIdsCsv,
        string? benchOutFile)
    {
        Console.WriteLine($"=== ORBIT P0-05 — Local CPU ASR Benchmark (threads={threads}, one model at a time) ===");
        string audioRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrbitPhase0Audio");
        var store = new RecordingSessionStore(expDir, audioRoot, speakerId: "owner", enforceOutsideWorkspace: true);
        var entries = store.GetAcceptedEntriesForActiveSpeaker().ToList();
        if (!string.IsNullOrWhiteSpace(onlyIdsCsv))
        {
            var idFilter = new HashSet<string>(
                onlyIdsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);
            entries = entries.Where(e => idFilter.Contains(e.UtteranceId)).ToList();
        }
        if (maxClips > 0 && entries.Count > maxClips)
        {
            entries = entries.Take(maxClips).ToList();
        }
        Console.WriteLine($"Accepted human WAVs selected for speaker 'owner': {entries.Count}");
        if (entries.Count == 0)
        {
            Console.WriteLine("No accepted human WAVs available for benchmark.");
            return 1;
        }

        var configs = !string.IsNullOrWhiteSpace(onlyModel)
            ? new List<(string ModelId, string Lang, int Beam)>
            {
                (onlyModel, string.IsNullOrWhiteSpace(onlyLang) ? "ar" : onlyLang, onlyBeam > 0 ? onlyBeam : 1)
            }
            : new List<(string ModelId, string Lang, int Beam)>
            {
                (LocalModelCatalog.TunisianCt2ModelId, "ar", 3),
                (LocalModelCatalog.TunisianDerivedGgmlF16Id, "ar", 3),
                (LocalModelCatalog.TurboModelId, "auto", 1),
                (LocalModelCatalog.TurboModelId, "ar", 1)
            };

        var summaries = new List<ModelBenchmarkSummary>();
        var subsetSet = new HashSet<string>(Subset40Ids, StringComparer.OrdinalIgnoreCase);

        foreach ((string modelId, string lang, int beam) in configs)
        {
            Console.WriteLine($"\n--- Evaluating: {modelId} | lang={lang} | beam={beam} | CPU ---");
            AsrModelDescriptor desc = LocalModelCatalog.GetById(modelId);
            ModelValidationResult vr = LocalModelCatalog.Validate(desc);
            if (!vr.IsAvailableForLoad)
            {
                Console.WriteLine($"  SKIPPED: {vr.StatusMessage}");
                summaries.Add(new ModelBenchmarkSummary(
                    modelId, desc.Backend, lang, beam, "cpu", "SKIPPED_MISSING", vr.StatusMessage,
                    0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []));
                continue;
            }

            double coldLoadMs = 0;
            double warmLoadMs = 0;
            var clipRows = new List<ClipEvalRow>();
            long peakWsBytes = 0;
            var cpuSamples = new List<double>();
            string status = "OK";
            string error = string.Empty;

            // Force GC before loading to isolate peak RAM per model
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            IAsrEngine? engine = null;
            try
            {
                // Cold load
                engine = AsrEngineFactory.Create(modelId, threads: threads);
                await engine.LoadAsync(CancellationToken.None);
                coldLoadMs = engine.LastLoadTimeMs;
                int sidecarPid = (engine as FasterWhisperCt2AsrEngine)?.SidecarPid ?? 0;

                // Warm load (dispose + re-load quickly on second pass) for fair cold vs warm measurement
                await engine.DisposeAsync();
                engine = AsrEngineFactory.Create(modelId, threads: threads);
                await engine.LoadAsync(CancellationToken.None);
                warmLoadMs = engine.LastLoadTimeMs;
                sidecarPid = (engine as FasterWhisperCt2AsrEngine)?.SidecarPid ?? 0;

                using Process self = Process.GetCurrentProcess();
                Process? sidecar = sidecarPid > 0 ? TryGetProcess(sidecarPid) : null;

                foreach (RecordingManifestEntry entry in entries)
                {
                    string wavPath = Path.Combine(audioRoot, entry.WavRelativePath.Replace('/', Path.DirectorySeparatorChar));
                    double cpuStartSec = GetTotalCpuSeconds(self, sidecar);
                    var wall = Stopwatch.StartNew();

                    AsrResult res = await engine.TranscribeAsync(
                        new AsrRequest(wavPath, Language: lang, Translate: false, Threads: threads, BeamSize: beam),
                        CancellationToken.None);

                    wall.Stop();
                    double cpuEndSec = GetTotalCpuSeconds(self, sidecar);
                    double wallSec = Math.Max(0.001, wall.Elapsed.TotalSeconds);
                    double cpuPct = Math.Min(100.0, Math.Max(0.0, ((cpuEndSec - cpuStartSec) / wallSec / Environment.ProcessorCount) * 100.0));
                    cpuSamples.Add(cpuPct);

                    self.Refresh();
                    long ws = self.WorkingSet64;
                    if (sidecar is not null)
                    {
                        try { sidecar.Refresh(); if (!sidecar.HasExited) ws += sidecar.WorkingSet64; } catch { }
                    }
                    if (ws > peakWsBytes) peakWsBytes = ws;

                    string refRaw = entry.PromptText;
                    string refNorm = AsrTextNormalizer.NormalizeForEvaluation(refRaw);
                    string hypRaw = res.RawText;
                    string hypNorm = AsrTextNormalizer.NormalizeForEvaluation(hypRaw);

                    (int rawEdits, int rawWords, double rawWer) = AsrTextNormalizer.ComputeWordError(refRaw, hypRaw);
                    (int normEdits, int normWords, double normWer) = AsrTextNormalizer.ComputeWordError(refNorm, hypNorm);
                    (int cerEdits, int cerChars, double cer) = AsrTextNormalizer.ComputeCharError(refNorm, hypNorm);

                    clipRows.Add(new ClipEvalRow(
                        UtteranceId: entry.UtteranceId,
                        Language: entry.Language,
                        Environment: entry.Environment,
                        InSubset40: subsetSet.Contains(entry.UtteranceId),
                        AudioDurationMs: res.AudioDurationMs,
                        InferenceMs: res.InferenceTimeMs,
                        Rtf: res.RealTimeFactor,
                        DetectedLanguage: res.DetectedLanguage,
                        ReferenceRaw: refRaw,
                        HypothesisRaw: hypRaw,
                        ReferenceNorm: refNorm,
                        HypothesisNorm: hypNorm,
                        RawWerEdits: rawEdits,
                        RawRefWords: rawWords,
                        RawWer: Math.Round(rawWer, 4),
                        NormWerEdits: normEdits,
                        NormRefWords: normWords,
                        NormWer: Math.Round(normWer, 4),
                        CerEdits: cerEdits,
                        CerRefChars: cerChars,
                        Cer: Math.Round(cer, 4)));

                    Console.WriteLine($"  [{clipRows.Count,2}/{entries.Count}] {entry.UtteranceId} ({entry.Environment,-5}) | {res.InferenceTimeMs,7:F0} ms | RTF={res.RealTimeFactor:F3} | normWER={normWer:P1} | CER={cer:P1} | \"{Trunc(hypRaw, 60)}\"");
                }
            }
            catch (Exception ex)
            {
                status = "FAILED";
                error = $"{ex.GetType().Name}: {ex.Message}";
                Console.WriteLine($"  FAILED: {error}");
            }
            finally
            {
                if (engine is not null) await engine.DisposeAsync();
            }

            if (clipRows.Count > 0)
            {
                double totalAudioSec = clipRows.Sum(c => c.AudioDurationMs) / 1000.0;
                double totalInfSec = clipRows.Sum(c => c.InferenceMs) / 1000.0;
                double[] sortedInf = clipRows.Select(c => c.InferenceMs).OrderBy(x => x).ToArray();
                double corpRawWer = SafeRatio(clipRows.Sum(c => c.RawWerEdits), clipRows.Sum(c => c.RawRefWords));
                double corpNormWer = SafeRatio(clipRows.Sum(c => c.NormWerEdits), clipRows.Sum(c => c.NormRefWords));
                double corpCer = SafeRatio(clipRows.Sum(c => c.CerEdits), clipRows.Sum(c => c.CerRefChars));

                var sub = clipRows.Where(c => c.InSubset40).ToList();
                var quiet = clipRows.Where(c => c.Environment == "quiet").ToList();
                var noisy = clipRows.Where(c => c.Environment == "noisy").ToList();

                summaries.Add(new ModelBenchmarkSummary(
                    ModelId: modelId,
                    Backend: desc.Backend,
                    RequestedLanguage: lang,
                    BeamSize: beam,
                    Device: "cpu",
                    Status: status,
                    Error: error,
                    ClipsEvaluated: clipRows.Count,
                    ColdLoadMs: Math.Round(coldLoadMs, 1),
                    WarmLoadMs: Math.Round(warmLoadMs, 1),
                    TotalAudioSec: Math.Round(totalAudioSec, 2),
                    TotalInferenceSec: Math.Round(totalInfSec, 2),
                    MeanRtf: Math.Round(totalAudioSec > 0 ? totalInfSec / totalAudioSec : 0, 4),
                    MedianInferenceMs: Math.Round(sortedInf[sortedInf.Length / 2], 1),
                    CorpusRawWer: Math.Round(corpRawWer, 4),
                    CorpusNormWer: Math.Round(corpNormWer, 4),
                    CorpusCer: Math.Round(corpCer, 4),
                    Subset40NormWer: Math.Round(SafeRatio(sub.Sum(c => c.NormWerEdits), sub.Sum(c => c.NormRefWords)), 4),
                    Subset40Clips: sub.Count,
                    QuietNormWer: Math.Round(SafeRatio(quiet.Sum(c => c.NormWerEdits), quiet.Sum(c => c.NormRefWords)), 4),
                    QuietClips: quiet.Count,
                    NoisyNormWer: Math.Round(SafeRatio(noisy.Sum(c => c.NormWerEdits), noisy.Sum(c => c.NormRefWords)), 4),
                    NoisyClips: noisy.Count,
                    PeakWorkingSetMb: Math.Round(peakWsBytes / (1024.0 * 1024.0), 1),
                    AvgCpuPercent: Math.Round(cpuSamples.Count > 0 ? cpuSamples.Average() : 0, 1),
                    MaxCpuPercent: Math.Round(cpuSamples.Count > 0 ? cpuSamples.Max() : 0, 1),
                    Clips: clipRows));
            }
            else
            {
                summaries.Add(new ModelBenchmarkSummary(
                    modelId, desc.Backend, lang, beam, "cpu", status, error,
                    0, Math.Round(coldLoadMs, 1), Math.Round(warmLoadMs, 1), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []));
            }
        }

        string outJson = Path.Combine(evidenceDir, string.IsNullOrWhiteSpace(benchOutFile) ? "asr_benchmark_results.json" : benchOutFile);
        await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(new
        {
            executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            machine = new
            {
                os = Environment.OSVersion.VersionString,
                logical_processors = Environment.ProcessorCount,
                threads_used = threads,
                device = "cpu"
            },
            note = "Human recordings currently cover ar-TN only (30 quiet, 5 noisy). mix-TN-FR-EN, fr-FR, en-US, ar-MSA have 0 human recordings so per-language claims are insufficient for those.",
            models = summaries
        }, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine($"\n=== BENCHMARK COMPLETE — Saved {outJson} ===");
        foreach (ModelBenchmarkSummary s in summaries)
        {
            Console.WriteLine($"{s.ModelId,-42} | lang={s.RequestedLanguage,-4} | beam={s.BeamSize} | {s.Status,-7} | n={s.ClipsEvaluated,2} | rawWER={s.CorpusRawWer:P1} | normWER={s.CorpusNormWer:P1} | CER={s.CorpusCer:P1} | RTF={s.MeanRtf:F3} | PeakRAM={s.PeakWorkingSetMb:F0}MB");
        }
        return summaries.Any(s => s.Status == "FAILED") ? 1 : 0;
    }

    // =========================================================================
    // HELPERS
    // =========================================================================
    private static async Task<CaptureResult> CreateSyntheticStagedCaptureAsync(
        RecordingSessionStore store, PromptItem item, double freqHz, int durationMs, StagedAttemptTicket? ticket = null)
    {
        ticket ??= store.BeginStagedAttempt(item);
        WriteToneWav(ticket.StagingFullPath, 16000, 1, freqHz, 0.25f, durationMs / 1000.0);
        string sha = await RecordingSessionStore.ComputeFileSha256HexAsync(ticket.StagingFullPath);
        return MakeCaptureResult(ticket.StagingFullPath, sha, durationMs);
    }

    private static CaptureResult MakeCaptureResult(string wavPath, string sha, double durationMs) =>
        new(
            WavFullPath: wavPath,
            WavSha256: sha,
            SampleRateHz: 16000,
            Channels: 1,
            BitsPerSample: 16,
            DurationMs: durationMs,
            PrerollIncludedMs: 0,
            PeakDbfs: -12.0,
            RmsDbfs: -15.0,
            DcOffset: 0.0,
            ClippedSamples: 0,
            DeviceFriendlyName: "SyntheticTestFixture",
            IsBluetoothWarning: false,
            QualityWarnings: [],
            Timestamps: new AudioStageTimestamps
            {
                CaptureStartedQpc = 1,
                FirstCallbackQpc = 2,
                CaptureStoppedQpc = 3,
                WavFinalizedQpc = 4,
                FirstCallbackLatencyMs = 1,
                FinalizeLatencyMs = 1,
                MaxCallbackIntervalMs = 10,
                DroppedChunks = 0
            },
            StopReason: "SyntheticFixture");

    private static void WriteToneWav(string path, int sr, int ch, double freqHz, float amp, double seconds)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int frames = (int)Math.Round(sr * seconds);
        var fmt = new WaveFormat(sr, 16, ch);
        using var writer = new WaveFileWriter(path, fmt);
        var buf = new short[frames * ch];
        for (int i = 0; i < frames; i++)
        {
            short sample = (short)Math.Round(amp * Math.Sin(2.0 * Math.PI * freqHz * i / sr) * 32767.0);
            for (int c = 0; c < ch; c++) buf[i * ch + c] = sample;
        }
        writer.WriteSamples(buf, 0, buf.Length);
    }

    private static float[] MakeSpeechLikeSignal(double totalSec, double startSec, double endSec, float amp, float noiseAmp, Random rng)
    {
        int n = (int)Math.Round(totalSec * 16000);
        var s = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / 16000.0;
            float v = noiseAmp * (float)((rng.NextDouble() * 2.0) - 1.0);
            if (t >= startSec && t <= endSec)
            {
                // Amplitude-modulated harmonic signal resembling speech formants (F0=140 Hz, harmonics)
                double syll = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 3.8 * t);
                double carrier = 0.50 * Math.Sin(2.0 * Math.PI * 140.0 * t)
                    + 0.30 * Math.Sin(2.0 * Math.PI * 420.0 * t)
                    + 0.20 * Math.Sin(2.0 * Math.PI * 980.0 * t);
                v += (float)(amp * syll * carrier);
            }
            s[i] = Math.Clamp(v, -0.99f, 0.99f);
        }
        return s;
    }

    private static float[] MakeNoiseSignal(double totalSec, float noiseAmp, Random rng) =>
        MakeSpeechLikeSignal(totalSec, 999, 1000, 0f, noiseAmp, rng);

    private static float[] MakeIntermittentSpeech(double totalSec, float amp, float noiseAmp, Random rng)
    {
        int n = (int)Math.Round(totalSec * 16000);
        var s = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = i / 16000.0;
            float v = noiseAmp * (float)((rng.NextDouble() * 2.0) - 1.0);
            bool active = (t >= 0.5 && t <= 1.8) || (t >= 2.8 && t <= 4.2) || (t >= 4.9 && t <= 5.5);
            if (active)
            {
                double syll = 0.6 + 0.4 * Math.Sin(2.0 * Math.PI * 4.2 * t);
                double carrier = 0.6 * Math.Sin(2.0 * Math.PI * 150.0 * t) + 0.4 * Math.Sin(2.0 * Math.PI * 620.0 * t);
                v += (float)(amp * syll * carrier);
            }
            s[i] = Math.Clamp(v, -0.99f, 0.99f);
        }
        return s;
    }

    private static Process? TryGetProcess(int pid)
    {
        try { return Process.GetProcessById(pid); } catch { return null; }
    }

    private static double GetTotalCpuSeconds(Process self, Process? sidecar)
    {
        double total = 0;
        try { self.Refresh(); total += self.TotalProcessorTime.TotalSeconds; } catch { }
        if (sidecar is not null)
        {
            try { sidecar.Refresh(); if (!sidecar.HasExited) total += sidecar.TotalProcessorTime.TotalSeconds; } catch { }
        }
        return total;
    }

    private static double SafeRatio(int num, int den) => den > 0 ? (double)num / den : 0.0;
    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
