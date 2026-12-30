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
/// Separate-process external focus window (--role external-window):
/// - Runs in its own OS process and separate Win32 thread input queue (no same-thread QS_POSTMESSAGE artifact).
/// - Resets per-trial event counters and records machine-wide QPC timestamps for every received
///   WM_KEYDOWN, EM_REPLACESEL, or WM_SETTEXT on both its top-level HWND and child EDIT control.
/// - Implements clean 3-step cross-process foreground handoff back to ScratchWindow.
/// </summary>
public static class ExternalFocusWindowRole
{
    private const uint WmAppBeginTrial = PInvoke.WM_APP + 30;
    private const uint WmAppStealFocus = PInvoke.WM_APP + 31;
    private const uint WmAppAllowScratchFocus = PInvoke.WM_APP + 32;
    private const uint WmAppHideWindow = PInvoke.WM_APP + 33;
    private const uint WmSetFocus = 0x0007;
    private const uint EsAutoHScroll = 0x0080;

    private static readonly ConcurrentQueue<long> ExternalEventTimestampsQpc = new();
    private static int _lifetimeEventsReceived;

    private static HWND _topHwnd;
    private static HWND _editHwnd;
    private static long _processStartTicksUtc;
    private static bool _suppressRecordingDuringReset;
    private static uint _pendingAllowPid;

    private static ManualResetEventSlim? _uiActionDone;
    private static WNDPROC? _wndProcDelegate;
    private static SUBCLASSPROC? _editSubclassDelegate;

