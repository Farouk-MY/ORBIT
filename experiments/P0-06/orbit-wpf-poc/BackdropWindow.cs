using System.Windows;
using System.Windows.Media;

namespace Orbit.P006.Wpf;

public enum BackdropKind
{
    Aurora,
    Checker
}

/// <summary>
/// Controlled backdrop window placed strictly behind the capsule during visual parity &amp; frost tests
/// so desktop wallpaper never needs to be modified and screenshots are 100% deterministic.
/// </summary>
public sealed class BackdropWindow : Window
{
    private readonly BackdropKind _kind;

    public BackdropWindow(BackdropKind kind, double left, double top, double width = 460, double height = 210)
    {
        _kind = kind;
        Title = "ORBIT P0-06 Controlled Test Backdrop";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Content = new BackdropVisualElement(kind);
    }

    private sealed class BackdropVisualElement(BackdropKind kind) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var rect = new Rect(0, 0, ActualWidth, ActualHeight);
            if (kind == BackdropKind.Aurora)
            {
                // Recreates UI.webp's colorful blue -> teal -> coral -> magenta background strictly as test backdrop
                var baseGrad = new LinearGradientBrush(
                    Color.FromRgb(0x14, 0x3D, 0xA2),
                    Color.FromRgb(0x88, 0x16, 0x52),
                    new Point(0.0, 0.55),
                    new Point(1.0, 0.55));
                dc.DrawRectangle(baseGrad, null, rect);

                var topTeal = new RadialGradientBrush
                {
                    Center = new Point(0.45, 0.08),
                    GradientOrigin = new Point(0.45, 0.08),
                    RadiusX = 0.55,
                    RadiusY = 0.60,
                    GradientStops =
                    [
                        new GradientStop(Color.FromArgb(225, 0x1B, 0x86, 0xA6), 0.0),
                        new GradientStop(Color.FromArgb(0,   0x1B, 0x86, 0xA6), 1.0)
                    ]
                };
                dc.DrawRectangle(topTeal, null, rect);

                var centerCoral = new RadialGradientBrush
                {
                    Center = new Point(0.48, 0.44),
                    GradientOrigin = new Point(0.48, 0.44),
                    RadiusX = 0.34,
                    RadiusY = 0.48,
                    GradientStops =
                    [
                        new GradientStop(Color.FromArgb(215, 0xC4, 0x35, 0x5C), 0.0),
                        new GradientStop(Color.FromArgb(0,   0xC4, 0x35, 0x5C), 1.0)
                    ]
                };
                dc.DrawRectangle(centerCoral, null, rect);
                return;
            }

            // High-contrast macro color quadrants + crisp 22px checker & diagonal lines
            // (Large quadrants survive heavy 40px OS Acrylic Gaussian blur while 22px grid proves crisp transparency vs real blur)
            double halfW = rect.Width * 0.5;
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0F, 0x17, 0x2A)), null, new Rect(0, 0, halfW, rect.Height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x9D, 0x17, 0x4D)), null, new Rect(halfW, 0, halfW, rect.Height));

            var cCyan = new SolidColorBrush(Color.FromArgb(190, 0x06, 0xB6, 0xD4));
            var cAmber = new SolidColorBrush(Color.FromArgb(210, 0xF5, 0x9E, 0x0B));
            const double cell = 22.0;

            int cols = (int)Math.Ceiling(rect.Width / cell);
            int rows = (int)Math.Ceiling(rect.Height / cell);
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    if ((r + c) % 2 == 0)
                    {
                        Brush b = (c * cell < halfW) ? cCyan : cAmber;
                        dc.DrawRectangle(b, null, new Rect(c * cell, r * cell, cell, cell));
                    }
                }
            }

            var stripePen = new Pen(new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)), 2.2);
            for (double x = -rect.Height; x < rect.Width + rect.Height; x += 44.0)
            {
                dc.DrawLine(stripePen, new Point(x, 0), new Point(x + rect.Height, rect.Height));
            }
        }
    }
}
