using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Orbit.P005.Recorder;

public sealed record AudioDeviceSummary(
    int Index,
    string FriendlyName,
    bool IsDefaultCommunications,
    bool IsDefaultMultimedia,
    bool IsBluetoothSuspected,
    int MixSampleRateHz,
    int MixChannels,
    int MixBitsPerSample,
    string MixEncoding);

public sealed record CaptureResult(
    string WavFullPath,
    string WavSha256,
    int SampleRateHz,
    int Channels,
    int BitsPerSample,
    double DurationMs,
    double PrerollIncludedMs,
    double PeakDbfs,
    double RmsDbfs,
    double DcOffset,
    int ClippedSamples,
    string DeviceFriendlyName,
    bool IsBluetoothWarning,
    List<string> QualityWarnings,
    AudioStageTimestamps Timestamps,
    string StopReason = "ManualStop");

public sealed record VadSettings(
    double SpeechThresholdDbfs = -38.0,
    double SilenceHysteresisDb = 7.0,
    double SilenceDurationMs = 1500.0,
    double MinSpeechDurationMs = 450.0,
    double MinRecordingMs = 1000.0,
    double MaxRecordingMs = 20000.0,
    double PreRollMs = 250.0,
    double NoiseFloorMarginDb = 8.0,
    bool AdaptiveNoiseFloor = true);

public sealed record LiveAudioMetrics(
    double RmsDbfs,
    double PeakDbfs,
    double ElapsedMs,
    bool IsActiveRecording,
    bool SpeechDetected,
    bool InSilenceCountdown,
    double SilenceElapsedMs,
    double SilenceTargetMs,
    double NoiseFloorDbfs,
    double EffectiveSpeechThresholdDbfs,
    double EffectiveSilenceThresholdDbfs);

public sealed record WavHeaderValidationResult(
    bool IsValid,
    int SampleRateHz,
    int Channels,
    int BitsPerSample,
    double DurationMs,
    string Detail);

public static class AudioCaptureEngine
{
    public const int TargetSampleRate = 16000;
    public const int TargetChannels = 1;
    public const int TargetBitsPerSample = 16;
    public const int MaxPreRollSeconds = 2;

    private readonly record struct RawCallbackChunk(byte[] Buffer, int BytesRecorded, long CallbackQpc);

    public static List<AudioDeviceSummary> ListCaptureDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? defaultMultimediaId = TryGetDefaultId(enumerator, Role.Multimedia);
        string? defaultCommId = TryGetDefaultId(enumerator, Role.Communications);

        MMDeviceCollection endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        var list = new List<AudioDeviceSummary>(endpoints.Count);
        for (int i = 0; i < endpoints.Count; i++)
        {
            using MMDevice dev = endpoints[i];
            using AudioClient audioClient = dev.CreateAudioClient();
            WaveFormat mix = audioClient.MixFormat;
            bool isBt = IsBluetoothEndpointName(dev.FriendlyName);
            list.Add(new AudioDeviceSummary(
                Index: i,
                FriendlyName: dev.FriendlyName,
                IsDefaultCommunications: string.Equals(dev.ID, defaultCommId, StringComparison.Ordinal),
                IsDefaultMultimedia: string.Equals(dev.ID, defaultMultimediaId, StringComparison.Ordinal),
                IsBluetoothSuspected: isBt,
                MixSampleRateHz: mix.SampleRate,
                MixChannels: mix.Channels,
                MixBitsPerSample: mix.BitsPerSample,
                MixEncoding: mix.Encoding.ToString()));
        }

