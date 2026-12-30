import { CapsuleMotionEngine, WavePoint } from "./capsuleMotionEngine";

export type BackdropKind = "aurora" | "checker";

export const WINDOW_W = 300.0;
export const WINDOW_H = 120.0;
export const MARGIN_X = 20.0;
export const MARGIN_Y = 24.0;
export const CAPSULE_W = 260.0;
export const CAPSULE_H = 80.0;
export const ORB_CENTER_X = 98.9;
export const ORB_CENTER_Y = 40.2;
export const ORB_RING_RADIUS = 22.55;
export const ORB_SPHERE_RADIUS = 20.7;
const HOUSE_SCALE_REF = 80.0 / 110.0;

const ORB_TEX_SIZE = 128;
const RING_TEX_SIZE = 256;
const SHADOW_ALPHAS = [14 / 255, 10 / 255, 7 / 255, 4 / 255];

/**
 * Exact 1:1 HTML5 2D Canvas renderer matching WPF's CapsuleCanvasElement.cs.
 * Uses pre-computed offscreen chrome bezel, deterministic frost noise tile,
 * and the identical 128x128 analytic liquid-wave orb shader.
 */
export class CapsuleCanvasRenderer {
  private readonly bezelCanvas: HTMLCanvasElement;
  private readonly noiseCanvas: HTMLCanvasElement;
  private readonly orbCanvas: HTMLCanvasElement;
  private readonly orbCtx: CanvasRenderingContext2D;
  private readonly orbImageData: ImageData;
  private readonly denseWaveV = new Float64Array(ORB_TEX_SIZE);
  private lastOrbHash = Number.NaN;

  public omitSimulatedFrostFill = false;

  constructor() {
    this.bezelCanvas = CapsuleCanvasRenderer.createChromeBezelCanvas();
    this.noiseCanvas = CapsuleCanvasRenderer.createFrostNoiseCanvas();
    this.orbCanvas = document.createElement("canvas");
    this.orbCanvas.width = ORB_TEX_SIZE;
    this.orbCanvas.height = ORB_TEX_SIZE;
    const ctx = this.orbCanvas.getContext("2d");
    if (!ctx) throw new Error("2D canvas context unavailable");
    this.orbCtx = ctx;
    this.orbImageData = ctx.createImageData(ORB_TEX_SIZE, ORB_TEX_SIZE);
  }

  public forceOrbRefresh(): void {
    this.lastOrbHash = Number.NaN;
  }

  public render(
    ctx: CanvasRenderingContext2D,
    eng: CapsuleMotionEngine,
    dpr: number,
    backdrop?: BackdropKind | null,
    drawHouseFocusRing = false,
  ): void {
    ctx.save();
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, WINDOW_W, WINDOW_H);

    if (backdrop) {
      CapsuleCanvasRenderer.drawControlledBackdrop(
        ctx,
        backdrop,
        -20,
        -20,
        WINDOW_W + 40,
        WINDOW_H + 40,
      );
    }

    if (eng.showOpacity <= 0.002) {
      ctx.restore();
      return;
    }

    const centerX = MARGIN_X + CAPSULE_W * 0.5;
    const centerY = MARGIN_Y + CAPSULE_H * 0.5;

    ctx.globalAlpha = eng.showOpacity;
    if (Math.abs(eng.shakeOffsetX) > 0.01 || Math.abs(eng.showOffsetY) > 0.01) {
      ctx.translate(eng.shakeOffsetX, eng.showOffsetY);
    }
    if (Math.abs(eng.showScale - 1.0) > 0.001) {
      ctx.translate(centerX, centerY);
      ctx.scale(eng.showScale, eng.showScale);
      ctx.translate(-centerX, -centerY);
    }

    const m = clamp(eng.collapseMorph, 0.0, 1.0);
    const contentAlpha = clamp(1.0 - m * 1.45, 0.0, 1.0);

    const capX = MARGIN_X + lerp(0.0, ORB_CENTER_X - 28.0, m);
    const capY = MARGIN_Y + lerp(0.0, ORB_CENTER_Y - 28.0, m);
    const capW = lerp(CAPSULE_W, 56.0, m);
    const capH = lerp(CAPSULE_H, 56.0, m);
    const capR = capH * 0.5;

    // 1. Multi-layer soft ambient shadow (no CSS/Canvas shadowBlur)
    for (let s = 0; s < SHADOW_ALPHAS.length; s++) {
      const pad = (s + 1) * 1.75;
      const yOff = (s + 1) * 0.85;
      ctx.fillStyle = `rgba(8, 8, 20, ${SHADOW_ALPHAS[s]})`;
      roundRectPath(
        ctx,
        capX - pad,
        capY - pad * 0.55 + yOff,
        capW + pad * 2.0,
        capH + pad * 1.55,
        capR + pad,
      );
      ctx.fill();
    }

