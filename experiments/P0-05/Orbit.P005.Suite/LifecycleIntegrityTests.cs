using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Orbit.P005.Recorder;

namespace Orbit.P005.Suite;

public static class LifecycleIntegrityTests
{
    public sealed record LifecycleTestCase(string Category, string Name, string Status, string Detail);

    private sealed class SimulatedCrashException(AcceptanceStage stage)
        : Exception($"Simulated crash at stage {stage}")
    {
        public AcceptanceStage Stage { get; } = stage;
    }

    public static async Task<int> RunAsync(string expDir, string evidenceSubDir)
    {
        Directory.CreateDirectory(evidenceSubDir);
        Console.WriteLine("=== ORBIT P0-05 — Lifecycle Integrity Remediation Regression Suite ===");
        Console.WriteLine($"Evidence Dir: {evidenceSubDir}");

        var results = new List<LifecycleTestCase>();
        string tempRoot = Path.Combine(Path.GetTempPath(), $"orbit_p005_lifecycle_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await RunStudioPendingTakeIdentityTestsAsync(expDir, tempRoot, results);
            await RunStoreTicketIdentityValidationTestsAsync(expDir, tempRoot, results);
            await RunTransactionRecoveryTestsAsync(expDir, tempRoot, results);
            await RunManifestCorruptionTestsAsync(expDir, tempRoot, results);
            await RunConcurrencyAndLockTestsAsync(expDir, tempRoot, results);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }

        int passed = results.Count(r => r.Status == "PASS");
        int failed = results.Count(r => r.Status == "FAIL");

        var summary = new
        {
            executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            suite = "P0-05 Lifecycle Integrity Remediation",
            total = results.Count,
            passed,
            failed,
            results
        };

        string outPath = Path.Combine(evidenceSubDir, "lifecycle_tests_summary.json");
        await File.WriteAllTextAsync(
            outPath,
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine($"=== LIFECYCLE TEST SUMMARY: {passed} PASS, {failed} FAIL (Total {results.Count}) ===");
        Console.WriteLine($"Saved: {outPath}");
        return failed == 0 ? 0 : 1;
    }

    private static void Record(List<LifecycleTestCase> results, string category, string name, bool ok, string detail)
    {
        string status = ok ? "PASS" : "FAIL";
        Console.WriteLine($"[{status}] {category} / {name}: {detail}");
        results.Add(new LifecycleTestCase(category, name, status, detail));
    }

    // =========================================================================
    // 1. STUDIO PENDING-TAKE IDENTITY (Policy A via shared PendingTakeStateController)
    // =========================================================================
    private static async Task RunStudioPendingTakeIdentityTestsAsync(
        string expDir,
        string tempRoot,
        List<LifecycleTestCase> results)
    {
        string outDir = Path.Combine(tempRoot, "studio_pending");
        var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
        PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
        PromptItem u002 = store.Prompts.First(p => p.Id == "U002");

        // Helper to simulate Record -> Review transition with locked context
        async Task<(PendingTakeStateController ctrl, StagedAttemptTicket ticket, CaptureResult cap)> EnterReviewAsync(PromptItem prompt, double freq)
        {
            var ctrl = new PendingTakeStateController();
            StagedAttemptTicket t = store.BeginStagedAttempt(prompt);
            if (!ctrl.TryBeginCapture(t, out string e1)) throw new InvalidOperationException(e1);
            if (!ctrl.TryEnterRecording(t.AttemptId)) throw new InvalidOperationException("TryEnterRecording failed");
            CaptureResult c = await CreateSyntheticStagedWavAsync(t, freq, 900);
            WavHeaderValidationResult hdr = AudioCaptureEngine.VerifyWavHeader(c.WavFullPath);
            if (!ctrl.TryAttachCaptureResult(t, c, hdr, out string e2)) throw new InvalidOperationException(e2);
            return (ctrl, t, c);
        }

        // Case 1A: Switch speaker, lang, env, ShowPrompt during Review -> all blocked; Accept binds to owner/U001
        var (ctrlA, tktA, capA) = await EnterReviewAsync(u001, 440);
        bool speakerBlocked = !ctrlA.TryAuthorizeContextSwitch(out _);
        bool canShowOtherPrompt = ctrlA.CanShowPrompt("owner", "U002", out _);
        bool canShowOtherSpeaker = ctrlA.CanShowPrompt("speaker-02", "U001", out _);
        bool canSetIdleWhilePending = false;
        try { ctrlA.SetIdleOrCompleted(StudioLifecyclePhase.Idle); } catch (InvalidOperationException) { canSetIdleWhilePending = true; }

        // Stale capture callback with wrong attempt ID must be rejected
        CaptureResult staleCap = await CreateSyntheticStagedWavAsync(store.BeginStagedAttempt(u002), 500, 700);
        var staleTkt = new StagedAttemptTicket("wrong_attempt_id", "owner", u001, staleCap.WavFullPath);
        bool staleIgnored = !ctrlA.TryAttachCaptureResult(staleTkt, staleCap, AudioCaptureEngine.VerifyWavHeader(staleCap.WavFullPath), out _);

        // Attempt wrong speaker resolve -> blocked by store even if caller tried!
        store.SetActiveSpeaker("speaker-02");
        bool crossSpeakerAcceptRefused = false;
        try
        {
            await store.AcceptRecordingAsync(tktA, capA, expectedSpeakerId: "speaker-02", expectedPromptId: "U001");
        }
        catch (InvalidOperationException) { crossSpeakerAcceptRefused = true; }

        // Accept using immutable ticket metadata (succeeds under owner/U001 even though store active speaker changed!)
        PendingTakeSnapshot snapA = ctrlA.GetSnapshot()!;
        RecordingManifestEntry acceptedA = await store.AcceptRecordingAsync(
            snapA.Ticket,
            snapA.Capture!,
            expectedSpeakerId: snapA.Ticket.CanonicalSpeakerId,
            expectedPromptId: snapA.Ticket.Prompt.Id);
        ctrlA.MarkResolved(snapA.Ticket.AttemptId);
        bool unlockedAfterAccept = ctrlA.CanSwitchContext;
        bool attributedToOwner = acceptedA.SpeakerId == "owner" && acceptedA.UtteranceId == "U001"
            && store.IsAcceptedForSpeaker("owner", "U001") && !store.IsAcceptedForSpeaker("speaker-02", "U001");

        Record(results, "StudioPendingTake", "BlockSwitchesAndAcceptOriginalTicket",
            speakerBlocked && !canShowOtherPrompt && !canShowOtherSpeaker && canSetIdleWhilePending
            && staleIgnored && crossSpeakerAcceptRefused && unlockedAfterAccept && attributedToOwner,
            $"speakerBlocked={speakerBlocked}, otherPromptBlocked={!canShowOtherPrompt}, otherSpkBlocked={!canShowOtherSpeaker}, idleBlocked={canSetIdleWhilePending}, staleIgnored={staleIgnored}, crossSpkRefused={crossSpeakerAcceptRefused}, unlocked={unlockedAfterAccept}, ownerAttributed={attributedToOwner}");

        // Case 1B: Retry after attempted switching archives under original owner/U002
        store.SetActiveSpeaker("owner");
        var (ctrlB, tktB, capB) = await EnterReviewAsync(u002, 520);
        bool retrySwitchBlocked = !ctrlB.CanSwitchContext;
        store.SetActiveSpeaker("speaker-02"); // simulate external mutation; ticket MUST still archive under owner!
        await store.ArchiveRejectedAttemptAsync(tktB, capB, "retry_after_blocked_switch");
        ctrlB.MarkResolved(tktB.AttemptId);
        string rejDirOwner = Path.Combine(outDir, "_attempts", "rejected", "owner", u002.Language);
        bool rejArchivedUnderOwner = Directory.Exists(rejDirOwner) &&
            Directory.GetFiles(rejDirOwner, $"*{tktB.AttemptId}.wav").Length == 1;
        bool noStagingOrphanB = !File.Exists(tktB.StagingFullPath);
        Record(results, "StudioPendingTake", "RetryArchivesUnderOriginalTicket",
            retrySwitchBlocked && rejArchivedUnderOwner && noStagingOrphanB && ctrlB.CanSwitchContext,
            $"switchBlocked={retrySwitchBlocked}, archivedUnderOwner={rejArchivedUnderOwner}, stagingCleared={noStagingOrphanB}");

        // Case 1C: Skip after attempted switching archives under original owner/U003
        store.SetActiveSpeaker("owner");
        PromptItem u003 = store.Prompts.First(p => p.Id == "U003");
        var (ctrlC, tktC, capC) = await EnterReviewAsync(u003, 540);
        store.SetActiveSpeaker("speaker-02");
        await store.ArchiveSkippedAttemptAsync(tktC, capC);
        ctrlC.MarkResolved(tktC.AttemptId);
        string skipDirOwner = Path.Combine(outDir, "_attempts", "skipped", "owner", u003.Language);
        bool skipArchivedUnderOwner = Directory.Exists(skipDirOwner) &&
            Directory.GetFiles(skipDirOwner, $"*{tktC.AttemptId}.wav").Length == 1;
        Record(results, "StudioPendingTake", "SkipArchivesUnderOriginalTicket",
            skipArchivedUnderOwner && !File.Exists(tktC.StagingFullPath),
            $"archivedUnderOwner={skipArchivedUnderOwner}, stagingCleared={!File.Exists(tktC.StagingFullPath)}");

        // Case 1D: Pause/Exit after attempted switching quarantines under original owner/U004
        store.SetActiveSpeaker("owner");
        PromptItem u004 = store.Prompts.First(p => p.Id == "U004");
        var (ctrlD, tktD, capD) = await EnterReviewAsync(u004, 560);
        store.SetActiveSpeaker("speaker-02");
        await store.ArchiveAbortedOrQuitAttemptAsync(tktD, capD, "pause_exit_after_blocked_switch");
        ctrlD.MarkResolved(tktD.AttemptId);
        string qDirOwner = Path.Combine(outDir, "_attempts", "quarantine", "owner", u004.Language);
        bool qArchivedUnderOwner = Directory.Exists(qDirOwner) &&
            Directory.GetFiles(qDirOwner, $"*{tktD.AttemptId}.wav").Length == 1;
        Record(results, "StudioPendingTake", "PauseExitQuarantinesUnderOriginalTicket",
            qArchivedUnderOwner && !File.Exists(tktD.StagingFullPath),
            $"archivedUnderOwner={qArchivedUnderOwner}, stagingCleared={!File.Exists(tktD.StagingFullPath)}");
    }

    // =========================================================================
    // 2. STORE TICKET IDENTITY VALIDATION (8 cases + accepted WAV byte integrity)
    // =========================================================================
    private static async Task RunStoreTicketIdentityValidationTestsAsync(
        string expDir,
        string tempRoot,
        List<LifecycleTestCase> results)
    {
        string outDir = Path.Combine(tempRoot, "ticket_validation");
        var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
        PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
        PromptItem u002 = store.Prompts.First(p => p.Id == "U002");

        // Establish an accepted baseline WAV for owner/U001
        StagedAttemptTicket baseTkt = store.BeginStagedAttempt(u001);
        CaptureResult baseCap = await CreateSyntheticStagedWavAsync(baseTkt, 440, 1000);
        await store.AcceptRecordingAsync(baseTkt, baseCap);
        string acceptedPath = store.GetCanonicalFullPath(u001);
        string baselineSha = await RecordingSessionStore.ComputeFileSha256HexAsync(acceptedPath);

        StagedAttemptTicket validTkt = store.BeginStagedAttempt(u002);
        CaptureResult validCap = await CreateSyntheticStagedWavAsync(validTkt, 520, 900);

        async Task<bool> ExpectRejectedAsync(Func<Task> action)
        {
            try
            {
                await action();
                return false;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return true;
            }
        }

        bool wrongSpeaker = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(validTkt, validCap, expectedSpeakerId: "speaker-02", expectedPromptId: "U002"));

        bool wrongPrompt = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(validTkt, validCap, expectedSpeakerId: "owner", expectedPromptId: "U001"));