        return list;
    }

    public static void EnsureOutputOutsideWorkspace(string outputRoot, string workspaceRoot)
    {
        string fullOut = Path.GetFullPath(outputRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string fullWs = Path.GetFullPath(workspaceRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        if (fullOut.StartsWith(fullWs, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SECURITY VIOLATION (SR-10 / P0-05): Audio output path '{fullOut}' is inside workspace '{fullWs}'. Refusing to write.");
        }
    }

    public static WavHeaderValidationResult VerifyWavHeader(string wavPath)
    {
        if (!File.Exists(wavPath))
        {
            return new WavHeaderValidationResult(false, 0, 0, 0, 0, "File not found.");
        }

        try
        {
            byte[] header = new byte[44];
            int read;
            long fileLen;
            using (FileStream fs = File.OpenRead(wavPath))
            {
                fileLen = fs.Length;
                if (fileLen < 44)
                {
                    return new WavHeaderValidationResult(false, 0, 0, 0, 0, $"File too short ({fileLen} bytes).");
                }
                read = fs.Read(header, 0, 44);
            }

            if (read < 44)
            {
                return new WavHeaderValidationResult(false, 0, 0, 0, 0, "Could not read 44-byte RIFF header.");
            }

            string riff = System.Text.Encoding.ASCII.GetString(header, 0, 4);
            string wave = System.Text.Encoding.ASCII.GetString(header, 8, 4);
            short audioFormat = BitConverter.ToInt16(header, 20);
            short numChannels = BitConverter.ToInt16(header, 22);
            int sampleRate = BitConverter.ToInt32(header, 24);
            short bitsPerSample = BitConverter.ToInt16(header, 34);
            long dataBytes = Math.Max(0, fileLen - 44);
            double durationMs = (sampleRate > 0 && numChannels > 0 && bitsPerSample > 0)
                ? Math.Round(dataBytes / (sampleRate * numChannels * (bitsPerSample / 8.0)) * 1000.0, 2)
                : 0.0;

            bool ok = riff == "RIFF"
                && wave == "WAVE"
                && audioFormat == 1
                && numChannels == TargetChannels
                && sampleRate == TargetSampleRate
                && bitsPerSample == TargetBitsPerSample
                && dataBytes > 0;

            return new WavHeaderValidationResult(
                IsValid: ok,
                SampleRateHz: sampleRate,
                Channels: numChannels,
                BitsPerSample: bitsPerSample,
                DurationMs: durationMs,
                Detail: ok
                    ? $"OK ({sampleRate} Hz, {bitsPerSample}-bit PCM, {numChannels} ch, {durationMs:F0} ms)"
                    : $"INVALID ({riff}/{wave}, fmt={audioFormat}, {sampleRate} Hz, {bitsPerSample}-bit, {numChannels} ch, data={dataBytes}B)");
        }
        catch (Exception ex)
        {
            return new WavHeaderValidationResult(false, 0, 0, 0, 0, $"Header read error: {ex.Message}");
        }
    }

    /// <summary>
    /// Arms WASAPI capture into the 2-second in-memory pre-roll ring buffer (zero disk writes while armed),
    /// monitors live RMS/peak levels, activates recording on startRecordingSignal, and stops automatically
    /// on local energy-based voice activity / silence detection, manualStopToken, or MaxRecordingMs.
    /// Existing CLI CaptureUtteranceAsync remains untouched.
    /// </summary>
    public static async Task<CaptureResult> CaptureUtteranceWithVadAsync(
        string outputWavPath,
        int? deviceIndex,
        VadSettings vad,
        Task startRecordingSignal,
        CancellationToken manualStopToken,
        IProgress<LiveAudioMetrics>? progress,
        CancellationToken abortToken)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDeviceCollection endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        if (endpoints.Count == 0)
        {
            throw new InvalidOperationException("No active WASAPI microphone capture endpoints found.");
        }

        int resolvedIndex = deviceIndex.HasValue ? Math.Clamp(deviceIndex.Value, 0, endpoints.Count - 1) : -1;
        using MMDevice selectedDevice = resolvedIndex >= 0
            ? endpoints[resolvedIndex]
            : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);

        string friendlyName = selectedDevice.FriendlyName;
        bool isBt = IsBluetoothEndpointName(friendlyName);

        using WasapiRecorder capture = new WasapiRecorderBuilder()
            .WithDevice(selectedDevice)
            .WithSharedMode()
            .WithEventSync()
            .WithBufferLength(20)
            .WithMmcssThreadPriority("Audio")
            .Build();
        WaveFormat sourceFormat = capture.WaveFormat;

        var channel = Channel.CreateBounded<RawCallbackChunk>(new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        long captureStartedQpc = Stopwatch.GetTimestamp();
        long firstCallbackQpc = 0;
        long previousCallbackQpc = 0;
        long maxCallbackDeltaQpc = 0;
        int droppedChunks = 0;

        capture.DataAvailable += (ReadOnlySpan<byte> data, AudioClientBufferFlags _, long _, long _) =>
        {
            long nowQpc = Stopwatch.GetTimestamp();
            if (Interlocked.CompareExchange(ref firstCallbackQpc, nowQpc, 0) == 0)
            {
                previousCallbackQpc = nowQpc;
            }
            else
            {
                long delta = nowQpc - previousCallbackQpc;
                previousCallbackQpc = nowQpc;
                long currentMax = Interlocked.Read(ref maxCallbackDeltaQpc);
                while (delta > currentMax)
                {
                    long prev = Interlocked.CompareExchange(ref maxCallbackDeltaQpc, delta, currentMax);
                    if (prev == currentMax)
                        break;
                    currentMax = prev;
                }
            }

            if (data.IsEmpty)
            {
                return;
            }

            byte[] copy = data.ToArray();
            if (!channel.Writer.TryWrite(new RawCallbackChunk(copy, copy.Length, nowQpc)))
            {
                Interlocked.Increment(ref droppedChunks);
            }
        };

        capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
                channel.Writer.TryComplete(args.Exception);
            else
                channel.Writer.TryComplete();
        };

        int maxPreRollSamples = TargetSampleRate * MaxPreRollSeconds;
        int requestedPreRollSamples = Math.Clamp(
            (int)Math.Round(vad.PreRollMs / 1000.0 * TargetSampleRate),
            0,
            maxPreRollSamples);

        var preRollRing = new short[maxPreRollSamples];
        int preRollWriteIdx = 0;
        int preRollCount = 0;

        var recordedSamples = new List<short>(TargetSampleRate * 12);
        int actualPreRollSamplesFlushed = 0;
        int recordingState = 0; // 0 = armed (memory ring + noise floor calibration), 1 = active recording
        int stopRequestedFlag = 0;
        string stopReason = "ManualStop";
        long activeStartQpc = 0;

        var stopTriggerTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration manualReg = manualStopToken.Register(() =>
        {
            if (Interlocked.CompareExchange(ref stopRequestedFlag, 1, 0) == 0)
            {
                stopTriggerTcs.TrySetResult("ManualStop");
            }
        });

        var resampler = new StreamingMonoResampler(sourceFormat, TargetSampleRate, StreamingResamplerMode.WdlSinc64);
        var chunkPcmScratch = new List<short>(2048);
        double qpcToMs = 1000.0 / Stopwatch.Frequency;

        // Adaptive noise-floor tracking & local energy VAD state (pure managed DSP, zero dependencies)
        double noiseFloorSumSq = 0.0;
        int noiseFloorChunks = 0;
        double noiseFloorDbfs = -60.0;
        double activeSpeechMs = 0.0;
        double consecutiveSilenceMs = 0.0;
        bool speechDetected = false;
        long lastProgressQpc = 0;
        long progressMinDeltaQpc = Stopwatch.Frequency / 25; // ~25 Hz UI updates

        Task consumerTask = Task.Run(async () =>
        {
            await foreach (RawCallbackChunk chunk in channel.Reader.ReadAllAsync(abortToken))
            {
                chunkPcmScratch.Clear();
                resampler.ProcessChunkIntoPcm16List(chunk.Buffer, chunk.BytesRecorded, chunkPcmScratch);
                if (chunkPcmScratch.Count == 0)
                {
                    continue;
                }

                // Frame RMS & peak
                double sumSq = 0.0;
                double maxAbs = 0.0;
                for (int i = 0; i < chunkPcmScratch.Count; i++)
                {
                    double norm = chunkPcmScratch[i] / 32768.0;
                    double abs = Math.Abs(norm);
                    if (abs > maxAbs) maxAbs = abs;
                    sumSq += norm * norm;
                }
                double meanSq = sumSq / chunkPcmScratch.Count;
                double frameRms = Math.Sqrt(meanSq);
                double frameRmsDbfs = frameRms > 1e-9 ? 20.0 * Math.Log10(frameRms) : -100.0;
                double framePeakDbfs = maxAbs > 1e-9 ? 20.0 * Math.Log10(maxAbs) : -100.0;
                double chunkMs = chunkPcmScratch.Count * 1000.0 / TargetSampleRate;

                bool active = Volatile.Read(ref recordingState) == 1;
                double effectiveSpeechThresh = vad.SpeechThresholdDbfs;
                if (vad.AdaptiveNoiseFloor && noiseFloorChunks >= 5)
                {
                    effectiveSpeechThresh = Math.Clamp(
                        Math.Max(vad.SpeechThresholdDbfs, noiseFloorDbfs + vad.NoiseFloorMarginDb),
                        -55.0,
                        -12.0);
                }
                double effectiveSilenceThresh = Math.Min(effectiveSpeechThresh - Math.Max(3.0, vad.SilenceHysteresisDb), -18.0);

                if (!active)
                {
                    // Update rolling ambient noise floor during the countdown/arming window
                    noiseFloorSumSq += meanSq;
                    noiseFloorChunks++;
                    double avgNoiseRms = Math.Sqrt(noiseFloorSumSq / noiseFloorChunks);
                    noiseFloorDbfs = avgNoiseRms > 1e-9 ? 20.0 * Math.Log10(avgNoiseRms) : -60.0;

                    if (maxPreRollSamples > 0)
                    {
                        for (int i = 0; i < chunkPcmScratch.Count; i++)
                        {
                            preRollRing[preRollWriteIdx] = chunkPcmScratch[i];
                            preRollWriteIdx = (preRollWriteIdx + 1) % maxPreRollSamples;
                            if (preRollCount < maxPreRollSamples) preRollCount++;
                        }
                    }

                    long nowQpc = Stopwatch.GetTimestamp();
                    if (progress is not null && nowQpc - lastProgressQpc >= progressMinDeltaQpc)
                    {
                        lastProgressQpc = nowQpc;
                        progress.Report(new LiveAudioMetrics(
                            frameRmsDbfs, framePeakDbfs, 0, false, false, false, 0,
                            vad.SilenceDurationMs, noiseFloorDbfs, effectiveSpeechThresh, effectiveSilenceThresh));
                    }
                }
                else
                {
                    if (actualPreRollSamplesFlushed == 0 && requestedPreRollSamples > 0 && preRollCount > 0)
                    {
                        int toCopy = Math.Min(requestedPreRollSamples, preRollCount);
                        int startIdx = (preRollWriteIdx - toCopy + maxPreRollSamples) % maxPreRollSamples;
                        for (int i = 0; i < toCopy; i++)
                        {
                            recordedSamples.Add(preRollRing[(startIdx + i) % maxPreRollSamples]);
                        }
                        actualPreRollSamplesFlushed = toCopy;
                        preRollCount = 0;
                    }

                    recordedSamples.AddRange(chunkPcmScratch);

                    long nowQpc = Stopwatch.GetTimestamp();
                    double activeStartLocal = Interlocked.Read(ref activeStartQpc);
                    double elapsedMs = activeStartLocal > 0 ? (nowQpc - activeStartLocal) * qpcToMs : 0.0;

                    if (frameRmsDbfs >= effectiveSpeechThresh)
                    {
                        activeSpeechMs += chunkMs;
                        consecutiveSilenceMs = 0.0;
                        if (activeSpeechMs >= vad.MinSpeechDurationMs)
                        {
                            speechDetected = true;
                        }
                    }
                    else if (speechDetected && frameRmsDbfs <= effectiveSilenceThresh)
                    {
                        consecutiveSilenceMs += chunkMs;
                    }
                    else if (!speechDetected)
                    {
                        // Small pre-speech breaths or ticks decay instead of arming silence stop
                        activeSpeechMs = Math.Max(0.0, activeSpeechMs - (chunkMs * 0.5));
                    }
                    else
                    {
                        // Inside hysteresis band: hold silence counter gently (prevents flicker during trailing consonants)
                        consecutiveSilenceMs = Math.Max(0.0, consecutiveSilenceMs - (chunkMs * 0.25));
                    }

                    bool inSilenceCountdown = speechDetected && consecutiveSilenceMs > 0.0;

                    if (progress is not null && nowQpc - lastProgressQpc >= progressMinDeltaQpc)
                    {
                        lastProgressQpc = nowQpc;
                        progress.Report(new LiveAudioMetrics(
                            frameRmsDbfs, framePeakDbfs, elapsedMs, true, speechDetected,
                            inSilenceCountdown, consecutiveSilenceMs, vad.SilenceDurationMs,
                            noiseFloorDbfs, effectiveSpeechThresh, effectiveSilenceThresh));
                    }

                    if (elapsedMs >= vad.MaxRecordingMs)
                    {
                        if (Interlocked.CompareExchange(ref stopRequestedFlag, 1, 0) == 0)
                        {
                            stopTriggerTcs.TrySetResult("MaxDuration");
                        }
                    }
                    else if (speechDetected
                        && elapsedMs >= vad.MinRecordingMs
                        && consecutiveSilenceMs >= vad.SilenceDurationMs)
                    {
                        if (Interlocked.CompareExchange(ref stopRequestedFlag, 1, 0) == 0)
                        {
                            stopTriggerTcs.TrySetResult("AutoSilence");
                        }
                    }
                }
            }

            if (Volatile.Read(ref recordingState) == 1)
            {
                chunkPcmScratch.Clear();
                resampler.FlushIntoPcm16List(chunkPcmScratch);
                if (chunkPcmScratch.Count > 0)
                {
                    recordedSamples.AddRange(chunkPcmScratch);
                }
            }
            resampler.Reset();
        }, abortToken);

        try
        {
            capture.StartRecording();
            await startRecordingSignal.WaitAsync(abortToken);
            Interlocked.Exchange(ref activeStartQpc, Stopwatch.GetTimestamp());
            Volatile.Write(ref recordingState, 1);

            stopReason = await stopTriggerTcs.Task.WaitAsync(abortToken);
            long captureStoppedQpc = Stopwatch.GetTimestamp();
            capture.StopRecording();

            await consumerTask;

            string? parentDir = Path.GetDirectoryName(outputWavPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var targetWaveFormat = new WaveFormat(TargetSampleRate, TargetBitsPerSample, TargetChannels);
            using (var writer = new WaveFileWriter(outputWavPath, targetWaveFormat))
            {
                short[] finalSamples = recordedSamples.ToArray();
                writer.WriteSamples(finalSamples, 0, finalSamples.Length);
                writer.Flush();
            }

            long wavFinalizedQpc = Stopwatch.GetTimestamp();

            double sumSquares = 0.0;
            double sumLinear = 0.0;
            double maxAbsTotal = 0.0;
            int clipped = 0;
            int totalSamples = recordedSamples.Count;
            for (int i = 0; i < totalSamples; i++)
            {
                short s = recordedSamples[i];
                if (s <= -32760 || s >= 32760) clipped++;
                double norm = s / 32768.0;
                double abs = Math.Abs(norm);
                if (abs > maxAbsTotal) maxAbsTotal = abs;
                sumLinear += norm;
                sumSquares += norm * norm;
            }

            double durationMs = totalSamples * 1000.0 / TargetSampleRate;
            double prerollIncludedActualMs = actualPreRollSamplesFlushed * 1000.0 / TargetSampleRate;
            double peakDbfs = maxAbsTotal > 1e-9 ? 20.0 * Math.Log10(maxAbsTotal) : -100.0;
            double rms = totalSamples > 0 ? Math.Sqrt(sumSquares / totalSamples) : 0.0;
            double rmsDbfs = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -100.0;
            double dcOffset = totalSamples > 0 ? sumLinear / totalSamples : 0.0;

            var warnings = new List<string>();
            if (isBt) warnings.Add("bluetooth_mic_detected_D024_warning");
            if (durationMs < 400.0) warnings.Add("duration_under_400ms");
            if (clipped > 0 || peakDbfs >= -0.5) warnings.Add($"clipping_detected_{clipped}_samples");
            if (rmsDbfs < -55.0) warnings.Add("very_low_rms_below_minus55dbfs");
            if (droppedChunks > 0) warnings.Add($"dropped_chunks_{droppedChunks}");
            if (!speechDetected) warnings.Add("no_speech_above_threshold_detected");
            if (stopReason == "MaxDuration") warnings.Add("max_duration_reached");

            string sha256Hex;
            await using (FileStream fs = File.OpenRead(outputWavPath))
            {
                byte[] hash = await SHA256.HashDataAsync(fs, CancellationToken.None);
                sha256Hex = Convert.ToHexStringLower(hash);
            }

            long effectiveFirstCb = Interlocked.Read(ref firstCallbackQpc);
            var timestamps = new AudioStageTimestamps
            {
                CaptureStartedQpc = captureStartedQpc,
                FirstCallbackQpc = effectiveFirstCb,
                CaptureStoppedQpc = captureStoppedQpc,
                WavFinalizedQpc = wavFinalizedQpc,
                FirstCallbackLatencyMs = effectiveFirstCb > 0 ? Math.Round((effectiveFirstCb - captureStartedQpc) * qpcToMs, 3) : -1,
                FinalizeLatencyMs = Math.Round((wavFinalizedQpc - captureStoppedQpc) * qpcToMs, 3),
                MaxCallbackIntervalMs = Math.Round(Interlocked.Read(ref maxCallbackDeltaQpc) * qpcToMs, 3),
                DroppedChunks = droppedChunks
            };

            return new CaptureResult(
                WavFullPath: outputWavPath,
                WavSha256: sha256Hex,
                SampleRateHz: TargetSampleRate,
                Channels: TargetChannels,
                BitsPerSample: TargetBitsPerSample,
                DurationMs: Math.Round(durationMs, 2),
                PrerollIncludedMs: Math.Round(prerollIncludedActualMs, 2),
                PeakDbfs: Math.Round(peakDbfs, 2),
                RmsDbfs: Math.Round(rmsDbfs, 2),
                DcOffset: Math.Round(dcOffset, 6),
                ClippedSamples: clipped,
                DeviceFriendlyName: friendlyName,
                IsBluetoothWarning: isBt,
                QualityWarnings: warnings,
                Timestamps: timestamps,
                StopReason: stopReason);
        }
        catch
        {
            try { capture.StopRecording(); } catch { }
            try { await consumerTask; } catch { }
            throw;
        }
    }

    /// <summary>
    /// Arms WASAPI capture into an in-memory 2-second ring buffer (zero disk writes while armed),
    /// transitions to active recording when startTrigger fires, and stops when stopTrigger fires.
    /// Audio thread only copies bytes into a bounded non-blocking channel (never blocks on I/O).
    /// </summary>
    public static async Task<CaptureResult> CaptureUtteranceAsync(
        string outputWavPath,
        int? deviceIndex,
        double preRollMsToInclude,
        Task startRecordingSignal,
        Task stopRecordingSignal,
        CancellationToken cancellationToken)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDeviceCollection endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
        if (endpoints.Count == 0)
        {
            throw new InvalidOperationException("No active WASAPI microphone capture endpoints found.");
        }

        using MMDevice selectedDevice = deviceIndex.HasValue
            ? endpoints[deviceIndex.Value]
            : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);

        string friendlyName = selectedDevice.FriendlyName;
        bool isBt = IsBluetoothEndpointName(friendlyName);

        using WasapiRecorder capture = new WasapiRecorderBuilder()
            .WithDevice(selectedDevice)
            .WithSharedMode()
            .WithEventSync()
            .WithBufferLength(20)
            .WithMmcssThreadPriority("Audio")
            .Build();
        WaveFormat sourceFormat = capture.WaveFormat;

        // Bounded non-blocking channel so the real-time WASAPI thread never blocks or allocates unbounded memory.
        var channel = Channel.CreateBounded<RawCallbackChunk>(new BoundedChannelOptions(512)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        long captureStartedQpc = Stopwatch.GetTimestamp();
        long firstCallbackQpc = 0;
        long previousCallbackQpc = 0;
        long maxCallbackDeltaQpc = 0;
        int droppedChunks = 0;

        capture.DataAvailable += (ReadOnlySpan<byte> data, AudioClientBufferFlags _, long _, long _) =>
        {
            long nowQpc = Stopwatch.GetTimestamp();
            if (Interlocked.CompareExchange(ref firstCallbackQpc, nowQpc, 0) == 0)
            {
                previousCallbackQpc = nowQpc;
            }
            else
            {
                long delta = nowQpc - previousCallbackQpc;
                previousCallbackQpc = nowQpc;
                long currentMax = Interlocked.Read(ref maxCallbackDeltaQpc);
                while (delta > currentMax)
                {
                    long prev = Interlocked.CompareExchange(ref maxCallbackDeltaQpc, delta, currentMax);
                    if (prev == currentMax)
                        break;
                    currentMax = prev;
                }
            }

            if (data.IsEmpty)
            {
                return;
            }

            byte[] copy = data.ToArray();
            if (!channel.Writer.TryWrite(new RawCallbackChunk(copy, copy.Length, nowQpc)))
            {
                Interlocked.Increment(ref droppedChunks);
            }
        };

        capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
            {
                channel.Writer.TryComplete(args.Exception);
            }
            else
            {
                channel.Writer.TryComplete();
            }
        };

        int maxPreRollSamples = TargetSampleRate * MaxPreRollSeconds;
        int requestedPreRollSamples = Math.Clamp(
            (int)Math.Round(preRollMsToInclude / 1000.0 * TargetSampleRate),
            0,
            maxPreRollSamples);

        var preRollRing = new short[maxPreRollSamples];
        int preRollWriteIdx = 0;
        int preRollCount = 0;

        var recordedSamples = new List<short>(TargetSampleRate * 10);
        int actualPreRollSamplesFlushed = 0;
        int recordingState = 0; // 0 = armed (memory ring only), 1 = active recording

        var resampler = new StreamingMonoResampler(sourceFormat, TargetSampleRate, StreamingResamplerMode.WdlSinc64);
        var chunkPcmScratch = new List<short>(2048);

        Task consumerTask = Task.Run(async () =>
        {
            await foreach (RawCallbackChunk chunk in channel.Reader.ReadAllAsync(cancellationToken))
            {
                chunkPcmScratch.Clear();
                resampler.ProcessChunkIntoPcm16List(chunk.Buffer, chunk.BytesRecorded, chunkPcmScratch);
                bool active = Volatile.Read(ref recordingState) == 1;

                if (!active)
                {
                    if (maxPreRollSamples > 0)
                    {
                        for (int i = 0; i < chunkPcmScratch.Count; i++)
                        {
                            preRollRing[preRollWriteIdx] = chunkPcmScratch[i];
                            preRollWriteIdx = (preRollWriteIdx + 1) % maxPreRollSamples;
                            if (preRollCount < maxPreRollSamples)
                            {
                                preRollCount++;
                            }
                        }
                    }
                }
                else
                {
                    if (actualPreRollSamplesFlushed == 0 && requestedPreRollSamples > 0 && preRollCount > 0)
                    {
                        int toCopy = Math.Min(requestedPreRollSamples, preRollCount);
                        int startIdx = (preRollWriteIdx - toCopy + maxPreRollSamples) % maxPreRollSamples;
                        for (int i = 0; i < toCopy; i++)
                        {
                            recordedSamples.Add(preRollRing[(startIdx + i) % maxPreRollSamples]);
                        }
                        actualPreRollSamplesFlushed = toCopy;
                        preRollCount = 0;
                    }

                    recordedSamples.AddRange(chunkPcmScratch);
                }
            }

            if (Volatile.Read(ref recordingState) == 1)
            {
                chunkPcmScratch.Clear();
                resampler.FlushIntoPcm16List(chunkPcmScratch);
                if (chunkPcmScratch.Count > 0)
                {
                    recordedSamples.AddRange(chunkPcmScratch);
                }
            }
            resampler.Reset();
        }, cancellationToken);

        capture.StartRecording();

        await startRecordingSignal.WaitAsync(cancellationToken);
        Volatile.Write(ref recordingState, 1);

        await stopRecordingSignal.WaitAsync(cancellationToken);
        long captureStoppedQpc = Stopwatch.GetTimestamp();
        capture.StopRecording();

        await consumerTask;

        string? parentDir = Path.GetDirectoryName(outputWavPath);
        if (!string.IsNullOrEmpty(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var targetWaveFormat = new WaveFormat(TargetSampleRate, TargetBitsPerSample, TargetChannels);
        using (var writer = new WaveFileWriter(outputWavPath, targetWaveFormat))
        {
            short[] finalSamples = recordedSamples.ToArray();
            writer.WriteSamples(finalSamples, 0, finalSamples.Length);
            writer.Flush();
        }

        long wavFinalizedQpc = Stopwatch.GetTimestamp();

        // Compute deterministic post-capture quality & integrity metrics
        double sumSquares = 0.0;
        double sumLinear = 0.0;
        double maxAbs = 0.0;
        int clipped = 0;
        int totalSamples = recordedSamples.Count;

        for (int i = 0; i < totalSamples; i++)
        {
            short s = recordedSamples[i];
            if (s <= -32760 || s >= 32760)
            {
                clipped++;
            }

            double norm = s / 32768.0;
            double abs = Math.Abs(norm);
            if (abs > maxAbs)
            {
                maxAbs = abs;
            }
            sumLinear += norm;
            sumSquares += norm * norm;
        }

        double durationMs = totalSamples * 1000.0 / TargetSampleRate;
        double prerollIncludedActualMs = actualPreRollSamplesFlushed * 1000.0 / TargetSampleRate;
        double peakDbfs = maxAbs > 1e-9 ? 20.0 * Math.Log10(maxAbs) : -100.0;
        double rms = totalSamples > 0 ? Math.Sqrt(sumSquares / totalSamples) : 0.0;
        double rmsDbfs = rms > 1e-9 ? 20.0 * Math.Log10(rms) : -100.0;
        double dcOffset = totalSamples > 0 ? sumLinear / totalSamples : 0.0;

        var warnings = new List<string>();
        if (isBt)
        {
            warnings.Add("bluetooth_mic_detected_D024_warning");
        }
        if (durationMs < 400.0)
        {
            warnings.Add("duration_under_400ms");
        }
        if (clipped > 0 || peakDbfs >= -0.5)
        {
            warnings.Add($"clipping_detected_{clipped}_samples");
        }
        if (rmsDbfs < -55.0)
        {
            warnings.Add("very_low_rms_below_minus55dbfs");
        }
        if (droppedChunks > 0)
        {
            warnings.Add($"dropped_chunks_{droppedChunks}");
        }

        string sha256Hex;
        await using (FileStream fs = File.OpenRead(outputWavPath))
        {
            byte[] hash = await SHA256.HashDataAsync(fs, cancellationToken);
            sha256Hex = Convert.ToHexStringLower(hash);
        }

        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        long effectiveFirstCb = Interlocked.Read(ref firstCallbackQpc);
        var timestamps = new AudioStageTimestamps
        {
            CaptureStartedQpc = captureStartedQpc,
            FirstCallbackQpc = effectiveFirstCb,
            CaptureStoppedQpc = captureStoppedQpc,
            WavFinalizedQpc = wavFinalizedQpc,
            FirstCallbackLatencyMs = effectiveFirstCb > 0 ? Math.Round((effectiveFirstCb - captureStartedQpc) * qpcToMs, 3) : -1,
            FinalizeLatencyMs = Math.Round((wavFinalizedQpc - captureStoppedQpc) * qpcToMs, 3),
            MaxCallbackIntervalMs = Math.Round(Interlocked.Read(ref maxCallbackDeltaQpc) * qpcToMs, 3),
            DroppedChunks = droppedChunks
        };

        return new CaptureResult(
            WavFullPath: outputWavPath,
            WavSha256: sha256Hex,
            SampleRateHz: TargetSampleRate,
            Channels: TargetChannels,
            BitsPerSample: TargetBitsPerSample,
            DurationMs: Math.Round(durationMs, 2),
            PrerollIncludedMs: Math.Round(prerollIncludedActualMs, 2),
            PeakDbfs: Math.Round(peakDbfs, 2),
            RmsDbfs: Math.Round(rmsDbfs, 2),
            DcOffset: Math.Round(dcOffset, 6),
            ClippedSamples: clipped,
            DeviceFriendlyName: friendlyName,
            IsBluetoothWarning: isBt,
            QualityWarnings: warnings,
            Timestamps: timestamps);
    }

    public static async Task PlayWavAsync(string wavPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var reader = new WaveFileReader(wavPath);
        using WasapiPlayer output = await new WasapiPlayerBuilder()
            .WithDefaultDeviceStreamRouting()
            .WithSharedMode()
            .WithEventSync()
            .WithLatency(50)
            .BuildAsync()
            .WaitAsync(cancellationToken);

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnPlaybackStopped(object? _, StoppedEventArgs args)
        {
            if (args.Exception is not null)
                tcs.TrySetException(args.Exception);
            else
                tcs.TrySetResult();
        }

        output.PlaybackStopped += OnPlaybackStopped;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Init(reader);
            output.Play();
            using CancellationTokenRegistration reg = cancellationToken.Register(() =>
            {
                try
                {
                    output.Stop();
                }
                catch
                {
                    // Device may already be stopped or disconnected during cancellation.
                }
                tcs.TrySetCanceled(cancellationToken);
            });
            await tcs.Task;
        }
        finally
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                output.Stop();
            }
            catch
            {
                // Ignore stop errors during cleanup/disposal.
            }
        }
    }

    private static string? TryGetDefaultId(MMDeviceEnumerator enumerator, Role role)
    {
        try
        {
            using MMDevice d = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
            return d.ID;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsBluetoothEndpointName(string friendlyName)
    {
        return friendlyName.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
            || friendlyName.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase)
            || friendlyName.Contains("Mains libres", StringComparison.OrdinalIgnoreCase)
            || friendlyName.Contains("Freisprech", StringComparison.OrdinalIgnoreCase);
    }
}