    // 2. Frosted outer capsule surface + hairline border
    if (!this.omitSimulatedFrostFill) {
      ctx.save();
      roundRectPath(ctx, capX, capY, capW, capH, capR);
      ctx.clip();

      const frostFill = ctx.createLinearGradient(capX, capY + capH * 0.5, capX + capW, capY + capH * 0.5);
      frostFill.addColorStop(0.0, "rgba(255, 255, 255, 0.447)");
      frostFill.addColorStop(0.22, "rgba(255, 255, 255, 0.282)");
      frostFill.addColorStop(0.5, "rgba(255, 255, 255, 0.220)");
      frostFill.addColorStop(0.78, "rgba(255, 255, 255, 0.282)");
      frostFill.addColorStop(1.0, "rgba(255, 255, 255, 0.447)");
      ctx.fillStyle = frostFill;
      ctx.fillRect(capX, capY, capW, capH);

      const frostSheen = ctx.createLinearGradient(capX, capY, capX, capY + capH);
      frostSheen.addColorStop(0.0, "rgba(255, 255, 255, 0.118)");
      frostSheen.addColorStop(0.48, "rgba(255, 255, 255, 0.016)");
      frostSheen.addColorStop(1.0, "rgba(255, 255, 255, 0.071)");
      ctx.fillStyle = frostSheen;
      ctx.fillRect(capX, capY, capW, capH);

      const pattern = ctx.createPattern(this.noiseCanvas, "repeat");
      if (pattern) {
        ctx.fillStyle = pattern;
        ctx.fillRect(capX, capY, capW, capH);
      }
      ctx.restore();
    }

    const bx = capX + 0.5;
    const by = capY + 0.5;
    const bw = Math.max(1, capW - 1.0);
    const bh = Math.max(1, capH - 1.0);
    const br = Math.max(0.5, capR - 0.5);

    const borderGrad = ctx.createLinearGradient(bx, by + bh * 0.2, bx + bw, by + bh * 0.8);
    borderGrad.addColorStop(0.0, "rgba(255, 255, 255, 0.714)");
    borderGrad.addColorStop(0.5, "rgba(255, 255, 255, 0.518)");
    borderGrad.addColorStop(1.0, "rgba(255, 255, 255, 0.690)");
    ctx.strokeStyle = borderGrad;
    ctx.lineWidth = 1.0;
    roundRectPath(ctx, bx, by, bw, bh, br);
    ctx.stroke();

    if (eng.wakeSweepProgress >= 0.0 && eng.wakeSweepProgress <= 1.0) {
      const sweepX = capX + capW * eng.wakeSweepProgress;
      const sweepAlpha = Math.sin(Math.PI * eng.wakeSweepProgress) * 0.85;
      const sweepGrad = ctx.createRadialGradient(sweepX, capY, 1, sweepX, capY, capW * 0.22);
      sweepGrad.addColorStop(0.0, `rgba(255, 255, 255, ${sweepAlpha})`);
      sweepGrad.addColorStop(1.0, "rgba(255, 255, 255, 0)");
      ctx.strokeStyle = sweepGrad;
      ctx.lineWidth = 1.5;
      roundRectPath(ctx, bx, by, bw, bh, br);
      ctx.stroke();
    }

    // 3. Dark plum core
    const coreX = MARGIN_X + lerp(69.5, ORB_CENTER_X - 25.0, m);
    const coreY = MARGIN_Y + lerp(10.2, ORB_CENTER_Y - 25.0, m);
    const coreW = lerp(121.0, 50.0, m);
    const coreH = lerp(59.8, 50.0, m);
    const coreR = coreH * 0.5;

    ctx.save();
    roundRectPath(ctx, coreX, coreY, coreW, coreH, coreR);
    ctx.clip();

    const coreBase = ctx.createLinearGradient(
      coreX + coreW * 0.25,
      coreY,
      coreX + coreW * 0.5,
      coreY + coreH,
    );
    coreBase.addColorStop(0.0, "#2d1320");
    coreBase.addColorStop(0.48, "#3b1627");
    coreBase.addColorStop(1.0, "#28131f");
    ctx.fillStyle = coreBase;
    ctx.fillRect(coreX, coreY, coreW, coreH);

    const coreRight = ctx.createRadialGradient(
      coreX + coreW * 0.76,
      coreY + coreH * 0.5,
      1,
      coreX + coreW * 0.76,
      coreY + coreH * 0.5,
      coreW * 0.62,
    );
    coreRight.addColorStop(0.0, "rgba(68, 30, 52, 0.725)");
    coreRight.addColorStop(1.0, "rgba(68, 30, 52, 0)");
    ctx.fillStyle = coreRight;
    ctx.fillRect(coreX, coreY, coreW, coreH);

    const orbWinX = MARGIN_X + ORB_CENTER_X;
    const orbWinY = MARGIN_Y + ORB_CENTER_Y;

