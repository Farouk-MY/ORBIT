import { useEffect, useRef, useState } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { RecordedEnvelopeVoiceSignal } from "./voiceSignal";
import { CapsuleMotionEngine } from "./capsuleMotionEngine";
import {
  CapsuleCanvasRenderer,
  MARGIN_X,
  ORB_CENTER_X,
  WINDOW_H,
  WINDOW_W,
} from "./capsuleCanvasRenderer";
import {
  isValidShellSnapshot,
  mapOrbitStateToCanvasState,
  ShellRuntimeSnapshot,
} from "./types";
import "./App.css";

function nextAnimationFrame(): Promise<void> {
  return new Promise((r) => requestAnimationFrame(() => r()));
}

function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

export function CapsuleShellApp() {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<CapsuleMotionEngine | null>(null);
  const rendererRef = useRef<CapsuleCanvasRenderer | null>(null);
  const rafIdRef = useRef<number | null>(null);
  const lastFramePerfMsRef = useRef<number>(0);
  const pointerInsideRef = useRef<boolean>(false);
  const bannerTimerRef = useRef<number | null>(null);

  const [micChecked, setMicChecked] = useState(true);
  const [gamingChecked, setGamingChecked] = useState(false);
  const [isCollapsedUi, setIsCollapsedUi] = useState(false);
  const [toastText, setToastText] = useState<string | null>(null);

  const showTransientBanner = (msg: string, durationMs = 3200) => {
    setToastText(msg);
    if (bannerTimerRef.current !== null) {
      window.clearTimeout(bannerTimerRef.current);
    }
    bannerTimerRef.current = window.setTimeout(() => {
      setToastText(null);
      bannerTimerRef.current = null;
    }, durationMs);
  };

  const drawSingleFrame = () => {
    const canvas = canvasRef.current;
    const eng = engineRef.current;
    const renderer = rendererRef.current;
    if (!canvas || !eng || !renderer) return;

    const dpr = window.devicePixelRatio || 1;
    const targetW = Math.round(WINDOW_W * dpr);
    const targetH = Math.round(WINDOW_H * dpr);
    if (canvas.width !== targetW || canvas.height !== targetH) {
      canvas.width = targetW;
      canvas.height = targetH;
    }
    const ctx = canvas.getContext("2d");
    if (!ctx) return;
    renderer.render(ctx, eng, dpr, null);
  };

  const stopRenderLoopImmediate = () => {
    if (rafIdRef.current !== null) {
      cancelAnimationFrame(rafIdRef.current);
      rafIdRef.current = null;
    }
  };

  const ensureRenderLoopState = () => {
    const eng = engineRef.current;
    if (!eng) return;
    const targetFps = eng.getTargetFps();

    if (targetFps > 0 && rafIdRef.current === null) {
      lastFramePerfMsRef.current = performance.now();
      const tick = (nowMs: number) => {
        const curEng = engineRef.current;
        if (!curEng) {
          rafIdRef.current = null;
          return;
        }
        const curTarget = curEng.getTargetFps();
        if (curTarget === 0) {
          rafIdRef.current = null;
          drawSingleFrame();
          return;
        }

        const dtSec = (nowMs - lastFramePerfMsRef.current) / 1000.0;
        const minInterval = curTarget <= 30 ? 0.0275 : 0.0125;
        if (dtSec >= minInterval) {
          lastFramePerfMsRef.current = nowMs;
          curEng.step(dtSec);
          drawSingleFrame();
        }

        if (curEng.getTargetFps() > 0) {
          rafIdRef.current = requestAnimationFrame(tick);
        } else {
          rafIdRef.current = null;
          drawSingleFrame();
        }
      };
      rafIdRef.current = requestAnimationFrame(tick);
    } else if (targetFps === 0 && rafIdRef.current !== null) {
      stopRenderLoopImmediate();
      drawSingleFrame();
    }
  };

  const applyHostSnapshot = (snap: ShellRuntimeSnapshot, isInitial = false) => {
    const eng = engineRef.current;
    if (!eng) return;

    if (!snap.capsule_visible) {
      eng.completeHideImmediate();
      stopRenderLoopImmediate();
      setToastText(null);
      if (bannerTimerRef.current !== null) {
        window.clearTimeout(bannerTimerRef.current);
        bannerTimerRef.current = null;
      }
      return;
    }

    if (eng.isHidden) {
      eng.beginShow();
      if (isInitial) {
        eng.visibilityProgress = 1.0;
        eng.showOpacity = 1.0;
      }
    }

    if (eng.micSwitchOn !== snap.voice_input_requested) {
      eng.toggleMicSwitch();
    }
    setMicChecked(snap.voice_input_requested);

    if (eng.gamingSwitchOn !== snap.gaming_mode) {
      eng.toggleGamingSwitch();
    }
    setGamingChecked(snap.gaming_mode);

    if (eng.isCollapsed !== snap.capsule_collapsed) {
      eng.setCollapsed(snap.capsule_collapsed);
    }
    setIsCollapsedUi(snap.capsule_collapsed);

    const mappedVisual = mapOrbitStateToCanvasState(snap.visual_state);
    if (eng.currentState !== mappedVisual) {
      eng.setState(mappedVisual, isInitial);
    }

    drawSingleFrame();
    ensureRenderLoopState();
  };

  useEffect(() => {
    document.documentElement.classList.add("orbit-capsule-mode");

    const signal = new RecordedEnvelopeVoiceSignal();
    const mql = window.matchMedia("(prefers-reduced-motion: reduce)");
    const eng = new CapsuleMotionEngine(signal);
    eng.reducedMotion = mql.matches;
    const renderer = new CapsuleCanvasRenderer();

    engineRef.current = eng;
    rendererRef.current = renderer;

    const onMotionChange = (ev: MediaQueryListEvent) => {
      eng.reducedMotion = ev.matches;
      ensureRenderLoopState();
    };
    mql.addEventListener("change", onMotionChange);

    let unlistenFn: (() => void) | null = null;
    let unmounted = false;

    (async () => {
      const snap = await invoke<ShellRuntimeSnapshot>("get_shell_snapshot");
      if (unmounted) return;
      if (isValidShellSnapshot(snap)) {
        applyHostSnapshot(snap, true);
      }

      drawSingleFrame();
      await nextAnimationFrame();
      await invoke("record_capsule_boot_mark", { kind: "first_frame" });
      await nextAnimationFrame();
      await invoke("record_capsule_boot_mark", { kind: "interactive" });

      unlistenFn = await listen<unknown>("orbit://shell-snapshot", (ev) => {
        if (unmounted) return;
        if (isValidShellSnapshot(ev.payload)) {
          applyHostSnapshot(ev.payload, false);
        }
      });
    })();

    return () => {
      unmounted = true;
      document.documentElement.classList.remove("orbit-capsule-mode");
      mql.removeEventListener("change", onMotionChange);
      if (unlistenFn) unlistenFn();
      if (bannerTimerRef.current !== null) {
        window.clearTimeout(bannerTimerRef.current);
      }
      stopRenderLoopImmediate();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Prevent Chromium DOM focus transfer on capsule clicks so WS_EX_NOACTIVATE foreground window is preserved.
  const preventFocusSteal = (e: React.MouseEvent) => {
    e.preventDefault();
  };

  const onStageMouseDown = async (e: React.MouseEvent<HTMLDivElement>) => {
    e.preventDefault();
    if ((e.target as HTMLElement).closest("button")) return;
    if (e.button === 0) {
      try {
        await invoke("begin_capsule_drag");
      } catch {
        // Ignore if drag already active
      }
    }
  };

  const secLeftBase = isCollapsedUi ? MARGIN_X + ORB_CENTER_X - 30.0 : 168.0;

  return (
    <div
      className="orbit-stage"
      onMouseEnter={() => {
        pointerInsideRef.current = true;
        engineRef.current?.setSecondaryRevealed(true);
        void invoke("set_secondary_toolbar_revealed", { revealed: true });
        ensureRenderLoopState();
      }}
      onMouseLeave={() => {
        pointerInsideRef.current = false;
        engineRef.current?.setSecondaryRevealed(false);
        void invoke("set_secondary_toolbar_revealed", { revealed: false });
        ensureRenderLoopState();
      }}
      onMouseDown={onStageMouseDown}
    >
      <canvas ref={canvasRef} className="orbit-canvas" aria-hidden="true" />

      {!isCollapsedUi && (
        <button
          id="btn-mission-control"
          type="button"
          className="orbit-hit-btn"
          style={{ left: 35.3, top: 38.8, width: 32, height: 32 }}
          aria-label="Open ORBIT Mission Control"
          title="Open Mission Control"
          onMouseEnter={() => {
            engineRef.current?.setHouseScaleTarget(1.06);
            ensureRenderLoopState();
          }}
          onMouseLeave={() => {
            engineRef.current?.setHouseScaleTarget(1.0);
            ensureRenderLoopState();
          }}
          onMouseDown={(e) => {
            preventFocusSteal(e);
            engineRef.current?.setHouseScaleTarget(0.94);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setHouseScaleTarget(1.06);
            ensureRenderLoopState();
          }}
          onClick={() => {
            void invoke("open_mission_control");
          }}
        />
      )}

      <button
        id="btn-orb"
        type="button"
        className="orbit-hit-btn"
        style={{ left: 84.5, top: 35.0, width: 38.5, height: 38.5, borderRadius: 20 }}
        aria-label={
          isCollapsedUi
            ? "Expand ORBIT capsule"
            : "ORBIT status orb — Voice engine not connected yet (P0-07 shell)"
        }
        title={
          isCollapsedUi
            ? "Click to expand ORBIT capsule"
            : "ORBIT Shell Active · Voice engine not connected yet (P0-07)"
        }
        onMouseDown={preventFocusSteal}
        onClick={() => {
          if (isCollapsedUi) {
            void invoke("set_capsule_collapsed", { collapsed: false });
          } else {
            showTransientBanner("Voice engine not connected yet (P0-07)");
          }
        }}
      />

      {!isCollapsedUi && (
        <button
          id="btn-mic-switch"
          type="button"
          role="switch"
          aria-checked={micChecked}
          aria-label="Voice input preference (Voice engine not connected yet in P0-07)"
          title={`Voice input requested: ${micChecked ? "ON" : "OFF"} (Voice engine not connected yet)`}
          className="orbit-hit-btn"
          style={{ left: 192.3, top: 40.3, width: 30, height: 14 }}
          onMouseDown={(e) => {
            preventFocusSteal(e);
            engineRef.current?.setSwitchPressed(true, true);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setSwitchPressed(true, false);
            ensureRenderLoopState();
          }}
          onClick={async () => {
            const next = !micChecked;
            await invoke("set_voice_input_requested", { requested: next });
            showTransientBanner("Voice engine not connected yet");
          }}
        />
      )}

      {!isCollapsedUi && (
        <button
          id="btn-gaming-switch"
          type="button"
          role="switch"
          aria-checked={gamingChecked}
          aria-label="Toggle Gaming Mode (D-021)"
          title={`Gaming Mode (D-021): ${gamingChecked ? "ON" : "OFF"}`}
          className="orbit-hit-btn"
          style={{ left: 192.3, top: 54.4, width: 30, height: 14 }}
          onMouseDown={(e) => {
            preventFocusSteal(e);
            engineRef.current?.setSwitchPressed(false, true);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setSwitchPressed(false, false);
            ensureRenderLoopState();
          }}
          onClick={async () => {
            const next = !gamingChecked;
            const eng = engineRef.current;
            if (eng && eng.gamingSwitchOn !== next) {
              eng.toggleGamingSwitch();
              setGamingChecked(next);
              ensureRenderLoopState();
            }
            if (next) {
              showTransientBanner("Gaming Mode ON — hiding to tray");
              await sleep(220);
            }
            await invoke("set_gaming_mode", { enabled: next });
          }}
        />
      )}

      <button
        id="sec-settings"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase, top: 2, width: 20, height: 16 }}
        aria-label="Open ORBIT Settings"
        title="Open Settings"
        onMouseDown={preventFocusSteal}
        onClick={() => {
          void invoke("open_settings");
        }}
      />

      <button
        id="sec-collapse"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase + 20, top: 2, width: 20, height: 16 }}
        aria-label={isCollapsedUi ? "Expand capsule" : "Collapse capsule"}
        title={isCollapsedUi ? "Expand capsule" : "Collapse capsule"}
        onMouseDown={preventFocusSteal}
        onClick={() => {
          void invoke("set_capsule_collapsed", { collapsed: !isCollapsedUi });
        }}
      />

      <button
        id="sec-hide"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase + 40, top: 2, width: 20, height: 16 }}
        aria-label="Hide capsule to System Tray"
        title="Hide to System Tray (ORBIT stays running)"
        onMouseDown={preventFocusSteal}
        onClick={async () => {
          const eng = engineRef.current;
          if (eng) {
            eng.beginHide();
            ensureRenderLoopState();
            await sleep(165);
          }
          await invoke("set_capsule_visibility", { visible: false });
        }}
      />

      {toastText && (
        <div className="orbit-status-pill" role="status" aria-live="polite">
          {toastText}
        </div>
      )}
    </div>
  );
}
