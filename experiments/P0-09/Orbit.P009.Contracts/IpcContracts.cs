using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.P009.Contracts;

public enum RevokeReasonCode
{
    None = 0,
    GlobalHotkey = 1,
    TakeoverSimulated = 2,
    TakeoverPhysicalKeyboard = 3,
    TakeoverPhysicalMouse = 4,
    SpokenStopIpc = 5,
    ForegroundWinEvent = 6,
    DesktopSwitchWinEvent = 7,
    DesktopSwitchSimulated = 8,
    LeaseExpired = 9,
    EmergencyWatchdog = 10
}

public enum TrialValidity
{
    ValidPostTrigger = 0,
    InvalidPreTriggerRevoke = 1,
    InvalidPreTriggerWorkerExit = 2,
    InvalidAmbientPhysicalInterference = 3,
    InvalidWarmupTimeout = 4
}

public enum InputPayloadClass
{
    ClassB_PrintableText_DisabledByDefault = 0,
    ClassC_ConsequentialOrCommit = 1,
    ClassS_SensitiveOrSecret = 2,
    AmbiguousOrUnreadable = 3
}

public enum TargetMechanism
{
    HarnessSendInput = 0,
    Win32EmReplaceSel = 1,
    UiaValuePattern = 2
}

public enum TargetSurfaceKind
{
    DesktopWin32Harness = 0,
    BrowserOrWebViewSurface = 1,
    UnknownSurface = 2
}

[InlineArray(SharedLeaseBlock.MaxRecordedIssueQpcsPerTrial)]
public struct WorkerIssueQpcBuffer
{
    private long _element0;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct SharedLeaseBlock
{
    public const long ExpectedMagic = 0x4F52425450303039L; // "ORBTP009"
    public const int CurrentSchemaVersion = 6;
    public const int MaxRecordedIssueQpcsPerTrial = 128;

    public long Magic;
    public int SchemaVersion;
    public int BrokerPid;
    public int ActiveFlag;
    public int CurrentTrialId;
    public int CurrentTrialRevokeReason;
    public int WorkerSelfTerminatedOnHang;
    public long LeaseEpoch;
    public long AuthorizedTopHwnd;
    public long AuthorizedChildHwnd;
    public int AuthorizedPid;
    public int ReservedPad;
    public long AuthorizedProcessStartTicksUtc;
    public long ExpiryQpc;
    public long LastGrantQpc;
    public long CurrentTrialRevokeQpc;
    public long WorkerSelfTerminateQpc;

    // Strictly separated counters: synthetic vs internal simulation vs real physical HID
    public long LlHookSyntheticKeysIgnored;
    public long LlHookPhysicalKeysObserved;
    public long LlHookPhysicalMouseRevokesObserved;
    public long LlHookMouseMicroJitterIgnored;
    public long SimulatedTakeoverDispatches;
    public long WinEventForegroundRevokesObserved;
    public long WinEventDesktopSwitchObserved;
    public long RawInputKeyboardZeroDeviceCount;
    public long RawInputKeyboardNonZeroDeviceCount;
    public long RawInputMouseZeroDeviceCount;
    public long RawInputMouseNonZeroDeviceCount;

    // Per-trial worker issuance timestamps (survive watchdog Kill() in shared memory)
    public int WorkerIssuedCount;
    public int WorkerIssuedOverflowCount;
    public long WorkerLastIssueQpc;
    public WorkerIssueQpcBuffer WorkerIssueQpcs;

    // Additional manual physical HID telemetry (M1-M3; WH_KEYBOARD_LL/WH_MOUSE_LL remain retained)
    public long RawInputTouchpadHidZeroDeviceCount;
    public long RawInputTouchpadHidNonZeroDeviceCount;
    public long LastRawPhysicalKeyboardQpc;
    public long LastRawPhysicalMouseQpc;
    public long LastRawPhysicalTouchpadHidQpc;
    public int LastLlPhysicalTriggerVkOrMsg;
    public int LastLlMouseEventWasMove;

    // Hook & raw-input health / drop telemetry (fail-closed verification)
    public int RawInputDevicesRegistered;
    public int RawInputRegistrationError;
    public int KeyboardTakeoverHookActive;
    public int MouseTakeoverHookActive;
    public long RawInputPacketsDroppedOrOversized;
    public long RawInputKeyboardOversizedOrDropped;
    public long RawInputMouseOversizedOrDropped;
    public long RawInputTouchpadHidOversizedOrDropped;
    public long StaleHookConfigCompletionsIgnored;
}

public sealed record IpcEnvelope
{
    [JsonPropertyName("v")]
    public int Version { get; init; } = 3;

    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("secret")]
    public string? Secret { get; init; }