    if (eng.glowKind !== 0 && eng.glowOpacity > 0.005) {
      const rgb =
        eng.glowKind === 1
          ? "38, 198, 248"
          : eng.glowKind === 2
            ? "232, 74, 166"
            : "226, 195, 106";
      const ga = clamp((eng.glowOpacity * 135.0) / 255.0, 0, 0.86);
      const glow = ctx.createRadialGradient(orbWinX, orbWinY, 13, orbWinX, orbWinY, 40.7);
      glow.addColorStop(0.0, `rgba(${rgb}, ${ga})`);
      glow.addColorStop(1.0, `rgba(${rgb}, 0)`);
      ctx.fillStyle = glow;
      ctx.beginPath();
      ctx.ellipse(orbWinX, orbWinY, 40.7, 36.4, 0, 0, Math.PI * 2);
      ctx.fill();
    }

    for (const rip of eng.ripples) {
      const p = clamp(rip.ageSec / 0.6, 0.0, 1.0);
      const travel = rip.inward ? 16.0 * (1.0 - p) : 16.0 * p;
      const rad = ORB_RING_RADIUS + travel;
      const alpha = clamp((1.0 - p) * 0.35, 0, 1);
      ctx.strokeStyle = rip.inward
        ? `rgba(86, 212, 248, ${alpha})`
        : `rgba(236, 105, 185, ${alpha})`;
      ctx.lineWidth = 1.2;
      ctx.beginPath();
      ctx.arc(orbWinX, orbWinY, rad, 0, Math.PI * 2);
      ctx.stroke();
    }

    // 7 round-capped waveform bars (crisp 2.0 px width at compact scale)
    if (contentAlpha > 0.01) {
      ctx.save();
      ctx.globalAlpha *= contentAlpha;
      ctx.fillStyle = "#f7f7f9";
      for (let i = 0; i < 7; i++) {
        const barH = clamp(eng.barHeights[i], 2.2, 37.8);
        const barX = MARGIN_X + CapsuleMotionEngine.BAR_CENTERS_X[i] - 1.0;
        const barY = MARGIN_Y + 40.15 - barH * 0.5;
        roundRectPath(ctx, barX, barY, 2.0, barH, 1.0);
        ctx.fill();
      }
      ctx.restore();
    }

    ctx.restore(); // End dark core clip

    ctx.strokeStyle = "rgba(0, 0, 0, 0.255)";
    ctx.lineWidth = 1.0;
    roundRectPath(ctx, coreX, coreY, coreW, coreH, coreR);
    ctx.stroke();

    // 4. Orb Chrome Ring + Living Liquid-Wave Sphere
    this.updateOrbBitmapIfNeeded(eng);

    ctx.save();
    if (Math.abs(eng.orbScale - 1.0) > 0.001) {
      ctx.translate(orbWinX, orbWinY);
      ctx.scale(eng.orbScale, eng.orbScale);
      ctx.translate(-orbWinX, -orbWinY);
    }

    ctx.drawImage(
      this.bezelCanvas,
      orbWinX - ORB_RING_RADIUS,
      orbWinY - ORB_RING_RADIUS,
      ORB_RING_RADIUS * 2.0,
      ORB_RING_RADIUS * 2.0,
    );

    if (eng.ringHighlightOpacity > 0.01) {
      const angle = eng.ringHighlightTurns * 2.0 * Math.PI;
      const hx = orbWinX + Math.cos(angle) * (ORB_RING_RADIUS - 0.95);
      const hy = orbWinY + Math.sin(angle) * (ORB_RING_RADIUS - 0.95);
      const ha = clamp(eng.ringHighlightOpacity * 0.88, 0, 1);

      ctx.save();
      ctx.beginPath();
      ctx.arc(orbWinX, orbWinY, ORB_RING_RADIUS, 0, Math.PI * 2);
      ctx.arc(orbWinX, orbWinY, ORB_SPHERE_RADIUS, 0, Math.PI * 2, true);
      ctx.clip("evenodd");

      const hi = ctx.createRadialGradient(hx, hy, 0.4, hx, hy, 8.0);
      hi.addColorStop(0.0, `rgba(255, 250, 255, ${ha})`);
      hi.addColorStop(1.0, "rgba(255, 250, 255, 0)");
      ctx.fillStyle = hi;
      ctx.beginPath();
      ctx.arc(hx, hy, 8.0, 0, Math.PI * 2);
      ctx.fill();
      ctx.restore();
    }

    if (eng.glowKind === 3) {
      ctx.strokeStyle = "rgba(226, 195, 106, 0.686)";
      ctx.lineWidth = 1.4;
      ctx.beginPath();
      ctx.arc(orbWinX, orbWinY, ORB_RING_RADIUS + 0.6, 0, Math.PI * 2);
      ctx.stroke();
    }

    // Sphere clip + fixed upper glass gloss ellipse
    ctx.save();
    ctx.beginPath();
    ctx.arc(orbWinX, orbWinY, ORB_SPHERE_RADIUS, 0, Math.PI * 2);
    ctx.clip();
    ctx.drawImage(
      this.orbCanvas,
      orbWinX - ORB_SPHERE_RADIUS,
      orbWinY - ORB_SPHERE_RADIUS,
      ORB_SPHERE_RADIUS * 2.0,
      ORB_SPHERE_RADIUS * 2.0,
    );

