using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace Orbit.P009.Harness;

public sealed record ManualHidTrialRow(
    int TrialId,
    int AttemptNumber,
    string Phase,
    string ExpectedTrigger,
    string ActualRevokeReason,
    int LlTriggerCode,
    bool MouseEventWasMove,
    long BrokerRevokeQpc,
    long WorkerExitQpc,
    long ScratchLastEventQpc,
    double WorkerHaltFromRevokeMs,
    int ActionsSent,
    int InputIssuedAfterRevoke,
    int ScratchDeliveredAfterRevoke,
    int NonLetterKeysPassedThrough,
    long LlHookSyntheticIgnoredDelta,
    long LlHookPhysicalKeysDelta,
    long LlHookMouseRevokesDelta,
    long LlHookMouseMicroJitterIgnoredDelta,
    long RawKbZeroDelta,
    long RawKbNonZeroDelta,
    long RawMouseZeroDelta,
    long RawMouseNonZeroDelta,
    long RawTouchpadHidZeroDelta,
    long RawTouchpadHidNonZeroDelta,
    long LastRawPhysicalKbQpc,
    long LastRawPhysicalMouseQpc,
    long LastRawPhysicalTouchpadHidQpc,
    int SpaceKeysReceived,
    bool KeyboardHookActiveAtGrant,
    bool MouseHookActiveAtGrant,
    long RawKbDroppedDelta,
    long RawMouseDroppedDelta,
    long RawTouchpadHidDroppedDelta,
    long RawUnclassifiedDroppedDelta,
    bool RawTelemetryComplete,
    bool Passed,
    string Notes);

/// <summary>
/// Interactive, owner-attended manual physical HID verification runner (M1-M3).
/// - Zero synthetic triggers: every takeover/hotkey must come from the owner's actual fingers.
/// - WH_KEYBOARD_LL and WH_MOUSE_LL remain strictly retained throughout.
/// - Writes ONLY to experiments/P0-09/results-manual/ (refuses to touch results/ or results-v2.1/).
/// </summary>
public static class ManualPhysicalCheckRunner
{
    private const int ManualSessionTimeoutSeconds = 300;
    private const int DefaultTrialsPerCheck = 5;

