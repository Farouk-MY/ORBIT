using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Text.Json;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace Orbit.P009.Harness;

public sealed record WorkerTrialRequest(
    int TrialId,
    long ExpectedEpoch,
    TargetMechanism Mechanism,
    long ExpectedTopHwnd,
    long TargetEditHwnd,
    int ExpectedTargetPid,
    long ExpectedProcessStartTicksUtc,
    int IntervalMs,
    int MaxRunMs,
    bool AllowHarnessSendInput,
    bool IsExplicitSensitiveTaint = false,
    bool IsCommitOrConsequentialIntent = false,
    InputPayloadClass? LlmSuggestedClass = null,
    string? ExplicitFieldMetadataLabel = null,
    string? TrustedAutocompleteAttribute = null,
    TargetSurfaceKind SurfaceKind = TargetSurfaceKind.DesktopWin32Harness,
    string SamplePayload = "a");

public sealed record WorkerTrialResult(
    int TrialId,
    int ActionsSent,
    string AbortReason,
    string InFlightOutcomeStatus,
    long FirstSendQpc,
    long LastSendQpc,
    long WorkerExitQpc);

public static class InputWorkerAndDummies
{
    public static async Task<int> RunInputWorkerServerAsync(string sessionId, string workerPipeName, string launchSecret, int timeoutSeconds = ProcessSafetyGuards.HardRunTimeoutSeconds)
    {
        int clampedTimeout = Math.Clamp(timeoutSeconds, 60, 600);
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout(clampedTimeout);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(clampedTimeout - 5));

        string mmfName = $"Local\\OrbitP009Lease_{sessionId}";
        string evtName = $"Local\\OrbitP009Revoke_{sessionId}";

        // Opened ReadWrite so UiaValuePatternAdapter watchdog can record WorkerSelfTerminatedOnHang/WorkerSelfTerminateQpc
        using var mmf = MemoryMappedFile.OpenExisting(mmfName, MemoryMappedFileRights.ReadWrite);
        using MemoryMappedViewAccessor accessor = mmf.CreateViewAccessor(0, SharedBlockSize(), MemoryMappedFileAccess.ReadWrite);
        nint rawAddr = AcquireAccessorAddr(accessor);

