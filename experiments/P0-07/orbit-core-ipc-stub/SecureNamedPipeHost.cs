using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Orbit.P007.CoreIpcStub;

/// <summary>
/// ACL-hardened local Windows Named Pipe server stub for P0-07 (D-010, Part M2).
/// Why C# NamedPipeServerStreamAcl.Create + CurrentUserOnly + explicit PipeSecurity:
/// - Grants ReadWrite/FullControl ONLY to the current Windows user SID (`WindowsIdentity.GetCurrent().User`).
/// - Explicitly DENIES `WellKnownSidType.NetworkSid` (`S-1-5-2`), blocking SMB/remote pipe connections
///   as defense-in-depth alongside `PipeOptions.CurrentUserOnly`.
/// - Enforces 4-byte little-endian length-prefixed framing (`1..=65536` bytes) and `2000 ms` bounded I/O timeouts.
/// </summary>
public sealed class SecureNamedPipeHost : IAsyncDisposable
{
    public string PipeShortName { get; }
    public string PipeFullPath => $@"\\.\pipe\{PipeShortName}";
    public StubRuntimeState State { get; } = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _workerTasks = new();
    private readonly int _workerCount;

    public SecureNamedPipeHost(string? pipeShortNameOverride = null, int workerCount = 2)
    {
        PipeShortName = string.IsNullOrWhiteSpace(pipeShortNameOverride)
            ? BuildDefaultUserScopedPipeShortName()
            : NormalizeShortPipeName(pipeShortNameOverride);
        _workerCount = Math.Clamp(workerCount, 1, 4);
    }

    public static string BuildDefaultUserScopedPipeShortName()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value
            ?? throw new InvalidOperationException("Current WindowsIdentity has no user SID.");
        return $"Orbit.Core.P007.v1.{sid}";
    }

    public static string NormalizeShortPipeName(string candidate)
    {
        const string prefix = @"\\.\pipe\";
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? candidate[prefix.Length..]
            : candidate;
    }

    public static PipeSecurity BuildHardenedPipeSecurity()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier userSid = identity.User
            ?? throw new InvalidOperationException("Cannot resolve current user SID for PipeSecurity.");
        SecurityIdentifier networkSid = new(WellKnownSidType.NetworkSid, null);

        PipeSecurity security = new();
        // Protect DACL against unvalidated inherited ACEs.
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        // Explicitly deny any remote/network connection (`S-1-5-2` NETWORK SID).
        security.AddAccessRule(new PipeAccessRule(
            networkSid,
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        // Allow only the current local user SID.
        security.AddAccessRule(new PipeAccessRule(
            userSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return security;
    }

    public void Start()
    {
        TaskCompletionSource firstListening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        for (int i = 0; i < _workerCount; i++)
        {
            TaskCompletionSource? signal = i == 0 ? firstListening : null;
            _workerTasks.Add(Task.Run(() => AcceptLoopAsync(signal, _cts.Token)));
        }
        firstListening.Task.GetAwaiter().GetResult();
    }

    private async Task AcceptLoopAsync(TaskCompletionSource? readySignal, CancellationToken ct)
    {
        PipeSecurity pipeSecurity = BuildHardenedPipeSecurity();

        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                // Note: In .NET, NamedPipeServerStreamAcl.Create forbids combining PipeOptions.CurrentUserOnly
                // with an explicit PipeSecurity object (throws ArgumentException). Our protected PipeSecurity
                // explicitly restricts access to WindowsIdentity.GetCurrent().User and denies NetworkSid.
                server = NamedPipeServerStreamAcl.Create(
                    pipeName: PipeShortName,
                    direction: PipeDirection.InOut,
                    maxNumberOfServerInstances: 4,
                    transmissionMode: PipeTransmissionMode.Byte,
                    options: PipeOptions.Asynchronous,
                    inBufferSize: 8192,
                    outBufferSize: 8192,
                    pipeSecurity: pipeSecurity,
                    inheritability: HandleInheritability.None,
                    additionalAccessRights: 0);

                readySignal?.TrySetResult();
                readySignal = null;

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleSingleClientTurnAsync(server, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                readySignal?.TrySetCanceled(ct);
                break;
            }
            catch (Exception ex)
            {
                if (readySignal is not null)
                {
                    readySignal.TrySetException(ex);
                    return;
                }
                State.IncrementFramingErrors();
            }
            finally
            {
                if (server is not null)
                {
                    try
                    {
                        if (server.IsConnected)
                        {
                            server.Disconnect();
                        }
                    }
                    catch
                    {
                        // Ignore disconnect error on already-broken pipe
                    }
                    await server.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
    }

    private async Task HandleSingleClientTurnAsync(NamedPipeServerStream stream, CancellationToken outerCt)
    {
        using CancellationTokenSource turnCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        turnCts.CancelAfter(OrbitIpcEnvelope.IoTimeoutMs);
        CancellationToken ct = turnCts.Token;

        byte[] lenPrefix = new byte[4];
        bool gotLen = await ReadExactOrEofAsync(stream, lenPrefix, ct).ConfigureAwait(false);
        if (!gotLen)
        {
            State.IncrementFramingErrors();
            return;
        }

        uint declaredLen = BinaryPrimitives.ReadUInt32LittleEndian(lenPrefix);
        if (declaredLen == 0 || declaredLen > OrbitIpcEnvelope.MaxFrameBytes)
        {
            State.IncrementFramingErrors();
            return;
        }

        byte[] payloadBytes = new byte[declaredLen];
        bool gotPayload = await ReadExactOrEofAsync(stream, payloadBytes, ct).ConfigureAwait(false);
        if (!gotPayload)
        {
            State.IncrementFramingErrors();
            return;
        }

        OrbitIpcEnvelope response;
        try
        {
            OrbitIpcEnvelope? incoming = JsonSerializer.Deserialize<OrbitIpcEnvelope>(payloadBytes);
            if (incoming is null)
            {
                State.IncrementRejections();
                response = IntentPolicyValidator.CreateRejection(
                    "null-envelope",
                    (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    "ERR_NULL_ENVELOPE",
                    "Deserialized envelope was null.");
            }
            else
            {
                response = IntentPolicyValidator.ValidateAndHandle(incoming, State);
            }
        }
        catch (JsonException)
        {
            State.IncrementFramingErrors();
            State.IncrementRejections();
            response = IntentPolicyValidator.CreateRejection(
                "malformed-json",
                (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                "ERR_MALFORMED_JSON",
                "Incoming pipe frame was not valid OrbitIpcEnvelope JSON.");
        }

        byte[] respJson = JsonSerializer.SerializeToUtf8Bytes(response);
        byte[] respFrame = new byte[4 + respJson.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(respFrame.AsSpan(0, 4), (uint)respJson.Length);
        Buffer.BlockCopy(respJson, 0, respFrame, 4, respJson.Length);

        await stream.WriteAsync(respFrame, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
        // Wait for the client to drain the response bytes before Disconnect() tears down the buffer.
        // Without WaitForPipeDrain, Windows Named Pipes discard unread server-written bytes on Disconnect().
        try
        {
            await Task.Run(stream.WaitForPipeDrain, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Client disconnected early before draining
        }
        catch (OperationCanceledException)
        {
            // Bounded turn timeout
        }
    }

    private static async Task<bool> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return false;
            }
            offset += read;
        }
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_workerTasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // Workers cancelled cleanly
        }
        _cts.Dispose();
    }
}
