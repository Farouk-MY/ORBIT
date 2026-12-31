using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Orbit.DualCursor.Poc;

/// <summary>
/// Target-bound UI Automation backend.
/// Executes InvokePattern, TogglePattern, ValuePattern, and ScrollPattern
/// WITHOUT moving the Windows user cursor (zero SendInput, zero SetCursorPos).
/// </summary>
public static class UiaTargetBackend
{
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    private static bool VerifyTargetIdentity(long expectedHwnd, uint expectedPid, out string? error)
    {
        var hwnd = new IntPtr(expectedHwnd);
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
        {
            error = "Target HWND is invalid or closed.";
            return false;
        }
        GetWindowThreadProcessId(hwnd, out uint actualPid);
        if (actualPid != expectedPid)
        {
            error = $"Target PID mismatch: expected {expectedPid}, actual {actualPid}.";
            return false;
        }
        error = null;
        return true;
    }

    private static AutomationElement? FindControlByName(long hwndRaw, string name)
    {
        var root = AutomationElement.FromHandle(new IntPtr(hwndRaw));
        var cond = new PropertyCondition(AutomationElement.NameProperty, name);
        return root.FindFirst(TreeScope.Descendants, cond)
               ?? root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, name));
    }

    public static AgentActionResult ExecuteAction(AgentActionRequest req, CancellationToken ct, Func<bool>? isEpochCurrent = null)
    {
        var sw = Stopwatch.StartNew();
        if (ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent()))
        {
            return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "Cancelled", "Cancelled before dispatch", 0);
        }

        if (!VerifyTargetIdentity(req.ExpectedTargetHwnd, req.ExpectedTargetPid, out var idErr))
        {
            return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "TargetMismatch", idErr, sw.Elapsed.TotalMilliseconds);
        }

        if (string.IsNullOrWhiteSpace(req.ElementAutomationId))
        {
            return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "Failed", "Missing ElementAutomationId", sw.Elapsed.TotalMilliseconds);
        }

        try
        {
            var el = FindControlByName(req.ExpectedTargetHwnd, req.ElementAutomationId);
            if (el is null)
            {
                return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "TargetMismatch", $"Control '{req.ElementAutomationId}' not found", sw.Elapsed.TotalMilliseconds);
            }

            if (ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent()))
            {
                return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "Cancelled", "Cancelled immediately prior to pattern call", sw.Elapsed.TotalMilliseconds);
            }

            switch (req.Kind)
            {
                case PointerActionKind.UnsupportedCanvasAction:
                {
                    bool hasInvoke = el.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                    bool hasValue = el.TryGetCurrentPattern(ValuePattern.Pattern, out _);
                    bool hasToggle = el.TryGetCurrentPattern(TogglePattern.Pattern, out _);
                    if (!hasInvoke && !hasValue && !hasToggle)
                    {
                        return new AgentActionResult(
                            req.ActionId,
                            Delivered: false,
                            TargetResponded: false,
                            InFlightAtInterruption: false,
                            OriginTag: "GuideMode_NoSupportedPattern",
                            PostconditionState: "GuideMode_UnsupportedTarget",
                            Detail: "Target exposes no Invoke/Value/Toggle UIA pattern. Failing closed to Guide Mode / Copy Card (no SendInput fallback).",
                            DurationMs: sw.Elapsed.TotalMilliseconds);
                    }
                    return new AgentActionResult(req.ActionId, false, false, false, "GuideMode_Check", "UnexpectedPatternPresent", "Control unexpectedly exposed a supported pattern", sw.Elapsed.TotalMilliseconds);
                }

                case PointerActionKind.ClickInvoke:
                {
                    if (!el.TryGetCurrentPattern(InvokePattern.Pattern, out var patObj) || patObj is not InvokePattern invoke)
                        return new AgentActionResult(req.ActionId, false, false, false, "UIA_Invoke", "GuideMode_UnsupportedTarget", "InvokePattern unsupported", sw.Elapsed.TotalMilliseconds);

                    invoke.Invoke();
                    bool interrupted = ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent());
                    return new AgentActionResult(req.ActionId, true, true, interrupted, "UIA_Invoke", interrupted ? "InFlightAtInterruption_Delivered" : "Verified", "InvokePattern dispatched", sw.Elapsed.TotalMilliseconds);
                }

                case PointerActionKind.Toggle:
                {
                    if (!el.TryGetCurrentPattern(TogglePattern.Pattern, out var patObj) || patObj is not TogglePattern toggle)
                        return new AgentActionResult(req.ActionId, false, false, false, "UIA_Toggle", "GuideMode_UnsupportedTarget", "TogglePattern unsupported", sw.Elapsed.TotalMilliseconds);

                    var before = toggle.Current.ToggleState;
                    toggle.Toggle();
                    var after = toggle.Current.ToggleState;
                    bool interrupted = ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent());
                    return new AgentActionResult(req.ActionId, true, before != after, interrupted, "UIA_Toggle", interrupted ? "InFlightAtInterruption_Delivered" : (before != after ? "Verified" : "Unchanged"), $"{before} -> {after}", sw.Elapsed.TotalMilliseconds);
                }

                case PointerActionKind.SetValue:
                {
                    if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out var patObj) || patObj is not ValuePattern value)
                        return new AgentActionResult(req.ActionId, false, false, false, "UIA_Value", "GuideMode_UnsupportedTarget", "ValuePattern unsupported", sw.Elapsed.TotalMilliseconds);

                    var text = req.ValuePayload ?? string.Empty;
                    value.SetValue(text);
                    var readBack = value.Current.Value;
                    bool ok = readBack == text;
                    bool interrupted = ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent());
                    return new AgentActionResult(req.ActionId, true, ok, interrupted, "UIA_Value", interrupted ? "InFlightAtInterruption_Delivered" : (ok ? "Verified" : "PostconditionMismatch"), $"readBackLen={readBack.Length}", sw.Elapsed.TotalMilliseconds);
                }

                case PointerActionKind.Scroll:
                {
                    if (!el.TryGetCurrentPattern(ScrollPattern.Pattern, out var patObj) || patObj is not ScrollPattern scroll)
                        return new AgentActionResult(req.ActionId, false, false, false, "UIA_Scroll", "GuideMode_UnsupportedTarget", "ScrollPattern unsupported", sw.Elapsed.TotalMilliseconds);

                    if (!scroll.Current.VerticallyScrollable)
                        return new AgentActionResult(req.ActionId, false, false, false, "UIA_Scroll", "Failed", "Not vertically scrollable", sw.Elapsed.TotalMilliseconds);

                    var beforePct = scroll.Current.VerticalScrollPercent;
                    var amt = req.ScrollDelta >= 0 ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement;
                    scroll.ScrollVertical(amt);
                    var afterPct = scroll.Current.VerticalScrollPercent;
                    bool moved = Math.Abs(afterPct - beforePct) > 0.1;
                    bool interrupted = ct.IsCancellationRequested || (isEpochCurrent is not null && !isEpochCurrent());
                    return new AgentActionResult(req.ActionId, true, moved, interrupted, "UIA_Scroll", interrupted ? "InFlightAtInterruption_Delivered" : (moved ? "Verified" : "Unchanged"), $"pct {beforePct:F1} -> {afterPct:F1}", sw.Elapsed.TotalMilliseconds);
                }

                default:
                    return new AgentActionResult(req.ActionId, false, false, false, "UIA_None", "Failed", $"Unsupported kind {req.Kind}", sw.Elapsed.TotalMilliseconds);
            }
        }
        catch (ElementNotAvailableException ex)
        {
            return new AgentActionResult(req.ActionId, false, false, false, "UIA_Error", "TargetMismatch", ex.Message, sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex)
        {
            return new AgentActionResult(req.ActionId, false, false, false, "UIA_Error", "Failed", ex.Message, sw.Elapsed.TotalMilliseconds);
        }
    }
}
