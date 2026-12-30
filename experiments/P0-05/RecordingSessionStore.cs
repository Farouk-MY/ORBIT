using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.P005.Recorder;

/// <summary>
/// Deterministic composite identity key for accepted recordings and per-speaker progress.
/// SpeakerId is canonicalized via <see cref="RecordingSessionStore.CanonicalizeSpeakerId"/> (trimmed, path-safe, lowercase invariant).
/// UtteranceId is canonicalized via trimmed uppercase invariant (e.g. "U001").
/// </summary>
public readonly record struct RecordingIdentityKey(string CanonicalSpeakerId, string UtteranceId)
{
    public static RecordingIdentityKey Create(string? speakerId, string utteranceId) =>
        new(
            RecordingSessionStore.CanonicalizeSpeakerId(speakerId),
            RecordingSessionStore.CanonicalizeUtteranceId(utteranceId));

    public override string ToString() => $"{CanonicalSpeakerId}/{UtteranceId}";
}

public enum AcceptanceStage
{
    BeforeStagingValidation,
    AfterValidationBeforePromotion,
    AfterPreviousArchived,
    AfterCanonicalPromotionBeforeManifest,
    DuringManifestAppend,
    AfterManifestAppendBeforeAttemptHistory,
    AfterAttemptHistory
}

public enum TransactionState
{
    Preparing,
    Validated,
    PreviousArchived,
    Promoted,
    ManifestAppended,
    Committed,
    RolledBack,
    NeedsManualReview
}

public sealed record AcceptanceTransactionRecord
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("tx_id")]
    public required string TxId { get; init; }

    [JsonPropertyName("attempt_id")]
    public required string AttemptId { get; init; }

    [JsonPropertyName("canonical_speaker_id")]
    public required string CanonicalSpeakerId { get; init; }

    [JsonPropertyName("utterance_id")]
    public required string UtteranceId { get; init; }

    [JsonPropertyName("language")]
    public required string Language { get; init; }

    [JsonPropertyName("environment")]
    public required string Environment { get; init; }

    [JsonPropertyName("state")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TransactionState State { get; init; }

    [JsonPropertyName("is_replacement")]
    public bool IsReplacement { get; init; }

    [JsonPropertyName("staging_full_path")]
    public required string StagingFullPath { get; init; }

    [JsonPropertyName("canonical_full_path")]
    public required string CanonicalFullPath { get; init; }

    [JsonPropertyName("canonical_relative_path")]
    public required string CanonicalRelativePath { get; init; }

    [JsonPropertyName("expected_new_sha256")]
    public string ExpectedNewSha256 { get; init; } = string.Empty;

    [JsonPropertyName("previous_canonical_sha256")]
    public string PreviousCanonicalSha256 { get; init; } = string.Empty;

    [JsonPropertyName("preserved_previous_wav_relative_path")]
    public string PreservedPreviousWavRelativePath { get; init; } = string.Empty;

    [JsonPropertyName("manifest_entry_json")]
    public string ManifestEntryJson { get; init; } = string.Empty;

    [JsonPropertyName("attempt_entry_json")]
    public string AttemptEntryJson { get; init; } = string.Empty;

    [JsonPropertyName("created_at_utc")]
    public required string CreatedAtUtc { get; init; }

    [JsonPropertyName("updated_at_utc")]
    public required string UpdatedAtUtc { get; init; }

    [JsonPropertyName("notes")]
    public string Notes { get; init; } = string.Empty;
}

public sealed record TransactionRecoveryReport(
    string TxId,
    string AttemptId,
    string CanonicalSpeakerId,
    string UtteranceId,
    TransactionState InitialState,
    TransactionState FinalState,
    bool RequiresManualReview,
    string Detail);

public sealed record ManifestFileHealthIssue(
    string Key,
    string WavRelativePath,
    string IssueKind, // "missing_wav" | "hash_mismatch" | "invalid_path"
    string Detail);

public sealed record ManifestLoadReport(
    bool IsHealthy,
    int ValidRecordsLoaded,
    int DuplicateRecordsLoaded,
    bool HasTrailingCorruption,
    bool HasMidFileCorruption,
    string BackupPath,
    string QuarantinePath,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<ManifestFileHealthIssue> FileHealthIssues);

public sealed class ManifestCorruptionException : IOException
{
    public ManifestLoadReport Report { get; }

    public ManifestCorruptionException(string message, ManifestLoadReport report)
        : base(message)
    {
        Report = report;
    }
}

public sealed class StoreLockContentionException : IOException
{
    public string LockPath { get; }

    public StoreLockContentionException(string message, string lockPath, Exception? inner = null)
        : base(message, inner)
    {
        LockPath = lockPath;
    }
}

public sealed record AttemptHistoryEntry
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("attempt_id")]
    public string AttemptId { get; init; } = string.Empty;

    [JsonPropertyName("timestamp_utc")]
    public required string TimestampUtc { get; init; }

    [JsonPropertyName("utterance_id")]
    public required string UtteranceId { get; init; }

    [JsonPropertyName("speaker_id")]
    public required string SpeakerId { get; init; }

    [JsonPropertyName("language")]
    public required string Language { get; init; }

    [JsonPropertyName("environment")]
    public required string Environment { get; init; }

    [JsonPropertyName("outcome")]
    public required string Outcome { get; init; } // "accepted" | "rejected" | "skipped" | "aborted" | "error"

    [JsonPropertyName("stop_reason")]
    public string StopReason { get; init; } = string.Empty;

    [JsonPropertyName("saved_wav_relative_path")]
    public string SavedWavRelativePath { get; init; } = string.Empty;

    [JsonPropertyName("preserved_previous_wav_relative_path")]
    public string PreservedPreviousWavRelativePath { get; init; } = string.Empty;

    [JsonPropertyName("duration_ms")]
    public double DurationMs { get; init; }

    [JsonPropertyName("peak_dbfs")]
    public double PeakDbfs { get; init; }

    [JsonPropertyName("rms_dbfs")]
    public double RmsDbfs { get; init; }

    [JsonPropertyName("wav_sha256")]
    public string WavSha256 { get; init; } = string.Empty;

    [JsonPropertyName("notes")]
    public string Notes { get; init; } = string.Empty;
}

public sealed record LanguageProgress(string Language, int Done, int Total);

public sealed record StagedAttemptTicket(
    string AttemptId,
    string CanonicalSpeakerId,
    PromptItem Prompt,
    string StagingFullPath);

public sealed record CliPreflightResult(
    bool CanProceed,
    string Message,
    IReadOnlyList<PromptItem> Queue);