    const glossTop = orbWinY - 9.9 - 7.7;
    const glossBot = orbWinY - 9.9 + 7.7;
    const glossGrad = ctx.createLinearGradient(orbWinX, glossTop, orbWinX, glossBot);
    glossGrad.addColorStop(0.0, "rgba(255, 255, 255, 0.220)");
    glossGrad.addColorStop(0.55, "rgba(255, 255, 255, 0.059)");
    glossGrad.addColorStop(1.0, "rgba(255, 255, 255, 0)");
    ctx.fillStyle = glossGrad;
    ctx.beginPath();
    ctx.ellipse(orbWinX, orbWinY - 9.9, 14.25, 7.7, 0, 0, Math.PI * 2);
    ctx.fill();
    ctx.restore();

    ctx.strokeStyle = "rgba(8, 18, 32, 0.216)";
    ctx.lineWidth = 1.0;
    ctx.beginPath();
    ctx.arc(orbWinX, orbWinY, ORB_SPHERE_RADIUS, 0, Math.PI * 2);
    ctx.stroke();

    ctx.restore(); // End orb scale

    // 5. Left House Icon & Right Switches
    if (contentAlpha > 0.01) {
      ctx.save();
      ctx.globalAlpha *= contentAlpha;
      CapsuleCanvasRenderer.drawHouseIcon(ctx, eng.houseScale);
      CapsuleCanvasRenderer.drawUpperMicSwitch(ctx, eng.micKnobPos, eng.micSwitchOn, eng.micPressScale);
      CapsuleCanvasRenderer.drawLowerGamingSwitch(
        ctx,
        eng.gamingKnobPos,
        eng.gamingSwitchOn,
        eng.gamingPressScale,
      );
      ctx.restore();
    }

    // 6. Secondary controls bar (hover/focus only)
    if (eng.secondaryReveal > 0.01) {
      CapsuleCanvasRenderer.drawSecondaryControls(ctx, eng.secondaryReveal, eng.isCollapsed);
    }

    if (drawHouseFocusRing) {
      ctx.strokeStyle = "#7dd3fc";
      ctx.lineWidth = 2.0;
      roundRectPath(ctx, 37.0, 45.0, 40.0, 40.0, 10.0);
      ctx.stroke();
    }

