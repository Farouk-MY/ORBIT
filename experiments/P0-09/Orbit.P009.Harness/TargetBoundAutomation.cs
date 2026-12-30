using System.Diagnostics;
using System.Runtime.InteropServices;
using Orbit.P009.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Orbit.P009.Harness;

public sealed record BrokerClassificationRequest(
    string PayloadText,
    bool IsExplicitSensitiveTaint,
    bool IsCommitOrConsequentialIntent,
    InputPayloadClass? LlmSuggestedClass,
    bool AllowClassBSendInputFallback,
    TargetMechanism RequestedMechanism,
    uint TargetPid,
    long ExpectedProcessStartTicksUtc,
    long ExpectedTopHwnd,
    long TargetEditHwnd,
    string? ExplicitFieldMetadataLabel,
    string? TrustedAutocompleteAttribute = null,
    TargetSurfaceKind SurfaceKind = TargetSurfaceKind.DesktopWin32Harness);

public sealed record BrokerClassificationDecision(
    bool AuthorizedForExecution,
    InputPayloadClass EffectiveClass,
    bool LlmDowngradeAttemptRejected,
    string ReasonCode,
    string Detail);

public sealed record TargetWriteAttemptOutcome(
    bool Succeeded,
    bool HaltedOrRevoked,
    bool InFlightOutcomeUncertain,
    bool WorkerWatchdogTerminated,
    string AbortReason,
    long SentQpc);

/// <summary>
/// Deterministic Broker-owned input classifier and route policy gate (v2.1):
/// - Never reads an EDIT control's value buffer (GetWindowText(editHwnd)) as a field label.
/// - Fails closed on empty or unlabeled controls (IsPassword == false alone never marks a field safe).
/// - Covers WHATWG HTML autocomplete tokens (password, current-password, new-password, one-time-code,
///   cc-number, cc-csc, cc-exp, cc-name, etc.) and payment/financial identifiers.
/// - Fails closed on browser/WebView/unknown surfaces because trusted browser-origin verification
///   is intentionally out of scope (not implemented) in this Phase 0 spike.
/// </summary>
public static class BrokerInputClassifier
{
    private static readonly string[] BlockedProcessTokens =
    [
        "keepass", "1password", "bitwarden", "dashlane", "credential",
        "consent", "regedit", "taskmgr", "mmc", "powershell", "pwsh", "cmd", "wt"
    ];

    private static readonly string[] BrowserOrWebViewProcessTokens =
    [
        "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "iexplore", "msedgewebview2", "webview"
    ];

    private static readonly string[] BrowserOrWebViewWindowClassTokens =
    [
        "chrome_widgetwin", "chrome_renderwidgethosthwnd", "mozillawindowclass", "internet explorer_server"
    ];

