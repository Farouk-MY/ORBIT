namespace Orbit.P006.Wpf;

public enum CapsuleVisualState
{
    Idle = 1,
    Listening = 2,
    Thinking = 3,
    Speaking = 4,
    Executing = 5,
    Error = 6,
    Paused = 7
}

public readonly record struct RippleRingState(double AgeSec, bool Inward);

/// <summary>
/// Deterministic time-based motion engine implementing UI_DESIGN_SPEC.md / P0-06 Section 9.
/// Every formula, constant, easing curve, and power-gating threshold is mirrored 1:1 in TypeScript.
/// </summary>
public sealed class CapsuleMotionEngine
{
    public static readonly double[] RestBarHeights = [3.3, 8.1, 16.1, 22.4, 9.0, 18.0, 9.0];
    public static readonly double[] BarCentersX = [113.7, 118.6, 123.6, 128.6, 133.5, 138.5, 143.3];

    public static readonly (double U, double V)[] RestWaveAnchors =
    [
        (-0.96, -0.08),
        (-0.58, -0.26),
        (-0.30, -0.28),
        (-0.17, -0.05),
        (-0.01,  0.19),
        ( 0.11,  0.22),
        ( 0.25,  0.09),
        ( 0.42, -0.12),
        ( 0.59, -0.15),
        ( 0.87, -0.11),
        ( 0.99, -0.08)
    ];

    private readonly IVoiceSignal _signal;
    private readonly SmoothedVoiceState _smoothed = new();
    private readonly List<RippleRingState> _ripples = new(4);

    public CapsuleVisualState CurrentState { get; private set; } = CapsuleVisualState.Idle;
    public CapsuleVisualState PreviousState { get; private set; } = CapsuleVisualState.Idle;

    public double StateTimeSec { get; private set; }
    public double TotalTimeSec { get; private set; }
    public double TimeSinceInteractionSec { get; private set; }
    public bool IsHidden { get; private set; }
    public bool ReducedMotion { get; set; }
    public bool ForceStaticRestPose { get; set; }

    public bool MicSwitchOn { get; private set; } = true;      // Rest pose: ON (right)
    public bool GamingSwitchOn { get; private set; } = false;  // Rest pose: OFF (left)
    public bool IsCollapsed { get; private set; } = false;
    public bool IsSecondaryRevealed { get; private set; } = false;

    // Animated progress scalars (0..1)
    public double MicKnobPos { get; private set; } = 1.0;
    public double GamingKnobPos { get; private set; } = 0.0;
    public double CollapseMorph { get; private set; } = 0.0;   // 0 = expanded 360x110, 1 = collapsed 76x76
    public double SecondaryReveal { get; private set; } = 0.0; // 0 = hidden, 1 = visible
    public double VisibilityProgress { get; private set; } = 1.0; // 1 = shown, 0 = hidden
    public double HouseScale { get; private set; } = 1.0;
    public double MicPressScale { get; private set; } = 1.0;
    public double GamingPressScale { get; private set; } = 1.0;

    // Transition trackers
    private double _stateBlendElapsed = 0.300;
    private bool _isWakeTransition;
    private double _wakeElapsed = 1.0;
    private double _errorShakeElapsed = 1.0;
    private double _prevSmoothedLevel;
    private double _timeSinceLastRipple = 1.0;

    private double _micAnimStart = 1.0, _micAnimTarget = 1.0, _micAnimElapsed = 1.0;
    private double _gamAnimStart = 0.0, _gamAnimTarget = 0.0, _gamAnimElapsed = 1.0;
    private double _collapseStart = 0.0, _collapseTarget = 0.0, _collapseElapsed = 1.0;
    private double _visStart = 1.0, _visTarget = 1.0, _visElapsed = 1.0;
    private bool _visShowing = true;
    private double _houseTargetScale = 1.0;

