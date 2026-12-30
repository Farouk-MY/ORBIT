using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Whisper.net;

namespace Orbit.P005.Recorder;

/// <summary>
/// Whisper.net 1.9.6 CPU-only GGML inference adapter (no CUDA, no runtime downloads).
/// Transcription only — never authorizes actions.
/// </summary>
public sealed class WhisperNetAsrEngine : IAsrEngine
{
    private readonly string? _stagingRoot;
    private WhisperFactory? _factory;

    public AsrModelDescriptor Descriptor { get; }
    public bool IsLoaded => _factory is not null;
    public double LastLoadTimeMs { get; private set; }
    public string ResolvedModelPath { get; private set; } = string.Empty;

    public WhisperNetAsrEngine(AsrModelDescriptor descriptor, string? stagingRoot = null)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _stagingRoot = stagingRoot;
    }

    public Task LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_factory is not null) return Task.CompletedTask;

        ModelValidationResult validation = LocalModelCatalog.Validate(Descriptor, _stagingRoot);
        if (!validation.IsAvailableForLoad)
        {
            throw new InvalidOperationException($"Model '{Descriptor.ModelId}' unavailable: {validation.StatusMessage}");
        }

        if (!LocalModelCatalog.VerifyGgmlMagic(validation.ResolvedKeyFilePath, out _, out string magicDetail))
        {
            throw new InvalidDataException($"Model '{Descriptor.ModelId}' GGML header invalid: {magicDetail}");
        }

        var sw = Stopwatch.StartNew();
        var options = new WhisperFactoryOptions
        {
            UseGpu = false,
            UseFlashAttention = false,
            UseDtwTimeStamps = false
        };
        _factory = WhisperFactory.FromPath(validation.ResolvedKeyFilePath, options);
        sw.Stop();
        LastLoadTimeMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3);
        ResolvedModelPath = validation.ResolvedKeyFilePath;
        return Task.CompletedTask;
    }

    public async Task<AsrResult> TranscribeAsync(AsrRequest request, CancellationToken cancellationToken)
    {
        if (_factory is null)
        {
            await LoadAsync(cancellationToken);
        }

        float[] samples = AudioSampleLoader.LoadMono16kFloat(request.WavPath);
        double audioDurationMs = samples.Length * 1000.0 / AudioCaptureEngine.TargetSampleRate;

        WhisperProcessorBuilder builder = _factory!.CreateBuilder()
            .WithNoContext()
            .WithThreads(request.Threads > 0 ? request.Threads : Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2)));

        if (request.Translate)
        {
            builder.WithTranslate();
        }

        string reqLang = string.IsNullOrWhiteSpace(request.Language) ? Descriptor.DefaultLanguage : request.Language.Trim().ToLowerInvariant();
        if (reqLang == "auto")
        {
            builder.WithLanguageDetection();
        }
        else
        {
            builder.WithLanguage(reqLang);
        }

        if (request.BeamSize > 1)
        {
            builder.WithBeamSearchSamplingStrategy(b => b.WithBeamSize(request.BeamSize));
        }
        else
        {
            builder.WithGreedySamplingStrategy(_ => { });
        }

        var sw = Stopwatch.StartNew();
        var segments = new List<AsrSegment>();
        var rawBuilder = new StringBuilder();
        string detectedLang = reqLang == "auto" ? string.Empty : reqLang;

        await using (WhisperProcessor processor = builder.Build())
        {
            await foreach (SegmentData seg in processor.ProcessAsync(samples, cancellationToken))
            {
                string txt = (seg.Text ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(txt))
                {
                    if (rawBuilder.Length > 0) rawBuilder.Append(' ');
                    rawBuilder.Append(txt);
                }
                if (string.IsNullOrEmpty(detectedLang) && !string.IsNullOrEmpty(seg.Language))
                {
                    detectedLang = seg.Language;
                }
                segments.Add(new AsrSegment(
                    Math.Round(seg.Start.TotalSeconds, 3),
                    Math.Round(seg.End.TotalSeconds, 3),
                    txt));
            }
        }
        sw.Stop();

        string rawText = rawBuilder.ToString().Trim();
        double infMs = sw.Elapsed.TotalMilliseconds;
        double rtf = audioDurationMs > 0 ? infMs / audioDurationMs : 0.0;

        return new AsrResult
        {
            ModelId = Descriptor.ModelId,
            Backend = nameof(AsrBackendKind.WhisperNetGgmlCpu),
            Device = "cpu",
            RawText = rawText,
            NormalizedText = AsrTextNormalizer.NormalizeForEvaluation(rawText),
            DetectedLanguage = detectedLang,
            RequestedLanguage = reqLang,
            AudioDurationMs = Math.Round(audioDurationMs, 2),
            LoadTimeMs = LastLoadTimeMs,
            InferenceTimeMs = Math.Round(infMs, 3),
            RealTimeFactor = Math.Round(rtf, 4),
            Segments = segments
        };
    }

    public ValueTask DisposeAsync()
    {
        _factory?.Dispose();
        _factory = null;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Persistent local-only JSONL sidecar client for Faster-Whisper / CTranslate2 INT8 on CPU.
/// Experimental P0-05 benchmark backend only (NOT a mandatory ORBIT production dependency).
/// </summary>
public sealed class FasterWhisperCt2AsrEngine : IAsrEngine
{
    private readonly string? _stagingRoot;
    private readonly string _pythonExe;
    private readonly string _workerScript;
    private readonly int _threads;
    private Process? _proc;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private bool _loaded;

    public AsrModelDescriptor Descriptor { get; }
    public bool IsLoaded => _loaded && _proc is { HasExited: false };
    public double LastLoadTimeMs { get; private set; }
    public string CTranslate2Version { get; private set; } = string.Empty;
    public string FasterWhisperVersion { get; private set; } = string.Empty;
    public int SidecarPid => _proc is { HasExited: false } ? _proc.Id : 0;

    public FasterWhisperCt2AsrEngine(
        AsrModelDescriptor? descriptor = null,
        string? stagingRoot = null,
        int threads = 0)
    {
        Descriptor = descriptor ?? LocalModelCatalog.GetById(LocalModelCatalog.TunisianCt2ModelId);
        _stagingRoot = stagingRoot;
        string root = stagingRoot ?? LocalModelCatalog.GetModelStagingRoot();
        _pythonExe = Path.Combine(root, "Tools", "venv_ct2", "Scripts", "python.exe");
        _workerScript = Path.Combine(root, "Tools", "ct2_worker.py");
        _threads = threads > 0 ? threads : Math.Max(1, Math.Min(8, Environment.ProcessorCount / 2));
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (IsLoaded) return;

        ModelValidationResult validation = LocalModelCatalog.Validate(Descriptor, _stagingRoot);
        if (!validation.IsAvailableForLoad)
        {
            throw new InvalidOperationException($"CT2 model unavailable: {validation.StatusMessage}");
        }
        if (!File.Exists(_pythonExe))
        {
            throw new FileNotFoundException($"Isolated CT2 Python venv not found at '{_pythonExe}'.");
        }
        if (!File.Exists(_workerScript))
        {
            throw new FileNotFoundException($"CT2 worker script not found at '{_workerScript}'.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = _pythonExe,
            Arguments = $"-u \"{_workerScript}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        psi.Environment["HF_HUB_OFFLINE"] = "1";
        psi.Environment["TRANSFORMERS_OFFLINE"] = "1";
        psi.Environment["PYTHONUTF8"] = "1";

        _proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch CT2 sidecar process.");
        _stdin = _proc.StandardInput;
        _stdout = _proc.StandardOutput;

        using JsonDocument pingResp = await SendCommandAsync(new { cmd = "ping" }, cancellationToken);
        if (!pingResp.RootElement.GetProperty("ok").GetBoolean())
        {
            throw new InvalidOperationException($"CT2 sidecar ping failed: {pingResp.RootElement.GetRawText()}");
        }
        CTranslate2Version = pingResp.RootElement.GetProperty("ctranslate2_version").GetString() ?? string.Empty;
        FasterWhisperVersion = pingResp.RootElement.GetProperty("faster_whisper_version").GetString() ?? string.Empty;

        using JsonDocument loadResp = await SendCommandAsync(new
        {
            cmd = "load",
            model_dir = validation.ResolvedPath,
            device = "cpu",
            compute_type = "int8",
            threads = _threads
        }, cancellationToken);

        if (!loadResp.RootElement.GetProperty("ok").GetBoolean())
        {
            string err = loadResp.RootElement.TryGetProperty("error", out JsonElement e) ? e.GetString() ?? "unknown" : "unknown";
            throw new InvalidOperationException($"CT2 model load failed: {err}");
        }

        LastLoadTimeMs = loadResp.RootElement.GetProperty("load_time_ms").GetDouble();
        _loaded = true;
    }

    public async Task<AsrResult> TranscribeAsync(AsrRequest request, CancellationToken cancellationToken)
    {
        if (!IsLoaded)
        {
            await LoadAsync(cancellationToken);
        }

        // Validate WAV header locally before passing to sidecar
        WavHeaderValidationResult hdr = AudioCaptureEngine.VerifyWavHeader(request.WavPath);
        if (!hdr.IsValid)
        {
            throw new InvalidDataException($"WAV rejected before CT2 inference: {hdr.Detail}");
        }

        string reqLang = string.IsNullOrWhiteSpace(request.Language) ? Descriptor.DefaultLanguage : request.Language.Trim().ToLowerInvariant();
        using JsonDocument resp = await SendCommandAsync(new
        {
            cmd = "transcribe",
            wav_path = Path.GetFullPath(request.WavPath),
            language = reqLang == "auto" ? null : reqLang,
            beam_size = Math.Max(1, request.BeamSize),
            vad_filter = request.UseVadFilter
        }, cancellationToken);

        if (!resp.RootElement.GetProperty("ok").GetBoolean())
        {
            string err = resp.RootElement.TryGetProperty("error", out JsonElement e) ? e.GetString() ?? "unknown" : "unknown";
            throw new InvalidOperationException($"CT2 transcription failed: {err}");
        }

        string rawText = resp.RootElement.GetProperty("raw_text").GetString() ?? string.Empty;
        var segments = new List<AsrSegment>();
        if (resp.RootElement.TryGetProperty("segments", out JsonElement segArr))
        {
            foreach (JsonElement s in segArr.EnumerateArray())
            {
                segments.Add(new AsrSegment(
                    s.GetProperty("start").GetDouble(),
                    s.GetProperty("end").GetDouble(),
                    s.GetProperty("text").GetString() ?? string.Empty));
            }
        }

        return new AsrResult
        {
            ModelId = Descriptor.ModelId,
            Backend = nameof(AsrBackendKind.FasterWhisperCt2Cpu),
            Device = "cpu",
            RawText = rawText,
            NormalizedText = AsrTextNormalizer.NormalizeForEvaluation(rawText),
            DetectedLanguage = resp.RootElement.GetProperty("detected_language").GetString() ?? string.Empty,
            RequestedLanguage = reqLang,
            AudioDurationMs = resp.RootElement.GetProperty("audio_duration_ms").GetDouble(),
            LoadTimeMs = LastLoadTimeMs,
            InferenceTimeMs = resp.RootElement.GetProperty("inference_time_ms").GetDouble(),
            RealTimeFactor = resp.RootElement.GetProperty("real_time_factor").GetDouble(),
            Segments = segments
        };
    }

    private async Task<JsonDocument> SendCommandAsync(object payload, CancellationToken cancellationToken)
    {
        if (_stdin is null || _stdout is null || _proc is null || _proc.HasExited)
        {
            throw new InvalidOperationException("CT2 sidecar process is not running.");
        }

        string json = JsonSerializer.Serialize(payload);
        await _stdin.WriteLineAsync(json.AsMemory(), cancellationToken);
        await _stdin.FlushAsync(cancellationToken);

        string? line = await _stdout.ReadLineAsync(cancellationToken);
        if (string.IsNullOrEmpty(line))
        {
            string stderr = string.Empty;
            try { stderr = await _proc.StandardError.ReadToEndAsync(cancellationToken); } catch { }
            throw new IOException($"CT2 sidecar terminated unexpectedly. Stderr: {stderr}");
        }

        return JsonDocument.Parse(line);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_proc is { HasExited: false } && _stdin is not null && _stdout is not null)
            {
                using var cts = new CancellationTokenSource(2000);
                await _stdin.WriteLineAsync("{\"cmd\":\"quit\"}".AsMemory(), cts.Token);
                await _stdin.FlushAsync(cts.Token);
                await _stdout.ReadLineAsync(cts.Token);
            }
        }
        catch
        {
            // Best-effort graceful exit.
        }
        finally
        {
            _loaded = false;
            try
            {
                if (_proc is { HasExited: false })
                {
                    _proc.Kill(entireProcessTree: true);
                    _proc.WaitForExit(1000);
                }
            }
            catch { }
            _proc?.Dispose();
            _proc = null;
            _stdin = null;
            _stdout = null;
        }
    }
}

public static class AsrEngineFactory
{
    public static IAsrEngine Create(string modelId, string? stagingRoot = null, int threads = 0)
    {
        AsrModelDescriptor desc = LocalModelCatalog.GetById(modelId);
        return desc.Backend switch
        {
            nameof(AsrBackendKind.WhisperNetGgmlCpu) => new WhisperNetAsrEngine(desc, stagingRoot),
            nameof(AsrBackendKind.FasterWhisperCt2Cpu) => new FasterWhisperCt2AsrEngine(desc, stagingRoot, threads),
            _ => throw new NotSupportedException($"Model '{modelId}' uses backend '{desc.Backend}', which is not directly runnable for ASR inference.")
        };
    }
}