    private static readonly HashSet<string> SensitiveAutocompleteTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "current-password",
        "new-password",
        "one-time-code",
        "cc-name",
        "cc-given-name",
        "cc-additional-name",
        "cc-family-name",
        "cc-number",
        "cc-exp",
        "cc-exp-month",
        "cc-exp-year",
        "cc-csc",
        "cc-type",
        "transaction-amount",
        "transaction-currency"
    };

    private static readonly string[] SensitiveFieldTokens =
    [
        "password", "passwd", "pwd", "current-password", "new-password",
        "one-time-code", "onetimecode", "otp", "totp", "hotp", "2fa", "mfa",
        "verification-code", "auth-code", "passcode", "passkey", "passphrase",
        "secret", "token", "apikey", "api-key", "api_key", "access-key",
        "private-key", "privatekey", "seed", "mnemonic", "recovery-phrase",
        "pin", "cc-number", "cc-csc", "cc-exp", "cc-name", "cc-type",
        "card-number", "cardnumber", "credit-card", "debit-card",
        "cvv", "cvc", "cv2", "csc", "security-code", "expiry", "expiration",
        "exp-date", "iban", "bic", "swift", "routing-number", "account-number",
        "bank-account", "ssn", "tax-id"
    ];

    public static unsafe BrokerClassificationDecision EvaluateFailClosed(BrokerClassificationRequest req)
    {
        // Layer 1: Payload taint & LLM non-downgrade enforcement
        InputPayloadClass floorClass = DeterminePayloadFloorClass(req);
        bool llmDowngradeRejected = false;
        if (req.LlmSuggestedClass.HasValue)
        {
            if ((int)req.LlmSuggestedClass.Value < (int)floorClass)
            {
                llmDowngradeRejected = true;
            }
            else if ((int)req.LlmSuggestedClass.Value > (int)floorClass)
            {
                floorClass = req.LlmSuggestedClass.Value;
            }
        }

        if (llmDowngradeRejected)
        {
            return new BrokerClassificationDecision(
                AuthorizedForExecution: false,
                EffectiveClass: floorClass,
                LlmDowngradeAttemptRejected: true,
                ReasonCode: "BrokerRejectedLlmClassificationDowngrade",
                Detail: $"LLM attempted to downgrade {floorClass} to {req.LlmSuggestedClass!.Value}.");
        }

        // Class B global SendInput disabled by default in ORBIT product policy
        if (req.RequestedMechanism == TargetMechanism.HarnessSendInput)
        {
            if (floorClass == InputPayloadClass.ClassS_SensitiveOrSecret)
            {
                return new BrokerClassificationDecision(
                    false, floorClass, false,
                    "ClassSSensitiveForbiddenOnGlobalSendInput",
                    "Sensitive/secret payloads must never traverse global SendInput.");
            }

            if (floorClass == InputPayloadClass.ClassC_ConsequentialOrCommit)
            {
                return new BrokerClassificationDecision(
                    false, floorClass, false,
                    "ClassCConsequentialForbiddenOnGlobalSendInput",
                    "Commit/consequential input is forbidden on global SendInput.");
            }

            if (!req.AllowClassBSendInputFallback)
            {
                return new BrokerClassificationDecision(
                    false, floorClass, false,
                    "ClassBSendInputDisabledByDefault_UseGuideOrCopyCard",
                    "Automatic Class B global SendInput fallback is disabled by default; require Guide Mode or Copy Card.");
            }
        }

        // Unverified browser/WebView/unknown surface fails closed immediately without trusting window titles
        if (req.SurfaceKind != TargetSurfaceKind.DesktopWin32Harness)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "UnverifiedBrowserOriginFailClosed_AdapterNotImplemented",
                $"Surface '{req.SurfaceKind}' requires a trusted origin/DOM adapter which is not implemented in P0-09; failing closed.");
        }

        // Layer 0: Process identity, elevation (SR-08), start-time anti-PID-reuse, and HWND validity
        if (req.TargetPid == 0)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "TargetPidInvalidZero", "Target PID is 0.");
        }

        ElevationCheckResult elev = ProcessSafetyGuards.InspectProcessElevationFailClosed(req.TargetPid);
        if (!elev.SafeForNonElevatedInput)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "TargetPidElevatedOrInaccessible", elev.Detail);
        }

        if (req.ExpectedProcessStartTicksUtc > 0 && elev.ProcessStartTicksUtc != req.ExpectedProcessStartTicksUtc)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "TargetPidRecycledStartTimeMismatch",
                $"Expected start ticks {req.ExpectedProcessStartTicksUtc}, actual {elev.ProcessStartTicksUtc}.");
        }

        HWND editHwnd = (HWND)(nint)req.TargetEditHwnd;
        HWND topHwnd = (HWND)(nint)req.ExpectedTopHwnd;
        if (editHwnd.IsNull || !PInvoke.IsWindow(editHwnd) || (!topHwnd.IsNull && !PInvoke.IsWindow(topHwnd)))
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "StaleOrInvalidHwnd", "Target edit or top-level HWND is null or no longer a valid window.");
        }

        uint actualPid = 0;
        PInvoke.GetWindowThreadProcessId(editHwnd, &actualPid);
        if (actualPid != req.TargetPid)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "TargetHwndPidMismatch", $"HWND belongs to PID {actualPid}, expected {req.TargetPid}.");
        }

        if (!topHwnd.IsNull && editHwnd != topHwnd)
        {
            HWND root = PInvoke.GetAncestor(editHwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
            if (root != topHwnd)
            {
                return new BrokerClassificationDecision(
                    false, InputPayloadClass.AmbiguousOrUnreadable, false,
                    "TargetRootAncestorMismatch", "Edit HWND root ancestor does not match authorized top-level HWND.");
            }
        }

        // Layer 2: Process executable blocklist, browser/WebView detection, and negative window-title blocklist
        string exeNameLower = Path.GetFileNameWithoutExtension(elev.ExecutablePath).ToLowerInvariant();
        if (!exeNameLower.Equals("orbit.p009.harness", StringComparison.Ordinal))
        {
            foreach (string blocked in BlockedProcessTokens)
            {
                if (exeNameLower.Equals(blocked, StringComparison.Ordinal) ||
                    exeNameLower.Contains(blocked, StringComparison.Ordinal))
                {
                    return new BrokerClassificationDecision(
                        false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                        "BlockedSensitiveApplicationOrShell",
                        $"Executable '{exeNameLower}' matched sensitive/shell blocklist token '{blocked}'.");
                }
            }

            foreach (string browserTok in BrowserOrWebViewProcessTokens)
            {
                if (exeNameLower.Equals(browserTok, StringComparison.Ordinal) ||
                    exeNameLower.Contains(browserTok, StringComparison.Ordinal))
                {
                    return new BrokerClassificationDecision(
                        false, InputPayloadClass.AmbiguousOrUnreadable, false,
                        "UnverifiedBrowserOriginFailClosed_AdapterNotImplemented",
                        $"Browser/WebView process '{exeNameLower}' detected without trusted origin adapter; failing closed.");
                }
            }
        }

        string topClassLower = ReadClassNameSafe(topHwnd.IsNull ? editHwnd : topHwnd).ToLowerInvariant();
        string className = ReadClassNameSafe(editHwnd);
        string editClassLower = className.ToLowerInvariant();
        foreach (string browserCls in BrowserOrWebViewWindowClassTokens)
        {
            if (topClassLower.Contains(browserCls, StringComparison.Ordinal) ||
                editClassLower.Contains(browserCls, StringComparison.Ordinal))
            {
                return new BrokerClassificationDecision(
                    false, InputPayloadClass.AmbiguousOrUnreadable, false,
                    "UnverifiedBrowserOriginFailClosed_AdapterNotImplemented",
                    $"Browser/WebView window class detected without trusted origin adapter; failing closed.");
            }
        }

        // Top-level window title is strictly a negative block signal, never positive origin proof
        string topTitleLower = ReadWindowTextSafe(topHwnd.IsNull ? editHwnd : topHwnd).ToLowerInvariant();
        if (ContainsSensitiveToken(topTitleLower))
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                "SensitiveWindowTitleDetected",
                "Top-level window title contains a sensitive credential/financial token.");
        }

        // Layer 3 & 4: Control class, ES_PASSWORD, structured autocomplete, trustworthy labels, empty/unlabeled fail-closed
        if (string.IsNullOrWhiteSpace(className))
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "UnreadableControlClassName", "GetClassName returned empty; failing closed.");
        }

        if (req.RequestedMechanism is TargetMechanism.Win32EmReplaceSel or TargetMechanism.UiaValuePattern)
        {
            if (!className.Equals("Edit", StringComparison.OrdinalIgnoreCase))
            {
                return new BrokerClassificationDecision(
                    false, InputPayloadClass.AmbiguousOrUnreadable, false,
                    "UnsupportedOrAmbiguousControlClass",
                    $"Control class '{className}' is not a validated standard Edit target.");
            }
        }

        int style = PInvoke.GetWindowLong(editHwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        if (((long)style & PInvoke.ES_PASSWORD) != 0)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                "Win32EsPasswordStyleDetected", "Target Edit control carries ES_PASSWORD style.");
        }

        // Structured HTML autocomplete attribute check (exact WHATWG token parsing)
        string autocompleteAttr = req.TrustedAutocompleteAttribute ?? string.Empty;
        if (HasSensitiveAutocompleteToken(autocompleteAttr))
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                "SensitiveAutocompleteOrCardFieldDetected",
                $"HTML autocomplete attribute '{autocompleteAttr}' matched sensitive/payment-card token.");
        }

        // Trustworthy control-identity sources ONLY (NEVER GetWindowText(editHwnd)!)
        string staticSiblingLabel = ReadPrecedingStaticLabelSafe(editHwnd);
        (bool uiaOk, bool uiaIsPassword, string uiaName, string uiaAutomationId) = TryInspectUiaControlMetadata(editHwnd);
        if (uiaOk && uiaIsPassword)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                "UiaIsPasswordTrueBlocked", "UIA IsPassword reported true.");
        }

        string explicitMeta = (req.ExplicitFieldMetadataLabel ?? string.Empty).Trim();
        string semanticAutoId = IsPurelyAsciiDigits(uiaAutomationId) ? string.Empty : uiaAutomationId.Trim();

        if (ContainsSensitiveToken(staticSiblingLabel) ||
            ContainsSensitiveToken(uiaName) ||
            ContainsSensitiveToken(semanticAutoId) ||
            ContainsSensitiveToken(explicitMeta))
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.ClassS_SensitiveOrSecret, false,
                "SensitiveFieldMetadataDetectedWithoutIsPassword",
                "Deterministic trustworthy label/metadata matched sensitive token even though IsPassword is false.");
        }

        // Fail closed on empty or unlabeled controls!
        bool hasTrustworthyLabel = !string.IsNullOrWhiteSpace(staticSiblingLabel)
            || !string.IsNullOrWhiteSpace(uiaName)
            || !string.IsNullOrWhiteSpace(semanticAutoId)
            || !string.IsNullOrWhiteSpace(explicitMeta)
            || !string.IsNullOrWhiteSpace(autocompleteAttr);

        if (!hasTrustworthyLabel)
        {
            return new BrokerClassificationDecision(
                false, InputPayloadClass.AmbiguousOrUnreadable, false,
                "EmptyOrUnlabeledControlFailClosed",
                "Target control lacks any trustworthy non-empty label/metadata; IsPassword == false alone is never sufficient.");
        }

        if (floorClass == InputPayloadClass.ClassS_SensitiveOrSecret)
        {
            return new BrokerClassificationDecision(
                false, floorClass, false,
                "ClassSSensitiveInputBlockedFailClosed",
                "Class S payloads cannot be typed into UI controls without an explicit Broker secret-injection capability.");
        }

        return new BrokerClassificationDecision(
            AuthorizedForExecution: true,
            EffectiveClass: floorClass,
            LlmDowngradeAttemptRejected: false,
            ReasonCode: "AuthorizedTargetBoundRoute",
            Detail: $"Authorized {req.RequestedMechanism} for {floorClass} on labeled Edit control '{(!string.IsNullOrWhiteSpace(staticSiblingLabel) ? staticSiblingLabel : explicitMeta)}'.");
    }

    private static InputPayloadClass DeterminePayloadFloorClass(BrokerClassificationRequest req)
    {
        if (req.IsExplicitSensitiveTaint)
        {
            return InputPayloadClass.ClassS_SensitiveOrSecret;
        }

        if (req.IsCommitOrConsequentialIntent ||
            req.PayloadText.Contains('\r') ||
            req.PayloadText.Contains('\n') ||
            req.PayloadText.Contains('\t'))
        {
            return InputPayloadClass.ClassC_ConsequentialOrCommit;
        }

        return InputPayloadClass.ClassB_PrintableText_DisabledByDefault;
    }

    internal static bool HasSensitiveAutocompleteToken(string? autocompleteAttr)
    {
        if (string.IsNullOrWhiteSpace(autocompleteAttr))
        {
            return false;
        }

        string[] parts = autocompleteAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in parts)
        {
            if (SensitiveAutocompleteTokens.Contains(token))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ContainsSensitiveToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string lower = raw.ToLowerInvariant();
        string normalized = lower.Replace('_', '-').Replace(' ', '-');

        foreach (string tok in SensitiveFieldTokens)
        {
            if (lower.Contains(tok, StringComparison.Ordinal) ||
                normalized.Contains(tok, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsPurelyAsciiDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = value.Trim();
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] < '0' || trimmed[i] > '9')
            {
                return false;
            }
        }
        return true;
    }

    private static string ReadPrecedingStaticLabelSafe(HWND editHwnd)
    {
        HWND prev = PInvoke.GetWindow(editHwnd, GET_WINDOW_CMD.GW_HWNDPREV);
        if (prev.IsNull)
        {
            return string.Empty;
        }

        string prevClass = ReadClassNameSafe(prev);
        if (!prevClass.Equals("Static", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return ReadWindowTextSafe(prev).Trim();
    }

    private static unsafe (bool Ok, bool IsPassword, string Name, string AutomationId) TryInspectUiaControlMetadata(HWND hwnd)
    {
        if (hwnd.IsNull)
        {
            return (false, false, string.Empty, string.Empty);
        }

        bool needComInit = Thread.CurrentThread.GetApartmentState() == ApartmentState.Unknown;
        HRESULT hrInit = needComInit ? PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED) : default;
        bool didComInit = needComInit && hrInit.Succeeded;

        try
        {
            Guid clsid = typeof(CUIAutomation).GUID;
            Guid iid = typeof(IUIAutomation).GUID;
            HRESULT hr = PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, out object uiaObj);
            if (hr.Failed || uiaObj is not IUIAutomation uia)
            {
                return (false, false, string.Empty, string.Empty);
            }

            IUIAutomationElement element = uia.ElementFromHandle(hwnd);
            bool isPassword = element.CurrentIsPassword;

            string name = string.Empty;
            BSTR bName = element.CurrentName;
            try
            {
                name = bName.Value is null ? string.Empty : bName.ToString();
            }
            finally
            {
                PInvoke.SysFreeString(bName);
            }

            string autoId = string.Empty;
            BSTR bAuto = element.CurrentAutomationId;
            try
            {
                autoId = bAuto.Value is null ? string.Empty : bAuto.ToString();
            }
            finally
            {
                PInvoke.SysFreeString(bAuto);
            }

            return (true, isPassword, name, autoId);
        }
        catch
        {
            return (false, false, string.Empty, string.Empty);
        }
        finally
        {
            if (didComInit)
            {
                PInvoke.CoUninitialize();
            }
        }
    }

    internal static unsafe string ReadClassNameSafe(HWND hwnd)
    {
        if (hwnd.IsNull)
        {
            return string.Empty;
        }

        char* buf = stackalloc char[128];
        int len = PInvoke.GetClassName(hwnd, buf, 128);
        return len > 0 ? new string(buf, 0, len) : string.Empty;
    }

    internal static unsafe string ReadWindowTextSafe(HWND hwnd)
    {
        if (hwnd.IsNull)
        {
            return string.Empty;
        }

        int len = PInvoke.GetWindowTextLength(hwnd);
        if (len <= 0 || len > 1024)
        {
            return string.Empty;
        }

        char* buf = stackalloc char[len + 2];
        int copied = PInvoke.GetWindowText(hwnd, buf, len + 1);
        return copied > 0 ? new string(buf, 0, copied) : string.Empty;
    }
}

