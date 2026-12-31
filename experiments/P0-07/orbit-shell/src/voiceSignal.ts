import envelopeData from "./motion/voice-envelope.json";

export type VoiceTrackKind = "none" | "user" | "orbit";

export interface VoiceSample {
  level: number;
  bands: readonly [number, number, number, number, number, number, number];
}

export const ZERO_VOICE_SAMPLE: VoiceSample = {
  level: 0,
  bands: [0, 0, 0, 0, 0, 0, 0],
};

export interface IVoiceSignal {
  sample(track: VoiceTrackKind, timeSeconds: number): VoiceSample;
}

interface RawEnvelopeFrame {
  level: number;
  bands: number[];
}

export class RecordedEnvelopeVoiceSignal implements IVoiceSignal {
  private readonly fps: number;
  private readonly durationSec: number;
  private readonly userFrames: VoiceSample[];
  private readonly orbitFrames: VoiceSample[];

  constructor() {
    this.fps = Math.max(1, envelopeData.fps ?? 60);
    this.durationSec = envelopeData.duration_sec > 0 ? envelopeData.duration_sec : 16.0;
    this.userFrames = RecordedEnvelopeVoiceSignal.convertTrack(envelopeData.tracks?.user);
    this.orbitFrames = RecordedEnvelopeVoiceSignal.convertTrack(envelopeData.tracks?.orbit);
  }

  private static convertTrack(raw?: RawEnvelopeFrame[]): VoiceSample[] {
    if (!raw || raw.length === 0) {
      return [ZERO_VOICE_SAMPLE];
    }
    return raw.map((f) => {
      const b = f.bands ?? [];
      return {
        level: f.level ?? 0,
        bands: [
          b[0] ?? 0,
          b[1] ?? 0,
          b[2] ?? 0,
          b[3] ?? 0,
          b[4] ?? 0,
          b[5] ?? 0,
          b[6] ?? 0,
        ] as const,
      };
    });
  }

  public sample(track: VoiceTrackKind, timeSeconds: number): VoiceSample {
    const frames =
      track === "user"
        ? this.userFrames
        : track === "orbit"
          ? this.orbitFrames
          : null;

    if (!frames || frames.length === 0) {
      return ZERO_VOICE_SAMPLE;
    }

    let wrapped = timeSeconds % this.durationSec;
    if (wrapped < 0) wrapped += this.durationSec;

    const exactIndex = wrapped * this.fps;
    const i0 = Math.floor(exactIndex) % frames.length;
    const i1 = (i0 + 1) % frames.length;
    const frac = exactIndex - Math.floor(exactIndex);

    const a = frames[i0];
    const b = frames[i1];
    return {
      level: lerp(a.level, b.level, frac),
      bands: [
        lerp(a.bands[0], b.bands[0], frac),
        lerp(a.bands[1], b.bands[1], frac),
        lerp(a.bands[2], b.bands[2], frac),
        lerp(a.bands[3], b.bands[3], frac),
        lerp(a.bands[4], b.bands[4], frac),
        lerp(a.bands[5], b.bands[5], frac),
        lerp(a.bands[6], b.bands[6], frac),
      ],
    };
  }
}

export class SmoothedVoiceState {
  public static readonly ATTACK_TAU = 0.040;
  public static readonly RELEASE_TAU = 0.180;

  public level = 0.0;
  private readonly bands = [0, 0, 0, 0, 0, 0, 0];

  public getBand(index: number): number {
    return this.bands[index] ?? 0.0;
  }

  public reset(): void {
    this.level = 0.0;
    for (let i = 0; i < 7; i++) {
      this.bands[i] = 0.0;
    }
  }

  public step(target: VoiceSample, dtSeconds: number): void {
    if (dtSeconds <= 0) return;
    this.level = SmoothedVoiceState.smoothOne(this.level, target.level, dtSeconds);
    for (let i = 0; i < 7; i++) {
      this.bands[i] = SmoothedVoiceState.smoothOne(this.bands[i], target.bands[i], dtSeconds);
    }
  }

  private static smoothOne(current: number, target: number, dt: number): number {
    const tau = target > current ? SmoothedVoiceState.ATTACK_TAU : SmoothedVoiceState.RELEASE_TAU;
    const alpha = 1.0 - Math.exp(-dt / tau);
    return current + (target - current) * alpha;
  }
}

function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t;
}
