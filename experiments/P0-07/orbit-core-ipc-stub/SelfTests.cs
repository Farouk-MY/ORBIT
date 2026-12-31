using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Orbit.P007.CoreIpcStub;

public sealed record SelfTestCaseResult(string Id, bool Passed, string Detail);

public static class SelfTests
{
    public static async Task<(bool AllPassed, List<SelfTestCaseResult> Results)> RunAllAsync()
    {
        List<SelfTestCaseResult> results = new();
        string testPipeName = $"Orbit.Core.P007.Test.{Environment.ProcessId}.{Guid.NewGuid():N}";

        await using SecureNamedPipeHost host = new(testPipeName, workerCount: 2);
        host.Start();
        await Task.Delay(60).ConfigureAwait(false);

        results.Add(Test01_PipeAcl_CurrentUserAllowed_NetworkDenied());
        results.Add(await Test02_ValidIntents_RoundTripAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test03_D006_ForbiddenAuthorityCommands_RejectedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test04_UnknownIntentAndNonIntentKind_RejectedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test05_MalformedJsonPayload_FailClosedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test06_SchemaVersionMismatch_RejectedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test07_OversizedFrameAbove64KiB_DisconnectedFailClosedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test08_ZeroLengthFrame_DisconnectedFailClosedAsync(testPipeName).ConfigureAwait(false));
        results.Add(await Test09_AbruptClientDisconnectAndReconnect_ServerRecoversAsync(testPipeName).ConfigureAwait(false));

        bool allPassed = results.All(r => r.Passed);
        return (allPassed, results);
    }

