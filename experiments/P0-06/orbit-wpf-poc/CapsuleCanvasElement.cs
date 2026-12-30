using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.P006.Wpf;

/// <summary>
/// High-performance vector + analytic liquid/energy-orb renderer for the final compact 220x68 ORBIT capsule.
/// Mirrors capsuleCanvasRenderer.ts 1:1 across all states:
/// - Idle: original UI.webp multicolor liquid-wave orb
/// - Listening: assets/ListningColor.jpg (obsidian glass bubble + cyan/cobalt arcs)
/// - Thinking: assets/ThinkingColor.jpg (violet plasma nebula + white focal center core)
/// - Speaking: assets/SpeakingColor.jpg (dark navy mesh-ribbon sphere: lime, emerald, cyan, royal blue)
/// - Executing: assets/ExecutingColor.jpg (molten solar-amber core + rotating dark-bronze precision ring)
/// </summary>
public sealed class CapsuleCanvasElement : FrameworkElement
{
    public const double WindowW = 260.0;
    public const double WindowH = 100.0;
    public const double MarginX = 20.0;
    public const double MarginY = 20.0;
    public const double CapsuleW = 220.0;
    public const double CapsuleH = 68.0;
    public const double OrbCenterX = 83.7;
    public const double OrbCenterY = 34.2;
    public const double OrbRingRadius = 19.15;
    public const double OrbSphereRadius = 17.60;
    private const double HouseScaleRef = 68.0 / 110.0;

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
    private static readonly BitmapSource ExecutingRingBitmap = CreateExecutingBronzeRingBitmap();
    private static readonly Brush OrbGlossBrushFull = CreateOrbGlossBrush(56);
    private static readonly Brush OrbGlossBrushLight = CreateOrbGlossBrush(26);
    private static readonly Pen OrbRimShadePen = CreateFrozenPen(Color.FromArgb(56, 8, 18, 32), 0.9);
    private static readonly Brush GlyphWhiteBrush = CreateFrozenSolid(Color.FromRgb(247, 247, 249));
    private static readonly Brush GlyphWarmWhiteBrush = CreateFrozenSolid(Color.FromRgb(255, 233, 199));
    private static readonly Brush GlyphDimBrush = CreateFrozenSolid(Color.FromArgb(165, 247, 247, 249));
    private static readonly Pen UpperSwitchOnPen = CreateFrozenPen(Color.FromRgb(247, 247, 249), 1.15);
    private static readonly Pen UpperSwitchOffPen = CreateFrozenPen(Color.FromArgb(158, 247, 247, 249), 1.15);
    private static readonly Brush SecondaryPillBrush = CreateFrozenSolid(Color.FromArgb(214, 36, 18, 29));
    private static readonly Pen SecondaryPillPen = CreateFrozenPen(Color.FromArgb(115, 255, 255, 255), 1.0);
    private static readonly Pen SecondaryIconPen = CreateFrozenRoundPen(Color.FromArgb(235, 247, 247, 249), 1.15);
    private static readonly Brush[] ShadowLayerBrushes = CreateShadowLayerBrushes();

    private readonly WriteableBitmap _orbBitmap = new(OrbTexSize, OrbTexSize, 96, 96, PixelFormats.Bgra32, null);
    private readonly byte[] _orbPixels = new byte[OrbTexSize * OrbTexSize * 4];
    private readonly double[] _denseWaveV = new double[OrbTexSize];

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

        double capX = MarginX + Lerp(0.0, OrbCenterX - 24.0, m);
        double capY = MarginY + Lerp(0.0, OrbCenterY - 24.0, m);
        double capW = Lerp(CapsuleW, 48.0, m);
        double capH = Lerp(CapsuleH, 48.0, m);
        double capR = capH * 0.5;
        var capRect = new Rect(capX, capY, capW, capH);
        var capGeom = new RectangleGeometry(capRect, capR, capR);