    // Output snapshot updated on every Step()
    public readonly double[] BarHeights = new double[7];
    public readonly (double U, double V)[] WavePoints = new (double U, double V)[11];
    public double OrbScale { get; private set; } = 1.0;
    public double OrbColorPhaseTurns { get; private set; }
    public double RingHighlightTurns { get; private set; }
    public double RingHighlightOpacity { get; private set; }
    public double ExecutingRingTurns { get; private set; }
    public double ExecutingRingOpacity { get; private set; }
    public double SmoothedLevel { get; private set; }
    public double StateBlend { get; private set; } = 1.0;
    public double Desaturation { get; private set; }
    public double GlowOpacity { get; private set; }
    public int GlowKind { get; private set; } // 0=none, 1=listening-cyan, 2=thinking-violet, 3=speaking-emerald-cyan, 4=executing-amber, 5=error-amber
    public double WakeSweepProgress { get; private set; } = -1.0; // 0..1 during 900ms sweep
    public double ShakeOffsetX { get; private set; }
    public double ShowOffsetY { get; private set; }
    public double ShowScale { get; private set; } = 1.0;
    public double ShowOpacity { get; private set; } = 1.0;
    public IReadOnlyList<RippleRingState> Ripples => _ripples;

    public CapsuleMotionEngine(IVoiceSignal signal)
    {
        _signal = signal;
        ResetToExactRestPose();
    }

    public void ResetToExactRestPose()
    {
        CurrentState = CapsuleVisualState.Idle;
        PreviousState = CapsuleVisualState.Idle;
        StateTimeSec = 0.0;
        TotalTimeSec = 0.0;
        TimeSinceInteractionSec = 0.0;
        _stateBlendElapsed = 0.300;
        StateBlend = 1.0;
        _isWakeTransition = false;
        _wakeElapsed = 1.0;
        _errorShakeElapsed = 1.0;
        _smoothed.Reset();
        SmoothedLevel = 0.0;
        _ripples.Clear();
        _prevSmoothedLevel = 0.0;
        _timeSinceLastRipple = 1.0;

        for (int i = 0; i < 7; i++)
        {
            BarHeights[i] = RestBarHeights[i];
        }
        for (int k = 0; k < RestWaveAnchors.Length; k++)
        {
            WavePoints[k] = RestWaveAnchors[k];
        }

        OrbScale = 1.0;
        OrbColorPhaseTurns = 0.0;
        RingHighlightTurns = 0.0;
        RingHighlightOpacity = 0.0;
        ExecutingRingTurns = 0.0;
        ExecutingRingOpacity = 0.0;
        Desaturation = 0.0;
        GlowOpacity = 0.0;
        GlowKind = 0;
        WakeSweepProgress = -1.0;
        ShakeOffsetX = 0.0;
        ShowOffsetY = 0.0;
        ShowScale = 1.0;
        ShowOpacity = 1.0;
    }

    public void NotifyInteraction()
    {
        TimeSinceInteractionSec = 0.0;
    }

    public void SetState(CapsuleVisualState next, bool instant = false)
    {
        NotifyInteraction();
        if (instant)
        {
            PreviousState = next;
            CurrentState = next;
            StateTimeSec = 0.0;
            _stateBlendElapsed = 0.300;
            StateBlend = 1.0;
            _isWakeTransition = false;
            _errorShakeElapsed = 1.0;
            ExecutingRingOpacity = next == CapsuleVisualState.Executing ? 1.0 : 0.0;
            return;
        }

        if (CurrentState == next && _stateBlendElapsed >= 0.300)
        {
            if (next == CapsuleVisualState.Error)
            {
                _errorShakeElapsed = 0.0;
            }
            return;
        }

        bool wake = CurrentState == CapsuleVisualState.Idle && next == CapsuleVisualState.Listening;
        PreviousState = CurrentState;
        CurrentState = next;
        StateTimeSec = 0.0;
        _stateBlendElapsed = 0.0;
        StateBlend = 0.0;

        if (wake)
        {
            _isWakeTransition = true;
            _wakeElapsed = 0.0;
        }

        if (next == CapsuleVisualState.Error)
        {
            _errorShakeElapsed = 0.0;
        }
    }