        bool wrongAttemptId = await ExpectRejectedAsync(() =>
        {
            store.ValidateTicketAndStagingPath(validTkt, validCap.WavFullPath, "owner", "U002", expectedAttemptId: "mismatch_id");
            return Task.CompletedTask;
        });

        StagedAttemptTicket otherTkt = store.BeginStagedAttempt(u002);
        bool wrongStagedPath = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(otherTkt, validCap, expectedSpeakerId: "owner", expectedPromptId: "U002"));

        string traversalPath = Path.Combine(store.GetExpectedStagingDirectory("owner", u002.Language), "..", "..", "evil.wav");
        var travTkt = new StagedAttemptTicket(validTkt.AttemptId, "owner", u002, traversalPath);
        bool traversalRejected = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(travTkt, validCap with { WavFullPath = traversalPath }));

        string outsidePath = Path.Combine(tempRoot, "outside_staging.wav");
        File.Copy(validCap.WavFullPath, outsidePath, overwrite: true);
        var outsideTkt = new StagedAttemptTicket(validTkt.AttemptId, "owner", u002, outsidePath);
        bool outsideRejected = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(outsideTkt, validCap with { WavFullPath = outsidePath }));

        var canonicalAsStagingTkt = new StagedAttemptTicket(validTkt.AttemptId, "owner", u001, acceptedPath);
        bool canonicalRejected = await ExpectRejectedAsync(() =>
            store.AcceptRecordingAsync(canonicalAsStagingTkt, validCap with { WavFullPath = acceptedPath }, allowExplicitReplace: true));

        string afterSha = await RecordingSessionStore.ComputeFileSha256HexAsync(acceptedPath);
        bool acceptedUntouched = baselineSha == afterSha && File.Exists(validCap.WavFullPath);

        Record(results, "StoreValidation", "WrongSpeaker", wrongSpeaker, $"rejected={wrongSpeaker}");
        Record(results, "StoreValidation", "WrongPrompt", wrongPrompt, $"rejected={wrongPrompt}");
        Record(results, "StoreValidation", "WrongAttemptId", wrongAttemptId, $"rejected={wrongAttemptId}");
        Record(results, "StoreValidation", "WrongStagedPath", wrongStagedPath, $"rejected={wrongStagedPath}");
        Record(results, "StoreValidation", "PathTraversal", traversalRejected, $"rejected={traversalRejected}");
        Record(results, "StoreValidation", "OutsideStagingDir", outsideRejected, $"rejected={outsideRejected}");
        Record(results, "StoreValidation", "CanonicalSuppliedAsStaging", canonicalRejected, $"rejected={canonicalRejected}");
        Record(results, "StoreValidation", "AcceptedWavBytePreservation", acceptedUntouched, $"shaMatch={baselineSha == afterSha}, validStagedPreserved={File.Exists(validCap.WavFullPath)}");
    }

    // =========================================================================
    // 3. CRASH-CONSISTENT TRANSACTION RECOVERY (All 7 stages + replacements)
    // =========================================================================
    private static async Task RunTransactionRecoveryTestsAsync(
        string expDir,
        string tempRoot,
        List<LifecycleTestCase> results)
    {
        AcceptanceStage[] initialStages =
        [
            AcceptanceStage.BeforeStagingValidation,
            AcceptanceStage.AfterValidationBeforePromotion,
            AcceptanceStage.AfterCanonicalPromotionBeforeManifest,
            AcceptanceStage.DuringManifestAppend,
            AcceptanceStage.AfterManifestAppendBeforeAttemptHistory,
            AcceptanceStage.AfterAttemptHistory
        ];

        foreach (AcceptanceStage stage in initialStages)
        {
            string outDir = Path.Combine(tempRoot, $"tx_init_{stage}");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            CaptureResult cap = await CreateSyntheticStagedWavAsync(tkt, 440, 1000);
            string newSha = cap.WavSha256;

            store.TestFaultInjector = s => { if (s == stage) throw new SimulatedCrashException(s); };
            bool crashed = false;
            try { await store.AcceptRecordingAsync(tkt, cap); }
            catch (SimulatedCrashException) { crashed = true; }
            store.TestFaultInjector = null;

            // Reopen fresh store to trigger startup reconciliation
            var reopened = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            string canonPath = reopened.GetCanonicalFullPath(u001);
            bool expectRolledBack = stage is AcceptanceStage.BeforeStagingValidation or AcceptanceStage.AfterValidationBeforePromotion;
            bool ok;
            string detail;

            if (expectRolledBack)
            {
                bool qExists = Directory.Exists(Path.Combine(outDir, "_attempts", "quarantine")) &&
                    Directory.GetFiles(Path.Combine(outDir, "_attempts", "quarantine"), $"*{tkt.AttemptId}*.wav", SearchOption.AllDirectories).Length == 1;
                ok = crashed && !reopened.IsAccepted("U001") && !File.Exists(canonPath) && qExists &&
                     reopened.StartupRecoveryReports.Count == 1 && reopened.StartupRecoveryReports[0].FinalState == TransactionState.RolledBack;
                detail = $"rolledBack={!reopened.IsAccepted("U001")}, quarantined={qExists}, reports={reopened.StartupRecoveryReports.Count}";
            }
            else
            {
                bool shaOk = File.Exists(canonPath) && await RecordingSessionStore.ComputeFileSha256HexAsync(canonPath) == newSha;
                int manifestLines = File.Exists(reopened.ManifestPath) ? File.ReadAllLines(reopened.ManifestPath).Count(l => !string.IsNullOrWhiteSpace(l)) : 0;
                int acceptedAttemptLines = File.Exists(reopened.AttemptsPath)
                    ? File.ReadAllLines(reopened.AttemptsPath).Count(l => l.Contains($"\"{tkt.AttemptId}\"") && l.Contains("\"accepted\""))
                    : 0;
                ok = crashed && reopened.IsAccepted("U001") && shaOk && manifestLines == 1 && acceptedAttemptLines == 1 &&
                     reopened.ManifestReport.IsHealthy && !reopened.HasPendingManualReviewTransactions;
                detail = $"accepted={reopened.IsAccepted("U001")}, shaOk={shaOk}, manifestLines={manifestLines}, attemptLines={acceptedAttemptLines}";
            }

            Record(results, "TxRecovery_Initial", stage.ToString(), ok, detail);
        }

        // Crash DuringManifestAppend WITH partial truncated bytes written -> must backup, isolate tail, and FAIL CLOSED into NeedsManualReview!
        {
            string outDir = Path.Combine(tempRoot, "tx_partial_manifest_tail");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            CaptureResult cap = await CreateSyntheticStagedWavAsync(tkt, 440, 1000);

            store.TestFaultInjector = s =>
            {
                if (s == AcceptanceStage.DuringManifestAppend)
                {
                    File.AppendAllText(store.ManifestPath, "{\"schema_version\":1,\"utterance_id\":\"U001\",\"trunc");
                    throw new SimulatedCrashException(s);
                }
            };
            try { await store.AcceptRecordingAsync(tkt, cap); } catch (SimulatedCrashException) { }
            store.TestFaultInjector = null;

            var reopened = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            bool hasBackup = !string.IsNullOrEmpty(reopened.ManifestReport.BackupPath) && File.Exists(reopened.ManifestReport.BackupPath);
            bool hasTail = !string.IsNullOrEmpty(reopened.ManifestReport.QuarantinePath) && File.Exists(reopened.ManifestReport.QuarantinePath);
            bool flaggedManualReview = reopened.HasPendingManualReviewTransactions &&
                reopened.StartupRecoveryReports.Any(r => r.RequiresManualReview);
            bool stagedPreserved = File.Exists(tkt.StagingFullPath);
            bool canonPreserved = File.Exists(reopened.GetCanonicalFullPath(u001));
            Record(results, "TxRecovery_Initial", "DuringManifestAppend_CorruptTailFailsClosed",
                reopened.ManifestReport.HasTrailingCorruption && hasBackup && hasTail && flaggedManualReview && stagedPreserved && canonPreserved,
                $"trailing={reopened.ManifestReport.HasTrailingCorruption}, backup={hasBackup}, tail={hasTail}, manualReview={flaggedManualReview}, stagedPreserved={stagedPreserved}, canonPreserved={canonPreserved}");
        }

        // Replacement interrupted at all applicable stages (including AfterPreviousArchived!)
        AcceptanceStage[] replaceStages =
        [
            AcceptanceStage.BeforeStagingValidation,
            AcceptanceStage.AfterValidationBeforePromotion,
            AcceptanceStage.AfterPreviousArchived,
            AcceptanceStage.AfterCanonicalPromotionBeforeManifest,
            AcceptanceStage.AfterManifestAppendBeforeAttemptHistory
        ];

        foreach (AcceptanceStage stage in replaceStages)
        {
            string outDir = Path.Combine(tempRoot, $"tx_replace_{stage}");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket oldTkt = store.BeginStagedAttempt(u001);
            CaptureResult oldCap = await CreateSyntheticStagedWavAsync(oldTkt, 440, 1000);
            await store.AcceptRecordingAsync(oldTkt, oldCap);
            string oldSha = oldCap.WavSha256;

            StagedAttemptTicket newTkt = store.BeginStagedAttempt(u001);
            CaptureResult newCap = await CreateSyntheticStagedWavAsync(newTkt, 880, 1000);
            string newSha = newCap.WavSha256;

            store.TestFaultInjector = s => { if (s == stage) throw new SimulatedCrashException(s); };
            try { await store.AcceptRecordingAsync(newTkt, newCap, allowExplicitReplace: true); }
            catch (SimulatedCrashException) { }
            store.TestFaultInjector = null;

            var reopened = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            string canonPath = reopened.GetCanonicalFullPath(u001);
            string canonSha = await RecordingSessionStore.ComputeFileSha256HexAsync(canonPath);
            bool expectOldRestored = stage is AcceptanceStage.BeforeStagingValidation
                or AcceptanceStage.AfterValidationBeforePromotion
                or AcceptanceStage.AfterPreviousArchived;

            bool ok;
            if (expectOldRestored)
            {
                ok = canonSha == oldSha && reopened.TryGetAccepted("U001")?.WavSha256 == oldSha &&
                     !reopened.HasPendingManualReviewTransactions &&
                     reopened.StartupRecoveryReports.Single().FinalState == TransactionState.RolledBack;
            }
            else
            {
                string replacedDir = Path.Combine(outDir, "_attempts", "replaced_accepted", "owner", u001.Language);
                bool backupHasOld = Directory.Exists(replacedDir) &&
                    Directory.GetFiles(replacedDir, $"*{oldSha[..8]}*.wav").Length == 1;
                ok = canonSha == newSha && reopened.TryGetAccepted("U001")?.WavSha256 == newSha &&
                     backupHasOld && !reopened.HasPendingManualReviewTransactions &&
                     reopened.StartupRecoveryReports.Single().FinalState == TransactionState.Committed;
            }

            Record(results, "TxRecovery_Replacement", stage.ToString(), ok,
                $"expectOld={expectOldRestored}, canonMatches={(expectOldRestored ? canonSha == oldSha : canonSha == newSha)}, manualReview={reopened.HasPendingManualReviewTransactions}");
        }

        // Tampered canonical hash while tx is Promoted -> MUST fail closed into NeedsManualReview!
        {
            string outDir = Path.Combine(tempRoot, "tx_tampered_promoted");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            CaptureResult cap = await CreateSyntheticStagedWavAsync(tkt, 440, 1000);
            store.TestFaultInjector = s =>
            {
                if (s == AcceptanceStage.AfterCanonicalPromotionBeforeManifest) throw new SimulatedCrashException(s);
            };
            try { await store.AcceptRecordingAsync(tkt, cap); } catch (SimulatedCrashException) { }
            store.TestFaultInjector = null;

            // Corrupt canonical bytes before reopen
            await File.WriteAllBytesAsync(store.GetCanonicalFullPath(u001), Encoding.ASCII.GetBytes("CORRUPTED_BYTES"));
            var reopened = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            bool failedClosed = !reopened.IsAccepted("U001") && reopened.HasPendingManualReviewTransactions &&
                reopened.StartupRecoveryReports.Any(r => r.FinalState == TransactionState.NeedsManualReview);
            Record(results, "TxRecovery_Safety", "CorruptCanonicalAtPromotedFailsClosed", failedClosed,
                $"accepted={reopened.IsAccepted("U001")}, manualReview={reopened.HasPendingManualReviewTransactions}");
        }

        // Idempotent re-accept of already committed ticket
        {
            string outDir = Path.Combine(tempRoot, "tx_idempotent");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            CaptureResult cap = await CreateSyntheticStagedWavAsync(tkt, 440, 1000);
            RecordingManifestEntry first = await store.AcceptRecordingAsync(tkt, cap);
            // Recreate identical staging file to simulate retry of same attempt after commit
            File.Copy(store.GetCanonicalFullPath(u001), tkt.StagingFullPath, overwrite: true);
            RecordingManifestEntry second = await store.AcceptRecordingAsync(tkt, cap);
            int manifestLines = File.ReadAllLines(store.ManifestPath).Count(l => !string.IsNullOrWhiteSpace(l));
            Record(results, "TxRecovery_Safety", "IdempotentReAccept",
                first.WavSha256 == second.WavSha256 && manifestLines == 1,
                $"sameSha={first.WavSha256 == second.WavSha256}, manifestLines={manifestLines}");
        }
    }

    // =========================================================================
    // 4. MANIFEST CORRUPTION & FILE HEALTH DIAGNOSTICS
    // =========================================================================
    private static async Task RunManifestCorruptionTestsAsync(
        string expDir,
        string tempRoot,
        List<LifecycleTestCase> results)
    {
        // 4A. Truncated final line
        {
            string outDir = Path.Combine(tempRoot, "manifest_tail");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            await store.AcceptRecordingAsync(tkt, await CreateSyntheticStagedWavAsync(tkt, 440, 900));

            byte[] corruptTailBytes = Encoding.UTF8.GetBytes("{\"schema_version\":1,\"utterance_id\":\"U002\"");
            byte[] beforeBytes = await File.ReadAllBytesAsync(store.ManifestPath);
            byte[] combined = [.. beforeBytes, .. corruptTailBytes];
            await File.WriteAllBytesAsync(store.ManifestPath, combined);

            var reloaded = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            bool originalNotOverwritten = (await File.ReadAllBytesAsync(store.ManifestPath)).SequenceEqual(combined);
            bool backupMatchesOriginal = (await File.ReadAllBytesAsync(reloaded.ManifestReport.BackupPath)).SequenceEqual(combined);
            bool tailExactMatch = (await File.ReadAllBytesAsync(reloaded.ManifestReport.QuarantinePath)).SequenceEqual(corruptTailBytes);
            bool acceptBlockedWhileCorrupt = false;
            try
            {
                PromptItem u002 = reloaded.Prompts.First(p => p.Id == "U002");
                StagedAttemptTicket t2 = reloaded.BeginStagedAttempt(u002);
                await reloaded.AcceptRecordingAsync(t2, await CreateSyntheticStagedWavAsync(t2, 500, 900));
            }
            catch (ManifestCorruptionException) { acceptBlockedWhileCorrupt = true; }

            Record(results, "ManifestRecovery", "TruncatedTrailingLine",
                reloaded.AcceptedCount == 1 && reloaded.ManifestReport.HasTrailingCorruption &&
                !reloaded.ManifestReport.HasMidFileCorruption && originalNotOverwritten &&
                backupMatchesOriginal && tailExactMatch && acceptBlockedWhileCorrupt,
                $"recovered={reloaded.AcceptedCount}, origPreserved={originalNotOverwritten}, backupExact={backupMatchesOriginal}, tailExact={tailExactMatch}, acceptBlocked={acceptBlockedWhileCorrupt}");
        }

        // 4B. Invalid JSON in middle -> fail closed with ManifestCorruptionException + backup preserved
        {
            string outDir = Path.Combine(tempRoot, "manifest_mid");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            PromptItem u002 = store.Prompts.First(p => p.Id == "U002");
            StagedAttemptTicket t1 = store.BeginStagedAttempt(u001);
            await store.AcceptRecordingAsync(t1, await CreateSyntheticStagedWavAsync(t1, 440, 900));
            StagedAttemptTicket t2 = store.BeginStagedAttempt(u002);
            await store.AcceptRecordingAsync(t2, await CreateSyntheticStagedWavAsync(t2, 500, 900));

            string[] lines = await File.ReadAllLinesAsync(store.ManifestPath);
            string corruptedContent = lines[0] + Environment.NewLine + "{BROKEN_MID_LINE" + Environment.NewLine + lines[1] + Environment.NewLine;
            await File.WriteAllTextAsync(store.ManifestPath, corruptedContent);

            bool threwFailClosed = false;
            ManifestLoadReport? errReport = null;
            try
            {
                _ = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            }
            catch (ManifestCorruptionException ex)
            {
                threwFailClosed = true;
                errReport = ex.Report;
            }
            bool backupOk = errReport is not null && File.Exists(errReport.BackupPath) &&
                await File.ReadAllTextAsync(errReport.BackupPath) == corruptedContent;
            bool quarantineOk = errReport is not null && File.Exists(errReport.QuarantinePath) &&
                (await File.ReadAllTextAsync(errReport.QuarantinePath)).Contains("BROKEN_MID_LINE");
            Record(results, "ManifestRecovery", "MidFileCorruptionFailsClosed",
                threwFailClosed && errReport?.HasMidFileCorruption == true && backupOk && quarantineOk,
                $"threw={threwFailClosed}, backupOk={backupOk}, quarantineOk={quarantineOk}");
        }

        // 4C. Duplicates + missing WAV + hash mismatch diagnostics
        {
            string outDir = Path.Combine(tempRoot, "manifest_health");
            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            PromptItem u002 = store.Prompts.First(p => p.Id == "U002");
            StagedAttemptTicket t1 = store.BeginStagedAttempt(u001);
            await store.AcceptRecordingAsync(t1, await CreateSyntheticStagedWavAsync(t1, 440, 900));
            StagedAttemptTicket t2 = store.BeginStagedAttempt(u002);
            await store.AcceptRecordingAsync(t2, await CreateSyntheticStagedWavAsync(t2, 500, 900));

            string firstLine = (await File.ReadAllLinesAsync(store.ManifestPath))[0];
            await File.AppendAllTextAsync(store.ManifestPath, firstLine + Environment.NewLine);
            File.Delete(store.GetCanonicalFullPath(u001));
            await File.WriteAllBytesAsync(store.GetCanonicalFullPath(u002), Encoding.ASCII.GetBytes("WRONG_HASH_BYTES"));

            var reloaded = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false, verifyFileHealthOnLoad: true);
            bool hasDup = reloaded.DuplicateManifestRecordsLoaded == 1;
            bool hasMissing = reloaded.ManifestReport.FileHealthIssues.Any(i => i.IssueKind == "missing_wav" && i.Key == "owner/U001");
            bool hasMismatch = reloaded.ManifestReport.FileHealthIssues.Any(i => i.IssueKind == "hash_mismatch" && i.Key == "owner/U002");
            Record(results, "ManifestRecovery", "DuplicatesMissingWavAndHashMismatch",
                !reloaded.ManifestReport.IsHealthy && hasDup && hasMissing && hasMismatch,
                $"dup={reloaded.DuplicateManifestRecordsLoaded}, missing={hasMissing}, mismatch={hasMismatch}");
        }
    }

    // =========================================================================
    // 5. CONCURRENCY & CROSS-PROCESS LOCKING
    // =========================================================================
    private static async Task RunConcurrencyAndLockTestsAsync(
        string expDir,
        string tempRoot,
        List<LifecycleTestCase> results)
    {
        // 5A. Two concurrent accepts for the SAME key (without allowExplicitReplace -> exactly 1 succeeds, 1 refused!)
        {
            string outDir = Path.Combine(tempRoot, "conc_same_key");
            var storeA = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            var storeB = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            PromptItem u001 = storeA.Prompts.First(p => p.Id == "U001");

            StagedAttemptTicket t1 = storeA.BeginStagedAttempt(u001);
            StagedAttemptTicket t2 = storeB.BeginStagedAttempt(u001);
            CaptureResult c1 = await CreateSyntheticStagedWavAsync(t1, 440, 900);
            CaptureResult c2 = await CreateSyntheticStagedWavAsync(t2, 660, 900);

            int okCount = 0;
            int refusedCount = 0;
            Task[] tasks =
            [
                Task.Run(async () =>
                {
                    try { await storeA.AcceptRecordingAsync(t1, c1); Interlocked.Increment(ref okCount); }
                    catch (InvalidOperationException) { Interlocked.Increment(ref refusedCount); }
                }),
                Task.Run(async () =>
                {
                    try { await storeB.AcceptRecordingAsync(t2, c2); Interlocked.Increment(ref okCount); }
                    catch (InvalidOperationException) { Interlocked.Increment(ref refusedCount); }
                })
            ];
            await Task.WhenAll(tasks);

            var check = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            int manifestLines = File.ReadAllLines(check.ManifestPath).Count(l => !string.IsNullOrWhiteSpace(l));
            Record(results, "Concurrency", "TwoConcurrentAcceptsSameKey",
                okCount == 1 && refusedCount == 1 && manifestLines == 1 && check.ManifestReport.IsHealthy,
                $"succeeded={okCount}, refused={refusedCount}, manifestLines={manifestLines}, healthy={check.ManifestReport.IsHealthy}");
        }

        // 5B. Two concurrent accepts for DIFFERENT speakers -> both succeed cleanly with healthy manifest
        {
            string outDir = Path.Combine(tempRoot, "conc_diff_speakers");
            var storeA = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            var storeB = new RecordingSessionStore(expDir, outDir, speakerId: "speaker-02", enforceOutsideWorkspace: false);
            PromptItem u001 = storeA.Prompts.First(p => p.Id == "U001");

            StagedAttemptTicket t1 = storeA.BeginStagedAttempt(u001);
            StagedAttemptTicket t2 = storeB.BeginStagedAttempt(u001);
            CaptureResult c1 = await CreateSyntheticStagedWavAsync(t1, 440, 900);
            CaptureResult c2 = await CreateSyntheticStagedWavAsync(t2, 660, 900);

            await Task.WhenAll(
                Task.Run(() => storeA.AcceptRecordingAsync(t1, c1)),
                Task.Run(() => storeB.AcceptRecordingAsync(t2, c2)));

            var check = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false);
            Record(results, "Concurrency", "TwoConcurrentAcceptsDifferentSpeakers",
                check.TotalAcceptedAllSpeakers == 2 && check.IsAcceptedForSpeaker("owner", "U001") &&
                check.IsAcceptedForSpeaker("speaker-02", "U001") && check.ManifestReport.IsHealthy,
                $"total={check.TotalAcceptedAllSpeakers}, healthy={check.ManifestReport.IsHealthy}");
        }

        // 5C. Genuine cross-process lock contention (child process holds .store.lock exclusively)
        {
            string outDir = Path.Combine(tempRoot, "conc_cross_process");
            Directory.CreateDirectory(outDir);
            string lockPath = Path.Combine(outDir, ".store.lock");
            string readyFile = Path.Combine(outDir, ".lock_ready");
            string exePath = Environment.ProcessPath!;

            using var child = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--hold-lock \"{lockPath}\" \"{readyFile}\" 1500",
                UseShellExecute = false,
                CreateNoWindow = true
            })!;

            var sw = Stopwatch.StartNew();
            while (!File.Exists(readyFile) && sw.ElapsedMilliseconds < 3000)
            {
                await Task.Delay(25);
            }

            var store = new RecordingSessionStore(expDir, outDir, speakerId: "owner", enforceOutsideWorkspace: false, lockTimeout: TimeSpan.FromMilliseconds(300));
            PromptItem u001 = store.Prompts.First(p => p.Id == "U001");
            StagedAttemptTicket tkt = store.BeginStagedAttempt(u001);
            CaptureResult cap = await CreateSyntheticStagedWavAsync(tkt, 440, 900);

            bool contentionDetected = false;
            try
            {
                await store.AcceptRecordingAsync(tkt, cap);
            }
            catch (StoreLockContentionException)
            {
                contentionDetected = true;
            }

            await child.WaitForExitAsync();

            // After child releases lock, retry MUST succeed cleanly!
            RecordingManifestEntry afterRelease = await store.AcceptRecordingAsync(tkt, cap);
            Record(results, "Concurrency", "CrossProcessStoreLockContentionAndRetry",
                contentionDetected && child.ExitCode == 0 && afterRelease.UtteranceId == "U001" && !File.Exists(tkt.StagingFullPath),
                $"contentionDetected={contentionDetected}, childExit={child.ExitCode}, retryAccepted={afterRelease.UtteranceId == "U001"}");
        }
    }

    public static async Task<int> HoldLockHelperAsync(string lockPath, string readyFile, int holdMs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        await using var fs = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.WriteThrough);
        await File.WriteAllTextAsync(readyFile, "held");
        await Task.Delay(holdMs);
        return 0;
    }

    private static async Task<CaptureResult> CreateSyntheticStagedWavAsync(StagedAttemptTicket ticket, double freqHz, int durationMs)
    {
        const int sr = 16000;
        int samples = (int)(sr * (durationMs / 1000.0));
        Directory.CreateDirectory(Path.GetDirectoryName(ticket.StagingFullPath)!);
        using (var fs = File.Create(ticket.StagingFullPath))
        using (var bw = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true))
        {
            int dataBytes = samples * 2;
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1);
            bw.Write((short)1);
            bw.Write(sr);
            bw.Write(sr * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            for (int i = 0; i < samples; i++)
            {
                double val = 0.25 * Math.Sin(2.0 * Math.PI * freqHz * i / sr);
                bw.Write((short)Math.Round(val * 32767.0));
            }
        }

        string sha = await RecordingSessionStore.ComputeFileSha256HexAsync(ticket.StagingFullPath);
        long nowQpc = Stopwatch.GetTimestamp();
        return new CaptureResult(
            WavFullPath: ticket.StagingFullPath,
            WavSha256: sha,
            SampleRateHz: sr,
            Channels: 1,
            BitsPerSample: 16,
            DurationMs: durationMs,
            PrerollIncludedMs: 250,
            PeakDbfs: -12.0,
            RmsDbfs: -15.0,
            DcOffset: 0.0,
            ClippedSamples: 0,
            DeviceFriendlyName: "SyntheticTestFixture",
            IsBluetoothWarning: false,
            QualityWarnings: [],
            Timestamps: new AudioStageTimestamps
            {
                CaptureStartedQpc = nowQpc,
                FirstCallbackQpc = nowQpc,
                CaptureStoppedQpc = nowQpc,
                WavFinalizedQpc = nowQpc,
                FirstCallbackLatencyMs = 0,
                FinalizeLatencyMs = 0,
                MaxCallbackIntervalMs = 0,
                DroppedChunks = 0
            },
            StopReason: "SyntheticFixture");
    }
}