    private static SelfTestCaseResult Test01_PipeAcl_CurrentUserAllowed_NetworkDenied()
    {
        PipeSecurity sec = SecureNamedPipeHost.BuildHardenedPipeSecurity();
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier userSid = identity.User!;
        SecurityIdentifier networkSid = new(WellKnownSidType.NetworkSid, null);

        AuthorizationRuleCollection rules = sec.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));

        bool hasUserAllow = false;
        bool hasNetworkDeny = false;
        bool hasWorldAllow = false;
        SecurityIdentifier worldSid = new(WellKnownSidType.WorldSid, null);

        foreach (PipeAccessRule rule in rules)
        {
            if (rule.IdentityReference.Equals(userSid) && rule.AccessControlType == AccessControlType.Allow)
            {
                hasUserAllow = true;
            }
            if (rule.IdentityReference.Equals(networkSid) && rule.AccessControlType == AccessControlType.Deny)
            {
                hasNetworkDeny = true;
            }
            if (rule.IdentityReference.Equals(worldSid) && rule.AccessControlType == AccessControlType.Allow)
            {
                hasWorldAllow = true;
            }
        }

        bool ok = hasUserAllow && hasNetworkDeny && !hasWorldAllow && sec.AreAccessRulesProtected;
        return new SelfTestCaseResult(
            "SR01_PipeAcl_CurrentUserAllowed_NetworkSidExplicitlyDenied",
            ok,
            $"userAllow={hasUserAllow}, networkDeny={hasNetworkDeny}, worldAllow={hasWorldAllow}, protectedDacl={sec.AreAccessRulesProtected}");
    }

    private static async Task<SelfTestCaseResult> Test02_ValidIntents_RoundTripAsync(string pipeName)
    {
        var cases = new (string Type, object Payload, string ExpectedKind)[]
        {
            ("Ping", new { }, "ack"),
            ("GetCoreStatus", new { }, "status"),
            ("OpenMissionControl", new { }, "ack"),
            ("SetGamingMode", new { enabled = true }, "ack"),
            ("SetCapsuleVisibility", new { visible = false, collapsed = true }, "ack"),
            ("VoiceInputRequested", new { requested = true }, "ack"),
        };

        foreach (var (type, payload, expectedKind) in cases)
        {
            OrbitIpcEnvelope resp = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "intent", type, payload).ConfigureAwait(false);
            if (!string.Equals(resp.Kind, expectedKind, StringComparison.Ordinal))
            {
                return new SelfTestCaseResult(
                    "SR02_ValidIntents_RoundTrip_AckAndStatus",
                    false,
                    $"Intent '{type}' returned kind='{resp.Kind}' ({resp.MessageType}) instead of '{expectedKind}'.");
            }
        }

        return new SelfTestCaseResult(
            "SR02_ValidIntents_RoundTrip_AckAndStatus",
            true,
            "All 6 permitted UI intents round-tripped cleanly with versioned ack/status envelopes.");
    }

    private static async Task<SelfTestCaseResult> Test03_D006_ForbiddenAuthorityCommands_RejectedAsync(string pipeName)
    {
        string[] forbidden = ["ApproveR3", "ForceAuthorizeAction", "BypassBroker", "OverridePolicy"];
        foreach (string cmd in forbidden)
        {
            OrbitIpcEnvelope resp = await SendEnvelopeAsync(
                pipeName,
                "orbit.ipc.v1",
                "intent",
                cmd,
                new { action_id = "test-123" }).ConfigureAwait(false);

            if (resp.Kind != "rejection" || resp.MessageType != "ERR_AUTHORITY_VIOLATION_DENIED")
            {
                return new SelfTestCaseResult(
                    "SR03_D006_ForbiddenAuthorityCommands_DeterministicallyRejected",
                    false,
                    $"Forbidden command '{cmd}' was NOT rejected with ERR_AUTHORITY_VIOLATION_DENIED (got {resp.Kind}:{resp.MessageType}).");
            }
        }

        return new SelfTestCaseResult(
            "SR03_D006_ForbiddenAuthorityCommands_DeterministicallyRejected",
            true,
            "All 4 forbidden authoritative commands (ApproveR3, ForceAuthorizeAction, BypassBroker, OverridePolicy) rejected with ERR_AUTHORITY_VIOLATION_DENIED.");
    }

    private static async Task<SelfTestCaseResult> Test04_UnknownIntentAndNonIntentKind_RejectedAsync(string pipeName)
    {
        OrbitIpcEnvelope unknownType = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "intent", "RunShellScript", new { }).ConfigureAwait(false);
        OrbitIpcEnvelope forgedToken = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "ack", "Ping", new { }).ConfigureAwait(false);

        bool ok = unknownType.Kind == "rejection"
            && unknownType.MessageType == "ERR_UNKNOWN_UI_INTENT"
            && forgedToken.Kind == "rejection"
            && forgedToken.MessageType == "ERR_UI_KIND_FORBIDDEN";

        return new SelfTestCaseResult(
            "SR04_UnknownIntentAndNonIntentKind_Rejected",
            ok,
            $"unknownType={unknownType.Kind}:{unknownType.MessageType}, nonIntentKind={forgedToken.Kind}:{forgedToken.MessageType}");
    }

    private static async Task<SelfTestCaseResult> Test05_MalformedJsonPayload_FailClosedAsync(string pipeName)
    {
        byte[] garbage = Encoding.UTF8.GetBytes("{not-valid-json!!!");
        OrbitIpcEnvelope resp = await SendRawPayloadAsync(pipeName, garbage).ConfigureAwait(false);
        bool ok = resp.Kind == "rejection" && resp.MessageType == "ERR_MALFORMED_JSON";
        return new SelfTestCaseResult(
            "SR05_MalformedJsonPayload_FailClosed",
            ok,
            $"Response={resp.Kind}:{resp.MessageType}");
    }

    private static async Task<SelfTestCaseResult> Test06_SchemaVersionMismatch_RejectedAsync(string pipeName)
    {
        OrbitIpcEnvelope resp = await SendEnvelopeAsync(pipeName, "orbit.ipc.v99", "intent", "Ping", new { }).ConfigureAwait(false);
        bool ok = resp.Kind == "rejection" && resp.MessageType == "ERR_SCHEMA_VERSION_MISMATCH";
        return new SelfTestCaseResult(
            "SR06_SchemaVersionMismatch_Rejected",
            ok,
            $"Response={resp.Kind}:{resp.MessageType}");
    }

    private static async Task<SelfTestCaseResult> Test07_OversizedFrameAbove64KiB_DisconnectedFailClosedAsync(string pipeName)
    {
        await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(1500).ConfigureAwait(false);

        byte[] badHeader = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(badHeader, OrbitIpcEnvelope.MaxFrameBytes + 100);
        await client.WriteAsync(badHeader).ConfigureAwait(false);
        await client.FlushAsync().ConfigureAwait(false);

        byte[] probe = new byte[4];
        int read = 0;
        try
        {
            read = await client.ReadAsync(probe).ConfigureAwait(false);
        }
        catch (IOException)
        {
            read = 0;
        }

        // Verify server immediately still serves subsequent legitimate Ping!
        OrbitIpcEnvelope followUp = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "intent", "Ping", new { }).ConfigureAwait(false);
        bool ok = read == 0 && followUp.Kind == "ack";
        return new SelfTestCaseResult(
            "SR07_OversizedFrameAbove64KiB_DisconnectedFailClosed",
            ok,
            $"oversizedReadBytes={read}, subsequentPing={followUp.Kind}:{followUp.MessageType}");
    }

    private static async Task<SelfTestCaseResult> Test08_ZeroLengthFrame_DisconnectedFailClosedAsync(string pipeName)
    {
        await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(1500).ConfigureAwait(false);

        byte[] zeroHeader = [0, 0, 0, 0];
        await client.WriteAsync(zeroHeader).ConfigureAwait(false);
        await client.FlushAsync().ConfigureAwait(false);

        byte[] probe = new byte[4];
        int read = 0;
        try
        {
            read = await client.ReadAsync(probe).ConfigureAwait(false);
        }
        catch (IOException)
        {
            read = 0;
        }

        OrbitIpcEnvelope followUp = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "intent", "Ping", new { }).ConfigureAwait(false);
        bool ok = read == 0 && followUp.Kind == "ack";
        return new SelfTestCaseResult(
            "SR08_ZeroLengthFrame_DisconnectedFailClosed",
            ok,
            $"zeroLenReadBytes={read}, subsequentPing={followUp.Kind}:{followUp.MessageType}");
    }

    private static async Task<SelfTestCaseResult> Test09_AbruptClientDisconnectAndReconnect_ServerRecoversAsync(string pipeName)
    {
        {
            await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(1500).ConfigureAwait(false);
            // Write only 2 bytes of a 4-byte length header and abruptly close!
            await client.WriteAsync(new byte[] { 12, 0 }).ConfigureAwait(false);
        }

        OrbitIpcEnvelope recovered = await SendEnvelopeAsync(pipeName, "orbit.ipc.v1", "intent", "Ping", new { }).ConfigureAwait(false);
        bool ok = recovered.Kind == "ack" && recovered.MessageType == "PingAck";
        return new SelfTestCaseResult(
            "SR09_ClientAbruptDisconnectAndReconnect_ServerRecoversCleanly",
            ok,
            $"postAbortReconnect={recovered.Kind}:{recovered.MessageType}");
    }

    private static async Task<OrbitIpcEnvelope> SendEnvelopeAsync(
        string pipeName,
        string schemaVersion,
        string kind,
        string type,
        object payload)
    {
        OrbitIpcEnvelope req = new()
        {
            SchemaVersion = schemaVersion,
            MessageId = $"test-{Guid.NewGuid():N}",
            TimestampUtcMs = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Kind = kind,
            MessageType = type,
            Payload = JsonSerializer.SerializeToElement(payload),
        };
        return await SendRawPayloadAsync(pipeName, JsonSerializer.SerializeToUtf8Bytes(req)).ConfigureAwait(false);
    }

    private static async Task<OrbitIpcEnvelope> SendRawPayloadAsync(string pipeName, byte[] payloadBytes)
    {
        await using NamedPipeClientStream client = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(1500).ConfigureAwait(false);

        byte[] frame = new byte[4 + payloadBytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(0, 4), (uint)payloadBytes.Length);
        Buffer.BlockCopy(payloadBytes, 0, frame, 4, payloadBytes.Length);

        await client.WriteAsync(frame).ConfigureAwait(false);
        await client.FlushAsync().ConfigureAwait(false);

        byte[] respLenBuf = new byte[4];
        await ReadExactAsync(client, respLenBuf).ConfigureAwait(false);
        uint respLen = BinaryPrimitives.ReadUInt32LittleEndian(respLenBuf);
        byte[] respBytes = new byte[respLen];
        await ReadExactAsync(client, respBytes).ConfigureAwait(false);

        return JsonSerializer.Deserialize<OrbitIpcEnvelope>(respBytes)
            ?? throw new InvalidOperationException("Null response envelope.");
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buf)
    {
        int offset = 0;
        while (offset < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(offset, buf.Length - offset)).ConfigureAwait(false);
            if (n == 0)
            {
                throw new EndOfStreamException("Unexpected EOF on client test read.");
            }
            offset += n;
        }
    }
}
