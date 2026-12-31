using System.Diagnostics;

namespace Orbit.DualCursor.Poc;

public enum ArbitratorState
{
    Idle,
    AgentActive,
    UserTakeover,
    AgentPaused,
    Stopping,
    Stopped,
    Faulted
}

public enum PointerActionKind
{
    MoveTo,
    ClickInvoke,
    Toggle,
    SetValue,
    Scroll,
    UnsupportedCanvasAction,
    ReleaseAllAgentOwnedFlags
}

public sealed record AgentActionRequest(
    string ActionId,
    PointerActionKind Kind,
    double TargetX,
    double TargetY,
    long ExpectedTargetHwnd,
    uint ExpectedTargetPid,
    string? ElementAutomationId,
    string? ValuePayload,
    double ScrollDelta,
    string? CapabilityTokenId);

public sealed record AgentActionResult(
    string ActionId,
    bool Delivered,
    bool TargetResponded,
    bool InFlightAtInterruption,
    string OriginTag,
    string PostconditionState,
    string? Detail,
    double DurationMs);

public sealed record InterruptionTelemetry(
    string Reason,
    string SourceTag,
    string ConfidenceNote,
    long EventQpc,
    long DetectedQpc,
    long StateTransitionQpc,
    long EpochUpdatedQpc,
    long QueueCancelledQpc,
    long SchedulerStoppedQpc,
    long VisualPausedQpc,
    bool WasAgentOwnedFlagHeld,
    string ReleaseNote,
    double DetectionLatencyMs,
    double TransitionLatencyMs,
    double QueueCancelLatencyMs,
    double TotalTakeoverLatencyMs);

public interface IInputArbitrator
{
    ArbitratorState State { get; }
    (double X, double Y) AgentPosition { get; }
    bool GamingModeSuspended { get; }
    bool HasAgentOwnedHeldFlag { get; }
    long CurrentEpoch { get; }
    int PendingQueueCount { get; }
    InterruptionTelemetry? LastInterruption { get; }

    event Action<ArbitratorState, double, double, string>? StateChanged;

    void SetAgentPosition(double x, double y, string label);
    void SetAgentOwnedHeldFlag(bool held);
    void EnqueueAction(AgentActionRequest req);
    bool TryDequeueForDispatch(long expectedEpoch, out AgentActionRequest? req);
    bool TryBeginAction(out long epoch, out CancellationToken token);
    void CompleteAction(long epoch);
    void NotifyUserInput(string sourceTag, string confidenceNote, long eventQpc);
    void MarkVisualPaused(long visualPausedQpc);
    void SetGamingModeSuspended(bool active);
    void Pause(string reason);
    bool TryExplicitResume(string reason);
    void RequestEmergencyStop(string reason);
    void ResetFromStopped();
}

/// <summary>
/// Thread-safe input arbitrator enforcing absolute user priority, epoch-gated dispatch,
/// Gaming Mode suspension, NO synthetic SendInput releases, and NO automatic resume.
/// </summary>
public sealed class InputArbitrator : IInputArbitrator
{
    private readonly object _gate = new();
    private readonly Queue<AgentActionRequest> _queue = new();
    private CancellationTokenSource _actionCts = new();
    private ArbitratorState _state = ArbitratorState.Idle;
    private double _agentX = 300;
    private double _agentY = 220;
    private bool _gamingModeSuspended;
    private bool _agentOwnedHeldFlag;
    private long _epoch;
    private string _label = "ORBIT";
    private InterruptionTelemetry? _lastInterruption;

    public event Action<ArbitratorState, double, double, string>? StateChanged;

    public ArbitratorState State { get { lock (_gate) return _state; } }
    public (double X, double Y) AgentPosition { get { lock (_gate) return (_agentX, _agentY); } }
    public bool GamingModeSuspended { get { lock (_gate) return _gamingModeSuspended; } }
    public bool HasAgentOwnedHeldFlag { get { lock (_gate) return _agentOwnedHeldFlag; } }
    public long CurrentEpoch { get { lock (_gate) return _epoch; } }
    public int PendingQueueCount { get { lock (_gate) return _queue.Count; } }
    public InterruptionTelemetry? LastInterruption { get { lock (_gate) return _lastInterruption; } }

