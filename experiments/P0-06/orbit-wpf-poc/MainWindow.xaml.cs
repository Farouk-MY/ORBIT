using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Orbit.P006.Wpf;

public partial class MainWindow : Window
{
    private readonly LaunchOptions _options;
    private readonly RecordedEnvelopeVoiceSignal _voiceSignal;
    private readonly CapsuleMotionEngine _engine;
    private BackdropWindow? _backdropWindow;

    private bool _renderLoopAttached;
    private long _lastRenderQpc;
    private long _firstFrameQpc;
    private long _firstFrameUtcMs;
    private long _interactiveQpc;
    private long _interactiveUtcMs;
    private long _frameTickCount;
    private readonly List<double> _activeFrameIntervalsMs = new(2048);

    private bool _spaceHeld;
    private bool _isPointerInside;
    private bool _demoActive;
    private double _demoClockSec;
    private int _demoStage = -1;
    private CancellationTokenSource? _spaceReplyCts;
    private string _nativeBackdropStatus = "SimulatedFrost";

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    public MainWindow(LaunchOptions options)
    {
        _options = options;

        // Native DWM/WinComp Acrylic tests cannot combine with WPF layered AllowsTransparency=true in all drivers;
        // keep AllowsTransparency=true by default and record exact behavior on Windows 11 Build 26300.
        InitializeComponent();

        string envelopePath = RecordedEnvelopeVoiceSignal.ResolveDefaultEnvelopePath();
        _voiceSignal = new RecordedEnvelopeVoiceSignal(envelopePath);
        _engine = new CapsuleMotionEngine(_voiceSignal)
        {
            ReducedMotion = !SystemParameters.ClientAreaAnimation,
            ForceStaticRestPose = options.StaticRest
        };

        CapsuleSurface.Engine = _engine;
        CapsuleSurface.OmitSimulatedFrostFill = options.FrostMode != FrostRenderMode.Simulated;

        PositionTopCenter();

        SourceInitialized += OnSourceInitialized;
        ContentRendered += OnContentRendered;
    }

    private void PositionTopCenter()
    {
        Rect work = SystemParameters.WorkArea;
        Left = Math.Round(work.Left + (work.Width - Width) * 0.5);
        Top = Math.Round(work.Top + 8.0);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_options.Backdrop.HasValue)
        {
            _backdropWindow = new BackdropWindow(_options.Backdrop.Value, Left - 20, Top - 20, Width + 40, Height + 40);
            _backdropWindow.Show();
            Topmost = true;
        }

