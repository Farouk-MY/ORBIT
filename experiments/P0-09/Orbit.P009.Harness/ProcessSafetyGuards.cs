using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.JobObjects;
using Windows.Win32.System.Threading;

namespace Orbit.P009.Harness;

public sealed record ElevationCheckResult(
    uint Pid,
    bool IsElevated,
    bool AccessDeniedOrFailed,
    bool SafeForNonElevatedInput,
    long ProcessStartTicksUtc,
    string ExecutablePath,
    string Detail);

public static partial class ProcessSafetyGuards
{
    public const int HardRunTimeoutSeconds = 60;

    [LibraryImport("ntdll.dll")]
    private static partial int NtSuspendProcess(nint processHandle);

    [LibraryImport("ntdll.dll")]
    private static partial int NtResumeProcess(nint processHandle);

    public static IDisposable ArmHardProcessTimeout(int timeoutSeconds = HardRunTimeoutSeconds)
    {
        return new Timer(_ =>
        {
            Console.Error.WriteLine($"[WATCHDOG] Hard {timeoutSeconds}s timeout reached in PID {Environment.ProcessId}. Exiting immediately.");
            Environment.Exit(124);
        }, null, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Creates a non-inheritable Windows Job Object configured with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    /// so no child can inherit and keep the job handle open after Coordinator termination.
    /// </summary>
    public static unsafe (SafeFileHandle JobHandle, bool NonInheritableVerified) CreateKillOnCloseJobObject()
    {
        SafeFileHandle job = PInvoke.CreateJobObject(null, (string?)null);
        if (job.IsInvalid)
        {
            throw new InvalidOperationException($"CreateJobObject failed with Win32 error {Marshal.GetLastWin32Error()}.");
        }

        // Explicitly strip HANDLE_FLAG_INHERIT so children never inherit the job handle
        BOOL nonInheritOk = PInvoke.SetHandleInformation(job, (uint)HANDLE_FLAGS.HANDLE_FLAG_INHERIT, 0);

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

        BOOL ok = PInvoke.SetInformationJobObject(
            (HANDLE)job.DangerousGetHandle(),
            JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation,
            &info,
            (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));

        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new InvalidOperationException($"SetInformationJobObject(KILL_ON_JOB_CLOSE) failed: {err}.");
        }

        return (job, (bool)nonInheritOk);
    }

    public static void AssignChildToJob(SafeFileHandle job, Process child)
    {
        BOOL ok = PInvoke.AssignProcessToJobObject(job, child.SafeHandle);
        if (!ok)
        {
            int err = Marshal.GetLastWin32Error();
            try { child.Kill(); } catch { }
            throw new InvalidOperationException($"AssignProcessToJobObject failed for child PID {child.Id}: Win32 error {err}.");
        }
    }

    /// <summary>
    /// Fail-closed process inspection (SR-08): queries elevation token, executable path, and process start time.
    /// Returns SafeForNonElevatedInput=false on elevation OR any error/ACCESS_DENIED.
    /// </summary>
    public static unsafe ElevationCheckResult InspectProcessElevationFailClosed(uint pid)
    {
        if (pid == 0)
        {
            return new ElevationCheckResult(0, false, true, false, 0, string.Empty, "PID 0 invalid");
        }

        HANDLE hProc = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc.IsNull)
        {
            int err = Marshal.GetLastWin32Error();
            return new ElevationCheckResult(pid, false, true, false, 0, string.Empty, $"OpenProcess failed/denied ({err})");
        }

        try
        {
            Span<char> pathBuf = stackalloc char[512];
            uint pathLen = (uint)pathBuf.Length;
            string exePath = PInvoke.QueryFullProcessImageName(
                new SafeFileHandle((nint)hProc.Value, ownsHandle: false),
                PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32,
                pathBuf,
                ref pathLen)
                ? new string(pathBuf[..(int)pathLen])
                : string.Empty;

            long startTicksUtc = 0;
            try
            {
                using Process managedProc = Process.GetProcessById((int)pid);
                startTicksUtc = managedProc.StartTime.ToUniversalTime().Ticks;
            }
            catch
            {
                return new ElevationCheckResult(pid, false, true, false, 0, exePath, "Process StartTime unreadable");
            }

            HANDLE hToken = default;
            if (!PInvoke.OpenProcessToken(hProc, TOKEN_ACCESS_MASK.TOKEN_QUERY, &hToken))
            {
                int err = Marshal.GetLastWin32Error();
                return new ElevationCheckResult(pid, false, true, false, startTicksUtc, exePath, $"OpenProcessToken failed/denied ({err})");
            }

            try
            {
                TOKEN_ELEVATION elevation = default;
                uint returnLength = 0;
                if (!PInvoke.GetTokenInformation(
                        hToken,
                        TOKEN_INFORMATION_CLASS.TokenElevation,
                        &elevation,
                        (uint)sizeof(TOKEN_ELEVATION),
                        &returnLength))
                {
                    int err = Marshal.GetLastWin32Error();
                    return new ElevationCheckResult(pid, false, true, false, startTicksUtc, exePath, $"GetTokenInformation failed ({err})");
                }

                bool isElevated = elevation.TokenIsElevated != 0;
                return new ElevationCheckResult(
                    Pid: pid,
                    IsElevated: isElevated,
                    AccessDeniedOrFailed: false,
                    SafeForNonElevatedInput: !isElevated,
                    ProcessStartTicksUtc: startTicksUtc,
                    ExecutablePath: exePath,
                    Detail: isElevated ? "TokenIsElevated=1" : "TokenIsElevated=0 (non-elevated)");
            }
            finally
            {
                PInvoke.CloseHandle(hToken);
            }
        }
        finally
        {
            PInvoke.CloseHandle(hProc);
        }
    }

