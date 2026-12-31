using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Orbit.DualCursor.Poc;

/// <summary>
/// Non-activating, click-through cyan/teal ORBIT agent pointer overlay window.
/// Always uses WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED
/// so it never steals focus or intercepts physical user mouse clicks.
/// </summary>
public sealed class AgentOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const long WS_EX_NOACTIVATE = 0x08000000L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOACTIVATE = 0x0010;

    private const double HotspotOffsetX = 18;
    private const double HotspotOffsetY = 18;

    private readonly Ellipse _clickRing;
    private readonly Path _cursorShape;
    private readonly Ellipse _heldDot;
    private readonly Border _badgeBorder;
    private readonly TextBlock _badgeText;
    private IntPtr _hwnd;
    private double _dpiScale = 1.25;

    public string ExStyleHex { get; private set; } = "0x00000000";

    public AgentOverlayWindow()
    {
        Title = "ORBIT Agent Pointer Overlay";
        Width = 172;
        Height = 76;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        IsHitTestVisible = false;
        ResizeMode = ResizeMode.NoResize;

        var canvas = new Canvas { Width = 172, Height = 76, Background = Brushes.Transparent };

        _clickRing = new Ellipse
        {
            Width = 28,
            Height = 28,
            Stroke = new SolidColorBrush(Color.FromArgb(220, 56, 189, 248)),
            StrokeThickness = 2.2,
            Opacity = 0.0,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_clickRing, HotspotOffsetX - 14);
        Canvas.SetTop(_clickRing, HotspotOffsetY - 14);

        var arrowGeom = Geometry.Parse("M 0,0 L 0,24 L 6.5,18.2 L 11.2,26.8 L 14.8,25.0 L 10.2,16.5 L 18.0,16.5 Z");
        _cursorShape = new Path
        {
            Data = arrowGeom,
            Fill = new LinearGradientBrush(
                Color.FromRgb(103, 232, 249),
                Color.FromRgb(14, 165, 233),
                new Point(0, 0),
                new Point(1, 1)),
            Stroke = new SolidColorBrush(Color.FromRgb(240, 249, 255)),
            StrokeThickness = 1.5,
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(56, 189, 248),
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.85
            }
        };
        Canvas.SetLeft(_cursorShape, HotspotOffsetX);
        Canvas.SetTop(_cursorShape, HotspotOffsetY);

        _heldDot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = new SolidColorBrush(Color.FromRgb(45, 212, 191)),
            Stroke = Brushes.White,
            StrokeThickness = 1.2,
            Opacity = 0.0
        };
        Canvas.SetLeft(_heldDot, HotspotOffsetX - 4);
        Canvas.SetTop(_heldDot, HotspotOffsetY - 4);

        _badgeText = new TextBlock
        {
            Text = "ORBIT",
            Foreground = new SolidColorBrush(Color.FromRgb(240, 249, 255)),
            FontFamily = new FontFamily("Segoe UI Semibold"),
            FontSize = 10.5,
            Margin = new Thickness(7, 2.5, 7, 2.5)
        };

        _badgeBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(228, 12, 34, 52)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(215, 56, 189, 248)),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(10),
            Child = _badgeText,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 8,
                ShadowDepth = 1,
                Opacity = 0.55
            }
        };
        Canvas.SetLeft(_badgeBorder, HotspotOffsetX + 18);
        Canvas.SetTop(_badgeBorder, HotspotOffsetY + 20);

        canvas.Children.Add(_clickRing);
        canvas.Children.Add(_cursorShape);
        canvas.Children.Add(_heldDot);
        canvas.Children.Add(_badgeBorder);
        Content = canvas;

        SourceInitialized += (_, _) => ApplyClickThroughOverlayStyles();
    }

    private void ApplyClickThroughOverlayStyles()
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        long updated = ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(updated));
        ExStyleHex = $"0x{updated:X8}";
        uint dpi = GetDpiForWindow(_hwnd);
        if (dpi >= 96) _dpiScale = dpi / 96.0;
    }

    public void UpdateVisual(double screenPhysX, double screenPhysY, ArbitratorState state, string label, bool heldButton, double pulseStrength)
    {
        if (_hwnd == IntPtr.Zero) return;

        int winX = (int)Math.Round(screenPhysX - HotspotOffsetX * _dpiScale);
        int winY = (int)Math.Round(screenPhysY - HotspotOffsetY * _dpiScale);
        SetWindowPos(_hwnd, HWND_TOPMOST, winX, winY, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

        bool pausedOrTakeover = state is ArbitratorState.UserTakeover or ArbitratorState.AgentPaused;
        bool stopped = state == ArbitratorState.Stopped;
        bool faulted = state == ArbitratorState.Faulted;
        bool guideMode = label.StartsWith("GUIDE", StringComparison.OrdinalIgnoreCase);

        _badgeText.Text = label;
        _heldDot.Opacity = heldButton ? 1.0 : 0.0;
        _clickRing.Opacity = Math.Clamp(pulseStrength, 0.0, 1.0);
        double ringSize = 24 + (1.0 - Math.Clamp(pulseStrength, 0.0, 1.0)) * 18;
        _clickRing.Width = ringSize;
        _clickRing.Height = ringSize;
        Canvas.SetLeft(_clickRing, HotspotOffsetX - ringSize / 2.0);
        Canvas.SetTop(_clickRing, HotspotOffsetY - ringSize / 2.0);

        if (faulted)
        {
            Opacity = 1.0;
            _badgeBorder.Background = new SolidColorBrush(Color.FromArgb(236, 76, 16, 22));
            _badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            _cursorShape.Fill = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            _cursorShape.Effect = new DropShadowEffect { Color = Color.FromRgb(239, 68, 68), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.85 };
        }
        else if (guideMode)
        {
            Opacity = 1.0;
            _badgeBorder.Background = new SolidColorBrush(Color.FromArgb(236, 44, 24, 72));
            _badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(192, 132, 252));
            _cursorShape.Fill = new SolidColorBrush(Color.FromRgb(192, 132, 252));
            _cursorShape.Effect = new DropShadowEffect { Color = Color.FromRgb(168, 85, 247), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.85 };
        }
        else if (pausedOrTakeover)
        {
            Opacity = 1.0;
            _badgeBorder.Background = new SolidColorBrush(Color.FromArgb(232, 68, 38, 12));
            _badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            _cursorShape.Fill = new SolidColorBrush(Color.FromRgb(251, 191, 36));
            _cursorShape.Effect = new DropShadowEffect { Color = Color.FromRgb(245, 158, 11), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.85 };
        }
        else if (stopped)
        {
            Opacity = 0.55;
            _badgeBorder.Background = new SolidColorBrush(Color.FromArgb(228, 30, 34, 44));
            _badgeBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            _cursorShape.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            _cursorShape.Effect = null;
        }
        else
        {
            Opacity = 1.0;
            _badgeBorder.Background = new SolidColorBrush(Color.FromArgb(228, 12, 34, 52));
            _badgeBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(215, 56, 189, 248));
            _cursorShape.Fill = new LinearGradientBrush(
                Color.FromRgb(103, 232, 249),
                Color.FromRgb(14, 165, 233),
                new Point(0, 0),
                new Point(1, 1));
            _cursorShape.Effect = new DropShadowEffect { Color = Color.FromRgb(56, 189, 248), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.85 };
        }
    }
}
