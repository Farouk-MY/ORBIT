using NAudio.Dsp;
using NAudio.Wave;

namespace Orbit.P005.Recorder;

public enum StreamingResamplerMode
{
    /// <summary>
    /// Cockos WDL 64-tap windowed sinc resampler (NAudio.Dsp.WdlResampler) with input-driven streaming
    /// and flush=false mid-stream so chunk boundaries have zero silence-padding discontinuities.
    /// </summary>
    WdlSinc64 = 0,

    /// <summary>
    /// Legacy 5-tap triangular smoothing + linear interpolation (kept ONLY for A/B regression comparison).
    /// </summary>
    LegacyLinear5Tap = 1
}

/// <summary>
/// Stateful streaming downmixer + resampler converting arbitrary PCM/IEEE-float multichannel input
/// into mono target sample rate (default 16,000 Hz) with zero unbounded allocations in steady state.
/// </summary>
public sealed class StreamingMonoResampler
{
    private readonly WaveFormat _source;
    private readonly int _targetRate;
    private readonly StreamingResamplerMode _mode;
    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly int _bytesPerFrame;
    private readonly bool _isFloat;
    private readonly double _ratioInToOut;

    // WDL sinc state
    private readonly WdlResampler? _wdl;
    private float[] _wdlOutScratch = new float[4096];
    private float[] _monoScratch = new float[4096];

    // Legacy state (for A/B benchmark only)
    private double _legacyPhase;
    private float _legacyPrevSample;
    private bool _legacyHasPrev;
    private readonly float[] _lpHistory = new float[4];

    public StreamingResamplerMode Mode => _mode;
    public int SourceSampleRate => _source.SampleRate;
    public int TargetSampleRate => _targetRate;
    public int SourceChannels => _channels;

    public StreamingMonoResampler(
        WaveFormat source,
        int targetRate,
        StreamingResamplerMode mode = StreamingResamplerMode.WdlSinc64)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        if (targetRate <= 0) throw new ArgumentOutOfRangeException(nameof(targetRate));
        if (source.SampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(source), "Source sample rate must be positive.");

        _targetRate = targetRate;
        _mode = mode;
        _channels = Math.Max(1, source.Channels);
        _bytesPerSample = source.BitsPerSample / 8;
        _bytesPerFrame = _bytesPerSample * _channels;
        _isFloat = source.Encoding == WaveFormatEncoding.IeeeFloat
            || (source is WaveFormatExtensible ext && ext.SubFormat == AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT);
        _ratioInToOut = (double)source.SampleRate / targetRate;

