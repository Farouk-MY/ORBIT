import {
  IVoiceSignal,
  SmoothedVoiceState,
  VoiceTrackKind,
  ZERO_VOICE_SAMPLE,
} from "./voiceSignal";

export type CapsuleVisualState =
  | "Idle"
  | "Listening"
  | "Thinking"
  | "Speaking"
  | "Executing"
  | "Guardian"
  | "Error"
  | "Paused";

export interface RippleRingState {
  ageSec: number;
  inward: boolean;
}

export interface WavePoint {
  u: number;
  v: number;
}

/**
 * Exact 1:1 TypeScript counterpart of CapsuleMotionEngine.cs.
 * Shares every constant, formula, cubic-Bezier curve, and power-gating threshold.
 */
export class CapsuleMotionEngine {
  public static readonly REST_BAR_HEIGHTS: readonly number[] = [
    3.3, 8.1, 16.1, 22.4, 9.0, 18.0, 9.0,
  ];
  public static readonly BAR_CENTERS_X: readonly number[] = [
    113.7, 118.6, 123.6, 128.6, 133.5, 138.5, 143.3,
  ];
  public static readonly REST_WAVE_ANCHORS: readonly WavePoint[] = [
    { u: -0.96, v: -0.08 },
    { u: -0.58, v: -0.26 },
    { u: -0.30, v: -0.28 },
    { u: -0.17, v: -0.05 },
    { u: -0.01, v: 0.19 },
    { u: 0.11, v: 0.22 },
    { u: 0.25, v: 0.09 },
    { u: 0.42, v: -0.12 },
    { u: 0.59, v: -0.15 },
    { u: 0.87, v: -0.11 },
    { u: 0.99, v: -0.08 },
  ];

  private readonly signal: IVoiceSignal;
  private readonly smoothed = new SmoothedVoiceState();

  public currentState: CapsuleVisualState = "Idle";
  public previousState: CapsuleVisualState = "Idle";
  public stateTimeSec = 0.0;
  public totalTimeSec = 0.0;
  public timeSinceInteractionSec = 0.0;
  public isHidden = false;
  public reducedMotion = false;
  public forceStaticRestPose = false;

  public micSwitchOn = true;
  public gamingSwitchOn = false;
  public isCollapsed = false;
  public isSecondaryRevealed = false;

  public micKnobPos = 1.0;
  public gamingKnobPos = 0.0;
  public collapseMorph = 0.0;
  public secondaryReveal = 0.0;
  public visibilityProgress = 1.0;
  public houseScale = 1.0;
  public micPressScale = 1.0;
  public gamingPressScale = 1.0;

  private stateBlendElapsed = 0.25;
  private isWakeTransition = false;
  private wakeElapsed = 1.0;
  private errorShakeElapsed = 1.0;
  private prevSmoothedLevel = 0.0;
  private timeSinceLastRipple = 1.0;

  private micAnimStart = 1.0;
  private micAnimTarget = 1.0;
  private micAnimElapsed = 1.0;
  private gamAnimStart = 0.0;
  private gamAnimTarget = 0.0;
  private gamAnimElapsed = 1.0;
  private collapseStart = 0.0;
  private collapseTarget = 0.0;
  private collapseElapsed = 1.0;
  private visStart = 1.0;
  private visTarget = 1.0;
  private visElapsed = 1.0;
  private visShowing = true;
  private houseTargetScale = 1.0;

  public readonly barHeights: number[] = [3.3, 8.1, 16.1, 22.4, 9.0, 18.0, 9.0];
  public readonly wavePoints: WavePoint[] = CapsuleMotionEngine.REST_WAVE_ANCHORS.map((p) => ({
    u: p.u,
    v: p.v,
  }));
  public readonly ripples: RippleRingState[] = [];

  public orbScale = 1.0;
  public orbColorPhaseTurns = 0.0;
  public ringHighlightTurns = 0.0;
  public ringHighlightOpacity = 0.0;
  public executingRingTurns = 0.0;
  public executingRingOpacity = 0.0;
  public smoothedLevel = 0.0;
  public stateBlend = 1.0;
  public desaturation = 0.0;
  public glowOpacity = 0.0;
  public glowKind = 0; // 0=none, 1=listening-cyan, 2=thinking-violet, 3=speaking-emerald-cyan, 4=executing-amber, 5=error-amber
  public wakeSweepProgress = -1.0;
  public shakeOffsetX = 0.0;
  public showOffsetY = 0.0;
  public showScale = 1.0;
  public showOpacity = 1.0;