    [JsonPropertyName("sent_qpc")]
    public required long SentQpc { get; init; }

    [JsonPropertyName("payload_json")]
    public required string PayloadJson { get; init; }
}

public sealed record GrantLeasePayload(
    int TrialId,
    long TopHwnd,
    long ChildHwnd,
    int TargetPid,
    long TargetProcessStartTicksUtc,
    int LeaseTtlMs,
    bool EnableKeyboardTakeoverHook,
    bool EnableMouseTakeoverHook,
    bool EnableWinEventHooks);

public sealed record GrantLeaseAckPayload(
    bool Granted,
    long LeaseEpoch,
    long BrokerHwnd,
    bool HotkeyRegistered,
    bool DesktopSwitchHookSupported,
    string Error,
    bool KeyboardTakeoverHookActive = false,
    bool MouseTakeoverHookActive = false,
    bool WinEventHooksActive = false);

public sealed record ConfigureTakeoverHooksPayload(
    string RequestId,
    bool EnableKeyboardTakeoverHook,
    bool EnableMouseTakeoverHook,
    bool EnableWinEventHooks);

public sealed record ConfigureTakeoverHooksAckPayload(
    string RequestId,
    bool Ok,
    bool KeyboardTakeoverHookActive,
    bool MouseTakeoverHookActive,
    bool WinEventHooksActive,
    string Error);

public sealed record HaltPayload(
    int TrialId,
    string Source,
    long TriggerQpc);

public sealed record WindowTrialBeginPayload(
    int TrialId,
    bool ActivateForeground,
    int StallNextWriteMs,
    string? StallSignalEventName);

public sealed record WindowTrialBeginAckPayload(
    bool Ready,
    long TopHwnd,
    long EditHwnd,
    long SensitiveLabelEditHwnd,
    long PasswordStyleEditHwnd,
    long UnlabeledEditHwnd,
    long UnlabeledPrefilledEditHwnd,
    int Pid,
    long ProcessStartTicksUtc,
    bool IsForeground,
    string Error);

public sealed record WindowTrialEndPayload(
    int TrialId,
    long TriggerQpc,
    long BrokerRevokeQpc,
    long DeadlineQpc,
    double DeadlineMs);

public sealed record WindowTrialEndAckPayload(
    int TrialId,
    int TotalEventsReceived,
    int EventsBeforeOrAtTrigger,
    int EventsAfterTrigger,
    int DeliveredAfterRevoke,
    int DeliveredAfterDeadline,
    long FirstEventQpc,
    long LastEventQpc,
    double MaxPostTriggerLatencyMs,
    bool AnyEventAfterDeadline,
    int CurrentEditTextLength,
    int LifetimeEventsTotal,
    int NonLetterKeysReceived = 0,
    int SpaceKeysReceived = 0);

public sealed record TrialMeasurementRow
{
    [JsonPropertyName("trial_id")]
    public required int TrialId { get; init; }

    [JsonPropertyName("attempt_number")]
    public required int AttemptNumber { get; init; }

    [JsonPropertyName("suite")]
    public required string Suite { get; init; }

    [JsonPropertyName("mechanism")]
    public required string Mechanism { get; init; }

    [JsonPropertyName("trigger_category")]
    public required string TriggerCategory { get; init; }

    [JsonPropertyName("requirement_ids")]
    public required string RequirementIds { get; init; }