    public void SetAgentPosition(double x, double y, string label)
    {
        ArbitratorState st;
        lock (_gate)
        {
            _agentX = x;
            _agentY = y;
            _label = label;
            st = _state;
        }
        StateChanged?.Invoke(st, x, y, label);
    }

    public void SetAgentOwnedHeldFlag(bool held)
    {
        ArbitratorState st;
        double x, y;
        string lbl;
        lock (_gate)
        {
            _agentOwnedHeldFlag = held;
            st = _state;
            x = _agentX;
            y = _agentY;
            lbl = held ? "ORBIT · DRAG" : "ORBIT";
            _label = lbl;
        }
        StateChanged?.Invoke(st, x, y, lbl);
    }

    public void EnqueueAction(AgentActionRequest req)
    {
        lock (_gate)
        {
            if (_state is ArbitratorState.UserTakeover or ArbitratorState.AgentPaused or ArbitratorState.Stopping or ArbitratorState.Stopped or ArbitratorState.Faulted || _gamingModeSuspended)
                return;
            _queue.Enqueue(req);
        }
    }

    public bool TryDequeueForDispatch(long expectedEpoch, out AgentActionRequest? req)
    {
        lock (_gate)
        {
            if (_epoch != expectedEpoch || _gamingModeSuspended || _state != ArbitratorState.AgentActive || _queue.Count == 0)
            {
                req = null;
                return false;
            }
            req = _queue.Dequeue();
            return true;
        }
    }

    public bool TryBeginAction(out long epoch, out CancellationToken token)
    {
        lock (_gate)
        {
            if (_gamingModeSuspended || _state is ArbitratorState.UserTakeover or ArbitratorState.AgentPaused or ArbitratorState.Stopping or ArbitratorState.Stopped or ArbitratorState.Faulted)
            {
                epoch = _epoch;
                token = CancellationToken.None;
                return false;
            }
            if (_actionCts.IsCancellationRequested)
            {
                _actionCts.Dispose();
                _actionCts = new CancellationTokenSource();
            }
            _epoch++;
            _state = ArbitratorState.AgentActive;
            epoch = _epoch;
            token = _actionCts.Token;
        }
        RaiseChanged();
        return true;
    }