  constructor(signal: IVoiceSignal) {
    this.signal = signal;
    this.resetToExactRestPose();
  }

  public resetToExactRestPose(): void {
    this.currentState = "Idle";
    this.previousState = "Idle";
    this.stateTimeSec = 0.0;
    this.totalTimeSec = 0.0;
    this.timeSinceInteractionSec = 0.0;
    this.stateBlendElapsed = 0.3;
    this.stateBlend = 1.0;
    this.isWakeTransition = false;
    this.wakeElapsed = 1.0;
    this.errorShakeElapsed = 1.0;
    this.smoothed.reset();
    this.smoothedLevel = 0.0;
    this.ripples.length = 0;
    this.prevSmoothedLevel = 0.0;
    this.timeSinceLastRipple = 1.0;

    for (let i = 0; i < 7; i++) {
      this.barHeights[i] = CapsuleMotionEngine.REST_BAR_HEIGHTS[i];
    }
    for (let k = 0; k < CapsuleMotionEngine.REST_WAVE_ANCHORS.length; k++) {
      const a = CapsuleMotionEngine.REST_WAVE_ANCHORS[k];
      this.wavePoints[k] = { u: a.u, v: a.v };
    }

    this.orbScale = 1.0;
    this.orbColorPhaseTurns = 0.0;
    this.ringHighlightTurns = 0.0;
    this.ringHighlightOpacity = 0.0;
    this.executingRingTurns = 0.0;
    this.executingRingOpacity = 0.0;
    this.desaturation = 0.0;
    this.glowOpacity = 0.0;
    this.glowKind = 0;
    this.wakeSweepProgress = -1.0;
    this.shakeOffsetX = 0.0;
    this.showOffsetY = 0.0;
    this.showScale = 1.0;
    this.showOpacity = 1.0;
  }

  public notifyInteraction(): void {
    this.timeSinceInteractionSec = 0.0;
  }

  public setState(next: CapsuleVisualState, instant = false): void {
    this.notifyInteraction();
    if (instant) {
      this.previousState = next;
      this.currentState = next;
      this.stateTimeSec = 0.0;
      this.stateBlendElapsed = 0.3;
      this.stateBlend = 1.0;
      this.isWakeTransition = false;
      this.errorShakeElapsed = 1.0;
      this.executingRingOpacity = next === "Executing" ? 1.0 : 0.0;
      return;
    }

    if (this.currentState === next && this.stateBlendElapsed >= 0.3) {
      if (next === "Error") {
        this.errorShakeElapsed = 0.0;
      }
      return;
    }

    const wake = this.currentState === "Idle" && next === "Listening";
    this.previousState = this.currentState;
    this.currentState = next;
    this.stateTimeSec = 0.0;
    this.stateBlendElapsed = 0.0;
    this.stateBlend = 0.0;

    if (wake) {
      this.isWakeTransition = true;
      this.wakeElapsed = 0.0;
    }
    if (next === "Error") {
      this.errorShakeElapsed = 0.0;
    }
  }

  public toggleMicSwitch(): void {
    this.notifyInteraction();
    this.micSwitchOn = !this.micSwitchOn;
    this.micAnimStart = this.micKnobPos;
    this.micAnimTarget = this.micSwitchOn ? 1.0 : 0.0;
    this.micAnimElapsed = 0.0;
  }

  public toggleGamingSwitch(): void {
    this.notifyInteraction();
    this.gamingSwitchOn = !this.gamingSwitchOn;
    this.gamAnimStart = this.gamingKnobPos;
    this.gamAnimTarget = this.gamingSwitchOn ? 1.0 : 0.0;
    this.gamAnimElapsed = 0.0;
    if (this.gamingSwitchOn) {
      this.ripples.length = 0;
    }
  }

  public setCollapsed(collapsed: boolean): void {
    this.notifyInteraction();
    if (this.isCollapsed === collapsed) return;
    this.isCollapsed = collapsed;
    this.collapseStart = this.collapseMorph;
    this.collapseTarget = collapsed ? 1.0 : 0.0;
    this.collapseElapsed = 0.0;
  }

  public setSecondaryRevealed(revealed: boolean): void {
    if (this.isSecondaryRevealed === revealed) return;
    this.isSecondaryRevealed = revealed;
    if (revealed) this.notifyInteraction();
  }

  public setHouseScaleTarget(scale: number): void {
    this.houseTargetScale = scale;
    this.notifyInteraction();
  }

