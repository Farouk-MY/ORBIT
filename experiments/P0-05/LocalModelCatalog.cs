using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.P005.Recorder;

public enum AsrBackendKind
{
    WhisperNetGgmlCpu = 0,
    FasterWhisperCt2Cpu = 1,
    TransformersSourceOnly = 2,
    WhisperNetSileroVadCpu = 3
}

public sealed record AsrModelDescriptor
{
    [JsonPropertyName("model_id")]
    public required string ModelId { get; init; }

    [JsonPropertyName("display_name")]
    public required string DisplayName { get; init; }

    [JsonPropertyName("relative_path")]
    public required string RelativePath { get; init; }

    [JsonPropertyName("format")]
    public required string Format { get; init; }

    [JsonPropertyName("backend")]
    public required string Backend { get; init; }

    [JsonPropertyName("language_hints")]
    public required string[] LanguageHints { get; init; }

    [JsonPropertyName("default_language")]
    public required string DefaultLanguage { get; init; }

    [JsonPropertyName("license")]
    public required string License { get; init; }

    [JsonPropertyName("source_repo")]
    public required string SourceRepo { get; init; }

    [JsonPropertyName("pinned_revision")]
    public required string PinnedRevision { get; init; }

    [JsonPropertyName("expected_sha256")]
    public string ExpectedSha256 { get; init; } = string.Empty;

    [JsonPropertyName("expected_size_bytes")]
    public long ExpectedSizeBytes { get; init; }

    [JsonPropertyName("cpu_supported")]
    public bool CpuSupported { get; init; } = true;

    [JsonPropertyName("gpu_optional")]
    public bool GpuOptional { get; init; }

    [JsonPropertyName("is_vad_model")]
    public bool IsVadModel { get; init; }

    [JsonPropertyName("is_derived")]
    public bool IsDerived { get; init; }

    [JsonPropertyName("key_file_relative_path")]
    public string KeyFileRelativePath { get; init; } = string.Empty;
}

public sealed record ModelValidationResult(
    AsrModelDescriptor Descriptor,
    string ResolvedPath,
    string ResolvedKeyFilePath,
    bool Exists,
    long ActualSizeBytes,
    string ActualSha256,
    bool SizeMatches,
    bool HashMatches,
    bool IsAvailableForLoad,
    string StatusMessage);

/// <summary>
/// Local-only model catalog resolving strictly under %LOCALAPPDATA%\ORBIT\ModelStaging\.
/// Never hard-codes user-specific paths and never downloads model weights.
/// </summary>
public static class LocalModelCatalog
{
    public const string SileroVadModelId = "silero-vad-v6.2.0";
    public const string SileroVadExpectedSha256 = "2AA269B785EEB53A82983A20501DDF7C1D9C48E33AB63A41391AC6C9F7FB6987";

    public const string TurboModelId = "whisper-large-v3-turbo-q5_0";
    public const string TurboExpectedSha256 = "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2";
    public const long TurboExpectedSizeBytes = 574041195L;

    public const string TunisianFp32SourceId = "whisper-small-tunisian-derja-fp32-source";
    public const string TunisianFp32WeightsSha256 = "DA0D043D70520F82543E3377DC5DCC22F5FBFED65A76D1111F89249058184C93";
    public const long TunisianFp32WeightsSizeBytes = 966995080L;

    public const string TunisianCt2ModelId = "whisper-small-tunisian-derja-ct2-int8";
    public const string TunisianCt2WeightsSha256 = "4DBABFAD81D98D0200FF51D660F9C9A5F5505C5E465019938AAE2E89E88433AA";
    public const long TunisianCt2WeightsSizeBytes = 244612629L;

    public const string TunisianDerivedGgmlF16Id = "whisper-small-tunisian-derja-ggml-f16";

