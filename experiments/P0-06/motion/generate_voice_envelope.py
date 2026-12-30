#!/usr/bin/env python3
"""
Deterministic seeded speech-envelope generator for ORBIT P0-06.
Generates motion/voice-envelope.json with two tracks ('user' and 'orbit')
at 60 samples/second (16.0 seconds = 960 samples per track, seamless loop).

No microphone, no TTS, no external packages (Python 3 stdlib only).
"""

import json
import math
import random
from pathlib import Path

SEED = 20261230
FPS = 60
DURATION_SEC = 16.0
NUM_SAMPLES = int(FPS * DURATION_SEC)  # 960 samples
NUM_BANDS = 7


def build_speech_track(rng: random.Random, syllable_rate_hz: float, smoothness: float) -> list[dict]:
    """
    Synthesizes speech-like amplitude + 7 spectral bands:
    - ~4-5 syllables/sec grouped into 3-7 syllable phrases
    - Short inter-phrase pauses (0.28s - 0.65s) and varied phrase loudness
    - Smooth fade at t=0 and t=DURATION_SEC so looping has zero discontinuity
    """
    syllables: list[tuple[float, float, float, list[float]]] = []
    t = 0.22
    while t < DURATION_SEC - 0.35:
        phrase_len = rng.randint(3, 7)
        phrase_gain = rng.uniform(0.62, 1.0)
        for s_idx in range(phrase_len):
            syl_dur = rng.uniform(0.16, 0.25) * (4.5 / syllable_rate_hz)
            if t + syl_dur > DURATION_SEC - 0.25:
                break
            # Emphasize middle syllables of a phrase naturally
            accent = 0.75 + 0.25 * math.sin(math.pi * (s_idx + 0.5) / phrase_len)
            amp = min(1.0, phrase_gain * accent * rng.uniform(0.78, 1.06))
            # Vowel/consonant spectral tilt across 7 bars (center bars slightly stronger like human formants)
            formant_center = rng.uniform(1.8, 4.6)
            band_weights = []
            for b in range(NUM_BANDS):
                dist = abs(b - formant_center)
                base_w = math.exp(-(dist * dist) / (2.0 * (1.85 + smoothness) ** 2))
                jitter = rng.uniform(0.72, 1.18) if smoothness < 0.5 else rng.uniform(0.85, 1.08)
                band_weights.append(min(1.0, max(0.12, base_w * jitter)))
            syllables.append((t, syl_dur, amp, band_weights))
            t += syl_dur + rng.uniform(0.015, 0.055)
        # Inter-phrase breath pause
        t += rng.uniform(0.30, 0.62)

    frames: list[dict] = []
    for i in range(NUM_SAMPLES):
        sec = i / FPS
        level = 0.0
        bands = [0.0] * NUM_BANDS

        for st, dur, amp, b_weights in syllables:
            if st - 0.04 <= sec <= st + dur + 0.08:
                u = (sec - st) / dur
                if 0.0 <= u <= 1.0:
                    # Asymmetric syllable envelope: crisp onset, rounded nucleus, soft coda
                    env = math.sin(math.pi * (u ** 0.72)) ** (1.35 if smoothness < 0.5 else 1.1)
                elif u < 0.0:
                    env = max(0.0, 1.0 + u / 0.04) * 0.15
                else:
                    env = max(0.0, 1.0 - (u - 1.0) / (0.08 / dur)) * 0.18
                contrib = amp * env
                if contrib > level:
                    level = contrib
                for b in range(NUM_BANDS):
                    # Rapid micro-modulation inside syllable
                    ripple = 1.0 + (0.14 * (1.0 - smoothness)) * math.sin(2.0 * math.pi * (5.0 + b * 1.3) * sec + b)
                    bands[b] = max(bands[b], min(1.0, contrib * b_weights[b] * ripple))

        # Seamless loop boundary taper (first & last 0.2s)
        edge_fade = min(1.0, sec / 0.20, (DURATION_SEC - sec) / 0.20)
        level = max(0.0, min(1.0, level * edge_fade))
        bands = [round(max(0.0, min(1.0, b * edge_fade)), 4) for b in bands]
        frames.append({
            "level": round(level, 4),
            "bands": bands,
        })

    return frames


def main() -> None:
    rng = random.Random(SEED)
    # User speech: slightly livelier consonant variance (~4.6 syllables/s)
    user_track = build_speech_track(rng, syllable_rate_hz=4.6, smoothness=0.25)
    # ORBIT speech: slightly smoother cadence (~4.3 syllables/s)
    orbit_track = build_speech_track(rng, syllable_rate_hz=4.3, smoothness=0.65)

    payload = {
        "schema_version": 1,
        "seed": SEED,
        "fps": FPS,
        "duration_sec": DURATION_SEC,
        "sample_count": NUM_SAMPLES,
        "smoothing": {
            "attack_tau_sec": 0.040,
            "release_tau_sec": 0.180,
        },
        "tracks": {
            "user": user_track,
            "orbit": orbit_track,
        },
    }

    out_path = Path(__file__).resolve().parent / "voice-envelope.json"
    out_path.write_text(json.dumps(payload, separators=(",", ":")), encoding="utf-8")
    pretty_kb = out_path.stat().st_size / 1024.0
    user_active = sum(1 for f in user_track if f["level"] > 0.15) / NUM_SAMPLES
    orbit_active = sum(1 for f in orbit_track if f["level"] > 0.15) / NUM_SAMPLES
    print(f"Wrote {out_path} ({pretty_kb:.1f} KB, {NUM_SAMPLES} samples/track, user_duty={user_active:.1%}, orbit_duty={orbit_active:.1%})")


if __name__ == "__main__":
    main()
