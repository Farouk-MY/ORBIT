using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.Input;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Orbit.P009.Harness;

/// <summary>
/// Deterministic Policy Broker process (v2 remediation):
/// - Owns shared-memory foreground/target lease block and kernel manual-reset revoke EventWaitHandle.
/// - Dedicated high-priority STA Win32 message thread pumping GetMessage for WM_HOTKEY, WM_INPUT,
///   WINEVENT_OUTOFCONTEXT hooks (EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_DESKTOPSWITCH), and lease-scoped LL hooks.
/// - Non-blocking, reentrancy-protected callbacks with single-winner atomic TryAtomicRevoke(reason)
///   and asynchronous PostMessage unhook (never unhooking inside a callback stack).
/// - Strictly separates synthetic LLKHF_INJECTED events, internal simulation (WmAppSimulateTakeover),
///   and genuine physical HID input (including an 8-logical-pixel Euclidean move deadzone on WH_MOUSE_LL).
/// </summary>
public static class BrokerRole
{
    private const int StopHotkeyId = 1;
    private const uint WmAppConfigureHooks = PInvoke.WM_APP + 10;
    private const uint WmAppAsyncUnhook = PInvoke.WM_APP + 11;
    private const uint WmAppSimulateTakeover = PInvoke.WM_APP + 12;
    private const long MouseMoveDeadzoneRadiusSq = 64; // 8 logical px Euclidean radius (8^2 = 64)

    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint RimTypeHid = 2;

    private static nint _blockAddr;
    private static EventWaitHandle? _revokeSignal;
    private static HWND _brokerHwnd;
    private static bool _hotkeyRegistered;
    private static bool _desktopSwitchHookSupported;
    private static bool _rawInputRegistered;
    private static int _rawInputRegistrationError;

    private static HHOOK _kbHook;
    private static HHOOK _mouseHook;
    private static UnhookWinEventSafeHandle? _fgWinEventHook;
    private static UnhookWinEventSafeHandle? _desktopSwitchWinEventHook;

    private static readonly object HookConfigLock = new();
    private static readonly object HookConfigStateLock = new();
    private static int _nextHookConfigSeq;
    private static PendingHookConfig? _activePendingHookConfig;

    private sealed record HookConfigCompletion(
        int Seq,
        string RequestId,
        bool Ok,
        string Error,
        bool KeyboardHookActive,
        bool MouseHookActive,
        bool WinEventHooksActive);

    private sealed class PendingHookConfig(int seq, string requestId, bool wantKeyboard, bool wantMouse, bool wantWinEvent)
    {
        public int Seq { get; } = seq;
        public string RequestId { get; } = requestId;
        public bool WantKeyboard { get; } = wantKeyboard;
        public bool WantMouse { get; } = wantMouse;
        public bool WantWinEvent { get; } = wantWinEvent;
        public bool TimedOut { get; set; }
        public TaskCompletionSource<HookConfigCompletion> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static bool _mouseAnchorInitialized;
    private static int _mouseAnchorX;
    private static int _mouseAnchorY;

    [ThreadStatic]
    private static bool _inCallbackGuard;

    // Keep native callback delegates rooted for process lifetime
    private static HOOKPROC? _kbProcDelegate;
    private static HOOKPROC? _mouseProcDelegate;
    private static WINEVENTPROC? _winEventProcDelegate;
    private static WNDPROC? _wndProcDelegate;

    public static async Task<int> RunAsync(string sessionId, string launchSecret, int timeoutSeconds = ProcessSafetyGuards.HardRunTimeoutSeconds)
    {
        int clampedTimeout = Math.Clamp(timeoutSeconds, 60, 600);
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout(clampedTimeout);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(clampedTimeout - 5));

        string mmfName = $"Local\\OrbitP009Lease_{sessionId}";
        string evtName = $"Local\\OrbitP009Revoke_{sessionId}";
        string pipeName = $"orbit-p009-broker-{sessionId}";

        using var mmf = MemoryMappedFile.CreateOrOpen(mmfName, SharedBlockSize(), MemoryMappedFileAccess.ReadWrite);
        using MemoryMappedViewAccessor accessor = mmf.CreateViewAccessor(0, SharedBlockSize(), MemoryMappedFileAccess.ReadWrite);
        nint rawAddr = AcquireAccessorAddr(accessor);

