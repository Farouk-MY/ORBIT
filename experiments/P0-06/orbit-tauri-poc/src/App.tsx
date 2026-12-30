import { useEffect, useRef, useState } from "react";
import { invoke } from "@tauri-apps/api/core";
import { getCurrentWindow, PhysicalPosition } from "@tauri-apps/api/window";
import { RecordedEnvelopeVoiceSignal } from "./voiceSignal";
import { CapsuleMotionEngine, CapsuleVisualState } from "./capsuleMotionEngine";
import {
  BackdropKind,
  CapsuleCanvasRenderer,
  MARGIN_X,
  ORB_CENTER_X,
  WINDOW_H,
  WINDOW_W,
} from "./capsuleCanvasRenderer";
import "./App.css";

interface LaunchContextDto {
  process_entry_utc_ms: number;
  demo_mode: boolean;
  static_rest: boolean;
  bench_mode: boolean;
  stress_mode: boolean;
  bench_state: string | null;
  capture_screenshots_mode: boolean;
  frost_mode: string;
  native_backdrop_status: string;
  backdrop_kind: string | null;
  hold_seconds: number;
}

interface LifecycleMarkDto {
  kind: string;
  utc_ms: number;
  elapsed_from_entry_ms: number;
}

function summarize(values: number[]) {
  if (values.length === 0) {
    return { count: 0, min: 0, p50: 0, p95: 0, max: 0, raw: [] as number[] };
  }
  const s = [...values].sort((a, b) => a - b);
  const p50 = s[Math.floor((s.length - 1) * 0.5)];
  const p95 = s[Math.floor((s.length - 1) * 0.95)];
  return {
    count: s.length,
    min: round3(s[0]),
    p50: round3(p50),
    p95: round3(p95),
    max: round3(s[s.length - 1]),
    raw: s.map(round3),
  };
}

function round3(v: number): number {
  return Math.round(v * 1000) / 1000;
}

function sleep(ms: number): Promise<void> {
  return new Promise((r) => setTimeout(r, ms));
}

function nextAnimationFrame(): Promise<void> {
  return new Promise((r) => requestAnimationFrame(() => r()));
}

