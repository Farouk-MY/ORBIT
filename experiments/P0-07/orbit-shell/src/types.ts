import { CapsuleVisualState } from "./capsuleMotionEngine";

/**
 * Typed orb state contract required by Part E2.
 * Separates demo preview states from real authorized engine states.
 */
export type OrbitVisualState =
  | "idle"
  | "listening"
  | "thinking"
  | "speaking"
  | "executing"
  | "guardian"
  | "blocked";

export type VisualStateSource =
  | "shell_default"
  | "demo_preview"
  | "core_ipc_authorized";

export type ShellLifecycleState =
  | "Stopped"
  | "Starting"
  | "RunningVisible"
  | "RunningCollapsed"
  | "RunningHidden"
  | "Suspending"
  | "Suspended"
  | "Resuming"
  | "ShuttingDown";

export interface ShortcutRuntimeStatus {
  configured_shortcut: string;
  is_registered: boolean;
  status_kind: string;
  last_error: string | null;
  trigger_count: number;
}

export interface WebViewSuspendSnapshot {
  attempts: number;
  successes: number;
  failures: number;
  is_currently_suspended: boolean;
  last_attempt_utc_ms: number;
  last_hresult_ok: boolean | null;
  last_is_successful: boolean | null;
  last_resume_latency_ms: number | null;
  last_show_latency_ms: number | null;
  last_hide_latency_ms: number | null;
  last_detail: string;
}

export interface IpcRuntimeStatus {
  pipe_name: string;
  connected: boolean;
  last_ping_rtt_ms: number | null;
  messages_sent: number;
  rejections_received: number;
  last_core_message: string | null;
  last_error: string | null;
}

export interface ShellRuntimeSnapshot {
  pid: number;
  capsule_hwnd: number;
  ex_style_hex: string;
  process_entry_utc_ms: number;
  snapshot_utc_ms: number;
  startup_to_first_frame_ms: number | null;
  startup_to_interactive_ms: number | null;
  lifecycle_state: ShellLifecycleState;
  capsule_visible: boolean;
  capsule_collapsed: boolean;
  capsule_x: number;
  capsule_y: number;
  capsule_dpi: number;
  visual_state: OrbitVisualState;
  visual_state_source: VisualStateSource;
  voice_input_requested: boolean;
  voice_engine_status: string;
  gaming_mode: boolean;
  hide_capsule_in_gaming_mode: boolean;
  suppress_on_fullscreen: boolean;
  fullscreen_suppressed: boolean;
  fullscreen_kind: string;
  autostart_enabled: boolean;
  mission_control_open: boolean;
  settings_open: boolean;
  second_instance_activations: number;
  last_second_instance_args: string[];
  shortcut: ShortcutRuntimeStatus;
  webview_suspend: WebViewSuspendSnapshot;
  ipc: IpcRuntimeStatus;
  status_banner: string | null;
}

const VALID_VISUAL_STATES: ReadonlySet<string> = new Set([
  "idle",
  "listening",
  "thinking",
  "speaking",
  "executing",
  "guardian",
  "blocked",
]);

/**
 * Validates incoming event payloads from the native host before applying UI state (Part E2 & Part N).
 */
export function isValidShellSnapshot(candidate: unknown): candidate is ShellRuntimeSnapshot {
  if (!candidate || typeof candidate !== "object") return false;
  const obj = candidate as Record<string, unknown>;
  if (typeof obj.pid !== "number" || typeof obj.capsule_visible !== "boolean") return false;
  if (typeof obj.visual_state !== "string" || !VALID_VISUAL_STATES.has(obj.visual_state)) {
    return false;
  }
  // Extra defense-in-depth: never render "guardian" unless source is core_ipc_authorized.
  if (obj.visual_state === "guardian" && obj.visual_state_source !== "core_ipc_authorized") {
    return false;
  }
  return true;
}

export function mapOrbitStateToCanvasState(state: OrbitVisualState): CapsuleVisualState {
  switch (state) {
    case "idle":
      return "Idle";
    case "listening":
      return "Listening";
    case "thinking":
      return "Thinking";
    case "speaking":
      return "Speaking";
    case "executing":
      return "Executing";
    case "guardian":
      return "Guardian";
    case "blocked":
      return "Error";
  }
}