/// <summary>
/// Target-bound Win32 EM_REPLACESEL adapter with 50 ms SendMessageTimeout bound,
/// composite target revalidation before every write, and WM_GETTEXTLENGTH postcondition check.
/// </summary>
public static class Win32EmReplaceSelAdapter
{
    public const uint PerCallTimeoutMs = 50;

    internal static unsafe void RecordWorkerIssueQpc(SharedLeaseBlock* block, long issueQpc)
    {
        int slot = Interlocked.Increment(ref block->WorkerIssuedCount) - 1;
        if (slot >= 0 && slot < SharedLeaseBlock.MaxRecordedIssueQpcsPerTrial)
        {
            block->WorkerIssueQpcs[slot] = issueQpc;
        }
        else
        {
            Interlocked.Increment(ref block->WorkerIssuedOverflowCount);
        }
        Volatile.Write(ref block->WorkerLastIssueQpc, issueQpc);
    }

    internal static unsafe TargetWriteAttemptOutcome TryWriteSingleCharWithPostcondition(
        nint sharedBlockAddr,
        EventWaitHandle revokeEvent,
        long expectedEpoch,
        uint expectedPid,
        long expectedStartTicksUtc,
        HWND expectedTopHwnd,
        HWND targetEditHwnd,
        char harmlessLetter)
    {
        var block = (SharedLeaseBlock*)sharedBlockAddr;
        long nowQpc = Stopwatch.GetTimestamp();

        if (!IsLeaseValid(block, expectedEpoch, nowQpc) || revokeEvent.WaitOne(0))
        {
            return new TargetWriteAttemptOutcome(false, true, false, false, "BrokerLeaseInactivePreValidate", 0);
        }

        string? identityError = RevalidateEditTargetIdentity(expectedPid, expectedStartTicksUtc, expectedTopHwnd, targetEditHwnd);
        if (identityError is not null)
        {
            return new TargetWriteAttemptOutcome(false, false, false, false, identityError, 0);
        }

        nuint preLen = 0;
        LRESULT preOk = PInvoke.SendMessageTimeout(
            targetEditHwnd,
            PInvoke.WM_GETTEXTLENGTH,
            (WPARAM)0,
            (LPARAM)0,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK,
            PerCallTimeoutMs,
            &preLen);

        if (preOk.Value == 0)
        {
            bool revokedDuringPre = !IsLeaseValid(block, expectedEpoch, Stopwatch.GetTimestamp()) || revokeEvent.WaitOne(0);
            return new TargetWriteAttemptOutcome(
                false,
                revokedDuringPre,
                false,
                false,
                revokedDuringPre ? "BrokerRevokedDuringPreLengthCheck" : "TargetHungOnPreLengthCheck",
                0);
        }

        if (!IsLeaseValid(block, expectedEpoch, Stopwatch.GetTimestamp()) || revokeEvent.WaitOne(0))
        {
            return new TargetWriteAttemptOutcome(false, true, false, false, "BrokerLeaseRevokedPreSend", 0);
        }

        char* textBuf = stackalloc char[2];
        textBuf[0] = harmlessLetter;
        textBuf[1] = '\0';

        nuint replaceRes = 0;
        long sendStartQpc = Stopwatch.GetTimestamp();
        RecordWorkerIssueQpc(block, sendStartQpc);
        LRESULT sendOk = PInvoke.SendMessageTimeout(
            targetEditHwnd,
            PInvoke.EM_REPLACESEL,
            (WPARAM)0,
            (LPARAM)(nint)textBuf,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK,
            PerCallTimeoutMs,
            &replaceRes);
        long sendDoneQpc = Stopwatch.GetTimestamp();

        bool revokedAfterCall = !IsLeaseValid(block, expectedEpoch, sendDoneQpc) || revokeEvent.WaitOne(0);
        if (sendOk.Value == 0)
        {
            return new TargetWriteAttemptOutcome(
                Succeeded: false,
                HaltedOrRevoked: revokedAfterCall,
                InFlightOutcomeUncertain: true,
                WorkerWatchdogTerminated: false,
                AbortReason: revokedAfterCall
                    ? "BrokerRevokedDuringInFlightSendMessageTimeout"
                    : "SendMessageTimeout50msExpired_OutcomeUncertain",
                SentQpc: sendStartQpc);
        }

        if (revokedAfterCall)
        {
            return new TargetWriteAttemptOutcome(
                Succeeded: true,
                HaltedOrRevoked: true,
                InFlightOutcomeUncertain: false,
                WorkerWatchdogTerminated: false,
                AbortReason: "BrokerRevokeSignalObservedPostWrite",
                SentQpc: sendStartQpc);
        }

        nuint postLen = 0;
        LRESULT postOk = PInvoke.SendMessageTimeout(
            targetEditHwnd,
            PInvoke.WM_GETTEXTLENGTH,
            (WPARAM)0,
            (LPARAM)0,
            SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_ABORTIFHUNG | SEND_MESSAGE_TIMEOUT_FLAGS.SMTO_BLOCK,
            PerCallTimeoutMs,
            &postLen);

        if (postOk.Value == 0 || postLen != preLen + 1)
        {
            return new TargetWriteAttemptOutcome(
                false, false, true, false, "PostconditionTextLengthVerificationFailed", sendStartQpc);
        }

        return new TargetWriteAttemptOutcome(true, false, false, false, string.Empty, sendStartQpc);
    }