    public static bool IsProcessElevatedOrInaccessible(uint pid) =>
        !InspectProcessElevationFailClosed(pid).SafeForNonElevatedInput;

    public static NamedPipeServerStream CreateCurrentUserOnlyPipeServer(string pipeName, int maxInstances = 8)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? userSid = identity.User
            ?? throw new InvalidOperationException("Cannot resolve current Windows user SID.");

        var pipeSecurity = new PipeSecurity();
        pipeSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            userSid,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            pipeName: pipeName,
            direction: PipeDirection.InOut,
            maxNumberOfServerInstances: maxInstances,
            transmissionMode: PipeTransmissionMode.Byte,
            options: PipeOptions.Asynchronous,
            inBufferSize: 16384,
            outBufferSize: 16384,
            pipeSecurity: pipeSecurity);
    }

    public static bool VerifyPipeDaclCurrentUserOnly(NamedPipeServerStream server)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? userSid = identity.User;
        if (userSid is null)
            return false;

        PipeSecurity sec = server.GetAccessControl();
        AuthorizationRuleCollection rules = sec.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        if (rules.Count == 0)
            return false;

        foreach (PipeAccessRule rule in rules)
        {
            if (rule.AccessControlType == AccessControlType.Allow && !Equals(rule.IdentityReference, userSid))
            {
                return false;
            }
        }

        return true;
    }

    public static void SuspendVerifiedDummyProcess(int targetPid, IReadOnlySet<int> ownedDummyPids)
    {
        VerifyDummyOwnership(targetPid, ownedDummyPids);
        using Process proc = Process.GetProcessById(targetPid);
        int ntStatus = NtSuspendProcess(proc.SafeHandle.DangerousGetHandle());
        if (ntStatus != 0)
        {
            throw new InvalidOperationException($"NtSuspendProcess failed for dummy PID {targetPid} with NTSTATUS 0x{ntStatus:X8}.");
        }
    }

    public static void ResumeVerifiedDummyProcess(int targetPid, IReadOnlySet<int> ownedDummyPids)
    {
        VerifyDummyOwnership(targetPid, ownedDummyPids);
        using Process proc = Process.GetProcessById(targetPid);
        int ntStatus = NtResumeProcess(proc.SafeHandle.DangerousGetHandle());
        if (ntStatus != 0)
        {
            throw new InvalidOperationException($"NtResumeProcess failed for dummy PID {targetPid} with NTSTATUS 0x{ntStatus:X8}.");
        }
    }

    private static void VerifyDummyOwnership(int targetPid, IReadOnlySet<int> ownedDummyPids)
    {
        if (!ownedDummyPids.Contains(targetPid))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Refusing to suspend/resume PID {targetPid} because it is not in the owned dummy PID set.");
        }

        using Process proc = Process.GetProcessById(targetPid);
        if (!string.Equals(proc.ProcessName, "Orbit.P009.Harness", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: PID {targetPid} has unexpected ProcessName '{proc.ProcessName}'. Refusing to touch.");
        }
    }
}
