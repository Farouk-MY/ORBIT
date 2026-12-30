namespace Orbit.P005.Recorder;

public enum StudioLifecyclePhase
{
    Idle,
    Countdown,
    Recording,
    Review,
    Completed
}

public sealed record PendingTakeSnapshot(
    StagedAttemptTicket Ticket,
    CaptureResult? Capture,
    WavHeaderValidationResult? HeaderCheck);

/// <summary>
/// Pure, UI-independent coordinator that enforces Policy A for pending recordings:
/// - A recorded or in-flight take remains permanently bound to its immutable <see cref="StagedAttemptTicket"/>
///   (canonical speaker ID, prompt ID, language, environment, attempt ID, staging WAV path).
/// - Speaker, language, and environment switching is strictly blocked while a capture is active or pending review.
/// - No navigation/prompt switch may silently clear a pending ticket or capture.
/// </summary>
public sealed class PendingTakeStateController
{
    public StudioLifecyclePhase Phase { get; private set; } = StudioLifecyclePhase.Idle;
    public StagedAttemptTicket? PendingTicket { get; private set; }
    public CaptureResult? PendingCapture { get; private set; }
    public WavHeaderValidationResult? PendingHeaderCheck { get; private set; }

    public bool HasPendingTake => PendingTicket is not null || PendingCapture is not null;

    public bool CanSwitchContext =>
        !HasPendingTake &&
        Phase is not (StudioLifecyclePhase.Countdown or StudioLifecyclePhase.Recording);

    public string ContextLockReason =>
        CanSwitchContext
            ? string.Empty
            : PendingTicket is not null
                ? $"Locked while take {PendingTicket.CanonicalSpeakerId}/{PendingTicket.Prompt.Id} ({PendingTicket.AttemptId}) is pending. Accept, Retry, Skip, or Pause & Exit first."
                : "Locked while capture is active.";

    public void SetIdleOrCompleted(StudioLifecyclePhase phase)
    {
        if (phase is not (StudioLifecyclePhase.Idle or StudioLifecyclePhase.Completed))
        {
            throw new ArgumentException($"Expected Idle or Completed, got {phase}.", nameof(phase));
        }

        if (HasPendingTake)
        {
            throw new InvalidOperationException(
                $"Cannot transition to {phase} while pending take '{PendingTicket?.AttemptId}' is unresolved.");
        }

        Phase = phase;
    }

    public bool TryBeginCapture(StagedAttemptTicket ticket, out string error)
    {
        ArgumentNullException.ThrowIfNull(ticket);

        if (HasPendingTake)
        {
            error = $"Cannot start capture: pending take {PendingTicket?.CanonicalSpeakerId}/{PendingTicket?.Prompt.Id} ({PendingTicket?.AttemptId}) is unresolved.";
            return false;
        }

        if (Phase != StudioLifecyclePhase.Idle)
        {
            error = $"Cannot start capture from phase '{Phase}'.";
            return false;
        }

        PendingTicket = ticket;
        PendingCapture = null;
        PendingHeaderCheck = null;
        Phase = StudioLifecyclePhase.Countdown;
        error = string.Empty;
        return true;
    }

    public bool TryEnterRecording(string attemptId)
    {
        if (Phase != StudioLifecyclePhase.Countdown ||
            PendingTicket is null ||
            !string.Equals(PendingTicket.AttemptId, attemptId, StringComparison.Ordinal))
        {
            return false;
        }

        Phase = StudioLifecyclePhase.Recording;
        return true;
    }

    public bool TryAttachCaptureResult(
        StagedAttemptTicket ticket,
        CaptureResult capture,
        WavHeaderValidationResult headerCheck,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(headerCheck);

        if (PendingTicket is null ||
            !string.Equals(PendingTicket.AttemptId, ticket.AttemptId, StringComparison.Ordinal) ||
            !string.Equals(PendingTicket.CanonicalSpeakerId, ticket.CanonicalSpeakerId, StringComparison.Ordinal) ||
            !string.Equals(PendingTicket.Prompt.Id, ticket.Prompt.Id, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Ignored stale capture callback for {ticket.CanonicalSpeakerId}/{ticket.Prompt.Id} ({ticket.AttemptId}).";
            return false;
        }

        string expectedPath = Path.GetFullPath(PendingTicket.StagingFullPath);
        string actualPath = Path.GetFullPath(capture.WavFullPath);
        if (!string.Equals(expectedPath, actualPath, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Capture path mismatch: expected '{expectedPath}', got '{actualPath}'.";
            return false;
        }

        PendingCapture = capture;
        PendingHeaderCheck = headerCheck;
        Phase = StudioLifecyclePhase.Review;
        error = string.Empty;
        return true;
    }

    public bool CanShowPrompt(string targetCanonicalSpeakerId, string targetPromptId, out string reason)
    {
        if (!HasPendingTake)
        {
            reason = string.Empty;
            return true;
        }

        if (PendingTicket is not null &&
            string.Equals(PendingTicket.CanonicalSpeakerId, targetCanonicalSpeakerId, StringComparison.Ordinal) &&
            string.Equals(PendingTicket.Prompt.Id, targetPromptId, StringComparison.OrdinalIgnoreCase))
        {
            reason = string.Empty;
            return true;
        }

        reason = ContextLockReason;
        return false;
    }

    public bool TryAuthorizeContextSwitch(out string reason)
    {
        if (CanSwitchContext)
        {
            reason = string.Empty;
            return true;
        }

        reason = ContextLockReason;
        return false;
    }

    public PendingTakeSnapshot? GetSnapshot() =>
        PendingTicket is null ? null : new PendingTakeSnapshot(PendingTicket, PendingCapture, PendingHeaderCheck);

    public bool IsCurrentAttempt(string? attemptId) =>
        !string.IsNullOrWhiteSpace(attemptId) &&
        PendingTicket is not null &&
        string.Equals(PendingTicket.AttemptId, attemptId, StringComparison.Ordinal);

    /// <summary>
    /// Clears pending state ONLY after the caller has safely accepted, archived, quarantined, or logged the take.
    /// </summary>
    public void MarkResolved(string attemptId)
    {
        if (PendingTicket is null)
        {
            if (PendingCapture is not null)
            {
                throw new InvalidOperationException("Inconsistent state: PendingCapture set without PendingTicket.");
            }
            return;
        }

        if (!string.Equals(PendingTicket.AttemptId, attemptId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Cannot resolve attempt '{attemptId}': active pending attempt is '{PendingTicket.AttemptId}'.");
        }

        PendingTicket = null;
        PendingCapture = null;
        PendingHeaderCheck = null;
        Phase = StudioLifecyclePhase.Idle;
    }
}