  public setSwitchPressed(upper: boolean, pressed: boolean): void {
    if (upper) this.micPressScale = pressed ? 0.95 : 1.0;
    else this.gamingPressScale = pressed ? 0.95 : 1.0;
  }

  public beginShow(): void {
    this.notifyInteraction();
    this.isHidden = false;
    this.visShowing = true;
    this.visStart = this.visibilityProgress;
    this.visTarget = 1.0;
    this.visElapsed = 0.0;
  }

  public beginHide(): void {
    this.notifyInteraction();
    this.visShowing = false;
    this.visStart = this.visibilityProgress;
    this.visTarget = 0.0;
    this.visElapsed = 0.0;
  }

  public completeHideImmediate(): void {
    this.isHidden = true;
    this.visibilityProgress = 0.0;
    this.visTarget = 0.0;
    this.visElapsed = 1.0;
    this.showOpacity = 0.0;
  }

  public get hasActiveMicroTransition(): boolean {
    const visDur = this.visShowing ? 0.26 : 0.18;
    return (
      this.stateBlendElapsed < 0.3 ||
      (this.isWakeTransition && this.wakeElapsed < 0.9) ||
      this.errorShakeElapsed < 0.3 ||
      this.micAnimElapsed < 0.22 ||
      this.gamAnimElapsed < 0.22 ||
      this.collapseElapsed < 0.28 ||
      this.visElapsed < visDur ||
      Math.abs(this.secondaryReveal - (this.isSecondaryRevealed ? 1.0 : 0.0)) > 0.004 ||
      Math.abs(this.houseScale - this.houseTargetScale) > 0.004
    );
  }

  public getTargetFps(): number {
    if (this.isHidden || this.forceStaticRestPose) return 0;
    if (this.hasActiveMicroTransition) return 60;
    if (this.reducedMotion) return 0;
    if (this.currentState === "Error" || this.currentState === "Paused") return 0;
    if (this.currentState === "Idle") {
      return this.timeSinceInteractionSec >= 15.0 ? 0 : 30;
    }
    if (this.gamingSwitchOn) return 30;
    return 60;
  }

