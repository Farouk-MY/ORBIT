using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Orbit.P005.Recorder;

public sealed record PromptItem
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("language")]
    public required string Language { get; init; }

    [JsonPropertyName("environment")]
    public required string Environment { get; init; }

    [JsonPropertyName("category")]
    public required string Category { get; init; }

    [JsonPropertyName("wake_mode")]
    public required string WakeMode { get; init; }

    [JsonPropertyName("risk_class")]
    public required string RiskClass { get; init; }

    [JsonPropertyName("text")]
    public required string Text { get; init; }

    [JsonPropertyName("pronunciation_hint")]
    public string PronunciationHint { get; init; } = string.Empty;

    [JsonPropertyName("expected_intent")]
    public required string ExpectedIntent { get; init; }

    [JsonPropertyName("expected_entities")]
    public required Dictionary<string, string> ExpectedEntities { get; init; }
}

public sealed record AudioStageTimestamps
{
    [JsonPropertyName("capture_started_qpc")]
    public required long CaptureStartedQpc { get; init; }

    [JsonPropertyName("first_callback_qpc")]
    public required long FirstCallbackQpc { get; init; }

    [JsonPropertyName("capture_stopped_qpc")]
    public required long CaptureStoppedQpc { get; init; }

    [JsonPropertyName("wav_finalized_qpc")]
    public required long WavFinalizedQpc { get; init; }

    [JsonPropertyName("first_callback_latency_ms")]
    public required double FirstCallbackLatencyMs { get; init; }

    [JsonPropertyName("finalize_latency_ms")]
    public required double FinalizeLatencyMs { get; init; }

    [JsonPropertyName("max_callback_interval_ms")]
    public required double MaxCallbackIntervalMs { get; init; }

    [JsonPropertyName("dropped_chunks")]
    public required int DroppedChunks { get; init; }
}

public sealed record RecordingManifestEntry
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("recorded_at_utc")]
    public required string RecordedAtUtc { get; init; }

    [JsonPropertyName("utterance_id")]
    public required string UtteranceId { get; init; }

    [JsonPropertyName("speaker_id")]
    public required string SpeakerId { get; init; }

    [JsonPropertyName("language")]
    public required string Language { get; init; }

    [JsonPropertyName("environment")]
    public required string Environment { get; init; }

    [JsonPropertyName("category")]
    public required string Category { get; init; }

    [JsonPropertyName("wake_mode")]
    public required string WakeMode { get; init; }

    [JsonPropertyName("risk_class")]
    public required string RiskClass { get; init; }

    [JsonPropertyName("prompt_text")]
    public required string PromptText { get; init; }

    [JsonPropertyName("expected_intent")]
    public required string ExpectedIntent { get; init; }

    [JsonPropertyName("expected_entities")]
    public required Dictionary<string, string> ExpectedEntities { get; init; }

    [JsonPropertyName("wav_relative_path")]
    public required string WavRelativePath { get; init; }

    [JsonPropertyName("wav_sha256")]
    public required string WavSha256 { get; init; }

    [JsonPropertyName("sample_rate_hz")]
    public required int SampleRateHz { get; init; }

    [JsonPropertyName("channels")]
    public required int Channels { get; init; }

    [JsonPropertyName("bits_per_sample")]
    public required int BitsPerSample { get; init; }

    [JsonPropertyName("duration_ms")]
    public required double DurationMs { get; init; }

    [JsonPropertyName("preroll_included_ms")]
    public required double PrerollIncludedMs { get; init; }

    [JsonPropertyName("peak_dbfs")]
    public required double PeakDbfs { get; init; }

    [JsonPropertyName("rms_dbfs")]
    public required double RmsDbfs { get; init; }

    [JsonPropertyName("dc_offset")]
    public required double DcOffset { get; init; }

    [JsonPropertyName("clipped_samples")]
    public required int ClippedSamples { get; init; }

    [JsonPropertyName("device_friendly_name")]
    public required string DeviceFriendlyName { get; init; }

    [JsonPropertyName("is_bluetooth_warning")]
    public required bool IsBluetoothWarning { get; init; }

    [JsonPropertyName("quality_warnings")]
    public required List<string> QualityWarnings { get; init; }

    [JsonPropertyName("timestamps")]
    public required AudioStageTimestamps Timestamps { get; init; }
}

public sealed record CorpusValidationReport(
    bool IsValid,
    int TotalCount,
    Dictionary<string, int> ByLanguage,
    Dictionary<string, int> ByEnvironment,
    Dictionary<string, int> ByCategory,
    List<string> Errors);