    public static string GetModelStagingRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ORBIT",
            "ModelStaging");

    public static string GetDerivedModelsRoot() =>
        Path.Combine(GetModelStagingRoot(), "Derived");

    public static string GetToolsRoot() =>
        Path.Combine(GetModelStagingRoot(), "Tools");

    public static string GetCt2PythonExe() =>
        Path.Combine(GetToolsRoot(), "venv_ct2", "Scripts", "python.exe");

    public static IReadOnlyList<AsrModelDescriptor> GetDefaultDescriptors() =>
    [
        new AsrModelDescriptor
        {
            ModelId = SileroVadModelId,
            DisplayName = "Silero VAD v6.2.0 (GGML)",
            RelativePath = "ggml-silero-v6.2.0.bin",
            KeyFileRelativePath = "ggml-silero-v6.2.0.bin",
            Format = "GGML",
            Backend = nameof(AsrBackendKind.WhisperNetSileroVadCpu),
            LanguageHints = ["language-agnostic"],
            DefaultLanguage = "auto",
            License = "MIT",
            SourceRepo = "ggml-org/whisper.cpp (silero-vad)",
            PinnedRevision = "v6.2.0",
            ExpectedSha256 = SileroVadExpectedSha256,
            ExpectedSizeBytes = 885098L,
            CpuSupported = true,
            GpuOptional = false,
            IsVadModel = true
        },
        new AsrModelDescriptor
        {
            ModelId = TunisianFp32SourceId,
            DisplayName = "Tunisian Derja Whisper Small (Transformers FP32 source)",
            RelativePath = "whisper-small-tunisian-derja",
            KeyFileRelativePath = "whisper-small-tunisian-derja/model.safetensors",
            Format = "Transformers/safetensors FP32",
            Backend = nameof(AsrBackendKind.TransformersSourceOnly),
            LanguageHints = ["ar", "aeb", "fr", "en"],
            DefaultLanguage = "ar",
            License = "Apache-2.0",
            SourceRepo = "TheBiggyBang/whisper-small-tunisian-derja",
            PinnedRevision = "7adf288a170c41f0778f6bb17d6dd8170a4586e7",
            ExpectedSha256 = TunisianFp32WeightsSha256,
            ExpectedSizeBytes = TunisianFp32WeightsSizeBytes,
            CpuSupported = true,
            GpuOptional = true
        },
        new AsrModelDescriptor
        {
            ModelId = TunisianDerivedGgmlF16Id,
            DisplayName = "Tunisian Derja Whisper Small (Derived GGML F16)",
            RelativePath = "Derived/whisper-small-tunisian-derja-f16/ggml-model.bin",
            KeyFileRelativePath = "Derived/whisper-small-tunisian-derja-f16/ggml-model.bin",
            Format = "GGML F16 (derived from local FP32)",
            Backend = nameof(AsrBackendKind.WhisperNetGgmlCpu),
            LanguageHints = ["ar", "aeb", "fr", "en"],
            DefaultLanguage = "ar",
            License = "Apache-2.0",
            SourceRepo = "Derived locally from TheBiggyBang/whisper-small-tunisian-derja",
            PinnedRevision = "7adf288a170c41f0778f6bb17d6dd8170a4586e7",
            ExpectedSha256 = string.Empty,
            ExpectedSizeBytes = 0,
            CpuSupported = true,
            GpuOptional = false,
            IsDerived = true
        },
        new AsrModelDescriptor
        {
            ModelId = TunisianCt2ModelId,
            DisplayName = "Tunisian Derja Whisper Small (CTranslate2 INT8)",
            RelativePath = "whisper-small-tunisian-derja-ct2",
            KeyFileRelativePath = "whisper-small-tunisian-derja-ct2/model.bin",
            Format = "CTranslate2 INT8_FLOAT16 (CPU int8 compute)",
            Backend = nameof(AsrBackendKind.FasterWhisperCt2Cpu),
            LanguageHints = ["ar", "aeb", "fr", "en"],
            DefaultLanguage = "ar",
            License = "Apache-2.0",
            SourceRepo = "TheBiggyBang/whisper-small-tunisian-derja-ct2",
            PinnedRevision = "4ea515fe3223e66f4a771b0c7059995e74eb5bfb",
            ExpectedSha256 = TunisianCt2WeightsSha256,
            ExpectedSizeBytes = TunisianCt2WeightsSizeBytes,
            CpuSupported = true,
            GpuOptional = true
        },
        new AsrModelDescriptor
        {
            ModelId = TurboModelId,
            DisplayName = "Whisper Large-v3-Turbo (GGML Q5_0)",
            RelativePath = "whisper-large-v3-turbo-q5_0/ggml-large-v3-turbo-q5_0.bin",
            KeyFileRelativePath = "whisper-large-v3-turbo-q5_0/ggml-large-v3-turbo-q5_0.bin",
            Format = "GGML Q5_0",
            Backend = nameof(AsrBackendKind.WhisperNetGgmlCpu),
            LanguageHints = ["auto", "ar", "fr", "en"],
            DefaultLanguage = "auto",
            License = "MIT",
            SourceRepo = "ggerganov/whisper.cpp",
            PinnedRevision = "5359861c739e955e79d9a303bcbc70fb988958b1",
            ExpectedSha256 = TurboExpectedSha256,
            ExpectedSizeBytes = TurboExpectedSizeBytes,
            CpuSupported = true,
            GpuOptional = false
        }
    ];

    public static ModelValidationResult Validate(AsrModelDescriptor descriptor, string? stagingRoot = null)
    {
        string root = stagingRoot ?? GetModelStagingRoot();
        string fullPath = Path.GetFullPath(Path.Combine(root, descriptor.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        string keyRel = string.IsNullOrEmpty(descriptor.KeyFileRelativePath) ? descriptor.RelativePath : descriptor.KeyFileRelativePath;
        string keyFull = Path.GetFullPath(Path.Combine(root, keyRel.Replace('/', Path.DirectorySeparatorChar)));

        if (!File.Exists(keyFull))
        {
            return new ModelValidationResult(
                descriptor, fullPath, keyFull,
                Exists: false, ActualSizeBytes: 0, ActualSha256: string.Empty,
                SizeMatches: false, HashMatches: false, IsAvailableForLoad: false,
                StatusMessage: $"MISSING local model file: '{keyFull}'. Runtime downloads are disabled.");
        }

        var fi = new FileInfo(keyFull);
        long actualSize = fi.Length;
        string actualSha = ComputeSha256Upper(keyFull);

        bool sizeOk = descriptor.ExpectedSizeBytes <= 0 || actualSize == descriptor.ExpectedSizeBytes;
        bool hashOk = string.IsNullOrEmpty(descriptor.ExpectedSha256)
            || string.Equals(actualSha, descriptor.ExpectedSha256, StringComparison.OrdinalIgnoreCase);

        bool ok = sizeOk && hashOk;
        string msg = ok
            ? $"VERIFIED ({actualSize:N0} bytes, SHA-256={actualSha[..12]}...)"
            : $"INTEGRITY MISMATCH (sizeOk={sizeOk} actual={actualSize} exp={descriptor.ExpectedSizeBytes}; hashOk={hashOk})";

        return new ModelValidationResult(
            descriptor, fullPath, keyFull,
            Exists: true, ActualSizeBytes: actualSize, ActualSha256: actualSha,
            SizeMatches: sizeOk, HashMatches: hashOk, IsAvailableForLoad: ok,
            StatusMessage: msg);
    }

    public static AsrModelDescriptor GetById(string modelId) =>
        GetDefaultDescriptors().FirstOrDefault(d => string.Equals(d.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? throw new KeyNotFoundException($"Unknown model ID '{modelId}' in LocalModelCatalog.");

    public static bool VerifyGgmlMagic(string filePath, out uint magic, out string detail)
    {
        magic = 0;
        if (!File.Exists(filePath))
        {
            detail = "File missing.";
            return false;
        }
        byte[] head = new byte[4];
        using (FileStream fs = File.OpenRead(filePath))
        {
            if (fs.Read(head, 0, 4) < 4)
            {
                detail = "File shorter than 4 bytes.";
                return false;
            }
        }
        magic = BitConverter.ToUInt32(head, 0);
        // 0x67676d6c = "lmgg" little-endian ("ggml")
        bool ok = magic == 0x67676d6c;
        detail = ok ? "Valid GGML magic (0x67676d6c)" : $"Unexpected magic 0x{magic:X8} (expected 0x67676d6c)";
        return ok;
    }

    public static void WriteCatalogSnapshot(string outputJsonPath, IReadOnlyList<ModelValidationResult> results)
    {
        var payload = new
        {
            schema_version = 1,
            generated_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            model_staging_env = "%LOCALAPPDATA%\\ORBIT\\ModelStaging",
            runtime_downloads_allowed = false,
            models = results.Select(r => new
            {
                model_id = r.Descriptor.ModelId,
                display_name = r.Descriptor.DisplayName,
                relative_path = r.Descriptor.RelativePath,
                format = r.Descriptor.Format,
                backend = r.Descriptor.Backend,
                language_hints = r.Descriptor.LanguageHints,
                default_language = r.Descriptor.DefaultLanguage,
                license = r.Descriptor.License,
                source_repo = r.Descriptor.SourceRepo,
                pinned_revision = r.Descriptor.PinnedRevision,
                expected_sha256 = r.Descriptor.ExpectedSha256,
                actual_sha256 = r.ActualSha256,
                expected_size_bytes = r.Descriptor.ExpectedSizeBytes,
                actual_size_bytes = r.ActualSizeBytes,
                cpu_supported = r.Descriptor.CpuSupported,
                gpu_optional = r.Descriptor.GpuOptional,
                is_derived = r.Descriptor.IsDerived,
                is_vad_model = r.Descriptor.IsVadModel,
                available_for_load = r.IsAvailableForLoad,
                status = r.StatusMessage
            })
        };
        string? dir = Path.GetDirectoryName(outputJsonPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outputJsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string ComputeSha256Upper(string path)
    {
        using FileStream fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
