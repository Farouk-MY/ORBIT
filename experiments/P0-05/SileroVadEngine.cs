using NAudio.Wave;
using Whisper.net;

namespace Orbit.P005.Recorder;

public sealed record VadSegment(double StartSeconds, double EndSeconds);

public sealed record VadEvaluationResult(
    string EngineName,
    double AudioDurationMs,
    double ProcessingTimeMs,
    bool SpeechDetected,
    double? FirstSpeechStartMs,
    double? LastSpeechEndMs,
    int SegmentCount,
    List<VadSegment> Segments);

/// <summary>
/// Local-only Silero VAD adapter powered by Whisper.net 1.9.6 WhisperVadFactory (CPU only).
/// Validates the local GGML Silero v6.2.0 model hash before loading and never downloads anything.
/// </summary>
public sealed class SileroVadEngine : IAsyncDisposable
{
    private readonly AsrModelDescriptor _descriptor;
    private readonly string? _stagingRoot;
    private WhisperVadFactory? _factory;
    private string _resolvedModelPath = string.Empty;

    public bool IsLoaded => _factory is not null;
    public double LastLoadTimeMs { get; private set; }
    public string ResolvedModelPath => _resolvedModelPath;
    public ModelValidationResult? LastValidation { get; private set; }

    public SileroVadEngine(AsrModelDescriptor? descriptor = null, string? stagingRoot = null)
    {
        _descriptor = descriptor ?? LocalModelCatalog.GetById(LocalModelCatalog.SileroVadModelId);
        _stagingRoot = stagingRoot;
    }

    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_factory is not null) return Task.CompletedTask;

        ModelValidationResult validation = LocalModelCatalog.Validate(_descriptor, _stagingRoot);
        LastValidation = validation;
        if (!validation.IsAvailableForLoad)
        {
            throw new InvalidOperationException($"Silero VAD model unavailable: {validation.StatusMessage}");
        }

        if (!LocalModelCatalog.VerifyGgmlMagic(validation.ResolvedKeyFilePath, out _, out string magicDetail))
        {
            throw new InvalidDataException($"Silero VAD GGML header check failed: {magicDetail}");
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var options = new WhisperFactoryOptions
        {
            UseGpu = false,
            UseFlashAttention = false,
            UseDtwTimeStamps = false
        };
        _factory = WhisperVadFactory.FromPath(validation.ResolvedKeyFilePath, options);
        sw.Stop();
        LastLoadTimeMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3);
        _resolvedModelPath = validation.ResolvedKeyFilePath;
        return Task.CompletedTask;
    }

    public async Task<VadEvaluationResult> DetectSpeechAsync(
        ReadOnlyMemory<float> mono16kSamples,
        float threshold = 0.50f,
        int minSpeechDurationMs = 250,
        int minSilenceDurationMs = 500,
        int speechPaddingMs = 150,
        int threads = 2,
        CancellationToken cancellationToken = default)
    {
        if (_factory is null)
        {
            await LoadAsync(cancellationToken);
        }

        double audioDurationMs = mono16kSamples.Length * 1000.0 / AudioCaptureEngine.TargetSampleRate;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        await using WhisperVadProcessor processor = _factory!.CreateBuilder()
            .WithUseGpu(false)
            .WithThreads(Math.Max(1, threads))
            .WithThreshold(Math.Clamp(threshold, 0.05f, 0.95f))
            .WithMinSpeechDuration(TimeSpan.FromMilliseconds(Math.Max(50, minSpeechDurationMs)))
            .WithMinSilenceDuration(TimeSpan.FromMilliseconds(Math.Max(50, minSilenceDurationMs)))
            .WithSpeechPadding(TimeSpan.FromMilliseconds(Math.Max(0, speechPaddingMs)))
            .WithMaxSpeechDuration(TimeSpan.FromSeconds(30))
            .Build();

        var segments = new List<VadSegment>();
        IReadOnlyList<VadSegmentData> detected = await processor.DetectSpeechAsync(mono16kSamples, cancellationToken);
        foreach (VadSegmentData seg in detected)
        {
            segments.Add(new VadSegment(
                Math.Round(seg.Start.TotalSeconds, 4),
                Math.Round(seg.End.TotalSeconds, 4)));
        }

        sw.Stop();
        return new VadEvaluationResult(
            EngineName: "SileroVAD-v6.2.0-CPU",
            AudioDurationMs: Math.Round(audioDurationMs, 2),
            ProcessingTimeMs: Math.Round(sw.Elapsed.TotalMilliseconds, 3),
            SpeechDetected: segments.Count > 0,
            FirstSpeechStartMs: segments.Count > 0 ? Math.Round(segments[0].StartSeconds * 1000.0, 2) : null,
            LastSpeechEndMs: segments.Count > 0 ? Math.Round(segments[^1].EndSeconds * 1000.0, 2) : null,
            SegmentCount: segments.Count,
            Segments: segments);
    }

    public async Task<VadEvaluationResult> DetectSpeechInWavAsync(
        string wavPath,
        float threshold = 0.50f,
        int minSpeechDurationMs = 250,
        int minSilenceDurationMs = 500,
        int speechPaddingMs = 150,
        int threads = 2,
        CancellationToken cancellationToken = default)
    {
        float[] samples = AudioSampleLoader.LoadMono16kFloat(wavPath);
        return await DetectSpeechAsync(
            samples, threshold, minSpeechDurationMs, minSilenceDurationMs, speechPaddingMs, threads, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _factory?.Dispose();
        _factory = null;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Offline simulator matching CaptureUtteranceWithVadAsync's energy-based VAD rules for reproducible A/B testing vs Silero VAD.
/// </summary>
public static class EnergyVadEvaluator
{
    public static VadEvaluationResult DetectSpeech(ReadOnlySpan<float> mono16kSamples, VadSettings settings)
    {
        const int frameSamples = 320; // 20 ms at 16 kHz
        double chunkMs = 20.0;
        double audioDurationMs = mono16kSamples.Length * 1000.0 / AudioCaptureEngine.TargetSampleRate;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // Estimate noise floor from first 300 ms (or 15 frames)
        int initFrames = Math.Min(15, mono16kSamples.Length / frameSamples);
        double noiseFloorSumSq = 0.0;
        int noiseFloorChunks = 0;
        for (int f = 0; f < initFrames; f++)
        {
            double meanSq = ComputeMeanSq(mono16kSamples.Slice(f * frameSamples, frameSamples));
            noiseFloorSumSq += meanSq;
            noiseFloorChunks++;
        }
        double noiseFloorDbfs = noiseFloorChunks > 0
            ? (Math.Sqrt(noiseFloorSumSq / noiseFloorChunks) > 1e-9 ? 20.0 * Math.Log10(Math.Sqrt(noiseFloorSumSq / noiseFloorChunks)) : -60.0)
            : -60.0;

        double effectiveSpeechThresh = settings.AdaptiveNoiseFloor && noiseFloorChunks >= 5
            ? Math.Clamp(Math.Max(settings.SpeechThresholdDbfs, noiseFloorDbfs + settings.NoiseFloorMarginDb), -55.0, -12.0)
            : settings.SpeechThresholdDbfs;
        double effectiveSilenceThresh = Math.Min(effectiveSpeechThresh - Math.Max(3.0, settings.SilenceHysteresisDb), -18.0);

        var segments = new List<VadSegment>();
        double activeSpeechMs = 0.0;
        double consecutiveSilenceMs = 0.0;
        bool inSpeech = false;
        double segStartMs = 0.0;
        int frameCount = mono16kSamples.Length / frameSamples;

        for (int f = 0; f < frameCount; f++)
        {
            double tMs = f * chunkMs;
            double meanSq = ComputeMeanSq(mono16kSamples.Slice(f * frameSamples, frameSamples));
            double rms = Math.Sqrt(meanSq);
            double rmsDbfs = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -100.0;

            if (rmsDbfs >= effectiveSpeechThresh)
            {
                activeSpeechMs += chunkMs;
                consecutiveSilenceMs = 0.0;
                if (!inSpeech && activeSpeechMs >= settings.MinSpeechDurationMs)
                {
                    inSpeech = true;
                    segStartMs = Math.Max(0.0, tMs - activeSpeechMs + chunkMs);
                }
            }
            else if (inSpeech && rmsDbfs <= effectiveSilenceThresh)
            {
                consecutiveSilenceMs += chunkMs;
                if (consecutiveSilenceMs >= settings.SilenceDurationMs)
                {
                    double segEndMs = Math.Max(segStartMs, tMs - consecutiveSilenceMs + chunkMs);
                    segments.Add(new VadSegment(Math.Round(segStartMs / 1000.0, 4), Math.Round(segEndMs / 1000.0, 4)));
                    inSpeech = false;
                    activeSpeechMs = 0.0;
                    consecutiveSilenceMs = 0.0;
                }
            }
            else if (!inSpeech)
            {
                activeSpeechMs = Math.Max(0.0, activeSpeechMs - (chunkMs * 0.5));
            }
            else
            {
                consecutiveSilenceMs = Math.Max(0.0, consecutiveSilenceMs - (chunkMs * 0.25));
            }
        }

        if (inSpeech)
        {
            double endMs = Math.Max(segStartMs, audioDurationMs - consecutiveSilenceMs);
            segments.Add(new VadSegment(Math.Round(segStartMs / 1000.0, 4), Math.Round(endMs / 1000.0, 4)));
        }

        sw.Stop();
        return new VadEvaluationResult(
            EngineName: "EnergyVAD-Adaptive",
            AudioDurationMs: Math.Round(audioDurationMs, 2),
            ProcessingTimeMs: Math.Round(sw.Elapsed.TotalMilliseconds, 3),
            SpeechDetected: segments.Count > 0,
            FirstSpeechStartMs: segments.Count > 0 ? Math.Round(segments[0].StartSeconds * 1000.0, 2) : null,
            LastSpeechEndMs: segments.Count > 0 ? Math.Round(segments[^1].EndSeconds * 1000.0, 2) : null,
            SegmentCount: segments.Count,
            Segments: segments);
    }

    private static double ComputeMeanSq(ReadOnlySpan<float> span)
    {
        double sum = 0.0;
        for (int i = 0; i < span.Length; i++)
        {
            double v = span[i];
            sum += v * v;
        }
        return span.Length > 0 ? sum / span.Length : 0.0;
    }
}

public static class AudioSampleLoader
{
    public static float[] LoadMono16kFloat(string wavPath)
    {
        WavHeaderValidationResult hdr = AudioCaptureEngine.VerifyWavHeader(wavPath);
        if (!hdr.IsValid)
        {
            throw new InvalidDataException($"WAV rejected before inference: {hdr.Detail}");
        }

        using var reader = new WaveFileReader(wavPath);
        long totalFrames = reader.SampleCount;
        if (totalFrames <= 0)
        {
            throw new InvalidDataException("WAV contains zero audio samples.");
        }

        var buffer = new float[totalFrames];
        int read = reader.ToSampleProvider().Read(buffer.AsSpan());
        if (read <= 0)
        {
            throw new InvalidDataException("Could not read float samples from WAV.");
        }
        return read == buffer.Length ? buffer : buffer[..read];
    }
}