        // 1. Soft multi-layer ambient shadow (zero BlurEffect)
        for (int s = 0; s < ShadowLayerBrushes.Length; s++)
        {
            double pad = (s + 1) * 1.5;
            double yOff = (s + 1) * 0.72;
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

        if (eng.WakeSweepProgress is >= 0.0 and <= 1.0)
        {
            double sweepCenter = capX + capW * eng.WakeSweepProgress;
            double sweepAlpha = Math.Sin(Math.PI * eng.WakeSweepProgress) * 0.85;
            var sweepBrush = new RadialGradientBrush
            {
                Center = new Point((sweepCenter - capX) / capW, 0.0),
                GradientOrigin = new Point((sweepCenter - capX) / capW, 0.0),
                RadiusX = 0.24,
                RadiusY = 0.45,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(sweepAlpha * 255), 0, 232, 255), 0.0),
                    new GradientStop(Color.FromArgb(0, 0, 232, 255), 1.0)
                ]
            };
            dc.DrawRoundedRectangle(null, new Pen(sweepBrush, 1.4), borderRect, capR - 0.5, capR - 0.5);
        }

        // 3. Dark plum core
        double coreX = MarginX + Lerp(58.8, OrbCenterX - 21.0, m);
        double coreY = MarginY + Lerp(8.7, OrbCenterY - 21.0, m);
        double coreW = Lerp(102.4, 42.0, m);
        double coreH = Lerp(50.8, 42.0, m);
        double coreR = coreH * 0.5;
        var coreRect = new Rect(coreX, coreY, coreW, coreH);
        var coreGeom = new RectangleGeometry(coreRect, coreR, coreR);

        dc.PushClip(coreGeom);
        dc.DrawRectangle(CoreBaseBrush, null, coreRect);
        dc.DrawRectangle(CoreRightGlowBrush, null, coreRect);

        double orbWinX = MarginX + OrbCenterX;
        double orbWinY = MarginY + OrbCenterY;

        // State-matched ambient inner glow inside dark core
        if (eng.GlowKind != 0 && eng.GlowOpacity > 0.005)
        {
            Color glowCol = eng.GlowKind switch
            {
                1 => Color.FromRgb(0, 224, 255),   // Listening: electric cyan
                2 => Color.FromRgb(142, 48, 255),  // Thinking: luminous violet
                3 => Color.FromRgb(38, 212, 146),  // Speaking: emerald-aqua
                4 => Color.FromRgb(255, 138, 18),  // Executing: solar amber-orange
                _ => Color.FromRgb(226, 195, 106)  // Error/Paused: soft amber
            };
            byte ga = (byte)Math.Clamp(eng.GlowOpacity * 150.0, 0, 224);
            var glowBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(orbWinX, orbWinY),
                GradientOrigin = new Point(orbWinX, orbWinY),
                RadiusX = 36.5,
                RadiusY = 32.5,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(ga, glowCol.R, glowCol.G, glowCol.B), 0.33),
                    new GradientStop(Color.FromArgb(0, glowCol.R, glowCol.G, glowCol.B), 1.0)
                ]
            };
            dc.DrawEllipse(glowBrush, null, new Point(orbWinX, orbWinY), 36.5, 32.5);
        }

        // State-matched ripple rings clipped to dark core
        foreach (RippleRingState rip in eng.Ripples)
        {
            double p = Math.Clamp(rip.AgeSec / 0.600, 0.0, 1.0);
            double travel = rip.Inward ? 13.6 * (1.0 - p) : 13.6 * p;
            double rad = OrbRingRadius + travel;
            byte alpha = (byte)Math.Clamp((1.0 - p) * 0.40 * 255.0, 0, 255);
            Color rc = rip.Inward ? Color.FromArgb(alpha, 0, 232, 255) : Color.FromArgb(alpha, 88, 238, 160);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(rc), 1.1), new Point(orbWinX, orbWinY), rad, rad);
        }

        // 7 Round-capped waveform bars (1.8 px width; warm solar tint during Executing)
        if (contentAlpha > 0.01)
        {
            if (contentAlpha < 0.999) dc.PushOpacity(contentAlpha);
            Brush barBrush = eng.ExecutingRingOpacity > 0.5 ? GlyphWarmWhiteBrush : GlyphWhiteBrush;
            for (int i = 0; i < 7; i++)
            {
                double bh = Math.Clamp(eng.BarHeights[i], 1.9, 32.1);
                double bx = MarginX + CapsuleMotionEngine.BarCentersX[i] - 0.9;
                double by = MarginY + 34.15 - bh * 0.5;
                dc.DrawRoundedRectangle(barBrush, null, new Rect(bx, by, 1.8, bh), 0.9, 0.9);
            }
            if (contentAlpha < 0.999) dc.Pop();
        }

        dc.Pop(); // End dark core clip
        dc.DrawRoundedRectangle(null, CoreInnerRimPen, coreRect, coreR, coreR);

        // 4. Orb Chrome Ring (morphs smoothly into Rotating Bronze Tech Ring in Executing) + Sphere
        UpdateOrbBitmapIfNeeded(eng);

        if (Math.Abs(eng.OrbScale - 1.0) > 0.001)
        {
            dc.PushTransform(new ScaleTransform(eng.OrbScale, eng.OrbScale, orbWinX, orbWinY));
        }

        var ringRect = new Rect(orbWinX - OrbRingRadius, orbWinY - OrbRingRadius, OrbRingRadius * 2.0, OrbRingRadius * 2.0);
        dc.DrawImage(ChromeBezelBitmap, ringRect);

        if (eng.ExecutingRingOpacity > 0.01)
        {
            dc.PushOpacity(Math.Clamp(eng.ExecutingRingOpacity, 0.0, 1.0));
            dc.PushTransform(new RotateTransform(eng.ExecutingRingTurns * 360.0, orbWinX, orbWinY));
            double er = OrbRingRadius + 0.8;
            dc.DrawImage(ExecutingRingBitmap, new Rect(orbWinX - er, orbWinY - er, er * 2.0, er * 2.0));
            dc.Pop();
            dc.Pop();
        }

        if (eng.GlowKind == 1)
        {
            byte a = (byte)Math.Clamp(eng.GlowOpacity * 0.72 * 255.0, 0, 192);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(a, 0, 235, 255)), 1.0), new Point(orbWinX, orbWinY), OrbRingRadius + 0.4, OrbRingRadius + 0.4);
        }
        else if (eng.GlowKind == 2)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(184, 182, 92, 255)), 1.0), new Point(orbWinX, orbWinY), OrbRingRadius + 0.4, OrbRingRadius + 0.4);
        }
        else if (eng.GlowKind == 5)
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(175, 226, 195, 106)), 1.3), new Point(orbWinX, orbWinY), OrbRingRadius + 0.5, OrbRingRadius + 0.5);
        }

        if (eng.RingHighlightOpacity > 0.01)
        {
            double angle = eng.RingHighlightTurns * 2.0 * Math.PI;
            double hx = orbWinX + Math.Cos(angle) * (OrbRingRadius - 0.8);
            double hy = orbWinY + Math.Sin(angle) * (OrbRingRadius - 0.8);
            byte ha = (byte)Math.Clamp(eng.RingHighlightOpacity * 235, 0, 255);
            var hiBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(hx, hy),
                GradientOrigin = new Point(hx, hy),
                RadiusX = 7.0,
                RadiusY = 7.0,
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(ha, 244, 224, 255), 0.0),
                    new GradientStop(Color.FromArgb(0, 168, 72, 255), 1.0)
                ]
            };
            var ringClip = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new EllipseGeometry(new Point(orbWinX, orbWinY), OrbRingRadius + 0.5, OrbRingRadius + 0.5),
                new EllipseGeometry(new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius));
            dc.PushClip(ringClip);
            dc.DrawEllipse(hiBrush, null, new Point(hx, hy), 7.0, 7.0);
            dc.Pop();
        }

        var sphereClip = new EllipseGeometry(new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius);
        var sphereRect = new Rect(orbWinX - OrbSphereRadius, orbWinY - OrbSphereRadius, OrbSphereRadius * 2.0, OrbSphereRadius * 2.0);
        dc.PushClip(sphereClip);
        dc.DrawImage(_orbBitmap, sphereRect);
        Brush gloss = (eng.GlowKind == 2 || eng.GlowKind == 4) ? OrbGlossBrushLight : OrbGlossBrushFull;
        dc.DrawEllipse(gloss, null, new Point(orbWinX, orbWinY - 8.4), 12.1, 6.55);
        dc.Pop();
        dc.DrawEllipse(null, OrbRimShadePen, new Point(orbWinX, orbWinY), OrbSphereRadius, OrbSphereRadius);

        if (Math.Abs(eng.OrbScale - 1.0) > 0.001)
        {
            dc.Pop();
        }

        // 5. Left House Icon & Right Switches
        if (contentAlpha > 0.01)
        {
            if (contentAlpha < 0.999) dc.PushOpacity(contentAlpha);
            DrawHouseIcon(dc, eng.HouseScale);
            DrawUpperMicSwitch(dc, eng.MicKnobPos, eng.MicSwitchOn, eng.MicPressScale);
            DrawLowerGamingSwitch(dc, eng.GamingKnobPos, eng.GamingSwitchOn, eng.GamingPressScale);
            if (contentAlpha < 0.999) dc.Pop();
        }

        // 6. Secondary controls bar (hover/focus only)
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
        double cx = MarginX + 31.35;
        double cy = MarginY + 34.85;
        Point Hp(double refX, double refY) =>
            new(cx + (refX - 51.3) * HouseScaleRef, cy + (refY - 56.35) * HouseScaleRef);

        bool scaled = Math.Abs(scale - 1.0) > 0.001;
        if (scaled) dc.PushTransform(new ScaleTransform(scale, scale, cx, cy));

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

        if (scaled) dc.Pop();
    }

    private static void DrawUpperMicSwitch(DrawingContext dc, double knobPos, bool isOn, double pressScale)
    {
        double sx = MarginX + 176.0;
        double sy = MarginY + 22.1;
        double sw = 22.6;
        double sh = 10.45;
        double cx = sx + sw * 0.5;
        double cy = sy + sh * 0.5;

        bool scaled = Math.Abs(pressScale - 1.0) > 0.001;
        if (scaled) dc.PushTransform(new ScaleTransform(pressScale, pressScale, cx, cy));

        var strokeRect = new Rect(sx + 0.575, sy + 0.575, sw - 1.15, sh - 1.15);
        double r = strokeRect.Height * 0.5;
        dc.DrawRoundedRectangle(null, isOn ? UpperSwitchOnPen : UpperSwitchOffPen, strokeRect, r, r);

        double kx = MarginX + Lerp(181.2, 193.4, knobPos);
        double ky = MarginY + 27.32;
        dc.DrawEllipse(isOn ? GlyphWhiteBrush : GlyphDimBrush, null, new Point(kx, ky), 3.2, 3.2);

        if (scaled) dc.Pop();
    }

    private static void DrawLowerGamingSwitch(DrawingContext dc, double knobPos, bool isOn, double pressScale)
    {
        double sx = MarginX + 176.3;
        double sy = MarginY + 35.9;
        double sw = 22.1;
        double sh = 9.95;
        double cx = sx + sw * 0.5;
        double cy = sy + sh * 0.5;

        bool scaled = Math.Abs(pressScale - 1.0) > 0.001;
        if (scaled) dc.PushTransform(new ScaleTransform(pressScale, pressScale, cx, cy));

        if (isOn)
        {
            var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(120, 56, 189, 248)), 1.2);
            dc.DrawRoundedRectangle(null, haloPen, new Rect(sx - 0.7, sy - 0.7, sw + 1.4, sh + 1.4), 5.7, 5.7);
        }

        var bodyGeom = new RectangleGeometry(new Rect(sx, sy, sw, sh), sh * 0.5, sh * 0.5);
        double kx = MarginX + Lerp(181.25, 193.35, knobPos);
        double ky = MarginY + 40.88;
        var cutoutGeom = new EllipseGeometry(new Point(kx, ky), 3.1, 3.1);
        var combined = new CombinedGeometry(GeometryCombineMode.Exclude, bodyGeom, cutoutGeom);
        dc.DrawGeometry(GlyphWhiteBrush, null, combined);

        if (scaled) dc.Pop();
    }

    private static void DrawSecondaryControls(DrawingContext dc, double reveal, bool isCollapsed)
    {
        double barW = 60.0;
        double barH = 16.0;
        double bx = MarginX + (isCollapsed ? (OrbCenterX - barW * 0.5) : 148.0);
        double by = 2.0 + (1.0 - reveal) * 2.5;

        dc.PushOpacity(Math.Clamp(reveal, 0.0, 1.0));
        dc.DrawRoundedRectangle(SecondaryPillBrush, SecondaryPillPen, new Rect(bx, by, barW, barH), 8.0, 8.0);

        double c1x = bx + 10.0, cy = by + 8.0;
        dc.DrawEllipse(null, SecondaryIconPen, new Point(c1x, cy), 2.8, 2.8);
        dc.DrawEllipse(GlyphWhiteBrush, null, new Point(c1x, cy), 1.0, 1.0);

        double c2x = bx + 30.0;
        var chev = new StreamGeometry();
        using (StreamGeometryContext g = chev.Open())
        {
            if (isCollapsed)
            {
                g.BeginFigure(new Point(c2x - 2.6, cy + 1.4), false, false);
                g.LineTo(new Point(c2x, cy - 1.4), true, true);
                g.LineTo(new Point(c2x + 2.6, cy + 1.4), true, true);
            }
            else
            {
                g.BeginFigure(new Point(c2x - 2.6, cy - 1.4), false, false);
                g.LineTo(new Point(c2x, cy + 1.4), true, true);
                g.LineTo(new Point(c2x + 2.6, cy - 1.4), true, true);
            }
        }
        dc.DrawGeometry(null, SecondaryIconPen, chev);

        double c3x = bx + 50.0;
        dc.DrawLine(SecondaryIconPen, new Point(c3x - 2.3, cy - 2.3), new Point(c3x + 2.3, cy + 2.3));
        dc.DrawLine(SecondaryIconPen, new Point(c3x + 2.3, cy - 2.3), new Point(c3x - 2.3, cy + 2.3));

        dc.Pop();
    }

    private void UpdateOrbBitmapIfNeeded(CapsuleMotionEngine eng)
    {
        bool isAnimatedSpecial = eng.CurrentState is not (CapsuleVisualState.Idle or CapsuleVisualState.Error or CapsuleVisualState.Paused);
        double waveHash = 0.0;
        for (int k = 0; k < eng.WavePoints.Length; k++)
        {
            waveHash = waveHash * 1.7 + eng.WavePoints[k].V * (k + 1);
        }

        double hash =
            eng.OrbColorPhaseTurns * 97.0 +
            eng.Desaturation * 31.0 +
            eng.StateBlend * 19.0 +
            eng.SmoothedLevel * 13.0 +
            (isAnimatedSpecial ? eng.TotalTimeSec * 7.3 : 0.0) +
            StateId(eng.CurrentState) * 101.0 +
            StateId(eng.PreviousState) * 211.0 +
            waveHash;

        if (Math.Abs(hash - _lastOrbHash) < 1e-7)
        {
            return;
        }
        _lastOrbHash = hash;

        for (int x = 0; x < OrbTexSize; x++)
        {
            double u = ((x + 0.5) / OrbTexSize) * 2.0 - 1.0;
            _denseWaveV[x] = SampleCatmullRomWave(eng.WavePoints, u);
        }

        double phaseRad = eng.OrbColorPhaseTurns * 2.0 * Math.PI;
        double t = (eng.ReducedMotion || eng.GamingSwitchOn) ? 0.0 : eng.TotalTimeSec;
        double level = eng.GamingSwitchOn ? 0.0 : eng.SmoothedLevel;
        double desat = eng.Desaturation;
        double blend = Math.Clamp(eng.StateBlend, 0.0, 1.0);
        CapsuleVisualState curState = eng.CurrentState;
        CapsuleVisualState prevState = eng.PreviousState;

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

                double rad = Math.Sqrt(Math.Min(1.04, r2));
                double waveV = _denseWaveV[x];

                (double r, double g, double b) = SampleOrbStateColor(curState, u, v, rad, t, level, waveV, phaseRad);
                if (blend < 0.999 && prevState != curState)
                {
                    (double pr, double pg, double pb) = SampleOrbStateColor(prevState, u, v, rad, t, level, waveV, phaseRad);
                    r = Lerp(pr, r, blend);
                    g = Lerp(pg, g, blend);
                    b = Lerp(pb, b, blend);
                }

                if (desat > 0.001)
                {
                    double lum = 0.299 * r + 0.587 * g + 0.114 * b;
                    r = Lerp(r, lum, desat);
                    g = Lerp(g, lum, desat);
                    b = Lerp(b, lum, desat);
                }

                _orbPixels[idx] = (byte)Math.Clamp(b, 0, 255);
                _orbPixels[idx + 1] = (byte)Math.Clamp(g, 0, 255);
                _orbPixels[idx + 2] = (byte)Math.Clamp(r, 0, 255);
                _orbPixels[idx + 3] = 255;
                idx += 4;
            }
        }

        _orbBitmap.WritePixels(new Int32Rect(0, 0, OrbTexSize, OrbTexSize), _orbPixels, OrbTexSize * 4, 0);
    }

    private static int StateId(CapsuleVisualState st) => st switch
    {
        CapsuleVisualState.Idle => 0,
        CapsuleVisualState.Listening => 1,
        CapsuleVisualState.Thinking => 2,
        CapsuleVisualState.Speaking => 3,
        CapsuleVisualState.Executing => 4,
        CapsuleVisualState.Error => 5,
        _ => 6
    };

    private static (double R, double G, double B) SampleOrbStateColor(
        CapsuleVisualState state,
        double u,
        double v,
        double rad,
        double t,
        double level,
        double waveV,
        double phaseRad)
    {
        if (state == CapsuleVisualState.Listening)
        {
            double pulse = 0.88 + 0.24 * level + 0.08 * Math.Sin(t * 2.2);
            double angle = Math.Atan2(v, u);
            double hollow = SmoothStep(0.32, 0.92, rad);
            double rim = SmoothStep(0.60, 1.0, rad);
            double edgeGlow = Math.Pow(SmoothStep(0.56, 0.99, rad), 2.0);

            double r = 1.0, g = 3.0, b = 8.0;

            double blueSweep1 = Gauss(u, v, -0.46 + 0.05 * Math.Sin(t * 1.4), -0.58, 0.36) * hollow;
            double blueSweep2 = Gauss(u, v, 0.56, 0.06 + 0.05 * Math.Cos(t * 1.2), 0.38) * hollow;
            double blueBottom = Gauss(u, v, 0.34, 0.78, 0.38) * hollow;
            double blueMix = Math.Clamp((blueSweep1 * 0.9 + blueSweep2 * 0.95 + blueBottom * 1.05) * pulse, 0, 1);
            r = Lerp(r, 2.0, blueMix * 0.45);
            g = Lerp(g, 36.0, blueMix * 0.85);
            b = Lerp(b, 218.0, blueMix);

            double cyanLobe1 = Math.Pow(Math.Max(0.0, Math.Cos(angle + 2.35 - 0.14 * Math.Sin(t * 1.3))), 2.2);
            double cyanLobe2 = Math.Pow(Math.Max(0.0, Math.Cos(angle - 0.85 + 0.14 * Math.Cos(t * 1.1))), 2.0);
            double cyanArc = Math.Clamp((cyanLobe1 * 1.05 + cyanLobe2 * 1.15) * edgeGlow * pulse, 0, 1);
            r = Lerp(r, 12.0, cyanArc * 0.65);
            g = Lerp(g, 238.0, cyanArc);
            b = Lerp(b, 255.0, cyanArc);

            double tealLeft = Gauss(u, v, -0.82, 0.28, 0.32) * rim;
            r = Lerp(r, 12.0, tealLeft * 0.5);
            g = Lerp(g, 212.0, tealLeft * 0.82);
            b = Lerp(b, 178.0, tealLeft * 0.70);

            double arc1 = Math.Exp(-Math.Pow((v - (-0.48 + 0.78 * u * u + 0.03 * Math.Sin(t * 1.5))) / 0.018, 2.0));
            double arc2 = Math.Exp(-Math.Pow((u - (0.44 - 0.76 * v * v - 0.03 * Math.Cos(t * 1.2))) / 0.018, 2.0));
            double seam = Math.Clamp((arc1 * 0.42 + arc2 * 0.36) * SmoothStep(0.95, 0.60, rad) * hollow * pulse, 0, 1);
            r = Lerp(r, 90.0, seam * 0.55);
            g = Lerp(g, 232.0, seam * 0.78);
            b = Lerp(b, 255.0, seam * 0.90);

            double spec1 = Gauss(u, v, -0.18, -0.86, 0.16) * rim;
            double spec2 = Gauss(u, v, 0.84, -0.06, 0.16) * rim;
            double spec = Math.Clamp((spec1 * 1.2 + spec2 * 1.05) * pulse, 0, 1);
            r = Lerp(r, 238.0, spec * 0.92);
            g = Lerp(g, 255.0, spec);
            b = Lerp(b, 255.0, spec);

            return (r, g, b);
        }

        if (state == CapsuleVisualState.Thinking)
        {
            double rot = t * 0.48;
            double ru = u * Math.Cos(rot) - v * Math.Sin(rot);
            double rv = u * Math.Sin(rot) + v * Math.Cos(rot);
            double pulse = 0.90 + 0.14 * Math.Sin(t * 2.1);

            double r = Lerp(42.0, 22.0, rad);
            double g = Lerp(4.0, 0.0, rad);
            double b = Lerp(128.0, 68.0, rad);

            double w1 = Math.Sin(ru * 5.2 + Math.Sin(rv * 3.8 + t * 0.9) * 1.4);
            double w2 = Math.Cos(rv * 6.0 - Math.Sin(ru * 4.5 - t * 0.7) * 1.3);
            double w3 = Math.Sin((ru + rv) * 7.2 + t * 1.1);
            double f1 = Math.Pow(1.0 - Math.Abs(w1), 3.6);
            double f2 = Math.Pow(1.0 - Math.Abs(w2), 3.8);
            double f3 = Math.Pow(1.0 - Math.Abs(w3), 4.2);
            double filaments = Math.Clamp((f1 * 0.52 + f2 * 0.48 + f3 * 0.34) * (1.0 - 0.18 * rad), 0, 1);

            r = Lerp(r, 152.0, filaments);
            g = Lerp(g, 42.0, filaments);
            b = Lerp(b, 255.0, filaments);

            double cloud = Math.Exp(-(rad * rad) / (2.0 * 0.55 * 0.55)) * pulse;
            r = Lerp(r, 108.0, cloud * 0.55);
            g = Lerp(g, 18.0, cloud * 0.55);
            b = Lerp(b, 226.0, cloud * 0.65);

            double coreHalo = Math.Exp(-(rad * rad) / (2.0 * 0.24 * 0.24)) * pulse;
            double coreDot = Math.Exp(-(rad * rad) / (2.0 * 0.095 * 0.095)) * pulse;
            r = Lerp(r, 214.0, Math.Clamp(coreHalo * 0.75, 0, 1));
            g = Lerp(g, 150.0, Math.Clamp(coreHalo * 0.65, 0, 1));
            b = Lerp(b, 255.0, Math.Clamp(coreHalo * 0.9, 0, 1));
            r = Lerp(r, 255.0, Math.Clamp(coreDot * 1.05, 0, 1));
            g = Lerp(g, 245.0, Math.Clamp(coreDot * 1.0, 0, 1));
            b = Lerp(b, 255.0, Math.Clamp(coreDot * 1.05, 0, 1));

            double rimLine = Math.Exp(-Math.Pow((rad - 0.94) / 0.055, 2.0));
            r = Lerp(r, 208.0, rimLine * 0.85);
            g = Lerp(g, 136.0, rimLine * 0.75);
            b = Lerp(b, 255.0, rimLine * 0.95);

            return (r, g, b);
        }

        if (state == CapsuleVisualState.Speaking)
        {
            double energy = 0.84 + 0.40 * level;
            double phase = t * 1.9;
            double meshU = u * 0.82 + v * 0.57;
            double meshV = -u * 0.57 + v * 0.82;
            double mesh = 0.91 + 0.09 * (Math.Sin(meshU * 62.0) * Math.Sin(meshV * 62.0));

            double r = 1.0, g = 6.0, b = 12.0;

            double blueCore = Gauss(u, v, 0.05 + 0.06 * Math.Sin(phase), 0.16, 0.44);
            r = Lerp(r, 4.0, blueCore * 0.35);
            g = Lerp(g, 34.0, blueCore * 0.50);
            b = Lerp(b, 102.0, blueCore * 0.62);

            double hollow = SmoothStep(0.38, 0.98, rad);
            double rim = SmoothStep(0.54, 0.99, rad);
            double waveBand1 = Math.Exp(-Math.Pow((v - (0.36 * Math.Sin(u * 2.8 + phase) + 0.46)) / 0.16, 2.0)) * hollow;
            double waveBand2 = Math.Exp(-Math.Pow((v - (-0.34 * Math.Cos(u * 2.6 - phase * 0.85) - 0.48)) / 0.16, 2.0)) * hollow;

            double cyanWeight = Math.Clamp((Gauss(u, v, -0.78, 0.38, 0.44) + Gauss(u, v, 0.82, -0.10, 0.40) + waveBand1 * 0.35) * energy, 0, 1);
            double limeWeight = Math.Clamp((Gauss(u, v, -0.62, -0.64, 0.40) + Gauss(u, v, 0.62, 0.64, 0.42) + waveBand2 * 0.35) * energy, 0, 1);
            double emWeight = Math.Clamp((Gauss(u, v, -0.10, 0.72, 0.38) + Gauss(u, v, 0.16, -0.72, 0.36)) * energy * 0.85, 0, 1);

            double ribbonMask = Math.Clamp((rim * 0.95 + waveBand1 * 0.55 + waveBand2 * 0.50) * mesh, 0, 1);

            r = Lerp(r, 0.0, cyanWeight * ribbonMask * 0.8);
            g = Lerp(g, 206.0, cyanWeight * ribbonMask * 0.92);
            b = Lerp(b, 255.0, cyanWeight * ribbonMask);

            r = Lerp(r, 24.0, emWeight * ribbonMask * 0.6);
            g = Lerp(g, 212.0, emWeight * ribbonMask * 0.88);
            b = Lerp(b, 140.0, emWeight * ribbonMask * 0.78);

            r = Lerp(r, 158.0, limeWeight * ribbonMask * 0.94);
            g = Lerp(g, 255.0, limeWeight * ribbonMask);
            b = Lerp(b, 56.0, limeWeight * ribbonMask * 0.55);

            double rimEdge = Math.Exp(-Math.Pow((rad - 0.94) / 0.052, 2.0)) * energy;
            double rimHue = SmoothStep(-0.2, 0.6, u * v);
            r = Lerp(r, Lerp(16.0, 174.0, rimHue), Math.Clamp(rimEdge * 0.82, 0, 1));
            g = Lerp(g, Lerp(222.0, 255.0, rimHue), Math.Clamp(rimEdge * 0.88, 0, 1));
            b = Lerp(b, Lerp(255.0, 82.0, rimHue), Math.Clamp(rimEdge * 0.82, 0, 1));

            return (r, g, b);
        }

        if (state == CapsuleVisualState.Executing)
        {
            double driftY = t * 0.55;
            double swirlX = u * 1.1 + Math.Sin(v * 3.6 - driftY) * 0.22;
            double swirlY = v * 1.1 - Math.Cos(u * 3.4 + driftY * 0.8) * 0.22;
            double pulse = 0.92 + 0.12 * Math.Sin(t * 2.4);

            double r = Lerp(255.0, 186.0, Math.Pow(rad, 1.4));
            double g = Lerp(152.0, 66.0, Math.Pow(rad, 1.25));
            double b = Lerp(18.0, 4.0, Math.Pow(rad, 1.1));

            double w1 = Math.Sin(swirlX * 5.8 + Math.Cos(swirlY * 4.9 - driftY) * 1.5);
            double w2 = Math.Cos(swirlY * 6.4 - Math.Sin(swirlX * 5.1 + driftY * 0.7) * 1.4);
            double ridge1 = Math.Pow(1.0 - Math.Abs(w1), 3.0);
            double ridge2 = Math.Pow(1.0 - Math.Abs(w2), 3.2);
            double hot = Math.Clamp((ridge1 * 0.58 + ridge2 * 0.54) * pulse, 0, 1);

            double pocket = Math.Clamp(Math.Max(0.0, -w1 * w2) * 0.45, 0, 0.42);
            r = Lerp(r, 148.0, pocket);
            g = Lerp(g, 42.0, pocket);
            b = Lerp(b, 4.0, pocket);

            r = Lerp(r, 255.0, hot);
            g = Lerp(g, 232.0, hot * 0.92);
            b = Lerp(b, 118.0, hot * 0.80);

            double limb = Math.Exp(-Math.Pow((rad - 0.93) / 0.06, 2.0));
            r = Lerp(r, 255.0, limb * 0.88);
            g = Lerp(g, 198.0, limb * 0.72);
            b = Lerp(b, 62.0, limb * 0.45);

            return (r, g, b);
        }

        // Idle (and Error/Paused desaturated base): exact original UI.webp multicolor liquid-wave orb
        double cosP = Math.Cos(phaseRad);
        double sinP = Math.Sin(phaseRad);
        double idU = u * cosP - v * sinP * 0.35;
        double idV = v * cosP + u * sinP * 0.35;

        double wYellow = Gauss(idU, idV, -0.36, -0.46, 0.44);
        double wOrange = Gauss(idU, idV, 0.00, -0.42, 0.48);
        double wPink = Gauss(idU, idV, 0.42, -0.26, 0.44);
        double wMag = Gauss(idU, idV, 0.50, 0.04, 0.40);
        double wTopCya = Gauss(idU, idV, -0.80, -0.58, 0.36);
        double wSum = wYellow + wOrange + wPink + wMag + wTopCya + 1e-4;

        double upR = (238 * wYellow + 235 * wOrange + 240 * wPink + 212 * wMag + 78 * wTopCya) / wSum;
        double upG = (204 * wYellow + 154 * wOrange + 78 * wPink + 32 * wMag + 186 * wTopCya) / wSum;
        double upB = (92 * wYellow + 88 * wOrange + 126 * wPink + 176 * wMag + 192 * wTopCya) / wSum;

        double cBlue = Gauss(idU, idV, -0.46, 0.20, 0.50);
        double cGreen = Gauss(idU, idV, 0.36, 0.20, 0.44);
        double cTeal = Gauss(idU, idV, 0.06, 0.80, 0.54);
        double cCyan = Gauss(idU, idV, 0.78, 0.28, 0.40);
        double cSum = cBlue + cGreen + cTeal + cCyan + 1e-4;

        double loR = (1 * cBlue + 3 * cGreen + 7 * cTeal + 82 * cCyan) / cSum;
        double loG = (92 * cBlue + 186 * cGreen + 134 * cTeal + 185 * cCyan) / cSum;
        double loB = (188 * cBlue + 122 * cGreen + 172 * cTeal + 188 * cCyan) / cSum;

        double dist = v - waveV;
        double lowerMix = SmoothStep(-0.095, 0.095, dist);
        double trough = Math.Exp(-(dist * dist) / (2.0 * 0.11 * 0.11)) * Math.Exp(-((u - 0.02) * (u - 0.02)) / (2.0 * 0.34 * 0.34));

        double rr = Lerp(upR, loR, lowerMix);
        double gg = Lerp(upG, loG, lowerMix);
        double bb = Lerp(upB, loB, lowerMix);

        rr = Lerp(rr, 96.0, trough * 0.74);
        gg = Lerp(gg, 4.0, trough * 0.74);
        bb = Lerp(bb, 153.0, trough * 0.74);

        double idRim = SmoothStep(0.66, 1.0, Math.Min(1.0, rad));
        rr = Lerp(rr, 62.0, idRim * 0.22);
        gg = Lerp(gg, 165.0, idRim * 0.22);
        bb = Lerp(bb, 185.0, idRim * 0.22);

        return (rr, gg, bb);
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

        double v0 = pts[Math.Max(0, seg - 1)].V;
        (double u1, double v1) = pts[seg];
        (double u2, double v2) = pts[seg + 1];
        double v3 = pts[Math.Min(last, seg + 2)].V;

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
                if (dist > outerR + 0.8 || dist < innerR - 0.8) continue;

                double aOuter = SmoothStep(outerR + 0.7, outerR - 0.5, dist);
                double aInner = SmoothStep(innerR - 0.7, innerR + 0.5, dist);
                double alpha = aOuter * aInner;

                double theta = Math.Atan2(dy, dx);
                double band = Math.Clamp(0.50 + 0.36 * Math.Cos(4.0 * theta - 0.15) + 0.14 * Math.Cos(2.0 * theta + 0.85) + 0.08 * Math.Sin(3.0 * theta - 0.40), 0.0, 1.0);
                double radialPos = Math.Clamp((dist - innerR) / Math.Max(1.0, outerR - innerR), 0.0, 1.0);
                double bevel = 1.0 - 0.28 * Math.Abs(radialPos - 0.48) * 2.0;
                double m = Math.Clamp(band * bevel, 0.0, 1.0);

                double r = m < 0.65 ? Lerp(28, 152, m / 0.65) : Lerp(152, 220, (m - 0.65) / 0.35);
                double g = m < 0.65 ? Lerp(26, 140, m / 0.65) : Lerp(140, 212, (m - 0.65) / 0.35);
                double b = m < 0.65 ? Lerp(29, 146, m / 0.65) : Lerp(146, 216, (m - 0.65) / 0.35);

                px[idx] = (byte)Math.Clamp(b * alpha, 0, 255);
                px[idx + 1] = (byte)Math.Clamp(g * alpha, 0, 255);
                px[idx + 2] = (byte)Math.Clamp(r * alpha, 0, 255);
                px[idx + 3] = (byte)Math.Clamp(255.0 * alpha, 0, 255);
            }
        }

        BitmapSource bmp = BitmapSource.Create(RingTexSize, RingTexSize, 96, 96, PixelFormats.Pbgra32, null, px, RingTexSize * 4);
        bmp.Freeze();
        return bmp;
    }

    private static BitmapSource CreateExecutingBronzeRingBitmap()
    {
        byte[] px = new byte[RingTexSize * RingTexSize * 4];
        double half = RingTexSize * 0.5;
        double outerR = half - 0.5;
        double innerR = outerR * (OrbSphereRadius / (OrbRingRadius + 0.8)) - 0.5;

        for (int y = 0; y < RingTexSize; y++)
        {
            double dy = (y + 0.5) - half;
            for (int x = 0; x < RingTexSize; x++)
            {
                double dx = (x + 0.5) - half;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                int idx = (y * RingTexSize + x) * 4;
                if (dist > outerR + 0.8 || dist < innerR - 0.8) continue;

                double aOuter = SmoothStep(outerR + 0.7, outerR - 0.5, dist);
                double aInner = SmoothStep(innerR - 0.7, innerR + 0.5, dist);
                double alpha = aOuter * aInner;

                double theta = Math.Atan2(dy, dx);
                double rp = Math.Clamp((dist - innerR) / Math.Max(1.0, outerR - innerR), 0.0, 1.0);

                double seg4 = Math.Abs(Math.Sin(2.0 * theta));
                double notch = seg4 < 0.14 ? 1.0 : 0.0;
                double tick = Math.Pow(Math.Max(0.0, Math.Cos(12.0 * theta)), 28.0);
                double innerGlow = SmoothStep(0.32, 0.0, rp);
                double outerEdge = SmoothStep(0.78, 0.96, rp) * (1.0 - notch * 0.7);
                double bevel = 0.55 + 0.45 * Math.Cos(4.0 * theta - 0.35);

                double r = Lerp(34, 88, bevel);
                double g = Lerp(16, 40, bevel);
                double b = Lerp(8, 16, bevel);

                double glow = Math.Clamp(innerGlow * 0.95 + tick * 0.55 + outerEdge * 0.45 + notch * rp * 0.6, 0, 1);
                r = Lerp(r, 255, glow);
                g = Lerp(g, 146, glow * 0.92);
                b = Lerp(b, 26, glow * 0.75);

                px[idx] = (byte)Math.Clamp(b * alpha, 0, 255);
                px[idx + 1] = (byte)Math.Clamp(g * alpha, 0, 255);
                px[idx + 2] = (byte)Math.Clamp(r * alpha, 0, 255);
                px[idx + 3] = (byte)Math.Clamp(255.0 * alpha, 0, 255);
            }
        }

        BitmapSource bmp = BitmapSource.Create(RingTexSize, RingTexSize, 96, 96, PixelFormats.Pbgra32, null, px, RingTexSize * 4);
        bmp.Freeze();
        return bmp;
    }

    private static Brush CreateFrostFillBrush()
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(114, 255, 255, 255), 0.00),
                new GradientStop(Color.FromArgb(72, 255, 255, 255), 0.22),
                new GradientStop(Color.FromArgb(56, 255, 255, 255), 0.50),
                new GradientStop(Color.FromArgb(72, 255, 255, 255), 0.78),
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
                new GradientStop(Color.FromArgb(4, 255, 255, 255), 0.48),
                new GradientStop(Color.FromArgb(18, 255, 255, 255), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateFrostNoiseBrush()
    {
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
        var b = new RadialGradientBrush
        {
            Center = new Point(0.76, 0.50),
            GradientOrigin = new Point(0.76, 0.50),
            RadiusX = 0.62,
            RadiusY = 0.75,
            GradientStops =
            [
                new GradientStop(Color.FromArgb(185, 0x44, 0x1E, 0x34), 0.0),
                new GradientStop(Color.FromArgb(0, 0x44, 0x1E, 0x34), 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    private static Brush CreateOrbGlossBrush(byte topAlpha)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0.0),
            EndPoint = new Point(0.5, 1.0),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(topAlpha, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb((byte)(topAlpha * 0.27), 255, 255, 255), 0.55),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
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
