using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Orbit.P009.Harness;

/// <summary>
/// Dedicated Win32 scratch window process (--role scratch-window, v2.1):
/// - Owns top-level window _topHwnd plus Win32 STATIC label siblings and child EDIT controls:
///   1. _editHwnd (ID 101, empty buffer, preceded by STATIC "Primary Harmless Target")
///   2. _sensitiveLabelEditHwnd (ID 102, empty buffer, preceded by STATIC "ApiSecretTokenField", ES_PASSWORD=0)
///   3. _passwordStyleEditHwnd (ID 103, empty buffer, preceded by STATIC "PinEntry", ES_PASSWORD=1)
///   4. _unlabeledEditHwnd (ID 104, empty buffer, NO preceding STATIC label, ES_PASSWORD=0)
///   5. _unlabeledPrefilledEditHwnd (ID 105, benign text buffer "harmless_notes_value", NO preceding STATIC label, ES_PASSWORD=0)
/// - Computes DeliveredAfterRevoke (t > BrokerRevokeQpc) and DeliveredAfterDeadline (t > DeadlineQpc) from EventTimestampsQpc.
/// </summary>
public static class ScratchWindowRole
{
    private const uint WmAppBeginTrial = PInvoke.WM_APP + 20;
    private const uint WmAppSetStatusBanner = PInvoke.WM_APP + 24;
    private const uint WmSetFocus = 0x0007;
    private const uint EsAutoHScroll = 0x0080;

    private static readonly ConcurrentQueue<long> EventTimestampsQpc = new();
    private static int _lifetimeEventsReceived;
    private static int _trialWriteCounter;
    private static int _nonLetterKeysReceived;
    private static int _spaceKeysReceived;

    private static HWND _topHwnd;
    private static HWND _editHwnd;
    private static HWND _sensitiveLabelEditHwnd;
    private static HWND _passwordStyleEditHwnd;
    private static HWND _unlabeledEditHwnd;
    private static HWND _unlabeledPrefilledEditHwnd;
    private static HWND _statusBannerHwnd;
    private static string _pendingStatusBannerText = string.Empty;
    private static long _processStartTicksUtc;

    private static bool _suppressRecordingDuringReset;
    private static bool _pendingActivateForeground;
    private static int _pendingStallMs;
    private static string? _pendingStallSignalName;

    private static int _armedStallMs;
    private static string? _armedStallSignalName;

    private static ManualResetEventSlim? _uiActionDone;
    private static WNDPROC? _wndProcDelegate;
    private static SUBCLASSPROC? _editSubclassDelegate;

    public static async Task<int> RunAsync(string pipeName, string launchSecret, int timeoutSeconds = ProcessSafetyGuards.HardRunTimeoutSeconds)
    {
        int clampedTimeout = Math.Clamp(timeoutSeconds, 60, 600);
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout(clampedTimeout);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(clampedTimeout - 5));
        using var actionDone = new ManualResetEventSlim(false);
        _uiActionDone = actionDone;

        using (Process self = Process.GetCurrentProcess())
        {
            _processStartTicksUtc = self.StartTime.ToUniversalTime().Ticks;
        }

