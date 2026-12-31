using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Orbit.DualCursor.Poc;

public enum RawInputDeviceKind
{
    Mouse,
    Keyboard,
    PrecisionTouchpad,
    Unknown
}

public sealed record RawInputEventSignal(
    RawInputDeviceKind DeviceKind,
    bool HasZeroDeviceHandle,
    string Classification,
    string ConfidenceNote,
    long EventQpc);

/// <summary>
/// Primary passive user-input monitor backed by Windows Raw Input (WM_INPUT)
/// running on a dedicated message-only Win32 thread (HWND_MESSAGE).
/// - Never blocks or suppresses user input.
/// - Handles RAWINPUTHEADER.hDevice == 0 conservatively (Precision Touchpad / ambiguous sources).
/// - Performs zero file I/O, UI updates, or UIA calls on the message thread.
/// </summary>
public sealed class RawInputMonitor : IDisposable
{
    private const int WM_INPUT = 0x00FF;
    private const int WM_CLOSE = 0x0010;
    private const int WM_DESTROY = 0x0002;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIM_TYPEHID = 2;

    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
    private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;
    private const ushort HID_USAGE_PAGE_DIGITIZER = 0x0D;
    private const ushort HID_USAGE_DIGITIZER_TOUCHPAD = 0x05;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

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

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public WndProcDelegate lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern sbyte GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, out RAWINPUTHEADER pData, ref uint pcbSize, uint cbSizeHeader);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private readonly Action<RawInputEventSignal> _onSignal;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly uint _headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
    private WndProcDelegate? _wndProc;
    private Thread? _thread;
    private IntPtr _hwnd;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public bool MouseRegistered { get; private set; }
    public bool KeyboardRegistered { get; private set; }
    public bool TouchpadRegistered { get; private set; }
    public string? InitializationError { get; private set; }

    public long MouseEvents => Interlocked.Read(ref _mouseEvents);
    public long KeyboardEvents => Interlocked.Read(ref _keyboardEvents);
    public long TouchpadEvents => Interlocked.Read(ref _touchpadEvents);
    public long ZeroDeviceHandleEvents => Interlocked.Read(ref _zeroHandleEvents);
    public long DroppedOrOversizedPackets => Interlocked.Read(ref _droppedPackets);

    private long _mouseEvents;
    private long _keyboardEvents;
    private long _touchpadEvents;
    private long _zeroHandleEvents;
    private long _droppedPackets;

    public RawInputMonitor(Action<RawInputEventSignal> onSignal)
    {
        _onSignal = onSignal;
    }

    public bool TryStart()
    {
        if (_thread is not null) return IsRunning;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "ORBIT.DualCursor.RawInput"
        };
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
        return IsRunning;
    }

    private void ThreadMain()
    {
        try
        {
            IntPtr hInst = GetModuleHandleW(null);
            string className = $"OrbitDualCursorRawInput_{Environment.ProcessId}_{Environment.TickCount64}";
            _wndProc = WndProc;

            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProc,
                hInstance = hInst,
                lpszClassName = className
            };
            RegisterClassExW(ref wc);

            _hwnd = CreateWindowExW(0, className, "ORBIT_DC_RAWINPUT", 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, hInst, IntPtr.Zero);
            if (_hwnd == IntPtr.Zero)
            {
                InitializationError = $"CreateWindowExW(HWND_MESSAGE) failed: Win32={Marshal.GetLastWin32Error()}";
                _ready.Set();
                return;
            }

            uint cbSize = (uint)Marshal.SizeOf<RAWINPUTDEVICE>();
            var mouseDev = new[] { new RAWINPUTDEVICE { usUsagePage = HID_USAGE_PAGE_GENERIC, usUsage = HID_USAGE_GENERIC_MOUSE, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd } };
            var kbdDev = new[] { new RAWINPUTDEVICE { usUsagePage = HID_USAGE_PAGE_GENERIC, usUsage = HID_USAGE_GENERIC_KEYBOARD, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd } };
            var ptpDev = new[] { new RAWINPUTDEVICE { usUsagePage = HID_USAGE_PAGE_DIGITIZER, usUsage = HID_USAGE_DIGITIZER_TOUCHPAD, dwFlags = RIDEV_INPUTSINK, hwndTarget = _hwnd } };

            MouseRegistered = RegisterRawInputDevices(mouseDev, 1, cbSize);
            KeyboardRegistered = RegisterRawInputDevices(kbdDev, 1, cbSize);
            TouchpadRegistered = RegisterRawInputDevices(ptpDev, 1, cbSize);

            IsRunning = MouseRegistered || KeyboardRegistered || TouchpadRegistered;
            if (!IsRunning)
            {
                InitializationError = $"No Raw Input collections registered (Win32={Marshal.GetLastWin32Error()})";
            }
            _ready.Set();

            while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }
        catch (Exception ex)
        {
            InitializationError = ex.Message;
            _ready.Set();
        }
        finally
        {
            IsRunning = false;
        }
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_INPUT)
        {
            long qpc = Stopwatch.GetTimestamp();
            HandleRawInputPacket(lParam, qpc);
            return DefWindowProcW(hWnd, msg, wParam, lParam);
        }
        if (msg == WM_CLOSE)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        if (msg == WM_DESTROY)
        {
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private void HandleRawInputPacket(IntPtr hRawInput, long qpc)
    {
        // Fast header query first; Raw Input header does NOT include an injected flag.
        uint size = _headerSize;
        uint got = GetRawInputData(hRawInput, 0x10000005 /* RID_HEADER */, out RAWINPUTHEADER header, ref size, _headerSize);
        if (got == unchecked((uint)-1) || got < _headerSize || header.dwSize > 4096)
        {
            Interlocked.Increment(ref _droppedPackets);
            return;
        }

        bool zeroHandle = header.hDevice == IntPtr.Zero;
        if (zeroHandle) Interlocked.Increment(ref _zeroHandleEvents);

        RawInputDeviceKind kind = header.dwType switch
        {
            RIM_TYPEMOUSE => RawInputDeviceKind.Mouse,
            RIM_TYPEKEYBOARD => RawInputDeviceKind.Keyboard,
            RIM_TYPEHID => RawInputDeviceKind.PrecisionTouchpad,
            _ => RawInputDeviceKind.Unknown
        };

        switch (kind)
        {
            case RawInputDeviceKind.Mouse: Interlocked.Increment(ref _mouseEvents); break;
            case RawInputDeviceKind.Keyboard: Interlocked.Increment(ref _keyboardEvents); break;
            case RawInputDeviceKind.PrecisionTouchpad: Interlocked.Increment(ref _touchpadEvents); break;
        }

        // Conservative policy: never ignore hDevice == 0 (Microsoft documents Precision Touchpad can report 0).
        string classification = zeroHandle
            ? $"RawInput_{kind}_ZeroDeviceHandle_ConservativeTakeover"
            : $"RawInput_{kind}_DeviceHandlePresent";

        string confidence = zeroHandle
            ? "Ambiguous (hDevice==0; treated conservatively as potential physical/PTP input)"
            : "Unverified hardware handle (RAWINPUTHEADER lacks native injected flag)";

        _onSignal(new RawInputEventSignal(kind, zeroHandle, classification, confidence, qpc));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        _thread?.Join(TimeSpan.FromMilliseconds(800));
        _ready.Dispose();
    }
}
