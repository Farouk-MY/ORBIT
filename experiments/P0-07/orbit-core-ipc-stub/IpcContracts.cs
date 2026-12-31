using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orbit.P007.CoreIpcStub;

/// <summary>
/// Versioned local IPC envelope shared between the Tauri 2 Rust desktop shell (`orbit-shell`)
/// and the .NET 10 Core / Policy Broker host stub (`orbit-core-ipc-stub`).
/// </summary>
public sealed record OrbitIpcEnvelope
{
    public const string CurrentSchemaVersion = "orbit.ipc.v1";
    public const int MaxFrameBytes = 65_536;
    public const int IoTimeoutMs = 2_000;

    [JsonPropertyName("schema_version")]
    public required string SchemaVersion { get; init; }

    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    [JsonPropertyName("timestamp_utc_ms")]
    public required ulong TimestampUtcMs { get; init; }

    [JsonPropertyName("kind")]
    public required string Kind { get; init; }

    [JsonPropertyName("type")]
    public required string MessageType { get; init; }

    [JsonPropertyName("payload")]
    public required JsonElement Payload { get; init; }
}

/// <summary>
/// Enforces the strict ORBIT UI -> Core authority boundary (SR-01, D-006, Part M3):
/// The UI shell may transmit user-interface intents only and may NEVER authorize actions,
/// approve R3 operations, mint capability tokens, or override Policy Broker rules.
/// </summary>
public static class IntentPolicyValidator
{
    private static readonly HashSet<string> AllowedUiIntents = new(StringComparer.Ordinal)
    {
        "Ping",
        "GetCoreStatus",
        "OpenMissionControl",
        "SetGamingMode",
        "SetCapsuleVisibility",
        "VoiceInputRequested",
    };