    public void ToggleMicSwitch()
    {
        NotifyInteraction();
        MicSwitchOn = !MicSwitchOn;
        _micAnimStart = MicKnobPos;
        _micAnimTarget = MicSwitchOn ? 1.0 : 0.0;
        _micAnimElapsed = 0.0;
    }

    public void ToggleGamingSwitch()
    {
        NotifyInteraction();
        GamingSwitchOn = !GamingSwitchOn;
        _gamAnimStart = GamingKnobPos;
        _gamAnimTarget = GamingSwitchOn ? 1.0 : 0.0;
        _gamAnimElapsed = 0.0;
        if (GamingSwitchOn)
        {
            _ripples.Clear();
        }
    }

    public void SetCollapsed(bool collapsed)
    {
        NotifyInteraction();
        if (IsCollapsed == collapsed) return;
        IsCollapsed = collapsed;
        _collapseStart = CollapseMorph;
        _collapseTarget = collapsed ? 1.0 : 0.0;
        _collapseElapsed = 0.0;
    }

    public void SetSecondaryRevealed(bool revealed)
    {
        if (IsSecondaryRevealed == revealed) return;
        IsSecondaryRevealed = revealed;
        if (revealed) NotifyInteraction();
    }

    public void SetHouseScaleTarget(double scale)
    {
        _houseTargetScale = scale;
        NotifyInteraction();
    }

    public void SetSwitchPressed(bool upper, bool pressed)
    {
        if (upper) MicPressScale = pressed ? 0.95 : 1.0;
        else GamingPressScale = pressed ? 0.95 : 1.0;
    }

    public void BeginShow()
    {
        NotifyInteraction();
        IsHidden = false;
        _visShowing = true;
        _visStart = VisibilityProgress;
        _visTarget = 1.0;
        _visElapsed = 0.0;
    }

    public void BeginHide()
    {
        NotifyInteraction();
        _visShowing = false;
        _visStart = VisibilityProgress;
        _visTarget = 0.0;
        _visElapsed = 0.0;
    }

    public void CompleteHideImmediate()
    {
        IsHidden = true;
        VisibilityProgress = 0.0;
        _visTarget = 0.0;
        _visElapsed = 1.0;
        ShowOpacity = 0.0;
    }

    public bool HasActiveMicroTransition =>
        _stateBlendElapsed < 0.300 ||
        (_isWakeTransition && _wakeElapsed < 0.900) ||
        _errorShakeElapsed < 0.300 ||
        _micAnimElapsed < 0.220 ||
        _gamAnimElapsed < 0.220 ||
        _collapseElapsed < 0.280 ||
        (_visElapsed < (_visShowing ? 0.260 : 0.180)) ||
        Math.Abs(SecondaryReveal - (IsSecondaryRevealed ? 1.0 : 0.0)) > 0.004 ||
        Math.Abs(HouseScale - _houseTargetScale) > 0.004;

    /// <summary>
    /// Section 9.7 power gating:
    /// - Hidden or ForceStaticRestPose -> 0 fps (zero ticks)
    /// - Idle >= 15 s with no active micro-transitions -> 0 fps (static rest pose)
    /// - ReducedMotion with no active micro-transitions -> 0 fps
    /// - GamingModeOn (active state) -> 30 fps
    /// - Calm Idle (< 15 s) with no micro-transitions -> 30 fps
    /// - Listening / Thinking / Speaking / micro-transitions -> 60 fps
    /// </summary>
    public int GetTargetFps()
    {
        if (IsHidden || ForceStaticRestPose)
        {
            return 0;
        }

        if (HasActiveMicroTransition)
        {
            return 60;
        }

        if (ReducedMotion)
        {
            return 0;
        }

        if (CurrentState is CapsuleVisualState.Error or CapsuleVisualState.Paused)
        {
            return 0;
        }

        if (CurrentState == CapsuleVisualState.Idle)
        {
            return TimeSinceInteractionSec >= 15.0 ? 0 : 30;
        }

        if (GamingSwitchOn)
        {
            return 30;
        }

        return 60;
    }

