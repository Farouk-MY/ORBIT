using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.P006.Wpf;

public enum VoiceTrackKind
{
    None,
    User,
    Orbit
}

public readonly record struct VoiceSample(double Level, double B0, double B1, double B2, double B3, double B4, double B5, double B6)
{
    public static VoiceSample Zero => new(0, 0, 0, 0, 0, 0, 0, 0);

    public double GetBand(int index) => index switch
    {
        0 => B0,
        1 => B1,
        2 => B2,
        3 => B3,
        4 => B4,
        5 => B5,
        6 => B6,
        _ => 0.0
    };
}

public interface IVoiceSignal
{
    VoiceSample Sample(VoiceTrackKind track, double timeSeconds);
}

public sealed class EnvelopeDocument
{
    [JsonPropertyName("fps")]
    public int Fps { get; set; } = 60;

    [JsonPropertyName("duration_sec")]
    public double DurationSec { get; set; } = 16.0;

    [JsonPropertyName("tracks")]
    public Dictionary<string, List<EnvelopeFrameDto>> Tracks { get; set; } = [];
}

public sealed class EnvelopeFrameDto
{
    [JsonPropertyName("level")]
    public double Level { get; set; }

    [JsonPropertyName("bands")]
    public double[] Bands { get; set; } = [];
}

/// <summary>
/// Replays the shared seeded motion/voice-envelope.json file with linear frame interpolation.
/// Identical data and interpolation logic are used in the Tauri TypeScript prototype.
/// </summary>
public sealed class RecordedEnvelopeVoiceSignal : IVoiceSignal
{
    private readonly int _fps;
    private readonly double _durationSec;
    private readonly VoiceSample[] _userFrames;
    private readonly VoiceSample[] _orbitFrames;

    public RecordedEnvelopeVoiceSignal(string jsonPath)
    {
        string raw = File.ReadAllText(jsonPath);
        EnvelopeDocument doc = JsonSerializer.Deserialize<EnvelopeDocument>(raw)
            ?? throw new InvalidDataException($"Could not deserialize voice envelope '{jsonPath}'.");

        _fps = Math.Max(1, doc.Fps);
        _durationSec = doc.DurationSec > 0 ? doc.DurationSec : 16.0;
        _userFrames = ConvertTrack(doc.Tracks.GetValueOrDefault("user"));
        _orbitFrames = ConvertTrack(doc.Tracks.GetValueOrDefault("orbit"));
    }

    public static string ResolveDefaultEnvelopePath()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "motion", "voice-envelope.json"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "motion", "voice-envelope.json")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "motion", "voice-envelope.json")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "motion", "voice-envelope.json")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "experiments", "P0-06", "motion", "voice-envelope.json"))
        ];

        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Could not locate motion/voice-envelope.json.");
    }

    private static VoiceSample[] ConvertTrack(List<EnvelopeFrameDto>? list)
    {
        if (list is null || list.Count == 0)
        {
            return [VoiceSample.Zero];
        }

        var arr = new VoiceSample[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            double[] b = list[i].Bands;
            arr[i] = new VoiceSample(
                list[i].Level,
                b.Length > 0 ? b[0] : 0,
                b.Length > 1 ? b[1] : 0,
                b.Length > 2 ? b[2] : 0,
                b.Length > 3 ? b[3] : 0,
                b.Length > 4 ? b[4] : 0,
                b.Length > 5 ? b[5] : 0,
                b.Length > 6 ? b[6] : 0);
        }
        return arr;
    }

    public VoiceSample Sample(VoiceTrackKind track, double timeSeconds)
    {
        VoiceSample[] frames = track switch
        {
            VoiceTrackKind.User => _userFrames,
            VoiceTrackKind.Orbit => _orbitFrames,
            _ => []
        };

        if (frames.Length == 0)
        {
            return VoiceSample.Zero;
        }

        double wrapped = timeSeconds % _durationSec;
        if (wrapped < 0) wrapped += _durationSec;

        double exactIndex = wrapped * _fps;
        int i0 = (int)Math.Floor(exactIndex) % frames.Length;
        int i1 = (i0 + 1) % frames.Length;
        double frac = exactIndex - Math.Floor(exactIndex);

        VoiceSample a = frames[i0];
        VoiceSample b = frames[i1];
        return new VoiceSample(
            Lerp(a.Level, b.Level, frac),
            Lerp(a.B0, b.B0, frac),
            Lerp(a.B1, b.B1, frac),
            Lerp(a.B2, b.B2, frac),
            Lerp(a.B3, b.B3, frac),
            Lerp(a.B4, b.B4, frac),
            Lerp(a.B5, b.B5, frac),
            Lerp(a.B6, b.B6, frac));
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}

/// <summary>
/// Fast-attack (40 ms), slow-release (180 ms) exponential smoother per Section 9.2.
/// </summary>
public sealed class SmoothedVoiceState
{
    public const double AttackTau = 0.040;
    public const double ReleaseTau = 0.180;

    public double Level { get; private set; }
    private readonly double[] _bands = new double[7];

    public double GetBand(int i) => _bands[i];

    public void Reset()
    {
        Level = 0.0;
        Array.Clear(_bands, 0, _bands.Length);
    }

    public void Step(VoiceSample target, double dtSeconds)
    {
        if (dtSeconds <= 0) return;
        Level = SmoothOne(Level, target.Level, dtSeconds);
        for (int i = 0; i < 7; i++)
        {
            _bands[i] = SmoothOne(_bands[i], target.GetBand(i), dtSeconds);
        }
    }

    private static double SmoothOne(double current, double target, double dt)
    {
        double tau = target > current ? AttackTau : ReleaseTau;
        double alpha = 1.0 - Math.Exp(-dt / tau);
        return current + (target - current) * alpha;
    }
}