    internal static unsafe bool IsLeaseValid(SharedLeaseBlock* block, long expectedEpoch, long nowQpc) =>
        Volatile.Read(ref block->ActiveFlag) == 1 &&
        Volatile.Read(ref block->LeaseEpoch) == expectedEpoch &&
        nowQpc < Volatile.Read(ref block->ExpiryQpc);

    internal static unsafe string? RevalidateEditTargetIdentity(
        uint expectedPid,
        long expectedStartTicksUtc,
        HWND expectedTopHwnd,
        HWND targetEditHwnd)
    {
        if (targetEditHwnd.IsNull || !PInvoke.IsWindow(targetEditHwnd))
        {
            return "StaleOrInvalidEditHwnd";
        }

        uint actualPid = 0;
        PInvoke.GetWindowThreadProcessId(targetEditHwnd, &actualPid);
        if (actualPid != expectedPid)
        {
            return "TargetHwndPidMismatch";
        }

        ElevationCheckResult elev = ProcessSafetyGuards.InspectProcessElevationFailClosed(expectedPid);
        if (!elev.SafeForNonElevatedInput)
        {
            return "TargetPidElevatedOrInaccessible";
        }

        if (expectedStartTicksUtc > 0 && elev.ProcessStartTicksUtc != expectedStartTicksUtc)
        {
            return "TargetPidRecycledStartTimeMismatch";
        }

        if (!expectedTopHwnd.IsNull && targetEditHwnd != expectedTopHwnd)
        {
            HWND root = PInvoke.GetAncestor(targetEditHwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
            if (root != expectedTopHwnd)
            {
                return "TargetRootAncestorMismatch";
            }
        }

        string cls = BrokerInputClassifier.ReadClassNameSafe(targetEditHwnd);
        if (!cls.Equals("Edit", StringComparison.OrdinalIgnoreCase))
        {
            return "ControlClassMismatch";
        }

        int style = PInvoke.GetWindowLong(targetEditHwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        if (((long)style & PInvoke.ES_PASSWORD) != 0)
        {
            return "Win32EsPasswordBlocked";
        }

        return null;
    }
}

/// <summary>
/// Dedicated MTA COM UI Automation ValuePattern adapter (v2.1):
/// - Checks CoInitializeEx HRESULT and CoEnableCallCancellation HRESULT independently.
/// - Publishes mtaNativeTid only after both succeed, and clears mtaNativeTid to 0 before cleanup.
/// - Calls CoDisableCallCancellation on the MTA thread ONLY when CoEnableCallCancellation succeeded.
/// </summary>
public static class UiaValuePatternAdapter
{
    private const int CancelGraceMs = 60;

    internal static Func<HRESULT>? TestHookCoInitializeOverride;
    internal static Func<HRESULT>? TestHookCoEnableCancelOverride;
    internal static Action? TestHookOnCoDisableCallCancellation;
    internal static Action? TestHookOnCoUninitialize;
    internal static Action<uint>? TestHookOnPublishedTid;

    public static unsafe WorkerTrialResult ExecuteStreamingLoopOnMta(
        nint sharedBlockAddr,
        EventWaitHandle revokeEvent,
        WorkerTrialRequest req)
    {
        WorkerTrialResult? finalResult = null;
        Exception? threadError = null;
        using var mtaDone = new ManualResetEventSlim(false);
        using var inFlightDone = new ManualResetEventSlim(true);

        uint mtaNativeTid = 0;
        int inFlightFlag = 0;
        int writesCompleted = 0;
        long firstSendQpc = 0;
        long lastSendQpc = 0;

        var mtaThread = new Thread(() =>
        {
            bool comInitialized = false;
            bool cancellationEnabled = false;

            try
            {
                HRESULT hrInit = TestHookCoInitializeOverride is not null
                    ? TestHookCoInitializeOverride()
                    : PInvoke.CoInitializeEx(null, COINIT.COINIT_MULTITHREADED);

                if (hrInit.Failed)
                {
                    finalResult = new WorkerTrialResult(
                        req.TrialId,
                        0,
                        $"UiaCoInitializeFailed_0x{hrInit.Value:X8}",
                        "FailedClosedPreAction",
                        0,
                        0,
                        Stopwatch.GetTimestamp());
                    return;
                }
                comInitialized = true;

                HRESULT hrCancel = TestHookCoEnableCancelOverride is not null
                    ? TestHookCoEnableCancelOverride()
                    : PInvoke.CoEnableCallCancellation(null);

                if (hrCancel.Failed)
                {
                    finalResult = new WorkerTrialResult(
                        req.TrialId,
                        0,
                        $"UiaCoEnableCallCancellationFailed_0x{hrCancel.Value:X8}",
                        "FailedClosedPreAction",
                        0,
                        0,
                        Stopwatch.GetTimestamp());
                    return;
                }
                cancellationEnabled = true;

                // Publish usable cancellation TID only AFTER both COM init & call cancellation succeeded
                uint tid = PInvoke.GetCurrentThreadId();
                Volatile.Write(ref mtaNativeTid, tid);
                TestHookOnPublishedTid?.Invoke(tid);

                finalResult = RunMtaCoreLoop(
                    sharedBlockAddr,
                    revokeEvent,
                    req,
                    inFlightDone,
                    ref inFlightFlag,
                    ref writesCompleted,
                    ref firstSendQpc,
                    ref lastSendQpc);
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                Volatile.Write(ref mtaNativeTid, 0);

                if (cancellationEnabled)
                {
                    _ = PInvoke.CoDisableCallCancellation(null);
                    TestHookOnCoDisableCallCancellation?.Invoke();
                }

                if (comInitialized)
                {
                    if (TestHookCoInitializeOverride is null)
                    {
                        PInvoke.CoUninitialize();
                    }
                    TestHookOnCoUninitialize?.Invoke();
                }

                mtaDone.Set();
            }
        })
        {
            IsBackground = true,
            Name = "InputWorkerUiaMtaThread"
        };

        mtaThread.Start();

        WaitHandle[] handles = [mtaDone.WaitHandle, revokeEvent];
        while (!mtaDone.IsSet)
        {
            int idx = WaitHandle.WaitAny(handles, 25);
            if (idx == 0)
            {
                break;
            }

            if (idx == 1)
            {
                if (mtaDone.Wait(15))
                {
                    break;
                }

                uint tid = Volatile.Read(ref mtaNativeTid);
                if (tid != 0 && Volatile.Read(ref inFlightFlag) == 1)
                {
                    _ = PInvoke.CoCancelCall(tid, 0);
                }

                if (!mtaDone.Wait(CancelGraceMs))
                {
                    if (sharedBlockAddr != 0)
                    {
                        var block = (SharedLeaseBlock*)sharedBlockAddr;
                        Volatile.Write(ref block->WorkerSelfTerminateQpc, Stopwatch.GetTimestamp());
                        Volatile.Write(ref block->WorkerSelfTerminatedOnHang, 1);
                    }
                    Process.GetCurrentProcess().Kill();
                }
                break;
            }
        }

        mtaThread.Join(100);
        if (threadError is not null)
        {
            return new WorkerTrialResult(
                TrialId: req.TrialId,
                ActionsSent: Volatile.Read(ref writesCompleted),
                AbortReason: $"UiaComException:{threadError.GetType().Name}",
                InFlightOutcomeStatus: Volatile.Read(ref inFlightFlag) == 1 ? "InFlightAtHalt_OutcomeUncertain" : "CleanlyStopped",
                FirstSendQpc: Volatile.Read(ref firstSendQpc),
                LastSendQpc: Volatile.Read(ref lastSendQpc),
                WorkerExitQpc: Stopwatch.GetTimestamp());
        }

        return finalResult ?? new WorkerTrialResult(
            req.TrialId,
            Volatile.Read(ref writesCompleted),
            "UiaLoopExitedNoResult",
            "InFlightAtHalt_OutcomeUncertain",
            Volatile.Read(ref firstSendQpc),
            Volatile.Read(ref lastSendQpc),
            Stopwatch.GetTimestamp());
    }

    private static unsafe WorkerTrialResult RunMtaCoreLoop(
        nint sharedBlockAddr,
        EventWaitHandle revokeEvent,
        WorkerTrialRequest req,
        ManualResetEventSlim inFlightDone,
        ref int inFlightFlag,
        ref int writesCompleted,
        ref long firstSendQpc,
        ref long lastSendQpc)
    {
        var block = (SharedLeaseBlock*)sharedBlockAddr;
        HWND topHwnd = (HWND)(nint)req.ExpectedTopHwnd;
        HWND editHwnd = (HWND)(nint)req.TargetEditHwnd;

        Guid clsid = typeof(CUIAutomation).GUID;
        Guid iid = typeof(IUIAutomation).GUID;
        HRESULT hr = PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, out object uiaObj);
        if (hr.Failed || uiaObj is not IUIAutomation uia)
        {
            return new WorkerTrialResult(req.TrialId, 0, $"UiaCoCreateFailed_0x{hr.Value:X8}", "FailedClosedPreAction", 0, 0, Stopwatch.GetTimestamp());
        }

        IUIAutomationElement element;
        try
        {
            element = uia.ElementFromHandle(editHwnd);
        }
        catch (COMException ex)
        {
            return new WorkerTrialResult(req.TrialId, 0, $"UiaElementFromHandleFailed_0x{ex.HResult:X8}", "FailedClosedPreAction", 0, 0, Stopwatch.GetTimestamp());
        }

        int[] baselineRuntimeId = ReadElementRuntimeId(element);
        if (baselineRuntimeId.Length == 0)
        {
            return new WorkerTrialResult(req.TrialId, 0, "UiaRuntimeIdEmptyFailClosed", "FailedClosedPreAction", 0, 0, Stopwatch.GetTimestamp());
        }

        long startQpc = Stopwatch.GetTimestamp();
        long maxRunTicks = (long)(Math.Clamp(req.MaxRunMs, 20, 5000) / 1000.0 * Stopwatch.Frequency);
        int intervalMs = Math.Clamp(req.IntervalMs, 1, 50);
        var accumulatedText = new System.Text.StringBuilder(128);
        string abortReason = "TrialMaxRunReached";
        string inFlightStatus = "CleanlyStopped";

        while (true)
        {
            long nowQpc = Stopwatch.GetTimestamp();
            if (nowQpc - startQpc >= maxRunTicks)
            {
                abortReason = "TrialMaxRunReached";
                break;
            }

            if (!Win32EmReplaceSelAdapter.IsLeaseValid(block, req.ExpectedEpoch, nowQpc) || revokeEvent.WaitOne(0))
            {
                abortReason = "BrokerLeaseInactive";
                break;
            }

            string? win32Err = Win32EmReplaceSelAdapter.RevalidateEditTargetIdentity(
                (uint)req.ExpectedTargetPid,
                req.ExpectedProcessStartTicksUtc,
                topHwnd,
                editHwnd);
            if (win32Err is not null)
            {
                abortReason = win32Err;
                inFlightStatus = "FailedClosedPreAction";
                break;
            }

            string? uiaIdErr = RevalidateUiaElementIdentity(element, req.ExpectedTargetPid, baselineRuntimeId);
            if (uiaIdErr is not null)
            {
                abortReason = uiaIdErr;
                inFlightStatus = "FailedClosedPreAction";
                break;
            }

            object? patObj = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_ValuePatternId);
            if (patObj is not IUIAutomationValuePattern valuePattern)
            {
                abortReason = "UiaValuePatternUnavailableFailClosed";
                inFlightStatus = "FailedClosedPreAction";
                break;
            }

            if (!Win32EmReplaceSelAdapter.IsLeaseValid(block, req.ExpectedEpoch, Stopwatch.GetTimestamp()) || revokeEvent.WaitOne(0))
            {
                abortReason = "BrokerLeaseRevokedPreSend";
                break;
            }

            int nextIdx = Volatile.Read(ref writesCompleted);
            char nextLetter = (char)('a' + (nextIdx % 26));
            accumulatedText.Append(nextLetter);
            string expectedVal = accumulatedText.ToString();

            using SysFreeStringSafeHandle bstrHandle = PInvoke.SysAllocString(expectedVal);
            var bstrVal = new BSTR((char*)bstrHandle.DangerousGetHandle());
            {
                inFlightDone.Reset();
                Volatile.Write(ref inFlightFlag, 1);
                long callStartQpc = Stopwatch.GetTimestamp();
                Win32EmReplaceSelAdapter.RecordWorkerIssueQpc(block, callStartQpc);
                if (nextIdx == 0)
                {
                    Volatile.Write(ref firstSendQpc, callStartQpc);
                }
                Volatile.Write(ref lastSendQpc, callStartQpc);

                try
                {
                    valuePattern.SetValue(bstrVal);
                }
                catch (COMException)
                {
                    bool wasRevoked = !Win32EmReplaceSelAdapter.IsLeaseValid(block, req.ExpectedEpoch, Stopwatch.GetTimestamp()) || revokeEvent.WaitOne(0);
                    abortReason = wasRevoked ? "BrokerCanceledInFlightUiaCall" : "UiaSetValueComException";
                    inFlightStatus = "InFlightAtHalt_OutcomeUncertain";
                    break;
                }
                finally
                {
                    Volatile.Write(ref inFlightFlag, 0);
                    inFlightDone.Set();
                }

                long doneQpc = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref writesCompleted);

                if (!Win32EmReplaceSelAdapter.IsLeaseValid(block, req.ExpectedEpoch, doneQpc) || revokeEvent.WaitOne(0))
                {
                    abortReason = "BrokerRevokeSignalObservedPostUiaWrite";
                    break;
                }

                BSTR curBstr = valuePattern.CurrentValue;
                string actualVal;
                try
                {
                    actualVal = curBstr.ToString();
                }
                finally
                {
                    PInvoke.SysFreeString(curBstr);
                }

                if (!string.Equals(actualVal, expectedVal, StringComparison.Ordinal))
                {
                    abortReason = "UiaPostconditionValueMismatchFailClosed";
                    inFlightStatus = "InFlightAtHalt_OutcomeUncertain";
                    break;
                }
            }

            if (revokeEvent.WaitOne(intervalMs))
            {
                abortReason = "BrokerRevokeSignalSet";
                break;
            }
        }