  public step(dtSeconds: number): void {
    if (this.isHidden) return;
    const dt = clamp(dtSeconds, 0.0, 0.1);

    if (this.forceStaticRestPose) {
      this.resetToExactRestPose();
      return;
    }

    this.totalTimeSec += dt;
    this.stateTimeSec += dt;
    if (this.currentState === "Idle" && !this.hasActiveMicroTransition) {
      this.timeSinceInteractionSec += dt;
    }

    const idleQuiesceFactor =
      this.currentState === "Idle"
        ? 1.0 - smoothStep(14.4, 15.0, this.timeSinceInteractionSec)
        : 1.0;

    const track: VoiceTrackKind =
      this.currentState === "Listening"
        ? "user"
        : this.currentState === "Speaking"
          ? "orbit"
          : "none";
    const rawSample =
      track === "none" ? ZERO_VOICE_SAMPLE : this.signal.sample(track, this.stateTimeSec);
    this.smoothed.step(rawSample, dt);
    const level = this.smoothed.level;
    this.smoothedLevel = level;

    this.stateBlendElapsed = Math.min(0.3, this.stateBlendElapsed + dt);
    const blend = smoothStep(0.0, 0.3, this.stateBlendElapsed);
    this.stateBlend = blend;

    if (this.isWakeTransition) {
      this.wakeElapsed += dt;
      if (this.wakeElapsed >= 0.9) this.isWakeTransition = false;
    }

    if (this.errorShakeElapsed < 0.3) {
      this.errorShakeElapsed += dt;
      const p = clamp(this.errorShakeElapsed / 0.3, 0.0, 1.0);
      this.shakeOffsetX = this.reducedMotion
        ? 0.0
        : 1.85 * Math.sin(2.0 * Math.PI * 3.0 * p) * (1.0 - p);
    } else {
      this.shakeOffsetX = 0.0;
    }

    if (this.micAnimElapsed < 0.22) {
      this.micAnimElapsed = Math.min(0.22, this.micAnimElapsed + dt);
      const e = this.reducedMotion
        ? 1.0
        : CapsuleMotionEngine.cubicBezier(0.34, 1.56, 0.64, 1.0, this.micAnimElapsed / 0.22);
      this.micKnobPos = lerp(this.micAnimStart, this.micAnimTarget, e);
    } else {
      this.micKnobPos = this.micAnimTarget;
    }

    if (this.gamAnimElapsed < 0.22) {
      this.gamAnimElapsed = Math.min(0.22, this.gamAnimElapsed + dt);
      const e = this.reducedMotion
        ? 1.0
        : CapsuleMotionEngine.cubicBezier(0.34, 1.56, 0.64, 1.0, this.gamAnimElapsed / 0.22);
      this.gamingKnobPos = lerp(this.gamAnimStart, this.gamAnimTarget, e);
    } else {
      this.gamingKnobPos = this.gamAnimTarget;
    }

    if (this.collapseElapsed < 0.28) {
      this.collapseElapsed = Math.min(0.28, this.collapseElapsed + dt);
      const e = this.reducedMotion
        ? 1.0
        : CapsuleMotionEngine.cubicBezier(0.22, 1.0, 0.36, 1.0, this.collapseElapsed / 0.28);
      this.collapseMorph = lerp(this.collapseStart, this.collapseTarget, e);
    } else {
      this.collapseMorph = this.collapseTarget;
    }

    const visDur = this.visShowing ? 0.26 : 0.18;
    if (this.visElapsed < visDur) {
      this.visElapsed = Math.min(visDur, this.visElapsed + dt);
      const u = this.visElapsed / visDur;
      const e = this.reducedMotion
        ? 1.0
        : this.visShowing
          ? CapsuleMotionEngine.cubicBezier(0.22, 1.0, 0.36, 1.0, u)
          : CapsuleMotionEngine.cubicBezier(0.4, 0.0, 1.0, 1.0, u);
      this.visibilityProgress = lerp(this.visStart, this.visTarget, e);
      if (!this.visShowing && this.visElapsed >= visDur) {
        this.isHidden = true;
      }
    } else {
      this.visibilityProgress = this.visTarget;
    }

    this.showOpacity = clamp(this.visibilityProgress, 0.0, 1.0);
    this.showOffsetY = this.reducedMotion ? 0.0 : -7.2 * (1.0 - this.visibilityProgress);
    this.showScale = this.reducedMotion ? 1.0 : 0.92 + 0.08 * this.visibilityProgress;

    const secTarget = this.isSecondaryRevealed ? 1.0 : 0.0;
    this.secondaryReveal = moveTowards(this.secondaryReveal, secTarget, dt / 0.15);
    this.houseScale = moveTowards(this.houseScale, this.houseTargetScale, dt / 0.12);

    for (let i = 0; i < 7; i++) {
      if (this.reducedMotion) {
        this.barHeights[i] =
          this.currentState === "Error" || this.currentState === "Paused"
            ? 1.9
            : CapsuleMotionEngine.REST_BAR_HEIGHTS[i];
        continue;
      }

      const targetH = CapsuleMotionEngine.computeStateBarHeight(
        this.currentState,
        i,
        this.totalTimeSec,
        level,
        this.smoothed.getBand(i),
        idleQuiesceFactor,
      );
      const prevH =
        blend < 1.0
          ? CapsuleMotionEngine.computeStateBarHeight(
              this.previousState,
              i,
              this.totalTimeSec,
              level,
              this.smoothed.getBand(i),
              idleQuiesceFactor,
            )
          : targetH;
      let h = lerp(prevH, targetH, blend);

      if (this.isWakeTransition && this.wakeElapsed < 0.35) {
        const delay = 0.03 * Math.abs(i - 3);
        const barWakeP = smoothStep(delay, delay + 0.16, this.wakeElapsed);
        h = lerp(CapsuleMotionEngine.REST_BAR_HEIGHTS[i], h, barWakeP);
      }

      this.barHeights[i] = clamp(h, 1.9, 32.1);
    }

    const curOrb = CapsuleMotionEngine.computeOrbParams(
      this.currentState,
      this.totalTimeSec,
      level,
      idleQuiesceFactor,
    );
    let curA = curOrb.a;
    let curF = curOrb.f;
    let curScale = curOrb.scale;
    let curDesat = curOrb.desat;
    const curGlowKind = curOrb.glowKind;
    let curGlowAlpha = curOrb.glowAlpha;

    if (blend < 1.0) {
      const prevOrb = CapsuleMotionEngine.computeOrbParams(
        this.previousState,
        this.totalTimeSec,
        level,
        idleQuiesceFactor,
      );
      curA = lerp(prevOrb.a, curA, blend);
      curF = lerp(prevOrb.f, curF, blend);
      curScale = lerp(prevOrb.scale, curScale, blend);
      curDesat = lerp(prevOrb.desat, curDesat, blend);
      curGlowAlpha = lerp(prevOrb.glowAlpha, curGlowAlpha, blend);
    }

    if (this.isWakeTransition && this.wakeElapsed < 0.35 && !this.reducedMotion) {
      const popP = this.wakeElapsed / 0.35;
      curScale *= 1.0 + 0.1 * Math.sin(Math.PI * popP);
    }

    this.wakeSweepProgress =
      this.isWakeTransition && this.wakeElapsed < 0.9 && !this.reducedMotion
        ? this.wakeElapsed / 0.9
        : -1.0;

    const suppressOrbMotion = this.reducedMotion || this.gamingSwitchOn;
    if (suppressOrbMotion) {
      curA = 0.0;
      curScale = 1.0;
    }

    this.orbScale = curScale;
    this.desaturation = curDesat;
    this.glowKind = curGlowKind;
    this.glowOpacity = suppressOrbMotion && this.gamingSwitchOn ? 0.0 : curGlowAlpha;

    if (!suppressOrbMotion) {
      const phaseSpeed =
        this.currentState === "Thinking"
          ? 1.0 / 2.5
          : this.currentState === "Idle"
            ? (1.0 / 12.0) * idleQuiesceFactor
            : this.currentState === "Listening"
              ? 1.0 / 9.0
              : this.currentState === "Speaking"
                ? 1.0 / 7.5
                : 0.0;
      this.orbColorPhaseTurns = (this.orbColorPhaseTurns + dt * phaseSpeed) % 1.0;
      if (this.currentState === "Idle" && idleQuiesceFactor <= 0.001) {
        this.orbColorPhaseTurns = 0.0;
      }

      if (this.currentState === "Thinking") {
        this.ringHighlightTurns = (this.ringHighlightTurns + dt / 1.8) % 1.0;
        this.ringHighlightOpacity = blend;
      } else {
        this.ringHighlightOpacity = moveTowards(this.ringHighlightOpacity, 0.0, dt / 0.25);
      }

      if (this.currentState === "Executing") {
        this.executingRingTurns = (this.executingRingTurns + dt / 8.0) % 1.0;
        this.executingRingOpacity = blend;
      } else {
        this.executingRingOpacity = moveTowards(this.executingRingOpacity, 0.0, dt / 0.25);
      }
    } else {
      this.orbColorPhaseTurns = 0.0;
      this.ringHighlightOpacity = 0.0;
      this.executingRingOpacity = this.currentState === "Executing" ? 1.0 : 0.0;
    }

    for (let k = 0; k < CapsuleMotionEngine.REST_WAVE_ANCHORS.length; k++) {
      const { u, v } = CapsuleMotionEngine.REST_WAVE_ANCHORS[k];
      const disp =
        curA > 0.0
          ? curA * Math.sin(2.0 * Math.PI * curF * this.totalTimeSec + 4.0 * u) * (1.0 - u * u)
          : 0.0;
      this.wavePoints[k] = { u, v: clamp(v + disp, -0.92, 0.92) };
    }

    this.timeSinceLastRipple += dt;
    for (let r = this.ripples.length - 1; r >= 0; r--) {
      const nextAge = this.ripples[r].ageSec + dt;
      if (nextAge >= 0.6) {
        this.ripples.splice(r, 1);
      } else {
        this.ripples[r].ageSec = nextAge;
      }
    }

    if (
      !suppressOrbMotion &&
      (this.currentState === "Listening" || this.currentState === "Speaking") &&
      this.prevSmoothedLevel <= 0.6 &&
      level > 0.6 &&
      this.timeSinceLastRipple >= 0.22 &&
      this.ripples.length < 3
    ) {
      this.ripples.push({
        ageSec: 0.0,
        inward: this.currentState === "Listening",
      });
      this.timeSinceLastRipple = 0.0;
    }
    this.prevSmoothedLevel = level;
  }

