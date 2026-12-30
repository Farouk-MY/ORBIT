using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Orbit.P006.Wpf;

public enum FrostRenderMode
{
    Simulated,
    DwmAcrylic,
    WinCompBlur
}

/// <summary>
/// Section 12 native Windows 11 backdrop experiment helper:
/// Approach 1: DwmSetWindowAttribute (DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW Acrylic + Rounded corners)
/// Approach 2: SetWindowCompositionAttribute (WCA_ACCENT_POLICY = ACCENT_ENABLE_ACRYLICBLURBEHIND)
/// </summary>
public static class NativeBackdropHelper
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Desktop Acrylic

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor; // AABBGGRR
        public int AnimationId;
    }

    public static string ApplyNativeBackdrop(Window window, FrostRenderMode mode)
    {
        if (mode == FrostRenderMode.Simulated)
        {
            return "SimulatedFrost";
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return "NoHwnd";
        }

        if (mode == FrostRenderMode.DwmAcrylic)
        {
            int corner = DWMWCP_ROUND;
            int hrCorner = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int backdrop = DWMSBT_TRANSIENTWINDOW;
            int hrBackdrop = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            return $"DwmAcrylic(hrCorner=0x{hrCorner:X8},hrBackdrop=0x{hrBackdrop:X8})";
        }

        if (mode == FrostRenderMode.WinCompBlur)
        {
            var accent = new AccentPolicy
            {
                AccentState = 4, // ACCENT_ENABLE_ACRYLICBLURBEHIND
                AccentFlags = 2,
                GradientColor = 0x38FFFFFF // subtle translucent white tint
            };
            int size = Marshal.SizeOf<AccentPolicy>();
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, ptr, fDeleteOld: false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = 19, // WCA_ACCENT_POLICY
                    Data = ptr,
                    SizeOfData = size
                };
                int res = SetWindowCompositionAttribute(hwnd, ref data);
                return $"WinCompBlur(result={res})";
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        return "Unknown";
    }
}