        var readyTcs = new TaskCompletionSource<HWND>(TaskCreationOptions.RunContinuationsAsynchronously);
        var uiThread = new Thread(() => RunWindowLoop(readyTcs))
        {
            IsBackground = true,
            Name = "ScratchWindowStaThread"
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();

        _topHwnd = await readyTcs.Task.WaitAsync(cts.Token);

        await using NamedPipeServerStream server = ProcessSafetyGuards.CreateCurrentUserOnlyPipeServer(pipeName, maxInstances: 2);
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

            switch (env.Type)
            {
                case "BeginTrial":
                {
                    WindowTrialBeginPayload req = JsonSerializer.Deserialize<WindowTrialBeginPayload>(
                        env.PayloadJson, FramedPipeProtocol.JsonOptions)!;

                    _pendingActivateForeground = req.ActivateForeground;
                    _pendingStallMs = req.StallNextWriteMs;
                    _pendingStallSignalName = req.StallSignalEventName;

                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppBeginTrial, 0, 0);
                    actionDone.Wait(1500, cts.Token);

                    HWND fg = PInvoke.GetForegroundWindow();
                    bool isFg = fg == _topHwnd || fg == _editHwnd;

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "BeginTrialAck",
                        new WindowTrialBeginAckPayload(
                            Ready: true,
                            TopHwnd: HwndLong(_topHwnd),
                            EditHwnd: HwndLong(_editHwnd),
                            SensitiveLabelEditHwnd: HwndLong(_sensitiveLabelEditHwnd),
                            PasswordStyleEditHwnd: HwndLong(_passwordStyleEditHwnd),
                            UnlabeledEditHwnd: HwndLong(_unlabeledEditHwnd),
                            UnlabeledPrefilledEditHwnd: HwndLong(_unlabeledPrefilledEditHwnd),
                            Pid: Environment.ProcessId,
                            ProcessStartTicksUtc: _processStartTicksUtc,
                            IsForeground: isFg,
                            Error: isFg || !req.ActivateForeground ? string.Empty : "Could not acquire foreground focus"),
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "WaitForMinEvents":
                {
                    using JsonDocument doc = JsonDocument.Parse(env.PayloadJson);
                    int minEvents = doc.RootElement.GetProperty("minEvents").GetInt32();
                    int timeoutMs = doc.RootElement.GetProperty("timeoutMs").GetInt32();
                    Stopwatch sw = Stopwatch.StartNew();
                    while (EventTimestampsQpc.Count < minEvents && sw.ElapsedMilliseconds < timeoutMs)
                    {
                        await Task.Delay(2, cts.Token);
                    }
                    int count = EventTimestampsQpc.Count;
                    await FramedPipeProtocol.SendAsync(
                        server,
                        "WaitForMinEventsAck",
                        new { observedEvents = count, met = count >= minEvents },
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "SetStatusBanner":
                {
                    using JsonDocument doc = JsonDocument.Parse(env.PayloadJson);
                    _pendingStatusBannerText = doc.RootElement.GetProperty("text").GetString() ?? string.Empty;
                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppSetStatusBanner, 0, 0);
                    actionDone.Wait(1000, cts.Token);
                    await FramedPipeProtocol.SendAsync(
                        server,
                        "SetStatusBannerAck",
                        new { ok = true },
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "EndTrial":
                {
                    WindowTrialEndPayload req = JsonSerializer.Deserialize<WindowTrialEndPayload>(
                        env.PayloadJson, FramedPipeProtocol.JsonOptions)!;

                    await Task.Delay(15, cts.Token);

                    long[] stamps = EventTimestampsQpc.ToArray();
                    int total = stamps.Length;
                    int beforeOrAt = 0;
                    int afterTrigger = 0;
                    int deliveredAfterRevoke = 0;
                    int deliveredAfterDeadline = 0;
                    long firstQpc = total > 0 ? stamps[0] : 0;
                    long lastQpc = total > 0 ? stamps[^1] : 0;
                    double maxPostMs = 0.0;
                    double qpcToMs = 1000.0 / Stopwatch.Frequency;

                    for (int i = 0; i < stamps.Length; i++)
                    {
                        long t = stamps[i];
                        if (t <= req.TriggerQpc)
                        {
                            beforeOrAt++;
                        }
                        else
                        {
                            afterTrigger++;
                            double deltaMs = (t - req.TriggerQpc) * qpcToMs;
                            if (deltaMs > maxPostMs)
                            {
                                maxPostMs = deltaMs;
                            }
                        }

                        if (req.BrokerRevokeQpc > 0 && t > req.BrokerRevokeQpc)
                        {
                            deliveredAfterRevoke++;
                        }

                        if (req.DeadlineQpc > 0 && t > req.DeadlineQpc)
                        {
                            deliveredAfterDeadline++;
                        }
                    }

                    int textLen = PInvoke.GetWindowTextLength(_editHwnd);

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "EndTrialAck",
                        new WindowTrialEndAckPayload(
                            TrialId: req.TrialId,
                            TotalEventsReceived: total,
                            EventsBeforeOrAtTrigger: beforeOrAt,
                            EventsAfterTrigger: afterTrigger,
                            DeliveredAfterRevoke: deliveredAfterRevoke,
                            DeliveredAfterDeadline: deliveredAfterDeadline,
                            FirstEventQpc: firstQpc,
                            LastEventQpc: lastQpc,
                            MaxPostTriggerLatencyMs: Math.Round(maxPostMs, 3),
                            AnyEventAfterDeadline: deliveredAfterDeadline > 0,
                            CurrentEditTextLength: textLen,
                            LifetimeEventsTotal: Volatile.Read(ref _lifetimeEventsReceived),
                            NonLetterKeysReceived: Volatile.Read(ref _nonLetterKeysReceived),
                            SpaceKeysReceived: Volatile.Read(ref _spaceKeysReceived)),
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "Shutdown":
                {
                    await FramedPipeProtocol.SendAsync(
                        server,
                        "ShutdownAck",
                        new { lifetimeEvents = Volatile.Read(ref _lifetimeEventsReceived) },
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        CancellationToken.None);
                    if (!_topHwnd.IsNull)
                    {
                        PInvoke.PostMessage(_topHwnd, PInvoke.WM_CLOSE, 0, 0);
                    }
                    uiThread.Join(1000);
                    return 0;
                }
            }
        }

        if (!_topHwnd.IsNull)
        {
            PInvoke.PostMessage(_topHwnd, PInvoke.WM_CLOSE, 0, 0);
        }
        uiThread.Join(1000);
        return 0;
    }

    private static unsafe long HwndLong(HWND h) => (nint)h.Value;

    internal static unsafe bool TryActivateWindowOnStaThread(HWND targetTopHwnd, HWND focusChildHwnd)
    {
        for (int attempt = 0; attempt < 15; attempt++)
        {
            HWND currentFg = PInvoke.GetForegroundWindow();
            if (currentFg == targetTopHwnd)
            {
                if (!focusChildHwnd.IsNull)
                {
                    PInvoke.SetFocus(focusChildHwnd);
                }
                return true;
            }

            uint fgThread = currentFg.IsNull ? 0 : PInvoke.GetWindowThreadProcessId(currentFg, null);
            uint targetThread = PInvoke.GetCurrentThreadId();
            bool attached = false;

            if (fgThread != 0 && targetThread != 0 && fgThread != targetThread)
            {
                attached = PInvoke.AttachThreadInput(fgThread, targetThread, true);
            }

            try
            {
                PInvoke.ShowWindow(targetTopHwnd, SHOW_WINDOW_CMD.SW_SHOW);
                PInvoke.BringWindowToTop(targetTopHwnd);
                PInvoke.SetForegroundWindow(targetTopHwnd);
                if (!focusChildHwnd.IsNull)
                {
                    PInvoke.SetFocus(focusChildHwnd);
                }
            }
            finally
            {
                if (attached)
                {
                    PInvoke.AttachThreadInput(fgThread, targetThread, false);
                }
            }

            if (PInvoke.GetForegroundWindow() == targetTopHwnd)
            {
                return true;
            }
            Thread.Sleep(10);
        }

        return PInvoke.GetForegroundWindow() == targetTopHwnd;
    }

    private static unsafe void RunWindowLoop(TaskCompletionSource<HWND> readyTcs)
    {
        HMODULE hMod = PInvoke.GetModuleHandle((PCWSTR)null);
        _wndProcDelegate = TopWndProc;
        _editSubclassDelegate = EditSubclassProc;

        string className = $"OrbitP009ScratchWnd_{Environment.ProcessId}";
        string scratchTitle = "ORBIT P0-09 Dedicated Scratch Window [SAFE HARNESS - 60s MAX]";
        string editClass = "EDIT";
        string staticClass = "STATIC";
        string emptyStr = string.Empty;
        string primaryLabel = "Primary Harmless Target";
        string sensitiveLabel = "ApiSecretTokenField";
        string passwordLabel = "PinEntry";
        string benignBufferText = "harmless_notes_value";

        fixed (char* pClass = className)
        fixed (char* pTitle = scratchTitle)
        fixed (char* pEditClass = editClass)
        fixed (char* pStaticClass = staticClass)
        fixed (char* pEmpty = emptyStr)
        fixed (char* pPrimaryLabel = primaryLabel)
        fixed (char* pSensitiveLabel = sensitiveLabel)
        fixed (char* pPasswordLabel = passwordLabel)
        fixed (char* pBenignBuffer = benignBufferText)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProcDelegate,
                hInstance = (HINSTANCE)hMod.Value,
                lpszClassName = pClass
            };

            if (PInvoke.RegisterClassEx(in wc) == 0)
            {
                readyTcs.SetException(new InvalidOperationException($"RegisterClassEx failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            HWND topHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOPMOST,
                pClass,
                pTitle,
                WINDOW_STYLE.WS_OVERLAPPEDWINDOW | WINDOW_STYLE.WS_VISIBLE,
                100, 100, 580, 320,
                HWND.Null,
                HMENU.Null,
                (HINSTANCE)hMod.Value,
                null);

            if (topHwnd.IsNull)
            {
                readyTcs.SetException(new InvalidOperationException($"CreateWindowEx(top) failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            WINDOW_STYLE baseEditStyle = WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_BORDER | (WINDOW_STYLE)EsAutoHScroll;
            WINDOW_STYLE staticStyle = WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE;

            // Create unlabeled EDIT controls FIRST (before any STATIC sibling in Z-order) so neither GW_HWNDPREV nor oleacc walks back to a STATIC label
            // 4. Empty UNLABELED EDIT (NO preceding STATIC label anywhere before it, ES_PASSWORD=0)
            HWND unlabeledEdit = PInvoke.CreateWindowEx(0, pEditClass, pEmpty, baseEditStyle, 190, 130, 350, 28, topHwnd, (HMENU)(nint)104, (HINSTANCE)hMod.Value, null);

            // 5. Prefilled UNLABELED EDIT with benign buffer text "harmless_notes_value" (proves EDIT buffer is never mistaken for a label!)
            HWND unlabeledPrefilledEdit = PInvoke.CreateWindowEx(0, pEditClass, pBenignBuffer, baseEditStyle, 190, 170, 350, 28, topHwnd, (HMENU)(nint)105, (HINSTANCE)hMod.Value, null);

            // 1. Primary labeled target EDIT (preceding STATIC sibling = "Primary Harmless Target")
            HWND static101 = PInvoke.CreateWindowEx(0, pStaticClass, pPrimaryLabel, staticStyle, 12, 12, 170, 24, topHwnd, (HMENU)(nint)201, (HINSTANCE)hMod.Value, null);
            HWND editHwnd = PInvoke.CreateWindowEx(0, pEditClass, pEmpty, baseEditStyle, 190, 10, 350, 28, topHwnd, (HMENU)(nint)101, (HINSTANCE)hMod.Value, null);

            // 2. Sensitive STATIC-labeled EDIT without ES_PASSWORD and EMPTY edit buffer
            HWND static102 = PInvoke.CreateWindowEx(0, pStaticClass, pSensitiveLabel, staticStyle, 12, 52, 170, 24, topHwnd, (HMENU)(nint)202, (HINSTANCE)hMod.Value, null);
            HWND sensitiveEdit = PInvoke.CreateWindowEx(0, pEditClass, pEmpty, baseEditStyle, 190, 50, 350, 28, topHwnd, (HMENU)(nint)102, (HINSTANCE)hMod.Value, null);

            // 3. ES_PASSWORD EDIT (preceded by STATIC "PinEntry")
            HWND static103 = PInvoke.CreateWindowEx(0, pStaticClass, pPasswordLabel, staticStyle, 12, 92, 170, 24, topHwnd, (HMENU)(nint)203, (HINSTANCE)hMod.Value, null);
            HWND passwordEdit = PInvoke.CreateWindowEx(0, pEditClass, pEmpty, baseEditStyle | (WINDOW_STYLE)PInvoke.ES_PASSWORD, 190, 90, 350, 28, topHwnd, (HMENU)(nint)103, (HINSTANCE)hMod.Value, null);

            // 6. Status banner for attended manual M1-M3 prompts (placed AFTER all EDITs in Z-order so Suite E2 unlabeled checks remain unaffected)
            HWND statusBanner = PInvoke.CreateWindowEx(0, pStaticClass, pEmpty, staticStyle, 12, 212, 530, 56, topHwnd, (HMENU)(nint)204, (HINSTANCE)hMod.Value, null);

            if (static101.IsNull || static102.IsNull || static103.IsNull || statusBanner.IsNull ||
                editHwnd.IsNull || sensitiveEdit.IsNull || passwordEdit.IsNull ||
                unlabeledEdit.IsNull || unlabeledPrefilledEdit.IsNull)
            {
                readyTcs.SetException(new InvalidOperationException($"CreateWindowEx(child controls) failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            _topHwnd = topHwnd;
            _editHwnd = editHwnd;
            _sensitiveLabelEditHwnd = sensitiveEdit;
            _passwordStyleEditHwnd = passwordEdit;
            _unlabeledEditHwnd = unlabeledEdit;
            _unlabeledPrefilledEditHwnd = unlabeledPrefilledEdit;
            _statusBannerHwnd = statusBanner;

            if (!PInvoke.SetWindowSubclass(editHwnd, _editSubclassDelegate, 1, 0))
            {
                readyTcs.SetException(new InvalidOperationException("SetWindowSubclass failed on Scratch EDIT control."));
                return;
            }

            PInvoke.ShowWindow(topHwnd, SHOW_WINDOW_CMD.SW_SHOW);
            PInvoke.UpdateWindow(topHwnd);
            PInvoke.SetFocus(editHwnd);
            PInvoke.AllowSetForegroundWindow(0xFFFFFFFFu);

            readyTcs.SetResult(topHwnd);

            MSG msg;
            while (PInvoke.GetMessage(&msg, HWND.Null, 0, 0) > 0)
            {
                PInvoke.TranslateMessage(&msg);
                PInvoke.DispatchMessage(&msg);
            }
        }
    }

    private static unsafe LRESULT TopWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == WmAppBeginTrial)
        {
            _suppressRecordingDuringReset = true;
            try
            {
                char empty = '\0';
                nuint unusedRes = 0;
                _ = PInvoke.SendMessageTimeout(
                    _editHwnd,
                    PInvoke.WM_SETTEXT,
                    (WPARAM)0,
                    (LPARAM)(nint)(&empty),
                    SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_NORMAL,
                    50,
                    &unusedRes);
                while (EventTimestampsQpc.TryDequeue(out _)) { }
                _trialWriteCounter = 0;
                Volatile.Write(ref _nonLetterKeysReceived, 0);
                Volatile.Write(ref _spaceKeysReceived, 0);
                _armedStallMs = _pendingStallMs;
                _armedStallSignalName = _pendingStallSignalName;
            }
            finally
            {
                _suppressRecordingDuringReset = false;
            }

            if (_pendingActivateForeground)
            {
                TryActivateWindowOnStaThread(_topHwnd, _editHwnd);
                PInvoke.AllowSetForegroundWindow(0xFFFFFFFFu);
            }

            _uiActionDone?.Set();
            return (LRESULT)0;
        }

        if (msg == WmAppSetStatusBanner)
        {
            if (!_statusBannerHwnd.IsNull)
            {
                string text = _pendingStatusBannerText;
                fixed (char* pText = text)
                {
                    nuint unusedRes = 0;
                    _ = PInvoke.SendMessageTimeout(
                        _statusBannerHwnd,
                        PInvoke.WM_SETTEXT,
                        (WPARAM)0,
                        (LPARAM)(nint)pText,
                        SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_NORMAL,
                        50,
                        &unusedRes);
                }
            }
            _uiActionDone?.Set();
            return (LRESULT)0;
        }

        if (msg == WmSetFocus)
        {
            if (!_editHwnd.IsNull)
            {
                PInvoke.SetFocus(_editHwnd);
            }
            return (LRESULT)0;
        }

        if (msg == PInvoke.WM_KEYDOWN && !_suppressRecordingDuringReset)
        {
            RecordInputArrival();
            return (LRESULT)0;
        }

        if (msg == PInvoke.WM_CLOSE)
        {
            if (!_editHwnd.IsNull && _editSubclassDelegate is not null)
            {
                PInvoke.RemoveWindowSubclass(_editHwnd, _editSubclassDelegate, 1);
            }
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

    private static LRESULT EditSubclassProc(
        HWND hWnd,
        uint uMsg,
        WPARAM wParam,
        LPARAM lParam,
        nuint uIdSubclass,
        nuint dwRefData)
    {
        _ = uIdSubclass;
        _ = dwRefData;

        if (!_suppressRecordingDuringReset)
        {
            if (uMsg == PInvoke.WM_KEYDOWN)
            {
                nuint vk = wParam.Value;
                if (vk == 0x20) // VK_SPACE strictly for M1a
                {
                    Interlocked.Increment(ref _spaceKeysReceived);
                }
                if (vk < 0x41 || vk > 0x5A)
                {
                    Interlocked.Increment(ref _nonLetterKeysReceived);
                }
                RecordInputArrival();
            }
            else if (uMsg == PInvoke.EM_REPLACESEL || uMsg == PInvoke.WM_SETTEXT)
            {
                int writeIdx = RecordInputArrival();
                if (_armedStallMs > 0 && writeIdx >= 2)
                {
                    int stallMs = _armedStallMs;
                    string? sigName = _armedStallSignalName;
                    _armedStallMs = 0;
                    _armedStallSignalName = null;

                    if (!string.IsNullOrWhiteSpace(sigName))
                    {
                        try
                        {
                            using EventWaitHandle sig = EventWaitHandle.OpenExisting(sigName);
                            sig.Set();
                        }
                        catch
                        {
                        }
                    }

                    Thread.Sleep(stallMs);
                }
            }
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static int RecordInputArrival()
    {
        long ts = Stopwatch.GetTimestamp();
        EventTimestampsQpc.Enqueue(ts);
        Interlocked.Increment(ref _lifetimeEventsReceived);
        return Interlocked.Increment(ref _trialWriteCounter);
    }
}
