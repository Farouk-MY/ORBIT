using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.DualCursor.Poc;

public sealed record PointXY(int X, int Y);

public sealed record DualCursorStepRecord(
    string StepName,
    string Category, // "AUTOMATED" | "SIMULATED_ARBITRATION"
    bool Passed,
    PointXY UserCursorBefore,
    PointXY UserCursorDuringAgentMotion,
    PointXY AgentCursorBefore,
    PointXY AgentCursorAfter,
    int UserCursorDriftPx,
    string AgentInputSource,
    string UserInputSource,
    bool TargetResponded,
    string PostconditionState,
    double DurationMs,
    double? DetectionLatencyMs,
    double? TransitionLatencyMs,
    double? QueueCancelLatencyMs,
    double? TotalTakeoverLatencyMs,
    string? Detail);

public sealed record TrajectoryBenchRecord(
    int TargetHz,
    int Frames,
    double ActualElapsedMs,
    double AchievedHz,
    double FrameIntervalP50Ms,
    double FrameIntervalP95Ms,
    int UserCursorDriftPx);

public sealed class DualCursorReport
{
    public string ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public string Mode { get; set; } = "auto-verify";
    public string OsDescription { get; set; } = RuntimeInformation.OSDescription;
    public string OverlayExStyleHex { get; set; } = string.Empty;
    public bool RawInputRunning { get; set; }
    public bool RawInputMouseRegistered { get; set; }
    public bool RawInputKeyboardRegistered { get; set; }
    public bool RawInputTouchpadRegistered { get; set; }
    public string? RawInputError { get; set; }
    public bool SupplementalMouseHookInstalled { get; set; }
    public string? SupplementalMouseHookError { get; set; }
    public string EvidenceBoundaryNote { get; set; } =
        "Automated arbitration checks use explicit internal simulation (SIMULATED_INTERNAL_TEST), NOT real physical hardware evidence. Run --interactive-demo for attended physical mouse, touchpad, and keyboard verification.";
    public List<TrajectoryBenchRecord> TrajectoryBenchmarks { get; set; } = [];
    public List<DualCursorStepRecord> Steps { get; set; } = [];
    public bool AllAutomatedPassed { get; set; }
    public long RawMouseEventsObserved { get; set; }
    public long RawKeyboardEventsObserved { get; set; }
    public long RawTouchpadEventsObserved { get; set; }
    public long RawZeroDeviceHandleEvents { get; set; }
    public long RawDroppedPackets { get; set; }
    public long HookUnflaggedEventsObserved { get; set; }
    public long HookInjectedEventsObserved { get; set; }
}

internal sealed class TargetSnapshotDto
{
    public int pid { get; set; }
    public long hwnd { get; set; }
    public int button_clicks { get; set; }
    public bool toggle_state { get; set; }
    public string text_value { get; set; } = string.Empty;
    public int list_top_index { get; set; }
    public RectDto button_rect { get; set; } = new();
    public RectDto toggle_rect { get; set; } = new();
    public RectDto text_rect { get; set; } = new();
    public RectDto list_rect { get; set; } = new();
    public RectDto drag_source_rect { get; set; } = new();
}

internal sealed class RectDto
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int CenterX => Left + Width / 2;
    public int CenterY => Top + Height / 2;
}

public sealed record PhysicalTakeoverSample(
    string TimestampUtc,
    string SourceTag,
    string ConfidenceNote,
    double DetectionLatencyMs,
    double TransitionLatencyMs,
    double QueueCancelLatencyMs,
    double TotalTakeoverLatencyMs,
    bool WasAgentOwnedFlagHeld);