  public static computeStateBarHeight(
    state: CapsuleVisualState,
    i: number,
    t: number,
    level: number,
    bandI: number,
    idleQuiesceFactor = 1.0,
  ): number {
    const hi = CapsuleMotionEngine.REST_BAR_HEIGHTS[i];
    switch (state) {
      case "Idle":
        return hi * (1.0 + 0.08 * idleQuiesceFactor * Math.sin((2.0 * Math.PI * t) / 4.0 - 0.6 * i));
      case "Listening":
        return (
          0.35 * hi +
          27.2 * level * bandI * (0.75 + 0.25 * Math.sin(2.0 * Math.PI * 2.2 * t + 0.9 * i))
        );
      case "Thinking":
        return 3.1 + 11.1 * Math.max(0.0, Math.sin((2.0 * Math.PI * t) / 1.4 - 0.7 * i));
      case "Speaking":
        return (
          0.35 * hi + 27.2 * level * (0.5 + 0.5 * Math.sin(2.0 * Math.PI * 1.6 * t - 0.9 * i))
        );
      case "Executing":
        return 4.5 + 11.5 * Math.pow(0.5 + 0.5 * Math.sin(2.0 * Math.PI * 1.25 * t - 0.55 * i), 1.6);
      case "Guardian":
        return 4.0 + 6.5 * (0.5 + 0.5 * Math.cos((2.0 * Math.PI * t) / 2.2 - 0.45 * i));
      case "Error":
      case "Paused":
        return 1.9;
      default:
        return hi;
    }
  }