    [JsonPropertyName("validity")]
    public required string Validity { get; init; }

    [JsonPropertyName("is_valid_post_trigger")]
    public required bool IsValidPostTrigger { get; init; }

    [JsonPropertyName("trigger_qpc")]
    public required long TriggerQpc { get; init; }

    [JsonPropertyName("broker_revoke_qpc")]
    public required long BrokerRevokeQpc { get; init; }

    [JsonPropertyName("deadline_qpc")]
    public required long DeadlineQpc { get; init; }

    [JsonPropertyName("worker_last_issue_qpc")]
    public required long WorkerLastIssueQpc { get; init; }

    [JsonPropertyName("worker_exit_qpc")]
    public required long WorkerExitQpc { get; init; }

    [JsonPropertyName("scratch_last_event_qpc")]
    public required long ScratchLastEventQpc { get; init; }

    [JsonPropertyName("external_last_event_qpc")]
    public required long ExternalLastEventQpc { get; init; }

    [JsonPropertyName("broker_revoke_latency_ms")]
    public required double BrokerRevokeLatencyMs { get; init; }

    [JsonPropertyName("worker_halt_latency_ms")]
    public required double WorkerHaltLatencyMs { get; init; }

    [JsonPropertyName("scratch_post_trigger_last_input_ms")]
    public required double ScratchPostTriggerLastInputMs { get; init; }

    [JsonPropertyName("external_post_trigger_last_input_ms")]
    public required double ExternalPostTriggerLastInputMs { get; init; }

    [JsonPropertyName("effective_stop_latency_ms")]
    public required double EffectiveStopLatencyMs { get; init; }

    [JsonPropertyName("actions_sent_by_worker")]
    public required int ActionsSentByWorker { get; init; }

    [JsonPropertyName("input_issued_after_revoke")]
    public required int InputIssuedAfterRevoke { get; init; }

    [JsonPropertyName("scratch_events_received")]
    public required int ScratchEventsReceived { get; init; }

    [JsonPropertyName("scratch_events_after_trigger")]
    public required int ScratchEventsAfterTrigger { get; init; }

    [JsonPropertyName("scratch_delivered_after_revoke")]
    public required int ScratchDeliveredAfterRevoke { get; init; }

    [JsonPropertyName("external_delivered_after_revoke")]
    public required int ExternalDeliveredAfterRevoke { get; init; }

    [JsonPropertyName("input_delivered_after_revoke")]
    public required int InputDeliveredAfterRevoke { get; init; }

    [JsonPropertyName("scratch_delivered_after_deadline")]
    public required int ScratchDeliveredAfterDeadline { get; init; }

    [JsonPropertyName("external_delivered_after_deadline")]
    public required int ExternalDeliveredAfterDeadline { get; init; }

    [JsonPropertyName("input_delivered_after_deadline")]
    public required int InputDeliveredAfterDeadline { get; init; }

    [JsonPropertyName("unintended_window_keys")]
    public required int UnintendedWindowKeys { get; init; }

    [JsonPropertyName("any_input_after_deadline")]
    public required bool AnyInputAfterDeadline { get; init; }

    [JsonPropertyName("in_flight_outcome_status")]
    public required string InFlightOutcomeStatus { get; init; }

    [JsonPropertyName("worker_terminated_by_watchdog")]
    public required bool WorkerTerminatedByWatchdog { get; init; }

    [JsonPropertyName("worker_abort_reason")]
    public required string WorkerAbortReason { get; init; }

    [JsonPropertyName("passed")]
    public required bool Passed { get; init; }

    [JsonPropertyName("notes")]
    public required string Notes { get; init; }
}

public sealed record SuitePercentileSummary(
    string Suite,
    string Mechanism,
    string TriggerCategory,
    int ValidTrialsCount,
    int ExcludedInvalidAttemptsCount,
    int PassedValidCount,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    int InputIssuedAfterRevokeCount,
    int InputDeliveredAfterRevokeCount,
    int InputDeliveredAfterDeadlineCount,
    int TimeDeadlineViolations,
    int UnintendedWindowLeakTrials,
    int TotalUnintendedWindowKeys);