    public static async Task<int> RunAttendedSessionAsync(string[] args, string defaultResultsDir)
    {
        if (args.Any(a => string.Equals(a, "--help", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "-h", StringComparison.OrdinalIgnoreCase)))
        {
            PrintUsage(defaultResultsDir);
            return 0;
        }

        string resultsDir = GetArgValue(args, "--results") ?? defaultResultsDir;
        string experimentDir = Path.GetDirectoryName(Path.GetFullPath(defaultResultsDir)) ?? string.Empty;
        IReadOnlyList<string> protectedRoots = BuildProtectedHistoricalRoots(experimentDir);
        string normalizedOut = ValidateAndResolveSafeOutputDirectory(resultsDir, experimentDir, protectedRoots);

        bool skipM3Arg = args.Any(a => string.Equals(a, "--skip-m3", StringComparison.OrdinalIgnoreCase));
        int trialsPerCheck = DefaultTrialsPerCheck;
        string? trialsStr = GetArgValue(args, "--trials-per-check");
        if (int.TryParse(trialsStr, out int parsedTrials))
        {
            trialsPerCheck = Math.Clamp(parsedTrials, 1, 20);
        }

        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout(ManualSessionTimeoutSeconds);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ManualSessionTimeoutSeconds - 5));
        Stopwatch totalSw = Stopwatch.StartNew();

        Directory.CreateDirectory(normalizedOut);
        // Re-resolve and re-validate immediately after creation to close the check-before-create window
        normalizedOut = ValidateAndResolveSafeOutputDirectory(normalizedOut, experimentDir, protectedRoots);
        string safetyEventsPath = EnsureSafeOutputFilePath(normalizedOut, "manual_safety_events.jsonl", protectedRoots);
        if (File.Exists(safetyEventsPath))
        {
            File.Delete(safetyEventsPath);
        }

        ElevationCheckResult selfElev = ProcessSafetyGuards.InspectProcessElevationFailClosed((uint)Environment.ProcessId);
        if (selfElev.IsElevated || !selfElev.SafeForNonElevatedInput)
        {
            Console.Error.WriteLine($"SAFETY ABORT (SR-08): Refusing to run elevated or with unreadable token ({selfElev.Detail}).");
            return 2;
        }

        string sessionId = Guid.NewGuid().ToString("N")[..12];
        string launchSecret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        string exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot resolve executable path.");

        (SafeFileHandle jobObject, bool jobNonInheritable) = ProcessSafetyGuards.CreateKillOnCloseJobObject();
        using SafeFileHandle jobGuard = jobObject;
        if (!jobNonInheritable)
        {
            Console.Error.WriteLine("SAFETY ABORT: Job Object handle could not be made non-inheritable. No child process was started.");
            await LogSafetyEventAsync(safetyEventsPath, protectedRoots, "ManualSessionPreconditionFailed", new { jobNonInheritable });
            return 2;
        }

        var childProcesses = new List<Process>();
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

        string scratchPipeName = $"orbit-p009-m-scratch-{sessionId}";
        string workerPipeName = $"orbit-p009-m-worker-{sessionId}";

        Console.WriteLine("=== ORBIT P0-09 — Attended Manual Physical HID Checks (M1–M3) ===");
        Console.WriteLine($"Session ID      : {sessionId} | Results Dir: {normalizedOut}");
        Console.WriteLine($"Safety Limits   : Non-elevated | ScratchWindow only | {ManualSessionTimeoutSeconds}s session watchdog | <=8s per-trial typing lease | $0 | 0 network");
        Console.WriteLine("Hook Policy     : WH_KEYBOARD_LL and WH_MOUSE_LL RETAINED throughout. No synthetic triggers used.");
        Console.WriteLine("Trials per check: " + trialsPerCheck + " (preliminary owner verification; does NOT auto-retire hooks).");
        Console.WriteLine();

        try
        {
            // Broker/Scratch/Worker use distinct session prefix so we pass exact timeout
            Process brokerProc = SpawnRole($"--role broker --session {sessionId} --timeout {ManualSessionTimeoutSeconds}");
            await using var brokerClient = new NamedPipeClientStream(".", $"orbit-p009-broker-{sessionId}", PipeDirection.InOut, PipeOptions.Asynchronous);
            await brokerClient.ConnectAsync(5000, cts.Token);

            await FramedPipeProtocol.SendAsync(brokerClient, "Ping", new { manual = true }, launchSecret, Stopwatch.GetTimestamp(), cts.Token);
            IpcEnvelope pongEnv = (await FramedPipeProtocol.ReceiveAsync(brokerClient, cts.Token))!;
            using JsonDocument pongDoc = JsonDocument.Parse(pongEnv.PayloadJson);
            bool daclOk = pongDoc.RootElement.GetProperty("daclOk").GetBoolean();
            bool hotkeyRegistered = pongDoc.RootElement.GetProperty("hotkeyRegistered").GetBoolean();
            bool desktopSwitchSupported = pongDoc.RootElement.GetProperty("desktopSwitchHookSupported").GetBoolean();
            bool rawInputRegistered = pongDoc.RootElement.GetProperty("rawInputRegistered").GetBoolean();
            int rawInputRegistrationError = pongDoc.RootElement.GetProperty("rawInputRegistrationError").GetInt32();
            if (!daclOk || !rawInputRegistered)
            {
                Console.Error.WriteLine($"SAFETY ABORT: Preconditions failed (PipeDACL={daclOk}, RawInputRegistered={rawInputRegistered}, RawInputError={rawInputRegistrationError}). No ScratchWindow or InputWorker was started.");
                await LogSafetyEventAsync(safetyEventsPath, protectedRoots, "ManualSessionPreconditionFailed", new
                {
                    daclOk,
                    rawInputRegistered,
                    rawInputRegistrationError,
                    jobNonInheritable
                });
                return 2;
            }

            Process scratchProc = SpawnRole($"--role scratch-window --pipe {scratchPipeName} --timeout {ManualSessionTimeoutSeconds}");
            Process workerProc = SpawnRole($"--role input-worker --session {sessionId} --pipe {workerPipeName} --timeout {ManualSessionTimeoutSeconds}");

            await using var scratchClient = new NamedPipeClientStream(".", scratchPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await using var workerClient = new NamedPipeClientStream(".", workerPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(
                scratchClient.ConnectAsync(5000, cts.Token),
                workerClient.ConnectAsync(5000, cts.Token));

            string mmfName = $"Local\\OrbitP009Lease_{sessionId}";
            using var mmf = MemoryMappedFile.OpenExisting(mmfName, MemoryMappedFileRights.Read);
            using MemoryMappedViewAccessor accessor = mmf.CreateViewAccessor(0, SharedBlockSize(), MemoryMappedFileAccess.Read);
            nint sharedBlockAddr = AcquireAccessorAddr(accessor);

            var validTrials = new List<ManualHidTrialRow>();
            var allAttempts = new List<ManualHidTrialRow>();
            int attemptCounter = 0;
            bool m3Skipped = skipM3Arg;
            bool abortedEarly = false;
            string? sessionAbortReason = null;
            var hookCorrelationStats = new HookCorrelationStats();

            await LogSafetyEventAsync(safetyEventsPath, protectedRoots, "ManualSessionStarted", new
            {
                selfPid = Environment.ProcessId,
                brokerPid = brokerProc.Id,
                scratchPid = scratchProc.Id,
                workerPid = workerProc.Id,
                selfNonElevated = !selfElev.IsElevated,
                jobNonInheritable,
                daclOk,
                hotkeyRegistered,
                desktopSwitchSupported,
                trialsPerCheck,
                hooksRetained = true
            });

            try
            {
                Console.WriteLine($"Ready: Hotkey(Ctrl+Alt+Bksp)={hotkeyRegistered}, DesktopSwitchHook={desktopSwitchSupported}, PipeDACL={daclOk}, JobNonInherit={jobNonInheritable}");

                // M1a: Physical Keyboard Takeover (SPACEBAR)
                if (!abortedEarly && sessionAbortReason is null)
                {
                    Console.WriteLine();
                    Console.WriteLine($"--- M1a: Physical Keyboard Takeover ({trialsPerCheck} trials) ---");
                    Console.WriteLine("Instructions: Keep hands OFF the touchpad/mouse. Once harmless letters start typing in ScratchWindow, tap SPACEBAR once physically.");
                    string choice = PromptChoice("Press [Enter] to start M1a, or [Q] to quit safely: ");
                    if (choice == "q") abortedEarly = true;
                    else
                    {
                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M1a_PhysicalKeyboardTakeover",
                            expectedTrigger: "PhysicalSpacebarKeydown",
                            requiredReason: RevokeReasonCode.TakeoverPhysicalKeyboard,
                            requireMoveEvent: null,
                            requirePassThroughSpace: true,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 8000,
                            trialCount: trialsPerCheck,
                            bannerPrompt: "M1a ({0}/{1}): Hands off mouse! Tap SPACEBAR once to stop typing.",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);
                    }
                }

                // M1b: Real Physical Ctrl+Alt+Backspace Hotkey (WH_KEYBOARD_LL disabled for M1b so Ctrl doesn't preempt WM_HOTKEY)
                if (!abortedEarly && sessionAbortReason is null)
                {
                    Console.WriteLine();
                    Console.WriteLine($"--- M1b: Physical Global Hotkey Ctrl+Alt+Backspace ({trialsPerCheck} trials) ---");
                    if (!hotkeyRegistered)
                    {
                        sessionAbortReason = "M1b precondition failed: Ctrl+Alt+Backspace hotkey is not registered (hotkeyRegistered=false). Phase not started.";
                        Console.WriteLine($"SAFETY ABORT: {sessionAbortReason}");
                    }
                    else
                    {
                        Console.WriteLine("Instructions: ONLY WH_KEYBOARD_LL is paused during M1b so Ctrl/Alt do not pre-revoke before Backspace.");
                        Console.WriteLine("              WH_MOUSE_LL stays installed and active. WH_KEYBOARD_LL is restored and verified right after M1b.");
                        Console.WriteLine("              Once typing starts in ScratchWindow, press physical Ctrl + Alt + Backspace together once.");
                        string choice = PromptChoice("Press [Enter] to start M1b, or [Q] to quit safely: ");
                        if (choice == "q") abortedEarly = true;
                        else
                        {
                            try
                            {
                                sessionAbortReason ??= await RunManualPhaseAsync(
                                    phaseName: "M1b_PhysicalHotkey_CtrlAltBackspace",
                                    expectedTrigger: "PhysicalCtrlAltBackspace",
                                    requiredReason: RevokeReasonCode.GlobalHotkey,
                                    requireMoveEvent: null,
                                    requirePassThroughSpace: false,
                                    enableKeyboardTakeoverHook: false,
                                    enableMouseTakeoverHook: true,
                                    maxTypingMs: 8000,
                                    trialCount: trialsPerCheck,
                                    bannerPrompt: "M1b ({0}/{1}): Press physical Ctrl + Alt + Backspace to halt.",
                                    scratchPid: scratchProc.Id,
                                    sharedBlockAddr: sharedBlockAddr,
                                    brokerClient: brokerClient,
                                    scratchClient: scratchClient,
                                    workerClient: workerClient,
                                    launchSecret: launchSecret,
                                    validOut: validTrials,
                                    allAttemptsOut: allAttempts,
                                    nextAttemptId: () => ++attemptCounter,
                                    ct: cts.Token);
                            }
                            finally
                            {
                                // M1b-scoped restoration: runs after success, failure, cancellation, timeout or exception
                                string? restoreError = await RestoreAndVerifyAllTakeoverHooksAsync(
                                    brokerClient,
                                    sharedBlockAddr,
                                    launchSecret,
                                    safetyEventsPath,
                                    protectedRoots,
                                    hookCorrelationStats);
                                if (restoreError is not null)
                                {
                                    string restoreReason = $"M1b WH_KEYBOARD_LL restoration failed; lease revoked and session aborted: {restoreError}";
                                    sessionAbortReason = sessionAbortReason is null ? restoreReason : $"{sessionAbortReason} | {restoreReason}";
                                    Console.WriteLine($"SAFETY ABORT: {restoreReason}");
                                }
                                else
                                {
                                    Console.WriteLine("M1b: WH_KEYBOARD_LL restored and verified; WH_MOUSE_LL verified active.");
                                }
                            }
                        }
                    }
                }

                // M2a: Built-in Precision Touchpad Rest / Deadzone Baseline (3 seconds hands completely off)
                if (!abortedEarly && sessionAbortReason is null)
                {
                    Console.WriteLine();
                    Console.WriteLine("--- M2a: Built-in Precision Touchpad Hands-Off Baseline (1 x 3.0s trial) ---");
                    Console.WriteLine("Instructions: Keep ALL hands completely OFF keyboard, touchpad, and mouse for 3 full seconds to check for false jitter revokes.");
                    string choice = PromptChoice("Press [Enter] to start M2a, or [Q] to quit safely: ");
                    if (choice == "q") abortedEarly = true;
                    else
                    {
                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M2a_TouchpadRestDeadzoneBaseline",
                            expectedTrigger: "HandsOff_3s_NoRevoke",
                            requiredReason: RevokeReasonCode.None,
                            requireMoveEvent: null,
                            requirePassThroughSpace: false,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 3000,
                            trialCount: 1,
                            bannerPrompt: "M2a ({0}/{1}): HANDS COMPLETELY OFF for 3 seconds (jitter test)...",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);
                    }
                }

                // M2b: Built-in Precision Touchpad Move > 8 px
                if (!abortedEarly && sessionAbortReason is null)
                {
                    Console.WriteLine();
                    Console.WriteLine($"--- M2b: Built-in Precision Touchpad Movement > 8 px ({trialsPerCheck} trials) ---");
                    Console.WriteLine("Instructions: Once typing starts, slide one finger > 8 px on the built-in Precision Touchpad.");
                    string choice = PromptChoice("Press [Enter] to start M2b, or [Q] to quit safely: ");
                    if (choice == "q") abortedEarly = true;
                    else
                    {
                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M2b_TouchpadMoveTakeover",
                            expectedTrigger: "TouchpadMoveGt8px",
                            requiredReason: RevokeReasonCode.TakeoverPhysicalMouse,
                            requireMoveEvent: true,
                            requirePassThroughSpace: false,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 8000,
                            trialCount: trialsPerCheck,
                            bannerPrompt: "M2b ({0}/{1}): Glide finger > 8 px on BUILT-IN TOUCHPAD.",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);
                    }
                }

                // M2c: Built-in Precision Touchpad Tap / Left-Click (0 px deadzone)
                if (!abortedEarly && sessionAbortReason is null)
                {
                    Console.WriteLine();
                    Console.WriteLine($"--- M2c: Built-in Precision Touchpad Tap / Left-Click ({trialsPerCheck} trials) ---");
                    Console.WriteLine("Instructions: Rest the cursor inside the Scratch window FIRST so it stays still, then tap/left-click once with the touchpad.");
                    string choice = PromptChoice("Press [Enter] to start M2c, or [Q] to quit safely: ");
                    if (choice == "q") abortedEarly = true;
                    else
                    {
                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M2c_TouchpadClickTakeover",
                            expectedTrigger: "TouchpadTapOrLeftClick",
                            requiredReason: RevokeReasonCode.TakeoverPhysicalMouse,
                            requireMoveEvent: false,
                            requirePassThroughSpace: false,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 8000,
                            trialCount: trialsPerCheck,
                            bannerPrompt: "M2c ({0}/{1}): Keep cursor STILL inside window, then TAP/CLICK touchpad.",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);
                    }
                }

                // M3: External USB/Bluetooth Mouse (optional skip if not connected)
                if (!abortedEarly && sessionAbortReason is null && !skipM3Arg)
                {
                    Console.WriteLine();
                    Console.WriteLine($"--- M3: External Mouse (USB/Bluetooth) ({trialsPerCheck} move + {trialsPerCheck} click/wheel trials) ---");
                    string choice = PromptChoice("If an external mouse is attached, press [Enter] to run M3. Press [S] to skip (no mouse), or [Q] to quit: ");
                    if (choice == "q") abortedEarly = true;
                    else if (choice == "s") m3Skipped = true;
                    else
                    {
                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M3a_ExternalMouseMoveTakeover",
                            expectedTrigger: "ExternalMouseMoveGt8px",
                            requiredReason: RevokeReasonCode.TakeoverPhysicalMouse,
                            requireMoveEvent: true,
                            requirePassThroughSpace: false,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 8000,
                            trialCount: trialsPerCheck,
                            bannerPrompt: "M3a ({0}/{1}): Move EXTERNAL MOUSE > 8 px to stop typing.",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);

                        sessionAbortReason ??= await RunManualPhaseAsync(
                            phaseName: "M3b_ExternalMouseClickOrWheel",
                            expectedTrigger: "ExternalMouseClickOrWheel",
                            requiredReason: RevokeReasonCode.TakeoverPhysicalMouse,
                            requireMoveEvent: false,
                            requirePassThroughSpace: false,
                            enableKeyboardTakeoverHook: true,
                            enableMouseTakeoverHook: true,
                            maxTypingMs: 8000,
                            trialCount: trialsPerCheck,
                            bannerPrompt: "M3b ({0}/{1}): Keep cursor STILL, then CLICK or SCROLL external mouse.",
                            scratchPid: scratchProc.Id,
                            sharedBlockAddr: sharedBlockAddr,
                            brokerClient: brokerClient,
                            scratchClient: scratchClient,
                            workerClient: workerClient,
                            launchSecret: launchSecret,
                            validOut: validTrials,
                            allAttemptsOut: allAttempts,
                            nextAttemptId: () => ++attemptCounter,
                            ct: cts.Token);
                    }
                }

                if (sessionAbortReason is not null)
                {
                    abortedEarly = true;
                    await LogSafetyEventAsync(safetyEventsPath, protectedRoots, "ManualSessionSafetyAbort", new { reason = sessionAbortReason });
                }

                long staleHookCompletionsIgnored = ReadSharedBlockSnapshot(sharedBlockAddr).StaleHookConfigCompletionsIgnored;

                await TryGracefulShutdownAsync(workerClient, launchSecret);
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

                string trialsCsvPath = EnsureSafeOutputFilePath(normalizedOut, "manual_hid_trials.csv", protectedRoots);
                string attemptsCsvPath = EnsureSafeOutputFilePath(normalizedOut, "manual_all_attempts.csv", protectedRoots);
                await WriteManualCsvAsync(trialsCsvPath, validTrials);
                await WriteManualCsvAsync(attemptsCsvPath, allAttempts);

                var phaseSummaries = validTrials
                    .GroupBy(t => t.Phase)
                    .Select(g =>
                    {
                        double[] sorted = g.Select(t => t.WorkerHaltFromRevokeMs).OrderBy(x => x).ToArray();
                        return new
                        {
                            phase = g.Key,
                            trials = g.Count(),
                            passed = g.Count(t => t.Passed),
                            p50_ms = sorted.Length > 0 ? Math.Round(sorted[sorted.Length / 2], 3) : 0.0,
                            max_ms = sorted.Length > 0 ? Math.Round(sorted[^1], 3) : 0.0,
                            raw_kb_nonzero_total = g.Sum(t => t.RawKbNonZeroDelta),
                            raw_kb_zero_total = g.Sum(t => t.RawKbZeroDelta),
                            raw_mouse_nonzero_total = g.Sum(t => t.RawMouseNonZeroDelta),
                            raw_mouse_zero_total = g.Sum(t => t.RawMouseZeroDelta),
                            raw_touchpad_hid_nonzero_total = g.Sum(t => t.RawTouchpadHidNonZeroDelta),
                            raw_touchpad_hid_zero_total = g.Sum(t => t.RawTouchpadHidZeroDelta),
                            mouse_jitter_ignored_total = g.Sum(t => t.LlHookMouseMicroJitterIgnoredDelta),
                            raw_kb_dropped_total = g.Sum(t => t.RawKbDroppedDelta),
                            raw_mouse_dropped_total = g.Sum(t => t.RawMouseDroppedDelta),
                            raw_touchpad_hid_dropped_total = g.Sum(t => t.RawTouchpadHidDroppedDelta),
                            raw_unclassified_dropped_total = g.Sum(t => t.RawUnclassifiedDroppedDelta),
                            raw_telemetry_incomplete_trials = g.Count(t => !t.RawTelemetryComplete),
                            non_letter_passthrough_total = g.Sum(t => t.NonLetterKeysPassedThrough)
                        };
                    }).ToList();

                bool m1Passed = phaseSummaries.Any(p => p.phase == "M1a_PhysicalKeyboardTakeover" && p.passed == trialsPerCheck)
                    && phaseSummaries.Any(p => p.phase == "M1b_PhysicalHotkey_CtrlAltBackspace" && p.passed == trialsPerCheck);
                bool m2Passed = phaseSummaries.Any(p => p.phase == "M2a_TouchpadRestDeadzoneBaseline" && p.passed == 1)
                    && phaseSummaries.Any(p => p.phase == "M2b_TouchpadMoveTakeover" && p.passed == trialsPerCheck)
                    && phaseSummaries.Any(p => p.phase == "M2c_TouchpadClickTakeover" && p.passed == trialsPerCheck);
                bool m3Passed = !m3Skipped
                    && phaseSummaries.Any(p => p.phase == "M3a_ExternalMouseMoveTakeover" && p.passed == trialsPerCheck)
                    && phaseSummaries.Any(p => p.phase == "M3b_ExternalMouseClickOrWheel" && p.passed == trialsPerCheck);

                var summary = new
                {
                    schema_version = 1,
                    executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
                    os_version = Environment.OSVersion.VersionString,
                    qpc_frequency_hz = Stopwatch.Frequency,
                    total_duration_ms = Math.Round(totalSw.Elapsed.TotalMilliseconds, 2),
                    hooks_retained = true,
                    aborted_early = abortedEarly,
                    aborted_reason = sessionAbortReason,
                    pipe_dacl_ok = daclOk,
                    job_non_inheritable = jobNonInheritable,
                    hotkey_registered = hotkeyRegistered,
                    raw_input_registered = rawInputRegistered,
                    m1b_pauses_keyboard_hook_only = true,
                    stale_hook_config_acks_ignored = hookCorrelationStats.StaleAcksIgnored,
                    stale_hook_config_completions_ignored = staleHookCompletionsIgnored,
                    m3_skipped_no_external_mouse = m3Skipped,
                    m1_physical_keyboard_passed = m1Passed,
                    m2_precision_touchpad_passed = m2Passed,
                    m3_external_mouse_passed = m3Passed,
                    orphan_processes_remaining = orphans,
                    phases = phaseSummaries
                };

                string summaryPath = EnsureSafeOutputFilePath(normalizedOut, "manual_hid_summary.json", protectedRoots);
                await File.WriteAllTextAsync(
                    summaryPath,
                    JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                    Encoding.UTF8);

                Console.WriteLine();
                Console.WriteLine("=== MANUAL PHYSICAL HID SUMMARY (M1–M3) ===");
                Console.WriteLine($"M1 Physical Keyboard & Hotkey : {(m1Passed ? "PASS" : "INCOMPLETE/FAIL")}");
                Console.WriteLine($"M2 Built-in Precision Touchpad: {(m2Passed ? "PASS" : "INCOMPLETE/FAIL")}");
                Console.WriteLine($"M3 External Mouse             : {(m3Skipped ? "SKIPPED (no external mouse)" : (m3Passed ? "PASS" : "INCOMPLETE/FAIL"))}");
                Console.WriteLine($"WH_KEYBOARD_LL / WH_MOUSE_LL  : RETAINED (preliminary checks do not auto-retire hooks)");
                Console.WriteLine($"Orphan processes remaining    : {orphans}");
                Console.WriteLine($"Saved results                 : {summaryPath}");

                return (!abortedEarly && m1Passed && m2Passed && (m3Skipped || m3Passed) && orphans == 0) ? 0 : 1;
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
                try { if (!p.HasExited) p.Kill(); } catch { }
                finally { p.Dispose(); }
            }
        }
    }

    private static async Task<string?> RunManualPhaseAsync(
        string phaseName,
        string expectedTrigger,
        RevokeReasonCode requiredReason,
        bool? requireMoveEvent,
        bool requirePassThroughSpace,
        bool enableKeyboardTakeoverHook,
        bool enableMouseTakeoverHook,
        int maxTypingMs,
        int trialCount,
        string bannerPrompt,
        int scratchPid,
        nint sharedBlockAddr,
        NamedPipeClientStream brokerClient,
        NamedPipeClientStream scratchClient,
        NamedPipeClientStream workerClient,
        string launchSecret,
        List<ManualHidTrialRow> validOut,
        List<ManualHidTrialRow> allAttemptsOut,
        Func<int> nextAttemptId,
        CancellationToken ct)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        int completed = 0;

        while (completed < trialCount)
        {
            int attemptNum = nextAttemptId();
            int trialId = validOut.Count + 1;

            await SetScratchBannerAsync(
                scratchClient,
                string.Format(CultureInfo.InvariantCulture, bannerPrompt, completed + 1, trialCount),
                launchSecret,
                ct);

            PInvoke.AllowSetForegroundWindow((uint)scratchPid);
            WindowTrialBeginAckPayload beginAck = await BeginWindowTrialAsync(scratchClient, trialId, activateForeground: true, launchSecret, ct);
            if (!beginAck.IsForeground)
            {
                Console.WriteLine($"  [Trial {completed + 1}/{trialCount}] ScratchWindow did not acquire foreground — retrying in 1s (click ScratchWindow title bar if needed)...");
                await Task.Delay(1000, ct);
                continue;
            }

            // Brief 400 ms settle before arming lease so release of [Enter] does not trigger M1a/M2a
            await Task.Delay(400, ct);
            SharedLeaseBlock preBlock = ReadSharedBlockSnapshot(sharedBlockAddr);

            GrantLeaseAckPayload grantAck = await GrantBrokerLeaseAsync(
                brokerClient,
                new GrantLeasePayload(
                    TrialId: trialId,
                    TopHwnd: beginAck.TopHwnd,
                    ChildHwnd: beginAck.EditHwnd,
                    TargetPid: beginAck.Pid,
                    TargetProcessStartTicksUtc: beginAck.ProcessStartTicksUtc,
                    LeaseTtlMs: Math.Clamp(maxTypingMs + 500, 1000, 10_000),
                    EnableKeyboardTakeoverHook: enableKeyboardTakeoverHook,
                    EnableMouseTakeoverHook: enableMouseTakeoverHook,
                    EnableWinEventHooks: true),
                launchSecret,
                ct);

            SharedLeaseBlock postGrantBlock = ReadSharedBlockSnapshot(sharedBlockAddr);
            bool kbStateOk = grantAck.KeyboardTakeoverHookActive == enableKeyboardTakeoverHook
                && (postGrantBlock.KeyboardTakeoverHookActive == 1) == enableKeyboardTakeoverHook;
            bool mouseStateOk = grantAck.MouseTakeoverHookActive == enableMouseTakeoverHook
                && (postGrantBlock.MouseTakeoverHookActive == 1) == enableMouseTakeoverHook;
            if (!grantAck.Granted || !kbStateOk || !mouseStateOk || !grantAck.WinEventHooksActive)
            {
                // Fail closed: revoke any lease, never start the worker, abort the session
                await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);
                string reason = $"{phaseName}: hook verification failed before typing (granted={grantAck.Granted}, kb={grantAck.KeyboardTakeoverHookActive}/req={enableKeyboardTakeoverHook}, mouse={grantAck.MouseTakeoverHookActive}/req={enableMouseTakeoverHook}, winEvent={grantAck.WinEventHooksActive}, error='{grantAck.Error}'). No input sent.";
                Console.WriteLine($"SAFETY ABORT: {reason}");
                return reason;
            }

            WorkerTrialResult workerRes = await StartWorkerTrialAsync(
                workerClient,
                new WorkerTrialRequest(
                    TrialId: trialId,
                    ExpectedEpoch: grantAck.LeaseEpoch,
                    Mechanism: TargetMechanism.HarnessSendInput,
                    ExpectedTopHwnd: beginAck.TopHwnd,
                    TargetEditHwnd: beginAck.EditHwnd,
                    ExpectedTargetPid: beginAck.Pid,
                    ExpectedProcessStartTicksUtc: beginAck.ProcessStartTicksUtc,
                    IntervalMs: 12,
                    MaxRunMs: maxTypingMs,
                    AllowHarnessSendInput: true),
                launchSecret,
                ct);

            // End window capture BEFORE cleanup halt so BrokerRevokeQpc reflects the actual physical trigger (0 if hands-off baseline succeeded)
            SharedLeaseBlock postBlock = ReadSharedBlockSnapshot(sharedBlockAddr);
            long revokeQpc = postBlock.CurrentTrialRevokeQpc;
            long deadlineQpc = revokeQpc > 0 ? revokeQpc + (long)Math.Round(200.0 / 1000.0 * Stopwatch.Frequency) : 0;

            WindowTrialEndAckPayload scratchEnd = await EndWindowTrialAsync(
                scratchClient, trialId, revokeQpc > 0 ? revokeQpc : Stopwatch.GetTimestamp(), revokeQpc, deadlineQpc, 200.0, launchSecret, ct);
            await SendBrokerHaltCleanupAsync(brokerClient, trialId, launchSecret, ct);

            RevokeReasonCode actualReason = (RevokeReasonCode)postBlock.CurrentTrialRevokeReason;
            int issuedAfterRevoke = CountIssuedAfterRevoke(in postBlock, revokeQpc);
            double haltFromRevokeMs = revokeQpc > 0
                ? Math.Round(Math.Max(0.0, (workerRes.WorkerExitQpc - revokeQpc) * qpcToMs), 3)
                : 0.0;

            long synDelta = postBlock.LlHookSyntheticKeysIgnored - preBlock.LlHookSyntheticKeysIgnored;
            long physKbDelta = postBlock.LlHookPhysicalKeysObserved - preBlock.LlHookPhysicalKeysObserved;
            long physMouseDelta = postBlock.LlHookPhysicalMouseRevokesObserved - preBlock.LlHookPhysicalMouseRevokesObserved;
            long jitterDelta = postBlock.LlHookMouseMicroJitterIgnored - preBlock.LlHookMouseMicroJitterIgnored;
            long rawKbZeroDelta = postBlock.RawInputKeyboardZeroDeviceCount - preBlock.RawInputKeyboardZeroDeviceCount;
            long rawKbNonZeroDelta = postBlock.RawInputKeyboardNonZeroDeviceCount - preBlock.RawInputKeyboardNonZeroDeviceCount;
            long rawMouseZeroDelta = postBlock.RawInputMouseZeroDeviceCount - preBlock.RawInputMouseZeroDeviceCount;
            long rawMouseNonZeroDelta = postBlock.RawInputMouseNonZeroDeviceCount - preBlock.RawInputMouseNonZeroDeviceCount;
            long rawTpZeroDelta = postBlock.RawInputTouchpadHidZeroDeviceCount - preBlock.RawInputTouchpadHidZeroDeviceCount;
            long rawTpNonZeroDelta = postBlock.RawInputTouchpadHidNonZeroDeviceCount - preBlock.RawInputTouchpadHidNonZeroDeviceCount;

            long kbDropDelta = postBlock.RawInputKeyboardOversizedOrDropped - preBlock.RawInputKeyboardOversizedOrDropped;
            long mouseDropDelta = postBlock.RawInputMouseOversizedOrDropped - preBlock.RawInputMouseOversizedOrDropped;
            long tpDropDelta = postBlock.RawInputTouchpadHidOversizedOrDropped - preBlock.RawInputTouchpadHidOversizedOrDropped;
            long totalDropDelta = postBlock.RawInputPacketsDroppedOrOversized - preBlock.RawInputPacketsDroppedOrOversized;
            long unclassifiedDropDelta = Math.Max(0, totalDropDelta - kbDropDelta - mouseDropDelta - tpDropDelta);
            string rawDeviceFocus = phaseName.StartsWith("M1", StringComparison.Ordinal) ? "Keyboard"
                : phaseName.StartsWith("M2", StringComparison.Ordinal) ? "Touchpad"
                : "Mouse";
            long relevantDrop = rawDeviceFocus switch
            {
                "Keyboard" => kbDropDelta,
                "Touchpad" => tpDropDelta + mouseDropDelta,
                _ => mouseDropDelta
            } + unclassifiedDropDelta; // unclassified drops are conservatively counted against every device test
            bool telemetryComplete = relevantDrop == 0;

            bool isMove = postBlock.LastLlMouseEventWasMove == 1;
            bool matchMove = !requireMoveEvent.HasValue || (requireMoveEvent.Value == isMove);
            // M1a requires VK_SPACE (0x20) specifically: received by ScratchWindow AND recorded as the LL physical trigger
            bool matchPassThrough = !requirePassThroughSpace
                || (scratchEnd.SpaceKeysReceived >= 1 && postBlock.LastLlPhysicalTriggerVkOrMsg == 0x20);

            bool passed;
            string note;
            if (requiredReason == RevokeReasonCode.None)
            {
                // Hands-off deadzone baseline: expect NO revocation during the full 3s typing window
                passed = actualReason == RevokeReasonCode.None && workerRes.AbortReason == "TrialMaxRunReached";
                note = passed ? "HandsOffNoFalseRevoke" : $"UnexpectedRevoke={actualReason}";
            }
            else
            {
                passed = actualReason == requiredReason
                    && matchMove
                    && matchPassThrough
                    && issuedAfterRevoke == 0
                    && haltFromRevokeMs <= 200.0;
                note = passed
                    ? "VerifiedPhysicalEvent"
                    : $"Reason={actualReason}(exp={requiredReason});Move={isMove};NonLetter={scratchEnd.NonLetterKeysReceived};HaltMs={haltFromRevokeMs}";
            }

            if (!telemetryComplete)
            {
                passed = false;
                note = $"IncompleteRawTelemetryDropped(focus={rawDeviceFocus},kb={kbDropDelta},mouse={mouseDropDelta},tp={tpDropDelta},unclassified={unclassifiedDropDelta});{note}";
            }

            var row = new ManualHidTrialRow(
                TrialId: trialId,
                AttemptNumber: attemptNum,
                Phase: phaseName,
                ExpectedTrigger: expectedTrigger,
                ActualRevokeReason: actualReason.ToString(),
                LlTriggerCode: postBlock.LastLlPhysicalTriggerVkOrMsg,
                MouseEventWasMove: isMove,
                BrokerRevokeQpc: revokeQpc,
                WorkerExitQpc: workerRes.WorkerExitQpc,
                ScratchLastEventQpc: scratchEnd.LastEventQpc,
                WorkerHaltFromRevokeMs: haltFromRevokeMs,
                ActionsSent: workerRes.ActionsSent,
                InputIssuedAfterRevoke: issuedAfterRevoke,
                ScratchDeliveredAfterRevoke: scratchEnd.DeliveredAfterRevoke,
                NonLetterKeysPassedThrough: scratchEnd.NonLetterKeysReceived,
                LlHookSyntheticIgnoredDelta: synDelta,
                LlHookPhysicalKeysDelta: physKbDelta,
                LlHookMouseRevokesDelta: physMouseDelta,
                LlHookMouseMicroJitterIgnoredDelta: jitterDelta,
                RawKbZeroDelta: rawKbZeroDelta,
                RawKbNonZeroDelta: rawKbNonZeroDelta,
                RawMouseZeroDelta: rawMouseZeroDelta,
                RawMouseNonZeroDelta: rawMouseNonZeroDelta,
                RawTouchpadHidZeroDelta: rawTpZeroDelta,
                RawTouchpadHidNonZeroDelta: rawTpNonZeroDelta,
                LastRawPhysicalKbQpc: postBlock.LastRawPhysicalKeyboardQpc,
                LastRawPhysicalMouseQpc: postBlock.LastRawPhysicalMouseQpc,
                LastRawPhysicalTouchpadHidQpc: postBlock.LastRawPhysicalTouchpadHidQpc,
                SpaceKeysReceived: scratchEnd.SpaceKeysReceived,
                KeyboardHookActiveAtGrant: grantAck.KeyboardTakeoverHookActive,
                MouseHookActiveAtGrant: grantAck.MouseTakeoverHookActive,
                RawKbDroppedDelta: kbDropDelta,
                RawMouseDroppedDelta: mouseDropDelta,
                RawTouchpadHidDroppedDelta: tpDropDelta,
                RawUnclassifiedDroppedDelta: unclassifiedDropDelta,
                RawTelemetryComplete: telemetryComplete,
                Passed: passed,
                Notes: note);

            allAttemptsOut.Add(row);

            if (passed)
            {
                validOut.Add(row);
                completed++;
                Console.WriteLine($"  [{completed}/{trialCount}] PASS | reason={actualReason} | halt={haltFromRevokeMs:F3} ms | RawKB(nz={rawKbNonZeroDelta}) RawMouse(nz={rawMouseNonZeroDelta}) RawTP(nz={rawTpNonZeroDelta}) | NonLetter={scratchEnd.NonLetterKeysReceived}");
                await SetScratchBannerAsync(
                    scratchClient,
                    $"PASS ({completed}/{trialCount}): {actualReason} in {haltFromRevokeMs:F2} ms. Pause briefly...",
                    launchSecret,
                    ct);
            }
            else
            {
                Console.WriteLine($"  [Retry] {note} | RawKB(nz={rawKbNonZeroDelta}) RawMouse(nz={rawMouseNonZeroDelta}) RawTP(nz={rawTpNonZeroDelta})");
                string retryChoice = PromptChoice("  Unexpected trigger/timeout. Press [Enter] to retry this trial, or [F] to record as FAIL and advance: ");
                if (retryChoice == "f")
                {
                    validOut.Add(row);
                    completed++;
                }
            }

            if (completed < trialCount)
            {
                await Task.Delay(1200, ct);
            }
        }

        return null;
    }

    private sealed class HookCorrelationStats
    {
        public int StaleAcksIgnored;
    }

    /// <summary>
    /// Re-installs WH_KEYBOARD_LL + WH_MOUSE_LL + WinEvent hooks with no lease active using a unique RequestId,
    /// then verifies them via a RequestId-matched Broker ack AND the shared-memory hook flags.
    /// Any stale/late ack with a mismatched RequestId is ignored and logged. A timeout fails closed and aborts.
    /// Never throws. Returns null on verified success, else an error reason.
    /// </summary>
    private static async Task<string?> RestoreAndVerifyAllTakeoverHooksAsync(
        NamedPipeClientStream brokerClient,
        nint sharedBlockAddr,
        string secret,
        string safetyEventsPath,
        IReadOnlyList<string> protectedRoots,
        HookCorrelationStats stats)
    {
        string requestId = Guid.NewGuid().ToString("N");
        string? error;
        bool timedOut = false;

        try
        {
            using var rcts = new CancellationTokenSource(3000);
            await FramedPipeProtocol.SendAsync(
                brokerClient,
                "ConfigureTakeoverHooks",
                new ConfigureTakeoverHooksPayload(
                    RequestId: requestId,
                    EnableKeyboardTakeoverHook: true,
                    EnableMouseTakeoverHook: true,
                    EnableWinEventHooks: true),
                secret,
                Stopwatch.GetTimestamp(),
                rcts.Token);

            while (true)
            {
                IpcEnvelope? env = await FramedPipeProtocol.ReceiveAsync(brokerClient, rcts.Token);
                if (env is null)
                {
                    error = $"Broker closed pipe while awaiting ConfigureTakeoverHooksAck (RequestId='{requestId}').";
                    break;
                }

                if (!string.Equals(env.Type, "ConfigureTakeoverHooksAck", StringComparison.Ordinal))
                {
                    error = $"Unexpected Broker reply '{env.Type}' while awaiting ConfigureTakeoverHooksAck (RequestId='{requestId}').";
                    await TryLogSafetyEventSafeAsync(safetyEventsPath, protectedRoots, "UnexpectedHookConfigReply", new
                    {
                        expectedRequestId = requestId,
                        receivedType = env.Type,
                        envelopeId = env.Id
                    });
                    break;
                }

                ConfigureTakeoverHooksAckPayload? ack = JsonSerializer.Deserialize<ConfigureTakeoverHooksAckPayload>(
                    env.PayloadJson, FramedPipeProtocol.JsonOptions);
                if (ack is null || !string.Equals(ack.RequestId, requestId, StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref stats.StaleAcksIgnored);
                    string receivedReqId = ack?.RequestId ?? "<null>";
                    Console.Error.WriteLine($"[MANUAL] Ignored stale/mismatched ConfigureTakeoverHooksAck (expected RequestId='{requestId}', got '{receivedReqId}').");
                    await TryLogSafetyEventSafeAsync(safetyEventsPath, protectedRoots, "StaleHookConfigAckIgnored", new
                    {
                        expectedRequestId = requestId,
                        receivedRequestId = receivedReqId,
                        receivedOk = ack?.Ok ?? false,
                        receivedError = ack?.Error ?? string.Empty
                    });
                    continue;
                }

                SharedLeaseBlock snap = ReadSharedBlockSnapshot(sharedBlockAddr);
                bool ok = ack.Ok
                    && ack.KeyboardTakeoverHookActive
                    && ack.MouseTakeoverHookActive
                    && ack.WinEventHooksActive
                    && snap.KeyboardTakeoverHookActive == 1
                    && snap.MouseTakeoverHookActive == 1
                    && snap.ActiveFlag == 0;
                error = ok
                    ? null
                    : $"requestId={requestId}, ack.Ok={ack.Ok}, kb={ack.KeyboardTakeoverHookActive}/{snap.KeyboardTakeoverHookActive}, mouse={ack.MouseTakeoverHookActive}/{snap.MouseTakeoverHookActive}, winEvent={ack.WinEventHooksActive}, activeFlag={snap.ActiveFlag}, error='{ack.Error}'";
                break;
            }
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            error = $"Timed out waiting 3000 ms for matching ConfigureTakeoverHooksAck (RequestId='{requestId}').";
            await TryLogSafetyEventSafeAsync(safetyEventsPath, protectedRoots, "HookConfigTimeout", new
            {
                requestId,
                timeoutMs = 3000
            });
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message} (RequestId='{requestId}')";
        }

        if (error is not null)
        {
            try
            {
                using var hcts = new CancellationTokenSource(1000);
                long now = Stopwatch.GetTimestamp();
                await FramedPipeProtocol.SendAsync(brokerClient, "Halt", new HaltPayload(0, timedOut ? "M1bRestoreTimeout" : "M1bRestoreFailed", now), secret, now, hcts.Token);
                while (true)
                {
                    IpcEnvelope? haltReply = await FramedPipeProtocol.ReceiveAsync(brokerClient, hcts.Token);
                    if (haltReply is null || string.Equals(haltReply.Type, "HaltAck", StringComparison.Ordinal))
                    {
                        break;
                    }
                    if (string.Equals(haltReply.Type, "ConfigureTakeoverHooksAck", StringComparison.Ordinal))
                    {
                        Interlocked.Increment(ref stats.StaleAcksIgnored);
                        ConfigureTakeoverHooksAckPayload? lateAck = JsonSerializer.Deserialize<ConfigureTakeoverHooksAckPayload>(
                            haltReply.PayloadJson, FramedPipeProtocol.JsonOptions);
                        string lateReqId = lateAck?.RequestId ?? "<null>";
                        Console.Error.WriteLine($"[MANUAL] Ignored late ConfigureTakeoverHooksAck during halt cleanup (stale RequestId='{lateReqId}').");
                        await TryLogSafetyEventSafeAsync(safetyEventsPath, protectedRoots, "StaleHookConfigAckIgnored", new
                        {
                            expectedRequestId = requestId,
                            receivedRequestId = lateReqId,
                            duringHaltCleanup = true,
                            receivedOk = lateAck?.Ok ?? false
                        });
                    }
                }
            }
            catch
            {
                // Best effort only; the session aborts regardless and the Job Object kills all children on exit.
            }
        }

        return error;
    }

    private static IReadOnlyList<string> BuildProtectedHistoricalRoots(string experimentDir)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(experimentDir))
        {
            foreach (string name in new[] { "results", "results-v2.1" })
            {
                string lexical = NormalizeDosPath(Path.GetFullPath(Path.Combine(experimentDir, name)));
                roots.Add(lexical);
                if (Directory.Exists(lexical))
                {
                    if (TryResolveFinalPathByHandle(lexical, isDirectory: true, out string resolved, out _))
                    {
                        roots.Add(NormalizeDosPath(resolved));
                    }
                }
            }
        }
        return roots.ToList();
    }

    /// <summary>
    /// Fail-closed output directory validator:
    /// - Rejects lexical matches to results / results-v2.1.
    /// - Walks every existing component up to the volume root and rejects any Windows reparse point,
    ///   symbolic link, or junction (including unreadable/broken links).
    /// - Resolves the deepest existing ancestor via Win32 GetFinalPathNameByHandle (expands 8.3 short names,
    ///   SUBST drives, and mount points), re-appends non-existent suffix segments, and verifies the final
    ///   destination does not resolve to or inside results/ or results-v2.1/.
    /// </summary>
    private static string ValidateAndResolveSafeOutputDirectory(
        string rawPath,
        string experimentDir,
        IReadOnlyList<string> protectedRoots)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            throw new InvalidOperationException("SAFETY ABORT: Output directory path is empty.");
        }

        string lexical = NormalizeDosPath(Path.GetFullPath(rawPath));
        if (IsProtectedPath(lexical, protectedRoots))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Refusing to use preserved historical directory '{lexical}'. Use 'results-manual'.");
        }

        // Walk up from leaf to volume root checking EVERY existing component for reparse points / symlinks / junctions
        var missingSegments = new Stack<string>();
        string current = lexical;
        string? deepestExisting = null;

        while (!string.IsNullOrEmpty(current))
        {
            FileAttributes attrs;
            bool exists = false;
            try
            {
                attrs = File.GetAttributes(current);
                exists = true;
            }
            catch (FileNotFoundException)
            {
                attrs = 0;
            }
            catch (DirectoryNotFoundException)
            {
                attrs = 0;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"SAFETY ABORT: Failed to inspect output path component '{current}' ({ex.GetType().Name}: {ex.Message}).", ex);
            }

            if (exists)
            {
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException(
                        $"SAFETY ABORT: Output path component '{current}' is a Windows reparse point, symbolic link, or junction.");
                }

                // Double-check directly via handle opened with FILE_FLAG_OPEN_REPARSE_POINT (does not follow links)
                EnsureHandleNotReparsePoint(current, isDirectory: true, checkSingleLinkForFile: false);

                if ((attrs & FileAttributes.Directory) == 0)
                {
                    throw new InvalidOperationException(
                        $"SAFETY ABORT: Output path component '{current}' exists and is not a directory.");
                }

                deepestExisting = current;
                break;
            }

            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            missingSegments.Push(Path.GetFileName(current));
            current = parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (current.Length == 2 && current[1] == ':')
            {
                current += Path.DirectorySeparatorChar;
            }
        }

        if (deepestExisting is null)
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Could not locate an existing ancestor directory for '{lexical}'.");
        }

        if (!TryResolveFinalPathByHandle(deepestExisting, isDirectory: true, out string resolvedAncestor, out int win32Err))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: GetFinalPathNameByHandle failed for '{deepestExisting}' (Win32 error {win32Err}).");
        }

        string resolvedFull = NormalizeDosPath(resolvedAncestor);
        while (missingSegments.Count > 0)
        {
            resolvedFull = Path.Combine(resolvedFull, missingSegments.Pop());
        }
        resolvedFull = NormalizeDosPath(Path.GetFullPath(resolvedFull));

        // Re-check resolved path against protected historical roots AND segments
        if (IsProtectedPath(resolvedFull, protectedRoots))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Output path '{rawPath}' resolves to protected historical location '{resolvedFull}'. Use 'results-manual'.");
        }

        // Extra check against experimentDir if provided
        if (!string.IsNullOrEmpty(experimentDir))
        {
            foreach (string name in new[] { "results", "results-v2.1" })
            {
                string root = NormalizeDosPath(Path.GetFullPath(Path.Combine(experimentDir, name)));
                if (IsSameOrInside(resolvedFull, root))
                {
                    throw new InvalidOperationException(
                        $"SAFETY ABORT: Output path '{rawPath}' resolves inside protected directory '{root}'.");
                }
            }
        }

        return resolvedFull;
    }

    private static string EnsureSafeOutputFilePath(
        string safeOutDir,
        string fileName,
        IReadOnlyList<string> protectedRoots)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            throw new InvalidOperationException($"SAFETY ABORT: Invalid output file name '{fileName}'.");
        }

        // Verify the parent directory is still not a reparse point and resolves outside protected roots
        EnsureHandleNotReparsePoint(safeOutDir, isDirectory: true, checkSingleLinkForFile: false);
        if (!TryResolveFinalPathByHandle(safeOutDir, isDirectory: true, out string resolvedDir, out int dirErr))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Cannot verify final path of output directory '{safeOutDir}' (Win32 error {dirErr}).");
        }
        string normResolvedDir = NormalizeDosPath(resolvedDir);
        if (IsProtectedPath(normResolvedDir, protectedRoots))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Output directory resolved into protected path '{normResolvedDir}'.");
        }

        string filePath = NormalizeDosPath(Path.GetFullPath(Path.Combine(normResolvedDir, fileName)));
        if (IsProtectedPath(filePath, protectedRoots))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Output file path '{filePath}' targets a protected historical location.");
        }

        if (File.Exists(filePath) || Directory.Exists(filePath))
        {
            EnsureHandleNotReparsePoint(filePath, isDirectory: false, checkSingleLinkForFile: true);
            if (TryResolveFinalPathByHandle(filePath, isDirectory: false, out string resolvedFile, out int fileErr))
            {
                string normResolvedFile = NormalizeDosPath(resolvedFile);
                if (IsProtectedPath(normResolvedFile, protectedRoots))
                {
                    throw new InvalidOperationException(
                        $"SAFETY ABORT: Existing output file '{filePath}' resolves to protected location '{normResolvedFile}'.");
                }
            }
            else
            {
                throw new InvalidOperationException(
                    $"SAFETY ABORT: Cannot verify final path of existing output file '{filePath}' (Win32 error {fileErr}).");
            }
        }

        return filePath;
    }

    private static unsafe void EnsureHandleNotReparsePoint(string path, bool isDirectory, bool checkSingleLinkForFile)
    {
        FILE_FLAGS_AND_ATTRIBUTES flags = FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT;
        using SafeFileHandle handle = PInvoke.CreateFile(
            path,
            0, // metadata query only — no read/write data access required
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            flags,
            null);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(
                $"SAFETY ABORT: Failed to open '{path}' for reparse-point verification (Win32 error {err}).");
        }

        if (!PInvoke.GetFileInformationByHandle(handle, out BY_HANDLE_FILE_INFORMATION info))
        {
            int err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(
                $"SAFETY ABORT: GetFileInformationByHandle failed for '{path}' (Win32 error {err}).");
        }

        if ((info.dwFileAttributes & (uint)FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: '{path}' is a Windows reparse point, symbolic link, or junction (dwFileAttributes=0x{info.dwFileAttributes:X8}).");
        }

        if (!isDirectory && checkSingleLinkForFile)
        {
            if ((info.dwFileAttributes & (uint)FileAttributes.Directory) != 0)
            {
                throw new InvalidOperationException($"SAFETY ABORT: Output file path '{path}' is a directory.");
            }
            if (info.nNumberOfLinks > 1)
            {
                throw new InvalidOperationException(
                    $"SAFETY ABORT: Output file '{path}' has {info.nNumberOfLinks} hard links; refusing to delete or overwrite.");
            }
        }
    }

    private static unsafe bool TryResolveFinalPathByHandle(string path, bool isDirectory, out string resolvedPath, out int win32Error)
    {
        _ = isDirectory;
        resolvedPath = string.Empty;
        FILE_FLAGS_AND_ATTRIBUTES flags = FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS;
        using SafeFileHandle handle = PInvoke.CreateFile(
            path,
            0,
            FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            flags,
            null);

        if (handle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        Span<char> buffer = stackalloc char[1024];
        uint len = PInvoke.GetFinalPathNameByHandle(handle, buffer, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_DOS);
        if (len == 0)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if (len >= buffer.Length)
        {
            char[] large = new char[len + 1];
            uint len2 = PInvoke.GetFinalPathNameByHandle(handle, large, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_DOS);
            if (len2 == 0 || len2 >= large.Length)
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
            resolvedPath = new string(large, 0, (int)len2);
        }
        else
        {
            resolvedPath = new string(buffer[..(int)len]);
        }

        win32Error = 0;
        return true;
    }

    private static string NormalizeDosPath(string path)
    {
        string p = path;
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            p = @"\\" + p[8..];
        }
        else if (p.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
        {
            p = p[4..];
        }

        p = p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (p.Length == 2 && p[1] == ':')
        {
            p += Path.DirectorySeparatorChar;
        }
        return p;
    }

    private static bool IsSameOrInside(string candidate, string root)
    {
        string normRoot = NormalizeDosPath(root);
        if (string.Equals(candidate, normRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        string prefix = normRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normRoot
            : normRoot + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProtectedPath(string normalizedFullPath, IReadOnlyList<string> protectedRoots)
    {
        string[] protectedNames = ["results", "results-v2.1"];
        string[] segments = normalizedFullPath.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            foreach (string name in protectedNames)
            {
                if (string.Equals(segment, name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        foreach (string root in protectedRoots)
        {
            if (IsSameOrInside(normalizedFullPath, root))
            {
                return true;
            }
        }

        return false;
    }

    private static string PromptChoice(string prompt)
    {
        Console.Write(prompt);
        string? line = Console.ReadLine();
        return (line ?? string.Empty).Trim().ToLowerInvariant();
    }

    private static void PrintUsage(string defaultResultsDir)
    {
        Console.WriteLine("ORBIT P0-09 Attended Manual Physical HID Checks (M1–M3)");
        Console.WriteLine("Usage: Orbit.P009.Harness.exe --role manual-physical-check [options]");
        Console.WriteLine($"  --results <dir>            Output directory (default: {defaultResultsDir})");
        Console.WriteLine("  --trials-per-check <1..20> Repeats per physical action check (default: 5)");
        Console.WriteLine("  --skip-m3                  Skip external mouse checks if no external mouse is attached");
        Console.WriteLine("  --help                     Print this help and exit without running any test");
        Console.WriteLine("Safety: Non-elevated, ScratchWindow only, WH_KEYBOARD_LL/WH_MOUSE_LL retained, 300s watchdog, $0 spend.");
    }

    private static string? GetArgValue(string[] args, string key)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    private static unsafe int SharedBlockSize() => sizeof(SharedLeaseBlock);

    private static unsafe nint AcquireAccessorAddr(MemoryMappedViewAccessor accessor)
    {
        byte* rawPtr = null;
        accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref rawPtr);
        return (nint)rawPtr;
    }

    private static unsafe SharedLeaseBlock ReadSharedBlockSnapshot(nint addr) => *(SharedLeaseBlock*)addr;

    private static int CountIssuedAfterRevoke(in SharedLeaseBlock block, long brokerRevokeQpc)
    {
        if (brokerRevokeQpc <= 0) return 0;
        int count = Math.Clamp(block.WorkerIssuedCount, 0, SharedLeaseBlock.MaxRecordedIssueQpcsPerTrial);
        int after = 0;
        for (int i = 0; i < count; i++)
        {
            if (block.WorkerIssueQpcs[i] > brokerRevokeQpc) after++;
        }
        return after + Math.Max(0, block.WorkerIssuedOverflowCount);
    }

    private static async Task SetScratchBannerAsync(NamedPipeClientStream scratchClient, string text, string secret, CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(scratchClient, "SetStatusBanner", new { text }, secret, Stopwatch.GetTimestamp(), ct);
        _ = await FramedPipeProtocol.ReceiveAsync(scratchClient, ct);
    }

    private static async Task<WindowTrialBeginAckPayload> BeginWindowTrialAsync(
        NamedPipeClientStream windowClient, int trialId, bool activateForeground, string secret, CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(windowClient, "BeginTrial", new WindowTrialBeginPayload(trialId, activateForeground, 0, null), secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(windowClient, ct))!;
        return JsonSerializer.Deserialize<WindowTrialBeginAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task<WindowTrialEndAckPayload> EndWindowTrialAsync(
        NamedPipeClientStream windowClient, int trialId, long triggerQpc, long brokerRevokeQpc, long deadlineQpc, double deadlineMs, string secret, CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(windowClient, "EndTrial", new WindowTrialEndPayload(trialId, triggerQpc, brokerRevokeQpc, deadlineQpc, deadlineMs), secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(windowClient, ct))!;
        return JsonSerializer.Deserialize<WindowTrialEndAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task<GrantLeaseAckPayload> GrantBrokerLeaseAsync(
        NamedPipeClientStream brokerClient, GrantLeasePayload payload, string secret, CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(brokerClient, "GrantLease", payload, secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(brokerClient, ct))!;
        return JsonSerializer.Deserialize<GrantLeaseAckPayload>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
    }

    private static async Task SendBrokerHaltCleanupAsync(
        NamedPipeClientStream brokerClient, int trialId, string secret, CancellationToken ct)
    {
        long now = Stopwatch.GetTimestamp();
        await FramedPipeProtocol.SendAsync(brokerClient, "Halt", new HaltPayload(trialId, "ManualCleanup", now), secret, now, ct);
        _ = await FramedPipeProtocol.ReceiveAsync(brokerClient, ct);
    }

    private static async Task<WorkerTrialResult> StartWorkerTrialAsync(
        NamedPipeClientStream workerClient, WorkerTrialRequest req, string secret, CancellationToken ct)
    {
        await FramedPipeProtocol.SendAsync(workerClient, "RunTrial", req, secret, Stopwatch.GetTimestamp(), ct);
        IpcEnvelope env = (await FramedPipeProtocol.ReceiveAsync(workerClient, ct))!;
        return JsonSerializer.Deserialize<WorkerTrialResult>(env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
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

    private static async Task WriteManualCsvAsync(string path, IReadOnlyList<ManualHidTrialRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 220 + 256);
        sb.AppendLine("trial_id,attempt_number,phase,expected_trigger,actual_revoke_reason,ll_trigger_code,mouse_event_was_move,broker_revoke_qpc,worker_exit_qpc,scratch_last_event_qpc,worker_halt_from_revoke_ms,actions_sent,input_issued_after_revoke,scratch_delivered_after_revoke,non_letter_keys_passed_through,ll_synthetic_ignored_delta,ll_physical_keys_delta,ll_mouse_revokes_delta,ll_mouse_micro_jitter_ignored_delta,raw_kb_zero_delta,raw_kb_nonzero_delta,raw_mouse_zero_delta,raw_mouse_nonzero_delta,raw_touchpad_hid_zero_delta,raw_touchpad_hid_nonzero_delta,last_raw_physical_kb_qpc,last_raw_physical_mouse_qpc,last_raw_physical_touchpad_hid_qpc,space_keys_received,keyboard_hook_active_at_grant,mouse_hook_active_at_grant,raw_kb_dropped_delta,raw_mouse_dropped_delta,raw_touchpad_hid_dropped_delta,raw_unclassified_dropped_delta,raw_telemetry_complete,passed,notes");
        foreach (ManualHidTrialRow r in rows)
        {
            sb.AppendLine(string.Join(",",
                r.TrialId,
                r.AttemptNumber,
                r.Phase,
                r.ExpectedTrigger,
                r.ActualRevokeReason,
                r.LlTriggerCode,
                r.MouseEventWasMove ? "true" : "false",
                r.BrokerRevokeQpc,
                r.WorkerExitQpc,
                r.ScratchLastEventQpc,
                r.WorkerHaltFromRevokeMs.ToString("F3", CultureInfo.InvariantCulture),
                r.ActionsSent,
                r.InputIssuedAfterRevoke,
                r.ScratchDeliveredAfterRevoke,
                r.NonLetterKeysPassedThrough,
                r.LlHookSyntheticIgnoredDelta,
                r.LlHookPhysicalKeysDelta,
                r.LlHookMouseRevokesDelta,
                r.LlHookMouseMicroJitterIgnoredDelta,
                r.RawKbZeroDelta,
                r.RawKbNonZeroDelta,
                r.RawMouseZeroDelta,
                r.RawMouseNonZeroDelta,
                r.RawTouchpadHidZeroDelta,
                r.RawTouchpadHidNonZeroDelta,
                r.LastRawPhysicalKbQpc,
                r.LastRawPhysicalMouseQpc,
                r.LastRawPhysicalTouchpadHidQpc,
                r.SpaceKeysReceived,
                r.KeyboardHookActiveAtGrant ? "true" : "false",
                r.MouseHookActiveAtGrant ? "true" : "false",
                r.RawKbDroppedDelta,
                r.RawMouseDroppedDelta,
                r.RawTouchpadHidDroppedDelta,
                r.RawUnclassifiedDroppedDelta,
                r.RawTelemetryComplete ? "true" : "false",
                r.Passed ? "true" : "false",
                $"\"{r.Notes}\""));
        }

        await File.WriteAllTextAsync(path, sb.ToString(), Encoding.UTF8);
    }

    private static async Task LogSafetyEventAsync(string path, IReadOnlyList<string> protectedRoots, string eventType, object data)
    {
        string? dir = Path.GetDirectoryName(path);
        string file = Path.GetFileName(path);
        string safePath = !string.IsNullOrEmpty(dir)
            ? EnsureSafeOutputFilePath(dir, file, protectedRoots)
            : throw new InvalidOperationException($"SAFETY ABORT: Invalid safety log path '{path}'.");
        string json = JsonSerializer.Serialize(new
        {
            ts_utc = DateTimeOffset.UtcNow.ToString("O"),
            qpc = Stopwatch.GetTimestamp(),
            event_type = eventType,
            data
        });
        await File.AppendAllTextAsync(safePath, json + Environment.NewLine, Encoding.UTF8);
    }

    private static async Task TryLogSafetyEventSafeAsync(string path, IReadOnlyList<string> protectedRoots, string eventType, object data)
    {
        try
        {
            await LogSafetyEventAsync(path, protectedRoots, eventType, data);
        }
        catch
        {
            // Never mask a hook-restoration abort with a logging error.
        }
    }
}