        if (_options.FrostMode != FrostRenderMode.Simulated)
        {
            _nativeBackdropStatus = NativeBackdropHelper.ApplyNativeBackdrop(this, _options.FrostMode);
        }
    }

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        if (_firstFrameQpc == 0)
        {
            _firstFrameQpc = Stopwatch.GetTimestamp();
            _firstFrameUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        CapsuleSurface.InvalidateVisual();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

        _interactiveQpc = Stopwatch.GetTimestamp();
        _interactiveUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        SyncInteractiveLayout();
        EnsureRenderLoopState();

        if (!string.IsNullOrWhiteSpace(_options.CaptureScreenshotsDir))
        {
            try
            {
                await RunScreenshotCaptureSuiteAsync(_options.CaptureScreenshotsDir);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(_options.CaptureScreenshotsDir, "wpf_capture_error.txt"), ex.ToString());
                Environment.ExitCode = 2;
            }
            Close();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.BenchOutputPath))
        {
            try
            {
                await RunAutomatedBenchmarkSuiteAsync(_options.BenchOutputPath);
            }
            catch (Exception ex)
            {
                string errPath = Path.ChangeExtension(_options.BenchOutputPath, ".error.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(errPath))!);
                File.WriteAllText(errPath, ex.ToString());
                Environment.ExitCode = 2;
            }
            Close();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.StressOutputPath))
        {
            try
            {
                await RunStressSuiteAsync(_options.StressOutputPath);
            }
            catch (Exception ex)
            {
                string errPath = Path.ChangeExtension(_options.StressOutputPath, ".error.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(errPath))!);
                File.WriteAllText(errPath, ex.ToString());
                Environment.ExitCode = 2;
            }
            Close();
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.BenchState))
        {
            ApplyBenchState(_options.BenchState);
        }

        if (_options.DemoMode)
        {
            StartDemoLoop();
        }

        if (_options.HoldSeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(_options.HoldSeconds));
            Close();
        }
    }

    private void EnsureRenderLoopState()
    {
        int targetFps = _demoActive ? 60 : _engine.GetTargetFps();
        if (targetFps > 0 && !_renderLoopAttached)
        {
            _lastRenderQpc = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnCompositionTargetRendering;
            _renderLoopAttached = true;
        }
        else if (targetFps == 0 && _renderLoopAttached)
        {
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
            _renderLoopAttached = false;
            // Draw final settled rest frame once before going completely idle (0 ticks/s)
            CapsuleSurface.InvalidateVisual();
        }
    }

    private void OnCompositionTargetRendering(object? sender, EventArgs e)
    {
        int targetFps = _demoActive ? 60 : _engine.GetTargetFps();
        if (targetFps == 0)
        {
            EnsureRenderLoopState();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dtSec = (now - _lastRenderQpc) / (double)Stopwatch.Frequency;
        // VSync-aware cap: 12.5 ms threshold passes every 60 Hz VSync (~16.67 ms +/- jitter) while halving 120/144 Hz panels to <= 60 fps;
        // 27.5 ms threshold halves 60 Hz VSync to 30 fps for calm Idle and mock Gaming Mode.
        double minInterval = targetFps <= 30 ? 0.0275 : 0.0125;
        if (dtSec < minInterval)
        {
            return;
        }

        _lastRenderQpc = now;
        _frameTickCount++;
        if (targetFps == 60 && dtSec < 0.250)
        {
            _activeFrameIntervalsMs.Add(dtSec * 1000.0);
        }

        if (_demoActive)
        {
            AdvanceDemoClock(dtSec);
        }

        _engine.Step(dtSec);
        SyncInteractiveLayout();
        CapsuleSurface.InvalidateVisual();
        EnsureRenderLoopState();
    }

    private void SyncInteractiveLayout()
    {
        bool collapsed = _engine.IsCollapsed;
        Visibility nonOrbVis = collapsed ? Visibility.Collapsed : Visibility.Visible;
        HouseBtn.Visibility = nonOrbVis;
        MicSwitchBtn.Visibility = nonOrbVis;
        GamingSwitchBtn.Visibility = nonOrbVis;

        double secLeftBase = collapsed ? (CapsuleCanvasElement.MarginX + CapsuleCanvasElement.OrbCenterX - 30.0) : 168.0;
        Canvas.SetLeft(SettingsBtn, secLeftBase);
        Canvas.SetLeft(CollapseBtn, secLeftBase + 20.0);
        Canvas.SetLeft(HideBtn, secLeftBase + 40.0);
    }

    private void ApplyBenchState(string stateName)
    {
        switch (stateName)
        {
            case "static-rest":
                _engine.ForceStaticRestPose = true;
                _engine.ResetToExactRestPose();
                break;
            case "calm-idle":
            case "expanded":
                _engine.ForceStaticRestPose = false;
                _engine.SetCollapsed(false);
                _engine.SetState(CapsuleVisualState.Idle, instant: true);
                break;
            case "hidden":
                _engine.CompleteHideImmediate();
                Hide();
                break;
            case "listening":
                _engine.SetState(CapsuleVisualState.Listening, instant: true);
                break;
            case "thinking":
                _engine.SetState(CapsuleVisualState.Thinking, instant: true);
                break;
            case "speaking":
                _engine.SetState(CapsuleVisualState.Speaking, instant: true);
                break;
            case "executing":
                _engine.SetState(CapsuleVisualState.Executing, instant: true);
                break;
            case "gaming":
                if (!_engine.GamingSwitchOn) _engine.ToggleGamingSwitch();
                _engine.SetState(CapsuleVisualState.Speaking, instant: true);
                break;
        }
        SyncInteractiveLayout();
        CapsuleSurface.InvalidateVisual();
        EnsureRenderLoopState();
    }

    private async Task RunStressSuiteAsync(string outputJsonPath)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memBefore = Process.GetCurrentProcess().PrivateMemorySize64;

        // 20 show/hide cycles
        for (int i = 0; i < 20; i++)
        {
            _engine.CompleteHideImmediate();
            EnsureRenderLoopState();
            Hide();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(15);

            Show();
            _engine.BeginShow();
            _engine.Step(0.260);
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(15);
        }

        // 20 collapse/expand cycles
        for (int i = 0; i < 20; i++)
        {
            _engine.SetCollapsed(true);
            _engine.Step(0.280);
            SyncInteractiveLayout();
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(15);

            _engine.SetCollapsed(false);
            _engine.Step(0.280);
            SyncInteractiveLayout();
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(15);
        }

        // 10 state transitions across all mock states
        CapsuleVisualState[] seq =
        [
            CapsuleVisualState.Listening, CapsuleVisualState.Thinking,
            CapsuleVisualState.Speaking, CapsuleVisualState.Error,
            CapsuleVisualState.Idle, CapsuleVisualState.Listening,
            CapsuleVisualState.Speaking, CapsuleVisualState.Paused,
            CapsuleVisualState.Thinking, CapsuleVisualState.Idle
        ];
        foreach (CapsuleVisualState st in seq)
        {
            _engine.SetState(st);
            EnsureRenderLoopState();
            await Task.Delay(90);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memAfter = Process.GetCurrentProcess().PrivateMemorySize64;
        double growthPct = memBefore > 0 ? ((memAfter - memBefore) * 100.0 / memBefore) : 0.0;

        var report = new
        {
            candidate = "wpf-net10",
            executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            show_hide_cycles = 20,
            collapse_expand_cycles = 20,
            state_transitions = 10,
            window_visible_at_end = IsVisible,
            is_collapsed_at_end = _engine.IsCollapsed,
            private_bytes_before = memBefore,
            private_bytes_after = memAfter,
            growth_percent = Math.Round(growthPct, 2),
            crashed = false
        };

        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
        await File.WriteAllTextAsync(fullOut, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private void StartDemoLoop()
    {
        _demoActive = true;
        _demoClockSec = 0.0;
        _demoStage = -1;
        _engine.SetState(CapsuleVisualState.Idle, instant: true);
        EnsureRenderLoopState();
    }

    private void AdvanceDemoClock(double dtSec)
    {
        // Demo loop showcasing Idle + all 4 owner-provided reference orb states (18.5 s total)
        _demoClockSec = (_demoClockSec + dtSec) % 18.5;
        int stage = _demoClockSec switch
        {
            < 2.5 => 0,
            < 7.0 => 1,
            < 10.0 => 2,
            < 13.5 => 3,
            _ => 4
        };

        if (stage != _demoStage)
        {
            _demoStage = stage;
            switch (stage)
            {
                case 0: _engine.SetState(CapsuleVisualState.Idle); break;
                case 1: _engine.SetState(CapsuleVisualState.Listening); break;
                case 2: _engine.SetState(CapsuleVisualState.Thinking); break;
                case 3: _engine.SetState(CapsuleVisualState.Executing); break;
                case 4: _engine.SetState(CapsuleVisualState.Speaking); break;
            }
        }
    }

    // =========================================================================
    // AUTOMATED BENCHMARK SUITE (--bench <jsonPath>)
    // =========================================================================
    private async Task RunAutomatedBenchmarkSuiteAsync(string outputJsonPath)
    {
        double qpcToMs = 1000.0 / Stopwatch.Frequency;
        double startToFirstFrameMs = (_firstFrameQpc - App.ProcessEntryQpc) * qpcToMs;
        double startToInteractiveMs = (_interactiveQpc - App.ProcessEntryQpc) * qpcToMs;

        // 1. Deterministic motion parity table at fixed timestamps (Section 9.8: must match Tauri within +-0.5 px)
        var paritySnapshots = new List<object>();
        (CapsuleVisualState state, double simDurationSec)[] parityCases =
        [
            (CapsuleVisualState.Idle, 0.0),
            (CapsuleVisualState.Idle, 1.0),
            (CapsuleVisualState.Listening, 0.5),
            (CapsuleVisualState.Listening, 2.5),
            (CapsuleVisualState.Thinking, 0.6),
            (CapsuleVisualState.Speaking, 1.5),
            (CapsuleVisualState.Speaking, 4.0),
            (CapsuleVisualState.Executing, 1.0),
            (CapsuleVisualState.Error, 0.4)
        ];

        foreach ((CapsuleVisualState st, double dur) in parityCases)
        {
            var probe = new CapsuleMotionEngine(_voiceSignal);
            probe.SetState(st, instant: true);
            const double fixedDt = 1.0 / 60.0;
            int steps = (int)Math.Round(dur / fixedDt);
            for (int s = 0; s < steps; s++)
            {
                probe.Step(fixedDt);
            }
            if (steps == 0 && st != CapsuleVisualState.Idle)
            {
                probe.Step(0.0);
            }
            paritySnapshots.Add(new
            {
                state = st.ToString(),
                t_sec = Math.Round(dur, 4),
                bars = probe.BarHeights.Select(b => Math.Round(b, 3)).ToArray(),
                orb_scale = Math.Round(probe.OrbScale, 4),
                wave_v0_mid_end = new[]
                {
                    Math.Round(probe.WavePoints[0].V, 4),
                    Math.Round(probe.WavePoints[5].V, 4),
                    Math.Round(probe.WavePoints[10].V, 4)
                }
            });
        }

        // 2. Show & Hide latency (35 iterations)
        var hideLatenciesMs = new List<double>(35);
        var showLatenciesMs = new List<double>(35);
        long ticksWhileHidden = 0;

        for (int i = 0; i < 35; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            _engine.CompleteHideImmediate();
            EnsureRenderLoopState();
            Hide();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            long t1 = Stopwatch.GetTimestamp();
            hideLatenciesMs.Add(Math.Round((t1 - t0) * qpcToMs, 3));

            if (i == 0)
            {
                long beforeTicks = _frameTickCount;
                await Task.Delay(120);
                ticksWhileHidden = _frameTickCount - beforeTicks;
            }
            else
            {
                await Task.Delay(15);
            }

            long s0 = Stopwatch.GetTimestamp();
            Show();
            _engine.BeginShow();
            _engine.Step(0.260);
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            long s1 = Stopwatch.GetTimestamp();
            showLatenciesMs.Add(Math.Round((s1 - s0) * qpcToMs, 3));
            await Task.Delay(15);
        }

        // 3. Collapse & Expand latency (35 iterations)
        var collapseLatenciesMs = new List<double>(35);
        var expandLatenciesMs = new List<double>(35);
        for (int i = 0; i < 35; i++)
        {
            long c0 = Stopwatch.GetTimestamp();
            _engine.SetCollapsed(true);
            _engine.Step(0.280);
            SyncInteractiveLayout();
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            long c1 = Stopwatch.GetTimestamp();
            collapseLatenciesMs.Add(Math.Round((c1 - c0) * qpcToMs, 3));

            long e0 = Stopwatch.GetTimestamp();
            _engine.SetCollapsed(false);
            _engine.Step(0.280);
            SyncInteractiveLayout();
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            long e1 = Stopwatch.GetTimestamp();
            expandLatenciesMs.Add(Math.Round((e1 - e0) * qpcToMs, 3));
        }

        // 4. Active 60 fps cadence sampling across Listening / Thinking / Speaking (1.8 s)
        _activeFrameIntervalsMs.Clear();
        _engine.SetState(CapsuleVisualState.Listening);
        EnsureRenderLoopState();
        await Task.Delay(700);
        _engine.SetState(CapsuleVisualState.Thinking);
        await Task.Delay(500);
        _engine.SetState(CapsuleVisualState.Speaking);
        await Task.Delay(700);

        // 5. Verify Static Idle (>15 s) zero-tick quiescence (advance in 100 ms steps due to dt clamp)
        _engine.ResetToExactRestPose();
        for (int s = 0; s < 155; s++)
        {
            _engine.Step(0.100);
        }
        EnsureRenderLoopState();
        long ticksBeforeStaticCheck = _frameTickCount;
        await Task.Delay(250);
        long ticksDuringStaticRest = _frameTickCount - ticksBeforeStaticCheck;

        double[] sortedDt = _activeFrameIntervalsMs.OrderBy(x => x).ToArray();
        var payload = new
        {
            candidate = "wpf-net10",
            executed_at_utc = DateTimeOffset.UtcNow.ToString("O"),
            process_entry_utc_ms = App.ProcessEntryUtcMs,
            first_frame_utc_ms = _firstFrameUtcMs,
            interactive_utc_ms = _interactiveUtcMs,
            internal_start_to_first_frame_ms = Math.Round(startToFirstFrameMs, 3),
            internal_start_to_interactive_ms = Math.Round(startToInteractiveMs, 3),
            frost_mode = _options.FrostMode.ToString(),
            native_backdrop_status = _nativeBackdropStatus,
            zero_tick_verification = new
            {
                ticks_while_hidden_120ms = ticksWhileHidden,
                ticks_during_static_rest_250ms = ticksDuringStaticRest,
                render_loop_attached_at_static_rest = _renderLoopAttached
            },
            latencies_ms = new
            {
                show = Summarize(showLatenciesMs),
                hide = Summarize(hideLatenciesMs),
                collapse = Summarize(collapseLatenciesMs),
                expand = Summarize(expandLatenciesMs)
            },
            active_frame_intervals_ms = Summarize(sortedDt),
            motion_parity_snapshots = paritySnapshots
        };

        string fullOut = Path.GetFullPath(outputJsonPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOut)!);
        await File.WriteAllTextAsync(fullOut, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static object Summarize(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return new { count = 0, min = 0.0, p50 = 0.0, p95 = 0.0, max = 0.0 };
        }
        double[] s = values.OrderBy(v => v).ToArray();
        double p50 = s[(int)Math.Floor((s.Length - 1) * 0.50)];
        double p95 = s[(int)Math.Floor((s.Length - 1) * 0.95)];
        return new
        {
            count = s.Length,
            min = Math.Round(s[0], 3),
            p50 = Math.Round(p50, 3),
            p95 = Math.Round(p95, 3),
            max = Math.Round(s[^1], 3),
            raw = s
        };
    }

    // =========================================================================
    // DETERMINISTIC SCREENSHOT & FRAME-STRIP CAPTURE (--capture-screenshots)
    // =========================================================================
    private async Task RunScreenshotCaptureSuiteAsync(string outDir)
    {
        Directory.CreateDirectory(outDir);
        CompositionTarget.Rendering -= OnCompositionTargetRendering;
        _renderLoopAttached = false;

        // If native frost mode is requested, capture OS screen crop over checker backdrop
        if (_options.FrostMode != FrostRenderMode.Simulated)
        {
            if (_backdropWindow is not null)
            {
                _backdropWindow.Topmost = true;
            }
            Topmost = false;
            Topmost = true;
            _engine.ResetToExactRestPose();
            CapsuleSurface.ForceOrbRefresh();
            CapsuleSurface.InvalidateVisual();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(260);
            SaveScreenCropToPng(Path.Combine(outDir, $"frost_{_options.FrostMode.ToString().ToLowerInvariant()}.png"));
            return;
        }

        async Task RenderAndSaveAsync(string fileName, BackdropKind backdropKind, Action configure, bool includeFocusRing = false)
        {
            _backdropWindow?.Close();
            _backdropWindow = new BackdropWindow(backdropKind, Left - 20, Top - 20, Width + 40, Height + 40);
            _backdropWindow.Show();
            Topmost = true;

            _engine.ResetToExactRestPose();
            _engine.SetCollapsed(false);
            _engine.Step(0.300);
            _engine.SetSecondaryRevealed(false);
            _engine.Step(0.200);
            _engine.ResetToExactRestPose();

            configure();
            SyncInteractiveLayout();
            CapsuleSurface.ForceOrbRefresh();
            CapsuleSurface.InvalidateVisual();

            if (includeFocusRing)
            {
                Activate();
                HouseBtn.Focus();
                Keyboard.Focus(HouseBtn);
            }
            else
            {
                Keyboard.ClearFocus();
            }

            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(80);
            SaveCompositedCapsuleCropToPng(Path.Combine(outDir, fileName), backdropKind, includeFocusRing);
        }

        // 1. Core parity states (Section 13)
        await RenderAndSaveAsync("01_idle_rest.png", BackdropKind.Aurora, () => { });
        await RenderAndSaveAsync("02_hover_focus.png", BackdropKind.Aurora, () =>
        {
            _engine.SetSecondaryRevealed(true);
            _engine.SetHouseScaleTarget(1.06);
            for (int i = 0; i < 12; i++) _engine.Step(1.0 / 60.0);
        }, includeFocusRing: true);
        await RenderAndSaveAsync("03_expanded.png", BackdropKind.Aurora, () => { });
        await RenderAndSaveAsync("04_collapsed.png", BackdropKind.Aurora, () =>
        {
            _engine.SetCollapsed(true);
            for (int i = 0; i < 20; i++) _engine.Step(1.0 / 60.0);
        });
        await RenderAndSaveAsync("05_listening.png", BackdropKind.Aurora, () =>
        {
            _engine.SetState(CapsuleVisualState.Listening, instant: true);
            for (int i = 0; i < 75; i++) _engine.Step(1.0 / 60.0); // t = 1.25 s active syllable
        });
        await RenderAndSaveAsync("06_thinking.png", BackdropKind.Aurora, () =>
        {
            _engine.SetState(CapsuleVisualState.Thinking, instant: true);
            for (int i = 0; i < 42; i++) _engine.Step(1.0 / 60.0);
        });
        await RenderAndSaveAsync("07_speaking.png", BackdropKind.Aurora, () =>
        {
            _engine.SetState(CapsuleVisualState.Speaking, instant: true);
            for (int i = 0; i < 90; i++) _engine.Step(1.0 / 60.0);
        });
        await RenderAndSaveAsync("08_executing.png", BackdropKind.Aurora, () =>
        {
            _engine.SetState(CapsuleVisualState.Executing, instant: true);
            for (int i = 0; i < 60; i++) _engine.Step(1.0 / 60.0);
        });
        await RenderAndSaveAsync("09_error_paused.png", BackdropKind.Aurora, () =>
        {
            _engine.SetState(CapsuleVisualState.Paused, instant: true);
            _engine.Step(0.05);
        });
        await RenderAndSaveAsync("10_transparency_checker.png", BackdropKind.Checker, () => { });

        // 2. Fixed-timestamp motion frame strips (4 frames each for Listening, Thinking, Executing, Speaking)
        (string prefix, CapsuleVisualState st, int[] stepsAt60Hz)[] strips =
        [
            ("strip_listening", CapsuleVisualState.Listening, [30, 54, 75, 102]),
            ("strip_thinking",  CapsuleVisualState.Thinking,  [18, 36, 54, 72]),
            ("strip_executing", CapsuleVisualState.Executing, [20, 45, 70, 95]),
            ("strip_speaking",  CapsuleVisualState.Speaking,  [36, 66, 90, 120])
        ];

        foreach ((string prefix, CapsuleVisualState st, int[] frameSteps) in strips)
        {
            for (int f = 0; f < frameSteps.Length; f++)
            {
                int targetSteps = frameSteps[f];
                await RenderAndSaveAsync($"{prefix}_f{f + 1}.png", BackdropKind.Aurora, () =>
                {
                    _engine.SetState(st, instant: true);
                    for (int s = 0; s < targetSteps; s++) _engine.Step(1.0 / 60.0);
                });
            }
        }
    }

    private void SaveCompositedCapsuleCropToPng(string outPath, BackdropKind backdropKind, bool drawFocusRing)
    {
        // Render full 300 x 120 compact window frame (verifies zero clipping of shadow, border, and hover controls)
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        const double cropX = 0.0;
        const double cropY = 0.0;
        const double cropW = CapsuleCanvasElement.WindowW;
        const double cropH = CapsuleCanvasElement.WindowH;

        int pxW = (int)Math.Round(cropW * dpi.DpiScaleX);
        int pxH = (int)Math.Round(cropH * dpi.DpiScaleY);
        var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);

        double bgW = Width + 40.0;
        double bgH = Height + 40.0;
        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-cropX, -cropY));
            if (_backdropWindow?.Content is UIElement bgEl)
            {
                bgEl.Measure(new Size(bgW, bgH));
                bgEl.Arrange(new Rect(0, 0, bgW, bgH));
                bgEl.UpdateLayout();
                var bgBrush = new VisualBrush(bgEl)
                {
                    Viewbox = new Rect(0, 0, bgW, bgH),
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.None
                };
                dc.DrawRectangle(bgBrush, null, new Rect(-20, -20, bgW, bgH));
            }
            var capBrush = new VisualBrush(CapsuleSurface)
            {
                Viewbox = new Rect(0, 0, Width, Height),
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.None
            };
            dc.DrawRectangle(capBrush, null, new Rect(0, 0, Width, Height));

            if (drawFocusRing)
            {
                var focusPen = new Pen(new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC)), 1.8);
                dc.DrawRoundedRectangle(null, focusPen, new Rect(34.3, 37.8, 34.0, 34.0), 9.0, 9.0);
            }
            dc.Pop();
        }
        rtb.Render(dv);

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using FileStream fs = File.Create(outPath);
        enc.Save(fs);

        // Also save exact 260x80 capsule-only crop for 01_idle_rest.png
        if (Path.GetFileName(outPath) == "01_idle_rest.png" && backdropKind == BackdropKind.Aurora)
        {
            int exactW = (int)Math.Round(CapsuleCanvasElement.CapsuleW * dpi.DpiScaleX);
            int exactH = (int)Math.Round(CapsuleCanvasElement.CapsuleH * dpi.DpiScaleY);
            var rtbExact = new RenderTargetBitmap(exactW, exactH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            var dvExact = new DrawingVisual();
            using (DrawingContext dc = dvExact.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(-CapsuleCanvasElement.MarginX, -CapsuleCanvasElement.MarginY));
                if (_backdropWindow?.Content is UIElement bgEl)
                {
                    var bgBrush = new VisualBrush(bgEl)
                    {
                        Viewbox = new Rect(0, 0, bgW, bgH),
                        ViewboxUnits = BrushMappingMode.Absolute,
                        Stretch = Stretch.None
                    };
                    dc.DrawRectangle(bgBrush, null, new Rect(-20, -20, bgW, bgH));
                }
                var capBrushExact = new VisualBrush(CapsuleSurface)
                {
                    Viewbox = new Rect(0, 0, Width, Height),
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Stretch = Stretch.None
                };
                dc.DrawRectangle(capBrushExact, null, new Rect(0, 0, Width, Height));
                dc.Pop();
            }
            rtbExact.Render(dvExact);
            var encExact = new PngBitmapEncoder();
            encExact.Frames.Add(BitmapFrame.Create(rtbExact));
            using FileStream fsExact = File.Create(Path.Combine(Path.GetDirectoryName(outPath)!, "01_idle_rest_exact220x68.png"));
            encExact.Save(fsExact);
        }
    }

    private void SaveScreenCropToPng(string outPath)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int sx = (int)Math.Round(Left * dpi.DpiScaleX);
        int sy = (int)Math.Round(Top * dpi.DpiScaleY);
        int sw = (int)Math.Round(CapsuleCanvasElement.WindowW * dpi.DpiScaleX);
        int sh = (int)Math.Round(CapsuleCanvasElement.WindowH * dpi.DpiScaleY);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = CreateCompatibleBitmap(screenDc, sw, sh);
        IntPtr oldObj = SelectObject(memDc, hBitmap);
        try
        {
            const int SRCCOPY = 0x00CC0020;
            BitBlt(memDc, 0, 0, sw, sh, screenDc, sx, sy, SRCCOPY);
            SelectObject(memDc, oldObj);

            BitmapSource src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using FileStream fs = File.Create(outPath);
            enc.Save(fs);
        }
        finally
        {
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // =========================================================================
    // INTERACTIVE HANDLERS (Local Mock UI State Only)
    // =========================================================================
    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _isPointerInside = true;
        _engine.SetSecondaryRevealed(true);
        EnsureRenderLoopState();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isPointerInside = false;
        if (!IsKeyboardFocusWithinSecondary())
        {
            _engine.SetSecondaryRevealed(false);
            EnsureRenderLoopState();
        }
    }

    private bool IsKeyboardFocusWithinSecondary() =>
        SettingsBtn.IsKeyboardFocused || CollapseBtn.IsKeyboardFocused || HideBtn.IsKeyboardFocused;

    private void SecondaryControl_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _engine.SetSecondaryRevealed(true);
        EnsureRenderLoopState();
    }

    private void SecondaryControl_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_isPointerInside && !IsKeyboardFocusWithinSecondary())
        {
            _engine.SetSecondaryRevealed(false);
            EnsureRenderLoopState();
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void HouseBtn_MouseEnter(object sender, MouseEventArgs e)
    {
        _engine.SetHouseScaleTarget(1.06);
        EnsureRenderLoopState();
    }

    private void HouseBtn_MouseLeave(object sender, MouseEventArgs e)
    {
        _engine.SetHouseScaleTarget(1.0);
        EnsureRenderLoopState();
    }

    private void HouseBtn_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _engine.SetHouseScaleTarget(0.94);
        EnsureRenderLoopState();
    }

    private void HouseBtn_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _engine.SetHouseScaleTarget(HouseBtn.IsMouseOver ? 1.06 : 1.0);
        EnsureRenderLoopState();
    }

    private void HouseBtn_Click(object sender, RoutedEventArgs e)
    {
        MockPopoverText.Text = "Mock Mission Control · Local only";
        MockPopover.Visibility = MockPopover.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OrbBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsCollapsed)
        {
            _engine.SetCollapsed(false);
            EnsureRenderLoopState();
        }
    }

    private void MicSwitchBtn_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _engine.SetSwitchPressed(upper: true, pressed: true);
        EnsureRenderLoopState();
    }

    private void MicSwitchBtn_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _engine.SetSwitchPressed(upper: true, pressed: false);
        EnsureRenderLoopState();
    }

    private void MicSwitchBtn_Click(object sender, RoutedEventArgs e)
    {
        _engine.ToggleMicSwitch();
        MicSwitchBtn.IsChecked = _engine.MicSwitchOn;
        EnsureRenderLoopState();
    }

    private void GamingSwitchBtn_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _engine.SetSwitchPressed(upper: false, pressed: true);
        EnsureRenderLoopState();
    }

    private void GamingSwitchBtn_PreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        _engine.SetSwitchPressed(upper: false, pressed: false);
        EnsureRenderLoopState();
    }

    private void GamingSwitchBtn_Click(object sender, RoutedEventArgs e)
    {
        _engine.ToggleGamingSwitch();
        GamingSwitchBtn.IsChecked = _engine.GamingSwitchOn;
        EnsureRenderLoopState();
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        MockPopoverText.Text = $"{_engine.CurrentState} · Mic={(_engine.MicSwitchOn ? "ON" : "OFF")} · Game={(_engine.GamingSwitchOn ? "ON" : "OFF")}";
        MockPopover.Visibility = MockPopover.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void CollapseBtn_Click(object sender, RoutedEventArgs e)
    {
        MockPopover.Visibility = Visibility.Collapsed;
        _engine.SetCollapsed(!_engine.IsCollapsed);
        EnsureRenderLoopState();
    }

    private async void HideBtn_Click(object sender, RoutedEventArgs e)
    {
        MockPopover.Visibility = Visibility.Collapsed;
        _engine.BeginHide();
        EnsureRenderLoopState();
        await Task.Delay(190);
        _engine.CompleteHideImmediate();
        EnsureRenderLoopState();
        Hide();

        // Section 8: With no tray in scope, manual hide restores itself after 2 seconds
        await Task.Delay(2000);
        if (!IsLoaded) return;
        Show();
        _engine.BeginShow();
        EnsureRenderLoopState();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // WCAG 2.2 keyboard alternative to pointer drag: Alt + Arrows / Alt + Home
        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            Key sysKey = e.Key == Key.System ? e.SystemKey : e.Key;
            switch (sysKey)
            {
                case Key.Left:  Left -= 16; e.Handled = true; return;
                case Key.Right: Left += 16; e.Handled = true; return;
                case Key.Up:    Top -= 16;  e.Handled = true; return;
                case Key.Down:  Top += 16;  e.Handled = true; return;
                case Key.Home:  PositionTopCenter(); e.Handled = true; return;
            }
        }

        switch (e.Key)
        {
            case Key.D1:
            case Key.NumPad1:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Idle);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D2:
            case Key.NumPad2:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Listening);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D3:
            case Key.NumPad3:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Thinking);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D4:
            case Key.NumPad4:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Speaking);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D5:
            case Key.NumPad5:
                StopDemoAndReplyTimers();
                bool paused = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                _engine.SetState(paused ? CapsuleVisualState.Paused : CapsuleVisualState.Error);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D6:
            case Key.NumPad6:
            case Key.E:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Executing);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.S:
                StopDemoAndReplyTimers();
                _engine.SetState(CapsuleVisualState.Speaking);
                EnsureRenderLoopState();
                e.Handled = true;
                break;

            case Key.D:
                StopDemoAndReplyTimers();
                StartDemoLoop();
                e.Handled = true;
                break;

            case Key.Space when !IsSwitchFocused():
                if (!_spaceHeld)
                {
                    _spaceHeld = true;
                    StopDemoAndReplyTimers();
                    _engine.SetState(CapsuleVisualState.Listening);
                    EnsureRenderLoopState();
                }
                e.Handled = true;
                break;

            case Key.Escape:
                if (MockPopover.Visibility == Visibility.Visible)
                {
                    MockPopover.Visibility = Visibility.Collapsed;
                }
                else
                {
                    Close();
                }
                e.Handled = true;
                break;
        }
    }

    private async void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && _spaceHeld)
        {
            _spaceHeld = false;
            e.Handled = true;
            _spaceReplyCts?.Cancel();
            var cts = new CancellationTokenSource();
            _spaceReplyCts = cts;

            // Section 9.6: Release Space -> Thinking for 2 s, then ORBIT replies
            _engine.SetState(CapsuleVisualState.Thinking);
            EnsureRenderLoopState();
            try
            {
                await Task.Delay(2000, cts.Token);
                _engine.SetState(CapsuleVisualState.Speaking);
                EnsureRenderLoopState();
                await Task.Delay(5000, cts.Token);
                _engine.SetState(CapsuleVisualState.Idle);
                EnsureRenderLoopState();
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private bool IsSwitchFocused() =>
        MicSwitchBtn.IsKeyboardFocused || GamingSwitchBtn.IsKeyboardFocused ||
        HouseBtn.IsKeyboardFocused || SettingsBtn.IsKeyboardFocused ||
        CollapseBtn.IsKeyboardFocused || HideBtn.IsKeyboardFocused;

    private void StopDemoAndReplyTimers()
    {
        _demoActive = false;
        _spaceReplyCts?.Cancel();
        _spaceReplyCts = null;
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        StopDemoAndReplyTimers();
        if (_renderLoopAttached)
        {
            CompositionTarget.Rendering -= OnCompositionTargetRendering;
            _renderLoopAttached = false;
        }
        _backdropWindow?.Close();
        _backdropWindow = null;
        Application.Current?.Shutdown(Environment.ExitCode);
    }
}
