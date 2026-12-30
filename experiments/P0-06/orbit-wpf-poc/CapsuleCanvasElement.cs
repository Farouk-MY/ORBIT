using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.P006.Wpf;

/// <summary>
/// High-performance vector + analytic liquid-orb renderer for the ORBIT capsule.
/// - Static brushes, pens, noise texture, and chrome bezel bitmap are pre-computed and frozen once.
/// - Zero DropShadowEffect or BlurEffect usage.
/// - Draws inside the 420 x 170 window coordinate space with capsule top-left at (30, 30).
/// </summary>
public sealed class CapsuleCanvasElement : FrameworkElement
{
    public const double WindowW = 300.0;
    public const double WindowH = 120.0;
    public const double MarginX = 20.0;
    public const double MarginY = 24.0;
    public const double CapsuleW = 260.0;
    public const double CapsuleH = 80.0;
    public const double OrbCenterX = 98.9;
    public const double OrbCenterY = 40.2;
    public const double OrbRingRadius = 22.55;
    public const double OrbSphereRadius = 20.70;
    private const double HouseScaleRef = 80.0 / 110.0;

    private const int OrbTexSize = 128;
    private const int RingTexSize = 256;

    // Pre-frozen static resources
    private static readonly Brush FrostFillBrush = CreateFrostFillBrush();
    private static readonly Brush FrostSheenBrush = CreateFrostSheenBrush();
    private static readonly Brush FrostNoiseBrush = CreateFrostNoiseBrush();
    private static readonly Pen FrostBorderPen = CreateFrostBorderPen();
    private static readonly Brush CoreBaseBrush = CreateCoreBaseBrush();
    private static readonly Brush CoreRightGlowBrush = CreateCoreRightGlowBrush();
    private static readonly Pen CoreInnerRimPen = CreateFrozenPen(Color.FromArgb(65, 0, 0, 0), 1.0);
    private static readonly BitmapSource ChromeBezelBitmap = CreateChromeBezelBitmap();
    private static readonly Brush OrbGlossBrush = CreateOrbGlossBrush();
    private static readonly Pen OrbRimShadePen = CreateFrozenPen(Color.FromArgb(55, 8, 18, 32), 1.0);
    private static readonly Brush GlyphWhiteBrush = CreateFrozenSolid(Color.FromRgb(247, 247, 249));
    private static readonly Brush GlyphDimBrush = CreateFrozenSolid(Color.FromArgb(165, 247, 247, 249));
    private static readonly Pen UpperSwitchOnPen = CreateFrozenPen(Color.FromRgb(247, 247, 249), 1.25);
    private static readonly Pen UpperSwitchOffPen = CreateFrozenPen(Color.FromArgb(158, 247, 247, 249), 1.25);
    private static readonly Brush SecondaryPillBrush = CreateFrozenSolid(Color.FromArgb(209, 36, 18, 29));
    private static readonly Pen SecondaryPillPen = CreateFrozenPen(Color.FromArgb(115, 255, 255, 255), 1.0);
    private static readonly Pen SecondaryIconPen = CreateFrozenRoundPen(Color.FromArgb(235, 247, 247, 249), 1.25);
    private static readonly Brush[] ShadowLayerBrushes = CreateShadowLayerBrushes();

    private readonly WriteableBitmap _orbBitmap = new(OrbTexSize, OrbTexSize, 96, 96, PixelFormats.Bgra32, null);
    private readonly byte[] _orbPixels = new byte[OrbTexSize * OrbTexSize * 4];
    private readonly double[] _denseWaveV = new double[OrbTexSize];

    // Cache key to avoid recomputing the 128x128 orb texture when static
    private double _lastOrbHash = double.NaN;

    public CapsuleMotionEngine? Engine { get; set; }
    public bool OmitSimulatedFrostFill { get; set; }