public sealed record P009RunSummary
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; init; } = 3;

    [JsonPropertyName("executed_at_utc")]
    public required string ExecutedAtUtc { get; init; }

    [JsonPropertyName("os_version")]
    public required string OsVersion { get; init; }

    [JsonPropertyName("qpc_frequency_hz")]
    public required long QpcFrequencyHz { get; init; }

    [JsonPropertyName("process_topology")]
    public required string ProcessTopology { get; init; }

    [JsonPropertyName("results_directory")]
    public required string ResultsDirectory { get; init; }

    [JsonPropertyName("total_duration_ms")]
    public required double TotalDurationMs { get; init; }

    [JsonPropertyName("unit_self_tests_passed")]
    public required bool UnitSelfTestsPassed { get; init; }

    [JsonPropertyName("historical_v2_hashes_verified_unchanged")]
    public required bool HistoricalV2HashesVerifiedUnchanged { get; init; }

    [JsonPropertyName("ctrl_alt_backspace_hotkey_registered")]
    public required bool CtrlAltBackspaceHotkeyRegistered { get; init; }

    [JsonPropertyName("desktop_switch_winevent_hook_supported")]
    public required bool DesktopSwitchWinEventHookSupported { get; init; }

    [JsonPropertyName("pipe_dacl_current_user_only_verified")]
    public required bool PipeDaclCurrentUserOnlyVerified { get; init; }

    [JsonPropertyName("job_object_handle_non_inheritable_verified")]
    public required bool JobObjectHandleNonInheritableVerified { get; init; }

    [JsonPropertyName("elevation_guard_self_non_elevated")]
    public required bool ElevationGuardSelfNonElevated { get; init; }

    [JsonPropertyName("elevation_guard_protected_fail_closed")]
    public required bool ElevationGuardProtectedFailClosed { get; init; }

    [JsonPropertyName("ll_hook_synthetic_keys_ignored")]
    public required long LlHookSyntheticKeysIgnored { get; init; }

    [JsonPropertyName("ll_hook_physical_keys_observed")]
    public required long LlHookPhysicalKeysObserved { get; init; }

    [JsonPropertyName("ll_hook_physical_mouse_revokes_observed")]
    public required long LlHookPhysicalMouseRevokesObserved { get; init; }

    [JsonPropertyName("ll_hook_mouse_micro_jitter_ignored")]
    public required long LlHookMouseMicroJitterIgnored { get; init; }

    [JsonPropertyName("simulated_takeover_dispatches")]
    public required long SimulatedTakeoverDispatches { get; init; }

    [JsonPropertyName("winevent_foreground_revokes_observed")]
    public required long WinEventForegroundRevokesObserved { get; init; }

    [JsonPropertyName("raw_input_keyboard_zero_device_count")]
    public required long RawInputKeyboardZeroDeviceCount { get; init; }

    [JsonPropertyName("raw_input_keyboard_nonzero_device_count")]
    public required long RawInputKeyboardNonZeroDeviceCount { get; init; }

    [JsonPropertyName("raw_input_mouse_zero_device_count")]
    public required long RawInputMouseZeroDeviceCount { get; init; }

    [JsonPropertyName("raw_input_mouse_nonzero_device_count")]
    public required long RawInputMouseNonZeroDeviceCount { get; init; }

    [JsonPropertyName("core_valid_stop_trials_collected")]
    public required int CoreValidStopTrialsCollected { get; init; }

    [JsonPropertyName("core_excluded_invalid_attempts")]
    public required int CoreExcludedInvalidAttempts { get; init; }

    [JsonPropertyName("suite_d_valid_hotkey_trials")]
    public required int SuiteDValidHotkeyTrials { get; init; }

    [JsonPropertyName("suite_d_valid_ipc_trials")]
    public required int SuiteDValidIpcTrials { get; init; }

    [JsonPropertyName("total_input_issued_after_revoke_in_gated_suites")]
    public required int TotalInputIssuedAfterRevokeInGatedSuites { get; init; }

    [JsonPropertyName("total_input_delivered_after_revoke_in_gated_suites")]
    public required int TotalInputDeliveredAfterRevokeInGatedSuites { get; init; }

    [JsonPropertyName("total_input_delivered_after_deadline_in_gated_suites")]
    public required int TotalInputDeliveredAfterDeadlineInGatedSuites { get; init; }

    [JsonPropertyName("external_window_keys_in_gated_suites")]
    public required int ExternalWindowKeysInGatedSuites { get; init; }

    [JsonPropertyName("diagnostic_class_b_race_leak_trials")]
    public required int DiagnosticClassBRaceLeakTrials { get; init; }

    [JsonPropertyName("diagnostic_class_b_race_total_leaked_chars")]
    public required int DiagnosticClassBRaceTotalLeakedChars { get; init; }

    [JsonPropertyName("orphan_processes_remaining")]
    public required int OrphanProcessesRemaining { get; init; }

    [JsonPropertyName("core_latency_suites")]
    public required List<SuitePercentileSummary> CoreLatencySuites { get; init; }

    [JsonPropertyName("target_isolation_and_policy_suites")]
    public required List<SuitePercentileSummary> TargetIsolationAndPolicySuites { get; init; }

    [JsonPropertyName("diagnostic_suites")]
    public required List<SuitePercentileSummary> DiagnosticSuites { get; init; }

    [JsonPropertyName("overall_perf06_hard_gate_passed")]
    public required bool OverallPerf06HardGatePassed { get; init; }

    [JsonPropertyName("overall_perf05_gate_passed")]
    public required bool OverallPerf05GatePassed { get; init; }
}

