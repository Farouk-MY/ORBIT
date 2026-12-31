import { useEffect, useState } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import { isValidShellSnapshot, ShellRuntimeSnapshot } from "./types";
import "./ShellWindows.css";

export function SettingsView() {
  const [snap, setSnap] = useState<ShellRuntimeSnapshot | null>(null);
  const [shortcutDraft, setShortcutDraft] = useState("Ctrl+Alt+O");
  const [statusMsg, setStatusMsg] = useState<{ kind: "info" | "error"; text: string } | null>(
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
        setShortcutDraft(initial.shortcut.configured_shortcut);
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

  const applyShortcut = async (candidate?: string) => {
    const target = (candidate ?? shortcutDraft).trim();
    setShortcutDraft(target);
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("update_global_shortcut", {
        shortcut: target,
      });
      setSnap(updated);
      setStatusMsg({
        kind: "info",
        text: `Global shortcut '${updated.shortcut.configured_shortcut}' registered cleanly.`,
      });
    } catch (err) {
      const refreshed = await invoke<ShellRuntimeSnapshot>("get_shell_snapshot");
      if (isValidShellSnapshot(refreshed)) setSnap(refreshed);
      setStatusMsg({ kind: "error", text: String(err) });
    }
  };

  const toggleAutostart = async (next: boolean) => {
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("set_autostart_enabled", {
        enabled: next,
      });
      setSnap(updated);
      setStatusMsg({
        kind: "info",
        text: updated.autostart_enabled
          ? "Enabled current-user Windows startup entry (HKCU\\...\\Run)."
          : "Removed current-user Windows startup entry (disabled).",
      });
    } catch (err) {
      setStatusMsg({ kind: "error", text: String(err) });
    }
  };

  const updatePrefs = async (hideInGaming: boolean, suppressFullscreen: boolean) => {
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("update_visibility_preferences", {
        hideCapsuleInGamingMode: hideInGaming,
        suppressOnFullscreen: suppressFullscreen,
      });
      setSnap(updated);
    } catch (err) {
      setStatusMsg({ kind: "error", text: String(err) });
    }
  };

  const resetPosition = async () => {
    try {
      const updated = await invoke<ShellRuntimeSnapshot>("restore_default_capsule_position");
      setSnap(updated);
      setStatusMsg({
        kind: "info",
        text: `Restored capsule to primary top-center (${updated.capsule_x}, ${updated.capsule_y}) px.`,
      });
    } catch (err) {
      setStatusMsg({ kind: "error", text: String(err) });
    }
  };

  return (
    <div className="orbit-win-shell">
      <header className="orbit-win-header">
        <div className="orbit-win-title-group">
          <h1>ORBIT — Shell Settings</h1>
          <p className="orbit-win-subtitle">
            Local Persistent Preferences · Current-User Scope Only (Zero Admin Elevation)
          </p>
        </div>
        <button
          type="button"
          className="orbit-btn"
          onClick={() => void getCurrentWindow().close()}
        >
          Close
        </button>
      </header>

      <section className="orbit-card" style={{ marginBottom: 14 }}>
        <h2>Global Activation Shortcut</h2>
        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Toggle Floating Capsule Shortcut</div>
            <div className="orbit-setting-desc">
              Shows or hides the capsule without stealing foreground focus. Reserved Policy Broker
              Emergency Stop (<code>Ctrl+Alt+Backspace</code>) is protected and cannot be assigned.
            </div>
          </div>
          <span
            className={`orbit-badge ${snap?.shortcut.is_registered ? "ok" : "err"}`}
          >
            {snap?.shortcut.is_registered ? "Registered" : "Conflict / Inactive"}
          </span>
        </div>

        <div className="orbit-btn-row" style={{ alignItems: "center" }}>
          <input
            aria-label="Global shortcut accelerator"
            className="orbit-input"
            value={shortcutDraft}
            onChange={(e) => setShortcutDraft(e.target.value)}
            placeholder="Ctrl+Alt+O"
          />
          <button
            type="button"
            className="orbit-btn primary"
            onClick={() => void applyShortcut()}
          >
            Apply Shortcut
          </button>
          <button
            type="button"
            className="orbit-btn"
            onClick={() => void applyShortcut("Ctrl+Alt+O")}
          >
            Default (Ctrl+Alt+O)
          </button>
          <button
            type="button"
            className="orbit-btn"
            onClick={() => void applyShortcut("Ctrl+Shift+O")}
          >
            Preset (Ctrl+Shift+O)
          </button>
        </div>

        {snap?.shortcut.last_error && (
          <div className="orbit-alert error">{snap.shortcut.last_error}</div>
        )}
      </section>

      <section className="orbit-card" style={{ marginBottom: 14 }}>
        <h2>Startup, Gaming Mode &amp; Capsule Layout</h2>

        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Start ORBIT with Windows (Opt-In)</div>
            <div className="orbit-setting-desc">
              Current-user registry entry (<code>HKCU\...\Run</code>), disabled by default. Never
              starts microphone capture or AI actions unprompted.
            </div>
          </div>
          <button
            type="button"
            role="switch"
            aria-checked={snap?.autostart_enabled ?? false}
            className={`orbit-btn ${snap?.autostart_enabled ? "active" : ""}`}
            onClick={() => void toggleAutostart(!(snap?.autostart_enabled ?? false))}
          >
            {snap?.autostart_enabled ? "Enabled" : "Disabled (Default)"}
          </button>
        </div>

        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Gaming Mode (D-021)</div>
            <div className="orbit-setting-desc">
              Suppresses overlay distractions while keeping Tray and global hotkey available. (Wake
              word off by default / PTT-only when future audio engine connects; disconnected in
              P0-07.)
            </div>
          </div>
          <button
            type="button"
            role="switch"
            aria-checked={snap?.gaming_mode ?? false}
            className={`orbit-btn ${snap?.gaming_mode ? "active" : ""}`}
            onClick={() =>
              void invoke("set_gaming_mode", { enabled: !(snap?.gaming_mode ?? false) })
            }
          >
            {snap?.gaming_mode ? "Gaming Mode ON" : "Gaming Mode OFF"}
          </button>
        </div>

        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Hide Capsule Automatically in Gaming Mode</div>
            <div className="orbit-setting-desc">
              Hides the capsule and runs WebView2 <code>TrySuspend</code> when Gaming Mode turns on.
            </div>
          </div>
          <button
            type="button"
            role="switch"
            aria-checked={snap?.hide_capsule_in_gaming_mode ?? true}
            className={`orbit-btn ${snap?.hide_capsule_in_gaming_mode ? "active" : ""}`}
            onClick={() =>
              void updatePrefs(
                !(snap?.hide_capsule_in_gaming_mode ?? true),
                snap?.suppress_on_fullscreen ?? true,
              )
            }
          >
            {snap?.hide_capsule_in_gaming_mode ? "Yes" : "No"}
          </button>
        </div>

        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Auto-Suppress Over Fullscreen Applications</div>
            <div className="orbit-setting-desc">
              Passively hides capsule over borderless/exclusive fullscreen windows without hooking
              Direct3D; standard maximized desktop windows remain unaffected.
            </div>
          </div>
          <button
            type="button"
            role="switch"
            aria-checked={snap?.suppress_on_fullscreen ?? true}
            className={`orbit-btn ${snap?.suppress_on_fullscreen ? "active" : ""}`}
            onClick={() =>
              void updatePrefs(
                snap?.hide_capsule_in_gaming_mode ?? true,
                !(snap?.suppress_on_fullscreen ?? true),
              )
            }
          >
            {snap?.suppress_on_fullscreen ? "Enabled" : "Disabled"}
          </button>
        </div>

        <div className="orbit-setting-row">
          <div>
            <div className="orbit-setting-label">Capsule Position</div>
            <div className="orbit-setting-desc">
              Current physical coordinates:{" "}
              <code>
                ({snap?.capsule_x ?? 0}, {snap?.capsule_y ?? 0})
              </code>{" "}
              at <code>{snap?.capsule_dpi ?? 96} DPI</code>.
            </div>
          </div>
          <button type="button" className="orbit-btn" onClick={() => void resetPosition()}>
            Restore Default Position
          </button>
        </div>
      </section>

      <section className="orbit-card">
        <h2>Runtime Diagnostics</h2>
        <div className="orbit-kv-list">
          <span className="orbit-kv-key">Host PID / State</span>
          <span className="orbit-kv-val">
            PID {snap?.pid ?? "..."} · {snap?.lifecycle_state ?? "..."}
          </span>

          <span className="orbit-kv-key">Voice Engine</span>
          <span className="orbit-kv-val">
            {snap?.voice_engine_status ?? "Not connected in P0-07"}
          </span>

          <span className="orbit-kv-key">WebView2 Suspension</span>
          <span className="orbit-kv-val">{snap?.webview_suspend.last_detail ?? "..."}</span>

          <span className="orbit-kv-key">.NET 10 IPC Pipe</span>
          <span className="orbit-kv-val">
            {snap?.ipc.connected ? "Connected" : "Offline"} ({snap?.ipc.pipe_name ?? "..."})
          </span>
        </div>

        {statusMsg && <div className={`orbit-alert ${statusMsg.kind}`}>{statusMsg.text}</div>}
      </section>
    </div>
  );
}