    public void CompleteAction(long epoch)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_epoch == epoch && _state == ArbitratorState.AgentActive)
            {
                _state = ArbitratorState.Idle;
                _label = "ORBIT";
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public void NotifyUserInput(string sourceTag, string confidenceNote, long eventQpc)
    {
        long detectedQpc = Stopwatch.GetTimestamp();
        CancellationTokenSource? toCancel;
        bool wasHeld;
        long stateTransitionQpc;
        long epochUpdatedQpc;
        long queueCancelledQpc;

        lock (_gate)
        {
            bool hasPendingWork = _state == ArbitratorState.AgentActive || _agentOwnedHeldFlag || _queue.Count > 0;
            if (!hasPendingWork) return;

            wasHeld = _agentOwnedHeldFlag;
            // Approach F uses zero synthetic SendInput button releases against the user's real mouse.
            _agentOwnedHeldFlag = false;

            _state = ArbitratorState.UserTakeover;
            stateTransitionQpc = Stopwatch.GetTimestamp();

            _epoch++;
            epochUpdatedQpc = Stopwatch.GetTimestamp();

            _queue.Clear();
            queueCancelledQpc = Stopwatch.GetTimestamp();

            _label = "PAUSED · USER";
            toCancel = _actionCts;
        }

        try { toCancel?.Cancel(); } catch (ObjectDisposedException) { }
        long schedulerStoppedQpc = Stopwatch.GetTimestamp();

        double freqMs = Stopwatch.Frequency / 1000.0;
        var telemetry = new InterruptionTelemetry(
            Reason: "INTERRUPTED_BY_USER",
            SourceTag: sourceTag,
            ConfidenceNote: confidenceNote,
            EventQpc: eventQpc,
            DetectedQpc: detectedQpc,
            StateTransitionQpc: stateTransitionQpc,
            EpochUpdatedQpc: epochUpdatedQpc,
            QueueCancelledQpc: queueCancelledQpc,
            SchedulerStoppedQpc: schedulerStoppedQpc,
            VisualPausedQpc: schedulerStoppedQpc,
            WasAgentOwnedFlagHeld: wasHeld,
            ReleaseNote: wasHeld
                ? "Logical agent-owned drag flag cleared (zero synthetic SendInput emitted)"
                : "No hardware or agent-owned input held; no release necessary",
            DetectionLatencyMs: Math.Round((detectedQpc - eventQpc) / freqMs, 4),
            TransitionLatencyMs: Math.Round((stateTransitionQpc - eventQpc) / freqMs, 4),
            QueueCancelLatencyMs: Math.Round((queueCancelledQpc - eventQpc) / freqMs, 4),
            TotalTakeoverLatencyMs: Math.Round((schedulerStoppedQpc - eventQpc) / freqMs, 4));

        lock (_gate)
        {
            _lastInterruption = telemetry;
            if (_state == ArbitratorState.UserTakeover)
            {
                _state = ArbitratorState.AgentPaused;
            }
        }

        RaiseChanged();
    }

    public void MarkVisualPaused(long visualPausedQpc)
    {
        lock (_gate)
        {
            if (_lastInterruption is not null)
            {
                _lastInterruption = _lastInterruption with { VisualPausedQpc = visualPausedQpc };
            }
        }
    }

    public void SetGamingModeSuspended(bool active)
    {
        CancellationTokenSource? toCancel = null;
        lock (_gate)
        {
            _gamingModeSuspended = active;
            if (active)
            {
                _agentOwnedHeldFlag = false;
                _epoch++;
                _queue.Clear();
                if (_state is ArbitratorState.Idle or ArbitratorState.AgentActive or ArbitratorState.UserTakeover)
                {
                    _state = ArbitratorState.AgentPaused;
                    _label = "GAMING PAUSED";
                }
                toCancel = _actionCts;
            }
        }
        try { toCancel?.Cancel(); } catch (ObjectDisposedException) { }
        RaiseChanged();
    }

    public void Pause(string reason)
    {
        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            _agentOwnedHeldFlag = false;
            _epoch++;
            _queue.Clear();
            _state = ArbitratorState.AgentPaused;
            _label = "PAUSED";
            toCancel = _actionCts;
        }
        try { toCancel?.Cancel(); } catch (ObjectDisposedException) { }
        RaiseChanged();
    }

    public bool TryExplicitResume(string reason)
    {
        lock (_gate)
        {
            if (_gamingModeSuspended) return false;
            if (_state is not (ArbitratorState.AgentPaused or ArbitratorState.UserTakeover))
                return false;

            _actionCts.Dispose();
            _actionCts = new CancellationTokenSource();
            _state = ArbitratorState.Idle;
            _label = "ORBIT";
        }
        RaiseChanged();
        return true;
    }

    public void RequestEmergencyStop(string reason)
    {
        CancellationTokenSource? toCancel;
        lock (_gate)
        {
            _agentOwnedHeldFlag = false;
            _epoch++;
            _queue.Clear();
            _state = ArbitratorState.Stopping;
            _label = "STOPPED";
            toCancel = _actionCts;
        }
        try { toCancel?.Cancel(); } catch (ObjectDisposedException) { }

        lock (_gate)
        {
            _state = ArbitratorState.Stopped;
        }
        RaiseChanged();
    }

    public void ResetFromStopped()
    {
        lock (_gate)
        {
            if (_state != ArbitratorState.Stopped || _gamingModeSuspended) return;
            _actionCts.Dispose();
            _actionCts = new CancellationTokenSource();
            _state = ArbitratorState.Idle;
            _label = "ORBIT";
        }
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        ArbitratorState st;
        double x, y;
        string lbl;
        lock (_gate)
        {
            st = _state;
            x = _agentX;
            y = _agentY;
            lbl = _label;
        }
        StateChanged?.Invoke(st, x, y, lbl);
    }
}