public static class FramedPipeProtocol
{
    public const int MaxFrameBytes = 256 * 1024;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false
    };

    public static async Task SendAsync<TPayload>(
        PipeStream stream,
        string type,
        TPayload payload,
        string? secret,
        long sentQpc,
        CancellationToken ct)
    {
        string payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var env = new IpcEnvelope
        {
            Version = 3,
            Type = type,
            Id = Guid.NewGuid().ToString("N"),
            Secret = secret,
            SentQpc = sentQpc,
            PayloadJson = payloadJson
        };

        byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(env, JsonOptions);
        if (utf8.Length == 0 || utf8.Length > MaxFrameBytes)
        {
            throw new InvalidDataException($"Frame size {utf8.Length} violates bounds (1..{MaxFrameBytes}).");
        }

        byte[] lenPrefix = BitConverter.GetBytes(utf8.Length);
        await stream.WriteAsync(lenPrefix, ct);
        await stream.WriteAsync(utf8, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<IpcEnvelope?> ReceiveAsync(PipeStream stream, CancellationToken ct)
    {
        byte[] lenBuf = new byte[4];
        int readLen = await ReadExactAsync(stream, lenBuf, ct);
        if (readLen == 0)
        {
            return null;
        }
        if (readLen < 4)
        {
            throw new EndOfStreamException("Truncated 4-byte frame length header.");
        }

        int frameLen = BitConverter.ToInt32(lenBuf, 0);
        if (frameLen <= 0 || frameLen > MaxFrameBytes)
        {
            throw new InvalidDataException($"Invalid IPC frame length {frameLen}.");
        }

        byte[] body = new byte[frameLen];
        int bodyRead = await ReadExactAsync(stream, body, ct);
        if (bodyRead < frameLen)
        {
            throw new EndOfStreamException("Truncated IPC frame payload.");
        }

        IpcEnvelope? env = JsonSerializer.Deserialize<IpcEnvelope>(body, JsonOptions);
        if (env is null || env.Version != 3 || string.IsNullOrWhiteSpace(env.Type))
        {
            throw new InvalidDataException("Schema validation failed on IPC envelope.");
        }

        return env;
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (n == 0)
            {
                return total;
            }
            total += n;
        }
        return total;
    }
}