        try
        {
            InitBrokerBlock(rawAddr);

            using var revokeEvent = new EventWaitHandle(false, EventResetMode.ManualReset, evtName);
            _revokeSignal = revokeEvent;

            var winReady = new TaskCompletionSource<HWND>(TaskCreationOptions.RunContinuationsAsynchronously);
            var winThread = new Thread(() => RunBrokerWin32MessageThread(winReady))
            {
                IsBackground = true,
                Name = "BrokerWin32MessageThread",
                Priority = ThreadPriority.Highest
            };
            winThread.SetApartmentState(ApartmentState.STA);
            winThread.Start();

            _brokerHwnd = await winReady.Task.WaitAsync(cts.Token);

            var serverTasks = new List<Task>();
            for (int i = 0; i < 6; i++)
            {
                serverTasks.Add(RunPipeServerWorkerAsync(pipeName, launchSecret, cts));
            }

            try
            {
                await Task.WhenAll(serverTasks);
            }
            catch (OperationCanceledException)
            {
            }

            if (!_brokerHwnd.IsNull)
            {
                PInvoke.PostMessage(_brokerHwnd, PInvoke.WM_CLOSE, 0, 0);
            }
            winThread.Join(1000);
            return 0;
        }
        finally
        {
            UninstallAllDynamicHooks();
            _blockAddr = 0;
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

    private static unsafe long ReadCurrentTrialRevokeQpc() =>
        _blockAddr == 0 ? 0 : Volatile.Read(ref ((SharedLeaseBlock*)_blockAddr)->CurrentTrialRevokeQpc);

    private static unsafe long BrokerHwndLong() => (nint)_brokerHwnd.Value;

    private static unsafe void InitBrokerBlock(nint rawAddr)
    {
        _blockAddr = rawAddr;
        var ptr = (SharedLeaseBlock*)rawAddr;
        *ptr = new SharedLeaseBlock
        {
            Magic = SharedLeaseBlock.ExpectedMagic,
            SchemaVersion = SharedLeaseBlock.CurrentSchemaVersion,
            BrokerPid = Environment.ProcessId,
            ActiveFlag = 0,
            LeaseEpoch = 0
        };
    }

    private static async Task RunPipeServerWorkerAsync(string pipeName, string expectedSecret, CancellationTokenSource cts)
    {
        while (!cts.IsCancellationRequested)
        {
            await using NamedPipeServerStream server = ProcessSafetyGuards.CreateCurrentUserOnlyPipeServer(pipeName, maxInstances: 8);
            try
            {
                await server.WaitForConnectionAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            bool daclOk = ProcessSafetyGuards.VerifyPipeDaclCurrentUserOnly(server);
            try
            {
                while (server.IsConnected && !cts.IsCancellationRequested)
                {
                    IpcEnvelope? env = await FramedPipeProtocol.ReceiveAsync(server, cts.Token);
                    if (env is null)
                    {
                        break;
                    }

                    if (!string.Equals(env.Secret, expectedSecret, StringComparison.Ordinal))
                    {
                        server.Disconnect();
                        break;
                    }

                    switch (env.Type)
                    {
                        case "Ping":
                            await FramedPipeProtocol.SendAsync(
                                server,
                                "Pong",
                                new
                                {
                                    daclOk,
                                    brokerHwnd = BrokerHwndLong(),
                                    hotkeyRegistered = _hotkeyRegistered,
                                    desktopSwitchHookSupported = _desktopSwitchHookSupported,
                                    rawInputRegistered = _rawInputRegistered,
                                    rawInputRegistrationError = _rawInputRegistrationError
                                },
                                expectedSecret,
                                Stopwatch.GetTimestamp(),
                                cts.Token);
                            break;

                        case "GrantLease":
                            GrantLeasePayload grant = JsonSerializer.Deserialize<GrantLeasePayload>(
                                env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
                            GrantLeaseAckPayload grantAck = GrantLease(grant, env.Id);
                            await FramedPipeProtocol.SendAsync(
                                server,
                                "GrantLeaseAck",
                                grantAck,
                                expectedSecret,
                                Stopwatch.GetTimestamp(),
                                cts.Token);
                            break;

                        case "ConfigureTakeoverHooks":
                            ConfigureTakeoverHooksPayload cfg = JsonSerializer.Deserialize<ConfigureTakeoverHooksPayload>(
                                env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
                            ConfigureTakeoverHooksAckPayload cfgAck = ApplyAndVerifyHooks(
                                cfg.RequestId,
                                cfg.EnableKeyboardTakeoverHook,
                                cfg.EnableMouseTakeoverHook,
                                cfg.EnableWinEventHooks);
                            await FramedPipeProtocol.SendAsync(
                                server,
                                "ConfigureTakeoverHooksAck",
                                cfgAck,
                                expectedSecret,
                                Stopwatch.GetTimestamp(),
                                cts.Token);
                            break;

                        case "Halt":
                            HaltPayload halt = JsonSerializer.Deserialize<HaltPayload>(
                                env.PayloadJson, FramedPipeProtocol.JsonOptions)!;
                            TryAtomicRevoke(RevokeReasonCode.SpokenStopIpc);
                            await FramedPipeProtocol.SendAsync(
                                server,
                                "HaltAck",
                                new { halt.TrialId, revokedQpc = ReadCurrentTrialRevokeQpc() },
                                expectedSecret,
                                Stopwatch.GetTimestamp(),
                                cts.Token);
                            break;

                        case "Shutdown":
                            TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                            await FramedPipeProtocol.SendAsync(
                                server,
                                "ShutdownAck",
                                new { ok = true },
                                expectedSecret,
                                Stopwatch.GetTimestamp(),
                                CancellationToken.None);
                            cts.Cancel();
                            return;
                    }
                }
            }
            catch (IOException)
            {
                // Frozen DummyCore/DummyShell or disconnected client never degrades Broker
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static unsafe ConfigureTakeoverHooksAckPayload ApplyAndVerifyHooks(
        string requestId,
        bool wantKeyboardTakeover,
        bool wantMouseTakeover,
        bool wantWinEvent)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
            return new ConfigureTakeoverHooksAckPayload(
                RequestId: requestId ?? string.Empty,
                Ok: false,
                KeyboardTakeoverHookActive: false,
                MouseTakeoverHookActive: false,
                WinEventHooksActive: false,
                Error: "ConfigureTakeoverHooks rejected: RequestId is missing or empty.");
        }

        lock (HookConfigLock)
        {
            if (_brokerHwnd.IsNull)
            {
                TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                return new ConfigureTakeoverHooksAckPayload(
                    RequestId: requestId,
                    Ok: false,
                    KeyboardTakeoverHookActive: false,
                    MouseTakeoverHookActive: false,
                    WinEventHooksActive: false,
                    Error: "Broker message window is not available for hook configuration.");
            }

            int seq = Interlocked.Increment(ref _nextHookConfigSeq);
            if (seq <= 0)
            {
                seq = 1;
                Volatile.Write(ref _nextHookConfigSeq, 1);
            }

            var pending = new PendingHookConfig(seq, requestId, wantKeyboardTakeover, wantMouseTakeover, wantWinEvent);
            lock (HookConfigStateLock)
            {
                _activePendingHookConfig = pending;
            }

            nuint mask = (nuint)(
                (wantKeyboardTakeover ? 1 : 0) |
                (wantMouseTakeover ? 2 : 0) |
                (wantWinEvent ? 4 : 0));

            BOOL posted = PInvoke.PostMessage(_brokerHwnd, WmAppConfigureHooks, (WPARAM)mask, (LPARAM)(nint)seq);
            if (!posted)
            {
                int err = Marshal.GetLastWin32Error();
                lock (HookConfigStateLock)
                {
                    pending.TimedOut = true;
                    if (ReferenceEquals(_activePendingHookConfig, pending))
                    {
                        _activePendingHookConfig = null;
                    }
                }
                TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                return new ConfigureTakeoverHooksAckPayload(
                    RequestId: requestId,
                    Ok: false,
                    KeyboardTakeoverHookActive: !_kbHook.IsNull,
                    MouseTakeoverHookActive: !_mouseHook.IsNull,
                    WinEventHooksActive: AreWinEventHooksActive(),
                    Error: $"PostMessage(WmAppConfigureHooks) failed: Win32 error {err}.");
            }

            bool signaled = pending.Completion.Task.Wait(250);
            if (!signaled)
            {
                lock (HookConfigStateLock)
                {
                    pending.TimedOut = true;
                    if (ReferenceEquals(_activePendingHookConfig, pending))
                    {
                        _activePendingHookConfig = null;
                    }
                }
                Console.Error.WriteLine($"[BROKER] Hook config timeout (250 ms) for RequestId='{requestId}' (seq={seq}). Failing closed.");
                TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                return new ConfigureTakeoverHooksAckPayload(
                    RequestId: requestId,
                    Ok: false,
                    KeyboardTakeoverHookActive: !_kbHook.IsNull,
                    MouseTakeoverHookActive: !_mouseHook.IsNull,
                    WinEventHooksActive: AreWinEventHooksActive(),
                    Error: $"Timed out waiting 250 ms for BrokerWin32MessageThread to configure and verify hooks (RequestId='{requestId}').");
            }

            HookConfigCompletion completion = pending.Completion.Task.GetAwaiter().GetResult();
            if (completion.Seq != seq || !string.Equals(completion.RequestId, requestId, StringComparison.Ordinal))
            {
                if (_blockAddr != 0)
                {
                    Interlocked.Increment(ref ((SharedLeaseBlock*)_blockAddr)->StaleHookConfigCompletionsIgnored);
                }
                Console.Error.WriteLine(
                    $"[BROKER] Rejected mismatched hook config completion (expected RequestId='{requestId}' seq={seq}, got RequestId='{completion.RequestId}' seq={completion.Seq}).");
                TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                return new ConfigureTakeoverHooksAckPayload(
                    RequestId: requestId,
                    Ok: false,
                    KeyboardTakeoverHookActive: false,
                    MouseTakeoverHookActive: false,
                    WinEventHooksActive: false,
                    Error: "Hook configuration completion RequestId mismatch.");
            }

            bool reqSatisfied = completion.Ok
                && (!wantKeyboardTakeover || completion.KeyboardHookActive)
                && (!wantMouseTakeover || completion.MouseHookActive)
                && (!wantWinEvent || completion.WinEventHooksActive);

            if (!reqSatisfied)
            {
                string errText = string.IsNullOrWhiteSpace(completion.Error)
                    ? $"Hook verification mismatch (kb={completion.KeyboardHookActive}/{wantKeyboardTakeover}, mouse={completion.MouseHookActive}/{wantMouseTakeover}, winEvent={completion.WinEventHooksActive}/{wantWinEvent})."
                    : completion.Error;
                TryAtomicRevoke(RevokeReasonCode.EmergencyWatchdog);
                return new ConfigureTakeoverHooksAckPayload(
                    RequestId: requestId,
                    Ok: false,
                    KeyboardTakeoverHookActive: completion.KeyboardHookActive,
                    MouseTakeoverHookActive: completion.MouseHookActive,
                    WinEventHooksActive: completion.WinEventHooksActive,
                    Error: errText);
            }

            return new ConfigureTakeoverHooksAckPayload(
                RequestId: requestId,
                Ok: true,
                KeyboardTakeoverHookActive: completion.KeyboardHookActive,
                MouseTakeoverHookActive: completion.MouseHookActive,
                WinEventHooksActive: completion.WinEventHooksActive,
                Error: string.Empty);
        }
    }

    private static bool AreWinEventHooksActive() =>
        _fgWinEventHook is { IsInvalid: false } && _desktopSwitchWinEventHook is { IsInvalid: false };

    private static unsafe GrantLeaseAckPayload GrantLease(GrantLeasePayload req, string envelopeId)
    {
        var blockPtr = (SharedLeaseBlock*)_blockAddr;

        // Keep ActiveFlag disabled BEFORE configuring and verifying all required hooks
        Volatile.Write(ref blockPtr->ActiveFlag, 0);

        string hookRequestId = string.IsNullOrWhiteSpace(envelopeId)
            ? $"grant-{Guid.NewGuid():N}"
            : $"grant-{envelopeId}";

        ConfigureTakeoverHooksAckPayload hookAck = ApplyAndVerifyHooks(
            hookRequestId,
            req.EnableKeyboardTakeoverHook,
            req.EnableMouseTakeoverHook,
            req.EnableWinEventHooks);

        if (!hookAck.Ok || !string.Equals(hookAck.RequestId, hookRequestId, StringComparison.Ordinal))
        {
            Volatile.Write(ref blockPtr->ActiveFlag, 0);
            _revokeSignal?.Set();
            return new GrantLeaseAckPayload(
                Granted: false,
                LeaseEpoch: 0,
                BrokerHwnd: BrokerHwndLong(),
                HotkeyRegistered: _hotkeyRegistered,
                DesktopSwitchHookSupported: _desktopSwitchHookSupported,
                Error: hookAck.Error,
                KeyboardTakeoverHookActive: hookAck.KeyboardTakeoverHookActive,
                MouseTakeoverHookActive: hookAck.MouseTakeoverHookActive,
                WinEventHooksActive: hookAck.WinEventHooksActive);
        }

        _revokeSignal?.Reset();
        long nowQpc = Stopwatch.GetTimestamp();
        long ttlTicks = (long)(Math.Clamp(req.LeaseTtlMs, 50, 10_000) / 1000.0 * Stopwatch.Frequency);
        long epoch = Interlocked.Increment(ref blockPtr->LeaseEpoch);

        Volatile.Write(ref blockPtr->CurrentTrialId, req.TrialId);
        Volatile.Write(ref blockPtr->CurrentTrialRevokeQpc, 0);
        Volatile.Write(ref blockPtr->CurrentTrialRevokeReason, (int)RevokeReasonCode.None);
        Volatile.Write(ref blockPtr->WorkerSelfTerminatedOnHang, 0);
        Volatile.Write(ref blockPtr->WorkerSelfTerminateQpc, 0);
        Volatile.Write(ref blockPtr->WorkerIssuedCount, 0);
        Volatile.Write(ref blockPtr->WorkerIssuedOverflowCount, 0);
        Volatile.Write(ref blockPtr->WorkerLastIssueQpc, 0);
        Volatile.Write(ref blockPtr->LastRawPhysicalKeyboardQpc, 0);
        Volatile.Write(ref blockPtr->LastRawPhysicalMouseQpc, 0);
        Volatile.Write(ref blockPtr->LastRawPhysicalTouchpadHidQpc, 0);
        Volatile.Write(ref blockPtr->LastLlPhysicalTriggerVkOrMsg, 0);
        Volatile.Write(ref blockPtr->LastLlMouseEventWasMove, 0);
        Volatile.Write(ref blockPtr->AuthorizedTopHwnd, req.TopHwnd);
        Volatile.Write(ref blockPtr->AuthorizedChildHwnd, req.ChildHwnd);
        Volatile.Write(ref blockPtr->AuthorizedPid, req.TargetPid);
        Volatile.Write(ref blockPtr->AuthorizedProcessStartTicksUtc, req.TargetProcessStartTicksUtc);
        Volatile.Write(ref blockPtr->ExpiryQpc, nowQpc + ttlTicks);
        Volatile.Write(ref blockPtr->LastGrantQpc, nowQpc);
        Volatile.Write(ref blockPtr->ActiveFlag, 1);

        return new GrantLeaseAckPayload(
            Granted: true,
            LeaseEpoch: epoch,
            BrokerHwnd: BrokerHwndLong(),
            HotkeyRegistered: _hotkeyRegistered,
            DesktopSwitchHookSupported: _desktopSwitchHookSupported,
            Error: string.Empty,
            KeyboardTakeoverHookActive: hookAck.KeyboardTakeoverHookActive,
            MouseTakeoverHookActive: hookAck.MouseTakeoverHookActive,
            WinEventHooksActive: hookAck.WinEventHooksActive);
    }

    /// <summary>
    /// Lock-free, non-blocking, single-winner atomic lease revocation.
    /// Safe to invoke from WinEventProc, LowLevelKeyboardProc, LowLevelMouseProc, WndProc, or Pipe workers.
    /// Never unhooks inline inside a callback stack; posts WmAppAsyncUnhook instead.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe void TryAtomicRevoke(RevokeReasonCode reason)
    {
        if (_blockAddr == 0)
        {
            return;
        }

        var blockPtr = (SharedLeaseBlock*)_blockAddr;
        long nowQpc = Stopwatch.GetTimestamp();

        // Single-winner CAS transition 1 -> 0 preserves the exact first trigger timestamp & reason of this trial
        int prev = Interlocked.CompareExchange(ref blockPtr->ActiveFlag, 0, 1);
        if (prev == 1)
        {
            Volatile.Write(ref blockPtr->CurrentTrialRevokeQpc, nowQpc);
            Volatile.Write(ref blockPtr->CurrentTrialRevokeReason, (int)reason);
            Interlocked.Increment(ref blockPtr->LeaseEpoch);
        }

        _revokeSignal?.Set();

        if (!_brokerHwnd.IsNull)
        {
            PInvoke.PostMessage(_brokerHwnd, WmAppAsyncUnhook, 0, 0);
        }
    }

    private static unsafe void RunBrokerWin32MessageThread(TaskCompletionSource<HWND> readyTcs)
    {
        HMODULE hMod = PInvoke.GetModuleHandle((PCWSTR)null);
        _wndProcDelegate = BrokerWndProc;
        _kbProcDelegate = LowLevelKeyboardProc;
        _mouseProcDelegate = LowLevelMouseProc;
        _winEventProcDelegate = WinEventProc;

        string className = $"OrbitP009BrokerMsgWnd_{Environment.ProcessId}";
        fixed (char* pClassName = className)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProcDelegate,
                hInstance = (HINSTANCE)hMod.Value,
                lpszClassName = pClassName
            };

            if (PInvoke.RegisterClassEx(in wc) == 0)
            {
                readyTcs.SetException(new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            HWND hwnd = PInvoke.CreateWindowEx(
                0,
                pClassName,
                pClassName,
                0,
                0, 0, 0, 0,
                HWND.Null,
                HMENU.Null,
                (HINSTANCE)hMod.Value,
                null);

            if (hwnd.IsNull)
            {
                readyTcs.SetException(new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            // 1. Global Emergency Stop Hotkey Ctrl+Alt+Backspace (NFR-01)
            const HOT_KEY_MODIFIERS mods = HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
            _hotkeyRegistered = PInvoke.RegisterHotKey(hwnd, StopHotkeyId, mods, (uint)VIRTUAL_KEY.VK_BACK);

            // 2. Startup probe of EVENT_SYSTEM_DESKTOPSWITCH WINEVENT_OUTOFCONTEXT hook registration
            uint winEventFlags = PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS;
            using UnhookWinEventSafeHandle probeHook = PInvoke.SetWinEventHook(
                PInvoke.EVENT_SYSTEM_DESKTOPSWITCH,
                PInvoke.EVENT_SYSTEM_DESKTOPSWITCH,
                null,
                _winEventProcDelegate,
                0,
                0,
                winEventFlags);
            if (!probeHook.IsInvalid)
            {
                _desktopSwitchHookSupported = true;
            }

            // 3. Passive WM_INPUT (RIDEV_INPUTSINK) for Keyboard (0x06), Mouse (0x02), and Precision Touchpad HID (0x0D/0x05)
            RAWINPUTDEVICE* rids = stackalloc RAWINPUTDEVICE[3];
            rids[0] = new RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x06, // Keyboard
                dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK,
                hwndTarget = hwnd
            };
            rids[1] = new RAWINPUTDEVICE
            {
                usUsagePage = 0x01,
                usUsage = 0x02, // Mouse
                dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK,
                hwndTarget = hwnd
            };
            rids[2] = new RAWINPUTDEVICE
            {
                usUsagePage = 0x0D, // Digitizers
                usUsage = 0x05,     // Touch Pad (Windows Precision Touchpad)
                dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK,
                hwndTarget = hwnd
            };
            BOOL rawOk = PInvoke.RegisterRawInputDevices(rids, 3, (uint)sizeof(RAWINPUTDEVICE));
            _rawInputRegistered = (bool)rawOk;
            _rawInputRegistrationError = _rawInputRegistered ? 0 : Marshal.GetLastWin32Error();
            if (_blockAddr != 0)
            {
                var blockPtr = (SharedLeaseBlock*)_blockAddr;
                Volatile.Write(ref blockPtr->RawInputDevicesRegistered, _rawInputRegistered ? 1 : 0);
                Volatile.Write(ref blockPtr->RawInputRegistrationError, _rawInputRegistrationError);
            }

            readyTcs.SetResult(hwnd);

            MSG msg;
            while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0)
            {
                PInvoke.TranslateMessage(&msg);
                PInvoke.DispatchMessage(&msg);
            }

            UninstallAllDynamicHooks();
            if (_hotkeyRegistered)
            {
                PInvoke.UnregisterHotKey(hwnd, StopHotkeyId);
            }
        }
    }

    private static unsafe LRESULT BrokerWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == PInvoke.WM_HOTKEY)
        {
            TryAtomicRevoke(RevokeReasonCode.GlobalHotkey);
            return (LRESULT)0;
        }

        if (msg == WmAppSimulateTakeover)
        {
            // Explicitly counted ONLY as internal simulated takeover, NEVER conflated with physical HID evidence!
            if (_blockAddr != 0)
            {
                Interlocked.Increment(ref ((SharedLeaseBlock*)_blockAddr)->SimulatedTakeoverDispatches);
            }
            TryAtomicRevoke(RevokeReasonCode.TakeoverSimulated);
            return (LRESULT)0;
        }

        if (msg == WmAppConfigureHooks)
        {
            int msgSeq = unchecked((int)(long)lParam.Value);
            PendingHookConfig? pending;
            lock (HookConfigStateLock)
            {
                pending = _activePendingHookConfig;
                if (pending is null || pending.TimedOut || pending.Seq != msgSeq)
                {
                    if (_blockAddr != 0)
                    {
                        Interlocked.Increment(ref ((SharedLeaseBlock*)_blockAddr)->StaleHookConfigCompletionsIgnored);
                    }
                    Console.Error.WriteLine(
                        $"[BROKER] Ignored stale/late WmAppConfigureHooks (msgSeq={msgSeq}, pendingSeq={pending?.Seq}, pendingTimedOut={pending?.TimedOut}).");
                    return (LRESULT)0;
                }
            }

            (bool ok, string err) = ConfigureDynamicHooksOnMessageThread(
                pending.WantKeyboard,
                pending.WantMouse,
                pending.WantWinEvent);
            bool kbActive = !_kbHook.IsNull;
            bool mouseActive = !_mouseHook.IsNull;
            bool winEventActive = AreWinEventHooksActive();

            bool isLate;
            bool noNewerPending;
            lock (HookConfigStateLock)
            {
                isLate = pending.TimedOut || !ReferenceEquals(_activePendingHookConfig, pending);
                noNewerPending = _activePendingHookConfig is null;
                if (!isLate)
                {
                    _activePendingHookConfig = null;
                }
            }

            if (isLate)
            {
                if (_blockAddr != 0)
                {
                    Interlocked.Increment(ref ((SharedLeaseBlock*)_blockAddr)->StaleHookConfigCompletionsIgnored);
                }
                Console.Error.WriteLine(
                    $"[BROKER] Discarded late hook configuration completion for RequestId='{pending.RequestId}' (seq={pending.Seq}).");
                if (noNewerPending)
                {
                    UninstallAllDynamicHooks();
                }
                return (LRESULT)0;
            }

            pending.Completion.TrySetResult(new HookConfigCompletion(
                pending.Seq,
                pending.RequestId,
                ok,
                err,
                kbActive,
                mouseActive,
                winEventActive));
            return (LRESULT)0;
        }

        if (msg == WmAppAsyncUnhook)
        {
            UninstallAllDynamicHooks();
            return (LRESULT)0;
        }

        if (msg == PInvoke.WM_INPUT && _blockAddr != 0)
        {
            var blockPtr = (SharedLeaseBlock*)_blockAddr;
            uint size = 0;
            uint sizeRes = PInvoke.GetRawInputData((HRAWINPUT)lParam.Value, RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT, null, &size, (uint)sizeof(RAWINPUTHEADER));
            if (sizeRes == uint.MaxValue || size == 0 || size > 1024)
            {
                RecordDroppedRawInputPacket(blockPtr, (HRAWINPUT)lParam.Value);
            }
            else
            {
                byte* buf = stackalloc byte[(int)size];
                uint copied = PInvoke.GetRawInputData((HRAWINPUT)lParam.Value, RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT, buf, &size, (uint)sizeof(RAWINPUTHEADER));
                if (copied != size)
                {
                    RecordDroppedRawInputPacket(blockPtr, (HRAWINPUT)lParam.Value);
                }
                else
                {
                    var raw = (RAWINPUT*)buf;
                    bool zeroDev = raw->header.hDevice.IsNull;
                    long nowQpc = Stopwatch.GetTimestamp();
                    if (raw->header.dwType == RimTypeKeyboard)
                    {
                        if (zeroDev)
                        {
                            Interlocked.Increment(ref blockPtr->RawInputKeyboardZeroDeviceCount);
                        }
                        else
                        {
                            Interlocked.Increment(ref blockPtr->RawInputKeyboardNonZeroDeviceCount);
                            Volatile.Write(ref blockPtr->LastRawPhysicalKeyboardQpc, nowQpc);
                        }
                    }
                    else if (raw->header.dwType == RimTypeMouse)
                    {
                        if (zeroDev)
                        {
                            Interlocked.Increment(ref blockPtr->RawInputMouseZeroDeviceCount);
                        }
                        else
                        {
                            Interlocked.Increment(ref blockPtr->RawInputMouseNonZeroDeviceCount);
                            Volatile.Write(ref blockPtr->LastRawPhysicalMouseQpc, nowQpc);
                        }
                    }
                    else if (raw->header.dwType == RimTypeHid)
                    {
                        if (zeroDev)
                        {
                            Interlocked.Increment(ref blockPtr->RawInputTouchpadHidZeroDeviceCount);
                        }
                        else
                        {
                            Interlocked.Increment(ref blockPtr->RawInputTouchpadHidNonZeroDeviceCount);
                            Volatile.Write(ref blockPtr->LastRawPhysicalTouchpadHidQpc, nowQpc);
                        }
                    }
                }
            }
            return (LRESULT)0;
        }

        if (msg == PInvoke.WM_CLOSE)
        {
            PInvoke.DestroyWindow(hwnd);
            return (LRESULT)0;
        }

        if (msg == PInvoke.WM_DESTROY)
        {
            PInvoke.PostQuitMessage(0);
            return (LRESULT)0;
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static unsafe void RecordDroppedRawInputPacket(SharedLeaseBlock* blockPtr, HRAWINPUT hRawInput)
    {
        Interlocked.Increment(ref blockPtr->RawInputPacketsDroppedOrOversized);
        RAWINPUTHEADER hdr = default;
        uint hdrSize = (uint)sizeof(RAWINPUTHEADER);
        uint res = PInvoke.GetRawInputData(
            hRawInput,
            RAW_INPUT_DATA_COMMAND_FLAGS.RID_HEADER,
            &hdr,
            &hdrSize,
            (uint)sizeof(RAWINPUTHEADER));
        if (res != uint.MaxValue && res >= (uint)sizeof(RAWINPUTHEADER))
        {
            if (hdr.dwType == RimTypeKeyboard)
            {
                Interlocked.Increment(ref blockPtr->RawInputKeyboardOversizedOrDropped);
            }
            else if (hdr.dwType == RimTypeMouse)
            {
                Interlocked.Increment(ref blockPtr->RawInputMouseOversizedOrDropped);
            }
            else if (hdr.dwType == RimTypeHid)
            {
                Interlocked.Increment(ref blockPtr->RawInputTouchpadHidOversizedOrDropped);
            }
        }
    }

    private static unsafe void UpdateSharedHookActiveFlags()
    {
        if (_blockAddr == 0)
        {
            return;
        }

        var blockPtr = (SharedLeaseBlock*)_blockAddr;
        Volatile.Write(ref blockPtr->KeyboardTakeoverHookActive, !_kbHook.IsNull ? 1 : 0);
        Volatile.Write(ref blockPtr->MouseTakeoverHookActive, !_mouseHook.IsNull ? 1 : 0);
    }

    private static unsafe (bool Ok, string Error) ConfigureDynamicHooksOnMessageThread(bool wantKeyboard, bool wantMouse, bool wantWinEvent)
    {
        HMODULE hMod = PInvoke.GetModuleHandle((PCWSTR)null);
        string? error = null;

        if (!wantKeyboard)
        {
            UninstallKeyboardTakeoverHookOnly();
        }
        else if (_kbHook.IsNull)
        {
            if (_kbProcDelegate is null)
            {
                error = "Keyboard hook delegate is null.";
            }
            else
            {
                _kbHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _kbProcDelegate, (HINSTANCE)hMod.Value, 0);
                if (_kbHook.IsNull)
                {
                    int err = Marshal.GetLastWin32Error();
                    error = $"SetWindowsHookEx(WH_KEYBOARD_LL) failed: Win32 error {err}.";
                }
            }
        }

        if (error is null)
        {
            if (!wantMouse)
            {
                UninstallMouseTakeoverHookOnly();
            }
            else if (_mouseHook.IsNull)
            {
                if (_mouseProcDelegate is null)
                {
                    error = "Mouse hook delegate is null.";
                }
                else
                {
                    _mouseAnchorInitialized = false;
                    _mouseHook = PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _mouseProcDelegate, (HINSTANCE)hMod.Value, 0);
                    if (_mouseHook.IsNull)
                    {
                        int err = Marshal.GetLastWin32Error();
                        error = $"SetWindowsHookEx(WH_MOUSE_LL) failed: Win32 error {err}.";
                    }
                }
            }
        }

        if (error is null)
        {
            if (!wantWinEvent)
            {
                UninstallWinEventHooksOnly();
            }
            else if (_winEventProcDelegate is null)
            {
                error = "WinEvent hook delegate is null.";
            }
            else
            {
                uint flags = PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS;
                if (_fgWinEventHook is null || _fgWinEventHook.IsInvalid)
                {
                    _fgWinEventHook = PInvoke.SetWinEventHook(
                        PInvoke.EVENT_SYSTEM_FOREGROUND,
                        PInvoke.EVENT_SYSTEM_FOREGROUND,
                        null,
                        _winEventProcDelegate,
                        0,
                        0,
                        flags);
                    if (_fgWinEventHook is null || _fgWinEventHook.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        error = $"SetWinEventHook(EVENT_SYSTEM_FOREGROUND) failed: Win32 error {err}.";
                    }
                }
                if (error is null && (_desktopSwitchWinEventHook is null || _desktopSwitchWinEventHook.IsInvalid))
                {
                    _desktopSwitchWinEventHook = PInvoke.SetWinEventHook(
                        PInvoke.EVENT_SYSTEM_DESKTOPSWITCH,
                        PInvoke.EVENT_SYSTEM_DESKTOPSWITCH,
                        null,
                        _winEventProcDelegate,
                        0,
                        0,
                        flags);
                    if (_desktopSwitchWinEventHook is null || _desktopSwitchWinEventHook.IsInvalid)
                    {
                        int err = Marshal.GetLastWin32Error();
                        error = $"SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH) failed: Win32 error {err}.";
                    }
                }
            }
        }

        if (error is not null)
        {
            UninstallAllDynamicHooks();
            UpdateSharedHookActiveFlags();
            return (false, error);
        }

        bool verified = (!wantKeyboard || !_kbHook.IsNull)
            && (!wantMouse || !_mouseHook.IsNull)
            && (!wantWinEvent || AreWinEventHooksActive());

        if (!verified)
        {
            UninstallAllDynamicHooks();
            UpdateSharedHookActiveFlags();
            return (false, "Post-install verification failed: one or more required hook handles are invalid.");
        }

        UpdateSharedHookActiveFlags();
        return (true, string.Empty);
    }

    private static void UninstallKeyboardTakeoverHookOnly()
    {
        if (!_kbHook.IsNull)
        {
            PInvoke.UnhookWindowsHookEx(_kbHook);
            _kbHook = default;
        }
        UpdateSharedHookActiveFlags();
    }

    private static void UninstallMouseTakeoverHookOnly()
    {
        if (!_mouseHook.IsNull)
        {
            PInvoke.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = default;
        }
        _mouseAnchorInitialized = false;
        UpdateSharedHookActiveFlags();
    }

    private static void UninstallTakeoverHooksOnly()
    {
        UninstallKeyboardTakeoverHookOnly();
        UninstallMouseTakeoverHookOnly();
    }

    private static void UninstallWinEventHooksOnly()
    {
        if (_fgWinEventHook is not null)
        {
            _fgWinEventHook.Dispose();
            _fgWinEventHook = null;
        }
        if (_desktopSwitchWinEventHook is not null)
        {
            _desktopSwitchWinEventHook.Dispose();
            _desktopSwitchWinEventHook = null;
        }
    }

    private static void UninstallAllDynamicHooks()
    {
        UninstallTakeoverHooksOnly();
        UninstallWinEventHooksOnly();
    }

    /// <summary>
    /// Non-blocking, reentrancy-protected WinEvent callback on BrokerWin32MessageThread.
    /// Asynchronous mitigation signal (never claimed as a synchronous safety barrier).
    /// </summary>
    private static unsafe void WinEventProc(
        HWINEVENTHOOK hWinEventHook,
        uint @event,
        HWND hwnd,
        int idObject,
        int idChild,
        uint idEventThread,
        uint dwmsEventTime)
    {
        _ = hWinEventHook;
        _ = idObject;
        _ = idChild;
        _ = idEventThread;
        _ = dwmsEventTime;

        if (_inCallbackGuard || _blockAddr == 0)
        {
            return;
        }

        _inCallbackGuard = true;
        try
        {
            var blockPtr = (SharedLeaseBlock*)_blockAddr;
            if (Volatile.Read(ref blockPtr->ActiveFlag) != 1)
            {
                return;
            }

            if (@event == PInvoke.EVENT_SYSTEM_DESKTOPSWITCH)
            {
                Interlocked.Increment(ref blockPtr->WinEventDesktopSwitchObserved);
                TryAtomicRevoke(RevokeReasonCode.DesktopSwitchWinEvent);
                return;
            }

            if (@event == PInvoke.EVENT_SYSTEM_FOREGROUND)
            {
                long fgVal = (nint)hwnd.Value;
                long authTop = Volatile.Read(ref blockPtr->AuthorizedTopHwnd);
                long authChild = Volatile.Read(ref blockPtr->AuthorizedChildHwnd);
                if (fgVal != 0 && fgVal != authTop && fgVal != authChild)
                {
                    Interlocked.Increment(ref blockPtr->WinEventForegroundRevokesObserved);
                    TryAtomicRevoke(RevokeReasonCode.ForegroundWinEvent);
                }
            }
        }
        finally
        {
            _inCallbackGuard = false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe LRESULT LowLevelKeyboardProc(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0 && !_inCallbackGuard && _blockAddr != 0)
        {
            _inCallbackGuard = true;
            try
            {
                var blockPtr = (SharedLeaseBlock*)_blockAddr;
                if (Volatile.Read(ref blockPtr->ActiveFlag) == 1)
                {
                    var kb = (KBDLLHOOKSTRUCT*)lParam.Value;
                    bool isInjected = (kb->flags & (KBDLLHOOKSTRUCT_FLAGS.LLKHF_INJECTED | KBDLLHOOKSTRUCT_FLAGS.LLKHF_LOWER_IL_INJECTED)) != 0;
                    if (isInjected)
                    {
                        Interlocked.Increment(ref blockPtr->LlHookSyntheticKeysIgnored);
                    }
                    else
                    {
                        Interlocked.Increment(ref blockPtr->LlHookPhysicalKeysObserved);
                        Volatile.Write(ref blockPtr->LastLlPhysicalTriggerVkOrMsg, (int)kb->vkCode);
                        TryAtomicRevoke(RevokeReasonCode.TakeoverPhysicalKeyboard);
                    }
                }
            }
            finally
            {
                _inCallbackGuard = false;
            }
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static unsafe LRESULT LowLevelMouseProc(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0 && !_inCallbackGuard && _blockAddr != 0)
        {
            _inCallbackGuard = true;
            try
            {
                var blockPtr = (SharedLeaseBlock*)_blockAddr;
                if (Volatile.Read(ref blockPtr->ActiveFlag) == 1)
                {
                    var ms = (MSLLHOOKSTRUCT*)lParam.Value;
                    const uint LlmhfInjected = 0x00000001;
                    const uint LlmhfLowerIlInjected = 0x00000002;
                    bool isInjected = (ms->flags & (LlmhfInjected | LlmhfLowerIlInjected)) != 0;
                    if (!isInjected)
                    {
                        uint mouseMsg = (uint)wParam.Value;
                        if (mouseMsg == PInvoke.WM_MOUSEMOVE)
                        {
                            if (!_mouseAnchorInitialized)
                            {
                                _mouseAnchorX = ms->pt.X;
                                _mouseAnchorY = ms->pt.Y;
                                _mouseAnchorInitialized = true;
                            }
                            else
                            {
                                long dx = ms->pt.X - _mouseAnchorX;
                                long dy = ms->pt.Y - _mouseAnchorY;
                                if ((dx * dx) + (dy * dy) >= MouseMoveDeadzoneRadiusSq)
                                {
                                    Interlocked.Increment(ref blockPtr->LlHookPhysicalMouseRevokesObserved);
                                    Volatile.Write(ref blockPtr->LastLlPhysicalTriggerVkOrMsg, (int)mouseMsg);
                                    Volatile.Write(ref blockPtr->LastLlMouseEventWasMove, 1);
                                    TryAtomicRevoke(RevokeReasonCode.TakeoverPhysicalMouse);
                                }
                                else
                                {
                                    Interlocked.Increment(ref blockPtr->LlHookMouseMicroJitterIgnored);
                                }
                            }
                        }
                        else if (mouseMsg == PInvoke.WM_LBUTTONDOWN ||
                                 mouseMsg == PInvoke.WM_RBUTTONDOWN ||
                                 mouseMsg == PInvoke.WM_MBUTTONDOWN ||
                                 mouseMsg == PInvoke.WM_MOUSEWHEEL ||
                                 mouseMsg == PInvoke.WM_MOUSEHWHEEL)
                        {
                            // 0 px deadzone on any intentional mouse click or wheel action
                            Interlocked.Increment(ref blockPtr->LlHookPhysicalMouseRevokesObserved);
                            Volatile.Write(ref blockPtr->LastLlPhysicalTriggerVkOrMsg, (int)mouseMsg);
                            Volatile.Write(ref blockPtr->LastLlMouseEventWasMove, 0);
                            TryAtomicRevoke(RevokeReasonCode.TakeoverPhysicalMouse);
                        }
                    }
                }
            }
            finally
            {
                _inCallbackGuard = false;
            }
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }
}
