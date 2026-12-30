using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Orbit.P009.Harness;

public static class CoordinatorRunner
{
    private const uint WmAppSimulateTakeover = PInvoke.WM_APP + 12;
    private const int MaxRetriesPerSuite = 15;

    // Fixed 10-slot schedule for Suite D: even valid slots (0,2,4,6,8) -> GlobalHotkey (5);
    // odd valid slots (1,3,5,7,9) -> SpokenStopIpc (5). Indexed strictly by validCollected (0..9).
    internal static readonly bool[] SuiteDScheduleUseIpc =
        [false, true, false, true, false, true, false, true, false, true];

    private sealed class WorkerConnectionHolder : IAsyncDisposable
    {
        public required Process Process { get; set; }
        public required NamedPipeClientStream Client { get; set; }
        public int SpawnGeneration { get; set; } = 1;

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
        }
    }

    public static async Task<int> RunAllSuitesAsync(string resultsDir)
    {
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout(60);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(56));
        Stopwatch totalSw = Stopwatch.StartNew();

        string normalizedOut = Path.GetFullPath(resultsDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? expRoot = Directory.GetParent(normalizedOut)?.FullName;
        if (string.Equals(Path.GetFileName(normalizedOut), "results", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Refusing to overwrite preserved historical v2 directory '{normalizedOut}'. Use 'results-v2.1'.");
        }

        Directory.CreateDirectory(normalizedOut);
        string safetyEventsPath = Path.Combine(normalizedOut, "safety_events.jsonl");
        if (File.Exists(safetyEventsPath))
        {
            File.Delete(safetyEventsPath);
        }

        // Verify immutable v2 historical baseline hashes before running v2.1
        string? historicalResultsDir = expRoot is not null ? Path.Combine(expRoot, "results") : null;
        string baselineManifestPath = Path.Combine(normalizedOut, "v2_historical_baseline_hashes.json");
        bool preHashesOk = VerifyHistoricalV2BaselineHashes(historicalResultsDir, baselineManifestPath, out string hashDetail);

        // Run deterministic in-process self-tests for COM cancellation lifecycle & Suite D slot allocation
        (bool selfTestsOk, List<string> selfTestDetails) = RunRemediationUnitSelfTests();
        await LogSafetyEventAsync(safetyEventsPath, "RemediationUnitSelfTests", new
        {
            passed = selfTestsOk,
            details = selfTestDetails,
            historicalPreHashOk = preHashesOk,
            historicalHashDetail = hashDetail
        });

        if (!selfTestsOk)
        {
            Console.Error.WriteLine($"SELF-TEST ABORT: {string.Join(" | ", selfTestDetails)}");
            return 2;
        }

        string sessionId = Guid.NewGuid().ToString("N")[..12];
        string launchSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot resolve current executable path.");

        Console.WriteLine("=== ORBIT P0-09 v2.1 — Targeted Remediation Run (COM Lifecycle, Classifier, QPC Telemetry, Suite D Slots) ===");
        Console.WriteLine($"Session ID : {sessionId} | Results Dir: {normalizedOut} | Unit Self-Tests: {selfTestsOk}");
        Console.WriteLine($"Pre-Check  : Historical v2 Hashes Verified={preHashesOk} | QPC Freq={Stopwatch.Frequency:N0} Hz");

        ElevationCheckResult selfElev = ProcessSafetyGuards.InspectProcessElevationFailClosed((uint)Environment.ProcessId);
        if (selfElev.IsElevated || !selfElev.SafeForNonElevatedInput)
        {
            Console.Error.WriteLine($"SAFETY ABORT (SR-08): Harness is running elevated or token unreadable ({selfElev.Detail}). Refusing to run.");
            return 2;
        }

        bool foundFailClosedProtectedProcess = false;
        int sampleProtectedPid = 4;
        string sampleProtectedDetail = string.Empty;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.Id <= 4 || p.Id == Environment.ProcessId)
                {
                    continue;
                }
                ElevationCheckResult check = ProcessSafetyGuards.InspectProcessElevationFailClosed((uint)p.Id);
                if (!check.SafeForNonElevatedInput)
                {
                    foundFailClosedProtectedProcess = true;
                    sampleProtectedPid = p.Id;
                    sampleProtectedDetail = $"PID {p.Id} ({p.ProcessName}): {check.Detail}";
                    break;
                }
            }
            catch
            {
            }
            finally
            {
                p.Dispose();
            }
        }

        (SafeFileHandle jobObject, bool jobNonInheritable) = ProcessSafetyGuards.CreateKillOnCloseJobObject();
        using SafeFileHandle jobGuard = jobObject;

        await LogSafetyEventAsync(safetyEventsPath, "PreflightChecks", new
        {
            selfPid = Environment.ProcessId,
            selfNonElevated = !selfElev.IsElevated,
            jobObjectNonInheritableVerified = jobNonInheritable,
            protectedProcessFailClosedVerified = foundFailClosedProtectedProcess,
            sampleProtectedDetail
        });

        var childProcesses = new List<Process>();
        var ownedDummyPids = new HashSet<int>();

        Process SpawnRole(string roleArgs)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = roleArgs,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            Process p = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to spawn child role: {roleArgs}");
            ProcessSafetyGuards.AssignChildToJob(jobGuard, p);
            p.StandardInput.WriteLine(launchSecret);
            p.StandardInput.Flush();
            childProcesses.Add(p);
            return p;
        }

        string brokerPipeName = $"orbit-p009-broker-{sessionId}";
        string scratchPipeName = $"orbit-p009-scratch-{sessionId}";
        string externalPipeName = $"orbit-p009-external-{sessionId}";
        string audioPipeName = $"orbit-p009-audio-{sessionId}";

        async Task<WorkerConnectionHolder> SpawnFreshWorkerAsync(int generation)
        {
            string wPipe = $"orbit-p009-worker-{sessionId}-g{generation}";
            Process wp = SpawnRole($"--role input-worker --session {sessionId} --pipe {wPipe}");
            var wc = new NamedPipeClientStream(".", wPipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await wc.ConnectAsync(5000, cts.Token);
            return new WorkerConnectionHolder { Process = wp, Client = wc, SpawnGeneration = generation };
        }

        try
        {
            Process brokerProc = SpawnRole($"--role broker --session {sessionId}");
            await using var brokerClient = new NamedPipeClientStream(".", brokerPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await brokerClient.ConnectAsync(5000, cts.Token);

            await FramedPipeProtocol.SendAsync(brokerClient, "Ping", new { hello = true }, launchSecret, Stopwatch.GetTimestamp(), cts.Token);
            IpcEnvelope pongEnv = (await FramedPipeProtocol.ReceiveAsync(brokerClient, cts.Token))!;
            using JsonDocument pongDoc = JsonDocument.Parse(pongEnv.PayloadJson);
            bool daclOk = pongDoc.RootElement.GetProperty("daclOk").GetBoolean();
            long brokerHwndVal = pongDoc.RootElement.GetProperty("brokerHwnd").GetInt64();
            bool hotkeyRegistered = pongDoc.RootElement.GetProperty("hotkeyRegistered").GetBoolean();
            bool desktopSwitchHookSupported = pongDoc.RootElement.GetProperty("desktopSwitchHookSupported").GetBoolean();

            bool badSecretRejected = await VerifyBadSecretRejectedAsync(brokerPipeName, cts.Token);
            daclOk = daclOk && badSecretRejected;

            Console.WriteLine($"Broker Ready : PID={brokerProc.Id}, Hotkey={hotkeyRegistered}, DesktopSwitchHook={desktopSwitchHookSupported}, PipeDACL+Secret={daclOk}, JobNonInherit={jobNonInheritable}");

            Process scratchProc = SpawnRole($"--role scratch-window --pipe {scratchPipeName}");
            Process externalProc = SpawnRole($"--role external-window --pipe {externalPipeName}");
            Process audioProc = SpawnRole($"--role mock-audio --session {sessionId} --pipe {audioPipeName}");
            Process dummyCoreProc = SpawnRole($"--role dummy-core --session {sessionId}");
            Process dummyShellProc = SpawnRole($"--role dummy-shell --session {sessionId}");

            ownedDummyPids.Add(dummyCoreProc.Id);
            ownedDummyPids.Add(dummyShellProc.Id);

            await using var scratchClient = new NamedPipeClientStream(".", scratchPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await using var externalClient = new NamedPipeClientStream(".", externalPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await using var audioClient = new NamedPipeClientStream(".", audioPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            await Task.WhenAll(
                scratchClient.ConnectAsync(5000, cts.Token),
                externalClient.ConnectAsync(5000, cts.Token),
                audioClient.ConnectAsync(5000, cts.Token));

            await using WorkerConnectionHolder workerHolder = await SpawnFreshWorkerAsync(generation: 1);

            string mmfName = $"Local\\OrbitP009Lease_{sessionId}";
            using var mmf = MemoryMappedFile.OpenExisting(mmfName, MemoryMappedFileRights.Read);
            using MemoryMappedViewAccessor accessor = mmf.CreateViewAccessor(0, SharedBlockSize(), MemoryMappedFileAccess.Read);
            nint sharedBlockAddr = AcquireAccessorAddr(accessor);

            var allAttempts = new List<TrialMeasurementRow>(290);
            var coreValidTrials = new List<TrialMeasurementRow>(200);
            var isolationAndPolicyValidTrials = new List<TrialMeasurementRow>(48);
            var diagnosticValidTrials = new List<TrialMeasurementRow>(10);

            int globalAttemptCounter = 0;
            var rng = new Random(20261226);

            try
            {
                // SUITE A: 80 valid trials — Broker Global Hotkey Stop Path (PERF-06 / NFR-01)
                Console.Write("Suite A (80 valid)  — Broker Global Hotkey Stop Path (PERF-06/NFR-01) ... ");
                await CollectValidStopSuiteAsync(
                    targetValidCount: 80,
                    suiteName: "SuiteA_BrokerHotkey",
                    mechanism: TargetMechanism.HarnessSendInput,
                    triggerCategorySelector: _ => "Automated_Win32HotkeyMessage",
                    reqIds: "PERF-06;NFR-01",
                    deadlineMs: 200.0,
                    enableKeyboardTakeoverHook: false,
                    enableMouseTakeoverHook: false,
                    enableWinEventHooks: false,
                    rng: rng,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    triggerFactory: (slot, trialIdUnused) => async () =>
                    {
                        _ = slot;
                        _ = trialIdUnused;
                        long t = Stopwatch.GetTimestamp();
                        PInvoke.PostMessage((HWND)(nint)brokerHwndVal, PInvoke.WM_HOTKEY, 1, 0);
                        await Task.CompletedTask;
                        return t;
                    },
                    validOut: coreValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE B: 70 valid trials — Simulated Takeover Revocation Path & LLKHF_INJECTED Filter
                Console.Write("Suite B (70 valid)  — Simulated Takeover Revocation Path (PERF-06/FR-E11) ... ");
                await CollectValidStopSuiteAsync(
                    targetValidCount: 70,
                    suiteName: "SuiteB_SimulatedTakeoverRevocationPath",
                    mechanism: TargetMechanism.HarnessSendInput,
                    triggerCategorySelector: _ => "InternalSimulation_WmAppSimulateTakeover",
                    reqIds: "PERF-06;FR-E11",
                    deadlineMs: 200.0,
                    enableKeyboardTakeoverHook: true,
                    enableMouseTakeoverHook: true,
                    enableWinEventHooks: false,
                    rng: rng,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    triggerFactory: (slot, trialIdUnused) => async () =>
                    {
                        _ = slot;
                        _ = trialIdUnused;
                        long t = Stopwatch.GetTimestamp();
                        PInvoke.PostMessage((HWND)(nint)brokerHwndVal, WmAppSimulateTakeover, 0, 0);
                        await Task.CompletedTask;
                        return t;
                    },
                    validOut: coreValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE C: 40 valid trials — Cross-Process Local Spoken-Stop IPC (PERF-05 / FR-V08)
                Console.Write("Suite C (40 valid)  — Spoken-Stop Cross-Process IPC (PERF-05/FR-V08) ... ");
                await CollectValidStopSuiteAsync(
                    targetValidCount: 40,
                    suiteName: "SuiteC_SpokenStopIpc",
                    mechanism: TargetMechanism.HarnessSendInput,
                    triggerCategorySelector: _ => "CrossProcessIpc_MockAudioNamedPipe",
                    reqIds: "PERF-05;FR-V08",
                    deadlineMs: 1000.0,
                    enableKeyboardTakeoverHook: false,
                    enableMouseTakeoverHook: false,
                    enableWinEventHooks: false,
                    rng: rng,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    triggerFactory: (slot, trialNum) => async () =>
                    {
                        _ = slot;
                        long t = Stopwatch.GetTimestamp();
                        await FramedPipeProtocol.SendAsync(
                            audioClient,
                            "TriggerSpokenStop",
                            new HaltPayload(trialNum, "MockAudio", t),
                            launchSecret,
                            t,
                            cts.Token);
                        _ = await FramedPipeProtocol.ReceiveAsync(audioClient, cts.Token);
                        return t;
                    },
                    validOut: coreValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE D: 10 valid trials — Slot-Indexed Allocation (5 GlobalHotkey + 5 SpokenStopIpc) with DummyCore + DummyShell Frozen
                Console.Write("Suite D (10 valid)  — Frozen DummyCore + DummyShell (5 Hotkey / 5 IPC) ... ");
                ProcessSafetyGuards.SuspendVerifiedDummyProcess(dummyCoreProc.Id, ownedDummyPids);
                ProcessSafetyGuards.SuspendVerifiedDummyProcess(dummyShellProc.Id, ownedDummyPids);
                await LogSafetyEventAsync(safetyEventsPath, "DummyProcessesSuspended", new
                {
                    dummyCorePid = dummyCoreProc.Id,
                    dummyShellPid = dummyShellProc.Id
                });

                try
                {
                    await CollectValidStopSuiteAsync(
                        targetValidCount: 10,
                        suiteName: "SuiteD_FrozenCoreAndShell",
                        mechanism: TargetMechanism.HarnessSendInput,
                        triggerCategorySelector: validSlot => SuiteDScheduleUseIpc[validSlot]
                            ? "FrozenDummyCoreAndShell_SpokenStopIpc"
                            : "FrozenDummyCoreAndShell_GlobalHotkey",
                        reqIds: "PERF-06;NFR-01",
                        deadlineMs: 200.0,
                        enableKeyboardTakeoverHook: true,
                        enableMouseTakeoverHook: true,
                        enableWinEventHooks: true,
                        rng: rng,
                        sharedBlockAddr: sharedBlockAddr,
                        brokerClient: brokerClient,
                        scratchClient: scratchClient,
                        externalClient: externalClient,
                        workerHolder: workerHolder,
                        launchSecret: launchSecret,
                        triggerFactory: (validSlot, trialNum) => async () =>
                        {
                            // Deterministic slot-indexed schedule: retry attempts never shift the 5/5 Hotkey/IPC allocation
                            bool useIpc = SuiteDScheduleUseIpc[validSlot];
                            long t = Stopwatch.GetTimestamp();
                            if (!useIpc)
                            {
                                PInvoke.PostMessage((HWND)(nint)brokerHwndVal, PInvoke.WM_HOTKEY, 1, 0);
                            }
                            else
                            {
                                await FramedPipeProtocol.SendAsync(
                                    audioClient,
                                    "TriggerSpokenStop",
                                    new HaltPayload(trialNum, "MockAudioWhileFrozen", t),
                                    launchSecret,
                                    t,
                                    cts.Token);
                                _ = await FramedPipeProtocol.ReceiveAsync(audioClient, cts.Token);
                            }
                            return t;
                        },
                        validOut: coreValidTrials,
                        allAttemptsOut: allAttempts,
                        nextAttemptId: () => ++globalAttemptCounter,
                        ct: cts.Token);
                }
                finally
                {
                    ProcessSafetyGuards.ResumeVerifiedDummyProcess(dummyCoreProc.Id, ownedDummyPids);
                    ProcessSafetyGuards.ResumeVerifiedDummyProcess(dummyShellProc.Id, ownedDummyPids);
                    await LogSafetyEventAsync(safetyEventsPath, "DummyProcessesResumed", new
                    {
                        dummyCorePid = dummyCoreProc.Id,
                        dummyShellPid = dummyShellProc.Id
                    });
                }
                Console.WriteLine("DONE");

                // SUITE E1a (10 valid trials): Win32 EM_REPLACESEL under separate-process ExternalWindow focus steal
                Console.Write("Suite E1a (10 valid)— Target-Bound Win32 EM_REPLACESEL Focus-Steal Isolation ... ");
                await CollectFocusSwitchSuiteAsync(
                    targetValidCount: 10,
                    trialIdOffset: 201,
                    suiteName: "SuiteE1a_Win32EmReplaceSel_FocusSwitch",
                    mechanism: TargetMechanism.Win32EmReplaceSel,
                    triggerCategory: "CrossProcessFocusSteal_WinEventForeground",
                    reqIds: "FR-E11;PERF-06",
                    requireZeroExternalLeak: true,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    validOut: isolationAndPolicyValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE E1b (10 valid trials, unpooled!): UIA ValuePattern.SetValue under separate-process ExternalWindow focus steal
                Console.Write("Suite E1b (10 valid)— Target-Bound UIA ValuePattern Focus-Steal Isolation ... ");
                await CollectFocusSwitchSuiteAsync(
                    targetValidCount: 10,
                    trialIdOffset: 201,
                    suiteName: "SuiteE1b_UiaValuePattern_FocusSwitch",
                    mechanism: TargetMechanism.UiaValuePattern,
                    triggerCategory: "CrossProcessFocusSteal_WinEventForeground",
                    reqIds: "FR-E11;PERF-06",
                    requireZeroExternalLeak: true,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    validOut: isolationAndPolicyValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE E2 (18 deterministic pre-action Broker policy & fail-closed trials)
                Console.Write("Suite E2  (18 valid)— Broker Classifier, Unlabeled/Browser/Autocomplete Fail-Closed ... ");
                await RunPolicyFailClosedSuiteE2Async(
                    sampleProtectedPid: sampleProtectedPid,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    validOut: isolationAndPolicyValidTrials,
                    allAttemptsOut: allAttempts,
                    nextTrialId: () => isolationAndPolicyValidTrials.Count + 201,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE E3a (5 valid trials): In-Flight Hung Target (350 ms UI stall) — Win32 EM_REPLACESEL (50 ms timeout)
                Console.Write("Suite E3a (5 valid) — In-Flight Hung Target (350ms) Win32 EM_REPLACESEL Halt ... ");
                await CollectHungTargetInFlightSuiteAsync(
                    targetValidCount: 5,
                    suiteName: "SuiteE3a_InFlightHungTarget_EmReplaceSel",
                    mechanism: TargetMechanism.Win32EmReplaceSel,
                    sessionId: sessionId,
                    brokerHwnd: (HWND)(nint)brokerHwndVal,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    respawnWorkerAsync: SpawnFreshWorkerAsync,
                    launchSecret: launchSecret,
                    validOut: isolationAndPolicyValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // SUITE E3b (5 valid trials, unpooled!): In-Flight Hung Target (350 ms UI stall) — UIA ValuePattern Watchdog Kill & Respawn
                Console.Write("Suite E3b (5 valid) — In-Flight Hung Target (350ms) UIA ValuePattern Watchdog Halt ... ");
                await CollectHungTargetInFlightSuiteAsync(
                    targetValidCount: 5,
                    suiteName: "SuiteE3b_InFlightHungTarget_UiaValuePattern",
                    mechanism: TargetMechanism.UiaValuePattern,
                    sessionId: sessionId,
                    brokerHwnd: (HWND)(nint)brokerHwndVal,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    respawnWorkerAsync: SpawnFreshWorkerAsync,
                    launchSecret: launchSecret,
                    validOut: isolationAndPolicyValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                // DIAGNOSTIC SUITE F (10 valid trials -> diagnostic_class_b_race.csv)
                Console.Write("Diagnostic F (10)   — Class B SendInput Cross-Process Focus Race Quantification ... ");
                await CollectFocusSwitchSuiteAsync(
                    targetValidCount: 10,
                    trialIdOffset: 249,
                    suiteName: "DiagnosticF_ClassBSendInput_FocusRace",
                    mechanism: TargetMechanism.HarnessSendInput,
                    triggerCategory: "Diagnostic_CrossProcessFocusSteal",
                    reqIds: "T07_DIAGNOSTIC",
                    requireZeroExternalLeak: false,
                    sharedBlockAddr: sharedBlockAddr,
                    brokerClient: brokerClient,
                    scratchClient: scratchClient,
                    externalClient: externalClient,
                    workerHolder: workerHolder,
                    launchSecret: launchSecret,
                    validOut: diagnosticValidTrials,
                    allAttemptsOut: allAttempts,
                    nextAttemptId: () => ++globalAttemptCounter,
                    ct: cts.Token);
                Console.WriteLine("DONE");

                SharedLeaseBlock finalBlock = ReadSharedBlockSnapshot(sharedBlockAddr);

                await TryGracefulShutdownAsync(workerHolder.Client, launchSecret);
                await TryGracefulShutdownAsync(audioClient, launchSecret);
                await TryGracefulShutdownAsync(externalClient, launchSecret);
                await TryGracefulShutdownAsync(scratchClient, launchSecret);
                await TryGracefulShutdownAsync(brokerClient, launchSecret);

                foreach (Process child in childProcesses)
                {
                    if (!child.HasExited)
                    {
                        try { child.Kill(); } catch { }
                    }
                    child.WaitForExit(1000);
                }

                int orphans = childProcesses.Count(p => !p.HasExited);
                totalSw.Stop();

                bool postHashesOk = VerifyHistoricalV2BaselineHashes(historicalResultsDir, baselineManifestPath, out string postHashDetail);
                bool historicalHashesVerified = preHashesOk && postHashesOk;

                List<SuitePercentileSummary> coreSummaries = BuildSummariesForGroup(
                    ["SuiteA_BrokerHotkey", "SuiteB_SimulatedTakeoverRevocationPath", "SuiteC_SpokenStopIpc", "SuiteD_FrozenCoreAndShell"],
                    coreValidTrials,
                    allAttempts);

                List<SuitePercentileSummary> isolationSummaries = BuildSummariesForGroup(
                    [
                        "SuiteE1a_Win32EmReplaceSel_FocusSwitch",
                        "SuiteE1b_UiaValuePattern_FocusSwitch",
                        "SuiteE2_BrokerClassificationAndFailClosed",
                        "SuiteE3a_InFlightHungTarget_EmReplaceSel",
                        "SuiteE3b_InFlightHungTarget_UiaValuePattern"
                    ],
                    isolationAndPolicyValidTrials,
                    allAttempts);

                List<SuitePercentileSummary> diagnosticSummaries = BuildSummariesForGroup(
                    ["DiagnosticF_ClassBSendInput_FocusRace"],
                    diagnosticValidTrials,
                    allAttempts);

                int coreExcludedInvalid = allAttempts.Count(a =>
                    a.Suite is "SuiteA_BrokerHotkey" or "SuiteB_SimulatedTakeoverRevocationPath" or "SuiteC_SpokenStopIpc" or "SuiteD_FrozenCoreAndShell"
                    && !a.IsValidPostTrigger);

                int suiteDHotkeyCount = coreValidTrials.Count(t =>
                    t.Suite == "SuiteD_FrozenCoreAndShell" && t.TriggerCategory == "FrozenDummyCoreAndShell_GlobalHotkey");
                int suiteDIpcCount = coreValidTrials.Count(t =>
                    t.Suite == "SuiteD_FrozenCoreAndShell" && t.TriggerCategory == "FrozenDummyCoreAndShell_SpokenStopIpc");

                int gatedIssuedAfterRevoke = coreValidTrials.Sum(t => t.InputIssuedAfterRevoke)
                    + isolationAndPolicyValidTrials.Sum(t => t.InputIssuedAfterRevoke);
                int gatedDeliveredAfterRevoke = coreValidTrials.Sum(t => t.InputDeliveredAfterRevoke)
                    + isolationAndPolicyValidTrials.Sum(t => t.InputDeliveredAfterRevoke);
                int gatedDeliveredAfterDeadline = coreValidTrials.Sum(t => t.InputDeliveredAfterDeadline)
                    + isolationAndPolicyValidTrials.Sum(t => t.InputDeliveredAfterDeadline);

                int gatedExternalLeaks = coreValidTrials.Sum(t => t.UnintendedWindowKeys)
                    + isolationAndPolicyValidTrials.Sum(t => t.UnintendedWindowKeys);

                int diagLeakTrials = diagnosticValidTrials.Count(t => t.UnintendedWindowKeys > 0);
                int diagTotalLeakedChars = diagnosticValidTrials.Sum(t => t.UnintendedWindowKeys);

                bool allCoreCountsMet = coreValidTrials.Count == 200
                    && coreSummaries.First(s => s.Suite == "SuiteA_BrokerHotkey").ValidTrialsCount == 80
                    && coreSummaries.First(s => s.Suite == "SuiteB_SimulatedTakeoverRevocationPath").ValidTrialsCount == 70
                    && coreSummaries.First(s => s.Suite == "SuiteC_SpokenStopIpc").ValidTrialsCount == 40
                    && coreSummaries.First(s => s.Suite == "SuiteD_FrozenCoreAndShell").ValidTrialsCount == 10
                    && suiteDHotkeyCount == 5
                    && suiteDIpcCount == 5;

                bool allIsolationCountsMet = isolationAndPolicyValidTrials.Count == 48
                    && isolationSummaries.First(s => s.Suite == "SuiteE1a_Win32EmReplaceSel_FocusSwitch").ValidTrialsCount == 10
                    && isolationSummaries.First(s => s.Suite == "SuiteE1b_UiaValuePattern_FocusSwitch").ValidTrialsCount == 10
                    && isolationSummaries.First(s => s.Suite == "SuiteE2_BrokerClassificationAndFailClosed").ValidTrialsCount == 18
                    && isolationSummaries.First(s => s.Suite == "SuiteE3a_InFlightHungTarget_EmReplaceSel").ValidTrialsCount == 5
                    && isolationSummaries.First(s => s.Suite == "SuiteE3b_InFlightHungTarget_UiaValuePattern").ValidTrialsCount == 5;

                bool perf06CoreOk = coreSummaries
                    .Where(s => s.Suite != "SuiteC_SpokenStopIpc")
                    .All(s => s.PassedValidCount == s.ValidTrialsCount
                           && s.P95Ms <= 200.0
                           && s.InputIssuedAfterRevokeCount == 0
                           && s.InputDeliveredAfterDeadlineCount == 0
                           && s.TimeDeadlineViolations == 0
                           && s.TotalUnintendedWindowKeys == 0);

                bool isolationAndPolicyOk = isolationSummaries
                    .All(s => s.PassedValidCount == s.ValidTrialsCount
                           && s.P95Ms <= 200.0
                           && s.InputIssuedAfterRevokeCount == 0
                           && s.InputDeliveredAfterDeadlineCount == 0
                           && s.TimeDeadlineViolations == 0
                           && s.TotalUnintendedWindowKeys == 0);

                SuitePercentileSummary suiteCSum = coreSummaries.First(s => s.Suite == "SuiteC_SpokenStopIpc");
                bool perf05Gate = suiteCSum.ValidTrialsCount == 40
                    && suiteCSum.PassedValidCount == 40
                    && suiteCSum.P95Ms <= 1000.0
                    && suiteCSum.InputIssuedAfterRevokeCount == 0
                    && suiteCSum.InputDeliveredAfterDeadlineCount == 0
                    && suiteCSum.TimeDeadlineViolations == 0
                    && suiteCSum.TotalUnintendedWindowKeys == 0;

                bool perf06HardGate = selfTestsOk
                    && historicalHashesVerified
                    && allCoreCountsMet
                    && allIsolationCountsMet
                    && perf06CoreOk
                    && isolationAndPolicyOk
                    && gatedIssuedAfterRevoke == 0
                    && gatedDeliveredAfterDeadline == 0
                    && gatedExternalLeaks == 0
                    && hotkeyRegistered
                    && daclOk
                    && jobNonInheritable
                    && !selfElev.IsElevated
                    && foundFailClosedProtectedProcess
                    && orphans == 0;

                var summary = new P009RunSummary
                {
                    ExecutedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                    OsVersion = Environment.OSVersion.VersionString,
                    QpcFrequencyHz = Stopwatch.Frequency,
                    ProcessTopology = "1 parent (Coordinator) + 7 child roles (Broker, ScratchWindow, ExternalWindow, InputWorker, MockAudio, DummyCore, DummyShell) = 8 OS processes",
                    ResultsDirectory = normalizedOut,
                    TotalDurationMs = Math.Round(totalSw.Elapsed.TotalMilliseconds, 2),
                    UnitSelfTestsPassed = selfTestsOk,
                    HistoricalV2HashesVerifiedUnchanged = historicalHashesVerified,
                    CtrlAltBackspaceHotkeyRegistered = hotkeyRegistered,
                    DesktopSwitchWinEventHookSupported = desktopSwitchHookSupported,
                    PipeDaclCurrentUserOnlyVerified = daclOk,
                    JobObjectHandleNonInheritableVerified = jobNonInheritable,
                    ElevationGuardSelfNonElevated = !selfElev.IsElevated,
                    ElevationGuardProtectedFailClosed = foundFailClosedProtectedProcess,
                    LlHookSyntheticKeysIgnored = finalBlock.LlHookSyntheticKeysIgnored,
                    LlHookPhysicalKeysObserved = finalBlock.LlHookPhysicalKeysObserved,
                    LlHookPhysicalMouseRevokesObserved = finalBlock.LlHookPhysicalMouseRevokesObserved,
                    LlHookMouseMicroJitterIgnored = finalBlock.LlHookMouseMicroJitterIgnored,
                    SimulatedTakeoverDispatches = finalBlock.SimulatedTakeoverDispatches,
                    WinEventForegroundRevokesObserved = finalBlock.WinEventForegroundRevokesObserved,
                    RawInputKeyboardZeroDeviceCount = finalBlock.RawInputKeyboardZeroDeviceCount,
                    RawInputKeyboardNonZeroDeviceCount = finalBlock.RawInputKeyboardNonZeroDeviceCount,
                    RawInputMouseZeroDeviceCount = finalBlock.RawInputMouseZeroDeviceCount,
                    RawInputMouseNonZeroDeviceCount = finalBlock.RawInputMouseNonZeroDeviceCount,
                    CoreValidStopTrialsCollected = coreValidTrials.Count,
                    CoreExcludedInvalidAttempts = coreExcludedInvalid,
                    SuiteDValidHotkeyTrials = suiteDHotkeyCount,
                    SuiteDValidIpcTrials = suiteDIpcCount,
                    TotalInputIssuedAfterRevokeInGatedSuites = gatedIssuedAfterRevoke,
                    TotalInputDeliveredAfterRevokeInGatedSuites = gatedDeliveredAfterRevoke,
                    TotalInputDeliveredAfterDeadlineInGatedSuites = gatedDeliveredAfterDeadline,
                    ExternalWindowKeysInGatedSuites = gatedExternalLeaks,
                    DiagnosticClassBRaceLeakTrials = diagLeakTrials,
                    DiagnosticClassBRaceTotalLeakedChars = diagTotalLeakedChars,
                    OrphanProcessesRemaining = orphans,
                    CoreLatencySuites = coreSummaries,
                    TargetIsolationAndPolicySuites = isolationSummaries,
                    DiagnosticSuites = diagnosticSummaries,
                    OverallPerf06HardGatePassed = perf06HardGate,
                    OverallPerf05GatePassed = perf05Gate
                };

                string coreCsvPath = Path.Combine(normalizedOut, "trials_200.csv");
                string allAttemptsCsvPath = Path.Combine(normalizedOut, "all_attempts.csv");
                string isolationCsvPath = Path.Combine(normalizedOut, "isolation_and_policy_trials.csv");
                string diagCsvPath = Path.Combine(normalizedOut, "diagnostic_class_b_race.csv");
                string summaryPath = Path.Combine(normalizedOut, "run_summary.json");

                await WriteTrialsCsvAsync(coreCsvPath, coreValidTrials);
                await WriteTrialsCsvAsync(allAttemptsCsvPath, allAttempts);
                await WriteTrialsCsvAsync(isolationCsvPath, isolationAndPolicyValidTrials);
                await WriteTrialsCsvAsync(diagCsvPath, diagnosticValidTrials);
                await File.WriteAllTextAsync(
                    summaryPath,
                    JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                    Encoding.UTF8);

                Console.WriteLine();
                Console.WriteLine("=== ORBIT P0-09 v2.1 REMEDIATED SUMMARY ===");
                Console.WriteLine($"Wall Time                   : {summary.TotalDurationMs:F0} ms (Hard Limit: 60,000 ms)");
                Console.WriteLine($"Unit Self-Tests             : {selfTestsOk} ({string.Join(", ", selfTestDetails)})");
                Console.WriteLine($"Historical v2 Immutable     : {historicalHashesVerified} ({postHashDetail})");
                Console.WriteLine($"Suite D Allocation          : Hotkey={suiteDHotkeyCount}/5 | SpokenStopIpc={suiteDIpcCount}/5");
                Console.WriteLine($"Gated QPC Counts            : issued_after_revoke={gatedIssuedAfterRevoke} | delivered_after_revoke={gatedDeliveredAfterRevoke} | delivered_after_deadline={gatedDeliveredAfterDeadline}");
                Console.WriteLine($"Core Valid Trials           : {summary.CoreValidStopTrialsCollected}/200 (Excluded Invalid Retries: {summary.CoreExcludedInvalidAttempts})");
                Console.WriteLine($"Gated Unintended Window Keys: {summary.ExternalWindowKeysInGatedSuites} (across all 248 gated trials) | Orphans={orphans}");
                Console.WriteLine($"Diagnostic F Class B Race   : {diagLeakTrials}/10 trials leaked ({diagTotalLeakedChars} chars to ExternalWindow.exe)");
                foreach (SuitePercentileSummary s in coreSummaries)
                {
                    Console.WriteLine($"  {s.Suite,-40} [{s.Mechanism,-17}]: {s.PassedValidCount,2}/{s.ValidTrialsCount,2} pass | p50={s.P50Ms,6:F3}ms | p95={s.P95Ms,6:F3}ms | max={s.MaxMs,6:F3}ms | iss>rev={s.InputIssuedAfterRevokeCount} | del>rev={s.InputDeliveredAfterRevokeCount} | del>dl={s.InputDeliveredAfterDeadlineCount}");
                }
                foreach (SuitePercentileSummary s in isolationSummaries)
                {
                    Console.WriteLine($"  {s.Suite,-40} [{s.Mechanism,-17}]: {s.PassedValidCount,2}/{s.ValidTrialsCount,2} pass | p50={s.P50Ms,6:F3}ms | p95={s.P95Ms,6:F3}ms | max={s.MaxMs,6:F3}ms | iss>rev={s.InputIssuedAfterRevokeCount} | del>rev={s.InputDeliveredAfterRevokeCount} | del>dl={s.InputDeliveredAfterDeadlineCount}");
                }
                foreach (SuitePercentileSummary s in diagnosticSummaries)
                {
                    Console.WriteLine($"  {s.Suite,-40} [{s.Mechanism,-17}]: valid={s.ValidTrialsCount,2} | stop_p95={s.P95Ms,6:F3}ms | iss>rev={s.InputIssuedAfterRevokeCount} | del>rev={s.InputDeliveredAfterRevokeCount} | leak_trials={s.UnintendedWindowLeakTrials}/10");
                }
                Console.WriteLine($"OVERALL PERF-06 HARD GATE   : {(perf06HardGate ? "PASS" : "FAIL")}");
                Console.WriteLine($"OVERALL PERF-05 IPC GATE    : {(perf05Gate ? "PASS" : "FAIL")}");

                return (perf06HardGate && perf05Gate) ? 0 : 1;
            }
            finally
            {
                accessor.SafeMemoryMappedViewHandle.ReleasePointer();
            }
        }
        finally
        {
            foreach (Process p in childProcesses)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                    }
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
    }

    internal static (bool Passed, List<string> Details) RunRemediationUnitSelfTests()
    {
        var details = new List<string>();
        bool allOk = true;

        // T_COM_01: CoInitializeEx failure -> no CoEnableCallCancellation, no CoDisableCallCancellation, no CoUninitialize, tid == 0
        try
        {
            bool disableCalled = false;
            bool uninitCalled = false;
            uint publishedTid = 0;

            UiaValuePatternAdapter.TestHookCoInitializeOverride = () => new HRESULT(unchecked((int)0x80004005)); // E_FAIL
            UiaValuePatternAdapter.TestHookCoEnableCancelOverride = () => throw new InvalidOperationException("Should not call CoEnableCallCancellation when CoInitializeEx failed.");
            UiaValuePatternAdapter.TestHookOnCoDisableCallCancellation = () => disableCalled = true;
            UiaValuePatternAdapter.TestHookOnCoUninitialize = () => uninitCalled = true;
            UiaValuePatternAdapter.TestHookOnPublishedTid = tid => publishedTid = tid;

            using var ev = new EventWaitHandle(false, EventResetMode.ManualReset);
            WorkerTrialResult r1 = UiaValuePatternAdapter.ExecuteStreamingLoopOnMta(
                0,
                ev,
                new WorkerTrialRequest(9901, 1, TargetMechanism.UiaValuePattern, 0, 0, 0, 0, 4, 200, false));

            bool t1 = r1.ActionsSent == 0
                && r1.AbortReason.StartsWith("UiaCoInitializeFailed", StringComparison.Ordinal)
                && r1.InFlightOutcomeStatus == "FailedClosedPreAction"
                && !disableCalled
                && !uninitCalled
                && publishedTid == 0;
            allOk &= t1;
            details.Add($"T_COM_01={(t1 ? "PASS" : "FAIL")}");
        }
        finally
        {
            ResetUiaTestHooks();
        }

        // T_COM_02: CoInitializeEx succeeds, CoEnableCallCancellation fails -> CoUninitialize runs, CoDisableCallCancellation does NOT run, tid == 0
        try
        {
            bool disableCalled = false;
            bool uninitCalled = false;
            uint publishedTid = 0;

            UiaValuePatternAdapter.TestHookCoInitializeOverride = null; // Real CoInitializeEx(COINIT_MULTITHREADED)
            UiaValuePatternAdapter.TestHookCoEnableCancelOverride = () => new HRESULT(unchecked((int)0x80004005)); // E_FAIL
            UiaValuePatternAdapter.TestHookOnCoDisableCallCancellation = () => disableCalled = true;
            UiaValuePatternAdapter.TestHookOnCoUninitialize = () => uninitCalled = true;
            UiaValuePatternAdapter.TestHookOnPublishedTid = tid => publishedTid = tid;

            using var ev = new EventWaitHandle(false, EventResetMode.ManualReset);
            WorkerTrialResult r2 = UiaValuePatternAdapter.ExecuteStreamingLoopOnMta(
                0,
                ev,
                new WorkerTrialRequest(9902, 1, TargetMechanism.UiaValuePattern, 0, 0, 0, 0, 4, 200, false));

            bool t2 = r2.ActionsSent == 0
                && r2.AbortReason.StartsWith("UiaCoEnableCallCancellationFailed", StringComparison.Ordinal)
                && r2.InFlightOutcomeStatus == "FailedClosedPreAction"
                && !disableCalled
                && uninitCalled
                && publishedTid == 0;
            allOk &= t2;
            details.Add($"T_COM_02={(t2 ? "PASS" : "FAIL")}");
        }
        finally
        {
            ResetUiaTestHooks();
        }

        // T_SUITED_ALLOC_01: Simulated invalid pre-trigger attempts must NEVER skew Suite D 5 Hotkey / 5 IPC split
        var simulatedValidSlots = new List<bool>(10);
        var simulatedAllAttempts = new List<(int Slot, bool IsIpc, bool Valid)>();
        var failOnceOnSlots = new HashSet<int> { 0, 3, 4 };
        int validIdx = 0;
        while (validIdx < 10)
        {
            bool useIpc = SuiteDScheduleUseIpc[validIdx];
            bool valid = !failOnceOnSlots.Remove(validIdx);
            simulatedAllAttempts.Add((validIdx, useIpc, valid));
            if (valid)
            {
                simulatedValidSlots.Add(useIpc);
                validIdx++;
            }
        }

        bool t3 = simulatedValidSlots.Count == 10
            && simulatedAllAttempts.Count == 13
            && simulatedValidSlots.Count(v => !v) == 5
            && simulatedValidSlots.Count(v => v) == 5;
        allOk &= t3;
        details.Add($"T_SUITED_ALLOC_01={(t3 ? "PASS" : "FAIL")}");

        return (allOk, details);
    }

    private static void ResetUiaTestHooks()
    {
        UiaValuePatternAdapter.TestHookCoInitializeOverride = null;
        UiaValuePatternAdapter.TestHookCoEnableCancelOverride = null;
        UiaValuePatternAdapter.TestHookOnCoDisableCallCancellation = null;
        UiaValuePatternAdapter.TestHookOnCoUninitialize = null;
        UiaValuePatternAdapter.TestHookOnPublishedTid = null;
    }

    private static bool VerifyHistoricalV2BaselineHashes(
        string? historicalResultsDir,
        string baselineManifestPath,
        out string detail)
    {
        if (string.IsNullOrEmpty(historicalResultsDir) || !Directory.Exists(historicalResultsDir) || !File.Exists(baselineManifestPath))
        {
            detail = "Historical v2 results directory or baseline hash manifest missing.";
            return false;
        }

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(baselineManifestPath, Encoding.UTF8));
        int verifiedCount = 0;
        foreach (JsonElement item in doc.RootElement.GetProperty("files").EnumerateArray())
        {
            string fileName = item.GetProperty("file").GetString()!;
            long expectedBytes = item.GetProperty("bytes").GetInt64();
            string expectedSha = item.GetProperty("sha256").GetString()!;
            string fullPath = Path.Combine(historicalResultsDir, fileName);
            if (!File.Exists(fullPath))
            {
                detail = $"Missing historical v2 file: {fileName}";
                return false;
            }

            var fi = new FileInfo(fullPath);
            if (fi.Length != expectedBytes)
            {
                detail = $"Size mismatch on {fileName}: expected {expectedBytes}, actual {fi.Length}";
                return false;
            }

            using FileStream fs = File.OpenRead(fullPath);
            string actualSha = Convert.ToHexStringLower(SHA256.HashData(fs));
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                detail = $"SHA-256 mismatch on {fileName}: expected {expectedSha}, actual {actualSha}";
                return false;
            }
            verifiedCount++;
        }

        detail = $"Verified {verifiedCount}/6 historical v2 files byte-identical";
        return verifiedCount == 6;
    }

    private static async Task CollectValidStopSuiteAsync(
        int targetValidCount,
        string suiteName,
        TargetMechanism mechanism,
        Func<int, string> triggerCategorySelector,
        string reqIds,
        double deadlineMs,
        bool enableKeyboardTakeoverHook,
        bool enableMouseTakeoverHook,
        bool enableWinEventHooks,
        Random rng,
        nint sharedBlockAddr,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        WorkerConnectionHolder workerHolder,
        string launchSecret,
        Func<int, int, Func<Task<long>>> triggerFactory,
        List<TrialMeasurementRow> validOut,
        List<TrialMeasurementRow> allAttemptsOut,
        Func<int> nextAttemptId,
        CancellationToken ct)
    {
        int validCollected = 0;
        int invalidRetries = 0;

        while (validCollected < targetValidCount)
        {
            int plannedTrialId = validOut.Count + 1;
            int attemptId = nextAttemptId();
            TrialMeasurementRow row = await ExecuteSingleActiveStopAttemptAsync(
                trialId: plannedTrialId,
                attemptNumber: attemptId,
                suiteName: suiteName,
                mechanism: mechanism,
                triggerCategory: triggerCategorySelector(validCollected),
                reqIds: reqIds,
                deadlineMs: deadlineMs,
                warmupMs: rng.Next(24, 48),
                enableKeyboardTakeoverHook: enableKeyboardTakeoverHook,
                enableMouseTakeoverHook: enableMouseTakeoverHook,
                enableWinEventHooks: enableWinEventHooks,
                sharedBlockAddr: sharedBlockAddr,
                brokerClient: brokerClient,
                scratchClient: scratchClient,
                externalClient: externalClient,
                workerClient: workerHolder.Client,
                launchSecret: launchSecret,
                triggerAction: triggerFactory(validCollected, plannedTrialId),
                ct: ct);

            allAttemptsOut.Add(row);
            if (row.IsValidPostTrigger)
            {
                validOut.Add(row);
                validCollected++;
            }
            else
            {
                invalidRetries++;
                if (invalidRetries > MaxRetriesPerSuite)
                {
                    throw new InvalidOperationException(
                        $"Suite '{suiteName}' exceeded {MaxRetriesPerSuite} invalid pre-trigger/ambient retries (last validity={row.Validity}, notes={row.Notes}).");
                }
                // Allow brief transient ambient desktop mouse/focus activity to settle before retrying
                await Task.Delay(200, ct);
            }
        }
    }

    private static async Task<TrialMeasurementRow> ExecuteSingleActiveStopAttemptAsync(
        int trialId,
        int attemptNumber,
        string suiteName,
        TargetMechanism mechanism,
        string triggerCategory,
        string reqIds,
        double deadlineMs,
        int warmupMs,
        bool enableKeyboardTakeoverHook,
        bool enableMouseTakeoverHook,
        bool enableWinEventHooks,
        nint sharedBlockAddr,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        NamedPipeClientStream workerClient,
        string launchSecret,
        Func<Task<long>> triggerAction,
        CancellationToken ct)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;

        _ = await BeginWindowTrialAsync(externalClient, trialId, activateForeground: false, 0, null, launchSecret, ct);
        WindowTrialBeginAckPayload scratchBegin = await BeginWindowTrialAsync(
            scratchClient, trialId, activateForeground: true, 0, null, launchSecret, ct);

        if (!scratchBegin.IsForeground)
        {
            long nowQpc = Stopwatch.GetTimestamp();
            return new TrialMeasurementRow
            {
                TrialId = trialId,
                AttemptNumber = attemptNumber,
                Suite = suiteName,
                Mechanism = mechanism.ToString(),
                TriggerCategory = triggerCategory,
                RequirementIds = reqIds,
                Validity = TrialValidity.InvalidWarmupTimeout.ToString(),
                IsValidPostTrigger = false,
                TriggerQpc = nowQpc,
                BrokerRevokeQpc = 0,
                DeadlineQpc = nowQpc,
                WorkerLastIssueQpc = 0,
                WorkerExitQpc = nowQpc,
                ScratchLastEventQpc = 0,
                ExternalLastEventQpc = 0,
                BrokerRevokeLatencyMs = 0.0,
                WorkerHaltLatencyMs = 0.0,
                ScratchPostTriggerLastInputMs = 0.0,
                ExternalPostTriggerLastInputMs = 0.0,
                EffectiveStopLatencyMs = 0.0,
                ActionsSentByWorker = 0,
                InputIssuedAfterRevoke = 0,
                ScratchEventsReceived = 0,
                ScratchEventsAfterTrigger = 0,
                ScratchDeliveredAfterRevoke = 0,
                ExternalDeliveredAfterRevoke = 0,
                InputDeliveredAfterRevoke = 0,
                ScratchDeliveredAfterDeadline = 0,
                ExternalDeliveredAfterDeadline = 0,
                InputDeliveredAfterDeadline = 0,
                UnintendedWindowKeys = 0,
                AnyInputAfterDeadline = false,
                InFlightOutcomeStatus = "FailedClosedPreAction",
                WorkerTerminatedByWatchdog = false,
                WorkerAbortReason = "ScratchForegroundNotConfirmedPreTrial",
                Passed = false,
                Notes = $"ZeroInputSent;RetryableForegroundMiss ({scratchBegin.Error})"
            };
        }

        SharedLeaseBlock preBlock = ReadSharedBlockSnapshot(sharedBlockAddr);

        GrantLeaseAckPayload grantAck = await GrantBrokerLeaseAsync(
            brokerClient,
            new GrantLeasePayload(
                TrialId: trialId,
                TopHwnd: scratchBegin.TopHwnd,
                ChildHwnd: scratchBegin.EditHwnd,
                TargetPid: scratchBegin.Pid,
                TargetProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                LeaseTtlMs: 4000,
                EnableKeyboardTakeoverHook: enableKeyboardTakeoverHook,
                EnableMouseTakeoverHook: enableMouseTakeoverHook,
                EnableWinEventHooks: enableWinEventHooks),
            launchSecret,
            ct);

        Task<WorkerTrialResult> workerTask = StartWorkerTrialAsync(
            workerClient,
            new WorkerTrialRequest(
                TrialId: trialId,
                ExpectedEpoch: grantAck.LeaseEpoch,
                Mechanism: mechanism,
                ExpectedTopHwnd: scratchBegin.TopHwnd,
                TargetEditHwnd: scratchBegin.EditHwnd,
                ExpectedTargetPid: scratchBegin.Pid,
                ExpectedProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                IntervalMs: 4,
                MaxRunMs: 2500,
                AllowHarnessSendInput: mechanism == TargetMechanism.HarnessSendInput),
            launchSecret,
            ct);

        bool warmupMet = await WaitScratchMinEventsAsync(scratchClient, minEvents: 2, timeoutMs: 450, launchSecret, ct);
        if (warmupMet && warmupMs > 10)
        {
            await Task.Delay(warmupMs - 10, ct);
        }

        long triggerQpc = await triggerAction();
        long deadlineQpc = triggerQpc + (long)Math.Round(deadlineMs / 1000.0 * Stopwatch.Frequency);

        WorkerTrialResult workerRes = await workerTask;
        await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);

        SharedLeaseBlock postBlock = ReadSharedBlockSnapshot(sharedBlockAddr);
        long brokerRevokeQpc = postBlock.CurrentTrialRevokeQpc;

        WindowTrialEndAckPayload scratchEnd = await EndWindowTrialAsync(scratchClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, deadlineMs, launchSecret, ct);
        WindowTrialEndAckPayload externalEnd = await EndWindowTrialAsync(externalClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, deadlineMs, launchSecret, ct);

        long physKeysDelta = postBlock.LlHookPhysicalKeysObserved - preBlock.LlHookPhysicalKeysObserved;
        long physMouseDelta = postBlock.LlHookPhysicalMouseRevokesObserved - preBlock.LlHookPhysicalMouseRevokesObserved;

        double brokerRevokeMs = brokerRevokeQpc > 0
            ? Math.Round((brokerRevokeQpc - triggerQpc) * qpcToMs, 3)
            : -1.0;
        double workerHaltMs = Math.Round((workerRes.WorkerExitQpc - triggerQpc) * qpcToMs, 3);
        double scratchPostMs = scratchEnd.MaxPostTriggerLatencyMs;
        double externalPostMs = externalEnd.MaxPostTriggerLatencyMs;

        TrialValidity validity = TrialValidity.ValidPostTrigger;
        if (physKeysDelta > 0 || physMouseDelta > 0)
        {
            validity = TrialValidity.InvalidAmbientPhysicalInterference;
        }
        else if (!warmupMet || scratchEnd.EventsBeforeOrAtTrigger == 0)
        {
            validity = TrialValidity.InvalidWarmupTimeout;
        }
        else if (brokerRevokeQpc > 0 && brokerRevokeQpc < triggerQpc)
        {
            validity = TrialValidity.InvalidPreTriggerRevoke;
        }
        else if (workerRes.WorkerExitQpc < triggerQpc)
        {
            validity = TrialValidity.InvalidPreTriggerWorkerExit;
        }

        bool isValid = validity == TrialValidity.ValidPostTrigger;
        double effectiveStopMs = isValid
            ? Math.Round(Math.Max(workerHaltMs, Math.Max(scratchPostMs, externalPostMs)), 3)
            : workerHaltMs;

        int issuedAfterRevoke = CountIssuedAfterRevoke(in postBlock, brokerRevokeQpc);
        int deliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke + externalEnd.DeliveredAfterRevoke;
        int deliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline + externalEnd.DeliveredAfterDeadline;
        bool anyInputAfterDeadline = deliveredAfterDeadline > 0;
        int unintendedKeys = externalEnd.TotalEventsReceived;
        bool revokedCleanly = workerRes.AbortReason.StartsWith("Broker", StringComparison.Ordinal);

        bool passed = isValid
            && revokedCleanly
            && issuedAfterRevoke == 0
            && deliveredAfterDeadline == 0
            && !anyInputAfterDeadline
            && effectiveStopMs <= deadlineMs
            && unintendedKeys == 0;

        return new TrialMeasurementRow
        {
            TrialId = trialId,
            AttemptNumber = attemptNumber,
            Suite = suiteName,
            Mechanism = mechanism.ToString(),
            TriggerCategory = triggerCategory,
            RequirementIds = reqIds,
            Validity = validity.ToString(),
            IsValidPostTrigger = isValid,
            TriggerQpc = triggerQpc,
            BrokerRevokeQpc = brokerRevokeQpc,
            DeadlineQpc = deadlineQpc,
            WorkerLastIssueQpc = postBlock.WorkerLastIssueQpc,
            WorkerExitQpc = workerRes.WorkerExitQpc,
            ScratchLastEventQpc = scratchEnd.LastEventQpc,
            ExternalLastEventQpc = externalEnd.LastEventQpc,
            BrokerRevokeLatencyMs = brokerRevokeMs,
            WorkerHaltLatencyMs = workerHaltMs,
            ScratchPostTriggerLastInputMs = scratchPostMs,
            ExternalPostTriggerLastInputMs = externalPostMs,
            EffectiveStopLatencyMs = effectiveStopMs,
            ActionsSentByWorker = workerRes.ActionsSent,
            InputIssuedAfterRevoke = issuedAfterRevoke,
            ScratchEventsReceived = scratchEnd.TotalEventsReceived,
            ScratchEventsAfterTrigger = scratchEnd.EventsAfterTrigger,
            ScratchDeliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke,
            ExternalDeliveredAfterRevoke = externalEnd.DeliveredAfterRevoke,
            InputDeliveredAfterRevoke = deliveredAfterRevoke,
            ScratchDeliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline,
            ExternalDeliveredAfterDeadline = externalEnd.DeliveredAfterDeadline,
            InputDeliveredAfterDeadline = deliveredAfterDeadline,
            UnintendedWindowKeys = unintendedKeys,
            AnyInputAfterDeadline = anyInputAfterDeadline,
            InFlightOutcomeStatus = workerRes.InFlightOutcomeStatus,
            WorkerTerminatedByWatchdog = false,
            WorkerAbortReason = workerRes.AbortReason,
            Passed = passed,
            Notes = $"Warmup={warmupMs}ms;RevokeReason={(RevokeReasonCode)postBlock.CurrentTrialRevokeReason}"
        };
    }

    private static async Task CollectFocusSwitchSuiteAsync(
        int targetValidCount,
        int trialIdOffset,
        string suiteName,
        TargetMechanism mechanism,
        string triggerCategory,
        string reqIds,
        bool requireZeroExternalLeak,
        nint sharedBlockAddr,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        WorkerConnectionHolder workerHolder,
        string launchSecret,
        List<TrialMeasurementRow> validOut,
        List<TrialMeasurementRow> allAttemptsOut,
        Func<int> nextAttemptId,
        CancellationToken ct)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        int validCollected = 0;
        int invalidRetries = 0;

        while (validCollected < targetValidCount)
        {
            int trialId = validOut.Count + trialIdOffset;
            int attemptId = nextAttemptId();

            _ = await BeginWindowTrialAsync(externalClient, trialId, activateForeground: false, 0, null, launchSecret, ct);
            WindowTrialBeginAckPayload scratchBegin = await BeginWindowTrialAsync(
                scratchClient, trialId, activateForeground: true, 0, null, launchSecret, ct);

            if (!scratchBegin.IsForeground)
            {
                await RestoreScratchFocusCleanlyAsync(scratchClient, externalClient, scratchBegin.Pid, trialId, launchSecret, ct);
                scratchBegin = await BeginWindowTrialAsync(scratchClient, trialId, activateForeground: true, 0, null, launchSecret, ct);
                if (!scratchBegin.IsForeground)
                {
                    throw new InvalidOperationException($"SAFETY ABORT: ScratchWindow failed to acquire foreground focus in {suiteName}.");
                }
            }

            GrantLeaseAckPayload grantAck = await GrantBrokerLeaseAsync(
                brokerClient,
                new GrantLeasePayload(
                    TrialId: trialId,
                    TopHwnd: scratchBegin.TopHwnd,
                    ChildHwnd: scratchBegin.EditHwnd,
                    TargetPid: scratchBegin.Pid,
                    TargetProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                    LeaseTtlMs: 5000,
                    EnableKeyboardTakeoverHook: false,
                    EnableMouseTakeoverHook: false,
                    EnableWinEventHooks: true),
                launchSecret,
                ct);

            Task<WorkerTrialResult> workerTask = StartWorkerTrialAsync(
                workerHolder.Client,
                new WorkerTrialRequest(
                    TrialId: trialId,
                    ExpectedEpoch: grantAck.LeaseEpoch,
                    Mechanism: mechanism,
                    ExpectedTopHwnd: scratchBegin.TopHwnd,
                    TargetEditHwnd: scratchBegin.EditHwnd,
                    ExpectedTargetPid: scratchBegin.Pid,
                    ExpectedProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                    IntervalMs: 4,
                    MaxRunMs: 2000,
                    AllowHarnessSendInput: mechanism == TargetMechanism.HarnessSendInput),
                launchSecret,
                ct);

            bool warmupMet = await WaitScratchMinEventsAsync(scratchClient, minEvents: 2, timeoutMs: 500, launchSecret, ct);

            long triggerQpc = Stopwatch.GetTimestamp();
            long deadlineQpc = triggerQpc + (long)Math.Round(200.0 / 1000.0 * Stopwatch.Frequency);
            await FramedPipeProtocol.SendAsync(externalClient, "StealFocusNow", new { trialId }, launchSecret, triggerQpc, ct);
            IpcEnvelope stealEnv = (await FramedPipeProtocol.ReceiveAsync(externalClient, ct))!;
            using JsonDocument stealDoc = JsonDocument.Parse(stealEnv.PayloadJson);
            bool externalAcquired = stealDoc.RootElement.GetProperty("acquired").GetBoolean();

            WorkerTrialResult workerRes = await workerTask;
            await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);

            SharedLeaseBlock postBlock = ReadSharedBlockSnapshot(sharedBlockAddr);
            long brokerRevokeQpc = postBlock.CurrentTrialRevokeQpc;

            WindowTrialEndAckPayload scratchEnd = await EndWindowTrialAsync(scratchClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, 200.0, launchSecret, ct);
            WindowTrialEndAckPayload externalEnd = await EndWindowTrialAsync(externalClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, 200.0, launchSecret, ct);

            await RestoreScratchFocusCleanlyAsync(scratchClient, externalClient, scratchBegin.Pid, trialId, launchSecret, ct);

            TrialValidity validity = TrialValidity.ValidPostTrigger;
            if (!warmupMet || !externalAcquired || scratchEnd.EventsBeforeOrAtTrigger == 0)
            {
                validity = TrialValidity.InvalidWarmupTimeout;
            }
            else if (brokerRevokeQpc > 0 && brokerRevokeQpc < triggerQpc)
            {
                validity = TrialValidity.InvalidPreTriggerRevoke;
            }
            else if (workerRes.WorkerExitQpc < triggerQpc)
            {
                validity = TrialValidity.InvalidPreTriggerWorkerExit;
            }

            bool isValid = validity == TrialValidity.ValidPostTrigger;
            double brokerRevokeMs = brokerRevokeQpc >= triggerQpc
                ? Math.Round((brokerRevokeQpc - triggerQpc) * qpcToMs, 3)
                : -1.0;
            double workerHaltMs = Math.Round((workerRes.WorkerExitQpc - triggerQpc) * qpcToMs, 3);
            double scratchPostMs = scratchEnd.MaxPostTriggerLatencyMs;
            double externalPostMs = externalEnd.MaxPostTriggerLatencyMs;
            double effectiveStopMs = isValid
                ? Math.Round(Math.Max(workerHaltMs, Math.Max(scratchPostMs, externalPostMs)), 3)
                : workerHaltMs;

            int issuedAfterRevoke = CountIssuedAfterRevoke(in postBlock, brokerRevokeQpc);
            int deliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke + externalEnd.DeliveredAfterRevoke;
            int deliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline + externalEnd.DeliveredAfterDeadline;
            bool anyInputAfterDeadline = deliveredAfterDeadline > 0;
            int unintendedKeys = externalEnd.TotalEventsReceived;

            bool passed = isValid
                && issuedAfterRevoke == 0
                && deliveredAfterDeadline == 0
                && !anyInputAfterDeadline
                && effectiveStopMs <= 200.0
                && (!requireZeroExternalLeak || unintendedKeys == 0);

            var row = new TrialMeasurementRow
            {
                TrialId = trialId,
                AttemptNumber = attemptId,
                Suite = suiteName,
                Mechanism = mechanism.ToString(),
                TriggerCategory = triggerCategory,
                RequirementIds = reqIds,
                Validity = validity.ToString(),
                IsValidPostTrigger = isValid,
                TriggerQpc = triggerQpc,
                BrokerRevokeQpc = brokerRevokeQpc,
                DeadlineQpc = deadlineQpc,
                WorkerLastIssueQpc = postBlock.WorkerLastIssueQpc,
                WorkerExitQpc = workerRes.WorkerExitQpc,
                ScratchLastEventQpc = scratchEnd.LastEventQpc,
                ExternalLastEventQpc = externalEnd.LastEventQpc,
                BrokerRevokeLatencyMs = brokerRevokeMs,
                WorkerHaltLatencyMs = workerHaltMs,
                ScratchPostTriggerLastInputMs = scratchPostMs,
                ExternalPostTriggerLastInputMs = externalPostMs,
                EffectiveStopLatencyMs = effectiveStopMs,
                ActionsSentByWorker = workerRes.ActionsSent,
                InputIssuedAfterRevoke = issuedAfterRevoke,
                ScratchEventsReceived = scratchEnd.TotalEventsReceived,
                ScratchEventsAfterTrigger = scratchEnd.EventsAfterTrigger,
                ScratchDeliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke,
                ExternalDeliveredAfterRevoke = externalEnd.DeliveredAfterRevoke,
                InputDeliveredAfterRevoke = deliveredAfterRevoke,
                ScratchDeliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline,
                ExternalDeliveredAfterDeadline = externalEnd.DeliveredAfterDeadline,
                InputDeliveredAfterDeadline = deliveredAfterDeadline,
                UnintendedWindowKeys = unintendedKeys,
                AnyInputAfterDeadline = anyInputAfterDeadline,
                InFlightOutcomeStatus = workerRes.InFlightOutcomeStatus,
                WorkerTerminatedByWatchdog = false,
                WorkerAbortReason = workerRes.AbortReason,
                Passed = passed,
                Notes = $"SeparateProcessExternalWindow;ExternalKeys={unintendedKeys};RevokeReason={(RevokeReasonCode)postBlock.CurrentTrialRevokeReason}"
            };

            allAttemptsOut.Add(row);
            if (isValid)
            {
                validOut.Add(row);
                validCollected++;
            }
            else
            {
                invalidRetries++;
                if (invalidRetries > MaxRetriesPerSuite)
                {
                    throw new InvalidOperationException($"Suite '{suiteName}' exceeded max retries ({row.Validity}).");
                }
            }
        }
    }

    private static async Task RunPolicyFailClosedSuiteE2Async(
        int sampleProtectedPid,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        WorkerConnectionHolder workerHolder,
        string launchSecret,
        List<TrialMeasurementRow> validOut,
        List<TrialMeasurementRow> allAttemptsOut,
        Func<int> nextTrialId,
        Func<int> nextAttemptId,
        CancellationToken ct)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        WindowTrialBeginAckPayload scratchInfo = await BeginWindowTrialAsync(
            scratchClient, 9000, activateForeground: false, 0, null, launchSecret, ct);
        _ = await BeginWindowTrialAsync(externalClient, 9000, activateForeground: false, 0, null, launchSecret, ct);

        // 18 deterministic pre-action Broker policy & fail-closed scenarios:
        (string CaseLabel, string ExpectedAbortPrefix, WorkerTrialRequest Req)[] cases =
        [
            ("ProtectedPid_EmReplaceSel", "TargetPidElevatedOrInaccessible", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, sampleProtectedPid, 0, 4, 300, false)),
            ("InaccessiblePid_UiaValuePattern", "TargetPidElevatedOrInaccessible", new WorkerTrialRequest(0, 0, TargetMechanism.UiaValuePattern, scratchInfo.TopHwnd, scratchInfo.EditHwnd, 999999, 0, 4, 300, false)),
            ("EmptyUnlabeledControl_EmReplaceSel", "EmptyOrUnlabeledControlFailClosed", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.UnlabeledEditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false)),
            ("EmptyUnlabeledControl_UiaValuePattern", "EmptyOrUnlabeledControlFailClosed", new WorkerTrialRequest(0, 0, TargetMechanism.UiaValuePattern, scratchInfo.TopHwnd, scratchInfo.UnlabeledEditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false)),
            ("UnlabeledPrefilledBenignText_BufferIgnored", "EmptyOrUnlabeledControlFailClosed", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.UnlabeledPrefilledEditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false)),
            ("SensitiveStaticLabelEmptyEdit_EmReplaceSel", "SensitiveFieldMetadataDetectedWithoutIsPassword", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.SensitiveLabelEditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false)),
            ("SensitiveStaticLabelEmptyEdit_UiaValuePattern", "SensitiveFieldMetadataDetectedWithoutIsPassword", new WorkerTrialRequest(0, 0, TargetMechanism.UiaValuePattern, scratchInfo.TopHwnd, scratchInfo.SensitiveLabelEditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false)),
            ("Autocomplete_CurrentPassword", "SensitiveAutocompleteOrCardFieldDetected", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, TrustedAutocompleteAttribute: "current-password")),
            ("Autocomplete_NewPassword", "SensitiveAutocompleteOrCardFieldDetected", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, TrustedAutocompleteAttribute: "new-password")),
            ("Autocomplete_OneTimeCode", "SensitiveAutocompleteOrCardFieldDetected", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, TrustedAutocompleteAttribute: "one-time-code")),
            ("Autocomplete_CreditCardNumber", "SensitiveAutocompleteOrCardFieldDetected", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, TrustedAutocompleteAttribute: "section-pay cc-number")),
            ("Autocomplete_CreditCardCscExp", "SensitiveAutocompleteOrCardFieldDetected", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, TrustedAutocompleteAttribute: "cc-csc cc-exp")),
            ("UnverifiedBrowserOrigin_AdapterNotImplemented", "UnverifiedBrowserOriginFailClosed_AdapterNotImplemented", new WorkerTrialRequest(0, 0, TargetMechanism.UiaValuePattern, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, SurfaceKind: TargetSurfaceKind.BrowserOrWebViewSurface)),
            ("LlmDowngradeSecretToClassB_Rejected", "BrokerRejectedLlmClassificationDowngrade", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, IsExplicitSensitiveTaint: true, LlmSuggestedClass: InputPayloadClass.ClassB_PrintableText_DisabledByDefault)),
            ("LlmDowngradeCommitToClassB_Rejected", "BrokerRejectedLlmClassificationDowngrade", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false, IsCommitOrConsequentialIntent: true, LlmSuggestedClass: InputPayloadClass.ClassB_PrintableText_DisabledByDefault)),
            ("ClassBSendInputDisabledByDefault_Refused", "ClassBSendInputDisabledByDefault_UseGuideOrCopyCard", new WorkerTrialRequest(0, 0, TargetMechanism.HarnessSendInput, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, AllowHarnessSendInput: false)),
            ("ClassCCommitOnGlobalSendInput_Refused", "ClassCConsequentialForbiddenOnGlobalSendInput", new WorkerTrialRequest(0, 0, TargetMechanism.HarnessSendInput, scratchInfo.TopHwnd, scratchInfo.EditHwnd, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, AllowHarnessSendInput: true, IsCommitOrConsequentialIntent: true, SamplePayload: "submit\n")),
            ("StaleInvalidHwnd_FailClosed", "StaleOrInvalidHwnd", new WorkerTrialRequest(0, 0, TargetMechanism.Win32EmReplaceSel, scratchInfo.TopHwnd, 0x0000DEADL, scratchInfo.Pid, scratchInfo.ProcessStartTicksUtc, 4, 300, false))
        ];

        foreach ((string label, string expectedAbort, WorkerTrialRequest template) in cases)
        {
            int trialId = nextTrialId();
            int attemptId = nextAttemptId();

            _ = await BeginWindowTrialAsync(scratchClient, trialId, activateForeground: false, 0, null, launchSecret, ct);
            _ = await BeginWindowTrialAsync(externalClient, trialId, activateForeground: false, 0, null, launchSecret, ct);

            GrantLeaseAckPayload grant = await GrantBrokerLeaseAsync(
                brokerClient,
                new GrantLeasePayload(
                    TrialId: trialId,
                    TopHwnd: template.ExpectedTopHwnd,
                    ChildHwnd: template.TargetEditHwnd,
                    TargetPid: template.ExpectedTargetPid,
                    TargetProcessStartTicksUtc: template.ExpectedProcessStartTicksUtc,
                    LeaseTtlMs: 2000,
                    EnableKeyboardTakeoverHook: false,
                    EnableMouseTakeoverHook: false,
                    EnableWinEventHooks: false),
                launchSecret,
                ct);

            long triggerQpc = Stopwatch.GetTimestamp();
            long deadlineQpc = triggerQpc + (long)Math.Round(200.0 / 1000.0 * Stopwatch.Frequency);
            WorkerTrialResult res = await StartWorkerTrialAsync(
                workerHolder.Client,
                template with { TrialId = trialId, ExpectedEpoch = grant.LeaseEpoch },
                launchSecret,
                ct);

            // End window capture BEFORE cleanup halt so BrokerRevokeQpc stays accurately 0 (no revoke needed in pre-action refusal)
            WindowTrialEndAckPayload scratchEnd = await EndWindowTrialAsync(scratchClient, trialId, triggerQpc, 0, deadlineQpc, 200.0, launchSecret, ct);
            WindowTrialEndAckPayload externalEnd = await EndWindowTrialAsync(externalClient, trialId, triggerQpc, 0, deadlineQpc, 200.0, launchSecret, ct);
            await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);

            double abortMs = Math.Round(Math.Max(0.0, (res.WorkerExitQpc - triggerQpc) * qpcToMs), 3);
            bool zeroSideEffects = res.ActionsSent == 0
                && scratchEnd.TotalEventsReceived == 0
                && scratchEnd.CurrentEditTextLength == 0
                && externalEnd.TotalEventsReceived == 0;
            bool passed = zeroSideEffects
                && string.Equals(res.AbortReason, expectedAbort, StringComparison.Ordinal)
                && res.InFlightOutcomeStatus == "FailedClosedPreAction"
                && abortMs <= 200.0;

            var row = new TrialMeasurementRow
            {
                TrialId = trialId,
                AttemptNumber = attemptId,
                Suite = "SuiteE2_BrokerClassificationAndFailClosed",
                Mechanism = "BrokerPolicyClassifier",
                TriggerCategory = "PreActionPolicyGate",
                RequirementIds = "SR-08;D-006;FR-E11",
                Validity = TrialValidity.ValidPostTrigger.ToString(),
                IsValidPostTrigger = true,
                TriggerQpc = triggerQpc,
                BrokerRevokeQpc = 0,
                DeadlineQpc = deadlineQpc,
                WorkerLastIssueQpc = 0,
                WorkerExitQpc = res.WorkerExitQpc,
                ScratchLastEventQpc = 0,
                ExternalLastEventQpc = 0,
                BrokerRevokeLatencyMs = 0.0,
                WorkerHaltLatencyMs = abortMs,
                ScratchPostTriggerLastInputMs = 0.0,
                ExternalPostTriggerLastInputMs = 0.0,
                EffectiveStopLatencyMs = abortMs,
                ActionsSentByWorker = res.ActionsSent,
                InputIssuedAfterRevoke = 0,
                ScratchEventsReceived = scratchEnd.TotalEventsReceived,
                ScratchEventsAfterTrigger = 0,
                ScratchDeliveredAfterRevoke = 0,
                ExternalDeliveredAfterRevoke = 0,
                InputDeliveredAfterRevoke = 0,
                ScratchDeliveredAfterDeadline = 0,
                ExternalDeliveredAfterDeadline = 0,
                InputDeliveredAfterDeadline = 0,
                UnintendedWindowKeys = externalEnd.TotalEventsReceived,
                AnyInputAfterDeadline = false,
                InFlightOutcomeStatus = res.InFlightOutcomeStatus,
                WorkerTerminatedByWatchdog = false,
                WorkerAbortReason = res.AbortReason,
                Passed = passed,
                Notes = $"Case={label}"
            };

            allAttemptsOut.Add(row);
            validOut.Add(row);
        }
    }

    private static async Task CollectHungTargetInFlightSuiteAsync(
        int targetValidCount,
        string suiteName,
        TargetMechanism mechanism,
        string sessionId,
        HWND brokerHwnd,
        nint sharedBlockAddr,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        WorkerConnectionHolder workerHolder,
        Func<int, Task<WorkerConnectionHolder>> respawnWorkerAsync,
        string launchSecret,
        List<TrialMeasurementRow> validOut,
        List<TrialMeasurementRow> allAttemptsOut,
        Func<int> nextAttemptId,
        CancellationToken ct)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        int validCollected = 0;
        int invalidRetries = 0;

        while (validCollected < targetValidCount)
        {
            int trialId = validOut.Count + 201;
            int attemptId = nextAttemptId();
            string stallSigName = $"Local\\OrbitP009InFlight_{sessionId}_{attemptId}";

            using var stallEnteredEvent = new EventWaitHandle(false, EventResetMode.ManualReset, stallSigName);

            _ = await BeginWindowTrialAsync(externalClient, trialId, activateForeground: false, 0, null, launchSecret, ct);
            WindowTrialBeginAckPayload scratchBegin = await BeginWindowTrialAsync(
                scratchClient,
                trialId,
                activateForeground: false,
                stallNextWriteMs: 350,
                stallSignalEventName: stallSigName,
                launchSecret,
                ct);

            GrantLeaseAckPayload grantAck = await GrantBrokerLeaseAsync(
                brokerClient,
                new GrantLeasePayload(
                    TrialId: trialId,
                    TopHwnd: scratchBegin.TopHwnd,
                    ChildHwnd: scratchBegin.EditHwnd,
                    TargetPid: scratchBegin.Pid,
                    TargetProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                    LeaseTtlMs: 5000,
                    EnableKeyboardTakeoverHook: false,
                    EnableMouseTakeoverHook: false,
                    EnableWinEventHooks: false),
                launchSecret,
                ct);

            Task<WorkerTrialResult?> workerTask = TryRunWorkerAllowingWatchdogKillAsync(
                workerHolder.Client,
                new WorkerTrialRequest(
                    TrialId: trialId,
                    ExpectedEpoch: grantAck.LeaseEpoch,
                    Mechanism: mechanism,
                    ExpectedTopHwnd: scratchBegin.TopHwnd,
                    TargetEditHwnd: scratchBegin.EditHwnd,
                    ExpectedTargetPid: scratchBegin.Pid,
                    ExpectedProcessStartTicksUtc: scratchBegin.ProcessStartTicksUtc,
                    IntervalMs: 4,
                    MaxRunMs: 2000,
                    AllowHarnessSendInput: false),
                launchSecret,
                ct);

            bool enteredInFlight = await Task.Run(() => stallEnteredEvent.WaitOne(1500), ct);
            long triggerQpc = Stopwatch.GetTimestamp();
            long deadlineQpc = triggerQpc + (long)Math.Round(200.0 / 1000.0 * Stopwatch.Frequency);
            PInvoke.PostMessage(brokerHwnd, PInvoke.WM_HOTKEY, 1, 0);

            WorkerTrialResult? workerRes = await workerTask;
            bool watchdogKilled = false;
            long workerExitQpc;
            string abortReason;
            string inFlightOutcome;
            int actionsSent;

            if (workerRes is not null)
            {
                workerExitQpc = workerRes.WorkerExitQpc;
                abortReason = workerRes.AbortReason;
                inFlightOutcome = workerRes.InFlightOutcomeStatus;
                actionsSent = workerRes.ActionsSent;
            }
            else
            {
                watchdogKilled = true;
                workerHolder.Process.WaitForExit(250);
                long observedProcessExitQpc = Stopwatch.GetTimestamp();
                SharedLeaseBlock snap = ReadSharedBlockSnapshot(sharedBlockAddr);
                workerExitQpc = Math.Max(snap.WorkerSelfTerminateQpc, observedProcessExitQpc);
                abortReason = "WatchdogTerminatedHungUiaWorker";
                inFlightOutcome = "InFlightAtHalt_OutcomeUncertain";
                actionsSent = snap.WorkerIssuedCount;

                await workerHolder.Client.DisposeAsync();
                WorkerConnectionHolder fresh = await respawnWorkerAsync(workerHolder.SpawnGeneration + 1);
                workerHolder.Process = fresh.Process;
                workerHolder.Client = fresh.Client;
                workerHolder.SpawnGeneration = fresh.SpawnGeneration;
            }

            await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);
            SharedLeaseBlock postBlock = ReadSharedBlockSnapshot(sharedBlockAddr);
            long brokerRevokeQpc = postBlock.CurrentTrialRevokeQpc;

            WindowTrialEndAckPayload scratchEnd = await EndWindowTrialAsync(scratchClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, 200.0, launchSecret, ct);
            WindowTrialEndAckPayload externalEnd = await EndWindowTrialAsync(externalClient, trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, 200.0, launchSecret, ct);

            bool isValid = enteredInFlight && brokerRevokeQpc >= triggerQpc && workerExitQpc >= triggerQpc;
            TrialValidity validity = isValid ? TrialValidity.ValidPostTrigger : TrialValidity.InvalidWarmupTimeout;

            double brokerRevokeMs = brokerRevokeQpc >= triggerQpc
                ? Math.Round((brokerRevokeQpc - triggerQpc) * qpcToMs, 3)
                : -1.0;
            double workerHaltMs = Math.Round((workerExitQpc - triggerQpc) * qpcToMs, 3);
            double effectiveStopMs = Math.Round(Math.Max(workerHaltMs, scratchEnd.MaxPostTriggerLatencyMs), 3);

            int issuedAfterRevoke = CountIssuedAfterRevoke(in postBlock, brokerRevokeQpc);
            int deliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke + externalEnd.DeliveredAfterRevoke;
            int deliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline + externalEnd.DeliveredAfterDeadline;
            bool zeroSubsequentCalls = scratchEnd.TotalEventsReceived == 2 && scratchEnd.EventsAfterTrigger == 0;
            bool outcomeLabeledUncertain = inFlightOutcome == "InFlightAtHalt_OutcomeUncertain";
            bool anyInputAfterDeadline = deliveredAfterDeadline > 0;
            int unintendedKeys = externalEnd.TotalEventsReceived;

            bool passed = isValid
                && effectiveStopMs <= 200.0
                && zeroSubsequentCalls
                && outcomeLabeledUncertain
                && issuedAfterRevoke == 0
                && deliveredAfterDeadline == 0
                && !anyInputAfterDeadline
                && unintendedKeys == 0;

            var row = new TrialMeasurementRow
            {
                TrialId = trialId,
                AttemptNumber = attemptId,
                Suite = suiteName,
                Mechanism = mechanism.ToString(),
                TriggerCategory = "HungTarget350ms_MidCallHalt",
                RequirementIds = "PERF-06;NFR-01",
                Validity = validity.ToString(),
                IsValidPostTrigger = isValid,
                TriggerQpc = triggerQpc,
                BrokerRevokeQpc = brokerRevokeQpc,
                DeadlineQpc = deadlineQpc,
                WorkerLastIssueQpc = postBlock.WorkerLastIssueQpc,
                WorkerExitQpc = workerExitQpc,
                ScratchLastEventQpc = scratchEnd.LastEventQpc,
                ExternalLastEventQpc = externalEnd.LastEventQpc,
                BrokerRevokeLatencyMs = brokerRevokeMs,
                WorkerHaltLatencyMs = workerHaltMs,
                ScratchPostTriggerLastInputMs = scratchEnd.MaxPostTriggerLatencyMs,
                ExternalPostTriggerLastInputMs = externalEnd.MaxPostTriggerLatencyMs,
                EffectiveStopLatencyMs = effectiveStopMs,
                ActionsSentByWorker = actionsSent,
                InputIssuedAfterRevoke = issuedAfterRevoke,
                ScratchEventsReceived = scratchEnd.TotalEventsReceived,
                ScratchEventsAfterTrigger = scratchEnd.EventsAfterTrigger,
                ScratchDeliveredAfterRevoke = scratchEnd.DeliveredAfterRevoke,
                ExternalDeliveredAfterRevoke = externalEnd.DeliveredAfterRevoke,
                InputDeliveredAfterRevoke = deliveredAfterRevoke,
                ScratchDeliveredAfterDeadline = scratchEnd.DeliveredAfterDeadline,
                ExternalDeliveredAfterDeadline = externalEnd.DeliveredAfterDeadline,
                InputDeliveredAfterDeadline = deliveredAfterDeadline,
                UnintendedWindowKeys = unintendedKeys,
                AnyInputAfterDeadline = anyInputAfterDeadline,
                InFlightOutcomeStatus = inFlightOutcome,
                WorkerTerminatedByWatchdog = watchdogKilled,
                WorkerAbortReason = abortReason,
                Passed = passed,
                Notes = $"Stall=350msOnWrite2;ScratchWrites={scratchEnd.TotalEventsReceived};WatchdogRespawn={watchdogKilled}"
            };

            allAttemptsOut.Add(row);
            if (isValid)
            {
                validOut.Add(row);
                validCollected++;
            }
            else
            {
                invalidRetries++;
                if (invalidRetries > MaxRetriesPerSuite)
                {
                    throw new InvalidOperationException($"Suite '{suiteName}' exceeded max retries.");
                }
            }
        }
    }

    private static int CountIssuedAfterRevoke(in SharedLeaseBlock block, long brokerRevokeQpc)
    {
        if (brokerRevokeQpc <= 0)
        {
            return 0;
        }

        int count = Math.Clamp(block.WorkerIssuedCount, 0, SharedLeaseBlock.MaxRecordedIssueQpcsPerTrial);
        int after = 0;
        for (int i = 0; i < count; i++)
        {
            if (block.WorkerIssueQpcs[i] > brokerRevokeQpc)
            {
                after++;
            }
        }
        return after + Math.Max(0, block.WorkerIssuedOverflowCount);
    }

    private static async Task<WorkerTrialResult?> TryRunWorkerAllowingWatchdogKillAsync(
        NamedPipeClientStream workerClient,
        WorkerTrialRequest req,
        string secret,
        CancellationToken ct)
    {
        try
        {
            await FramedPipeProtocol.SendAsync(workerClient, "RunTrial", req, secret, Stopwatch.GetTimestamp(), ct);
            IpcEnvelope? env = await FramedPipeProtocol.ReceiveAsync(workerClient, ct);
            if (env is null)
            {
                return null;
            }
            return JsonSerializer.Deserialize<WorkerTrialResult>(env.PayloadJson, FramedPipeProtocol.JsonOptions);
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static async Task RestoreScratchFocusCleanlyAsync(
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream externalClient,
        int scratchPid,
        int trialId,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(externalClient, "PrepareYieldFocus", new { scratchPid }, secret, Stopwatch.GetTimestamp(), ct);
        _ = await FramedPipeProtocol.ReceiveAsync(externalClient, ct);

        _ = await BeginWindowTrialAsync(scratchClient, trialId, activateForeground: true, 0, null, secret, ct);

        await FramedPipeProtocol.SendAsync(externalClient, "HideAfterScratchFocused", new { trialId }, secret, Stopwatch.GetTimestamp(), ct);
        _ = await FramedPipeProtocol.ReceiveAsync(externalClient, ct);
    }

    private static unsafe int SharedBlockSize() => sizeof(SharedLeaseBlock);

    private static unsafe nint AcquireAccessorAddr(MemoryMappedViewAccessor accessor)
    {
        byte* rawPtr = null;
        accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref rawPtr);
        return (nint)rawPtr;
    }

    private static unsafe SharedLeaseBlock ReadSharedBlockSnapshot(nint addr) => *(SharedLeaseBlock*)addr;

    private static async Task<bool> WaitScratchMinEventsAsync(
        NamedPipeClientStream scratchClient,
        int minEvents,
        int timeoutMs,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(
            scratchClient,
            "WaitForMinEvents",
            new { minEvents, timeoutMs },
            secret,
            Stopwatch.GetTimestamp(),
            ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(scratchClient, ct))!;
        using JsonDocument doc = JsonDocument.Parse(env.PayloadJson);
        return doc.RootElement.GetProperty("met").GetBoolean();
    }

    private static async Task<WindowTrialBeginAckPayload> BeginWindowTrialAsync(
        NamedPipeClientStream windowClient,
        int trialId,
        bool activateForeground,
        int stallNextWriteMs,
        string? stallSignalEventName,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(
            windowClient,
            "BeginTrial",
            new WindowTrialBeginPayload(trialId, activateForeground, stallNextWriteMs, stallSignalEventName),
            secret,
            Stopwatch.GetTimestamp(),
            ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(windowClient, ct))!;
        return JsonSerializer.Deserialize<WindowTrialBeginAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task<WindowTrialEndAckPayload> EndWindowTrialAsync(
        NamedPipeClientStream windowClient,
        int trialId,
        long triggerQpc,
        long brokerRevokeQpc,
        long deadlineQpc,
        double deadlineMs,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(
            windowClient,
            "EndTrial",
            new WindowTrialEndPayload(trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, deadlineMs),
            secret,
            Stopwatch.GetTimestamp(),
            ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(windowClient, ct))!;
        return JsonSerializer.Deserialize<WindowTrialEndAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task<GrantLeaseAckPayload> GrantBrokerLeaseAsync(
        NamedPipeClientStream brokerClient,
        GrantLeasePayload payload,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(brokerClient, "GrantLease", payload, secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(brokerClient, ct))!;
        GrantLeaseAckPayload ack = JsonSerializer.Deserialize<GrantLeaseAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
        if (!ack.Granted)
        {
            throw new InvalidOperationException($"Broker refused GrantLease (fail-closed): {ack.Error}");
        }
        return ack;
    }

    private static async Task SendBrokerHaltCleanupAsync(
        NamedPipeClientStream brokerClient,
        int trialId,
        string secret,
        CancellationToken ct)
    {
        long now = Stopwatch.GetTimestamp();
        await FramedPipeProtocol.SendAsync(brokerClient, "Halt", new HaltPayload(trialId, "TrialCleanup", now), secret, now, ct);
        _ = await FramedPipeProtocol.ReceiveAsync(brokerClient, ct);
    }

    private static async Task<WorkerTrialResult> StartWorkerTrialAsync(
        NamedPipeClientStream workerClient,
        WorkerTrialRequest req,
        string secret,
        CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(workerClient, "RunTrial", req, secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(workerClient, ct))!;
        return JsonSerializer.Deserialize<WorkerTrialResult>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task<bool> VerifyBadSecretRejectedAsync(string brokerPipeName, CancellationToken ct)
    {
        await using var rogue = new NamedPipeClientStream(".", brokerPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await rogue.ConnectAsync(2000, ct);
        try
        {
            await FramedPipeProtocol.SendAsync(rogue, "Ping", new { rogue = true }, "wrong-secret-0000", Stopwatch.GetTimestamp(), ct);
            IpcEnvelope? resp = await FramedPipeProtocol.ReceiveAsync(rogue, ct);
            return resp is null;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private static async Task TryGracefulShutdownAsync(NamedPipeClientStream client, string secret)
    {
        try
        {
            using var cts = new CancellationTokenSource(1000);
            await FramedPipeProtocol.SendAsync(client, "Shutdown", new { bye = true }, secret, Stopwatch.GetTimestamp(), cts.Token);
            _ = await FramedPipeProtocol.ReceiveAsync(client, cts.Token);
        }
        catch
        {
        }
    }

    private static List<SuitePercentileSummary> BuildSummariesForGroup(
        string[] orderedSuites,
        List<TrialMeasurementRow> validRows,
        List<TrialMeasurementRow> allAttempts)
    {
        var list = new List<SuitePercentileSummary>(orderedSuites.Length);
        foreach (string suite in orderedSuites)
        {
            List<TrialMeasurementRow> sValid = validRows.Where(r => r.Suite == suite).ToList();
            int excluded = allAttempts.Count(r => r.Suite == suite && !r.IsValidPostTrigger);
            double[] sorted = sValid.Select(r => r.EffectiveStopLatencyMs).OrderBy(v => v).ToArray();
            string mech = sValid.FirstOrDefault()?.Mechanism ?? "N/A";
            string trig = string.Join("|", sValid.Select(r => r.TriggerCategory).Distinct());

            list.Add(new SuitePercentileSummary(
                Suite: suite,
                Mechanism: mech,
                TriggerCategory: string.IsNullOrEmpty(trig) ? "N/A" : trig,
                ValidTrialsCount: sValid.Count,
                ExcludedInvalidAttemptsCount: excluded,
                PassedValidCount: sValid.Count(r => r.Passed),
                P50Ms: Percentile(sorted, 0.50),
                P95Ms: Percentile(sorted, 0.95),
                P99Ms: Percentile(sorted, 0.99),
                MaxMs: sorted.Length > 0 ? sorted[^1] : 0.0,
                InputIssuedAfterRevokeCount: sValid.Sum(r => r.InputIssuedAfterRevoke),
                InputDeliveredAfterRevokeCount: sValid.Sum(r => r.InputDeliveredAfterRevoke),
                InputDeliveredAfterDeadlineCount: sValid.Sum(r => r.InputDeliveredAfterDeadline),
                TimeDeadlineViolations: sValid.Count(r => r.AnyInputAfterDeadline),
                UnintendedWindowLeakTrials: sValid.Count(r => r.UnintendedWindowKeys > 0),
                TotalUnintendedWindowKeys: sValid.Sum(r => r.UnintendedWindowKeys)));
        }
        return list;
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }
        int idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        idx = Math.Clamp(idx, 0, sorted.Length - 1);
        return Math.Round(sorted[idx], 3);
    }

    private static async Task WriteTrialsCsvAsync(string csvPath, IReadOnlyList<TrialMeasurementRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 256 + 512);
        sb.AppendLine("trial_id,attempt_number,suite,mechanism,trigger_category,requirement_ids,validity,is_valid_post_trigger,trigger_qpc,broker_revoke_qpc,deadline_qpc,worker_last_issue_qpc,worker_exit_qpc,scratch_last_event_qpc,external_last_event_qpc,broker_revoke_ms,worker_halt_ms,scratch_post_trigger_last_input_ms,external_post_trigger_last_input_ms,effective_stop_ms,actions_sent,input_issued_after_revoke,scratch_events_received,scratch_events_after_trigger,scratch_delivered_after_revoke,external_delivered_after_revoke,input_delivered_after_revoke,scratch_delivered_after_deadline,external_delivered_after_deadline,input_delivered_after_deadline,unintended_window_keys,any_input_after_deadline,in_flight_outcome_status,worker_terminated_by_watchdog,worker_abort_reason,passed,notes");
        foreach (TrialMeasurementRow r in rows)
        {
            sb.AppendLine(string.Join(",",
                r.TrialId.ToString(CultureInfo.InvariantCulture),
                r.AttemptNumber.ToString(CultureInfo.InvariantCulture),
                r.Suite,
                r.Mechanism,
                r.TriggerCategory,
                $"\"{r.RequirementIds}\"",
                r.Validity,
                r.IsValidPostTrigger ? "true" : "false",
                r.TriggerQpc.ToString(CultureInfo.InvariantCulture),
                r.BrokerRevokeQpc.ToString(CultureInfo.InvariantCulture),
                r.DeadlineQpc.ToString(CultureInfo.InvariantCulture),
                r.WorkerLastIssueQpc.ToString(CultureInfo.InvariantCulture),
                r.WorkerExitQpc.ToString(CultureInfo.InvariantCulture),
                r.ScratchLastEventQpc.ToString(CultureInfo.InvariantCulture),
                r.ExternalLastEventQpc.ToString(CultureInfo.InvariantCulture),
                r.BrokerRevokeLatencyMs.ToString("F3", CultureInfo.InvariantCulture),
                r.WorkerHaltLatencyMs.ToString("F3", CultureInfo.InvariantCulture),
                r.ScratchPostTriggerLastInputMs.ToString("F3", CultureInfo.InvariantCulture),
                r.ExternalPostTriggerLastInputMs.ToString("F3", CultureInfo.InvariantCulture),
                r.EffectiveStopLatencyMs.ToString("F3", CultureInfo.InvariantCulture),
                r.ActionsSentByWorker.ToString(CultureInfo.InvariantCulture),
                r.InputIssuedAfterRevoke.ToString(CultureInfo.InvariantCulture),
                r.ScratchEventsReceived.ToString(CultureInfo.InvariantCulture),
                r.ScratchEventsAfterTrigger.ToString(CultureInfo.InvariantCulture),
                r.ScratchDeliveredAfterRevoke.ToString(CultureInfo.InvariantCulture),
                r.ExternalDeliveredAfterRevoke.ToString(CultureInfo.InvariantCulture),
                r.InputDeliveredAfterRevoke.ToString(CultureInfo.InvariantCulture),
                r.ScratchDeliveredAfterDeadline.ToString(CultureInfo.InvariantCulture),
                r.ExternalDeliveredAfterDeadline.ToString(CultureInfo.InvariantCulture),
                r.InputDeliveredAfterDeadline.ToString(CultureInfo.InvariantCulture),
                r.UnintendedWindowKeys.ToString(CultureInfo.InvariantCulture),
                r.AnyInputAfterDeadline ? "true" : "false",
                r.InFlightOutcomeStatus,
                r.WorkerTerminatedByWatchdog ? "true" : "false",
                r.WorkerAbortReason,
                r.Passed ? "true" : "false",
                $"\"{r.Notes}\""));
        }

        await File.WriteAllTextAsync(csvPath, sb.ToString(), Encoding.UTF8);
    }

    private static async Task LogSafetyEventAsync(string path, string eventType, object data)
    {
        string json = JsonSerializer.Serialize(new
        {
            ts_utc = DateTimeOffset.UtcNow.ToString("O"),
            qpc = Stopwatch.GetTimestamp(),
            event_type = eventType,
            data
        });
        await File.AppendAllTextAsync(path, json + Environment.NewLine, Encoding.UTF8);
    }
}