public partial class App : Application
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr hdc);

    private const uint PW_RENDERFULLCONTENT = 0x00000002;

    private readonly InputArbitrator _arbitrator = new();
    private RawInputMonitor? _rawInput;
    private PassiveMouseMonitor? _hook;
    private AgentOverlayWindow? _overlay;
    private readonly List<PhysicalTakeoverSample> _physicalSamples = [];
    private readonly object _sampleLock = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string mode = "interactive-demo";
        string? targetStatusPath = null;
        string? outJsonPath = null;
        string? screenshotDir = null;

        for (int i = 0; i < e.Args.Length; i++)
        {
            switch (e.Args[i])
            {
                case "--auto-verify": mode = "auto-verify"; break;
                case "--interactive-demo": mode = "interactive-demo"; break;
                case "--target-status" when i + 1 < e.Args.Length: targetStatusPath = e.Args[++i]; break;
                case "--out" when i + 1 < e.Args.Length: outJsonPath = e.Args[++i]; break;
                case "--screenshot-dir" when i + 1 < e.Args.Length: screenshotDir = e.Args[++i]; break;
            }
        }

        _overlay = new AgentOverlayWindow();
        _overlay.Show();
        _overlay.UpdateVisual(320, 220, ArbitratorState.Idle, "ORBIT", false, 0.0);

        // Primary passive monitor: Raw Input (Mouse + Keyboard + Precision Touchpad, conservative hDevice==0 handling)
        _rawInput = new RawInputMonitor(sig =>
        {
            if (mode == "interactive-demo")
            {
                _arbitrator.NotifyUserInput(sig.Classification, sig.ConfidenceNote, sig.EventQpc);
                CapturePhysicalSampleIfNew();
            }
        });
        _rawInput.TryStart();

        // Supplemental fast signal: low-level mouse hook on dedicated thread (always CallNextHookEx, zero blocking)
        _hook = new PassiveMouseMonitor((derivedTag, x, y, qpc, injected) =>
        {
            if (mode == "interactive-demo" && !injected)
            {
                _arbitrator.NotifyUserInput(
                    derivedTag,
                    "Derived from MSLLHOOKSTRUCT.flags LLMHF_INJECTED==0 (not conclusive hardware proof)",
                    qpc);
                CapturePhysicalSampleIfNew();
            }
        });
        _hook.TryInstall();

        if (mode == "auto-verify")
        {
            await RunAutoVerifyAsync(targetStatusPath, outJsonPath, screenshotDir);
            CleanupAndExit(0);
            return;
        }

        ShowInteractiveControlPanel();
    }

    private long _lastCapturedEventQpc;
    private void CapturePhysicalSampleIfNew()
    {
        var intr = _arbitrator.LastInterruption;
        if (intr is null) return;
        if (Interlocked.Exchange(ref _lastCapturedEventQpc, intr.EventQpc) == intr.EventQpc) return;
        lock (_sampleLock)
        {
            _physicalSamples.Add(new PhysicalTakeoverSample(
                DateTimeOffset.UtcNow.ToString("O"),
                intr.SourceTag,
                intr.ConfidenceNote,
                intr.DetectionLatencyMs,
                intr.TransitionLatencyMs,
                intr.QueueCancelLatencyMs,
                intr.TotalTakeoverLatencyMs,
                intr.WasAgentOwnedFlagHeld));
        }
    }

    private static PointXY GetUserCursor() => GetCursorPos(out var pt) ? new PointXY(pt.X, pt.Y) : new PointXY(-1, -1);
    private static int ManhattanDrift(PointXY a, PointXY b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    private static TargetSnapshotDto? ReadTargetSnapshot(string path)
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            try
            {
                var raw = File.ReadAllText(path);
                if (raw.Length > 10) return JsonSerializer.Deserialize<TargetSnapshotDto>(raw);
            }
            catch { Thread.Sleep(40); }
        }
        return null;
    }

    private async Task<TrajectoryBenchRecord> MoveAgentSmoothAsync(
        double startX, double startY, double endX, double endY,
        int targetHz, double durationMs, string label, bool holdFlag, CancellationToken ct)
    {
        int totalFrames = Math.Max(8, (int)Math.Round(durationMs * targetHz / 1000.0));
        double stepMs = 1000.0 / targetHz;
        var userStart = GetUserCursor();
        int maxDrift = 0;
        var intervals = new List<double>(totalFrames);
        var swTotal = Stopwatch.StartNew();
        long prevQpc = Stopwatch.GetTimestamp();
        double freqMs = Stopwatch.Frequency / 1000.0;

        for (int i = 1; i <= totalFrames; i++)
        {
            ct.ThrowIfCancellationRequested();
            double t = (double)i / totalFrames;
            double eased = 1.0 - Math.Pow(1.0 - t, 3);
            double cx = startX + (endX - startX) * eased;
            double cy = startY + (endY - startY) * eased;

            _arbitrator.SetAgentPosition(cx, cy, label);
            _overlay?.UpdateVisual(cx, cy, _arbitrator.State, label, holdFlag, i == totalFrames ? 0.85 : 0.0);

            maxDrift = Math.Max(maxDrift, ManhattanDrift(userStart, GetUserCursor()));
            long nowQpc = Stopwatch.GetTimestamp();
            intervals.Add((nowQpc - prevQpc) / freqMs);
            prevQpc = nowQpc;

            double remaining = (i * stepMs) - swTotal.Elapsed.TotalMilliseconds;
            if (remaining > 1.5) await Task.Delay(TimeSpan.FromMilliseconds(remaining - 0.5), ct);
        }

        swTotal.Stop();
        intervals.Sort();
        double p50 = intervals[intervals.Count / 2];
        double p95 = intervals[(int)Math.Min(intervals.Count - 1, Math.Floor(intervals.Count * 0.95))];
        double achievedHz = totalFrames / (swTotal.Elapsed.TotalMilliseconds / 1000.0);
        return new TrajectoryBenchRecord(targetHz, totalFrames, Math.Round(swTotal.Elapsed.TotalMilliseconds, 2), Math.Round(achievedHz, 1), Math.Round(p50, 2), Math.Round(p95, 2), maxDrift);
    }

    private void SaveOverlayCardPng(string path, ArbitratorState st, string label, bool held, double pulse)
    {
        if (_overlay is null) return;
        _overlay.UpdateVisual(_arbitrator.AgentPosition.X, _arbitrator.AgentPosition.Y, st, label, held, pulse);
        _overlay.UpdateLayout();
        var root = (FrameworkElement)_overlay.Content;
        root.Measure(new Size(172, 76));
        root.Arrange(new Rect(0, 0, 172, 76));

        var rtb = new RenderTargetBitmap(215, 95, 120, 120, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 22, 34)), null, new Rect(0, 0, 172, 76));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, 172, 76));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static bool TryPrintWindowPng(long hwndRaw, string path)
    {
        var hwnd = new IntPtr(hwndRaw);
        if (!GetWindowRect(hwnd, out var rc)) return false;
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        if (w <= 0 || h <= 0) return false;
        IntPtr hdcWindow = GetWindowDC(hwnd);
        if (hdcWindow == IntPtr.Zero) return false;
        IntPtr hdcMem = IntPtr.Zero, hBitmap = IntPtr.Zero, hOld = IntPtr.Zero;
        try
        {
            hdcMem = CreateCompatibleDC(hdcWindow);
            hBitmap = CreateCompatibleBitmap(hdcWindow, w, h);
            hOld = SelectObject(hdcMem, hBitmap);
            if (!PrintWindow(hwnd, hdcMem, PW_RENDERFULLCONTENT)) return false;
            SelectObject(hdcMem, hOld); hOld = IntPtr.Zero;
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(source));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        }
        finally
        {
            if (hOld != IntPtr.Zero && hdcMem != IntPtr.Zero) SelectObject(hdcMem, hOld);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (hdcMem != IntPtr.Zero) DeleteDC(hdcMem);
            ReleaseDC(hwnd, hdcWindow);
        }
    }

    private async Task RunAutoVerifyAsync(string? targetStatusPath, string? outJsonPath, string? screenshotDir)
    {
        var report = new DualCursorReport
        {
            Mode = "auto-verify",
            OverlayExStyleHex = _overlay?.ExStyleHex ?? "0x00000000",
            RawInputRunning = _rawInput?.IsRunning ?? false,
            RawInputMouseRegistered = _rawInput?.MouseRegistered ?? false,
            RawInputKeyboardRegistered = _rawInput?.KeyboardRegistered ?? false,
            RawInputTouchpadRegistered = _rawInput?.TouchpadRegistered ?? false,
            RawInputError = _rawInput?.InitializationError,
            SupplementalMouseHookInstalled = _hook?.IsInstalled ?? false,
            SupplementalMouseHookError = _hook?.InitializationError
        };

        if (string.IsNullOrWhiteSpace(targetStatusPath) || !File.Exists(targetStatusPath))
        {
            report.Steps.Add(new DualCursorStepRecord("LoadTargetSnapshot", "AUTOMATED", false, new(0, 0), new(0, 0), new(0, 0), new(0, 0), 0, "NONE", "NONE", false, "MissingTarget", 0, null, null, null, null, "Target status file not found"));
            WriteReport(report, outJsonPath);
            return;
        }

        var t0 = ReadTargetSnapshot(targetStatusPath);
        if (t0 is null)
        {
            report.Steps.Add(new DualCursorStepRecord("LoadTargetSnapshot", "AUTOMATED", false, new(0, 0), new(0, 0), new(0, 0), new(0, 0), 0, "NONE", "NONE", false, "InvalidTarget", 0, null, null, null, null, "Could not parse target status JSON"));
            WriteReport(report, outJsonPath);
            return;
        }

        await Task.Delay(250);

        // 1-2. 60 Hz & 120 Hz trajectories
        _arbitrator.TryBeginAction(out long ep60, out var ct60);
        report.TrajectoryBenchmarks.Add(await MoveAgentSmoothAsync(t0.button_rect.Left - 30, t0.button_rect.Top - 20, t0.button_rect.CenterX, t0.button_rect.CenterY, 60, 450, "ORBIT", false, ct60));
        _arbitrator.CompleteAction(ep60);

        _arbitrator.TryBeginAction(out long ep120, out var ct120);
        report.TrajectoryBenchmarks.Add(await MoveAgentSmoothAsync(t0.button_rect.CenterX, t0.button_rect.CenterY, t0.toggle_rect.CenterX, t0.toggle_rect.CenterY, 120, 400, "ORBIT", false, ct120));
        _arbitrator.CompleteAction(ep120);

        // 3-6. Separate-process UIA actions with external postcondition check
        report.Steps.Add(await ExecuteUiaStepAsync(targetStatusPath, "UIA_InvokePattern_Button", t0, PointerActionKind.ClickInvoke, "ActionButton", t0.button_rect, null, 0, (b, a) => a.button_clicks > b.button_clicks));
        report.Steps.Add(await ExecuteUiaStepAsync(targetStatusPath, "UIA_TogglePattern_CheckBox", t0, PointerActionKind.Toggle, "ToggleCheck", t0.toggle_rect, null, 0, (b, a) => a.toggle_state != b.toggle_state));
        report.Steps.Add(await ExecuteUiaStepAsync(targetStatusPath, "UIA_ValuePattern_TextInput", t0, PointerActionKind.SetValue, "TargetInput", t0.text_rect, "ORBIT DualCursor UIA test payload", 0, (_, a) => a.text_value == "ORBIT DualCursor UIA test payload"));
        report.Steps.Add(await ExecuteUiaStepAsync(targetStatusPath, "UIA_ScrollPattern_ListBox", t0, PointerActionKind.Scroll, "ScrollList", t0.list_rect, null, 1.0, (b, a) => a.list_top_index > b.list_top_index));

        // 7. Negative test: Non-UIA custom Canvas must FAIL CLOSED to Guide Mode / Copy Card!
        var uNegBefore = GetUserCursor();
        _arbitrator.TryBeginAction(out long epNeg, out var ctNeg);
        await MoveAgentSmoothAsync(_arbitrator.AgentPosition.X, _arbitrator.AgentPosition.Y, t0.drag_source_rect.CenterX, t0.drag_source_rect.CenterY, 60, 220, "GUIDE MODE", false, ctNeg);
        var negReq = new AgentActionRequest("NegativeCanvas", PointerActionKind.UnsupportedCanvasAction, t0.drag_source_rect.CenterX, t0.drag_source_rect.CenterY, t0.hwnd, (uint)t0.pid, "CustomCanvasNoUia", null, 0, "POC_NO_PRODUCTION_AUTH");
        var negRes = await Task.Run(() => UiaTargetBackend.ExecuteAction(negReq, ctNeg, () => _arbitrator.CurrentEpoch == epNeg), ctNeg);
        _arbitrator.CompleteAction(epNeg);
        report.Steps.Add(new DualCursorStepRecord(
            "Negative_CustomCanvas_FailClosed_GuideMode", "AUTOMATED",
            !negRes.Delivered && !negRes.TargetResponded && negRes.PostconditionState == "GuideMode_UnsupportedTarget",
            uNegBefore, GetUserCursor(),
            new((int)t0.drag_source_rect.CenterX, (int)t0.drag_source_rect.CenterY),
            new((int)t0.drag_source_rect.CenterX, (int)t0.drag_source_rect.CenterY),
            ManhattanDrift(uNegBefore, GetUserCursor()),
            negRes.OriginTag, "NONE", false, negRes.PostconditionState,
            Math.Round(negRes.DurationMs, 3), null, null, null, null, negRes.Detail));

        // 8. Negative test: invalid / stale HWND fails closed with TargetMismatch
        var staleRes = UiaTargetBackend.ExecuteAction(
            new AgentActionRequest("StaleHwnd", PointerActionKind.ClickInvoke, 0, 0, 0x00DEAD, (uint)t0.pid, "ActionButton", null, 0, null),
            CancellationToken.None);
        report.Steps.Add(new DualCursorStepRecord(
            "Negative_StaleTarget_TargetMismatch", "AUTOMATED",
            !staleRes.Delivered && staleRes.PostconditionState == "TargetMismatch",
            uNegBefore, GetUserCursor(), new(0, 0), new(0, 0), 0,
            staleRes.OriginTag, "NONE", false, staleRes.PostconditionState,
            Math.Round(staleRes.DurationMs, 3), null, null, null, null, staleRes.Detail));

        // Save clean visual evidence renders
        if (!string.IsNullOrWhiteSpace(screenshotDir))
        {
            SaveOverlayCardPng(Path.Combine(screenshotDir, "agent_cursor_active.png"), ArbitratorState.AgentActive, "ORBIT", false, 0.75);
            SaveOverlayCardPng(Path.Combine(screenshotDir, "agent_cursor_guide.png"), ArbitratorState.Idle, "GUIDE MODE", false, 0.0);
            SaveOverlayCardPng(Path.Combine(screenshotDir, "agent_cursor_paused_takeover.png"), ArbitratorState.AgentPaused, "PAUSED · USER", false, 0.0);
            SaveOverlayCardPng(Path.Combine(screenshotDir, "agent_cursor_stopped.png"), ArbitratorState.Stopped, "STOPPED", false, 0.0);
            TryPrintWindowPng(t0.hwnd, Path.Combine(screenshotDir, "target_app_after_uia.png"));
        }

        // 9. Simulated rapid takeover + queued cancellation + epoch race (explicitly NOT physical hardware!)
        var uTake = GetUserCursor();
        _arbitrator.TryBeginAction(out long dragEp, out var dragCt);
        _arbitrator.SetAgentOwnedHeldFlag(true);
        for (int q = 0; q < 5; q++)
        {
            _arbitrator.EnqueueAction(new AgentActionRequest($"Queued_{q}", PointerActionKind.ClickInvoke, 0, 0, t0.hwnd, (uint)t0.pid, "ActionButton", null, 0, null));
        }

        var waitCancel = Task.Run(async () =>
        {
            try { await Task.Delay(4000, dragCt); return false; }
            catch (OperationCanceledException) { return true; }
        });

        await Task.Delay(40);
        long simEventQpc = Stopwatch.GetTimestamp();
        _arbitrator.NotifyUserInput("SIMULATED_INTERNAL_TEST", "Synthetic internal event (NOT physical hardware proof)", simEventQpc);
        bool cancelled = await waitCancel;
        bool staleDequeued = _arbitrator.TryDequeueForDispatch(dragEp, out _);
        var intr = _arbitrator.LastInterruption;

        report.Steps.Add(new DualCursorStepRecord(
            "Simulated_Takeover_QueueCancel_EpochRace", "SIMULATED_ARBITRATION",
            cancelled && !staleDequeued && _arbitrator.PendingQueueCount == 0 && !_arbitrator.HasAgentOwnedHeldFlag && _arbitrator.State == ArbitratorState.AgentPaused && intr is not null,
            uTake, GetUserCursor(), new((int)_arbitrator.AgentPosition.X, (int)_arbitrator.AgentPosition.Y), new((int)_arbitrator.AgentPosition.X, (int)_arbitrator.AgentPosition.Y),
            ManhattanDrift(uTake, GetUserCursor()),
            "AgentQueueAndEpoch", "SIMULATED_INTERNAL_TEST (NOT physical hardware)", cancelled, _arbitrator.State.ToString(),
            intr?.TotalTakeoverLatencyMs ?? 0,
            intr?.DetectionLatencyMs, intr?.TransitionLatencyMs, intr?.QueueCancelLatencyMs, intr?.TotalTakeoverLatencyMs,
            $"staleDequeued={staleDequeued}; releaseNote={intr?.ReleaseNote}"));

        // 10. No auto-resume after takeover
        await Task.Delay(250);
        bool blockedAuto = !_arbitrator.TryBeginAction(out _, out _);
        report.Steps.Add(new DualCursorStepRecord(
            "NoAutoResume_AfterTakeover", "AUTOMATED", blockedAuto && _arbitrator.State == ArbitratorState.AgentPaused,
            uTake, GetUserCursor(), new(0, 0), new(0, 0), 0, "ArbitratorPolicy", "NONE", blockedAuto, _arbitrator.State.ToString(), 250, null, null, null, null, "Blocked while AgentPaused"));

        // 11. Gaming Mode suspends & blocks resume until cleared
        _arbitrator.SetGamingModeSuspended(true);
        bool blockedWhileGaming = !_arbitrator.TryExplicitResume("try-while-gaming");
        _arbitrator.SetGamingModeSuspended(false);
        bool resumedAfterClear = _arbitrator.TryExplicitResume("explicit-after-gaming-clear");
        report.Steps.Add(new DualCursorStepRecord(
            "GamingMode_SuspendsAndRequiresExplicitResume", "AUTOMATED", blockedWhileGaming && resumedAfterClear && _arbitrator.State == ArbitratorState.Idle,
            uTake, GetUserCursor(), new(0, 0), new(0, 0), 0, "ArbitratorPolicy", "EXPLICIT_RESUME", blockedWhileGaming && resumedAfterClear, _arbitrator.State.ToString(), 0, null, null, null, null,
            $"blockedWhileGaming={blockedWhileGaming}, resumedAfterClear={resumedAfterClear}"));

        // 12. Emergency Stop clears flags & enters Stopped
        _arbitrator.TryBeginAction(out _, out _);
        _arbitrator.SetAgentOwnedHeldFlag(true);
        _arbitrator.RequestEmergencyStop("auto-verify-estop");
        bool estopOk = _arbitrator.State == ArbitratorState.Stopped && !_arbitrator.HasAgentOwnedHeldFlag;
        report.Steps.Add(new DualCursorStepRecord(
            "EmergencyStop_ReleasesFlagsAndStops", "AUTOMATED", estopOk,
            uTake, GetUserCursor(), new(0, 0), new(0, 0), 0, "EmergencyStop", "NONE", estopOk, _arbitrator.State.ToString(), 0, null, null, null, null, "Zero agent flags held; zero SendInput emitted"));

        report.RawMouseEventsObserved = _rawInput?.MouseEvents ?? 0;
        report.RawKeyboardEventsObserved = _rawInput?.KeyboardEvents ?? 0;
        report.RawTouchpadEventsObserved = _rawInput?.TouchpadEvents ?? 0;
        report.RawZeroDeviceHandleEvents = _rawInput?.ZeroDeviceHandleEvents ?? 0;
        report.RawDroppedPackets = _rawInput?.DroppedOrOversizedPackets ?? 0;
        report.HookUnflaggedEventsObserved = _hook?.UnflaggedEventsObserved ?? 0;
        report.HookInjectedEventsObserved = _hook?.InjectedFlagEventsObserved ?? 0;
        report.AllAutomatedPassed = report.Steps.All(s => s.Passed) && report.RawInputRunning;

        WriteReport(report, outJsonPath);
    }

    private async Task<DualCursorStepRecord> ExecuteUiaStepAsync(
        string targetStatusPath, string stepName, TargetSnapshotDto t0, PointerActionKind kind,
        string controlName, RectDto rect, string? valuePayload, double scrollDelta,
        Func<TargetSnapshotDto, TargetSnapshotDto, bool> verifyAfter)
    {
        var beforeSnap = ReadTargetSnapshot(targetStatusPath) ?? t0;
        var userBefore = GetUserCursor();
        var (axb, ayb) = _arbitrator.AgentPosition;
        var agentBefore = new PointXY((int)axb, (int)ayb);

        if (!_arbitrator.TryBeginAction(out long epoch, out var ct))
            return new DualCursorStepRecord(stepName, "AUTOMATED", false, userBefore, GetUserCursor(), agentBefore, agentBefore, 0, "UIA_Blocked", "NONE", false, "PausedOrStopped", 0, null, null, null, null, "Arbitrator refused start");

        await MoveAgentSmoothAsync(axb, ayb, rect.CenterX, rect.CenterY, 60, 260, "ORBIT", false, ct);
        var userDuring = GetUserCursor();

        var req = new AgentActionRequest(stepName, kind, rect.CenterX, rect.CenterY, t0.hwnd, (uint)t0.pid, controlName, valuePayload, scrollDelta, "POC_NO_PRODUCTION_AUTH");
        var res = await Task.Run(() => UiaTargetBackend.ExecuteAction(req, ct, () => _arbitrator.CurrentEpoch == epoch), ct);
        _overlay?.UpdateVisual(rect.CenterX, rect.CenterY, _arbitrator.State, "ORBIT", false, 1.0);
        await Task.Delay(220);
        _arbitrator.CompleteAction(epoch);

        var afterSnap = ReadTargetSnapshot(targetStatusPath);
        bool externalVerified = afterSnap is not null && verifyAfter(beforeSnap, afterSnap);
        bool passed = res.Delivered && res.TargetResponded && externalVerified;
        int drift = Math.Max(ManhattanDrift(userBefore, userDuring), ManhattanDrift(userBefore, GetUserCursor()));

        return new DualCursorStepRecord(
            stepName, "AUTOMATED", passed, userBefore, userDuring, agentBefore, new(rect.CenterX, rect.CenterY), drift,
            res.OriginTag, "NONE", externalVerified, externalVerified ? "ExternalTargetVerified" : "PostconditionMismatch",
            Math.Round(res.DurationMs, 3), null, null, null, null, $"{res.Detail}; externalVerified={externalVerified}");
    }

    private static void WriteReport(DualCursorReport report, string? outJsonPath)
    {
        if (string.IsNullOrWhiteSpace(outJsonPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(outJsonPath)!);
        File.WriteAllText(outJsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void ShowInteractiveControlPanel()
    {
        var panel = new Window
        {
            Title = "ORBIT Dual Cursor — Attended Physical Takeover Demo",
            Width = 520,
            Height = 320,
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 34)),
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };

        var status = new TextBlock
        {
            Text = $"RawInput active={_rawInput?.IsRunning} (Mouse={_rawInput?.MouseRegistered}, Kbd={_rawInput?.KeyboardRegistered}, PTP={_rawInput?.TouchpadRegistered}) · Hook active={_hook?.IsInstalled}\nClick 'Start Sweep' then move mouse, scroll, use touchpad, or press any key to record real takeover latency.",
            Foreground = Brushes.WhiteSmoke,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };

        var metricsText = new TextBlock
        {
            Text = "Samples: 0 | Last: —",
            Foreground = new SolidColorBrush(Color.FromRgb(125, 211, 252)),
            FontFamily = new FontFamily("Consolas"),
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        _arbitrator.StateChanged += (st, x, y, lbl) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _overlay?.UpdateVisual(x, y, st, lbl, _arbitrator.HasAgentOwnedHeldFlag, 0.0);
                if (st == ArbitratorState.AgentPaused)
                {
                    _arbitrator.MarkVisualPaused(Stopwatch.GetTimestamp());
                    var intr = _arbitrator.LastInterruption;
                    int cnt; lock (_sampleLock) cnt = _physicalSamples.Count;
                    metricsText.Text = $"State: {st} | Samples: {cnt}\nLast source: {intr?.SourceTag}\nTotal takeover: {intr?.TotalTakeoverLatencyMs} ms (detect={intr?.DetectionLatencyMs}, cancel={intr?.QueueCancelLatencyMs})";
                }
            });
        };

        var sweepBtn = new Button { Content = "Start Sweep (4s)", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        sweepBtn.Click += async (_, _) =>
        {
            if (!_arbitrator.TryBeginAction(out long ep, out var ct)) return;
            try
            {
                await MoveAgentSmoothAsync(260, 260, 980, 460, 60, 4000, "ORBIT", false, ct);
                _arbitrator.CompleteAction(ep);
                metricsText.Text = $"Sweep finished un-interrupted. State: {_arbitrator.State}";
            }
            catch (OperationCanceledException) { }
        };

        var resumeBtn = new Button { Content = "Explicit Resume", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        resumeBtn.Click += (_, _) => _arbitrator.TryExplicitResume("interactive-ui");

        var gamingBtn = new Button { Content = "Toggle Gaming Pause", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        gamingBtn.Click += (_, _) => _arbitrator.SetGamingModeSuspended(!_arbitrator.GamingModeSuspended);

        var saveBtn = new Button { Content = "Save Log JSON", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
        saveBtn.Click += (_, _) =>
        {
            List<PhysicalTakeoverSample> copy;
            lock (_sampleLock) copy = [.. _physicalSamples];
            string outPath = Path.Combine(AppContext.BaseDirectory, "physical_takeover_log.json");
            File.WriteAllText(outPath, JsonSerializer.Serialize(new
            {
                SavedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                RawMouseEvents = _rawInput?.MouseEvents ?? 0,
                RawKeyboardEvents = _rawInput?.KeyboardEvents ?? 0,
                RawTouchpadEvents = _rawInput?.TouchpadEvents ?? 0,
                RawZeroDeviceHandleEvents = _rawInput?.ZeroDeviceHandleEvents ?? 0,
                Samples = copy
            }, new JsonSerializerOptions { WriteIndented = true }));
            metricsText.Text = $"Saved {copy.Count} sample(s) to:\n{outPath}";
        };

        var stopBtn = new Button { Content = "Emergency Stop", Padding = new Thickness(12, 6, 12, 6) };
        stopBtn.Click += (_, _) => _arbitrator.RequestEmergencyStop("interactive-ui");

        var row = new WrapPanel();
        row.Children.Add(sweepBtn);
        row.Children.Add(resumeBtn);
        row.Children.Add(gamingBtn);
        row.Children.Add(saveBtn);
        row.Children.Add(stopBtn);

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(status);
        root.Children.Add(row);
        root.Children.Add(metricsText);
        panel.Content = root;
        panel.Closed += (_, _) => CleanupAndExit(0);
        panel.Show();
    }

    private void CleanupAndExit(int code)
    {
        _hook?.Dispose();
        _rawInput?.Dispose();
        _overlay?.Close();
        Shutdown(code);
    }
}