    public void Step(double dtSeconds)
    {
        if (IsHidden) return;
        double dt = Math.Clamp(dtSeconds, 0.0, 0.100);

        if (ForceStaticRestPose)
        {
            ResetToExactRestPose();
            return;
        }

        TotalTimeSec += dt;
        StateTimeSec += dt;
        if (CurrentState == CapsuleVisualState.Idle && !HasActiveMicroTransition)
        {
            TimeSinceInteractionSec += dt;
        }

        // Smoothly settle back into exact UI.webp rest pose between 14.5s and 15.0s of idle
        double idleQuiesceFactor = CurrentState == CapsuleVisualState.Idle
            ? 1.0 - SmoothStep(14.4, 15.0, TimeSinceInteractionSec)
            : 1.0;

        // 1. Voice envelope sampling & smoothing
        VoiceTrackKind track = CurrentState switch
        {
            CapsuleVisualState.Listening => VoiceTrackKind.User,
            CapsuleVisualState.Speaking => VoiceTrackKind.Orbit,
            _ => VoiceTrackKind.None
        };
        VoiceSample rawSample = track == VoiceTrackKind.None
            ? VoiceSample.Zero
            : _signal.Sample(track, StateTimeSec);
        _smoothed.Step(rawSample, dt);
        double level = _smoothed.Level;
        SmoothedLevel = level;

        // 2. Micro-transitions
        _stateBlendElapsed = Math.Min(0.300, _stateBlendElapsed + dt);
        double blend = SmoothStep(0.0, 0.300, _stateBlendElapsed);
        StateBlend = blend;

        if (_isWakeTransition)
        {
            _wakeElapsed += dt;
            if (_wakeElapsed >= 0.900)
            {
                _isWakeTransition = false;
            }
        }

        if (_errorShakeElapsed < 0.300)
        {
            _errorShakeElapsed += dt;
            double p = Math.Clamp(_errorShakeElapsed / 0.300, 0.0, 1.0);
            ShakeOffsetX = ReducedMotion ? 0.0 : 1.85 * Math.Sin(2.0 * Math.PI * 3.0 * p) * (1.0 - p);
        }
        else
        {
            ShakeOffsetX = 0.0;
        }

        // Switches (220 ms cubic-bezier(0.34, 1.56, 0.64, 1))
        if (_micAnimElapsed < 0.220)
        {
            _micAnimElapsed = Math.Min(0.220, _micAnimElapsed + dt);
            double e = ReducedMotion ? 1.0 : CubicBezier(0.34, 1.56, 0.64, 1.0, _micAnimElapsed / 0.220);
            MicKnobPos = Lerp(_micAnimStart, _micAnimTarget, e);
        }
        else MicKnobPos = _micAnimTarget;

        if (_gamAnimElapsed < 0.220)
        {
            _gamAnimElapsed = Math.Min(0.220, _gamAnimElapsed + dt);
            double e = ReducedMotion ? 1.0 : CubicBezier(0.34, 1.56, 0.64, 1.0, _gamAnimElapsed / 0.220);
            GamingKnobPos = Lerp(_gamAnimStart, _gamAnimTarget, e);
        }
        else GamingKnobPos = _gamAnimTarget;

        // Collapse / Expand (280 ms cubic-bezier(0.22, 1, 0.36, 1))
        if (_collapseElapsed < 0.280)
        {
            _collapseElapsed = Math.Min(0.280, _collapseElapsed + dt);
            double e = ReducedMotion ? 1.0 : CubicBezier(0.22, 1.0, 0.36, 1.0, _collapseElapsed / 0.280);
            CollapseMorph = Lerp(_collapseStart, _collapseTarget, e);
        }
        else CollapseMorph = _collapseTarget;

        // Show (260 ms) / Hide (180 ms)
        double visDur = _visShowing ? 0.260 : 0.180;
        if (_visElapsed < visDur)
        {
            _visElapsed = Math.Min(visDur, _visElapsed + dt);
            double u = _visElapsed / visDur;
            double e = ReducedMotion
                ? 1.0
                : (_visShowing ? CubicBezier(0.22, 1.0, 0.36, 1.0, u) : CubicBezier(0.4, 0.0, 1.0, 1.0, u));
            VisibilityProgress = Lerp(_visStart, _visTarget, e);
            if (!_visShowing && _visElapsed >= visDur)
            {
                IsHidden = true;
            }
        }
        else VisibilityProgress = _visTarget;

        ShowOpacity = Math.Clamp(VisibilityProgress, 0.0, 1.0);
        ShowOffsetY = ReducedMotion ? 0.0 : -7.2 * (1.0 - VisibilityProgress);
        ShowScale = ReducedMotion ? 1.0 : (0.92 + 0.08 * VisibilityProgress);

        // Secondary bar 150 ms & House 120 ms
        double secTarget = IsSecondaryRevealed ? 1.0 : 0.0;
        SecondaryReveal = MoveTowards(SecondaryReveal, secTarget, dt / 0.150);
        HouseScale = MoveTowards(HouseScale, _houseTargetScale, dt / 0.120);

        // 3. Seven-bar waveform heights (Section 9.3)
        for (int i = 0; i < 7; i++)
        {
            if (ReducedMotion)
            {
                BarHeights[i] = CurrentState is CapsuleVisualState.Error or CapsuleVisualState.Paused
                    ? 1.9
                    : RestBarHeights[i];
                continue;
            }

            double targetH = ComputeStateBarHeight(CurrentState, i, TotalTimeSec, level, _smoothed.GetBand(i), idleQuiesceFactor);
            double prevH = blend < 1.0
                ? ComputeStateBarHeight(PreviousState, i, TotalTimeSec, level, _smoothed.GetBand(i), idleQuiesceFactor)
                : targetH;
            double h = Lerp(prevH, targetH, blend);

            // Wake stagger: 30 ms outward from center bar i = 3
            if (_isWakeTransition && _wakeElapsed < 0.350)
            {
                double delay = 0.030 * Math.Abs(i - 3);
                double barWakeP = SmoothStep(delay, delay + 0.160, _wakeElapsed);
                h = Lerp(RestBarHeights[i], h, barWakeP);
            }

            BarHeights[i] = Math.Clamp(h, 1.9, 32.1);
        }

        // 4. Living orb wave & glow (Section 9.4)
        (double curA, double curF, double curScale, double curDesat, int curGlowKind, double curGlowAlpha) =
            ComputeOrbParams(CurrentState, TotalTimeSec, level, idleQuiesceFactor);

        if (blend < 1.0)
        {
            (double prevA, double prevF, double prevScale, double prevDesat, _, double prevGlowAlpha) =
                ComputeOrbParams(PreviousState, TotalTimeSec, level, idleQuiesceFactor);
            curA = Lerp(prevA, curA, blend);
            curF = Lerp(prevF, curF, blend);
            curScale = Lerp(prevScale, curScale, blend);
            curDesat = Lerp(prevDesat, curDesat, blend);
            curGlowAlpha = Lerp(prevGlowAlpha, curGlowAlpha, blend);
        }

        if (_isWakeTransition && _wakeElapsed < 0.350 && !ReducedMotion)
        {
            double popP = _wakeElapsed / 0.350;
            curScale *= 1.0 + 0.10 * Math.Sin(Math.PI * popP);
        }

        WakeSweepProgress = (_isWakeTransition && _wakeElapsed < 0.900 && !ReducedMotion)
            ? (_wakeElapsed / 0.900)
            : -1.0;

        bool suppressOrbMotion = ReducedMotion || GamingSwitchOn;
        if (suppressOrbMotion)
        {
            curA = 0.0;
            curScale = 1.0;
        }

        OrbScale = curScale;
        Desaturation = curDesat;
        GlowKind = curGlowKind;
        GlowOpacity = suppressOrbMotion && GamingSwitchOn ? 0.0 : curGlowAlpha;

        // Color phase drift: 1 turn / 12s in Idle, 1 turn / 2.5s in Thinking
        if (!suppressOrbMotion)
        {
            double phaseSpeed = CurrentState switch
            {
                CapsuleVisualState.Thinking => 1.0 / 2.5,
                CapsuleVisualState.Idle => (1.0 / 12.0) * idleQuiesceFactor,
                CapsuleVisualState.Listening => 1.0 / 9.0,
                CapsuleVisualState.Speaking => 1.0 / 7.5,
                _ => 0.0
            };
            OrbColorPhaseTurns = (OrbColorPhaseTurns + dt * phaseSpeed) % 1.0;
            if (CurrentState == CapsuleVisualState.Idle && idleQuiesceFactor <= 0.001)
            {
                OrbColorPhaseTurns = 0.0;
            }

            if (CurrentState == CapsuleVisualState.Thinking)
            {
                RingHighlightTurns = (RingHighlightTurns + dt / 1.8) % 1.0;
                RingHighlightOpacity = blend;
            }
            else
            {
                RingHighlightOpacity = MoveTowards(RingHighlightOpacity, 0.0, dt / 0.250);
            }

            if (CurrentState == CapsuleVisualState.Executing)
            {
                ExecutingRingTurns = (ExecutingRingTurns + dt / 8.0) % 1.0;
                ExecutingRingOpacity = blend;
            }
            else
            {
                ExecutingRingOpacity = MoveTowards(ExecutingRingOpacity, 0.0, dt / 0.250);
            }
        }
        else
        {
            OrbColorPhaseTurns = 0.0;
            RingHighlightOpacity = 0.0;
            ExecutingRingOpacity = CurrentState == CapsuleVisualState.Executing ? 1.0 : 0.0;
        }

        for (int k = 0; k < RestWaveAnchors.Length; k++)
        {
            (double u, double v) = RestWaveAnchors[k];
            double disp = curA > 0.0
                ? curA * Math.Sin(2.0 * Math.PI * curF * TotalTimeSec + 4.0 * u) * (1.0 - u * u)
                : 0.0;
            WavePoints[k] = (u, Math.Clamp(v + disp, -0.92, 0.92));
        }

        // 5. Ripple rings (Section 9.4)
        _timeSinceLastRipple += dt;
        for (int r = _ripples.Count - 1; r >= 0; r--)
        {
            double nextAge = _ripples[r].AgeSec + dt;
            if (nextAge >= 0.600)
            {
                _ripples.RemoveAt(r);
            }
            else
            {
                _ripples[r] = _ripples[r] with { AgeSec = nextAge };
            }
        }

        if (!suppressOrbMotion &&
            CurrentState is CapsuleVisualState.Listening or CapsuleVisualState.Speaking &&
            _prevSmoothedLevel <= 0.60 && level > 0.60 &&
            _timeSinceLastRipple >= 0.220 &&
            _ripples.Count < 3)
        {
            _ripples.Add(new RippleRingState(0.0, Inward: CurrentState == CapsuleVisualState.Listening));
            _timeSinceLastRipple = 0.0;
        }
        _prevSmoothedLevel = level;
    }