    private static readonly HashSet<string> ExplicitlyForbiddenAuthorityCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApproveR3",
        "ForceAuthorizeAction",
        "BypassBroker",
        "OverridePolicy",
        "MintCapabilityToken",
        "ExecuteSideEffect",
    };

    public static OrbitIpcEnvelope ValidateAndHandle(OrbitIpcEnvelope incoming, StubRuntimeState state)
    {
        ulong nowMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (!string.Equals(incoming.SchemaVersion, OrbitIpcEnvelope.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            state.IncrementRejections();
            return CreateRejection(
                incoming.MessageId,
                nowMs,
                "ERR_SCHEMA_VERSION_MISMATCH",
                $"Expected '{OrbitIpcEnvelope.CurrentSchemaVersion}', got '{incoming.SchemaVersion}'.");
        }

        if (string.IsNullOrWhiteSpace(incoming.MessageId) || incoming.MessageId.Length > 128)
        {
            state.IncrementRejections();
            return CreateRejection(
                "invalid-id",
                nowMs,
                "ERR_INVALID_MESSAGE_ID",
                "message_id must be 1..128 non-whitespace characters.");
        }

        if (!string.Equals(incoming.Kind, "intent", StringComparison.Ordinal))
        {
            state.IncrementRejections();
            return CreateRejection(
                incoming.MessageId,
                nowMs,
                "ERR_UI_KIND_FORBIDDEN",
                $"UI client may only send kind='intent'; received kind='{incoming.Kind}'.");
        }

        if (ExplicitlyForbiddenAuthorityCommands.Contains(incoming.MessageType))
        {
            state.IncrementAuthorityViolations();
            return CreateRejection(
                incoming.MessageId,
                nowMs,
                "ERR_AUTHORITY_VIOLATION_DENIED",
                $"Command '{incoming.MessageType}' is strictly prohibited across the UI IPC boundary. Policy Broker owns all authorization (SR-01 / D-006).");
        }

        if (!AllowedUiIntents.Contains(incoming.MessageType))
        {
            state.IncrementRejections();
            return CreateRejection(
                incoming.MessageId,
                nowMs,
                "ERR_UNKNOWN_UI_INTENT",
                $"Message type '{incoming.MessageType}' is not in the P0-07 UI intent allowlist.");
        }

        if (incoming.Payload.ValueKind != JsonValueKind.Object)
        {
            state.IncrementRejections();
            return CreateRejection(
                incoming.MessageId,
                nowMs,
                "ERR_INVALID_PAYLOAD_SHAPE",
                "Envelope payload must be a JSON object.");
        }

        switch (incoming.MessageType)
        {
            case "Ping":
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "ack",
                    "PingAck",
                    new { ok = true, stub_pid = Environment.ProcessId, role = "dotnet10-core-ipc-stub" });

            case "GetCoreStatus":
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "status",
                    "CoreStubStatus",
                    new
                    {
                        stub_online = true,
                        stub_pid = Environment.ProcessId,
                        voice_engine_connected = false,
                        planner_connected = false,
                        broker_authority = "independent-policy-broker-required",
                        gaming_mode_recorded = state.GamingMode,
                        capsule_visible_recorded = state.CapsuleVisible,
                        voice_input_requested_recorded = state.VoiceInputRequested,
                    });

            case "OpenMissionControl":
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "ack",
                    "OpenMissionControlAck",
                    new { recorded = true, authority_granted = false });

            case "SetGamingMode":
                if (!TryReadBool(incoming.Payload, "enabled", out bool gamingEnabled))
                {
                    state.IncrementRejections();
                    return CreateRejection(
                        incoming.MessageId,
                        nowMs,
                        "ERR_MISSING_FIELD",
                        "SetGamingMode requires boolean field 'enabled'.");
                }
                state.GamingMode = gamingEnabled;
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "ack",
                    "SetGamingModeAck",
                    new { enabled = gamingEnabled, d021_wake_word_default = "disabled", audio_connected = false });

            case "SetCapsuleVisibility":
                if (!TryReadBool(incoming.Payload, "visible", out bool vis) ||
                    !TryReadBool(incoming.Payload, "collapsed", out bool col))
                {
                    state.IncrementRejections();
                    return CreateRejection(
                        incoming.MessageId,
                        nowMs,
                        "ERR_MISSING_FIELD",
                        "SetCapsuleVisibility requires boolean fields 'visible' and 'collapsed'.");
                }
                state.CapsuleVisible = vis;
                state.CapsuleCollapsed = col;
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "ack",
                    "SetCapsuleVisibilityAck",
                    new { visible = vis, collapsed = col });

            case "VoiceInputRequested":
                if (!TryReadBool(incoming.Payload, "requested", out bool requested))
                {
                    state.IncrementRejections();
                    return CreateRejection(
                        incoming.MessageId,
                        nowMs,
                        "ERR_MISSING_FIELD",
                        "VoiceInputRequested requires boolean field 'requested'.");
                }
                state.VoiceInputRequested = requested;
                state.IncrementAccepted();
                return CreateResponse(
                    incoming.MessageId,
                    nowMs,
                    "ack",
                    "VoiceInputRequestedAck",
                    new
                    {
                        requested,
                        voice_engine_connected = false,
                        notice = "Voice engine not connected yet in P0-07",
                    });

            default:
                state.IncrementRejections();
                return CreateRejection(incoming.MessageId, nowMs, "ERR_UNHANDLED", "Unhandled intent.");
        }
    }

    private static bool TryReadBool(JsonElement obj, string propName, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(propName, out JsonElement prop))
        {
            return false;
        }
        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }
        return false;
    }

    public static OrbitIpcEnvelope CreateRejection(string correlationId, ulong nowMs, string code, string reason) =>
        CreateResponse(correlationId, nowMs, "rejection", code, new { error_code = code, reason, authorized = false });

    private static OrbitIpcEnvelope CreateResponse<T>(
        string correlationId,
        ulong nowMs,
        string kind,
        string typeName,
        T payloadObj)
    {
        JsonElement payloadElem = JsonSerializer.SerializeToElement(payloadObj);
        return new OrbitIpcEnvelope
        {
            SchemaVersion = OrbitIpcEnvelope.CurrentSchemaVersion,
            MessageId = $"core-{correlationId}",
            TimestampUtcMs = nowMs,
            Kind = kind,
            MessageType = typeName,
            Payload = payloadElem,
        };
    }
}

public sealed class StubRuntimeState
{
    private long _acceptedCount;
    private long _rejectionCount;
    private long _authorityViolations;
    private long _framingErrors;

    public volatile bool GamingMode;
    public volatile bool CapsuleVisible = true;
    public volatile bool CapsuleCollapsed;
    public volatile bool VoiceInputRequested = true;

    public long AcceptedCount => Interlocked.Read(ref _acceptedCount);
    public long RejectionCount => Interlocked.Read(ref _rejectionCount);
    public long AuthorityViolationCount => Interlocked.Read(ref _authorityViolations);
    public long FramingErrorCount => Interlocked.Read(ref _framingErrors);

    public void IncrementAccepted() => Interlocked.Increment(ref _acceptedCount);
    public void IncrementRejections() => Interlocked.Increment(ref _rejectionCount);

    public void IncrementAuthorityViolations()
    {
        Interlocked.Increment(ref _authorityViolations);
        Interlocked.Increment(ref _rejectionCount);
    }

    public void IncrementFramingErrors() => Interlocked.Increment(ref _framingErrors);
}