public static partial class CorpusLoader
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false
    };

    private static readonly HashSet<string> AllowedLanguages = new(StringComparer.Ordinal)
    {
        "ar-TN", "mix-TN-FR-EN", "fr-FR", "en-US", "ar-MSA"
    };

    private static readonly HashSet<string> AllowedEnvironments = new(StringComparer.Ordinal)
    {
        "quiet", "noisy"
    };

    private static readonly HashSet<string> AllowedCategories = new(StringComparer.Ordinal)
    {
        "single_breath_wake",
        "files_and_changesets",
        "pdf_and_excel",
        "dev_and_git",
        "browser_research",
        "email_draft_r3_guard",
        "multi_agent_routing",
        "interruptions_and_stop"
    };

    private static readonly HashSet<string> AllowedWakeModes = new(StringComparer.Ordinal)
    {
        "wake_single_breath",
        "post_wake",
        "in_session_interruption"
    };

    private static readonly HashSet<string> AllowedRiskClasses = new(StringComparer.Ordinal)
    {
        "R0", "R1", "R2", "R3_must_not_voice_approve"
    };

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@([A-Za-z0-9.-]+)", RegexOptions.CultureInvariant)]
    private static partial Regex EmailDomainRegex();

    [GeneratedRegex(@"(sk-[A-Za-z0-9]{10,}|AIza[0-9A-Za-z\-_]{15,}|ghp_[A-Za-z0-9]{15,}|Bearer\s+[A-Za-z0-9\-._~+/]+=*)", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPatternRegex();

    public static List<PromptItem> LoadPrompts(string path)
    {
        var items = new List<PromptItem>();
        int lineNo = 0;
        foreach (string rawLine in File.ReadLines(path))
        {
            lineNo++;
            string trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                continue;
            }

            PromptItem? item = JsonSerializer.Deserialize<PromptItem>(trimmed, JsonOptions);
            if (item is null)
            {
                throw new InvalidDataException($"Null prompt entry at line {lineNo}.");
            }
            items.Add(item);
        }

        return items;
    }

    public static CorpusValidationReport ValidateCorpus(IReadOnlyList<PromptItem> items)
    {
        var errors = new List<string>();
        var byLang = new Dictionary<string, int>(StringComparer.Ordinal);
        var byEnv = new Dictionary<string, int>(StringComparer.Ordinal);
        var byCat = new Dictionary<string, int>(StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        if (items.Count != 200)
        {
            errors.Add($"Expected exactly 200 utterances, found {items.Count}.");
        }

        for (int i = 0; i < items.Count; i++)
        {
            PromptItem p = items[i];
            string expectedId = $"U{(i + 1):D3}";
            if (p.SchemaVersion != 1)
            {
                errors.Add($"{p.Id}: unsupported schema_version {p.SchemaVersion}.");
            }

            if (!string.Equals(p.Id, expectedId, StringComparison.Ordinal))
            {
                errors.Add($"Index {i}: expected ID {expectedId}, found {p.Id}.");
            }

            if (!seenIds.Add(p.Id))
            {
                errors.Add($"Duplicate ID {p.Id}.");
            }

            if (!AllowedLanguages.Contains(p.Language))
            {
                errors.Add($"{p.Id}: invalid language '{p.Language}'.");
            }

            if (!AllowedEnvironments.Contains(p.Environment))
            {
                errors.Add($"{p.Id}: invalid environment '{p.Environment}'.");
            }

            if (!AllowedCategories.Contains(p.Category))
            {
                errors.Add($"{p.Id}: invalid category '{p.Category}'.");
            }

            if (!AllowedWakeModes.Contains(p.WakeMode))
            {
                errors.Add($"{p.Id}: invalid wake_mode '{p.WakeMode}'.");
            }

            if (!AllowedRiskClasses.Contains(p.RiskClass))
            {
                errors.Add($"{p.Id}: invalid risk_class '{p.RiskClass}'.");
            }

            if (string.IsNullOrWhiteSpace(p.Text))
            {
                errors.Add($"{p.Id}: empty text.");
            }

            if (string.IsNullOrWhiteSpace(p.ExpectedIntent))
            {
                errors.Add($"{p.Id}: empty expected_intent.");
            }

            if (p.ExpectedEntities is null || p.ExpectedEntities.Count == 0)
            {
                errors.Add($"{p.Id}: expected_entities must contain at least 1 verifiable entity/tag.");
            }

            CheckSyntheticSafety(p.Id, p.Text, errors);
            if (p.ExpectedEntities is not null)
            {
                foreach ((string key, string val) in p.ExpectedEntities)
                {
                    CheckSyntheticSafety($"{p.Id}.entity[{key}]", val, errors);
                }
            }

            byLang[p.Language] = byLang.GetValueOrDefault(p.Language) + 1;
            byEnv[p.Environment] = byEnv.GetValueOrDefault(p.Environment) + 1;
            byCat[p.Category] = byCat.GetValueOrDefault(p.Category) + 1;
        }

        if (byLang.GetValueOrDefault("ar-TN") != 50)
            errors.Add($"Expected 50 ar-TN prompts, found {byLang.GetValueOrDefault("ar-TN")}.");
        if (byLang.GetValueOrDefault("mix-TN-FR-EN") != 50)
            errors.Add($"Expected 50 mix-TN-FR-EN prompts, found {byLang.GetValueOrDefault("mix-TN-FR-EN")}.");
        if (byLang.GetValueOrDefault("fr-FR") != 40)
            errors.Add($"Expected 40 fr-FR prompts, found {byLang.GetValueOrDefault("fr-FR")}.");
        if (byLang.GetValueOrDefault("en-US") != 40)
            errors.Add($"Expected 40 en-US prompts, found {byLang.GetValueOrDefault("en-US")}.");
        if (byLang.GetValueOrDefault("ar-MSA") != 20)
            errors.Add($"Expected 20 ar-MSA prompts, found {byLang.GetValueOrDefault("ar-MSA")}.");

        if (byEnv.GetValueOrDefault("quiet") != 120)
            errors.Add($"Expected 120 quiet prompts, found {byEnv.GetValueOrDefault("quiet")}.");
        if (byEnv.GetValueOrDefault("noisy") != 80)
            errors.Add($"Expected 80 noisy prompts, found {byEnv.GetValueOrDefault("noisy")}.");

        return new CorpusValidationReport(errors.Count == 0, items.Count, byLang, byEnv, byCat, errors);
    }

    private static void CheckSyntheticSafety(string context, string text, List<string> errors)
    {
        if (SecretPatternRegex().IsMatch(text))
        {
            errors.Add($"{context}: contains secret-like token pattern.");
        }

        foreach (Match m in EmailDomainRegex().Matches(text))
        {
            string domain = m.Groups[1].Value.TrimEnd('.', ',', ';');
            if (!domain.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add($"{context}: email domain '{domain}' must use RFC 2606 '.invalid' synthetic domain.");
            }
        }
    }
}