        if (_mode == StreamingResamplerMode.WdlSinc64 && source.SampleRate != targetRate)
        {
            _wdl = new WdlResampler();
            // 64-tap windowed sinc, 32-step sinc interpolation table — flat passband with strong Nyquist rejection.
            _wdl.SetMode(interp: true, filtercnt: 0, sinc: true, sinc_size: 64, sinc_interpsize: 32);
            _wdl.SetFeedMode(wantInputDriven: true);
            _wdl.SetRates(source.SampleRate, targetRate);
            _wdl.Reset(0.0);
        }
    }

    public double CurrentLatencySeconds => _wdl?.GetCurrentLatency() ?? 0.0;

    public void Reset()
    {
        _wdl?.Reset(0.0);
        _legacyPhase = 0.0;
        _legacyPrevSample = 0f;
        _legacyHasPrev = false;
        Array.Clear(_lpHistory);
    }

    /// <summary>
    /// Processes a raw byte chunk into normalized mono float32 samples in [-1, 1], writing into destination
    /// and returning the exact sample count written. Reuses internal scratch buffers in steady state.
    /// </summary>
    public int ProcessChunkToFloat(ReadOnlySpan<byte> rawBytes, Span<float> destination)
    {
        if (_bytesPerFrame <= 0) return 0;
        int frameCount = rawBytes.Length / _bytesPerFrame;
        if (frameCount == 0) return 0;

        EnsureMonoScratch(frameCount);
        for (int f = 0; f < frameCount; f++)
        {
            float sum = 0f;
            int frameOffset = f * _bytesPerFrame;
            for (int c = 0; c < _channels; c++)
            {
                sum += DecodeSample(rawBytes, frameOffset + (c * _bytesPerSample), _source.BitsPerSample, _isFloat);
            }
            _monoScratch[f] = sum / _channels;
        }

        return ProcessMonoFloatChunk(_monoScratch.AsSpan(0, frameCount), destination);
    }

    public int ProcessMonoFloatChunk(ReadOnlySpan<float> monoInput, Span<float> destination)
    {
        if (monoInput.IsEmpty) return 0;

        if (_source.SampleRate == _targetRate)
        {
            int copy = Math.Min(monoInput.Length, destination.Length);
            monoInput[..copy].CopyTo(destination);
            return copy;
        }

        if (_mode == StreamingResamplerMode.WdlSinc64 && _wdl is not null)
        {
            int maxOut = Math.Max(64, (int)Math.Ceiling(monoInput.Length / _ratioInToOut) + 128);
            int written = 0;
            int offset = 0;
            while (offset < monoInput.Length)
            {
                int remaining = monoInput.Length - offset;
                int prepared = _wdl.ResamplePrepare(remaining, 1, out Span<float> inSpan);
                int toCopy = Math.Min(remaining, Math.Min(prepared, inSpan.Length));
                monoInput.Slice(offset, toCopy).CopyTo(inSpan);
                offset += toCopy;

                int outAvail = Math.Max(16, Math.Min(destination.Length - written, maxOut));
                int produced = _wdl.ResampleOut(destination.Slice(written, outAvail), toCopy, outAvail, 1, flush: false);
                written += produced;
                if (written >= destination.Length)
                {
                    break;
                }
            }
            return written;
        }

        return ProcessLegacyLinear(monoInput, destination);
    }

    /// <summary>
    /// Flushes remaining buffered samples from the sinc kernel at end-of-stream (call once after recording stops).
    /// </summary>
    public int FlushToFloat(Span<float> destination)
    {
        if (_mode != StreamingResamplerMode.WdlSinc64 || _wdl is null || destination.IsEmpty)
        {
            return 0;
        }

        int total = 0;
        // Request flush with 0 new input samples until the resampler drains completely.
        while (total < destination.Length)
        {
            _ = _wdl.ResamplePrepare(0, 1, out _);
            int produced = _wdl.ResampleOut(destination[total..], 0, destination.Length - total, 1, flush: true);
            if (produced <= 0)
            {
                break;
            }
            total += produced;
        }
        return total;
    }

    /// <summary>
    /// Convenience method appending 16-bit mono PCM samples into a target list while keeping internal scratch buffers reused.
    /// </summary>
    public void ProcessChunkIntoPcm16List(byte[] buffer, int bytesRecorded, List<short> output)
    {
        if (_bytesPerFrame <= 0 || bytesRecorded < _bytesPerFrame) return;
        int frameCount = bytesRecorded / _bytesPerFrame;
        int needed = Math.Max(64, (int)Math.Ceiling(frameCount / _ratioInToOut) + 128);
        EnsureOutScratch(needed);

        int written = ProcessChunkToFloat(buffer.AsSpan(0, bytesRecorded), _wdlOutScratch.AsSpan(0, needed));
        AppendFloatAsPcm16(_wdlOutScratch.AsSpan(0, written), output);
    }

    public void FlushIntoPcm16List(List<short> output)
    {
        if (_mode != StreamingResamplerMode.WdlSinc64 || _wdl is null) return;
        EnsureOutScratch(512);
        int written = FlushToFloat(_wdlOutScratch);
        if (written > 0)
        {
            AppendFloatAsPcm16(_wdlOutScratch.AsSpan(0, written), output);
        }
    }

    public List<short> ProcessChunk(byte[] buffer, int bytesRecorded)
    {
        var output = new List<short>(Math.Max(16, (int)(bytesRecorded / Math.Max(1, _bytesPerFrame) / _ratioInToOut) + 16));
        ProcessChunkIntoPcm16List(buffer, bytesRecorded, output);
        return output;
    }

    private int ProcessLegacyLinear(ReadOnlySpan<float> monoInput, Span<float> destination)
    {
        int frameCount = monoInput.Length;
        EnsureMonoScratch(frameCount);

        for (int f = 0; f < frameCount; f++)
        {
            float rawMono = monoInput[f];
            float filtered = (rawMono * 0.35f)
                + (_lpHistory[0] * 0.25f)
                + (_lpHistory[1] * 0.20f)
                + (_lpHistory[2] * 0.12f)
                + (_lpHistory[3] * 0.08f);
            _lpHistory[3] = _lpHistory[2];
            _lpHistory[2] = _lpHistory[1];
            _lpHistory[1] = _lpHistory[0];
            _lpHistory[0] = rawMono;
            _monoScratch[f] = _ratioInToOut > 1.05 ? filtered : rawMono;
        }

        if (!_legacyHasPrev)
        {
            _legacyPrevSample = _monoScratch[0];
            _legacyHasPrev = true;
        }

        int outCount = 0;
        while (_legacyPhase < frameCount && outCount < destination.Length)
        {
            int i0 = (int)_legacyPhase;
            double frac = _legacyPhase - i0;
            float s0 = i0 == 0 ? _legacyPrevSample : _monoScratch[i0 - 1];
            float s1 = _monoScratch[i0];
            destination[outCount++] = (float)(s0 + ((s1 - s0) * frac));
            _legacyPhase += _ratioInToOut;
        }

        _legacyPrevSample = _monoScratch[frameCount - 1];
        _legacyPhase -= frameCount;
        return outCount;
    }

    private static void AppendFloatAsPcm16(ReadOnlySpan<float> samples, List<short> output)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            int pcm = (int)Math.Round(Math.Clamp(samples[i], -1.0f, 1.0f) * 32767.0f);
            output.Add((short)Math.Clamp(pcm, short.MinValue, short.MaxValue));
        }
    }

    private void EnsureMonoScratch(int count)
    {
        if (_monoScratch.Length < count)
        {
            _monoScratch = new float[Math.Max(count, _monoScratch.Length * 2)];
        }
    }

    private void EnsureOutScratch(int count)
    {
        if (_wdlOutScratch.Length < count)
        {
            _wdlOutScratch = new float[Math.Max(count, _wdlOutScratch.Length * 2)];
        }
    }

    private static float DecodeSample(ReadOnlySpan<byte> buf, int offset, int bits, bool isFloat)
    {
        if (isFloat && bits == 32)
        {
            return BitConverter.ToSingle(buf.Slice(offset, 4));
        }
        if (bits == 16)
        {
            return BitConverter.ToInt16(buf.Slice(offset, 2)) / 32768f;
        }
        if (bits == 24)
        {
            int sample24 = (buf[offset] << 8) | (buf[offset + 1] << 16) | (buf[offset + 2] << 24);
            return (sample24 >> 8) / 8388608f;
        }
        if (bits == 32)
        {
            return BitConverter.ToInt32(buf.Slice(offset, 4)) / 2147483648f;
        }
        return 0f;
    }
}