    ctx.restore();
  }

  public exportCroppedPngBytes(
    eng: CapsuleMotionEngine,
    dpr: number,
    backdrop: BackdropKind,
    exactCapsuleOnly = false,
    drawHouseFocusRing = false,
  ): Promise<Uint8Array> {
    const fullCanvas = document.createElement("canvas");
    fullCanvas.width = Math.round(WINDOW_W * dpr);
    fullCanvas.height = Math.round(WINDOW_H * dpr);
    const fCtx = fullCanvas.getContext("2d")!;
    this.render(fCtx, eng, dpr, backdrop, drawHouseFocusRing);

    const cropX = exactCapsuleOnly ? MARGIN_X : 0.0;
    const cropY = exactCapsuleOnly ? MARGIN_Y : 0.0;
    const cropW = exactCapsuleOnly ? CAPSULE_W : WINDOW_W;
    const cropH = exactCapsuleOnly ? CAPSULE_H : WINDOW_H;

    const outCanvas = document.createElement("canvas");
    outCanvas.width = Math.round(cropW * dpr);
    outCanvas.height = Math.round(cropH * dpr);
    const oCtx = outCanvas.getContext("2d")!;
    oCtx.drawImage(
      fullCanvas,
      Math.round(cropX * dpr),
      Math.round(cropY * dpr),
      outCanvas.width,
      outCanvas.height,
      0,
      0,
      outCanvas.width,
      outCanvas.height,
    );

    return new Promise<Uint8Array>((resolve, reject) => {
      outCanvas.toBlob(async (blob) => {
        if (!blob) {
          reject(new Error("Canvas toBlob returned null"));
          return;
        }
        const buf = await blob.arrayBuffer();
        resolve(new Uint8Array(buf));
      }, "image/png");
    });
  }

  private static drawHouseIcon(ctx: CanvasRenderingContext2D, scale: number): void {
    const cx = MARGIN_X + 37.05;
    const cy = MARGIN_Y + 40.98;
    const hx = (refX: number) => cx + (refX - 51.3) * HOUSE_SCALE_REF;
    const hy = (refY: number) => cy + (refY - 56.35) * HOUSE_SCALE_REF;

    ctx.save();
    if (Math.abs(scale - 1.0) > 0.001) {
      ctx.translate(cx, cy);
      ctx.scale(scale, scale);
      ctx.translate(-cx, -cy);
    }

    ctx.beginPath();
    ctx.moveTo(hx(46.8), hy(39.3));
    ctx.bezierCurveTo(hx(49.6), hy(37.0), hx(53.0), hy(37.0), hx(55.8), hy(39.3));
    ctx.lineTo(hx(68.4), hy(49.4));
    ctx.bezierCurveTo(hx(70.3), hy(50.9), hx(71.0), hy(52.6), hx(71.0), hy(55.0));
    ctx.lineTo(hx(71.0), hy(68.1));
    ctx.bezierCurveTo(hx(71.0), hy(72.1), hx(67.9), hy(75.1), hx(64.0), hy(75.1));
    ctx.lineTo(hx(38.6), hy(75.1));
    ctx.bezierCurveTo(hx(34.7), hy(75.1), hx(31.6), hy(72.1), hx(31.6), hy(68.1));
    ctx.lineTo(hx(31.6), hy(55.0));
    ctx.bezierCurveTo(hx(31.6), hy(52.6), hx(32.3), hy(50.9), hx(34.2), hy(49.4));
    ctx.closePath();

    // Horizontal cut-out pill slot scaled isotropically via evenodd rule
    appendRoundRectSubpath(
      ctx,
      hx(40.8),
      hy(60.8),
      20.8 * HOUSE_SCALE_REF,
      6.9 * HOUSE_SCALE_REF,
      3.45 * HOUSE_SCALE_REF,
    );
    ctx.fillStyle = "#f7f7f9";
    ctx.fill("evenodd");
    ctx.restore();
  }

  private static drawUpperMicSwitch(
    ctx: CanvasRenderingContext2D,
    knobPos: number,
    isOn: boolean,
    pressScale: number,
  ): void {
    const sx = MARGIN_X + 208.2;
    const sy = MARGIN_Y + 26.1;
    const sw = 26.6;
    const sh = 12.3;
    const cx = sx + sw * 0.5;
    const cy = sy + sh * 0.5;

    ctx.save();
    if (Math.abs(pressScale - 1.0) > 0.001) {
      ctx.translate(cx, cy);
      ctx.scale(pressScale, pressScale);
      ctx.translate(-cx, -cy);
    }

    const strokeX = sx + 0.625;
    const strokeY = sy + 0.625;
    const strokeW = sw - 1.25;
    const strokeH = sh - 1.25;
    ctx.strokeStyle = isOn ? "#f7f7f9" : "rgba(247, 247, 249, 0.62)";
    ctx.lineWidth = 1.25;
    roundRectPath(ctx, strokeX, strokeY, strokeW, strokeH, strokeH * 0.5);
    ctx.stroke();

    const kx = MARGIN_X + lerp(214.35, 228.65, knobPos);
    const ky = MARGIN_Y + 32.25;
    ctx.fillStyle = isOn ? "#f7f7f9" : "rgba(247, 247, 249, 0.65)";
    ctx.beginPath();
    ctx.arc(kx, ky, 3.75, 0, Math.PI * 2);
    ctx.fill();

    ctx.restore();
  }

  private static drawLowerGamingSwitch(
    ctx: CanvasRenderingContext2D,
    knobPos: number,
    isOn: boolean,
    pressScale: number,
  ): void {
    const sx = MARGIN_X + 208.5;
    const sy = MARGIN_Y + 42.3;
    const sw = 26.0;
    const sh = 11.7;
    const cx = sx + sw * 0.5;
    const cy = sy + sh * 0.5;

    ctx.save();
    if (Math.abs(pressScale - 1.0) > 0.001) {
      ctx.translate(cx, cy);
      ctx.scale(pressScale, pressScale);
      ctx.translate(-cx, -cy);
    }

    if (isOn) {
      ctx.strokeStyle = "rgba(56, 189, 248, 0.47)";
      ctx.lineWidth = 1.3;
      roundRectPath(ctx, sx - 0.8, sy - 0.8, sw + 1.6, sh + 1.6, 6.7);
      ctx.stroke();
    }

    const kx = MARGIN_X + lerp(214.4, 228.6, knobPos);
    const ky = MARGIN_Y + 48.15;
    ctx.beginPath();
    appendRoundRectSubpath(ctx, sx, sy, sw, sh, sh * 0.5);
    ctx.moveTo(kx + 3.65, ky);
    ctx.arc(kx, ky, 3.65, 0, Math.PI * 2, true);
    ctx.fillStyle = "#f7f7f9";
    ctx.fill("evenodd");

    ctx.restore();
  }

  private static drawSecondaryControls(
    ctx: CanvasRenderingContext2D,
    reveal: number,
    isCollapsed: boolean,
  ): void {
    const barW = 66.0;
    const barH = 18.0;
    const bx = MARGIN_X + (isCollapsed ? ORB_CENTER_X - barW * 0.5 : 176.0);
    const by = 3.0 + (1.0 - reveal) * 3.0;

    ctx.save();
    ctx.globalAlpha *= clamp(reveal, 0.0, 1.0);
    ctx.fillStyle = "rgba(36, 18, 29, 0.82)";
    ctx.strokeStyle = "rgba(255, 255, 255, 0.451)";
    ctx.lineWidth = 1.0;
    roundRectPath(ctx, bx, by, barW, barH, 9.0);
    ctx.fill();
    ctx.stroke();

    ctx.strokeStyle = "rgba(247, 247, 249, 0.92)";
    ctx.fillStyle = "#f7f7f9";
    ctx.lineWidth = 1.25;
    ctx.lineCap = "round";
    ctx.lineJoin = "round";

    const cy = by + 9.0;
    const c1x = bx + 11.0;
    ctx.beginPath();
    ctx.arc(c1x, cy, 3.2, 0, Math.PI * 2);
    ctx.stroke();
    ctx.beginPath();
    ctx.arc(c1x, cy, 1.1, 0, Math.PI * 2);
    ctx.fill();

    const c2x = bx + 33.0;
    ctx.beginPath();
    if (isCollapsed) {
      ctx.moveTo(c2x - 2.9, cy + 1.6);
      ctx.lineTo(c2x, cy - 1.6);
      ctx.lineTo(c2x + 2.9, cy + 1.6);
    } else {
      ctx.moveTo(c2x - 2.9, cy - 1.6);
      ctx.lineTo(c2x, cy + 1.6);
      ctx.lineTo(c2x + 2.9, cy - 1.6);
    }
    ctx.stroke();

    const c3x = bx + 55.0;
    ctx.beginPath();
    ctx.moveTo(c3x - 2.6, cy - 2.6);
    ctx.lineTo(c3x + 2.6, cy + 2.6);
    ctx.moveTo(c3x + 2.6, cy - 2.6);
    ctx.lineTo(c3x - 2.6, cy + 2.6);
    ctx.stroke();

    ctx.restore();
  }

  private updateOrbBitmapIfNeeded(eng: CapsuleMotionEngine): void {
    let hash = eng.orbColorPhaseTurns * 97.0 + eng.desaturation * 31.0;
    for (let k = 0; k < eng.wavePoints.length; k++) {
      hash = hash * 1.7 + eng.wavePoints[k].v * (k + 1);
    }
    if (Math.abs(hash - this.lastOrbHash) < 1e-7) return;
    this.lastOrbHash = hash;

    for (let x = 0; x < ORB_TEX_SIZE; x++) {
      const u = ((x + 0.5) / ORB_TEX_SIZE) * 2.0 - 1.0;
      this.denseWaveV[x] = sampleCatmullRomWave(eng.wavePoints, u);
    }

    const phaseRad = eng.orbColorPhaseTurns * 2.0 * Math.PI;
    const cosP = Math.cos(phaseRad);
    const sinP = Math.sin(phaseRad);
    const desat = eng.desaturation;
    const data = this.orbImageData.data;

    let idx = 0;
    for (let y = 0; y < ORB_TEX_SIZE; y++) {
      const v = ((y + 0.5) / ORB_TEX_SIZE) * 2.0 - 1.0;
      for (let x = 0; x < ORB_TEX_SIZE; x++) {
        const u = ((x + 0.5) / ORB_TEX_SIZE) * 2.0 - 1.0;
        const r2 = u * u + v * v;
        if (r2 > 1.04) {
          data[idx] = 0;
          data[idx + 1] = 0;
          data[idx + 2] = 0;
          data[idx + 3] = 0;
          idx += 4;
          continue;
        }

        const ru = u * cosP - v * sinP * 0.35;
        const rv = v * cosP + u * sinP * 0.35;

        const wYellow = gauss(ru, rv, -0.36, -0.46, 0.44);
        const wOrange = gauss(ru, rv, 0.0, -0.42, 0.48);
        const wPink = gauss(ru, rv, 0.42, -0.26, 0.44);
        const wMag = gauss(ru, rv, 0.5, 0.04, 0.4);
        const wTopCya = gauss(ru, rv, -0.8, -0.58, 0.36);
        const wSum = wYellow + wOrange + wPink + wMag + wTopCya + 1e-4;

        const upR =
          (238 * wYellow + 235 * wOrange + 240 * wPink + 212 * wMag + 78 * wTopCya) / wSum;
        const upG =
          (204 * wYellow + 154 * wOrange + 78 * wPink + 32 * wMag + 186 * wTopCya) / wSum;
        const upB =
          (92 * wYellow + 88 * wOrange + 126 * wPink + 176 * wMag + 192 * wTopCya) / wSum;

        const cBlue = gauss(ru, rv, -0.46, 0.2, 0.5);
        const cGreen = gauss(ru, rv, 0.36, 0.2, 0.44);
        const cTeal = gauss(ru, rv, 0.06, 0.8, 0.54);
        const cCyan = gauss(ru, rv, 0.78, 0.28, 0.4);
        const cSum = cBlue + cGreen + cTeal + cCyan + 1e-4;

        const loR = (1 * cBlue + 3 * cGreen + 7 * cTeal + 82 * cCyan) / cSum;
        const loG = (92 * cBlue + 186 * cGreen + 134 * cTeal + 185 * cCyan) / cSum;
        const loB = (188 * cBlue + 122 * cGreen + 172 * cTeal + 188 * cCyan) / cSum;

        const waveV = this.denseWaveV[x];
        const dist = v - waveV;
        const lowerMix = smoothStep(-0.095, 0.095, dist);
        const trough =
          Math.exp(-(dist * dist) / (2.0 * 0.11 * 0.11)) *
          Math.exp(-((u - 0.02) * (u - 0.02)) / (2.0 * 0.34 * 0.34));

        let r = lerp(upR, loR, lowerMix);
        let g = lerp(upG, loG, lowerMix);
        let b = lerp(upB, loB, lowerMix);

        r = lerp(r, 96.0, trough * 0.74);
        g = lerp(g, 4.0, trough * 0.74);
        b = lerp(b, 153.0, trough * 0.74);

        const rim = smoothStep(0.66, 1.0, Math.sqrt(Math.min(1.0, r2)));
        r = lerp(r, 62.0, rim * 0.22);
        g = lerp(g, 165.0, rim * 0.22);
        b = lerp(b, 185.0, rim * 0.22);

        if (desat > 0.001) {
          const lum = 0.299 * r + 0.587 * g + 0.114 * b;
          r = lerp(r, lum, desat);
          g = lerp(g, lum, desat);
          b = lerp(b, lum, desat);
        }

        data[idx] = clamp(r, 0, 255);
        data[idx + 1] = clamp(g, 0, 255);
        data[idx + 2] = clamp(b, 0, 255);
        data[idx + 3] = 255;
        idx += 4;
      }
    }

    this.orbCtx.putImageData(this.orbImageData, 0, 0);
  }

  private static createChromeBezelCanvas(): HTMLCanvasElement {
    const c = document.createElement("canvas");
    c.width = RING_TEX_SIZE;
    c.height = RING_TEX_SIZE;
    const ctx = c.getContext("2d")!;
    const img = ctx.createImageData(RING_TEX_SIZE, RING_TEX_SIZE);
    const data = img.data;

    const half = RING_TEX_SIZE * 0.5;
    const outerR = half - 0.5;
    const innerR = outerR * (ORB_SPHERE_RADIUS / ORB_RING_RADIUS) - 0.4;

    for (let y = 0; y < RING_TEX_SIZE; y++) {
      const dy = y + 0.5 - half;
      for (let x = 0; x < RING_TEX_SIZE; x++) {
        const dx = x + 0.5 - half;
        const dist = Math.sqrt(dx * dx + dy * dy);
        if (dist > outerR + 0.8 || dist < innerR - 0.8) continue;

        const aOuter = smoothStep(outerR + 0.7, outerR - 0.5, dist);
        const aInner = smoothStep(innerR - 0.7, innerR + 0.5, dist);
        const alpha = aOuter * aInner;

        const theta = Math.atan2(dy, dx);
        let band =
          0.5 +
          0.36 * Math.cos(4.0 * theta - 0.15) +
          0.14 * Math.cos(2.0 * theta + 0.85) +
          0.08 * Math.sin(3.0 * theta - 0.4);
        band = clamp(band, 0.0, 1.0);

        const radialPos = clamp((dist - innerR) / Math.max(1.0, outerR - innerR), 0.0, 1.0);
        const bevel = 1.0 - 0.28 * Math.abs(radialPos - 0.48) * 2.0;
        const m = clamp(band * bevel, 0.0, 1.0);

        const r = m < 0.65 ? lerp(28, 152, m / 0.65) : lerp(152, 220, (m - 0.65) / 0.35);
        const g = m < 0.65 ? lerp(26, 140, m / 0.65) : lerp(140, 212, (m - 0.65) / 0.35);
        const b = m < 0.65 ? lerp(29, 146, m / 0.65) : lerp(146, 216, (m - 0.65) / 0.35);

        const idx = (y * RING_TEX_SIZE + x) * 4;
        data[idx] = clamp(r, 0, 255);
        data[idx + 1] = clamp(g, 0, 255);
        data[idx + 2] = clamp(b, 0, 255);
        data[idx + 3] = clamp(255.0 * alpha, 0, 255);
      }
    }

    ctx.putImageData(img, 0, 0);
    return c;
  }

  private static createFrostNoiseCanvas(): HTMLCanvasElement {
    const sz = 64;
    const c = document.createElement("canvas");
    c.width = sz;
    c.height = sz;
    const ctx = c.getContext("2d")!;
    const img = ctx.createImageData(sz, sz);
    const data = img.data;
    let state = 0x06b17c05 >>> 0;

    for (let i = 0; i < sz * sz; i++) {
      state = (state ^ (state << 13)) >>> 0;
      state = (state ^ (state >>> 17)) >>> 0;
      state = (state ^ (state << 5)) >>> 0;
      const a = 3 + (state % 6);
      const v = (state & 0x100) !== 0 ? 255 : 210;
      data[i * 4] = v;
      data[i * 4 + 1] = v;
      data[i * 4 + 2] = v;
      data[i * 4 + 3] = a;
    }
    ctx.putImageData(img, 0, 0);
    return c;
  }

  public static drawControlledBackdrop(
    ctx: CanvasRenderingContext2D,
    kind: BackdropKind,
    x: number,
    y: number,
    w: number,
    h: number,
  ): void {
    ctx.save();
    ctx.beginPath();
    ctx.rect(x, y, w, h);
    ctx.clip();

    if (kind === "aurora") {
      const base = ctx.createLinearGradient(x, y + h * 0.55, x + w, y + h * 0.55);
      base.addColorStop(0.0, "#143da2");
      base.addColorStop(1.0, "#881652");
      ctx.fillStyle = base;
      ctx.fillRect(x, y, w, h);

      const topTeal = ctx.createRadialGradient(
        x + w * 0.45,
        y + h * 0.08,
        1,
        x + w * 0.45,
        y + h * 0.08,
        w * 0.55,
      );
      topTeal.addColorStop(0.0, "rgba(27, 134, 166, 0.88)");
      topTeal.addColorStop(1.0, "rgba(27, 134, 166, 0)");
      ctx.fillStyle = topTeal;
      ctx.fillRect(x, y, w, h);

      const coral = ctx.createRadialGradient(
        x + w * 0.48,
        y + h * 0.44,
        1,
        x + w * 0.48,
        y + h * 0.44,
        w * 0.34,
      );
      coral.addColorStop(0.0, "rgba(196, 53, 92, 0.84)");
      coral.addColorStop(1.0, "rgba(196, 53, 92, 0)");
      ctx.fillStyle = coral;
      ctx.fillRect(x, y, w, h);
    } else {
      const halfW = w * 0.5;
      ctx.fillStyle = "#0f172a";
      ctx.fillRect(x, y, halfW, h);
      ctx.fillStyle = "#9d174d";
      ctx.fillRect(x + halfW, y, halfW, h);

      const cell = 22.0;
      const cols = Math.ceil(w / cell);
      const rows = Math.ceil(h / cell);
      for (let r = 0; r < rows; r++) {
        for (let c = 0; c < cols; c++) {
          if ((r + c) % 2 === 0) {
            ctx.fillStyle =
              c * cell < halfW ? "rgba(6, 182, 212, 0.745)" : "rgba(245, 158, 11, 0.824)";
            ctx.fillRect(x + c * cell, y + r * cell, cell, cell);
          }
        }
      }

      ctx.strokeStyle = "#f8fafc";
      ctx.lineWidth = 2.2;
      for (let sx = -h; sx < w + h; sx += 44.0) {
        ctx.beginPath();
        ctx.moveTo(x + sx, y);
        ctx.lineTo(x + sx + h, y + h);
        ctx.stroke();
      }
    }

    ctx.restore();
  }
}