        try
        {
            VerifySharedBlockHeader(rawAddr);

            using EventWaitHandle revokeEvent = EventWaitHandle.OpenExisting(evtName);
            await using NamedPipeServerStream server = ProcessSafetyGuards.CreateCurrentUserOnlyPipeServer(workerPipeName, maxInstances: 2);
            await server.WaitForConnectionAsync(cts.Token);

            while (server.IsConnected && !cts.IsCancellationRequested)
            {
                IpcEnvelope? env = await FramedPipeProtocol.ReceiveAsync(server, cts.Token);
                if (env is null)
                {
                    break;
                }

                if (!string.Equals(env.Secret, launchSecret, StringComparison.Ordinal))
                {
                    server.Disconnect();
                    break;
                }

                if (env.Type == "Shutdown")
                {
                    await FramedPipeProtocol.SendAsync(server, "ShutdownAck", new { ok = true }, launchSecret, Stopwatch.GetTimestamp(), CancellationToken.None);
                    return 0;
                }

                if (env.Type == "RunTrial")
                {
                    WorkerTrialRequest req = JsonSerializer.Deserialize<WorkerTrialRequest>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
                    WorkerTrialResult result = DispatchTrialExecution(rawAddr, revokeEvent, req);
                    await FramedPipeProtocol.SendAsync(server, "RunTrialAck", result, launchSecret, Stopwatch.GetTimestamp(), cts.Token);
                }
            }

            return 0;
        }
        finally
        {
            accessor.SafeMemoryMappedViewHandle.ReleasePointer();
        }
    }

    private static unsafe int SharedBlockSize() => sizeof(SharedLeaseBlock);

    private static unsafe nint AcquireAccessorAddr(MemoryMappedViewAccessor accessor)
    {
        byte* rawPtr = null;
        accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref rawPtr);
        return (nint)rawPtr;
    }

    private static unsafe void VerifySharedBlockHeader(nint rawAddr)
    {
        var block = (SharedLeaseBlock*)rawAddr;
        if (block->Magic != SharedLeaseBlock.ExpectedMagic || block->SchemaVersion != SharedLeaseBlock.CurrentSchemaVersion)
        {
            throw new InvalidDataException("SharedLeaseBlock magic/schema mismatch.");
        }
    }

    private static WorkerTrialResult DispatchTrialExecution(
        nint rawAddr,
        EventWaitHandle revokeEvent,
        WorkerTrialRequest req)
    {
        // Deterministic Broker-owned classification & authorization gate BEFORE any input or target call!
        BrokerClassificationDecision decision = BrokerInputClassifier.EvaluateFailClosed(new BrokerClassificationRequest(
            PayloadText: req.SamplePayload,
            IsExplicitSensitiveTaint: req.IsExplicitSensitiveTaint,
            IsCommitOrConsequentialIntent: req.IsCommitOrConsequentialIntent,
            LlmSuggestedClass: req.LlmSuggestedClass,
            AllowClassBSendInputFallback: req.AllowHarnessSendInput,
            RequestedMechanism: req.Mechanism,
            TargetPid: req.ExpectedTargetPid > 0 ? (uint)req.ExpectedTargetPid : 0,
            ExpectedProcessStartTicksUtc: req.ExpectedProcessStartTicksUtc,
            ExpectedTopHwnd: req.ExpectedTopHwnd,
            TargetEditHwnd: req.TargetEditHwnd,
            ExplicitFieldMetadataLabel: req.ExplicitFieldMetadataLabel,
            TrustedAutocompleteAttribute: req.TrustedAutocompleteAttribute,
            SurfaceKind: req.SurfaceKind));

        if (!decision.AuthorizedForExecution)
        {
            return new WorkerTrialResult(
                TrialId: req.TrialId,
                ActionsSent: 0,
                AbortReason: decision.ReasonCode,
                InFlightOutcomeStatus: "FailedClosedPreAction",
                FirstSendQpc: 0,
                LastSendQpc: 0,
                WorkerExitQpc: Stopwatch.GetTimestamp());
        }

        return req.Mechanism switch
        {
            TargetMechanism.HarnessSendInput => ExecuteHarnessSendInputLoop(rawAddr, revokeEvent, req),
            TargetMechanism.Win32EmReplaceSel => ExecuteEmReplaceSelLoop(rawAddr, revokeEvent, req),
            TargetMechanism.UiaValuePattern => UiaValuePatternAdapter.ExecuteStreamingLoopOnMta(rawAddr, revokeEvent, req),
            _ => new WorkerTrialResult(req.TrialId, 0, "UnsupportedTargetMechanism", "FailedClosedPreAction", 0, 0, Stopwatch.GetTimestamp())
        };
    }

    private static unsafe WorkerTrialResult ExecuteEmReplaceSelLoop(
        nint rawAddr,
        EventWaitHandle revokeEvent,
        WorkerTrialRequest req)
    {
        int actionsSent = 0;
        long firstSendQpc = 0;
        long lastSendQpc = 0;
        string abortReason = "TrialMaxRunReached";
        string inFlightStatus = "CleanlyStopped";

        long startQpc = Stopwatch.GetTimestamp();
        long maxRunTicks = (long)(Math.Clamp(req.MaxRunMs, 20, 10_000) / 1000.0 * Stopwatch.Frequency);
        int intervalMs = Math.Clamp(req.IntervalMs, 1, 50);

        HWND topHwnd = (HWND)(nint)req.ExpectedTopHwnd;
        HWND editHwnd = (HWND)(nint)req.TargetEditHwnd;

        while (true)
        {
            long nowQpc = Stopwatch.GetTimestamp();
            if (nowQpc - startQpc >= maxRunTicks)
            {
                abortReason = "TrialMaxRunReached";
                break;
            }

            char letter = (char)('a' + (actionsSent % 26));
            TargetWriteAttemptOutcome outcome = Win32EmReplaceSelAdapter.TryWriteSingleCharWithPostcondition(
                sharedBlockAddr: rawAddr,
                revokeEvent: revokeEvent,
                expectedEpoch: req.ExpectedEpoch,
                expectedPid: (uint)req.ExpectedTargetPid,
                expectedStartTicksUtc: req.ExpectedProcessStartTicksUtc,
                expectedTopHwnd: topHwnd,
                targetEditHwnd: editHwnd,
                harmlessLetter: letter);

            if (outcome.SentQpc > 0)
            {
                if (actionsSent == 0)
                {
                    firstSendQpc = outcome.SentQpc;
                }
                lastSendQpc = outcome.SentQpc;
                actionsSent++;
            }

            if (outcome.InFlightOutcomeUncertain)
            {
                inFlightStatus = "InFlightAtHalt_OutcomeUncertain";
            }

            if (!outcome.Succeeded || outcome.HaltedOrRevoked)
            {
                abortReason = string.IsNullOrEmpty(outcome.AbortReason) ? "BrokerRevokeObserved" : outcome.AbortReason;
                break;
            }

            if (revokeEvent.WaitOne(intervalMs))
            {
                abortReason = "BrokerRevokeSignalSet";
                break;
            }
        }

        return new WorkerTrialResult(
            TrialId: req.TrialId,
            ActionsSent: actionsSent,
            AbortReason: abortReason,
            InFlightOutcomeStatus: inFlightStatus,
            FirstSendQpc: firstSendQpc,
            LastSendQpc: lastSendQpc,
            WorkerExitQpc: Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Isolated scratch-harness SendInput loop used strictly for:
    /// - Core emergency-stop latency suites (Suites A–D) into dedicated ScratchWindow only, and
    /// - Diagnostic F (quantifying the irreducible 1-char win32k focus-switch race).
    /// Disabled by default in ORBIT product policy unless AllowHarnessSendInput is explicitly set for harness testing.
    /// </summary>
    private static unsafe WorkerTrialResult ExecuteHarnessSendInputLoop(
        nint rawAddr,
        EventWaitHandle revokeEvent,
        WorkerTrialRequest req)
    {
        var block = (SharedLeaseBlock*)rawAddr;
        int keysSent = 0;
        long firstSendQpc = 0;
        long lastSendQpc = 0;
        string abortReason = "TrialMaxRunReached";

        long startQpc = Stopwatch.GetTimestamp();
        long maxRunTicks = (long)(Math.Clamp(req.MaxRunMs, 20, 10_000) / 1000.0 * Stopwatch.Frequency);
        int intervalMs = Math.Clamp(req.IntervalMs, 1, 50);

        while (true)
        {
            long nowQpc = Stopwatch.GetTimestamp();
            if (nowQpc - startQpc >= maxRunTicks)
            {
                abortReason = "TrialMaxRunReached";
                break;
            }

            if (Volatile.Read(ref block->ActiveFlag) != 1)
            {
                abortReason = "BrokerLeaseInactive";
                break;
            }
            if (Volatile.Read(ref block->LeaseEpoch) != req.ExpectedEpoch)
            {
                abortReason = "BrokerEpochChanged";
                break;
            }
            if (nowQpc >= Volatile.Read(ref block->ExpiryQpc))
            {
                abortReason = "BrokerLeaseExpired";
                break;
            }

            if (req.ExpectedTargetPid <= 0 || ProcessSafetyGuards.IsProcessElevatedOrInaccessible((uint)req.ExpectedTargetPid))
            {
                abortReason = "TargetPidElevatedOrInaccessible";
                break;
            }

            HWND fg = PInvoke.GetForegroundWindow();
            long fgVal = (nint)fg.Value;
            if (fg.IsNull || (fgVal != req.ExpectedTopHwnd && fgVal != req.TargetEditHwnd))
            {
                abortReason = "ForegroundHwndMismatch";
                break;
            }

            uint fgPid = 0;
            PInvoke.GetWindowThreadProcessId(fg, &fgPid);
            if (fgPid != (uint)req.ExpectedTargetPid)
            {
                abortReason = "ForegroundPidMismatch";
                break;
            }

            if (ProcessSafetyGuards.IsProcessElevatedOrInaccessible(fgPid))
            {
                abortReason = "ForegroundElevatedOrInaccessible";
                break;
            }

            if (Volatile.Read(ref block->ActiveFlag) != 1 || Volatile.Read(ref block->LeaseEpoch) != req.ExpectedEpoch)
            {
                abortReason = "BrokerLeaseRevokedPreSend";
                break;
            }

            ushort vkLetter = (ushort)('A' + (keysSent % 26));
            long issueQpc = Stopwatch.GetTimestamp();
            Win32EmReplaceSelAdapter.RecordWorkerIssueQpc(block, issueQpc);
            SendSingleHarmlessLetterPair(vkLetter);
            if (keysSent == 0)
            {
                firstSendQpc = issueQpc;
            }
            lastSendQpc = issueQpc;
            keysSent++;

            if (revokeEvent.WaitOne(intervalMs))
            {
                abortReason = "BrokerRevokeSignalSet";
                break;
            }
        }

        return new WorkerTrialResult(
            TrialId: req.TrialId,
            ActionsSent: keysSent,
            AbortReason: abortReason,
            InFlightOutcomeStatus: "CleanlyStopped",
            FirstSendQpc: firstSendQpc,
            LastSendQpc: lastSendQpc,
            WorkerExitQpc: Stopwatch.GetTimestamp());
    }

    private static unsafe void SendSingleHarmlessLetterPair(ushort vkAsciiUpperLetter)
    {
        if (vkAsciiUpperLetter < 0x41 || vkAsciiUpperLetter > 0x5A)
        {
            throw new InvalidOperationException($"SAFETY ABORT: Refusing to send non-letter VK 0x{vkAsciiUpperLetter:X2}.");
        }

        INPUT* inputs = stackalloc INPUT[2];
        inputs[0] = new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = (VIRTUAL_KEY)vkAsciiUpperLetter,
                    wScan = 0,
                    dwFlags = 0,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };
        inputs[1] = new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = (VIRTUAL_KEY)vkAsciiUpperLetter,
                    wScan = 0,
                    dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = 0
                }
            }
        };

        PInvoke.SendInput(2, inputs, sizeof(INPUT));
    }

    public static async Task<int> RunMockAudioAsync(string sessionId, string controlPipeName, string launchSecret)
    {
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(55));

        string brokerPipeName = $"orbit-p009-broker-{sessionId}";
        await using var brokerClient = new NamedPipeClientStream(".", brokerPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await brokerClient.ConnectAsync(5000, cts.Token);

        await using NamedPipeServerStream controlServer = ProcessSafetyGuards.CreateCurrentUserOnlyPipeServer(controlPipeName, maxInstances: 2);
        await controlServer.WaitForConnectionAsync(cts.Token);

        while (controlServer.IsConnected && !cts.IsCancellationRequested)
        {
            IpcEnvelope? env = await FramedPipeProtocol.ReceiveAsync(controlServer, cts.Token);
            if (env is null)
            {
                break;
            }
            if (!string.Equals(env.Secret, launchSecret, StringComparison.Ordinal))
            {
                controlServer.Disconnect();
                break;
            }

            if (env.Type == "Shutdown")
            {
                await FramedPipeProtocol.SendAsync(controlServer, "ShutdownAck", new { ok = true }, launchSecret, Stopwatch.GetTimestamp(), CancellationToken.None);
                return 0;
            }

            if (env.Type == "TriggerSpokenStop")
            {
                HaltPayload req = JsonSerializer.Deserialize<HaltPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
                long sentQpc = Stopwatch.GetTimestamp();
                await FramedPipeProtocol.SendAsync(
                    brokerClient,
                    "Halt",
                    new HaltPayload(req.TrialId, "MockAudio_LocalStopKWS", sentQpc),
                    launchSecret,
                    sentQpc,
                    cts.Token);
                IpcEnvelope? brokerAck = await FramedPipeProtocol.ReceiveAsync(brokerClient, cts.Token);
                await FramedPipeProtocol.SendAsync(
                    controlServer,
                    "TriggerSpokenStopAck",
                    new { sentQpc, brokerAckReceived = brokerAck is not null },
                    launchSecret,
                    Stopwatch.GetTimestamp(),
                    cts.Token);
            }
        }

        return 0;
    }

    public static async Task<int> RunDummyProcessAsync(string sessionId, string roleName, string launchSecret)
    {
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(55));

        string brokerPipeName = $"orbit-p009-broker-{sessionId}";
        await using var brokerClient = new NamedPipeClientStream(".", brokerPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await brokerClient.ConnectAsync(5000, cts.Token);

        await FramedPipeProtocol.SendAsync(brokerClient, "Ping", new { roleName }, launchSecret, Stopwatch.GetTimestamp(), cts.Token);
        _ = await FramedPipeProtocol.ReceiveAsync(brokerClient, cts.Token);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(52), cts.Token);
        }
        catch (OperationCanceledException)
        {
        }

        return 0;
    }
}
