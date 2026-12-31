using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Orbit.DualCursor.Poc;

/// <summary>
/// Supplemental low-level WH_MOUSE_LL observer running on a dedicated message-loop thread.
/// - Handles nCode &lt; 0 immediately.
/// - ALWAYS calls CallNextHookEx (never suppresses or delays user input).
/// - Uses ONLY documented MSLLHOOKSTRUCT flags: LLMHF_INJECTED (0x1) and LLMHF_LOWER_IL_INJECTED (0x2).
/// - Does NOT claim an unflagged event is guaranteed physical hardware input.
/// </summary>
public sealed class PassiveMouseMonitor : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const uint WM_QUIT = 0x0012;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;
    private const int WM_MOUSEWHEEL = 0x020A;
    private const int WM_XBUTTONDOWN = 0x020B;

    private const uint LLMHF_INJECTED = 0x00000001;
    private const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern sbyte GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private readonly Action<string, int, int, long, bool> _onMouseEvent;
    private readonly ManualResetEventSlim _ready = new(false);
    private LowLevelMouseProc? _proc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hookHandle;
    private bool _disposed;

    public bool IsInstalled => _hookHandle != IntPtr.Zero;
    public string? InitializationError { get; private set; }
    public long UnflaggedEventsObserved => Interlocked.Read(ref _unflaggedCount);
    public long InjectedFlagEventsObserved => Interlocked.Read(ref _injectedCount);

    private long _unflaggedCount;
    private long _injectedCount;

    public PassiveMouseMonitor(Action<string, int, int, long, bool> onMouseEvent)
    {
        _onMouseEvent = onMouseEvent;
    }

    public bool TryInstall()
    {
        if (_thread is not null) return IsInstalled;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "ORBIT.DualCursor.MouseHook"
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
        return IsInstalled;
    }

    private void ThreadMain()
    {
        try
        {
            _threadId = GetCurrentThreadId();
            _proc = HookCallback;
            var hMod = GetModuleHandleW(null);
            _hookHandle = SetWindowsHookExW(WH_MOUSE_LL, _proc, hMod, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                InitializationError = $"SetWindowsHookExW(WH_MOUSE_LL) failed: Win32={Marshal.GetLastWin32Error()}";
            }
            _ready.Set();

            if (_hookHandle == IntPtr.Zero) return;

            while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0)
            {
                // Keep message pump responsive so Windows never silently removes the hook.
            }
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            _ready.Set();
        }
        finally
        {
            if (_hookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && lParam != IntPtr.Zero)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_MOUSEMOVE or WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_MOUSEWHEEL or WM_XBUTTONDOWN)
            {
                long qpc = Stopwatch.GetTimestamp();
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                bool injected = (data.flags & LLMHF_INJECTED) != 0;
                bool lowerIl = (data.flags & LLMHF_LOWER_IL_INJECTED) != 0;

                if (injected)
                    Interlocked.Increment(ref _injectedCount);
                else
                    Interlocked.Increment(ref _unflaggedCount);

                // Derived classification (NOT a Win32 API constant):
                string derivedTag = injected
                    ? (lowerIl ? "Derived_LLMHF_INJECTED_LOWER_IL" : "Derived_LLMHF_INJECTED")
                    : "Derived_NotMarkedInjected_PossiblePhysical";

                // Callback must stay minimal and non-blocking (no I/O, no UI, no UIA).
                _onMouseEvent(derivedTag, data.pt.X, data.pt.Y, qpc, injected);
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_threadId != 0)
        {
            PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
        _thread?.Join(TimeSpan.FromMilliseconds(800));
        _ready.Dispose();
    }
}
