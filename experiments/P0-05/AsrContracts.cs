using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Orbit.P005.Recorder;

public sealed record AsrRequest(
    string WavPath,
    string Language = "ar",
    bool Translate = false,
    int Threads = 0,
    int BeamSize = 1,
    bool UseVadFilter = false);

public sealed record AsrSegment(
    double StartSeconds,
    double EndSeconds,
    string Text);

public sealed record AsrResult
{
    [JsonPropertyName("model_id")]
    public required string ModelId { get; init; }

    [JsonPropertyName("backend")]
    public required string Backend { get; init; }

    [JsonPropertyName("device")]
    public string Device { get; init; } = "cpu";

    [JsonPropertyName("raw_text")]
    public required string RawText { get; init; }

    [JsonPropertyName("normalized_text")]
    public required string NormalizedText { get; init; }

    [JsonPropertyName("detected_language")]
    public string DetectedLanguage { get; init; } = string.Empty;

    [JsonPropertyName("requested_language")]
    public string RequestedLanguage { get; init; } = string.Empty;

    [JsonPropertyName("audio_duration_ms")]
    public double AudioDurationMs { get; init; }

    [JsonPropertyName("load_time_ms")]
    public double LoadTimeMs { get; init; }

    [JsonPropertyName("inference_time_ms")]
    public double InferenceTimeMs { get; init; }

    [JsonPropertyName("real_time_factor")]
    public double RealTimeFactor { get; init; }

    [JsonPropertyName("segments")]
    public List<AsrSegment> Segments { get; init; } = [];
}

/// <summary>
/// Transcription-only interface. Implementations NEVER authorize or execute desktop actions.
/// </summary>
public interface IAsrEngine : IAsyncDisposable
{
    AsrModelDescriptor Descriptor { get; }
    bool IsLoaded { get; }
    double LastLoadTimeMs { get; }
    Task LoadAsync(CancellationToken cancellationToken);
    Task<AsrResult> TranscribeAsync(AsrRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Deterministic normalization aligned with the Tunisian Whisper model card:
/// - Strips Arabic diacritics / tatweel
/// - أ / إ / آ / ٱ -> ا
/// - ى -> ي
/// - ة -> ه
/// - Arabic-Indic digits -> ASCII digits
/// - Lowercases Latin text
/// - Strips punctuation (keeps word characters and spaces)
/// - Attaches standalone «و» to the next word ("و و" -> "وو")
/// Always applied identically to BOTH reference and hypothesis; raw text is ALWAYS preserved separately.
/// </summary>
public static partial class AsrTextNormalizer
{
    [GeneratedRegex(@"[\u064B-\u065F\u0670\u0640]", RegexOptions.CultureInvariant)]
    private static partial Regex ArabicDiacriticsRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}\s]", RegexOptions.CultureInvariant)]
    private static partial Regex PunctuationRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"(^|\s)و\s+", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneWawRegex();

    public static string NormalizeForEvaluation(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;

        string s = input.Normalize(NormalizationForm.FormC);
        s = ArabicDiacriticsRegex().Replace(s, string.Empty);

        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            sb.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ة' => 'ه',
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                _ => char.ToLowerInvariant(c)
            });
        }

        string cleaned = PunctuationRegex().Replace(sb.ToString(), " ");
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        cleaned = StandaloneWawRegex().Replace(cleaned, "$1و");
        return MultiSpaceRegex().Replace(cleaned, " ").Trim();
    }

    public static string[] SplitWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        string clean = PunctuationRegex().Replace(text, " ");
        return MultiSpaceRegex().Replace(clean, " ").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public static int LevenshteinDistance<T>(IReadOnlyList<T> a, IReadOnlyList<T> b)
        where T : IEquatable<T>
    {
        int n = a.Count;
        int m = b.Count;
        if (n == 0) return m;
        if (m == 0) return n;

        int[] prev = new int[m + 1];
        int[] curr = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;

        for (int i = 1; i <= n; i++)
        {
            curr[0] = i;
            T ai = a[i - 1];
            for (int j = 1; j <= m; j++)
            {
                int cost = ai.Equals(b[j - 1]) ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }

    public static (int Edits, int RefCount, double Rate) ComputeWordError(string reference, string hypothesis)
    {
        string[] r = SplitWords(reference);
        string[] h = SplitWords(hypothesis);
        int edits = LevenshteinDistance(r, h);
        double wer = r.Length > 0 ? (double)edits / r.Length : (h.Length > 0 ? 1.0 : 0.0);
        return (edits, r.Length, wer);
    }

    public static (int Edits, int RefCount, double Rate) ComputeCharError(string reference, string hypothesis)
    {
        char[] r = MultiSpaceRegex().Replace(reference.Trim(), " ").ToCharArray();
        char[] h = MultiSpaceRegex().Replace(hypothesis.Trim(), " ").ToCharArray();
        int edits = LevenshteinDistance(r, h);
        double cer = r.Length > 0 ? (double)edits / r.Length : (h.Length > 0 ? 1.0 : 0.0);
        return (edits, r.Length, cer);
    }
}