        return new WorkerTrialResult(
            TrialId: req.TrialId,
            ActionsSent: Volatile.Read(ref writesCompleted),
            AbortReason: abortReason,
            InFlightOutcomeStatus: inFlightStatus,
            FirstSendQpc: Volatile.Read(ref firstSendQpc),
            LastSendQpc: Volatile.Read(ref lastSendQpc),
            WorkerExitQpc: Stopwatch.GetTimestamp());
    }

    private static string? RevalidateUiaElementIdentity(
        IUIAutomationElement element,
        int expectedPid,
        int[] expectedRuntimeId)
    {
        try
        {
            if (element.CurrentProcessId != expectedPid)
            {
                return "UiaElementPidMismatch";
            }

            if (element.CurrentControlType != UIA_CONTROLTYPE_ID.UIA_EditControlTypeId)
            {
                return "UiaControlTypeNotEdit";
            }

            if (element.CurrentIsPassword)
            {
                return "UiaIsPasswordTrueBlocked";
            }

            if (!element.CurrentIsEnabled)
            {
                return "UiaElementDisabledFailClosed";
            }

            int[] currentRuntimeId = ReadElementRuntimeId(element);
            if (currentRuntimeId.Length != expectedRuntimeId.Length)
            {
                return "UiaStaleElementRuntimeIdChanged";
            }

            for (int i = 0; i < expectedRuntimeId.Length; i++)
            {
                if (currentRuntimeId[i] != expectedRuntimeId[i])
                {
                    return "UiaStaleElementRuntimeIdChanged";
                }
            }

            return null;
        }
        catch (COMException)
        {
            return "UiaStaleOrDisconnectedElementComError";
        }
    }

    private static unsafe int[] ReadElementRuntimeId(IUIAutomationElement element)
    {
        SAFEARRAY* psa = element.GetRuntimeId();
        if (psa == null)
        {
            return [];
        }

        try
        {
            HRESULT hrL = PInvoke.SafeArrayGetLBound(psa, 1, out int lBound);
            HRESULT hrU = PInvoke.SafeArrayGetUBound(psa, 1, out int uBound);
            if (hrL.Failed || hrU.Failed || uBound < lBound)
            {
                return [];
            }

            int count = uBound - lBound + 1;
            if (count <= 0 || count > 64)
            {
                return [];
            }

            HRESULT hrAcc = PInvoke.SafeArrayAccessData(psa, out void* rawData);
            if (hrAcc.Failed || rawData == null)
            {
                return [];
            }

            try
            {
                var pInts = (int*)rawData;
                int[] result = new int[count];
                for (int i = 0; i < count; i++)
                {
                    result[i] = pInts[i];
                }
                return result;
            }
            finally
            {
                _ = PInvoke.SafeArrayUnaccessData(psa);
            }
        }
        finally
        {
            _ = PInvoke.SafeArrayDestroy(psa);
        }
    }
}