function roundRectPath(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  r: number,
): void {
  ctx.beginPath();
  appendRoundRectSubpath(ctx, x, y, w, h, r);
}

function appendRoundRectSubpath(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  r: number,
): void {
  const rad = Math.min(r, w * 0.5, h * 0.5);
  ctx.moveTo(x + rad, y);
  ctx.lineTo(x + w - rad, y);
  ctx.arcTo(x + w, y, x + w, y + rad, rad);
  ctx.lineTo(x + w, y + h - rad);
  ctx.arcTo(x + w, y + h, x + w - rad, y + h, rad);
  ctx.lineTo(x + rad, y + h);
  ctx.arcTo(x, y + h, x, y + h - rad, rad);
  ctx.lineTo(x, y + rad);
  ctx.arcTo(x, y, x + rad, y, rad);
  ctx.closePath();
}

function sampleCatmullRomWave(pts: readonly WavePoint[], u: number): number {
  if (u <= pts[0].u) return pts[0].v;
  const last = pts.length - 1;
  if (u >= pts[last].u) return pts[last].v;

  let seg = 0;
  for (let i = 0; i < last; i++) {
    if (u >= pts[i].u && u <= pts[i + 1].u) {
      seg = i;
      break;
    }
  }

  const v0 = pts[Math.max(0, seg - 1)].v;
  const p1 = pts[seg];
  const p2 = pts[seg + 1];
  const v3 = pts[Math.min(last, seg + 2)].v;

  const span = Math.max(1e-5, p2.u - p1.u);
  const t = (u - p1.u) / span;
  const t2 = t * t;
  const t3 = t2 * t;

  return (
    0.5 *
    (2.0 * p1.v +
      (-v0 + p2.v) * t +
      (2.0 * v0 - 5.0 * p1.v + 4.0 * p2.v - v3) * t2 +
      (-v0 + 3.0 * p1.v - 3.0 * p2.v + v3) * t3)
  );
}

function gauss(u: number, v: number, cu: number, cv: number, sigma: number): number {
  const du = u - cu;
  const dv = v - cv;
  return Math.exp(-(du * du + dv * dv) / (2.0 * sigma * sigma));
}

function clamp(v: number, lo: number, hi: number): number {
  return Math.max(lo, Math.min(hi, v));
}

function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t;
}

function smoothStep(edge0: number, edge1: number, x: number): number {
  const t = clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
  return t * t * (3.0 - 2.0 * t);
}
