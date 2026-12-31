import { useEffect, useState } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import {
  isValidShellSnapshot,
  OrbitVisualState,
  ShellRuntimeSnapshot,
} from "./types";
import "./ShellWindows.css";

const DEMO_STATES: Array<{ id: OrbitVisualState; label: string }> = [
  { id: "idle", label: "Idle" },
  { id: "listening", label: "Listening (Preview)" },
  { id: "thinking", label: "Thinking (Preview)" },
  { id: "speaking", label: "Speaking (Preview)" },
  { id: "executing", label: "Executing (Preview)" },
  { id: "blocked", label: "Blocked / Error (Preview)" },
];

export function MissionControlView() {
  const [snap, setSnap] = useState<ShellRuntimeSnapshot | null>(null);
  const [feedback, setFeedback] = useState<{ kind: "info" | "error"; text: string } | null>(
    null,
  );

  useEffect(() => {
    document.documentElement.classList.add("orbit-panel-mode");
    let unlisten: (() => void) | null = null;
    let unmounted = false;

    (async () => {
      const initial = await invoke<ShellRuntimeSnapshot>("get_shell_snapshot");
      if (!unmounted && isValidShellSnapshot(initial)) {
        setSnap(initial);
      }
      unlisten = await listen<unknown>("orbit://shell-snapshot", (ev) => {
        if (!unmounted && isValidShellSnapshot(ev.payload)) {
          setSnap(ev.payload);
        }
      });
    })();

    return () => {
      unmounted = true;
      document.documentElement.classList.remove("orbit-panel-mode");
      if (unlisten) unlisten();
    };
  }, []);

  const triggerPreviewState = async (st: OrbitVisualState) => {
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("request_demo_visual_state", {
        visualState: st,
      });
      setSnap(updated);
      setFeedback({
        kind: "info",
        text:
          st === "idle"
            ? "Capsule returned to default Idle state."
            : `Previewing '${st}' visual state on capsule (simulated envelope only; no live voice or task engine).`,
      });
    } catch (err) {
      setFeedback({ kind: "error", text: String(err) });
    }
  };

  const probeIpc = async () => {
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("ping_core_ipc");
      setSnap(updated);
      setFeedback({
        kind: updated.ipc.connected ? "info" : "error",
        text: updated.ipc.connected
          ? `Named Pipe Ping succeeded in ${updated.ipc.last_ping_rtt_ms ?? 0} ms (${updated.ipc.last_core_message ?? "ack"}).`
          : `Core IPC stub offline: ${updated.ipc.last_error ?? "disconnected"}`,
      });
    } catch (err) {
      setFeedback({ kind: "error", text: String(err) });
    }
  };

  return (
    <div className="orbit-win-shell">
      <header className="orbit-win-header">
        <div className="orbit-win-title-group">
          <h1>ORBIT — Mission Control</h1>
          <p className="orbit-win-subtitle">
            Phase 0 (P0-07) Persistent Desktop Shell Foundation · Read &amp; Intent Surface Only
          </p>
        </div>
        <div style={{ display: "flex", gap: 8, alignItems: "center" }}>
          <span className={`orbit-badge ${snap?.gaming_mode ? "warn" : "ok"}`}>
            {snap?.gaming_mode ? "Gaming Mode (D-021)" : `Shell: ${snap?.lifecycle_state ?? "..."}`}
          </span>
          <button
            type="button"
            className="orbit-btn primary"
            onClick={() => void invoke("open_settings")}
          >
            Settings
          </button>
          <button
            type="button"
            className="orbit-btn"
            onClick={() => void getCurrentWindow().close()}
          >
            Close Window
          </button>
        </div>
      </header>

      <div className="orbit-grid-2">
        <section className="orbit-card" aria-label="Shell runtime status">
          <h2>Shell Lifecycle &amp; Capsule</h2>
          <div className="orbit-kv-list">
            <span className="orbit-kv-key">Lifecycle State</span>
            <span className="orbit-kv-val">{snap?.lifecycle_state ?? "Loading..."}</span>

            <span className="orbit-kv-key">Capsule Visibility</span>
            <span className="orbit-kv-val">
              {snap?.capsule_visible
                ? snap.capsule_collapsed
                  ? "Visible (Collapsed Ø48 Pod)"
                  : "Visible (Expanded 220×68 Pill)"
                : snap?.fullscreen_suppressed
                  ? "Suppressed (Fullscreen App Active)"
                  : "Hidden in System Tray"}
            </span>

            <span className="orbit-kv-key">Position &amp; DPI</span>
            <span className="orbit-kv-val">
              {snap ? `(${snap.capsule_x}, ${snap.capsule_y}) px @ ${snap.capsule_dpi} DPI` : "..."}
            </span>

            <span className="orbit-kv-key">Gaming Mode (D-021)</span>
            <span className="orbit-kv-val">
              {snap?.gaming_mode ? "ON (Capsule suppressed by default)" : "OFF"}
            </span>

            <span className="orbit-kv-key">Global Shortcut</span>
            <span className="orbit-kv-val">
              {snap
                ? `${snap.shortcut.configured_shortcut} (${snap.shortcut.is_registered ? "Registered" : "CONFLICT / FAILED"})`
                : "..."}
            </span>

            <span className="orbit-kv-key">WebView2 TrySuspend</span>
            <span className="orbit-kv-val">
              {snap
                ? `${snap.webview_suspend.successes}/${snap.webview_suspend.attempts} ok · Suspended=${snap.webview_suspend.is_currently_suspended ? "Yes" : "No"}${
                    snap.webview_suspend.last_resume_latency_ms !== null
                      ? ` · Resume=${snap.webview_suspend.last_resume_latency_ms} ms`
                      : ""
                  }`
                : "..."}
            </span>
          </div>

          <div className="orbit-btn-row">
            <button
              type="button"
              className="orbit-btn"
              onClick={() => void invoke("set_capsule_visibility", { visible: true })}
            >
              Show Capsule
            </button>
            <button
              type="button"
              className="orbit-btn"
              onClick={() => void invoke("set_capsule_visibility", { visible: false })}
            >
              Hide Capsule
            </button>
            <button
              type="button"
              className="orbit-btn"
              onClick={() =>
                void invoke("set_gaming_mode", { enabled: !(snap?.gaming_mode ?? false) })
              }
            >
              {snap?.gaming_mode ? "Exit Gaming Mode" : "Enter Gaming Mode"}
            </button>
            <button
              type="button"
              className="orbit-btn"
              onClick={() => void invoke("restore_default_capsule_position")}
            >
              Reset Capsule Position
            </button>
          </div>
        </section>

        <section className="orbit-card" aria-label=".NET 10 Local IPC Status">
          <h2>.NET 10 Core Named Pipe IPC</h2>
          <div className="orbit-kv-list">
            <span className="orbit-kv-key">Connection</span>
            <span className="orbit-kv-val">
              <span className={`orbit-badge ${snap?.ipc.connected ? "ok" : "warn"}`}>
                {snap?.ipc.connected ? "Connected (.NET 10 Stub)" : "Offline (Shell Standalone)"}
              </span>
            </span>

            <span className="orbit-kv-key">Named Pipe</span>
            <span className="orbit-kv-val">{snap?.ipc.pipe_name ?? "..."}</span>

            <span className="orbit-kv-key">Last RTT / Sent</span>
            <span className="orbit-kv-val">
              {snap?.ipc.last_ping_rtt_ms !== null && snap?.ipc.last_ping_rtt_ms !== undefined
                ? `${snap.ipc.last_ping_rtt_ms} ms (${snap.ipc.messages_sent} messages)`
                : `N/A (${snap?.ipc.messages_sent ?? 0} messages)`}
            </span>

            <span className="orbit-kv-key">Last Response</span>
            <span className="orbit-kv-val">
              {snap?.ipc.last_core_message ?? snap?.ipc.last_error ?? "None"}
            </span>

            <span className="orbit-kv-key">Authority Model</span>
            <span className="orbit-kv-val">
              Intents only (Policy Broker owns all authorization; D-006 enforced)
            </span>
          </div>

          <div className="orbit-btn-row">
            <button type="button" className="orbit-btn primary" onClick={() => void probeIpc()}>
              Ping .NET 10 Named Pipe
            </button>
          </div>
        </section>
      </div>

      <section className="orbit-card" style={{ marginBottom: 14 }} aria-label="Orb state preview">
        <h2>Capsule Visual State Preview (Demo Only — No Live Voice/AI Engine)</h2>
        <p style={{ margin: "0 0 8px", fontSize: 12, color: "#cbd5e1" }}>
          Current state: <strong>{snap?.visual_state ?? "idle"}</strong> (source:{" "}
          <code>{snap?.visual_state_source ?? "shell_default"}</code>). Preview controls drive the
          capsule renderer only; <code>guardian</code> is restricted to authorized Policy Broker
          sources.
        </p>
        <div className="orbit-btn-row">
          {DEMO_STATES.map((item) => (
            <button
              key={item.id}
              type="button"
              className={`orbit-btn ${snap?.visual_state === item.id ? "active" : ""}`}
              onClick={() => void triggerPreviewState(item.id)}
            >
              {item.label}
            </button>
          ))}
          <button
            type="button"
            className="orbit-btn"
            onClick={() => void triggerPreviewState("guardian")}
            title="Verifies that untrusted UI requests for 'guardian' are deterministically rejected"
          >
            Verify Guardian Authority Gate
          </button>
        </div>
        {feedback && <div className={`orbit-alert ${feedback.kind}`}>{feedback.text}</div>}
      </section>

      <section className="orbit-card" aria-label="Subsystem readiness">
        <h2>ORBIT Subsystem Availability (P0-07 Honesty Boundary)</h2>
        <table className="orbit-engine-table">
          <thead>
            <tr>
              <th>Subsystem</th>
              <th>P0-07 Status</th>
              <th>Notes</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <td>Desktop Shell, Tray, Single-Instance, WS_EX_NOACTIVATE</td>
              <td>
                <span className="orbit-badge ok">Operational</span>
              </td>
              <td>Closing Mission Control or Capsule keeps ORBIT resident in the System Tray.</td>
            </tr>
            <tr>
              <td>Wake Word, Microphone Capture, VAD &amp; Local ASR</td>
              <td>
                <span className="orbit-badge warn">Not Connected (P0-07)</span>
              </td>
              <td>
                Mic preference ({snap?.voice_input_requested ? "ON" : "OFF"}) is stored; zero
                microphone APIs are opened in P0-07.
              </td>
            </tr>
            <tr>
              <td>Speech Synthesis (TTS) &amp; Cloud/Local AI Orchestration</td>
              <td>
                <span className="orbit-badge warn">Not Connected (P0-07)</span>
              </td>
              <td>Deferred to approved integration phases after Phase 0 gate G0.</td>
            </tr>
            <tr>
              <td>Policy Broker, R3 Approvals (D-006) &amp; Emergency Stop</td>
              <td>
                <span className="orbit-badge info">Independent (.NET 10)</span>
              </td>
              <td>
                UI cannot authorize side effects or approve R3; Emergency Stop
                (Ctrl+Alt+Backspace) remains independent of UI lifecycle.
              </td>
            </tr>
          </tbody>
        </table>
      </section>
    </div>
  );
}