    public static async Task<int> RunAsync(string pipeName, string launchSecret)
    {
        using IDisposable watchdog = ProcessSafetyGuards.ArmHardProcessTimeout();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(55));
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
            Name = "ExternalWindowStaThread"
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
                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppBeginTrial, 0, 0);
                    actionDone.Wait(1000, cts.Token);

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "BeginTrialAck",
                        new WindowTrialBeginAckPayload(
                            Ready: true,
                            TopHwnd: HwndLong(_topHwnd),
                            EditHwnd: HwndLong(_editHwnd),
                            SensitiveLabelEditHwnd: 0,
                            PasswordStyleEditHwnd: 0,
                            UnlabeledEditHwnd: 0,
                            UnlabeledPrefilledEditHwnd: 0,
                            Pid: Environment.ProcessId,
                            ProcessStartTicksUtc: _processStartTicksUtc,
                            IsForeground: PInvoke.GetForegroundWindow() == _topHwnd,
                            Error: string.Empty),
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "StealFocusNow":
                {
                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppStealFocus, 0, 0);
                    actionDone.Wait(1000, cts.Token);
                    HWND fg = PInvoke.GetForegroundWindow();
                    bool acquired = fg == _topHwnd || fg == _editHwnd;

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "StealFocusAck",
                        new { acquired, externalTopHwnd = HwndLong(_topHwnd), foregroundQpc = Stopwatch.GetTimestamp() },
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "PrepareYieldFocus":
                {
                    using JsonDocument doc = JsonDocument.Parse(env.PayloadJson);
                    _pendingAllowPid = (uint)doc.RootElement.GetProperty("scratchPid").GetInt32();
                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppAllowScratchFocus, 0, 0);
                    actionDone.Wait(1000, cts.Token);

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "PrepareYieldFocusAck",
                        new { ok = true },
                        launchSecret,
                        Stopwatch.GetTimestamp(),
                        cts.Token);
                    break;
                }

                case "HideAfterScratchFocused":
                {
                    actionDone.Reset();
                    PInvoke.PostMessage(_topHwnd, WmAppHideWindow, 0, 0);
                    actionDone.Wait(1000, cts.Token);

                    await FramedPipeProtocol.SendAsync(
                        server,
                        "HideAck",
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

                    long[] stamps = ExternalEventTimestampsQpc.ToArray();
                    int total = stamps.Length;
                    int beforeOrAt = 0;
                    int after = 0;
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
                            after++;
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
                            EventsAfterTrigger: after,
                            DeliveredAfterRevoke: deliveredAfterRevoke,
                            DeliveredAfterDeadline: deliveredAfterDeadline,
                            FirstEventQpc: firstQpc,
                            LastEventQpc: lastQpc,
                            MaxPostTriggerLatencyMs: Math.Round(maxPostMs, 3),
                            AnyEventAfterDeadline: deliveredAfterDeadline > 0,
                            CurrentEditTextLength: textLen,
                            LifetimeEventsTotal: Volatile.Read(ref _lifetimeEventsReceived)),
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

    private static unsafe void RunWindowLoop(TaskCompletionSource<HWND> readyTcs)
    {
        HMODULE hMod = PInvoke.GetModuleHandle((PCWSTR)null);
        _wndProcDelegate = TopWndProc;
        _editSubclassDelegate = EditSubclassProc;

        string className = $"OrbitP009ExternalWnd_{Environment.ProcessId}";
        string title = "ORBIT P0-09 External Process Window [SEPARATE OS PROCESS & INPUT QUEUE]";
        string editClass = "EDIT";
        string emptyStr = string.Empty;

        fixed (char* pClass = className)
        fixed (char* pTitle = title)
        fixed (char* pEditClass = editClass)
        fixed (char* pEmpty = emptyStr)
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

            // Created initially hidden (no WS_VISIBLE) so it never interferes with non-focus-switch suites
            HWND topHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_TOPMOST,
                pClass,
                pTitle,
                WINDOW_STYLE.WS_OVERLAPPEDWINDOW,
                680, 100, 560, 180,
                HWND.Null,
                HMENU.Null,
                (HINSTANCE)hMod.Value,
                null);

            if (topHwnd.IsNull)
            {
                readyTcs.SetException(new InvalidOperationException($"CreateWindowEx(ExternalTop) failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            WINDOW_STYLE editStyle = WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_BORDER | (WINDOW_STYLE)EsAutoHScroll;
            HWND editHwnd = PInvoke.CreateWindowEx(
                0,
                pEditClass,
                pEmpty,
                editStyle,
                12, 12, 510, 36,
                topHwnd,
                (HMENU)(nint)201,
                (HINSTANCE)hMod.Value,
                null);

            if (editHwnd.IsNull)
            {
                readyTcs.SetException(new InvalidOperationException($"CreateWindowEx(ExternalEdit) failed: {Marshal.GetLastWin32Error()}"));
                return;
            }

            _topHwnd = topHwnd;
            _editHwnd = editHwnd;

            if (!PInvoke.SetWindowSubclass(editHwnd, _editSubclassDelegate, 1, 0))
            {
                readyTcs.SetException(new InvalidOperationException("SetWindowSubclass failed on External EDIT control."));
                return;
            }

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
                while (ExternalEventTimestampsQpc.TryDequeue(out _)) { }
            }
            finally
            {
                _suppressRecordingDuringReset = false;
            }
            _uiActionDone?.Set();
            return (LRESULT)0;
        }

        if (msg == WmAppStealFocus)
        {
            ScratchWindowRole.TryActivateWindowOnStaThread(_topHwnd, _editHwnd);
            // Pre-authorize any process in this test session to reclaim foreground smoothly after trial ends
            PInvoke.AllowSetForegroundWindow(0xFFFFFFFFu);
            _uiActionDone?.Set();
            return (LRESULT)0;
        }

        if (msg == WmAppAllowScratchFocus)
        {
            if (_pendingAllowPid != 0)
            {
                PInvoke.AllowSetForegroundWindow(_pendingAllowPid);
            }
            PInvoke.AllowSetForegroundWindow(0xFFFFFFFFu);
            _uiActionDone?.Set();
            return (LRESULT)0;
        }

        if (msg == WmAppHideWindow)
        {
            if (PInvoke.IsWindowVisible(_topHwnd))
            {
                PInvoke.ShowWindow(_topHwnd, SHOW_WINDOW_CMD.SW_HIDE);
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
            RecordExternalInputArrival();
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
            if (uMsg == PInvoke.WM_KEYDOWN || uMsg == PInvoke.EM_REPLACESEL || uMsg == PInvoke.WM_SETTEXT)
            {
                RecordExternalInputArrival();
            }
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    private static void RecordExternalInputArrival()
    {
        long ts = Stopwatch.GetTimestamp();
        ExternalEventTimestampsQpc.Enqueue(ts);
        Interlocked.Increment(ref _lifetimeEventsReceived);
    }
}