    public CapsuleCanvasElement()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
    }

    public void ForceOrbRefresh() => _lastOrbHash = double.NaN;

    protected override void OnRender(DrawingContext dc)
    {
        CapsuleMotionEngine? eng = Engine;
        if (eng is null || eng.ShowOpacity <= 0.002)
        {
            return;
        }

        // Apply show/hide opacity, vertical slide, scale, and error horizontal shake around capsule center
        double centerX = MarginX + CapsuleW * 0.5;
        double centerY = MarginY + CapsuleH * 0.5;
        int pushedTransforms = 0;

        if (eng.ShowOpacity < 0.999)
        {
            dc.PushOpacity(eng.ShowOpacity);
            pushedTransforms++;
        }

        if (Math.Abs(eng.ShakeOffsetX) > 0.01 || Math.Abs(eng.ShowOffsetY) > 0.01)
        {
            dc.PushTransform(new TranslateTransform(eng.ShakeOffsetX, eng.ShowOffsetY));
            pushedTransforms++;
        }

        if (Math.Abs(eng.ShowScale - 1.0) > 0.001)
        {
            dc.PushTransform(new ScaleTransform(eng.ShowScale, eng.ShowScale, centerX, centerY));
            pushedTransforms++;
        }

        double m = Math.Clamp(eng.CollapseMorph, 0.0, 1.0);
        double contentAlpha = Math.Clamp(1.0 - m * 1.45, 0.0, 1.0);

        // Morph outer capsule from (0, 0, 260, 80, R=40) -> collapsed orb pod centered at (98.9, 40.2, 56x56, R=28)
        double capX = MarginX + Lerp(0.0, OrbCenterX - 28.0, m);
        double capY = MarginY + Lerp(0.0, OrbCenterY - 28.0, m);
        double capW = Lerp(CapsuleW, 56.0, m);
        double capH = Lerp(CapsuleH, 56.0, m);
        double capR = capH * 0.5;
        var capRect = new Rect(capX, capY, capW, capH);
        var capGeom = new RectangleGeometry(capRect, capR, capR);

        // 1. Soft multi-layer ambient shadow (zero BlurEffect)
        for (int s = 0; s < ShadowLayerBrushes.Length; s++)
        {
            double pad = (s + 1) * 1.75;
            double yOff = (s + 1) * 0.85;
            var sRect = new Rect(capX - pad, capY - pad * 0.55 + yOff, capW + pad * 2.0, capH + pad * 1.55);
            dc.DrawRoundedRectangle(ShadowLayerBrushes[s], null, sRect, capR + pad, capR + pad);
        }

        // 2. Frosted outer capsule surface + hairline border
        if (!OmitSimulatedFrostFill)
        {
            dc.PushClip(capGeom);
            dc.DrawRectangle(FrostFillBrush, null, capRect);
            dc.DrawRectangle(FrostSheenBrush, null, capRect);
            dc.DrawRectangle(FrostNoiseBrush, null, capRect);
            dc.Pop();
        }

        var borderRect = new Rect(capX + 0.5, capY + 0.5, Math.Max(1, capW - 1.0), Math.Max(1, capH - 1.0));
        dc.DrawRoundedRectangle(null, FrostBorderPen, borderRect, capR - 0.5, capR - 0.5);

        // Optional 900 ms wake specular light sweep along top capsule border
        if (eng.WakeSweepProgress is >= 0.0 and <= 1.0)
        {
            double sweepCenter = capX + capW * eng.WakeSweepProgress;
            double sweepAlpha = Math.Sin(Math.PI * eng.WakeSweepProgress) * 0.85;
            var sweepBrush = new RadialGradientBrush
            {
                Center = new Point((sweepCenter - capX) / capW, 0.0),
                GradientOrigin = new Point((sweepCenter - capX) / capW, 0.0),
                RadiusX = 0.22,
                RadiusY = 0.45,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(sweepAlpha * 255), 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
                ]
            };
            var sweepPen = new Pen(sweepBrush, 1.5);
            dc.DrawRoundedRectangle(null, sweepPen, borderRect, capR - 0.5, capR - 0.5);
        }

        // 3. Dark plum core: morphs from (69.5, 10.2, 121.0, 59.8, R=29.9) -> (73.9, 15.2, 50, 50, R=25)
        double coreX = MarginX + Lerp(69.5, OrbCenterX - 25.0, m);
        double coreY = MarginY + Lerp(10.2, OrbCenterY - 25.0, m);
        double coreW = Lerp(121.0, 50.0, m);
        double coreH = Lerp(59.8, 50.0, m);
        double coreR = coreH * 0.5;
        var coreRect = new Rect(coreX, coreY, coreW, coreH);
        var coreGeom = new RectangleGeometry(coreRect, coreR, coreR);

        dc.PushClip(coreGeom);
        dc.DrawRectangle(CoreBaseBrush, null, coreRect);
        dc.DrawRectangle(CoreRightGlowBrush, null, coreRect);

        double orbWinX = MarginX + OrbCenterX;
        double orbWinY = MarginY + OrbCenterY;

        // Active state ambient glow inside dark core (drawn as radial gradient, never BlurEffect)
        if (eng.GlowKind != 0 && eng.GlowOpacity > 0.005)
        {
            Color glowCol = eng.GlowKind switch
            {
                1 => Color.FromRgb(38, 198, 248),  // Cool blue-cyan (Listening / Thinking)
                2 => Color.FromRgb(232, 74, 166),  // Warm pink-purple (Speaking)
                _ => Color.FromRgb(226, 195, 106)  // Soft amber (Error / Paused)
            };
            byte ga = (byte)Math.Clamp(eng.GlowOpacity * 135.0, 0, 220);
            var glowBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(orbWinX, orbWinY),
                GradientOrigin = new Point(orbWinX, orbWinY),
                RadiusX = 40.7,
                RadiusY = 36.4,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(ga, glowCol.R, glowCol.G, glowCol.B), 0.35),
                    new GradientStop(Color.FromArgb(0, glowCol.R, glowCol.G, glowCol.B), 1.0)
                ]
            };
            dc.DrawEllipse(glowBrush, null, new Point(orbWinX, orbWinY), 40.7, 36.4);
        }

        // Ripple rings (clipped strictly inside dark core)
        foreach (RippleRingState rip in eng.Ripples)
        {
            double p = Math.Clamp(rip.AgeSec / 0.600, 0.0, 1.0);
            double travel = rip.Inward ? 16.0 * (1.0 - p) : 16.0 * p;
            double rad = OrbRingRadius + travel;
            byte alpha = (byte)Math.Clamp((1.0 - p) * 0.35 * 255.0, 0, 255);
            Color rc = rip.Inward ? Color.FromArgb(alpha, 86, 212, 248) : Color.FromArgb(alpha, 236, 105, 185);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(rc), 1.2), new Point(orbWinX, orbWinY), rad, rad);
        }

        // 7 Round-capped waveform bars (crisp 2.0 px width at compact scale)
        if (contentAlpha > 0.01)
        {
            if (contentAlpha < 0.999) dc.PushOpacity(contentAlpha);
            for (int i = 0; i < 7; i++)
            {
                double bh = Math.Clamp(eng.BarHeights[i], 2.2, 37.8);
                double bx = MarginX + CapsuleMotionEngine.BarCentersX[i] - 1.0;
                double by = MarginY + 40.15 - bh * 0.5;
                dc.DrawRoundedRectangle(GlyphWhiteBrush, null, new Rect(bx, by, 2.0, bh), 1.0, 1.0);
            }
            if (contentAlpha < 0.999) dc.Pop();
        }

        dc.Pop(); // End dark core clip
        dc.DrawRoundedRectangle(null, CoreInnerRimPen, coreRect, coreR, coreR);

        // 4. Orb Chrome Ring + Living Liquid-Wave Sphere (centered at 136.9, 55.3)
        UpdateOrbBitmapIfNeeded(eng);

        if (Math.Abs(eng.OrbScale - 1.0) > 0.001)
        {
            dc.PushTransform(new ScaleTransform(eng.OrbScale, eng.OrbScale, orbWinX, orbWinY));
        }

        // Metallic chrome ring
        var ringRect = new Rect(orbWinX - OrbRingRadius, orbWinY - OrbRingRadius, OrbRingRadius * 2.0, OrbRingRadius * 2.0);
        dc.DrawImage(ChromeBezelBitmap, ringRect);

        // Thinking orbiting highlight on chrome ring (1.5 s / turn)
        if (eng.RingHighlightOpacity > 0.01)
        {
            double angle = eng.RingHighlightTurns * 2.0 * Math.PI;
            double hx = orbWinX + Math.Cos(angle) * (OrbRingRadius - 0.95);
            double hy = orbWinY + Math.Sin(angle) * (OrbRingRadius - 0.95);
            byte ha = (byte)Math.Clamp(eng.RingHighlightOpacity * 225, 0, 255);
            var hiBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(hx, hy),
                GradientOrigin = new Point(hx, hy),
                RadiusX = 8.0,
                RadiusY = 8.0,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(ha, 255, 250, 255), 0.0),
                    new GradientStop(Color.FromArgb(0, 255, 250, 255), 1.0)
                ]
            };
            var ringClip = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new EllipseGeometry(new Point(orbWinX, orbWinY), OrbRingRadius, OrbRingRadius),
                new EllipseGeometry(new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius));
            dc.PushClip(ringClip);
            dc.DrawEllipse(hiBrush, null, new Point(hx, hy), 8.0, 8.0);
            dc.Pop();
        }

        // Error / Paused soft amber ring
        if (eng.GlowKind == 3)
        {
            var amberPen = new Pen(new SolidColorBrush(Color.FromArgb(175, 226, 195, 106)), 1.4);
            dc.DrawEllipse(null, amberPen, new Point(orbWinX, orbWinY), OrbRingRadius + 0.6, OrbRingRadius + 0.6);
        }

        // Living liquid sphere clipped to crisp vector circle (r = 20.70)
        var sphereClip = new EllipseGeometry(new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius);
        var sphereRect = new Rect(orbWinX - OrbSphereRadius, orbWinY - OrbSphereRadius, OrbSphereRadius * 2.0, OrbSphereRadius * 2.0);
        dc.PushClip(sphereClip);
        dc.DrawImage(_orbBitmap, sphereRect);
        // Fixed upper-half glass specular highlight ellipse
        dc.DrawEllipse(OrbGlossBrush, null, new Point(orbWinX, orbWinY - 9.9), 14.25, 7.7);
        dc.Pop();
        dc.DrawEllipse(null, OrbRimShadePen, new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius);

        if (Math.Abs(eng.OrbScale - 1.0) > 0.001)
        {
            dc.Pop();
        }

        // 5. Left House Icon & Right Switches (fade out smoothly when collapsed)
        if (contentAlpha > 0.01)
        {
            if (contentAlpha < 0.999) dc.PushOpacity(contentAlpha);

            DrawHouseIcon(dc, eng.HouseScale);
            DrawUpperMicSwitch(dc, eng.MicKnobPos, eng.MicSwitchOn, eng.MicPressScale);
            DrawLowerGamingSwitch(dc, eng.GamingKnobPos, eng.GamingSwitchOn, eng.GamingPressScale);

            if (contentAlpha < 0.999) dc.Pop();
        }

        // 6. Hover / Keyboard-Focus Secondary Controls Bar (Settings, Collapse/Expand, Close)
        if (eng.SecondaryReveal > 0.01)
        {
            DrawSecondaryControls(dc, eng.SecondaryReveal, eng.IsCollapsed);
        }

        while (pushedTransforms-- > 0)
        {
            dc.Pop();
        }
    }

    private static void DrawHouseIcon(DrawingContext dc, double scale)
    {
        // House center scaled isotropically by 80/110 around capsule (37.05, 40.98)
        double cx = MarginX + 37.05;
        double cy = MarginY + 40.98;
        Point Hp(double refX, double refY) =>
            new(cx + (refX - 51.3) * HouseScaleRef, cy + (refY - 56.35) * HouseScaleRef);

        bool scaled = Math.Abs(scale - 1.0) > 0.001;
        if (scaled)
        {
            dc.PushTransform(new ScaleTransform(scale, scale, cx, cy));
        }

        var houseOuter = new StreamGeometry();
        using (StreamGeometryContext ctx = houseOuter.Open())
        {
            ctx.BeginFigure(Hp(46.8, 39.3), isFilled: true, isClosed: true);
            ctx.BezierTo(Hp(49.6, 37.0), Hp(53.0, 37.0), Hp(55.8, 39.3), isStroked: false, isSmoothJoin: true);
            ctx.LineTo(Hp(68.4, 49.4), isStroked: false, isSmoothJoin: true);
            ctx.BezierTo(Hp(70.3, 50.9), Hp(71.0, 52.6), Hp(71.0, 55.0), isStroked: false, isSmoothJoin: true);
            ctx.LineTo(Hp(71.0, 68.1), isStroked: false, isSmoothJoin: true);
            ctx.BezierTo(Hp(71.0, 72.1), Hp(67.9, 75.1), Hp(64.0, 75.1), isStroked: false, isSmoothJoin: true);
            ctx.LineTo(Hp(38.6, 75.1), isStroked: false, isSmoothJoin: true);
            ctx.BezierTo(Hp(34.7, 75.1), Hp(31.6, 72.1), Hp(31.6, 68.1), isStroked: false, isSmoothJoin: true);
            ctx.LineTo(Hp(31.6, 55.0), isStroked: false, isSmoothJoin: true);
            ctx.BezierTo(Hp(31.6, 52.6), Hp(32.3, 50.9), Hp(34.2, 49.4), isStroked: false, isSmoothJoin: true);
        }

        Point slotTopLeft = Hp(40.8, 60.8);
        double slotR = 3.45 * HouseScaleRef;
        var slotGeom = new RectangleGeometry(new Rect(slotTopLeft.X, slotTopLeft.Y, 20.8 * HouseScaleRef, 6.9 * HouseScaleRef), slotR, slotR);
        var combined = new CombinedGeometry(GeometryCombineMode.Exclude, houseOuter, slotGeom);
        dc.DrawGeometry(GlyphWhiteBrush, null, combined);

        if (scaled)
        {
            dc.Pop();
        }
    }

    private static void DrawUpperMicSwitch(DrawingContext dc, double knobPos, bool isOn, double pressScale)
    {
        // Upper switch compact: (208.2, 26.1), 26.6 x 12.3, outline 1.25 px; knob r=3.75 at y=32.25, x: 214.35 .. 228.65
        double sx = MarginX + 208.2;
        double sy = MarginY + 26.1;
        double sw = 26.6;
        double sh = 12.3;
        double cx = sx + sw * 0.5;
        double cy = sy + sh * 0.5;

        bool scaled = Math.Abs(pressScale - 1.0) > 0.001;
        if (scaled) dc.PushTransform(new ScaleTransform(pressScale, pressScale, cx, cy));

        var strokeRect = new Rect(sx + 0.625, sy + 0.625, sw - 1.25, sh - 1.25);
        double r = strokeRect.Height * 0.5;
        dc.DrawRoundedRectangle(null, isOn ? UpperSwitchOnPen : UpperSwitchOffPen, strokeRect, r, r);

        double kx = MarginX + Lerp(214.35, 228.65, knobPos);
        double ky = MarginY + 32.25;
        dc.DrawEllipse(isOn ? GlyphWhiteBrush : GlyphDimBrush, null, new Point(kx, ky), 3.75, 3.75);

        if (scaled) dc.Pop();
    }

    private static void DrawLowerGamingSwitch(DrawingContext dc, double knobPos, bool isOn, double pressScale)
    {
        // Lower switch compact: (208.5, 42.3), 26.0 x 11.7, filled white with cut-out knob r=3.65 at y=48.15, x: 214.40 .. 228.60
        double sx = MarginX + 208.5;
        double sy = MarginY + 42.3;
        double sw = 26.0;
        double sh = 11.7;
        double cx = sx + sw * 0.5;
        double cy = sy + sh * 0.5;

        bool scaled = Math.Abs(pressScale - 1.0) > 0.001;
        if (scaled) dc.PushTransform(new ScaleTransform(pressScale, pressScale, cx, cy));

        if (isOn)
        {
            var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 56, 189, 248)), 1.3);
            dc.DrawRoundedRectangle(null, haloPen, new Rect(sx - 0.8, sy - 0.8, sw + 1.6, sh + 1.6), 6.7, 6.7);
        }

        var bodyGeom = new RectangleGeometry(new Rect(sx, sy, sw, sh), sh * 0.5, sh * 0.5);
        double kx = MarginX + Lerp(214.40, 228.60, knobPos);
        double ky = MarginY + 48.15;
        var cutoutGeom = new EllipseGeometry(new Point(kx, ky), 3.65, 3.65);
        var combined = new CombinedGeometry(GeometryCombineMode.Exclude, bodyGeom, cutoutGeom);
        dc.DrawGeometry(GlyphWhiteBrush, null, combined);

        if (scaled) dc.Pop();
    }

    private static void DrawSecondaryControls(DrawingContext dc, double reveal, bool isCollapsed)
    {
        // Compact floating pill inside top 24 px margin (y = 3 .. 21 -> zero top clipping inside 300x120)
        double barW = 66.0;
        double barH = 18.0;
        double bx = MarginX + (isCollapsed ? (OrbCenterX - barW * 0.5) : 176.0);
        double by = 3.0 + (1.0 - reveal) * 3.0;

        dc.PushOpacity(Math.Clamp(reveal, 0.0, 1.0));
        dc.DrawRoundedRectangle(SecondaryPillBrush, SecondaryPillPen, new Rect(bx, by, barW, barH), 9.0, 9.0);

        double c1x = bx + 11.0, cy = by + 9.0;
        dc.DrawEllipse(null, SecondaryIconPen, new Point(c1x, cy), 3.2, 3.2);
        dc.DrawEllipse(GlyphWhiteBrush, null, new Point(c1x, cy), 1.1, 1.1);

        double c2x = bx + 33.0;
        var chev = new StreamGeometry();
        using (StreamGeometryContext g = chev.Open())
        {
            if (isCollapsed)
            {
                g.BeginFigure(new Point(c2x - 2.9, cy + 1.6), false, false);
                g.LineTo(new Point(c2x, cy - 1.6), true, true);
                g.LineTo(new Point(c2x + 2.9, cy + 1.6), true, true);
            }
            else
            {
                g.BeginFigure(new Point(c2x - 2.9, cy - 1.6), false, false);
                g.LineTo(new Point(c2x, cy + 1.6), true, true);
                g.LineTo(new Point(c2x + 2.9, cy - 1.6), true, true);
            }
        }
        dc.DrawGeometry(null, SecondaryIconPen, chev);

        double c3x = bx + 55.0;
        dc.DrawLine(SecondaryIconPen, new Point(c3x - 2.6, cy - 2.6), new Point(c3x + 2.6, cy + 2.6));
        dc.DrawLine(SecondaryIconPen, new Point(c3x + 2.6, cy - 2.6), new Point(c3x - 2.6, cy + 2.6));

        dc.Pop();
    }

    /// <summary>
    /// Evaluates the 128x128 analytic liquid-wave iridescent sphere when wave points or color phase change.
    /// Identical shader math is implemented in TypeScript for Tauri's 128x128 ImageData.
    /// </summary>
    private void UpdateOrbBitmapIfNeeded(CapsuleMotionEngine eng)
    {
        double hash = eng.OrbColorPhaseTurns * 97.0 + eng.Desaturation * 31.0;
        for (int k = 0; k < eng.WavePoints.Length; k++)
        {
            hash = hash * 1.7 + eng.WavePoints[k].V * (k + 1);
        }
        if (Math.Abs(hash - _lastOrbHash) < 1e-7)
        {
            return;
        }
        _lastOrbHash = hash;

        // Precompute smooth Catmull-Rom spline wave boundary v(u) across 128 columns
        for (int x = 0; x < OrbTexSize; x++)
        {
            double u = ((x + 0.5) / OrbTexSize) * 2.0 - 1.0;
            _denseWaveV[x] = SampleCatmullRomWave(eng.WavePoints, u);
        }

        double phaseRad = eng.OrbColorPhaseTurns * 2.0 * Math.PI;
        double cosP = Math.Cos(phaseRad);
        double sinP = Math.Sin(phaseRad);
        double desat = eng.Desaturation;

        int idx = 0;
        for (int y = 0; y < OrbTexSize; y++)
        {
            double v = ((y + 0.5) / OrbTexSize) * 2.0 - 1.0;
            for (int x = 0; x < OrbTexSize; x++)
            {
                double u = ((x + 0.5) / OrbTexSize) * 2.0 - 1.0;
                double r2 = u * u + v * v;
                if (r2 > 1.04)
                {
                    _orbPixels[idx] = 0;
                    _orbPixels[idx + 1] = 0;
                    _orbPixels[idx + 2] = 0;
                    _orbPixels[idx + 3] = 0;
                    idx += 4;
                    continue;
                }

                // Slightly rotate color lookup coordinates during color drift/swirl (at rest phase=0 -> identity)
                double ru = u * cosP - v * sinP * 0.35;
                double rv = v * cosP + u * sinP * 0.35;

                // Upper warm iridescent field (sampled directly from UI.webp — rich gold, orange, coral-pink, magenta, top-left cyan)
                double wYellow = Gauss(ru, rv, -0.36, -0.46, 0.44);
                double wOrange = Gauss(ru, rv,  0.00, -0.42, 0.48);
                double wPink   = Gauss(ru, rv,  0.42, -0.26, 0.44);
                double wMag    = Gauss(ru, rv,  0.50,  0.04, 0.40);
                double wTopCya = Gauss(ru, rv, -0.80, -0.58, 0.36);
                double wSum = wYellow + wOrange + wPink + wMag + wTopCya + 1e-4;

                double upR = (238 * wYellow + 235 * wOrange + 240 * wPink + 212 * wMag + 78  * wTopCya) / wSum;
                double upG = (204 * wYellow + 154 * wOrange + 78  * wPink + 32  * wMag + 186 * wTopCya) / wSum;
                double upB = (92  * wYellow + 88  * wOrange + 126 * wPink + 176 * wMag + 192 * wTopCya) / wSum;

                // Lower cool oceanic field (deep royal blue left, vivid emerald green right crest, teal bottom)
                double cBlue  = Gauss(ru, rv, -0.46, 0.20, 0.50);
                double cGreen = Gauss(ru, rv,  0.36, 0.20, 0.44);
                double cTeal  = Gauss(ru, rv,  0.06, 0.80, 0.54);
                double cCyan  = Gauss(ru, rv,  0.78, 0.28, 0.40);
                double cSum = cBlue + cGreen + cTeal + cCyan + 1e-4;

                double loR = (1   * cBlue + 3   * cGreen + 7   * cTeal + 82  * cCyan) / cSum;
                double loG = (92  * cBlue + 186 * cGreen + 134 * cTeal + 185 * cCyan) / cSum;
                double loB = (188 * cBlue + 122 * cGreen + 172 * cTeal + 188 * cCyan) / cSum;

                // Feathered liquid-wave boundary + deep purple (#600499) trough along central dip
                double waveV = _denseWaveV[x];
                double dist = v - waveV;
                double lowerMix = SmoothStep(-0.095, 0.095, dist);

                // Purple optical refraction concentrated near the central wave valley (u ~ 0, dist ~ 0)
                double trough = Math.Exp(-(dist * dist) / (2.0 * 0.11 * 0.11)) * Math.Exp(-((u - 0.02) * (u - 0.02)) / (2.0 * 0.34 * 0.34));

                double r = Lerp(upR, loR, lowerMix);
                double g = Lerp(upG, loG, lowerMix);
                double b = Lerp(upB, loB, lowerMix);

                // Blend deep violet trough (#600499)
                r = Lerp(r, 96.0, trough * 0.74);
                g = Lerp(g, 4.0,  trough * 0.74);
                b = Lerp(b, 153.0, trough * 0.74);

                // Subtle spherical rim cyan/depth shading matching UI.webp's glass refraction
                double rim = SmoothStep(0.66, 1.0, Math.Sqrt(Math.Min(1.0, r2)));
                r = Lerp(r, 62.0,  rim * 0.22);
                g = Lerp(g, 165.0, rim * 0.22);
                b = Lerp(b, 185.0, rim * 0.22);

                if (desat > 0.001)
                {
                    double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                    r = Lerp(r, lum, desat);
                    g = Lerp(g, lum, desat);
                    b = Lerp(b, lum, desat);
                }

                _orbPixels[idx]     = (byte)Math.Clamp(b, 0, 255);
                _orbPixels[idx + 1] = (byte)Math.Clamp(g, 0, 255);
                _orbPixels[idx + 2] = (byte)Math.Clamp(r, 0, 255);
                _orbPixels[idx + 3] = 255;
                idx += 4;
            }
        }

        _orbBitmap.WritePixels(new Int32Rect(0, 0, OrbTexSize, OrbTexSize), _orbPixels, OrbTexSize * 4, 0);
    }

    public static double SampleCatmullRomWave((double U, double V)[] pts, double u)
    {
        if (u <= pts[0].U) return pts[0].V;
        int last = pts.Length - 1;
        if (u >= pts[last].U) return pts[last].V;

        int seg = 0;
        for (int i = 0; i < last; i++)
        {
            if (u >= pts[i].U && u <= pts[i + 1].U)
            {
                seg = i;
                break;
            }
        }

        (double u0, double v0) = pts[Math.Max(0, seg - 1)];
        (double u1, double v1) = pts[seg];
        (double u2, double v2) = pts[seg + 1];
        (double u3, double v3) = pts[Math.Min(last, seg + 2)];
        _ = u0; _ = u3;

        double span = Math.Max(1e-5, u2 - u1);
        double t = (u - u1) / span;
        double t2 = t * t;
        double t3 = t2 * t;

        return 0.5 * (
            (2.0 * v1) +
            (-v0 + v2) * t +
            (2.0 * v0 - 5.0 * v1 + 4.0 * v2 - v3) * t2 +
            (-v0 + 3.0 * v1 - 3.0 * v2 + v3) * t3);
    }

    private static double Gauss(double u, double v, double cu, double cv, double sigma)
    {
        double du = u - cu;
        double dv = v - cv;
        return Math.Exp(-(du * du + dv * dv) / (2.0 * sigma * sigma));
    }

    private static BitmapSource CreateChromeBezelBitmap()
    {
        byte[] px = new byte[RingTexSize * RingTexSize * 4];
        double half = RingTexSize * 0.5;
        double outerR = half - 0.5;
        double innerR = outerR * (OrbSphereRadius / OrbRingRadius) - 0.4;

        for (int y = 0; y < RingTexSize; y++)
        {
            double dy = (y + 0.5) - half;
            for (int x = 0; x < RingTexSize; x++)
            {
                double dx = (x + 0.5) - half;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                int idx = (y * RingTexSize + x) * 4;

                if (dist > outerR + 0.8 || dist < innerR - 0.8)
                {
                    continue;
                }

                // Anti-aliased ring alpha
                double aOuter = SmoothStep(outerR + 0.7, outerR - 0.5, dist);
                double aInner = SmoothStep(innerR - 0.7, innerR + 0.5, dist);
                double alpha = aOuter * aInner;

                // 4-lobe brushed chrome reflection matching UI.webp bezel bands (#1C1A1D .. #DCD4D8)
                double theta = Math.Atan2(dy, dx);
                double band = 0.50
                    + 0.36 * Math.Cos(4.0 * theta - 0.15)
                    + 0.14 * Math.Cos(2.0 * theta + 0.85)
                    + 0.08 * Math.Sin(3.0 * theta - 0.40);
                band = Math.Clamp(band, 0.0, 1.0);

                // Subtle radial bevel highlight across ring thickness
                double radialPos = Math.Clamp((dist - innerR) / Math.Max(1.0, outerR - innerR), 0.0, 1.0);
                double bevel = 1.0 - 0.28 * Math.Abs(radialPos - 0.48) * 2.0;
                double m = Math.Clamp(band * bevel, 0.0, 1.0);

                // Interpolate metallic warm-neutral grays (#1C1A1D -> #988C92 -> #DCD4D8)
                double r = m < 0.65 ? Lerp(28, 152, m / 0.65) : Lerp(152, 220, (m - 0.65) / 0.35);
                double g = m < 0.65 ? Lerp(26, 140, m / 0.65) : Lerp(140, 212, (m - 0.65) / 0.35);
                double b = m < 0.65 ? Lerp(29, 146, m / 0.65) : Lerp(146, 216, (m - 0.65) / 0.35);

                // Premultiplied BGRA
                px[idx]     = (byte)Math.Clamp(b * alpha, 0, 255);
                px[idx + 1] = (byte)Math.Clamp(g * alpha, 0, 255);
                px[idx + 2] = (byte)Math.Clamp(r * alpha, 0, 255);
                px[idx + 3] = (byte)Math.Clamp(255.0 * alpha, 0, 255);
            }
        }

        BitmapSource bmp = BitmapSource.Create(
            RingTexSize, RingTexSize, 96, 96, PixelFormats.Pbgra32, null, px, RingTexSize * 4);
        bmp.Freeze();
        return bmp;
    }

    private static Brush CreateFrostFillBrush()
    {
        // Milky frosted ends (44%) tapering to 22% across center span, matching UI.webp
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(114, 255, 255, 255), 0.00),
                new GradientStop(Color.FromArgb(72,  255, 255, 255), 0.22),
                new GradientStop(Color.FromArgb(56,  255, 255, 255), 0.50),
                new GradientStop(Color.FromArgb(72,  255, 255, 255), 0.78),
                new GradientStop(Color.FromArgb(114, 255, 255, 255), 1.00)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateFrostSheenBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(30, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(4,  255, 255, 255), 0.48),
                new GradientStop(Color.FromArgb(18, 255, 255, 255), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateFrostNoiseBrush()
    {
        // Deterministic 64x64 fine frost grain (alpha 5..9 / 255)
        const int sz = 64;
        byte[] px = new byte[sz * sz * 4];
        uint state = 0x06B17C05u;
        for (int i = 0; i < sz * sz; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            byte a = (byte)(3 + (state % 6));
            byte v = (state & 0x100) != 0 ? (byte)255 : (byte)210;
            byte pv = (byte)(v * a / 255);
            px[i * 4] = pv;
            px[i * 4 + 1] = pv;
            px[i * 4 + 2] = pv;
            px[i * 4 + 3] = a;
        }
        BitmapSource bmp = BitmapSource.Create(sz, sz, 96, 96, PixelFormats.Pbgra32, null, px, sz * 4);
        bmp.Freeze();
        var ib = new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 64, 64),
            ViewportUnits = BrushMappingMode.Absolute
        };
        ib.Freeze();
        return ib;
    }

    private static Pen CreateFrostBorderPen()
    {
        var grad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.2),
            EndPoint = new Point(1, 0.8),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(182, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(132, 255, 255, 255), 0.5),
                new GradientStop(Color.FromArgb(176, 255, 255, 255), 1.0)
            ]
        };
        grad.Freeze();
        var pen = new Pen(grad, 1.0);
        pen.Freeze();
        return pen;
    }

    private static Brush CreateCoreBaseBrush()
    {
        // Deep plum: #2d1320 top, #3b1627 middle-left, #28131f bottom
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.25, 0),
            EndPoint = new Point(0.5, 1),
            GradientStops =
            [
                new GradientStop(Color.FromRgb(0x2D, 0x13, 0x20), 0.0),
                new GradientStop(Color.FromRgb(0x3B, 0x16, 0x27), 0.48),
                new GradientStop(Color.FromRgb(0x28, 0x13, 0x1F), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateCoreRightGlowBrush()
    {
        // #441e34 warm plum lift on right half of dark core
        var b = new RadialGradientBrush
        {
            Center = new Point(0.76, 0.50),
            GradientOrigin = new Point(0.76, 0.50),
            RadiusX = 0.62,
            RadiusY = 0.75,
            GradientStops =
            [
                new GradientStop(Color.FromArgb(185, 0x44, 0x1E, 0x34), 0.0),
                new GradientStop(Color.FromArgb(0,   0x44, 0x1E, 0x34), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateOrbGlossBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(56, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(15, 255, 255, 255), 0.55),
                new GradientStop(Color.FromArgb(0,  255, 255, 255), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush[] CreateShadowLayerBrushes()
    {
        byte[] alphas = [14, 10, 7, 4];
        var arr = new Brush[alphas.Length];
        for (int i = 0; i < alphas.Length; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb(alphas[i], 8, 8, 20));
            b.Freeze();
            arr[i] = b;
        }
        return arr;
    }

    private static Brush CreateFrozenSolid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color c, double thickness)
    {
        var p = new Pen(CreateFrozenSolid(c), thickness);
        p.Freeze();
        return p;
    }

    private static Pen CreateFrozenRoundPen(Color c, double thickness)
    {
        var p = new Pen(CreateFrozenSolid(c), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        p.Freeze();
        return p;
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }
}