/// <summary>
/// Shared data-integrity store used by both the Console Recorder and WPF Voice Studio.
/// Enforces:
/// 1. Composite (CanonicalSpeakerId, UtteranceId) acceptance isolation.
/// 2. Ticket-bound identity &amp; strict staging-directory containment (never recording directly over canonical accepted WAVs).
/// 3. WAV header + data length + SHA-256 verification before promotion.
/// 4. Write-ahead acceptance transaction journal (_tx/) with startup reconciliation and staged-WAV preservation until commit.
/// 5. Immutable backup preservation of any prior unaccepted or explicitly replaced WAV.
/// 6. Manifest corruption backup/quarantine with trailing-vs-midfile separation and file-health diagnostics.
/// 7. In-process and cross-process exclusive store locking (.store.lock).
/// </summary>
public class RecordingSessionStore
{
    private static readonly char[] ForbiddenSpeakerChars =
        Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).Distinct().ToArray();

    private static readonly char[] ForbiddenAttemptChars =
        Path.GetInvalidFileNameChars().Concat(['/', '\\', ':']).Distinct().ToArray();

    private static readonly SemaphoreSlim InProcessLock = new(1, 1);

    public string ExperimentDir { get; }
    public string WorkspaceRoot { get; }
    public string CorpusPath { get; }
    public string OutputRoot { get; }
    public string ManifestPath { get; }
    public string AttemptsPath { get; }
    public string TransactionsDir { get; }
    public string CompletedTransactionsDir { get; }
    public string RecoveryDir { get; }
    public string LockFilePath { get; }

    public string SpeakerId { get; private set; }
    public string CanonicalSpeakerId { get; private set; }

    public IReadOnlyList<PromptItem> Prompts { get; }
    public int DuplicateManifestRecordsLoaded { get; private set; }
    public ManifestLoadReport ManifestReport { get; private set; }
    public IReadOnlyList<TransactionRecoveryReport> StartupRecoveryReports { get; private set; }
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Test-only deterministic fault-injection hook invoked at each acceptance transaction boundary.
    /// Always null in production runs.
    /// </summary>
    internal Action<AcceptanceStage>? TestFaultInjector { get; set; }

    private readonly Dictionary<RecordingIdentityKey, RecordingManifestEntry> _accepted;
    private readonly List<AttemptHistoryEntry> _attempts;
    private readonly Dictionary<string, PromptItem> _promptsById;

    public RecordingSessionStore(
        string experimentDir,
        string outputRoot,
        string? speakerId = "owner",
        string? explicitCorpusPath = null,
        bool enforceOutsideWorkspace = true,
        bool verifyFileHealthOnLoad = true,
        bool reconcileTransactionsOnLoad = true,
        TimeSpan? lockTimeout = null)
    {
        ExperimentDir = Path.GetFullPath(experimentDir);
        WorkspaceRoot = Path.GetFullPath(Path.Combine(ExperimentDir, "..", ".."));
        CorpusPath = explicitCorpusPath is not null
            ? Path.GetFullPath(explicitCorpusPath)
            : Path.Combine(ExperimentDir, "prompts", "corpus_200.jsonl");
        OutputRoot = Path.GetFullPath(outputRoot);
        ManifestPath = Path.Combine(OutputRoot, "manifest.jsonl");
        AttemptsPath = Path.Combine(OutputRoot, "attempts.jsonl");
        TransactionsDir = Path.Combine(OutputRoot, "_tx");
        CompletedTransactionsDir = Path.Combine(TransactionsDir, "completed");
        RecoveryDir = Path.Combine(OutputRoot, "_recovery");
        LockFilePath = Path.Combine(OutputRoot, ".store.lock");

        if (lockTimeout.HasValue)
        {
            LockTimeout = lockTimeout.Value;
        }

        CanonicalSpeakerId = CanonicalizeSpeakerId(speakerId);
        SpeakerId = CanonicalSpeakerId;

        if (enforceOutsideWorkspace)
        {
            AudioCaptureEngine.EnsureOutputOutsideWorkspace(OutputRoot, WorkspaceRoot);
        }

        Prompts = CorpusLoader.LoadPrompts(CorpusPath);
        CorpusValidationReport report = CorpusLoader.ValidateCorpus(Prompts);
        if (!report.IsValid)
        {
            throw new InvalidOperationException($"Corpus validation failed: {string.Join("; ", report.Errors.Take(5))}");
        }

        _promptsById = Prompts.ToDictionary(p => CanonicalizeUtteranceId(p.Id), StringComparer.Ordinal);

        (_accepted, ManifestReport) = LoadAcceptedManifestWithRecovery(ManifestPath, RecoveryDir, OutputRoot, verifyFileHealthOnLoad);
        DuplicateManifestRecordsLoaded = ManifestReport.DuplicateRecordsLoaded;
        _attempts = LoadAttempts(AttemptsPath);

        if (reconcileTransactionsOnLoad && HasPendingTransactionFiles())
        {
            StartupRecoveryReports = ReconcilePendingTransactionsSync();
            // Refresh in-memory view after any committed/rolled-back recovery
            if (StartupRecoveryReports.Count > 0)
            {
                (_accepted, ManifestReport) = LoadAcceptedManifestWithRecovery(ManifestPath, RecoveryDir, OutputRoot, verifyFileHealthOnLoad);
                DuplicateManifestRecordsLoaded = ManifestReport.DuplicateRecordsLoaded;
                _attempts = LoadAttempts(AttemptsPath);
            }
        }
        else
        {
            StartupRecoveryReports = [];
        }
    }

    public static string CanonicalizeSpeakerId(string? rawSpeakerId)
    {
        string trimmed = string.IsNullOrWhiteSpace(rawSpeakerId)
            ? "owner"
            : rawSpeakerId.Trim();

        if (trimmed is "." or ".." || trimmed.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid speaker identifier '{rawSpeakerId}': path traversal is forbidden.", nameof(rawSpeakerId));
        }

        if (trimmed.IndexOfAny(ForbiddenSpeakerChars) >= 0)
        {
            throw new ArgumentException($"Invalid speaker identifier '{rawSpeakerId}': contains invalid path characters.", nameof(rawSpeakerId));
        }

        return trimmed.ToLowerInvariant();
    }

    public static string CanonicalizeUtteranceId(string utteranceId)
    {
        if (string.IsNullOrWhiteSpace(utteranceId))
        {
            throw new ArgumentException("UtteranceId cannot be empty.", nameof(utteranceId));
        }
        return utteranceId.Trim().ToUpperInvariant();
    }

    public static string ValidateAttemptId(string? attemptId)
    {
        if (string.IsNullOrWhiteSpace(attemptId))
        {
            throw new ArgumentException("AttemptId cannot be empty.", nameof(attemptId));
        }

        string trimmed = attemptId.Trim();
        if (trimmed is "." or ".." || trimmed.Contains("..", StringComparison.Ordinal) || trimmed.IndexOfAny(ForbiddenAttemptChars) >= 0)
        {
            throw new ArgumentException($"Invalid AttemptId '{attemptId}': contains forbidden path characters.", nameof(attemptId));
        }

        return trimmed;
    }

    public static string NewAttemptId() =>
        $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..8]}";

    public void SetActiveSpeaker(string? newSpeakerId)
    {
        string canonical = CanonicalizeSpeakerId(newSpeakerId);
        CanonicalSpeakerId = canonical;
        SpeakerId = canonical;
    }

    public int TotalPrompts => Prompts.Count;

    public int TotalAcceptedAllSpeakers => _accepted.Count;

    public int AcceptedCount =>
        Prompts.Count(p => IsAccepted(p.Id));

    public int RejectedCount =>
        _attempts.Count(a =>
            a.Outcome == "rejected" &&
            string.Equals(CanonicalizeLegacyOrCurrentSpeaker(a.SpeakerId), CanonicalSpeakerId, StringComparison.Ordinal));

    public int SkippedCount =>
        _attempts.Count(a =>
            a.Outcome == "skipped" &&
            string.Equals(CanonicalizeLegacyOrCurrentSpeaker(a.SpeakerId), CanonicalSpeakerId, StringComparison.Ordinal));

    public bool HasPendingManualReviewTransactions =>
        StartupRecoveryReports.Any(r => r.RequiresManualReview) || HasPendingTransactionFiles();

    public bool IsAccepted(string utteranceId) =>
        _accepted.ContainsKey(RecordingIdentityKey.Create(CanonicalSpeakerId, utteranceId));

    public bool IsAcceptedForSpeaker(string speakerId, string utteranceId) =>
        _accepted.ContainsKey(RecordingIdentityKey.Create(speakerId, utteranceId));

    public RecordingManifestEntry? TryGetAccepted(string utteranceId) =>
        _accepted.TryGetValue(RecordingIdentityKey.Create(CanonicalSpeakerId, utteranceId), out RecordingManifestEntry? entry)
            ? entry
            : null;

    public IReadOnlyList<RecordingManifestEntry> GetAcceptedEntriesForActiveSpeaker() =>
        Prompts
            .Select(p => TryGetAccepted(p.Id))
            .Where(e => e is not null)
            .Cast<RecordingManifestEntry>()
            .ToList();

    public IReadOnlyList<string> GetKnownSpeakers() =>
        _accepted.Keys.Select(k => k.CanonicalSpeakerId)
            .Concat(_attempts.Select(a => CanonicalizeLegacyOrCurrentSpeaker(a.SpeakerId)))
            .Append(CanonicalSpeakerId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToList();

    public string GetCanonicalRelativePath(PromptItem item) =>
        GetCanonicalRelativePathForSpeaker(CanonicalSpeakerId, item);

    public string GetCanonicalRelativePathForSpeaker(string canonicalSpeakerId, PromptItem item) =>
        Path.Combine(CanonicalizeSpeakerId(canonicalSpeakerId), item.Language, $"{item.Id}_{item.Environment}.wav");

    public string GetCanonicalFullPath(PromptItem item) =>
        GetCanonicalFullPathForSpeaker(CanonicalSpeakerId, item);

    public string GetCanonicalFullPathForSpeaker(string canonicalSpeakerId, PromptItem item) =>
        Path.Combine(OutputRoot, GetCanonicalRelativePathForSpeaker(canonicalSpeakerId, item));

    public string GetExpectedStagingDirectory(string canonicalSpeakerId, string language) =>
        Path.GetFullPath(Path.Combine(OutputRoot, "_attempts", "staging", CanonicalizeSpeakerId(canonicalSpeakerId), language));

    public bool HasUnacceptedExistingFile(PromptItem item) =>
        !IsAccepted(item.Id) && File.Exists(GetCanonicalFullPath(item));

    public StagedAttemptTicket BeginStagedAttempt(PromptItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        string canonicalUtterance = CanonicalizeUtteranceId(item.Id);
        if (!_promptsById.TryGetValue(canonicalUtterance, out PromptItem? corpusPrompt))
        {
            throw new InvalidOperationException($"Prompt '{item.Id}' is not present in the loaded corpus.");
        }

        string attemptId = NewAttemptId();
        string stagingDir = GetExpectedStagingDirectory(CanonicalSpeakerId, corpusPrompt.Language);
        Directory.CreateDirectory(stagingDir);
        string stagingPath = Path.Combine(stagingDir, $"{corpusPrompt.Id}_{corpusPrompt.Environment}_{attemptId}.wav");
        return new StagedAttemptTicket(attemptId, CanonicalSpeakerId, corpusPrompt, stagingPath);
    }

    public string CreateStagingWavPath(PromptItem item) => BeginStagedAttempt(item).StagingFullPath;

    public IReadOnlyList<LanguageProgress> GetLanguageProgress()
    {
        string[] order = ["ar-TN", "mix-TN-FR-EN", "fr-FR", "en-US", "ar-MSA"];
        var list = new List<LanguageProgress>(order.Length);
        foreach (string lang in order)
        {
            int total = Prompts.Count(p => p.Language == lang);
            int done = Prompts.Count(p => p.Language == lang && IsAccepted(p.Id));
            list.Add(new LanguageProgress(lang, done, total));
        }
        return list;
    }

    public List<PromptItem> GetPendingQueue(string? languageFilter, string? envFilter) =>
        Prompts
            .Where(p => string.IsNullOrEmpty(languageFilter) || languageFilter == "All" || string.Equals(p.Language, languageFilter, StringComparison.OrdinalIgnoreCase))
            .Where(p => string.IsNullOrEmpty(envFilter) || envFilter == "All" || string.Equals(p.Environment, envFilter, StringComparison.OrdinalIgnoreCase))
            .Where(p => !IsAccepted(p.Id))
            .ToList();

    public CliPreflightResult BuildCliQueue(
        string? langFilter,
        string? envFilter,
        string? singleId,
        bool allowExplicitReplace = false)
    {
        if (!string.IsNullOrWhiteSpace(singleId))
        {
            string targetId = CanonicalizeUtteranceId(singleId);
            PromptItem? item = Prompts.FirstOrDefault(p => string.Equals(p.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                return new CliPreflightResult(false, $"Utterance ID '{singleId}' does not exist in corpus_200.jsonl.", []);
            }

            if (IsAccepted(item.Id) && !allowExplicitReplace)
            {
                return new CliPreflightResult(
                    CanProceed: false,
                    Message: $"REFUSED: Utterance '{item.Id}' is already accepted for speaker '{CanonicalSpeakerId}'. " +
                             "Destructive overwrite via --id is blocked. Pass --replace-accepted to archive the previous WAV immutably and record a replacement.",
                    Queue: []);
            }

            return new CliPreflightResult(true, "OK", [item]);
        }

        List<PromptItem> queue = GetPendingQueue(langFilter, envFilter);
        return new CliPreflightResult(true, "OK", queue);
    }

    /// <summary>
    /// Validates ticket integrity and strict staging-directory containment BEFORE any file operation.
    /// Rejects wrong speaker, wrong prompt, invalid/mismatched attempt ID, path traversal,
    /// reparse-point escape, paths outside staging, or canonical accepted paths supplied as staging.
    /// </summary>
    public void ValidateTicketAndStagingPath(
        StagedAttemptTicket ticket,
        string? wavPath,
        string? expectedSpeakerId = null,
        string? expectedPromptId = null,
        string? expectedAttemptId = null,
        bool requireFileExists = false)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(ticket.Prompt);

        string validatedAttemptId = ValidateAttemptId(ticket.AttemptId);
        if (expectedAttemptId is not null && !string.Equals(validatedAttemptId, expectedAttemptId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"TICKET IDENTITY MISMATCH: Expected AttemptId '{expectedAttemptId}', got '{validatedAttemptId}'.");
        }

        string ticketSpeaker = CanonicalizeSpeakerId(ticket.CanonicalSpeakerId);
        if (!string.Equals(ticket.CanonicalSpeakerId, ticketSpeaker, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"TICKET IDENTITY MISMATCH: Ticket speaker '{ticket.CanonicalSpeakerId}' is not canonicalized ('{ticketSpeaker}').");
        }

        if (expectedSpeakerId is not null)
        {
            string expectedCanonSpeaker = CanonicalizeSpeakerId(expectedSpeakerId);
            if (!string.Equals(ticketSpeaker, expectedCanonSpeaker, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"TICKET IDENTITY MISMATCH: Ticket speaker '{ticketSpeaker}' does not match intended speaker '{expectedCanonSpeaker}'.");
            }
        }

        string ticketUttId = CanonicalizeUtteranceId(ticket.Prompt.Id);
        if (expectedPromptId is not null)
        {
            string expectedUtt = CanonicalizeUtteranceId(expectedPromptId);
            if (!string.Equals(ticketUttId, expectedUtt, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"TICKET IDENTITY MISMATCH: Ticket prompt '{ticketUttId}' does not match intended prompt '{expectedUtt}'.");
            }
        }

        if (!_promptsById.TryGetValue(ticketUttId, out PromptItem? corpusPrompt))
        {
            throw new InvalidOperationException($"TICKET IDENTITY MISMATCH: Prompt '{ticketUttId}' does not exist in corpus.");
        }

        if (!string.Equals(corpusPrompt.Language, ticket.Prompt.Language, StringComparison.Ordinal) ||
            !string.Equals(corpusPrompt.Environment, ticket.Prompt.Environment, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"TICKET IDENTITY MISMATCH: Ticket metadata for '{ticketUttId}' ({ticket.Prompt.Language}/{ticket.Prompt.Environment}) " +
                $"does not match corpus ({corpusPrompt.Language}/{corpusPrompt.Environment}).");
        }

        string ticketStagingFull = ValidateStagingPathStrict(
            ticketSpeaker,
            corpusPrompt,
            ticket.StagingFullPath,
            requireFileExists: false);

        if (wavPath is not null)
        {
            string suppliedFull = ValidateStagingPathStrict(
                ticketSpeaker,
                corpusPrompt,
                wavPath,
                requireFileExists: requireFileExists);

            if (!string.Equals(suppliedFull, ticketStagingFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"TICKET IDENTITY MISMATCH: Supplied WAV path '{suppliedFull}' does not match ticket staging path '{ticketStagingFull}'.");
            }
        }
    }

    private string ValidateStagingPathStrict(
        string canonicalSpeakerId,
        PromptItem prompt,
        string candidatePath,
        bool requireFileExists)
    {
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            throw new InvalidOperationException("Staging WAV path cannot be empty.");
        }

        if (candidatePath.Split('/', '\\').Any(seg => seg == ".."))
        {
            throw new InvalidOperationException($"DATA INTEGRITY VIOLATION: Path traversal ('..') is forbidden in staging path '{candidatePath}'.");
        }

        string normalizedCandidate = Path.GetFullPath(candidatePath);
        string canonicalFull = Path.GetFullPath(GetCanonicalFullPathForSpeaker(canonicalSpeakerId, prompt));
        string expectedStagingDir = GetExpectedStagingDirectory(canonicalSpeakerId, prompt.Language);
        string expectedStagingPrefix = EnsureTrailingSeparator(expectedStagingDir);

        if (string.Equals(normalizedCandidate, canonicalFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"DATA INTEGRITY VIOLATION: Capture path '{normalizedCandidate}' points directly to canonical accepted path. Staged capture is mandatory.");
        }

        if (!normalizedCandidate.StartsWith(expectedStagingPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"DATA INTEGRITY VIOLATION: Staging path '{normalizedCandidate}' is outside approved staging directory '{expectedStagingDir}'.");
        }

        EnsureNoReparsePointWithinRoot(OutputRoot, normalizedCandidate);

        if (requireFileExists && !File.Exists(normalizedCandidate))
        {
            throw new FileNotFoundException($"Staged WAV file does not exist: '{normalizedCandidate}'.", normalizedCandidate);
        }

        return normalizedCandidate;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static void EnsureNoReparsePointWithinRoot(string rootDir, string targetPath)
    {
        string normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar);
        string? current = Path.GetFullPath(targetPath);

        while (!string.IsNullOrEmpty(current) && current.Length >= normalizedRoot.Length)
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                FileAttributes attrs = File.GetAttributes(current);
                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException(
                        $"DATA INTEGRITY VIOLATION: Reparse point/symlink/junction detected at '{current}'.");
                }
            }

            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }
    }

    /// <summary>
    /// Primary ticket-bound acceptance entry point with durable WAL transaction journal and store lock.
    /// Always binds to <paramref name="ticket"/>'s immutable speaker and prompt metadata.
    /// </summary>
    public Task<RecordingManifestEntry> AcceptRecordingAsync(
        StagedAttemptTicket ticket,
        CaptureResult capture,
        bool allowExplicitReplace = false) =>
        AcceptRecordingInternalAsync(
            ticket,
            capture,
            expectedSpeakerId: ticket?.CanonicalSpeakerId,
            expectedPromptId: ticket?.Prompt?.Id,
            allowExplicitReplace: allowExplicitReplace);

    public Task<RecordingManifestEntry> AcceptRecordingAsync(
        StagedAttemptTicket ticket,
        CaptureResult capture,
        string expectedSpeakerId,
        string expectedPromptId,
        bool allowExplicitReplace = false) =>
        AcceptRecordingInternalAsync(
            ticket,
            capture,
            expectedSpeakerId: expectedSpeakerId,
            expectedPromptId: expectedPromptId,
            allowExplicitReplace: allowExplicitReplace);

    /// <summary>
    /// Legacy convenience overload that constructs a ticket bound to the current active speaker
    /// and still enforces strict staging-path containment and full transaction journaling.
    /// </summary>
    public Task<RecordingManifestEntry> AcceptRecordingAsync(PromptItem item, CaptureResult capture) =>
        AcceptRecordingAsync(item, capture, attemptId: null, allowExplicitReplace: false);

    public Task<RecordingManifestEntry> AcceptRecordingAsync(
        PromptItem item,
        CaptureResult capture,
        string? attemptId,
        bool allowExplicitReplace)
    {
        string resolvedAttemptId = string.IsNullOrWhiteSpace(attemptId) ? NewAttemptId() : ValidateAttemptId(attemptId);
        var derivedTicket = new StagedAttemptTicket(resolvedAttemptId, CanonicalSpeakerId, item, capture.WavFullPath);
        return AcceptRecordingInternalAsync(
            derivedTicket,
            capture,
            expectedSpeakerId: CanonicalSpeakerId,
            expectedPromptId: item.Id,
            allowExplicitReplace: allowExplicitReplace);
    }

    private async Task<RecordingManifestEntry> AcceptRecordingInternalAsync(
        StagedAttemptTicket ticket,
        CaptureResult capture,
        string? expectedSpeakerId,
        string? expectedPromptId,
        bool allowExplicitReplace)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ValidateTicketAndStagingPath(
            ticket,
            capture.WavFullPath,
            expectedSpeakerId: expectedSpeakerId,
            expectedPromptId: expectedPromptId,
            requireFileExists: true);

        using IDisposable _ = await AcquireStoreLockAsync();

        // Reload accepted & attempts under exclusive lock so cross-process writes are immediately visible.
        ReloadUnderLock(verifyFileHealth: false);

        if (ManifestReport.HasTrailingCorruption || ManifestReport.HasMidFileCorruption)
        {
            throw new ManifestCorruptionException(
                "REFUSED: manifest.jsonl has unresolved corruption. Inspect _recovery/ before accepting new recordings.",
                ManifestReport);
        }

        string speaker = ticket.CanonicalSpeakerId;
        PromptItem item = ticket.Prompt;
        RecordingIdentityKey key = RecordingIdentityKey.Create(speaker, item.Id);
        string stagedFull = Path.GetFullPath(ticket.StagingFullPath);
        string canonicalRel = GetCanonicalRelativePathForSpeaker(speaker, item).Replace('\\', '/');
        string canonicalFull = Path.GetFullPath(GetCanonicalFullPathForSpeaker(speaker, item));
        bool isReplacement = _accepted.ContainsKey(key);

        // Idempotency: if this exact attempt was already accepted, return the existing entry safely.
        if (_accepted.TryGetValue(key, out RecordingManifestEntry? existing) &&
            _attempts.Any(a => a.Outcome == "accepted" &&
                               string.Equals(a.AttemptId, ticket.AttemptId, StringComparison.Ordinal) &&
                               string.Equals(a.WavSha256, existing.WavSha256, StringComparison.OrdinalIgnoreCase)))
        {
            return existing;
        }

        if (isReplacement && !allowExplicitReplace)
        {
            throw new InvalidOperationException(
                $"Refusing to overwrite already accepted recording '{key}'. Explicit replacement was not authorized.");
        }

        Directory.CreateDirectory(TransactionsDir);
        string txId = $"tx_{ticket.AttemptId}";
        string txPath = GetTransactionFilePath(ticket.AttemptId);
        string nowUtc = DateTimeOffset.UtcNow.ToString("O");
        string initialPrevSha = File.Exists(canonicalFull) ? await ComputeFileSha256HexAsync(canonicalFull) : string.Empty;

        var tx = new AcceptanceTransactionRecord
        {
            TxId = txId,
            AttemptId = ticket.AttemptId,
            CanonicalSpeakerId = speaker,
            UtteranceId = item.Id,
            Language = item.Language,
            Environment = item.Environment,
            State = TransactionState.Preparing,
            IsReplacement = isReplacement,
            StagingFullPath = stagedFull,
            CanonicalFullPath = canonicalFull,
            CanonicalRelativePath = canonicalRel,
            PreviousCanonicalSha256 = initialPrevSha,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
            Notes = isReplacement ? "explicit_replacement" : "initial_accept"
        };
        await WriteTransactionAtomicAsync(txPath, tx);
        TestFaultInjector?.Invoke(AcceptanceStage.BeforeStagingValidation);

        // Stage 1: Validate WAV header + SHA-256 while keeping staged file untouched
        WavHeaderValidationResult header = AudioCaptureEngine.VerifyWavHeader(stagedFull);
        if (!header.IsValid)
        {
            await QuarantineInvalidStagedFileInternalAsync(speaker, item, stagedFull, ticket.AttemptId, $"Invalid WAV header: {header.Detail}");
            await FinalizeTransactionAsync(txPath, tx with { State = TransactionState.RolledBack, UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"), Notes = $"invalid_header:{header.Detail}" });
            throw new InvalidDataException($"WAV validation failed before accept: {header.Detail}");
        }

        string actualSha256 = await ComputeFileSha256HexAsync(stagedFull);
        if (!string.IsNullOrWhiteSpace(capture.WavSha256) &&
            !string.Equals(actualSha256, capture.WavSha256, StringComparison.OrdinalIgnoreCase))
        {
            await QuarantineInvalidStagedFileInternalAsync(speaker, item, stagedFull, ticket.AttemptId, $"SHA-256 mismatch (expected {capture.WavSha256}, actual {actualSha256})");
            await FinalizeTransactionAsync(txPath, tx with { State = TransactionState.RolledBack, UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"), Notes = "sha256_mismatch" });
            throw new InvalidDataException($"Staged WAV hash mismatch: expected {capture.WavSha256}, got {actualSha256}.");
        }

        string recordedAtUtc = DateTimeOffset.UtcNow.ToString("O");
        var entry = new RecordingManifestEntry
        {
            RecordedAtUtc = recordedAtUtc,
            UtteranceId = item.Id,
            SpeakerId = speaker,
            Language = item.Language,
            Environment = item.Environment,
            Category = item.Category,
            WakeMode = item.WakeMode,
            RiskClass = item.RiskClass,
            PromptText = item.Text,
            ExpectedIntent = item.ExpectedIntent,
            ExpectedEntities = item.ExpectedEntities,
            WavRelativePath = canonicalRel,
            WavSha256 = actualSha256,
            SampleRateHz = header.SampleRateHz,
            Channels = header.Channels,
            BitsPerSample = header.BitsPerSample,
            DurationMs = capture.DurationMs > 0 ? capture.DurationMs : header.DurationMs,
            PrerollIncludedMs = capture.PrerollIncludedMs,
            PeakDbfs = capture.PeakDbfs,
            RmsDbfs = capture.RmsDbfs,
            DcOffset = capture.DcOffset,
            ClippedSamples = capture.ClippedSamples,
            DeviceFriendlyName = capture.DeviceFriendlyName,
            IsBluetoothWarning = capture.IsBluetoothWarning,
            QualityWarnings = capture.QualityWarnings,
            Timestamps = capture.Timestamps
        };

        string preservedPrevRel = string.Empty;
        string prevSha = string.Empty;
        bool hasExistingCanonical = File.Exists(canonicalFull);
        if (hasExistingCanonical)
        {
            prevSha = await ComputeFileSha256HexAsync(canonicalFull);
            string prevSha8 = prevSha[..Math.Min(8, prevSha.Length)];
            string archiveBucket = isReplacement ? "replaced_accepted" : "preserved_unaccepted";
            preservedPrevRel = Path.Combine(
                "_attempts",
                archiveBucket,
                speaker,
                item.Language,
                $"{item.Id}_{item.Environment}_{ticket.AttemptId}_{prevSha8}.wav").Replace('\\', '/');
        }

        var attemptEntry = new AttemptHistoryEntry
        {
            AttemptId = ticket.AttemptId,
            TimestampUtc = recordedAtUtc,
            UtteranceId = item.Id,
            SpeakerId = speaker,
            Language = item.Language,
            Environment = item.Environment,
            Outcome = "accepted",
            StopReason = capture.StopReason,
            SavedWavRelativePath = entry.WavRelativePath,
            PreservedPreviousWavRelativePath = preservedPrevRel,
            DurationMs = entry.DurationMs,
            PeakDbfs = capture.PeakDbfs,
            RmsDbfs = capture.RmsDbfs,
            WavSha256 = actualSha256,
            Notes = capture.QualityWarnings.Count > 0 ? string.Join(";", capture.QualityWarnings) : "clean"
        };

        string manifestJsonLine = JsonSerializer.Serialize(entry, CorpusLoader.JsonOptions);
        string attemptJsonLine = JsonSerializer.Serialize(attemptEntry, CorpusLoader.JsonOptions);

        tx = tx with
        {
            State = TransactionState.Validated,
            ExpectedNewSha256 = actualSha256,
            PreviousCanonicalSha256 = prevSha,
            PreservedPreviousWavRelativePath = preservedPrevRel,
            ManifestEntryJson = manifestJsonLine,
            AttemptEntryJson = attemptJsonLine,
            UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        await WriteTransactionAtomicAsync(txPath, tx);
        TestFaultInjector?.Invoke(AcceptanceStage.AfterValidationBeforePromotion);

        // Stage 2: Archive previous canonical WAV immutably (if present) before touching canonical path
        Directory.CreateDirectory(Path.GetDirectoryName(canonicalFull)!);
        if (hasExistingCanonical)
        {
            string preservedFull = Path.Combine(OutputRoot, preservedPrevRel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(preservedFull)!);
            if (!File.Exists(preservedFull))
            {
                await CopyFileDurableAsync(canonicalFull, preservedFull, overwrite: false);
            }

            string backupSha = await ComputeFileSha256HexAsync(preservedFull);
            if (!string.Equals(backupSha, prevSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"Archive SHA-256 verification failed for '{preservedFull}'.");
            }

            // Remove canonical only after verified immutable archive exists on disk
            File.Delete(canonicalFull);

            tx = tx with
            {
                State = TransactionState.PreviousArchived,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };
            await WriteTransactionAtomicAsync(txPath, tx);
            TestFaultInjector?.Invoke(AcceptanceStage.AfterPreviousArchived);
        }

        // Stage 3: Copy staged WAV -> canonical temp (WriteThrough) -> verify SHA -> atomic move to canonical.
        // Keeping stagedFull intact until COMMIT ensures a crash never loses the new take.
        string tempPromotePath = $"{canonicalFull}.{ticket.AttemptId}.promoting";
        await CopyFileDurableAsync(stagedFull, tempPromotePath, overwrite: true);
        string tempPromoteSha = await ComputeFileSha256HexAsync(tempPromotePath);
        if (!string.Equals(tempPromoteSha, actualSha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tempPromotePath);
            throw new IOException($"Pre-promotion temp SHA-256 verification failed for '{tempPromotePath}'.");
        }

        File.Move(tempPromotePath, canonicalFull, overwrite: false);

        string postMoveSha = await ComputeFileSha256HexAsync(canonicalFull);
        if (!string.Equals(postMoveSha, actualSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Post-promotion SHA-256 verification failed for '{canonicalFull}'.");
        }

        tx = tx with
        {
            State = TransactionState.Promoted,
            UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        await WriteTransactionAtomicAsync(txPath, tx);
        TestFaultInjector?.Invoke(AcceptanceStage.AfterCanonicalPromotionBeforeManifest);

        // Stage 4: Append manifest.jsonl durably
        Directory.CreateDirectory(OutputRoot);
        TestFaultInjector?.Invoke(AcceptanceStage.DuringManifestAppend);
        await AppendLineDurableAsync(ManifestPath, manifestJsonLine);
        _accepted[key] = entry;

        tx = tx with
        {
            State = TransactionState.ManifestAppended,
            UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
        };
        await WriteTransactionAtomicAsync(txPath, tx);
        TestFaultInjector?.Invoke(AcceptanceStage.AfterManifestAppendBeforeAttemptHistory);

        // Stage 5: Append attempts.jsonl durably
        await AppendAttemptInternalAsync(attemptEntry);
        TestFaultInjector?.Invoke(AcceptanceStage.AfterAttemptHistory);

        // Stage 6: Commit journal & only NOW remove the preserved staging WAV copy
        await FinalizeTransactionAsync(txPath, tx with
        {
            State = TransactionState.Committed,
            UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
        });
        await TryRemoveStagedAfterCommitAsync(stagedFull, actualSha256);

        return entry;
    }

    public Task ArchiveRejectedAttemptAsync(StagedAttemptTicket ticket, CaptureResult? capture, string reasonNote) =>
        ArchiveNonAcceptedWithTicketAsync(ticket, capture, "rejected", reasonNote);

    public Task ArchiveSkippedAttemptAsync(StagedAttemptTicket ticket, CaptureResult? capture) =>
        ArchiveNonAcceptedWithTicketAsync(ticket, capture, "skipped", "user_skipped");

    public Task ArchiveAbortedOrQuitAttemptAsync(StagedAttemptTicket ticket, CaptureResult? capture, string reasonNote) =>
        ArchiveNonAcceptedWithTicketAsync(ticket, capture, "aborted", reasonNote);

    public Task LogErrorAttemptAsync(StagedAttemptTicket ticket, string errorMessage) =>
        ArchiveNonAcceptedWithTicketAsync(ticket, capture: null, "error", errorMessage);

    public Task ArchiveRejectedAttemptAsync(PromptItem item, CaptureResult? capture, string reasonNote, string? attemptId = null)
    {
        var ticket = BuildDerivedTicket(item, capture?.WavFullPath, attemptId);
        return ticket is not null
            ? ArchiveNonAcceptedWithTicketAsync(ticket, capture, "rejected", reasonNote)
            : AppendNonFileAttemptAsync(CanonicalSpeakerId, item, attemptId, "rejected", reasonNote, capture);
    }

    public Task ArchiveSkippedAttemptAsync(PromptItem item, CaptureResult? capture, string? attemptId = null)
    {
        var ticket = BuildDerivedTicket(item, capture?.WavFullPath, attemptId);
        return ticket is not null
            ? ArchiveNonAcceptedWithTicketAsync(ticket, capture, "skipped", "user_skipped")
            : AppendNonFileAttemptAsync(CanonicalSpeakerId, item, attemptId, "skipped", "user_skipped", capture);
    }

    public Task ArchiveAbortedOrQuitAttemptAsync(
        PromptItem item,
        string? stagedWavPath,
        CaptureResult? capture,
        string reasonNote,
        string? attemptId = null)
    {
        string? path = stagedWavPath ?? capture?.WavFullPath;
        var ticket = BuildDerivedTicket(item, path, attemptId);
        return ticket is not null
            ? ArchiveNonAcceptedWithTicketAsync(ticket, capture, "aborted", reasonNote)
            : AppendNonFileAttemptAsync(CanonicalSpeakerId, item, attemptId, "aborted", reasonNote, capture);
    }

    public Task LogErrorAttemptAsync(PromptItem item, string errorMessage, string? stagedWavPath = null, string? attemptId = null)
    {
        var ticket = BuildDerivedTicket(item, stagedWavPath, attemptId);
        return ticket is not null
            ? ArchiveNonAcceptedWithTicketAsync(ticket, capture: null, "error", errorMessage)
            : AppendNonFileAttemptAsync(CanonicalSpeakerId, item, attemptId, "error", errorMessage, capture: null);
    }

    private StagedAttemptTicket? BuildDerivedTicket(PromptItem item, string? wavPath, string? attemptId)
    {
        if (string.IsNullOrWhiteSpace(wavPath))
        {
            return null;
        }
        string resolvedAttemptId = string.IsNullOrWhiteSpace(attemptId) ? NewAttemptId() : ValidateAttemptId(attemptId);
        return new StagedAttemptTicket(resolvedAttemptId, CanonicalSpeakerId, item, wavPath);
    }

    private async Task AppendNonFileAttemptAsync(
        string canonicalSpeakerId,
        PromptItem item,
        string? attemptId,
        string outcome,
        string reasonNote,
        CaptureResult? capture)
    {
        string resolvedAttemptId = string.IsNullOrWhiteSpace(attemptId) ? NewAttemptId() : ValidateAttemptId(attemptId);
        using IDisposable _ = await AcquireStoreLockAsync();
        await AppendAttemptInternalAsync(new AttemptHistoryEntry
        {
            AttemptId = resolvedAttemptId,
            TimestampUtc = DateTimeOffset.UtcNow.ToString("O"),
            UtteranceId = item.Id,
            SpeakerId = canonicalSpeakerId,
            Language = item.Language,
            Environment = item.Environment,
            Outcome = outcome,
            StopReason = capture?.StopReason ?? string.Empty,
            DurationMs = capture?.DurationMs ?? 0,
            PeakDbfs = capture?.PeakDbfs ?? 0,
            RmsDbfs = capture?.RmsDbfs ?? 0,
            WavSha256 = capture?.WavSha256 ?? string.Empty,
            Notes = reasonNote
        });
    }

    private async Task ArchiveNonAcceptedWithTicketAsync(
        StagedAttemptTicket ticket,
        CaptureResult? capture,
        string outcome,
        string reasonNote)
    {
        ValidateTicketAndStagingPath(
            ticket,
            capture?.WavFullPath ?? ticket.StagingFullPath,
            expectedSpeakerId: ticket.CanonicalSpeakerId,
            expectedPromptId: ticket.Prompt.Id,
            requireFileExists: false);

        string speaker = ticket.CanonicalSpeakerId;
        PromptItem item = ticket.Prompt;
        string fullStaged = Path.GetFullPath(ticket.StagingFullPath);
        string relSaved = string.Empty;
        string sha = capture?.WavSha256 ?? string.Empty;

        using IDisposable _ = await AcquireStoreLockAsync();

        if (File.Exists(fullStaged))
        {
            if (string.IsNullOrEmpty(sha))
            {
                sha = await ComputeFileSha256HexAsync(fullStaged);
            }

            string bucket = outcome switch
            {
                "rejected" => "rejected",
                "skipped" => "skipped",
                _ => "quarantine"
            };

            string target = Path.Combine(
                OutputRoot,
                "_attempts",
                bucket,
                speaker,
                item.Language,
                $"{item.Id}_{item.Environment}_{ticket.AttemptId}.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(fullStaged, target, overwrite: false);
            relSaved = Path.GetRelativePath(OutputRoot, target).Replace('\\', '/');
        }

        await AppendAttemptInternalAsync(new AttemptHistoryEntry
        {
            AttemptId = ticket.AttemptId,
            TimestampUtc = DateTimeOffset.UtcNow.ToString("O"),
            UtteranceId = item.Id,
            SpeakerId = speaker,
            Language = item.Language,
            Environment = item.Environment,
            Outcome = outcome,
            StopReason = capture?.StopReason ?? string.Empty,
            SavedWavRelativePath = relSaved,
            DurationMs = capture?.DurationMs ?? 0,
            PeakDbfs = capture?.PeakDbfs ?? 0,
            RmsDbfs = capture?.RmsDbfs ?? 0,
            WavSha256 = sha,
            Notes = reasonNote
        });
    }

    private async Task QuarantineInvalidStagedFileInternalAsync(
        string speaker,
        PromptItem item,
        string stagedFull,
        string attemptId,
        string reason)
    {
        string canonicalFull = Path.GetFullPath(GetCanonicalFullPathForSpeaker(speaker, item));
        string relSaved = string.Empty;
        if (File.Exists(stagedFull) && !string.Equals(stagedFull, canonicalFull, StringComparison.OrdinalIgnoreCase))
        {
            string target = Path.Combine(
                OutputRoot,
                "_attempts",
                "quarantine",
                speaker,
                item.Language,
                $"{item.Id}_{item.Environment}_{attemptId}_invalid.wav");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(stagedFull, target, overwrite: false);
            relSaved = Path.GetRelativePath(OutputRoot, target).Replace('\\', '/');
        }

        await AppendAttemptInternalAsync(new AttemptHistoryEntry
        {
            AttemptId = attemptId,
            TimestampUtc = DateTimeOffset.UtcNow.ToString("O"),
            UtteranceId = item.Id,
            SpeakerId = speaker,
            Language = item.Language,
            Environment = item.Environment,
            Outcome = "error",
            SavedWavRelativePath = relSaved,
            Notes = reason
        });
    }

    /// <summary>
    /// Validates all accepted manifest entries' WAV existence, path containment, and optionally SHA-256.
    /// Strictly read-only: never modifies or deletes any WAV or manifest file.
    /// </summary>
    public IReadOnlyList<ManifestFileHealthIssue> ValidateAcceptedFilesHealth(bool verifySha256 = true) =>
        ValidateEntriesHealth(_accepted, OutputRoot, verifySha256);

    private static IReadOnlyList<ManifestFileHealthIssue> ValidateEntriesHealth(
        Dictionary<RecordingIdentityKey, RecordingManifestEntry> entries,
        string outputRoot,
        bool verifySha256)
    {
        var issues = new List<ManifestFileHealthIssue>();
        string rootFull = EnsureTrailingSeparator(Path.GetFullPath(outputRoot));

        foreach ((RecordingIdentityKey key, RecordingManifestEntry entry) in entries.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal))
        {
            string rel = entry.WavRelativePath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(rel) || rel.Split('/', '\\').Any(seg => seg == ".."))
            {
                issues.Add(new ManifestFileHealthIssue(key.ToString(), rel, "invalid_path", "Relative path is empty or contains traversal."));
                continue;
            }

            string fullPath = Path.GetFullPath(Path.Combine(outputRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new ManifestFileHealthIssue(key.ToString(), rel, "invalid_path", "Resolved path escapes OutputRoot."));
                continue;
            }

            if (!File.Exists(fullPath))
            {
                issues.Add(new ManifestFileHealthIssue(key.ToString(), rel, "missing_wav", $"Missing WAV at '{fullPath}'."));
                continue;
            }

            if (verifySha256 && !string.IsNullOrWhiteSpace(entry.WavSha256))
            {
                string actualSha = ComputeFileSha256HexSync(fullPath);
                if (!string.Equals(actualSha, entry.WavSha256, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new ManifestFileHealthIssue(
                        key.ToString(),
                        rel,
                        "hash_mismatch",
                        $"Expected SHA-256 {entry.WavSha256}, actual {actualSha}."));
                }
            }
        }

        return issues;
    }

    private bool HasPendingTransactionFiles() =>
        Directory.Exists(TransactionsDir) &&
        Directory.GetFiles(TransactionsDir, "*.json", SearchOption.TopDirectoryOnly).Length > 0;

    private IReadOnlyList<TransactionRecoveryReport> ReconcilePendingTransactionsSync()
    {
        using IDisposable _ = AcquireStoreLockSync();
        var reports = new List<TransactionRecoveryReport>();
        if (!Directory.Exists(TransactionsDir))
        {
            return reports;
        }

        string[] txFiles = Directory.GetFiles(TransactionsDir, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToArray();

        foreach (string txPath in txFiles)
        {
            AcceptanceTransactionRecord? tx;
            try
            {
                tx = JsonSerializer.Deserialize<AcceptanceTransactionRecord>(File.ReadAllText(txPath, Encoding.UTF8), CorpusLoader.JsonOptions);
            }
            catch (Exception ex)
            {
                reports.Add(new TransactionRecoveryReport(
                    Path.GetFileNameWithoutExtension(txPath),
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    TransactionState.NeedsManualReview,
                    TransactionState.NeedsManualReview,
                    RequiresManualReview: true,
                    $"Unreadable transaction journal '{txPath}': {ex.Message}"));
                continue;
            }

            if (tx is null)
            {
                reports.Add(new TransactionRecoveryReport(
                    Path.GetFileNameWithoutExtension(txPath),
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    TransactionState.NeedsManualReview,
                    TransactionState.NeedsManualReview,
                    RequiresManualReview: true,
                    $"Null transaction journal '{txPath}'."));
                continue;
            }

            reports.Add(ReconcileSingleTransactionSync(txPath, tx));
        }

        return reports;
    }

    private TransactionRecoveryReport ReconcileSingleTransactionSync(string txPath, AcceptanceTransactionRecord tx)
    {
        // Clean up any leftover .promoting temp file belonging strictly to this attempt
        string promotingTemp = $"{tx.CanonicalFullPath}.{tx.AttemptId}.promoting";
        if (File.Exists(promotingTemp))
        {
            try { File.Delete(promotingTemp); } catch { /* leave for manual inspection */ }
        }

        if (tx.State is TransactionState.Committed or TransactionState.RolledBack)
        {
            MoveTransactionToCompletedSync(txPath, tx);
            return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, tx.State, false, "Already finalized; moved journal to completed.");
        }

        if (tx.State == TransactionState.NeedsManualReview)
        {
            return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, TransactionState.NeedsManualReview, true, tx.Notes);
        }

        var key = RecordingIdentityKey.Create(tx.CanonicalSpeakerId, tx.UtteranceId);
        bool canonicalExists = File.Exists(tx.CanonicalFullPath);
        string canonicalSha = canonicalExists ? ComputeFileSha256HexSync(tx.CanonicalFullPath) : string.Empty;
        bool stagedExists = File.Exists(tx.StagingFullPath);

        // Case 1: Preparing / Validated -> canonical must be untouched; roll back safely and quarantine staged file.
        if (tx.State is TransactionState.Preparing or TransactionState.Validated)
        {
            bool canonicalUnchanged = (!canonicalExists && string.IsNullOrEmpty(tx.PreviousCanonicalSha256)) ||
                                      (canonicalExists && string.Equals(canonicalSha, tx.PreviousCanonicalSha256, StringComparison.OrdinalIgnoreCase));

            if (!canonicalUnchanged)
            {
                return MarkNeedsManualReviewSync(txPath, tx, $"Canonical WAV changed unexpectedly while tx in {tx.State}.");
            }

            string quarantinedRel = QuarantineStagedDuringRecoverySync(tx, $"recovered_from_{tx.State}");
            var rolledBack = tx with
            {
                State = TransactionState.RolledBack,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                Notes = $"rolled_back_from_{tx.State};quarantined={quarantinedRel}"
            };
            AppendAttemptSync(new AttemptHistoryEntry
            {
                AttemptId = tx.AttemptId,
                TimestampUtc = rolledBack.UpdatedAtUtc,
                UtteranceId = tx.UtteranceId,
                SpeakerId = tx.CanonicalSpeakerId,
                Language = tx.Language,
                Environment = tx.Environment,
                Outcome = "aborted",
                SavedWavRelativePath = quarantinedRel,
                WavSha256 = tx.ExpectedNewSha256,
                Notes = $"tx_recovery_rolled_back_from_{tx.State}"
            });
            MoveTransactionToCompletedSync(txPath, rolledBack);
            return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, TransactionState.RolledBack, false,
                $"Rolled back cleanly from {tx.State}; previous canonical untouched; staged preserved at '{quarantinedRel}'.");
        }

        // Case 2: PreviousArchived -> restore immutable backup to canonical & quarantine staged WAV (no partial promotion).
        if (tx.State == TransactionState.PreviousArchived)
        {
            string backupFull = string.IsNullOrWhiteSpace(tx.PreservedPreviousWavRelativePath)
                ? string.Empty
                : Path.Combine(OutputRoot, tx.PreservedPreviousWavRelativePath.Replace('/', Path.DirectorySeparatorChar));

            if (string.IsNullOrEmpty(backupFull) || !File.Exists(backupFull))
            {
                return MarkNeedsManualReviewSync(txPath, tx, "Previous backup missing during PreviousArchived recovery.");
            }

            string backupSha = ComputeFileSha256HexSync(backupFull);
            if (!string.Equals(backupSha, tx.PreviousCanonicalSha256, StringComparison.OrdinalIgnoreCase))
            {
                return MarkNeedsManualReviewSync(txPath, tx, "Previous backup SHA-256 mismatch during PreviousArchived recovery.");
            }

            if (canonicalExists)
            {
                if (!string.Equals(canonicalSha, tx.PreviousCanonicalSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return MarkNeedsManualReviewSync(txPath, tx, "Canonical path unexpectedly occupied by different WAV during PreviousArchived recovery.");
                }
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(tx.CanonicalFullPath)!);
                CopyFileDurableSync(backupFull, tx.CanonicalFullPath, overwrite: false);
                string restoredSha = ComputeFileSha256HexSync(tx.CanonicalFullPath);
                if (!string.Equals(restoredSha, tx.PreviousCanonicalSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return MarkNeedsManualReviewSync(txPath, tx, "Restored canonical SHA-256 verification failed.");
                }
            }

            string quarantinedRel = QuarantineStagedDuringRecoverySync(tx, "recovered_from_PreviousArchived");
            var rolledBack = tx with
            {
                State = TransactionState.RolledBack,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                Notes = $"restored_previous_canonical;quarantined={quarantinedRel}"
            };
            AppendAttemptSync(new AttemptHistoryEntry
            {
                AttemptId = tx.AttemptId,
                TimestampUtc = rolledBack.UpdatedAtUtc,
                UtteranceId = tx.UtteranceId,
                SpeakerId = tx.CanonicalSpeakerId,
                Language = tx.Language,
                Environment = tx.Environment,
                Outcome = "aborted",
                SavedWavRelativePath = quarantinedRel,
                PreservedPreviousWavRelativePath = tx.PreservedPreviousWavRelativePath,
                WavSha256 = tx.ExpectedNewSha256,
                Notes = "tx_recovery_restored_previous_after_PreviousArchived"
            });
            MoveTransactionToCompletedSync(txPath, rolledBack);
            return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, TransactionState.RolledBack, false,
                $"Restored previous accepted WAV (SHA {backupSha[..8]}...) from backup; staged preserved at '{quarantinedRel}'.");
        }

        // Case 3: Promoted / ManifestAppended -> roll forward idempotently ONLY if canonical hash matches and manifest is uncorrupted.
        if (tx.State is TransactionState.Promoted or TransactionState.ManifestAppended)
        {
            if (ManifestReport.HasTrailingCorruption || ManifestReport.HasMidFileCorruption)
            {
                return MarkNeedsManualReviewSync(txPath, tx, "manifest.jsonl has unresolved corruption; refusing to append during roll-forward.");
            }

            if (!canonicalExists || !string.Equals(canonicalSha, tx.ExpectedNewSha256, StringComparison.OrdinalIgnoreCase))
            {
                return MarkNeedsManualReviewSync(
                    txPath,
                    tx,
                    canonicalExists
                        ? $"Canonical WAV SHA-256 mismatch (expected {tx.ExpectedNewSha256}, actual {canonicalSha})."
                        : "Canonical WAV missing during Promoted/ManifestAppended recovery.");
            }

            if (string.IsNullOrWhiteSpace(tx.ManifestEntryJson) || string.IsNullOrWhiteSpace(tx.AttemptEntryJson))
            {
                return MarkNeedsManualReviewSync(txPath, tx, "Transaction journal missing serialized manifest/attempt payload.");
            }

            bool manifestHasMatching = _accepted.TryGetValue(key, out RecordingManifestEntry? existing) &&
                                       string.Equals(existing.WavSha256, tx.ExpectedNewSha256, StringComparison.OrdinalIgnoreCase);
            if (!manifestHasMatching)
            {
                AppendLineDurableSync(ManifestPath, tx.ManifestEntryJson);
                RecordingManifestEntry? deserialized = JsonSerializer.Deserialize<RecordingManifestEntry>(tx.ManifestEntryJson, CorpusLoader.JsonOptions);
                if (deserialized is not null)
                {
                    _accepted[key] = deserialized;
                }
            }

            bool attemptHasMatching = _attempts.Any(a =>
                a.Outcome == "accepted" &&
                string.Equals(a.AttemptId, tx.AttemptId, StringComparison.Ordinal) &&
                string.Equals(a.WavSha256, tx.ExpectedNewSha256, StringComparison.OrdinalIgnoreCase));
            if (!attemptHasMatching)
            {
                AppendLineDurableSync(AttemptsPath, tx.AttemptEntryJson);
                AttemptHistoryEntry? att = JsonSerializer.Deserialize<AttemptHistoryEntry>(tx.AttemptEntryJson, CorpusLoader.JsonOptions);
                if (att is not null)
                {
                    _attempts.Add(att);
                }
            }

            var committed = tx with
            {
                State = TransactionState.Committed,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                Notes = $"rolled_forward_from_{tx.State}"
            };
            MoveTransactionToCompletedSync(txPath, committed);
            if (stagedExists && string.Equals(ComputeFileSha256HexSync(tx.StagingFullPath), tx.ExpectedNewSha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tx.StagingFullPath); } catch { /* safe to leave */ }
            }

            return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, TransactionState.Committed, false,
                $"Rolled forward cleanly from {tx.State}; manifest & attempt history verified idempotently (SHA {canonicalSha[..8]}...).");
        }

        return MarkNeedsManualReviewSync(txPath, tx, $"Unhandled transaction state '{tx.State}'.");
    }

    private TransactionRecoveryReport MarkNeedsManualReviewSync(string txPath, AcceptanceTransactionRecord tx, string detail)
    {
        var flagged = tx with
        {
            State = TransactionState.NeedsManualReview,
            UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            Notes = detail
        };
        WriteTransactionAtomicSync(txPath, flagged);
        return new TransactionRecoveryReport(tx.TxId, tx.AttemptId, tx.CanonicalSpeakerId, tx.UtteranceId, tx.State, TransactionState.NeedsManualReview, true, detail);
    }

    private string QuarantineStagedDuringRecoverySync(AcceptanceTransactionRecord tx, string tag)
    {
        if (!File.Exists(tx.StagingFullPath))
        {
            return string.Empty;
        }

        string target = Path.Combine(
            OutputRoot,
            "_attempts",
            "quarantine",
            tx.CanonicalSpeakerId,
            tx.Language,
            $"{tx.UtteranceId}_{tx.Environment}_{tx.AttemptId}_{tag}.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
        {
            File.Move(tx.StagingFullPath, target, overwrite: false);
        }
        return Path.GetRelativePath(OutputRoot, target).Replace('\\', '/');
    }

    private string GetTransactionFilePath(string attemptId) =>
        Path.Combine(TransactionsDir, $"{ValidateAttemptId(attemptId)}.json");

    private void MoveTransactionToCompletedSync(string txPath, AcceptanceTransactionRecord finalRecord)
    {
        Directory.CreateDirectory(CompletedTransactionsDir);
        WriteTransactionAtomicSync(txPath, finalRecord);
        string dest = Path.Combine(CompletedTransactionsDir, Path.GetFileName(txPath));
        File.Move(txPath, dest, overwrite: true);
    }

    private Task FinalizeTransactionAsync(string txPath, AcceptanceTransactionRecord finalRecord)
    {
        MoveTransactionToCompletedSync(txPath, finalRecord);
        return Task.CompletedTask;
    }

    private static async Task TryRemoveStagedAfterCommitAsync(string stagedFull, string expectedSha256)
    {
        if (!File.Exists(stagedFull)) return;
        string actual = await ComputeFileSha256HexAsync(stagedFull);
        if (string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(stagedFull);
        }
    }

    private static async Task WriteTransactionAtomicAsync(string txPath, AcceptanceTransactionRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(txPath)!);
        string tmp = $"{txPath}.tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, CorpusLoader.JsonOptions));
        await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await fs.WriteAsync(bytes);
            await fs.FlushAsync();
        }
        File.Move(tmp, txPath, overwrite: true);
    }

    private static void WriteTransactionAtomicSync(string txPath, AcceptanceTransactionRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(txPath)!);
        string tmp = $"{txPath}.tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(record, CorpusLoader.JsonOptions));
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            fs.Write(bytes);
            fs.Flush();
        }
        File.Move(tmp, txPath, overwrite: true);
    }

    private async Task<IDisposable> AcquireStoreLockAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan remaining = LockTimeout;
        if (!await InProcessLock.WaitAsync(remaining))
        {
            throw new StoreLockContentionException(
                $"Timed out after {LockTimeout.TotalMilliseconds:F0} ms acquiring in-process store lock for '{OutputRoot}'.",
                LockFilePath);
        }

        FileStream? lockStream = null;
        try
        {
            Directory.CreateDirectory(OutputRoot);
            while (true)
            {
                try
                {
                    lockStream = new FileStream(
                        LockFilePath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.WriteThrough);
                    return new StoreLockLease(lockStream, InProcessLock);
                }
                catch (IOException ex) when (sw.Elapsed < LockTimeout)
                {
                    await Task.Delay(25);
                    _ = ex;
                }
                catch (IOException ex)
                {
                    throw new StoreLockContentionException(
                        $"Concurrent access detected: could not acquire exclusive store lock '{LockFilePath}' within {LockTimeout.TotalMilliseconds:F0} ms.",
                        LockFilePath,
                        ex);
                }
            }
        }
        catch
        {
            lockStream?.Dispose();
            InProcessLock.Release();
            throw;
        }
    }

    private IDisposable AcquireStoreLockSync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (!InProcessLock.Wait(LockTimeout))
        {
            throw new StoreLockContentionException(
                $"Timed out after {LockTimeout.TotalMilliseconds:F0} ms acquiring in-process store lock for '{OutputRoot}'.",
                LockFilePath);
        }

        FileStream? lockStream = null;
        try
        {
            Directory.CreateDirectory(OutputRoot);
            while (true)
            {
                try
                {
                    lockStream = new FileStream(
                        LockFilePath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.WriteThrough);
                    return new StoreLockLease(lockStream, InProcessLock);
                }
                catch (IOException) when (sw.Elapsed < LockTimeout)
                {
                    Thread.Sleep(25);
                }
                catch (IOException ex)
                {
                    throw new StoreLockContentionException(
                        $"Concurrent access detected: could not acquire exclusive store lock '{LockFilePath}' within {LockTimeout.TotalMilliseconds:F0} ms.",
                        LockFilePath,
                        ex);
                }
            }
        }
        catch
        {
            lockStream?.Dispose();
            InProcessLock.Release();
            throw;
        }
    }

    private sealed class StoreLockLease(FileStream fileStream, SemaphoreSlim semaphore) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                fileStream.Dispose();
            }
            finally
            {
                semaphore.Release();
            }
        }
    }

    private void ReloadUnderLock(bool verifyFileHealth)
    {
        (Dictionary<RecordingIdentityKey, RecordingManifestEntry> reloaded, ManifestLoadReport report) =
            LoadAcceptedManifestWithRecovery(ManifestPath, RecoveryDir, OutputRoot, verifyFileHealth);
        _accepted.Clear();
        foreach ((RecordingIdentityKey k, RecordingManifestEntry v) in reloaded)
        {
            _accepted[k] = v;
        }
        ManifestReport = report;
        DuplicateManifestRecordsLoaded = report.DuplicateRecordsLoaded;

        List<AttemptHistoryEntry> reloadedAttempts = LoadAttempts(AttemptsPath);
        _attempts.Clear();
        _attempts.AddRange(reloadedAttempts);
    }

    private async Task AppendAttemptInternalAsync(AttemptHistoryEntry entry)
    {
        Directory.CreateDirectory(OutputRoot);
        string line = JsonSerializer.Serialize(entry, CorpusLoader.JsonOptions);
        await AppendLineDurableAsync(AttemptsPath, line);
        _attempts.Add(entry);
    }

    private void AppendAttemptSync(AttemptHistoryEntry entry)
    {
        Directory.CreateDirectory(OutputRoot);
        string line = JsonSerializer.Serialize(entry, CorpusLoader.JsonOptions);
        AppendLineDurableSync(AttemptsPath, line);
        _attempts.Add(entry);
    }

    private static async Task CopyFileDurableAsync(string sourcePath, string destinationPath, bool overwrite)
    {
        FileMode mode = overwrite ? FileMode.Create : FileMode.CreateNew;
        await using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var dst = new FileStream(destinationPath, mode, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await src.CopyToAsync(dst);
        await dst.FlushAsync();
    }

    private static void CopyFileDurableSync(string sourcePath, string destinationPath, bool overwrite)
    {
        FileMode mode = overwrite ? FileMode.Create : FileMode.CreateNew;
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        using var dst = new FileStream(destinationPath, mode, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough);
        src.CopyTo(dst);
        dst.Flush();
    }

    private static async Task AppendLineDurableAsync(string path, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        await using var fs = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await fs.WriteAsync(bytes);
        await fs.FlushAsync();
    }

    private static void AppendLineDurableSync(string path, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
        using var fs = new FileStream(
            path,
            FileMode.Append,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            FileOptions.WriteThrough);
        fs.Write(bytes);
        fs.Flush();
    }

    public static async Task<string> ComputeFileSha256HexAsync(string path)
    {
        await using FileStream fs = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(fs);
        return Convert.ToHexStringLower(hash);
    }

    public static string ComputeFileSha256HexSync(string path)
    {
        using FileStream fs = File.OpenRead(path);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexStringLower(hash);
    }

    private static string CanonicalizeLegacyOrCurrentSpeaker(string? rawSpeaker)
    {
        try
        {
            return CanonicalizeSpeakerId(rawSpeaker);
        }
        catch
        {
            return string.IsNullOrWhiteSpace(rawSpeaker) ? "owner" : rawSpeaker.Trim().ToLowerInvariant();
        }
    }

    private sealed record RawManifestLine(int LineNumber, int ByteOffset, byte[] RawBytes);

    /// <summary>
    /// Reads manifest.jsonl byte-safely without ever silently overwriting it.
    /// - Preserves original bytes in _recovery/manifest_backup_*.jsonl before any recovery decision.
    /// - Isolates corrupt bytes in _recovery/manifest_corrupt_tail_*.bin or _recovery/manifest_corrupt_mid_*.bin.
    /// - Trailing corruption: recovers valid preceding entries in memory and reports HasTrailingCorruption=true.
    /// - Mid-file corruption: throws <see cref="ManifestCorruptionException"/> (fail closed).
    /// </summary>
    private static (Dictionary<RecordingIdentityKey, RecordingManifestEntry> Map, ManifestLoadReport Report)
        LoadAcceptedManifestWithRecovery(string path, string recoveryDir, string outputRoot, bool verifyFileHealth)
    {
        var map = new Dictionary<RecordingIdentityKey, RecordingManifestEntry>();
        var diagnostics = new List<string>();
        int duplicates = 0;

        if (!File.Exists(path))
        {
            var emptyReport = new ManifestLoadReport(
                IsHealthy: true,
                ValidRecordsLoaded: 0,
                DuplicateRecordsLoaded: 0,
                HasTrailingCorruption: false,
                HasMidFileCorruption: false,
                BackupPath: string.Empty,
                QuarantinePath: string.Empty,
                Diagnostics: [],
                FileHealthIssues: []);
            return (map, emptyReport);
        }

        byte[] rawFileBytes = File.ReadAllBytes(path);
        List<RawManifestLine> lines = SplitRawLines(rawFileBytes);
        var nonEmptyLines = lines.Where(l => Encoding.UTF8.GetString(l.RawBytes).Trim().Length > 0).ToList();

        bool hasTrailingCorruption = false;
        bool hasMidFileCorruption = false;
        var corruptRawChunks = new List<byte[]>();

        for (int i = 0; i < nonEmptyLines.Count; i++)
        {
            RawManifestLine line = nonEmptyLines[i];
            string text = Encoding.UTF8.GetString(line.RawBytes).Trim().TrimStart('\uFEFF');
            bool isLastNonEmpty = i == nonEmptyLines.Count - 1;

            RecordingManifestEntry? entry = null;
            string? parseError = null;
            try
            {
                entry = JsonSerializer.Deserialize<RecordingManifestEntry>(text, CorpusLoader.JsonOptions);
                if (entry is null || string.IsNullOrWhiteSpace(entry.UtteranceId) || string.IsNullOrWhiteSpace(entry.WavRelativePath))
                {
                    parseError = "Missing required fields (utterance_id / wav_relative_path).";
                }
            }
            catch (Exception ex)
            {
                parseError = ex.Message;
            }

            if (parseError is not null)
            {
                corruptRawChunks.Add(line.RawBytes);
                if (isLastNonEmpty && !hasMidFileCorruption)
                {
                    hasTrailingCorruption = true;
                    diagnostics.Add($"Trailing malformed manifest record at line {line.LineNumber} (byte offset {line.ByteOffset}): {parseError}");
                }
                else
                {
                    hasMidFileCorruption = true;
                    diagnostics.Add($"Mid-file corrupt manifest record at line {line.LineNumber} (byte offset {line.ByteOffset}): {parseError}");
                }
                continue;
            }

            string canonicalSpk = CanonicalizeLegacyOrCurrentSpeaker(entry!.SpeakerId);
            var key = new RecordingIdentityKey(canonicalSpk, CanonicalizeUtteranceId(entry.UtteranceId));
            if (map.ContainsKey(key))
            {
                duplicates++;
            }
            map[key] = entry;
        }

        string backupPath = string.Empty;
        string quarantinePath = string.Empty;
        if (hasTrailingCorruption || hasMidFileCorruption)
        {
            Directory.CreateDirectory(recoveryDir);
            string stamp = $"{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid().ToString("N")[..8]}";
            backupPath = Path.Combine(recoveryDir, $"manifest_backup_{stamp}.jsonl");
            WriteBytesDurableSync(backupPath, rawFileBytes);

            string tag = hasMidFileCorruption ? "mid" : "tail";
            quarantinePath = Path.Combine(recoveryDir, $"manifest_corrupt_{tag}_{stamp}.bin");
            byte[] combinedCorrupt = CombineByteArrays(corruptRawChunks);
            WriteBytesDurableSync(quarantinePath, combinedCorrupt);

            diagnostics.Add($"Original manifest preserved unchanged at '{backupPath}'. Corrupt bytes quarantined at '{quarantinePath}'.");
        }

        IReadOnlyList<ManifestFileHealthIssue> healthIssues = hasMidFileCorruption
            ? []
            : ValidateEntriesHealth(map, outputRoot, verifyFileHealth);

        if (healthIssues.Count > 0)
        {
            diagnostics.Add($"File health check found {healthIssues.Count} issue(s): {string.Join("; ", healthIssues.Take(5).Select(h => $"{h.Key}:{h.IssueKind}"))}");
        }

        bool isHealthy = !hasTrailingCorruption && !hasMidFileCorruption && healthIssues.Count == 0;
        var report = new ManifestLoadReport(
            IsHealthy: isHealthy,
            ValidRecordsLoaded: map.Count,
            DuplicateRecordsLoaded: duplicates,
            HasTrailingCorruption: hasTrailingCorruption,
            HasMidFileCorruption: hasMidFileCorruption,
            BackupPath: backupPath,
            QuarantinePath: quarantinePath,
            Diagnostics: diagnostics,
            FileHealthIssues: healthIssues);

        if (hasMidFileCorruption)
        {
            throw new ManifestCorruptionException(
                $"Manifest corruption detected in middle of '{path}'. Original file backed up to '{backupPath}' and corrupt bytes quarantined at '{quarantinePath}'. Fail-closed: manual review required.",
                report);
        }

        return (map, report);
    }

    private static List<RawManifestLine> SplitRawLines(byte[] bytes)
    {
        var result = new List<RawManifestLine>();
        int start = 0;
        int lineNo = 1;

        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                int len = i - start;
                if (len > 0 && bytes[start + len - 1] == (byte)'\r')
                {
                    len--;
                }
                byte[] slice = new byte[len];
                Buffer.BlockCopy(bytes, start, slice, 0, len);
                result.Add(new RawManifestLine(lineNo, start, slice));
                lineNo++;
                start = i + 1;
            }
        }

        if (start < bytes.Length)
        {
            int len = bytes.Length - start;
            if (len > 0 && bytes[start + len - 1] == (byte)'\r')
            {
                len--;
            }
            byte[] slice = new byte[len];
            Buffer.BlockCopy(bytes, start, slice, 0, len);
            result.Add(new RawManifestLine(lineNo, start, slice));
        }

        return result;
    }

    private static byte[] CombineByteArrays(List<byte[]> chunks)
    {
        using var ms = new MemoryStream();
        for (int i = 0; i < chunks.Count; i++)
        {
            if (i > 0) ms.WriteByte((byte)'\n');
            ms.Write(chunks[i], 0, chunks[i].Length);
        }
        return ms.ToArray();
    }

    private static void WriteBytesDurableSync(string path, byte[] bytes)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
        fs.Write(bytes);
        fs.Flush();
    }

    private static List<AttemptHistoryEntry> LoadAttempts(string path)
    {
        var list = new List<AttemptHistoryEntry>();
        if (!File.Exists(path)) return list;

        foreach (string line in File.ReadLines(path))
        {
            string trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            try
            {
                AttemptHistoryEntry? entry = JsonSerializer.Deserialize<AttemptHistoryEntry>(trimmed, CorpusLoader.JsonOptions);
                if (entry is not null) list.Add(entry);
            }
            catch
            {
                // Preserve readability if a partial line exists.
            }
        }
        return list;
    }

    public static string ResolveExperimentDirectory()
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

        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "Orbit.P005.Recorder.csproj")) &&
                File.Exists(Path.Combine(dir, "prompts", "corpus_200.jsonl")))
            {
                return dir;
            }
            dir = Path.GetDirectoryName(dir);
        }

        return cwd;
    }
}