export function App() {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const signalRef = useRef<RecordedEnvelopeVoiceSignal | null>(null);
  const engineRef = useRef<CapsuleMotionEngine | null>(null);
  const rendererRef = useRef<CapsuleCanvasRenderer | null>(null);

  const rafIdRef = useRef<number | null>(null);
  const lastFramePerfMsRef = useRef<number>(0);
  const frameTickCountRef = useRef<number>(0);
  const activeFrameIntervalsRef = useRef<number[]>([]);

  const demoActiveRef = useRef<boolean>(false);
  const demoClockSecRef = useRef<number>(0);
  const demoStageRef = useRef<number>(-1);
  const spaceHeldRef = useRef<boolean>(false);
  const spaceReplyAbortRef = useRef<number>(0);
  const pointerInsideRef = useRef<boolean>(false);
  const backdropRef = useRef<BackdropKind | null>(null);

  // React state ONLY for infrequent ARIA/semantic attributes and optional mock popover (never per-frame!)
  const [micChecked, setMicChecked] = useState(true);
  const [gamingChecked, setGamingChecked] = useState(false);
  const [isCollapsedUi, setIsCollapsedUi] = useState(false);
  const [popoverText, setPopoverText] = useState<string | null>(null);
  const [cssBackdropTest, setCssBackdropTest] = useState(false);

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
    renderer.render(ctx, eng, dpr, backdropRef.current);
  };

  const ensureRenderLoopState = () => {
    const eng = engineRef.current;
    if (!eng) return;
    const targetFps = demoActiveRef.current ? 60 : eng.getTargetFps();

    if (targetFps > 0 && rafIdRef.current === null) {
      lastFramePerfMsRef.current = performance.now();
      const tick = (nowMs: number) => {
        const curEng = engineRef.current;
        if (!curEng) {
          rafIdRef.current = null;
          return;
        }
        const curTarget = demoActiveRef.current ? 60 : curEng.getTargetFps();
        if (curTarget === 0) {
          rafIdRef.current = null;
          drawSingleFrame();
          return;
        }

        const dtSec = (nowMs - lastFramePerfMsRef.current) / 1000.0;
        const minInterval = curTarget <= 30 ? 0.0275 : 0.0125;
        if (dtSec >= minInterval) {
          lastFramePerfMsRef.current = nowMs;
          frameTickCountRef.current += 1;
          if (curTarget === 60 && dtSec < 0.25) {
            activeFrameIntervalsRef.current.push(dtSec * 1000.0);
          }
          if (demoActiveRef.current) {
            advanceDemoClock(curEng, dtSec);
          }
          curEng.step(dtSec);
          if (curEng.isCollapsed !== isCollapsedUi) {
            setIsCollapsedUi(curEng.isCollapsed);
          }
          drawSingleFrame();
        }

        if ((demoActiveRef.current ? 60 : curEng.getTargetFps()) > 0) {
          rafIdRef.current = requestAnimationFrame(tick);
        } else {
          rafIdRef.current = null;
          drawSingleFrame();
        }
      };
      rafIdRef.current = requestAnimationFrame(tick);
    } else if (targetFps === 0 && rafIdRef.current !== null) {
      cancelAnimationFrame(rafIdRef.current);
      rafIdRef.current = null;
      drawSingleFrame();
    }
  };

  const advanceDemoClock = (eng: CapsuleMotionEngine, dtSec: number) => {
    demoClockSecRef.current = (demoClockSecRef.current + dtSec) % 18.5;
    const c = demoClockSecRef.current;
    const stage = c < 2.5 ? 0 : c < 7.0 ? 1 : c < 10.0 ? 2 : c < 13.5 ? 3 : 4;
    if (stage !== demoStageRef.current) {
      demoStageRef.current = stage;
      const nextState: CapsuleVisualState =
        stage === 0
          ? "Idle"
          : stage === 1
            ? "Listening"
            : stage === 2
              ? "Thinking"
              : stage === 3
                ? "Executing"
                : "Speaking";
      eng.setState(nextState);
    }
  };

  const startDemoLoop = () => {
    const eng = engineRef.current;
    if (!eng) return;
    demoActiveRef.current = true;
    demoClockSecRef.current = 0;
    demoStageRef.current = -1;
    eng.setState("Idle", true);
    ensureRenderLoopState();
  };

  const stopDemoAndReply = () => {
    demoActiveRef.current = false;
    spaceReplyAbortRef.current += 1;
  };

  useEffect(() => {
    const signal = new RecordedEnvelopeVoiceSignal();
    const mql = window.matchMedia("(prefers-reduced-motion: reduce)");
    const eng = new CapsuleMotionEngine(signal);
    eng.reducedMotion = mql.matches;
    const renderer = new CapsuleCanvasRenderer();

    signalRef.current = signal;
    engineRef.current = eng;
    rendererRef.current = renderer;

    const onMotionChange = (ev: MediaQueryListEvent) => {
      eng.reducedMotion = ev.matches;
      ensureRenderLoopState();
    };
    mql.addEventListener("change", onMotionChange);

    let unmounted = false;
    (async () => {
      const ctx = await invoke<LaunchContextDto>("get_launch_context");
      if (unmounted) return;

      eng.forceStaticRestPose = ctx.static_rest;
      if (ctx.frost_mode !== "simulated") {
        renderer.omitSimulatedFrostFill = true;
      }
      if (ctx.frost_mode === "css-backdrop") {
        setCssBackdropTest(true);
      }
      if (ctx.backdrop_kind === "checker") {
        backdropRef.current = "checker";
      } else if (ctx.backdrop_kind === "aurora") {
        backdropRef.current = "aurora";
      }

      drawSingleFrame();
      await nextAnimationFrame();
      const firstMark = await invoke<LifecycleMarkDto>("record_lifecycle_mark", {
        kind: "first_frame",
      });
      await nextAnimationFrame();
      const interMark = await invoke<LifecycleMarkDto>("record_lifecycle_mark", {
        kind: "interactive",
      });

      if (unmounted) return;
      ensureRenderLoopState();

      if (ctx.capture_screenshots_mode) {
        await runScreenshotCaptureSuite(eng, renderer, ctx);
        await getCurrentWindow().close();
        return;
      }

      if (ctx.bench_mode) {
        await runAutomatedBenchSuite(eng, signal, ctx, firstMark, interMark);
        await getCurrentWindow().close();
        return;
      }

      if (ctx.stress_mode) {
        await runStressSuite(eng);
        await getCurrentWindow().close();
        return;
      }

      if (ctx.bench_state) {
        await applyBenchState(eng, ctx.bench_state);
      }

      if (ctx.demo_mode) {
        startDemoLoop();
      }

      if (ctx.hold_seconds > 0) {
        await sleep(ctx.hold_seconds * 1000);
        if (!unmounted) {
          await getCurrentWindow().close();
        }
      }
    })();

    return () => {
      unmounted = true;
      mql.removeEventListener("change", onMotionChange);
      if (rafIdRef.current !== null) {
        cancelAnimationFrame(rafIdRef.current);
        rafIdRef.current = null;
      }
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const applyBenchState = async (eng: CapsuleMotionEngine, stateName: string) => {
    const win = getCurrentWindow();
    switch (stateName) {
      case "static-rest":
        eng.forceStaticRestPose = true;
        eng.resetToExactRestPose();
        break;
      case "calm-idle":
      case "expanded":
        eng.forceStaticRestPose = false;
        eng.setCollapsed(false);
        eng.setState("Idle", true);
        break;
      case "hidden":
        eng.completeHideImmediate();
        ensureRenderLoopState();
        await win.hide();
        break;
      case "listening":
        eng.setState("Listening", true);
        break;
      case "thinking":
        eng.setState("Thinking", true);
        break;
      case "speaking":
        eng.setState("Speaking", true);
        break;
      case "executing":
        eng.setState("Executing", true);
        break;
      case "gaming":
        if (!eng.gamingSwitchOn) {
          eng.toggleGamingSwitch();
          setGamingChecked(eng.gamingSwitchOn);
        }
        eng.setState("Speaking", true);
        break;
    }
    drawSingleFrame();
    ensureRenderLoopState();
  };

  const runAutomatedBenchSuite = async (
    eng: CapsuleMotionEngine,
    signal: RecordedEnvelopeVoiceSignal,
    ctx: LaunchContextDto,
    firstMark: LifecycleMarkDto,
    interMark: LifecycleMarkDto,
  ) => {
    const win = getCurrentWindow();

    // 1. Deterministic motion parity table at fixed timestamps (Section 9.8)
    const parityCases: Array<[CapsuleVisualState, number]> = [
      ["Idle", 0.0],
      ["Idle", 1.0],
      ["Listening", 0.5],
      ["Listening", 2.5],
      ["Thinking", 0.6],
      ["Speaking", 1.5],
      ["Speaking", 4.0],
      ["Executing", 1.0],
      ["Error", 0.4],
    ];

    const paritySnapshots = parityCases.map(([st, dur]) => {
      const probe = new CapsuleMotionEngine(signal);
      probe.setState(st, true);
      const fixedDt = 1.0 / 60.0;
      const steps = Math.round(dur / fixedDt);
      for (let s = 0; s < steps; s++) probe.step(fixedDt);
      if (steps === 0 && st !== "Idle") probe.step(0.0);
      return {
        state: st,
        t_sec: Math.round(dur * 10000) / 10000,
        bars: probe.barHeights.map(round3),
        orb_scale: Math.round(probe.orbScale * 10000) / 10000,
        wave_v0_mid_end: [
          Math.round(probe.wavePoints[0].v * 10000) / 10000,
          Math.round(probe.wavePoints[5].v * 10000) / 10000,
          Math.round(probe.wavePoints[10].v * 10000) / 10000,
        ],
      };
    });

    // 2. Show & Hide latency (35 iterations)
    const hideLatenciesMs: number[] = [];
    const showLatenciesMs: number[] = [];
    let ticksWhileHidden = 0;

    for (let i = 0; i < 35; i++) {
      const t0 = performance.now();
      eng.completeHideImmediate();
      ensureRenderLoopState();
      await win.hide();
      const t1 = performance.now();
      hideLatenciesMs.push(round3(t1 - t0));

      if (i === 0) {
        const beforeTicks = frameTickCountRef.current;
        await sleep(120);
        ticksWhileHidden = frameTickCountRef.current - beforeTicks;
      } else {
        await sleep(15);
      }

      const s0 = performance.now();
      await win.show();
      eng.beginShow();
      eng.step(0.26);
      drawSingleFrame();
      await nextAnimationFrame();
      const s1 = performance.now();
      showLatenciesMs.push(round3(s1 - s0));
      await sleep(15);
    }

    // 3. Collapse & Expand latency (35 iterations)
    const collapseLatenciesMs: number[] = [];
    const expandLatenciesMs: number[] = [];
    for (let i = 0; i < 35; i++) {
      const c0 = performance.now();
      eng.setCollapsed(true);
      eng.step(0.28);
      setIsCollapsedUi(true);
      drawSingleFrame();
      await nextAnimationFrame();
      const c1 = performance.now();
      collapseLatenciesMs.push(round3(c1 - c0));

      const e0 = performance.now();
      eng.setCollapsed(false);
      eng.step(0.28);
      setIsCollapsedUi(false);
      drawSingleFrame();
      await nextAnimationFrame();
      const e1 = performance.now();
      expandLatenciesMs.push(round3(e1 - e0));
    }

    // 4. Active 60 fps cadence sampling across Listening / Thinking / Speaking
    activeFrameIntervalsRef.current = [];
    eng.setState("Listening");
    ensureRenderLoopState();
    await sleep(700);
    eng.setState("Thinking");
    await sleep(500);
    eng.setState("Speaking");
    await sleep(700);

    // 5. Verify Static Idle (>15 s) zero-tick quiescence
    eng.resetToExactRestPose();
    for (let s = 0; s < 155; s++) eng.step(0.1);
    ensureRenderLoopState();
    const ticksBeforeStatic = frameTickCountRef.current;
    await sleep(250);
    const ticksDuringStaticRest = frameTickCountRef.current - ticksBeforeStatic;

    const payload = {
      candidate: "tauri2-react-ts",
      executed_at_utc: new Date().toISOString(),
      process_entry_utc_ms: ctx.process_entry_utc_ms,
      first_frame_utc_ms: firstMark.utc_ms,
      interactive_utc_ms: interMark.utc_ms,
      internal_start_to_first_frame_ms: firstMark.elapsed_from_entry_ms,
      internal_start_to_interactive_ms: interMark.elapsed_from_entry_ms,
      frost_mode: ctx.frost_mode,
      native_backdrop_status: ctx.native_backdrop_status,
      zero_tick_verification: {
        ticks_while_hidden_120ms: ticksWhileHidden,
        ticks_during_static_rest_250ms: ticksDuringStaticRest,
        render_loop_attached_at_static_rest: rafIdRef.current !== null,
      },
      latencies_ms: {
        show: summarize(showLatenciesMs),
        hide: summarize(hideLatenciesMs),
        collapse: summarize(collapseLatenciesMs),
        expand: summarize(expandLatenciesMs),
      },
      active_frame_intervals_ms: summarize(activeFrameIntervalsRef.current),
      motion_parity_snapshots: paritySnapshots,
    };

    await invoke("write_host_report", {
      reportKind: "bench",
      jsonPayload: JSON.stringify(payload, null, 2),
    });
  };

  const runStressSuite = async (eng: CapsuleMotionEngine) => {
    const win = getCurrentWindow();
    const jsHeapBefore =
      (performance as unknown as { memory?: { usedJSHeapSize: number } }).memory
        ?.usedJSHeapSize ?? 0;

    for (let i = 0; i < 20; i++) {
      eng.completeHideImmediate();
      ensureRenderLoopState();
      await win.hide();
      await sleep(15);

      await win.show();
      eng.beginShow();
      eng.step(0.26);
      drawSingleFrame();
      await nextAnimationFrame();
      await sleep(15);
    }

    for (let i = 0; i < 20; i++) {
      eng.setCollapsed(true);
      eng.step(0.28);
      setIsCollapsedUi(true);
      drawSingleFrame();
      await nextAnimationFrame();
      await sleep(15);

      eng.setCollapsed(false);
      eng.step(0.28);
      setIsCollapsedUi(false);
      drawSingleFrame();
      await nextAnimationFrame();
      await sleep(15);
    }

    const seq: CapsuleVisualState[] = [
      "Listening",
      "Thinking",
      "Speaking",
      "Error",
      "Idle",
      "Listening",
      "Speaking",
      "Paused",
      "Thinking",
      "Idle",
    ];
    for (const st of seq) {
      eng.setState(st);
      ensureRenderLoopState();
      await sleep(90);
    }

    const jsHeapAfter =
      (performance as unknown as { memory?: { usedJSHeapSize: number } }).memory
        ?.usedJSHeapSize ?? 0;
    const growthPct =
      jsHeapBefore > 0 ? ((jsHeapAfter - jsHeapBefore) * 100.0) / jsHeapBefore : 0.0;
    const visibleAtEnd = await win.isVisible();

    const report = {
      candidate: "tauri2-react-ts",
      executed_at_utc: new Date().toISOString(),
      show_hide_cycles: 20,
      collapse_expand_cycles: 20,
      state_transitions: 10,
      window_visible_at_end: visibleAtEnd,
      is_collapsed_at_end: eng.isCollapsed,
      js_heap_bytes_before: jsHeapBefore,
      js_heap_bytes_after: jsHeapAfter,
      growth_percent: Math.round(growthPct * 100) / 100,
      crashed: false,
    };

    await invoke("write_host_report", {
      reportKind: "stress",
      jsonPayload: JSON.stringify(report, null, 2),
    });
  };

  const runScreenshotCaptureSuite = async (
    eng: CapsuleMotionEngine,
    renderer: CapsuleCanvasRenderer,
    ctx: LaunchContextDto,
  ) => {
    if (rafIdRef.current !== null) {
      cancelAnimationFrame(rafIdRef.current);
      rafIdRef.current = null;
    }
    const dpr = window.devicePixelRatio || 1;

    // For native frost modes (acrylic / mica / css-backdrop), just hold visible for external BitBlt if hold_seconds > 0
    if (ctx.frost_mode !== "simulated") {
      eng.resetToExactRestPose();
      renderer.forceOrbRefresh();
      drawSingleFrame();
      await sleep(Math.max(400, ctx.hold_seconds * 1000));
      return;
    }

    const captureOne = async (
      fileName: string,
      backdrop: BackdropKind,
      configure: () => void,
      includeFocusRing = false,
      alsoExact = false,
    ) => {
      eng.resetToExactRestPose();
      eng.setCollapsed(false);
      eng.step(0.3);
      eng.setSecondaryRevealed(false);
      eng.step(0.2);
      eng.resetToExactRestPose();

      configure();
      renderer.forceOrbRefresh();
      const bytes = await renderer.exportCroppedPngBytes(
        eng,
        dpr,
        backdrop,
        false,
        includeFocusRing,
      );
      await invoke("save_screenshot_png", {
        fileName,
        pngBytes: Array.from(bytes),
      });

      if (alsoExact) {
        const exactBytes = await renderer.exportCroppedPngBytes(eng, dpr, backdrop, true, false);
        await invoke("save_screenshot_png", {
          fileName: "01_idle_rest_exact220x68.png",
          pngBytes: Array.from(exactBytes),
        });
      }
    };

    await captureOne("01_idle_rest.png", "aurora", () => {}, false, true);
    await captureOne(
      "02_hover_focus.png",
      "aurora",
      () => {
        eng.setSecondaryRevealed(true);
        eng.setHouseScaleTarget(1.06);
        for (let i = 0; i < 12; i++) eng.step(1.0 / 60.0);
      },
      true,
    );
    await captureOne("03_expanded.png", "aurora", () => {});
    await captureOne("04_collapsed.png", "aurora", () => {
      eng.setCollapsed(true);
      for (let i = 0; i < 20; i++) eng.step(1.0 / 60.0);
    });
    await captureOne("05_listening.png", "aurora", () => {
      eng.setState("Listening", true);
      for (let i = 0; i < 75; i++) eng.step(1.0 / 60.0);
    });
    await captureOne("06_thinking.png", "aurora", () => {
      eng.setState("Thinking", true);
      for (let i = 0; i < 42; i++) eng.step(1.0 / 60.0);
    });
    await captureOne("07_speaking.png", "aurora", () => {
      eng.setState("Speaking", true);
      for (let i = 0; i < 90; i++) eng.step(1.0 / 60.0);
    });
    await captureOne("08_executing.png", "aurora", () => {
      eng.setState("Executing", true);
      for (let i = 0; i < 60; i++) eng.step(1.0 / 60.0);
    });
    await captureOne("09_error_paused.png", "aurora", () => {
      eng.setState("Paused", true);
      eng.step(0.05);
    });
    await captureOne("10_transparency_checker.png", "checker", () => {});

    const strips: Array<[string, CapsuleVisualState, number[]]> = [
      ["strip_listening", "Listening", [30, 54, 75, 102]],
      ["strip_thinking", "Thinking", [18, 36, 54, 72]],
      ["strip_executing", "Executing", [20, 45, 70, 95]],
      ["strip_speaking", "Speaking", [36, 66, 90, 120]],
    ];

    for (const [prefix, st, frameSteps] of strips) {
      for (let f = 0; f < frameSteps.length; f++) {
        const targetSteps = frameSteps[f];
        await captureOne(`${prefix}_f${f + 1}.png`, "aurora", () => {
          eng.setState(st, true);
          for (let s = 0; s < targetSteps; s++) eng.step(1.0 / 60.0);
        });
      }
    }
  };

  // Global keyboard shortcuts matching WPF MainWindow.xaml.cs
  useEffect(() => {
    const onKeyDown = async (e: KeyboardEvent) => {
      const eng = engineRef.current;
      if (!eng) return;

      if (e.altKey) {
        const win = getCurrentWindow();
        const pos = await win.outerPosition();
        const dpr = window.devicePixelRatio || 1;
        const step = Math.round(16 * dpr);
        if (e.key === "ArrowLeft") {
          e.preventDefault();
          await win.setPosition(new PhysicalPosition(pos.x - step, pos.y));
          return;
        }
        if (e.key === "ArrowRight") {
          e.preventDefault();
          await win.setPosition(new PhysicalPosition(pos.x + step, pos.y));
          return;
        }
        if (e.key === "ArrowUp") {
          e.preventDefault();
          await win.setPosition(new PhysicalPosition(pos.x, pos.y - step));
          return;
        }
        if (e.key === "ArrowDown") {
          e.preventDefault();
          await win.setPosition(new PhysicalPosition(pos.x, pos.y + step));
          return;
        }
      }

      if (e.key === "1") {
        stopDemoAndReply();
        eng.setState("Idle");
        ensureRenderLoopState();
      } else if (e.key === "2") {
        stopDemoAndReply();
        eng.setState("Listening");
        ensureRenderLoopState();
      } else if (e.key === "3") {
        stopDemoAndReply();
        eng.setState("Thinking");
        ensureRenderLoopState();
      } else if (e.key === "4") {
        stopDemoAndReply();
        eng.setState("Speaking");
        ensureRenderLoopState();
      } else if (e.key === "5" || e.code === "Digit5") {
        stopDemoAndReply();
        eng.setState(e.shiftKey ? "Paused" : "Error");
        ensureRenderLoopState();
      } else if (e.key === "6" || e.code === "Digit6" || e.key === "e" || e.key === "E") {
        stopDemoAndReply();
        eng.setState("Executing");
        ensureRenderLoopState();
      } else if (e.key === "s" || e.key === "S") {
        stopDemoAndReply();
        eng.setState("Speaking");
        ensureRenderLoopState();
      } else if (e.key === "d" || e.key === "D") {
        stopDemoAndReply();
        startDemoLoop();
      } else if (e.code === "Space" && document.activeElement?.tagName !== "BUTTON") {
        e.preventDefault();
        if (!spaceHeldRef.current) {
          spaceHeldRef.current = true;
          stopDemoAndReply();
          eng.setState("Listening");
          ensureRenderLoopState();
        }
      } else if (e.key === "Escape") {
        if (popoverText !== null) {
          setPopoverText(null);
        } else {
          await getCurrentWindow().close();
        }
      }
    };

    const onKeyUp = async (e: KeyboardEvent) => {
      const eng = engineRef.current;
      if (!eng) return;
      if (e.code === "Space" && spaceHeldRef.current) {
        spaceHeldRef.current = false;
        e.preventDefault();
        const token = ++spaceReplyAbortRef.current;
        eng.setState("Thinking");
        ensureRenderLoopState();
        await sleep(2000);
        if (spaceReplyAbortRef.current !== token) return;
        eng.setState("Speaking");
        ensureRenderLoopState();
        await sleep(5000);
        if (spaceReplyAbortRef.current !== token) return;
        eng.setState("Idle");
        ensureRenderLoopState();
      }
    };

    window.addEventListener("keydown", onKeyDown);
    window.addEventListener("keyup", onKeyUp);
    return () => {
      window.removeEventListener("keydown", onKeyDown);
      window.removeEventListener("keyup", onKeyUp);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [popoverText]);

  const onStageMouseDown = async (e: React.MouseEvent<HTMLDivElement>) => {
    if ((e.target as HTMLElement).tagName === "BUTTON") return;
    if (e.button === 0) {
      try {
        await getCurrentWindow().startDragging();
      } catch {
        // Ignore drag errors if window unfocused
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
        ensureRenderLoopState();
      }}
      onMouseLeave={() => {
        pointerInsideRef.current = false;
        const activeId = document.activeElement?.id ?? "";
        if (!activeId.startsWith("sec-")) {
          engineRef.current?.setSecondaryRevealed(false);
          ensureRenderLoopState();
        }
      }}
      onMouseDown={onStageMouseDown}
    >
      {cssBackdropTest && <div className="orbit-css-backdrop-pill" aria-hidden="true" />}
      <canvas ref={canvasRef} className="orbit-canvas" aria-hidden="true" />

      {!isCollapsedUi && (
        <button
          type="button"
          className="orbit-hit-btn"
          style={{ left: 35.3, top: 38.8, width: 32, height: 32 }}
          aria-label="Open Mission Control (mock)"
          title="Mission Control (mock)"
          onMouseEnter={() => {
            engineRef.current?.setHouseScaleTarget(1.06);
            ensureRenderLoopState();
          }}
          onMouseLeave={() => {
            engineRef.current?.setHouseScaleTarget(1.0);
            ensureRenderLoopState();
          }}
          onMouseDown={() => {
            engineRef.current?.setHouseScaleTarget(0.94);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setHouseScaleTarget(1.06);
            ensureRenderLoopState();
          }}
          onClick={() =>
            setPopoverText((p) => (p ? null : "Mock Mission Control · Local only"))
          }
        />
      )}

      <button
        type="button"
        className="orbit-hit-btn"
        style={{ left: 84.5, top: 35.0, width: 38.5, height: 38.5, borderRadius: 20 }}
        aria-label="ORBIT voice orb — press Space to talk or D for demo (mock)"
        title="ORBIT Orb (1=Idle · 2=Listen · 3=Think · 4=Speak · 5=Error · 6/E=Exec · D=Demo)"
        onClick={() => {
          const eng = engineRef.current;
          if (eng?.isCollapsed) {
            eng.setCollapsed(false);
            setIsCollapsedUi(false);
            ensureRenderLoopState();
          }
        }}
      />

      {!isCollapsedUi && (
        <button
          type="button"
          role="switch"
          aria-checked={micChecked}
          aria-label="Microphone and wake word (mock)"
          title="Microphone / Wake Word (mock)"
          className="orbit-hit-btn"
          style={{ left: 192.3, top: 40.3, width: 30, height: 14 }}
          onMouseDown={() => {
            engineRef.current?.setSwitchPressed(true, true);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setSwitchPressed(true, false);
            ensureRenderLoopState();
          }}
          onClick={() => {
            const eng = engineRef.current;
            if (!eng) return;
            eng.toggleMicSwitch();
            setMicChecked(eng.micSwitchOn);
            ensureRenderLoopState();
          }}
        />
      )}

      {!isCollapsedUi && (
        <button
          type="button"
          role="switch"
          aria-checked={gamingChecked}
          aria-label="Gaming Mode (mock)"
          title="Gaming Mode (mock)"
          className="orbit-hit-btn"
          style={{ left: 192.3, top: 54.4, width: 30, height: 14 }}
          onMouseDown={() => {
            engineRef.current?.setSwitchPressed(false, true);
            ensureRenderLoopState();
          }}
          onMouseUp={() => {
            engineRef.current?.setSwitchPressed(false, false);
            ensureRenderLoopState();
          }}
          onClick={() => {
            const eng = engineRef.current;
            if (!eng) return;
            eng.toggleGamingSwitch();
            setGamingChecked(eng.gamingSwitchOn);
            ensureRenderLoopState();
          }}
        />
      )}

      <button
        id="sec-settings"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase, top: 2, width: 20, height: 16 }}
        aria-label="Settings (mock)"
        title="Mock status popover"
        onFocus={() => {
          engineRef.current?.setSecondaryRevealed(true);
          ensureRenderLoopState();
        }}
        onBlur={() => {
          if (!pointerInsideRef.current) {
            engineRef.current?.setSecondaryRevealed(false);
            ensureRenderLoopState();
          }
        }}
        onClick={() => {
          const eng = engineRef.current;
          if (!eng) return;
          setPopoverText((p) =>
            p
              ? null
              : `${eng.currentState} · Mic=${eng.micSwitchOn ? "ON" : "OFF"} · Game=${eng.gamingSwitchOn ? "ON" : "OFF"}`,
          );
        }}
      />

      <button
        id="sec-collapse"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase + 20, top: 2, width: 20, height: 16 }}
        aria-label={isCollapsedUi ? "Expand capsule" : "Collapse capsule"}
        title="Collapse / Expand capsule"
        onFocus={() => {
          engineRef.current?.setSecondaryRevealed(true);
          ensureRenderLoopState();
        }}
        onBlur={() => {
          if (!pointerInsideRef.current) {
            engineRef.current?.setSecondaryRevealed(false);
            ensureRenderLoopState();
          }
        }}
        onClick={() => {
          const eng = engineRef.current;
          if (!eng) return;
          setPopoverText(null);
          eng.setCollapsed(!eng.isCollapsed);
          setIsCollapsedUi(eng.isCollapsed);
          ensureRenderLoopState();
        }}
      />

      <button
        id="sec-hide"
        type="button"
        className="orbit-hit-btn"
        style={{ left: secLeftBase + 40, top: 2, width: 20, height: 16 }}
        aria-label="Hide capsule (restores after 2 seconds)"
        title="Hide capsule (auto-restores in 2s)"
        onFocus={() => {
          engineRef.current?.setSecondaryRevealed(true);
          ensureRenderLoopState();
        }}
        onBlur={() => {
          if (!pointerInsideRef.current) {
            engineRef.current?.setSecondaryRevealed(false);
            ensureRenderLoopState();
          }
        }}
        onClick={async () => {
          const eng = engineRef.current;
          if (!eng) return;
          setPopoverText(null);
          const win = getCurrentWindow();
          eng.beginHide();
          ensureRenderLoopState();
          await sleep(190);
          eng.completeHideImmediate();
          ensureRenderLoopState();
          await win.hide();

          await sleep(2000);
          await win.show();
          eng.beginShow();
          ensureRenderLoopState();
        }}
      />

      {popoverText && <div className="orbit-mock-popover">{popoverText}</div>}
    </div>
  );
}

export default App;