  private static computeOrbParams(
    state: CapsuleVisualState,
    t: number,
    level: number,
    idleQuiesceFactor: number,
  ) {
    switch (state) {
      case "Idle":
        return {
          a: 0.03 * idleQuiesceFactor,
          f: 0.15,
          scale: 1.0 + 0.006 * idleQuiesceFactor * (1.0 - Math.cos((2.0 * Math.PI * t) / 4.0)),
          desat: 0.0,
          glowKind: 0,
          glowAlpha: 0.0,
        };
      case "Listening":
        return {
          a: 0.03 + 0.12 * level,
          f: 1.4,
          scale: 1.0 + 0.032 * level + 0.012 * Math.sin(2.0 * Math.PI * 0.85 * t),
          desat: 0.0,
          glowKind: 1,
          glowAlpha: 0.34 + 0.48 * level,
        };
      case "Thinking":
        return {
          a: 0.06,
          f: 0.85,
          scale: 1.0 + 0.014 * Math.sin(2.0 * Math.PI * 0.55 * t),
          desat: 0.0,
          glowKind: 2,
          glowAlpha: 0.48,
        };
      case "Speaking":
        return {
          a: 0.04 + 0.16 * level,
          f: 1.8,
          scale: 1.0 + 0.055 * level,
          desat: 0.0,
          glowKind: 3,
          glowAlpha: 0.30 + 0.52 * level,
        };
      case "Executing":
        return {
          a: 0.05,
          f: 1.1,
          scale: 1.0 + 0.018 * Math.sin(2.0 * Math.PI * 0.75 * t),
          desat: 0.0,
          glowKind: 4,
          glowAlpha: 0.52 + 0.14 * Math.sin(2.0 * Math.PI * 1.2 * t),
        };
      case "Guardian":
        return {
          a: 0.025,
          f: 0.6,
          scale: 1.0 + 0.01 * Math.sin(2.0 * Math.PI * 0.5 * t),
          desat: 0.0,
          glowKind: 3,
          glowAlpha: 0.46,
        };
      case "Error":
      case "Paused":
        return {
          a: 0.0,
          f: 0.0,
          scale: 1.0,
          desat: 0.65,
          glowKind: 5,
          glowAlpha: 0.42,
        };
    }
  }

  public static cubicBezier(x1: number, y1: number, x2: number, y2: number, x: number): number {
    if (x <= 0.0) return 0.0;
    if (x >= 1.0) return 1.0;

    const cx = 3.0 * x1;
    const bx = 3.0 * (x2 - x1) - cx;
    const ax = 1.0 - cx - bx;

    const cy = 3.0 * y1;
    const by = 3.0 * (y2 - y1) - cy;
    const ay = 1.0 - cy - by;

    let t = x;
    for (let i = 0; i < 6; i++) {
      const sampleX = ((ax * t + bx) * t + cx) * t - x;
      if (Math.abs(sampleX) < 1e-6) break;
      const derivX = (3.0 * ax * t + 2.0 * bx) * t + cx;
      if (Math.abs(derivX) < 1e-6) break;
      t = clamp(t - sampleX / derivX, 0.0, 1.0);
    }

    return ((ay * t + by) * t + cy) * t;
  }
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

function moveTowards(current: number, target: number, maxDelta: number): number {
  if (Math.abs(target - current) <= maxDelta) return target;
  return current + Math.sign(target - current) * maxDelta;
}