    public static double ComputeStateBarHeight(
        CapsuleVisualState state,
        int i,
        double t,
        double level,
        double bandI,
        double idleQuiesceFactor = 1.0)
    {
        double hi = RestBarHeights[i];
        return state switch
        {
            CapsuleVisualState.Idle =>
                hi * (1.0 + 0.08 * idleQuiesceFactor * Math.Sin(2.0 * Math.PI * t / 4.0 - 0.6 * i)),
            CapsuleVisualState.Listening =>
                0.35 * hi + 27.2 * level * bandI * (0.75 + 0.25 * Math.Sin(2.0 * Math.PI * 2.2 * t + 0.9 * i)),
            CapsuleVisualState.Thinking =>
                3.1 + 11.1 * Math.Max(0.0, Math.Sin(2.0 * Math.PI * t / 1.4 - 0.7 * i)),
            CapsuleVisualState.Speaking =>
                0.35 * hi + 27.2 * level * (0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 1.6 * t - 0.9 * i)),
            CapsuleVisualState.Executing =>
                4.5 + 11.5 * Math.Pow(0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 1.25 * t - 0.55 * i), 1.6),
            CapsuleVisualState.Error or CapsuleVisualState.Paused =>
                1.9,
            _ => hi
        };
    }

    private static (double A, double F, double Scale, double Desat, int GlowKind, double GlowAlpha) ComputeOrbParams(
        CapsuleVisualState state,
        double t,
        double level,
        double idleQuiesceFactor)
    {
        return state switch
        {
            CapsuleVisualState.Idle => (
                0.03 * idleQuiesceFactor,
                0.15,
                1.0 + 0.006 * idleQuiesceFactor * (1.0 - Math.Cos(2.0 * Math.PI * t / 4.0)),
                0.0,
                0,
                0.0),
            CapsuleVisualState.Listening => (
                0.03 + 0.12 * level,
                1.40,
                1.0 + 0.032 * level + 0.012 * Math.Sin(2.0 * Math.PI * 0.85 * t),
                0.0,
                1,
                0.34 + 0.48 * level),
            CapsuleVisualState.Thinking => (
                0.06,
                0.85,
                1.0 + 0.014 * Math.Sin(2.0 * Math.PI * 0.55 * t),
                0.0,
                2,
                0.48),
            CapsuleVisualState.Speaking => (
                0.04 + 0.16 * level,
                1.80,
                1.0 + 0.055 * level,
                0.0,
                3,
                0.30 + 0.52 * level),
            CapsuleVisualState.Executing => (
                0.05,
                1.10,
                1.0 + 0.018 * Math.Sin(2.0 * Math.PI * 0.75 * t),
                0.0,
                4,
                0.52 + 0.14 * Math.Sin(2.0 * Math.PI * 1.2 * t)),
            CapsuleVisualState.Error or CapsuleVisualState.Paused => (
                0.0,
                0.0,
                1.0,
                0.65,
                5,
                0.42),
            _ => (0.0, 0.0, 1.0, 0.0, 0, 0.0)
        };
    }

    public static double CubicBezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;

        double cx = 3.0 * x1;
        double bx = 3.0 * (x2 - x1) - cx;
        double ax = 1.0 - cx - bx;

        double cy = 3.0 * y1;
        double by = 3.0 * (y2 - y1) - cy;
        double ay = 1.0 - cy - by;

        double t = x;
        for (int i = 0; i < 6; i++)
        {
            double sampleX = ((ax * t + bx) * t + cx) * t - x;
            if (Math.Abs(sampleX) < 1e-6) break;
            double derivX = (3.0 * ax * t + 2.0 * bx) * t + cx;
            if (Math.Abs(derivX) < 1e-6) break;
            t = Math.Clamp(t - sampleX / derivX, 0.0, 1.0);
        }

        return ((ay * t + by) * t + cy) * t;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static double MoveTowards(double current, double target, double maxDelta)
    {
        if (Math.Abs(target - current) <= maxDelta) return target;
        return current + Math.Sign(target - current) * maxDelta;
    }
}
