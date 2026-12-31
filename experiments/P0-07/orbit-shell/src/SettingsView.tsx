import { useCallback, useEffect, useRef, useState } from "react";
import { invoke } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import { isValidShellSnapshot, ShellRuntimeSnapshot } from "./types";
import "./ShellWindows.css";

type SettingsTab = "general" | "shortcuts" | "gaming" | "advanced";

interface TabDef {
  id: SettingsTab;
  label: string;
  title: string;
  description: string;
}

const SETTINGS_TABS: TabDef[] = [
  {
    id: "general",
    label: "General",
    title: "General",
    description: "Startup preference, floating capsule visibility, and desktop positioning.",
  },
  {
    id: "shortcuts",
    label: "Shortcuts",
    title: "Shortcuts",
    description: "Configure the global activation hotkey while keeping Emergency Stop protected.",
  },
  {
    id: "gaming",
    label: "Gaming",
    title: "Gaming",
    description: "Gaming Mode (D-021) suppression rules and passive fullscreen detection.",
  },
  {
    id: "advanced",
    label: "Advanced",
    title: "Advanced",
    description: "Shell lifecycle health, WebView2 suspension, and local .NET 10 IPC status.",
  },
];

function TabIcon({ id }: { id: SettingsTab }) {
  const common = {
    width: 16,
    height: 16,
    viewBox: "0 0 24 24",
    fill: "none",
    stroke: "currentColor",
    strokeWidth: 1.8,
    strokeLinecap: "round" as const,
    strokeLinejoin: "round" as const,
    "aria-hidden": true,
  };
  switch (id) {
    case "general":
      return (
        <svg {...common}>
          <circle cx="12" cy="12" r="3" />
          <path d="M12 2.75v2.1M12 19.15v2.1M4.75 12h-2.1M21.35 12h-2.1M5.46 5.46l1.48 1.48M17.06 17.06l1.48 1.48M18.54 5.46l-1.48 1.48M6.94 17.06l-1.48 1.48" />
        </svg>
      );
    case "shortcuts":
      return (
        <svg {...common}>
          <rect x="2.5" y="6" width="19" height="12" rx="2.5" />
          <path d="M6.5 10h1M10 10h1M13.5 10h1M17 10h.5M7 14h10" />
        </svg>
      );
    case "gaming":
      return (
        <svg {...common}>
          <rect x="3" y="7" width="18" height="10" rx="4.5" />
          <path d="M8.5 10.5v3M7 12h3M15.5 11.2h.01M17.5 12.8h.01" />
        </svg>
      );
    case "advanced":
      return (
        <svg {...common}>
          <path d="M4 17l5-5-5-5M12 18h8" />
        </svg>
      );
  }
}

function OrbitMark() {
  return (
    <svg
      width="22"
      height="22"
      viewBox="0 0 24 24"
      fill="none"
      aria-hidden="true"
      className="orbit-nav-logo"
    >
      <defs>
        <radialGradient id="orbitSetOrb" cx="35%" cy="30%" r="72%">
          <stop offset="0%" stopColor="#67e8f9" />
          <stop offset="52%" stopColor="#38bdf8" />
          <stop offset="100%" stopColor="#7c3aed" />
        </radialGradient>
      </defs>
      <circle cx="12" cy="12" r="8.5" fill="url(#orbitSetOrb)" />
      <circle cx="12" cy="12" r="10.25" stroke="rgba(125,211,252,0.45)" strokeWidth="1" />
    </svg>
  );
}

interface SwitchProps {
  id: string;
  checked: boolean;
  disabled?: boolean;
  label: string;
  onChange: (next: boolean) => void;
}

function OrbitSwitch({ id, checked, disabled = false, label, onChange }: SwitchProps) {
  return (
    <button
      id={id}
      type="button"
      role="switch"
      aria-checked={checked}
      aria-label={label}
      disabled={disabled}
      className={`orbit-switch ${checked ? "is-on" : "is-off"}`}
      onClick={() => onChange(!checked)}
    >
      <span className="orbit-switch-state" aria-hidden="true">
        {checked ? "ON" : "OFF"}
      </span>
      <span className="orbit-switch-track" aria-hidden="true">
        <span className="orbit-switch-thumb" />
      </span>
    </button>
  );
}

function formatKeyToken(ev: KeyboardEvent): string | null {
  const { code, key } = ev;
  if (
    key === "Control" ||
    key === "Shift" ||
    key === "Alt" ||
    key === "Meta" ||
    code.startsWith("Control") ||
    code.startsWith("Shift") ||
    code.startsWith("Alt") ||
    code.startsWith("Meta")
  ) {
    return null;
  }

  if (code.startsWith("Key") && code.length === 4) {
    return code.slice(3).toUpperCase();
  }
  if (code.startsWith("Digit") && code.length === 6) {
    return code.slice(5);
  }
  if (/^F([1-9]|1\d|2[0-4])$/.test(code)) {
    return code;
  }

  const specialMap: Record<string, string> = {
    Space: "Space",
    Backspace: "Backspace",
    Enter: "Enter",
    Tab: "Tab",
    Delete: "Delete",
    Insert: "Insert",
    Home: "Home",
    End: "End",
    PageUp: "PageUp",
    PageDown: "PageDown",
    ArrowUp: "ArrowUp",
    ArrowDown: "ArrowDown",
    ArrowLeft: "ArrowLeft",
    ArrowRight: "ArrowRight",
    Minus: "Minus",
    Equal: "Equal",
    BracketLeft: "BracketLeft",
    BracketRight: "BracketRight",
    Backslash: "Backslash",
    Semicolon: "Semicolon",
    Quote: "Quote",
    Comma: "Comma",
    Period: "Period",
    Slash: "Slash",
    Backquote: "Backquote",
  };
  return specialMap[code] ?? null;
}

function formatAcceleratorFromEvent(ev: KeyboardEvent): string | null {
  const keyToken = formatKeyToken(ev);
  if (!keyToken) return null;
  const parts: string[] = [];
  if (ev.ctrlKey) parts.push("Ctrl");
  if (ev.altKey) parts.push("Alt");
  if (ev.shiftKey) parts.push("Shift");
  if (ev.metaKey) parts.push("Super");
  parts.push(keyToken);
  return parts.join("+");
}

function KeycapList({ accelerator }: { accelerator: string }) {
  const parts = accelerator
    .split("+")
    .map((p) => p.trim())
    .filter(Boolean);
  if (parts.length === 0) return <span className="orbit-kbd-empty">None</span>;
  return (
    <span className="orbit-kbd-group" aria-label={accelerator}>
      {parts.map((part, idx) => (
        <span key={`${part}-${idx}`} className="orbit-kbd-item">
          {idx > 0 && <span className="orbit-kbd-plus" aria-hidden="true">+</span>}
          <kbd className="orbit-kbd">{part}</kbd>
        </span>
      ))}
    </span>
  );
}

function initialTabFromUrl(): SettingsTab {
  try {
    const hash = window.location.hash;
    const queryIdx = hash.indexOf("?");
    const search = queryIdx >= 0 ? hash.slice(queryIdx) : window.location.search;
    const param = new URLSearchParams(search).get("tab");
    if (param === "general" || param === "shortcuts" || param === "gaming" || param === "advanced") {
      return param;
    }
  } catch {
    // Ignore malformed query parameters.
  }
  return "general";
}

export function SettingsView() {
  const [activeTab, setActiveTab] = useState<SettingsTab>(initialTabFromUrl);
  const [snap, setSnap] = useState<ShellRuntimeSnapshot | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [shortcutDraft, setShortcutDraft] = useState("Ctrl+Alt+O");
  const [isRecordingShortcut, setIsRecordingShortcut] = useState(false);
  const [showManualInput, setShowManualInput] = useState(false);
  const [draftDirty, setDraftDirty] = useState(false);
  const [statusMsg, setStatusMsg] = useState<{ kind: "info" | "error"; text: string } | null>(
    null,
  );

  const unmountedRef = useRef(false);
  const draftDirtyRef = useRef(false);
  const recordingRef = useRef(false);
  const busyActionRef = useRef<string | null>(null);
  const tabRefs = useRef<Array<HTMLButtonElement | null>>([]);

  useEffect(() => {
    draftDirtyRef.current = draftDirty;
  }, [draftDirty]);

  useEffect(() => {
    recordingRef.current = isRecordingShortcut;
  }, [isRecordingShortcut]);

  useEffect(() => {
    busyActionRef.current = busyAction;
  }, [busyAction]);

  const applySnapshot = useCallback((next: ShellRuntimeSnapshot) => {
    if (unmountedRef.current) return;
    setSnap(next);
    setLoadError(null);
    if (!draftDirtyRef.current && !recordingRef.current) {
      setShortcutDraft(next.shortcut.configured_shortcut);
    }
  }, []);

  const loadInitialSnapshot = useCallback(async () => {
    setLoading(true);
    setLoadError(null);
    try {
      const initial = await invoke<unknown>("get_shell_snapshot");
      if (unmountedRef.current) return;
      if (isValidShellSnapshot(initial)) {
        applySnapshot(initial);
      } else {
        setLoadError("Received an unexpected snapshot payload from the shell host.");
      }
    } catch (err) {
      if (!unmountedRef.current) {
        setLoadError(`Unable to load shell settings: ${String(err)}`);
      }
    } finally {
      if (!unmountedRef.current) {
        setLoading(false);
      }
    }
  }, [applySnapshot]);

  useEffect(() => {
    unmountedRef.current = false;
    document.documentElement.classList.add("orbit-panel-mode");

    let unlistenFn: (() => void) | null = null;
    void loadInitialSnapshot();

    void listen<unknown>("orbit://shell-snapshot", (ev) => {
      if (!unmountedRef.current && isValidShellSnapshot(ev.payload)) {
        applySnapshot(ev.payload);
      }
    })
      .then((fn) => {
        if (unmountedRef.current) {
          fn();
        } else {
          unlistenFn = fn;
        }
      })
      .catch((err) => {
        if (!unmountedRef.current) {
          setStatusMsg({
            kind: "error",
            text: `Live updates unavailable: ${String(err)}`,
          });
        }
      });

    return () => {
      unmountedRef.current = true;
      document.documentElement.classList.remove("orbit-panel-mode");
      if (unlistenFn) {
        unlistenFn();
        unlistenFn = null;
      }
    };
  }, [applySnapshot, loadInitialSnapshot]);

  // Capture key combinations cleanly while in Record Shortcut mode.
  useEffect(() => {
    if (!isRecordingShortcut) return;

    const handleKeyDown = (ev: KeyboardEvent) => {
      ev.preventDefault();
      ev.stopPropagation();

      if (ev.key === "Escape" && !ev.ctrlKey && !ev.altKey && !ev.shiftKey && !ev.metaKey) {
        setIsRecordingShortcut(false);
        setDraftDirty(false);
        if (snap) setShortcutDraft(snap.shortcut.configured_shortcut);
        setStatusMsg({ kind: "info", text: "Shortcut recording cancelled." });
        return;
      }

      const candidate = formatAcceleratorFromEvent(ev);
      if (!candidate) return;

      // Never capture the protected Policy Broker Emergency Stop combination into the draft.
      if (candidate.toLowerCase() === "ctrl+alt+backspace") {
        setIsRecordingShortcut(false);
        setDraftDirty(false);
        if (snap) setShortcutDraft(snap.shortcut.configured_shortcut);
        setStatusMsg({
          kind: "error",
          text: "Ctrl+Alt+Backspace is reserved exclusively for the Policy Broker Emergency Stop and cannot be assigned.",
        });
        return;
      }

      setShortcutDraft(candidate);
      setDraftDirty(true);
      setIsRecordingShortcut(false);
      setStatusMsg({
        kind: "info",
        text: `Captured '${candidate}'. Click Apply Shortcut to validate and register it with Windows.`,
      });
    };

    window.addEventListener("keydown", handleKeyDown, true);
    return () => window.removeEventListener("keydown", handleKeyDown, true);
  }, [isRecordingShortcut, snap]);

  const runAction = async (
    actionKey: string,
    fn: () => Promise<void>,
  ) => {
    if (busyActionRef.current !== null) return;
    setBusyAction(actionKey);
    try {
      await fn();
    } catch (err) {
      if (!unmountedRef.current) {
        setStatusMsg({ kind: "error", text: String(err) });
      }
    } finally {
      if (!unmountedRef.current) {
        setBusyAction(null);
      }
    }
  };

  const safeRefresh = async () => {
    try {
      const refreshed = await invoke<unknown>("get_shell_snapshot");
      if (!unmountedRef.current && isValidShellSnapshot(refreshed)) {
        setSnap(refreshed);
      }
    } catch {
      // Preserve the primary error message rather than replacing it with a secondary refresh failure.
    }
  };

  const applyShortcut = (candidate?: string) => {
    const target = (candidate ?? shortcutDraft).trim();
    if (!target) {
      setStatusMsg({ kind: "error", text: "Shortcut cannot be empty." });
      return;
    }
    setIsRecordingShortcut(false);
    setShortcutDraft(target);
    void runAction("shortcut", async () => {
      try {
        const updated = await invoke<unknown>("update_global_shortcut", {
          shortcut: target,
        });
        if (!unmountedRef.current && isValidShellSnapshot(updated)) {
          setDraftDirty(false);
          applySnapshot(updated);
          setStatusMsg({
            kind: "info",
            text: `Global shortcut '${updated.shortcut.configured_shortcut}' registered cleanly.`,
          });
        }
      } catch (err) {
        await safeRefresh();
        if (!unmountedRef.current) {
          setStatusMsg({ kind: "error", text: String(err) });
        }
      }
    });
  };

  const toggleAutostart = (next: boolean) => {
    void runAction("autostart", async () => {
      const updated = await invoke<unknown>("set_autostart_enabled", { enabled: next });
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
        setStatusMsg({
          kind: "info",
          text: updated.autostart_enabled
            ? "Enabled current-user Windows startup entry (HKCU\\...\\Run)."
            : "Removed current-user Windows startup entry (disabled).",
        });
      }
    });
  };

  const toggleCapsuleVisibility = (next: boolean) => {
    void runAction("capsule-vis", async () => {
      const updated = await invoke<unknown>("set_capsule_visibility", { visible: next });
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
      }
    });
  };

  const toggleGamingMode = (next: boolean) => {
    void runAction("gaming-mode", async () => {
      const updated = await invoke<unknown>("set_gaming_mode", { enabled: next });
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
      }
    });
  };

  const updatePrefs = (hideInGaming: boolean, suppressFullscreen: boolean) => {
    void runAction("vis-prefs", async () => {
      const updated = await invoke<unknown>("update_visibility_preferences", {
        hideCapsuleInGamingMode: hideInGaming,
        suppressOnFullscreen: suppressFullscreen,
      });
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
      }
    });
  };

  const resetPosition = () => {
    void runAction("reset-pos", async () => {
      const updated = await invoke<unknown>("restore_default_capsule_position");
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
        setStatusMsg({
          kind: "info",
          text: `Restored capsule to top-center (${updated.capsule_x}, ${updated.capsule_y}) px.`,
        });
      }
    });
  };

  const pingIpc = () => {
    void runAction("ping-ipc", async () => {
      const updated = await invoke<unknown>("ping_core_ipc");
      if (!unmountedRef.current && isValidShellSnapshot(updated)) {
        applySnapshot(updated);
        setStatusMsg({
          kind: updated.ipc.connected ? "info" : "error",
          text: updated.ipc.connected
            ? `Named Pipe Ping succeeded in ${updated.ipc.last_ping_rtt_ms ?? 0} ms.`
            : `IPC stub offline: ${updated.ipc.last_error ?? "disconnected"}`,
        });
      }
    });
  };

  const closeWindow = () => {
    void getCurrentWindow().close().catch(() => {
      // Closing window may fail silently if host is already shutting down.
    });
  };

  const handleTabKeyDown = (e: React.KeyboardEvent, idx: number) => {
    let nextIdx = idx;
    if (e.key === "ArrowDown") nextIdx = (idx + 1) % SETTINGS_TABS.length;
    else if (e.key === "ArrowUp") nextIdx = (idx - 1 + SETTINGS_TABS.length) % SETTINGS_TABS.length;
    else if (e.key === "Home") nextIdx = 0;
    else if (e.key === "End") nextIdx = SETTINGS_TABS.length - 1;
    else return;

    e.preventDefault();
    const targetTab = SETTINGS_TABS[nextIdx];
    setActiveTab(targetTab.id);
    tabRefs.current[nextIdx]?.focus();
  };

  const currentTabMeta = SETTINGS_TABS.find((t) => t.id === activeTab) ?? SETTINGS_TABS[0];
  const isBusy = busyAction !== null;
  const controlsReady = !loading && snap !== null;

  return (
    <div className="orbit-settings-layout">
      <aside className="orbit-settings-nav" aria-label="Settings navigation">
        <div className="orbit-nav-brand">
          <OrbitMark />
          <div>
            <div className="orbit-nav-brand-name">ORBIT</div>
            <div className="orbit-nav-brand-sub">Settings</div>
          </div>
        </div>

        <nav
          className="orbit-nav-list"
          role="tablist"
          aria-orientation="vertical"
          aria-label="Settings sections"
        >
          {SETTINGS_TABS.map((tab, idx) => {
            const selected = activeTab === tab.id;
            return (
              <button
                key={tab.id}
                ref={(el) => {
                  tabRefs.current[idx] = el;
                }}
                id={`settings-tab-${tab.id}`}
                type="button"
                role="tab"
                aria-selected={selected}
                aria-controls={`settings-panel-${tab.id}`}
                tabIndex={selected ? 0 : -1}
                className={`orbit-nav-item ${selected ? "is-active" : ""}`}
                onClick={() => {
                  setIsRecordingShortcut(false);
                  setActiveTab(tab.id);
                }}
                onKeyDown={(e) => handleTabKeyDown(e, idx)}
              >
                <TabIcon id={tab.id} />
                <span>{tab.label}</span>
              </button>
            );
          })}
        </nav>

        <div className="orbit-nav-footer">
          <div className="orbit-nav-status">
            <span
              className={`orbit-status-dot ${snap?.gaming_mode ? "warn" : controlsReady ? "ok" : "idle"}`}
              aria-hidden="true"
            />
            <span>{snap?.gaming_mode ? "Gaming Mode" : controlsReady ? "Shell Ready" : "Connecting"}</span>
          </div>
          <button type="button" className="orbit-btn orbit-btn-block" onClick={closeWindow}>
            Close
          </button>
        </div>
      </aside>

      <main
        id={`settings-panel-${activeTab}`}
        role="tabpanel"
        aria-labelledby={`settings-tab-${activeTab}`}
        className="orbit-settings-main"
      >
        <header className="orbit-settings-header">
          <div>
            <h1>{currentTabMeta.title}</h1>
            <p>{currentTabMeta.description}</p>
          </div>
        </header>

        {loadError && (
          <div className="orbit-alert error orbit-alert-row" role="alert">
            <span>{loadError}</span>
            <button type="button" className="orbit-btn" onClick={() => void loadInitialSnapshot()}>
              Retry
            </button>
          </div>
        )}

        {activeTab === "general" && (
          <div className="orbit-settings-stack">
            <section className="orbit-card" aria-label="Startup and capsule controls">
              <h2>Startup &amp; Capsule</h2>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <label htmlFor="sw-autostart" className="orbit-setting-label">
                    Start ORBIT with Windows
                  </label>
                  <div className="orbit-setting-desc">
                    Opt-in current-user entry (<code>HKCU\...\Run</code>), disabled by default.
                    Zero elevation and no automatic microphone capture.
                  </div>
                </div>
                <OrbitSwitch
                  id="sw-autostart"
                  label="Start ORBIT with Windows"
                  checked={snap?.autostart_enabled ?? false}
                  disabled={!controlsReady || isBusy}
                  onChange={toggleAutostart}
                />
              </div>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <label htmlFor="sw-capsule-vis" className="orbit-setting-label">
                    Show Floating Capsule
                  </label>
                  <div className="orbit-setting-desc">
                    When hidden, ORBIT stays resident in the System Tray and suspends the capsule
                    WebView to minimize memory use.
                  </div>
                </div>
                <OrbitSwitch
                  id="sw-capsule-vis"
                  label="Show Floating Capsule"
                  checked={snap?.capsule_visible ?? false}
                  disabled={!controlsReady || isBusy}
                  onChange={toggleCapsuleVisibility}
                />
              </div>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <div className="orbit-setting-label">Capsule Position</div>
                  <div className="orbit-setting-desc">
                    Current anchor:{" "}
                    <code>
                      ({snap?.capsule_x ?? 0}, {snap?.capsule_y ?? 0}) px
                    </code>{" "}
                    at <code>{snap?.capsule_dpi ?? 96} DPI</code>.
                  </div>
                </div>
                <button
                  type="button"
                  className="orbit-btn"
                  disabled={!controlsReady || isBusy}
                  onClick={resetPosition}
                >
                  {busyAction === "reset-pos" ? "Restoring…" : "Restore Default"}
                </button>
              </div>
            </section>

            <section className="orbit-card orbit-card-subtle" aria-label="Voice availability">
              <div className="orbit-inline-meta">
                <div>
                  <div className="orbit-setting-label">Voice Engine Status</div>
                  <div className="orbit-setting-desc">
                    {snap?.voice_engine_status ?? "Not connected in P0-07 (shell foundation only)"}
                  </div>
                </div>
                <span className="orbit-badge warn">Disconnected</span>
              </div>
            </section>
          </div>
        )}

        {activeTab === "shortcuts" && (
          <div className="orbit-settings-stack">
            <section className="orbit-card" aria-label="Global activation shortcut">
              <div className="orbit-card-head-row">
                <h2>Toggle Floating Capsule</h2>
                <span className={`orbit-badge ${snap?.shortcut.is_registered ? "ok" : "err"}`}>
                  {snap?.shortcut.is_registered ? "Registered" : "Conflict / Inactive"}
                </span>
              </div>

              <p className="orbit-setting-desc" style={{ marginTop: 0, marginBottom: 14 }}>
                Shows or hides the capsule without stealing focus from your active application.
              </p>

              <div
                className={`orbit-recorder-box ${isRecordingShortcut ? "is-recording" : ""}`}
                aria-live="polite"
              >
                <div>
                  <div className="orbit-recorder-label">
                    {isRecordingShortcut ? "Press your key combination now…" : "Shortcut"}
                  </div>
                  <div className="orbit-recorder-value">
                    {isRecordingShortcut ? (
                      <span className="orbit-recording-hint">Esc to cancel</span>
                    ) : (
                      <KeycapList accelerator={shortcutDraft} />
                    )}
                  </div>
                </div>

                <div className="orbit-recorder-actions">
                  <button
                    type="button"
                    className={`orbit-btn ${isRecordingShortcut ? "active" : "primary"}`}
                    disabled={!controlsReady || isBusy}
                    onClick={() => {
                      if (isRecordingShortcut) {
                        setIsRecordingShortcut(false);
                        setDraftDirty(false);
                        if (snap) setShortcutDraft(snap.shortcut.configured_shortcut);
                      } else {
                        setStatusMsg(null);
                        setIsRecordingShortcut(true);
                      }
                    }}
                  >
                    {isRecordingShortcut ? "Cancel" : "Record Shortcut"}
                  </button>
                </div>
              </div>

              {showManualInput && (
                <div className="orbit-manual-row">
                  <label htmlFor="shortcut-manual-input" className="orbit-setting-desc">
                    Manual accelerator
                  </label>
                  <input
                    id="shortcut-manual-input"
                    className="orbit-input"
                    value={shortcutDraft}
                    disabled={isBusy}
                    onChange={(e) => {
                      setIsRecordingShortcut(false);
                      setDraftDirty(true);
                      setShortcutDraft(e.target.value);
                    }}
                    placeholder="Ctrl+Alt+O"
                  />
                </div>
              )}

              <div className="orbit-btn-row" style={{ marginTop: 14, justifyContent: "space-between" }}>
                <div style={{ display: "flex", flexWrap: "wrap", gap: 8 }}>
                  <button
                    type="button"
                    className="orbit-btn primary"
                    disabled={!controlsReady || isBusy || isRecordingShortcut}
                    onClick={() => applyShortcut()}
                  >
                    {busyAction === "shortcut" ? "Applying…" : "Apply Shortcut"}
                  </button>
                  <button
                    type="button"
                    className="orbit-btn"
                    disabled={!controlsReady || isBusy}
                    onClick={() => applyShortcut("Ctrl+Alt+O")}
                  >
                    Restore Default
                  </button>
                  <button
                    type="button"
                    className="orbit-btn"
                    disabled={!controlsReady || isBusy}
                    onClick={() => applyShortcut("Ctrl+Shift+O")}
                  >
                    Use Ctrl+Shift+O
                  </button>
                </div>
                <button
                  type="button"
                  className="orbit-btn orbit-btn-ghost"
                  onClick={() => setShowManualInput((prev) => !prev)}
                >
                  {showManualInput ? "Hide text input" : "Type manually"}
                </button>
              </div>

              {snap?.shortcut.last_error && (
                <div className="orbit-alert error" role="alert">
                  {snap.shortcut.last_error}
                </div>
              )}
            </section>

            <section className="orbit-card orbit-card-subtle" aria-label="Protected emergency stop">
              <div className="orbit-inline-meta">
                <div>
                  <div className="orbit-setting-label">Emergency Stop (Protected)</div>
                  <div className="orbit-setting-desc">
                    Owned independently by the Policy Broker. ORBIT Settings cannot reassign or
                    override this combination.
                  </div>
                </div>
                <KeycapList accelerator="Ctrl+Alt+Backspace" />
              </div>
            </section>
          </div>
        )}

        {activeTab === "gaming" && (
          <div className="orbit-settings-stack">
            <section className="orbit-card" aria-label="Gaming Mode rules">
              <h2>Gaming Mode (D-021)</h2>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <label htmlFor="sw-gaming-mode" className="orbit-setting-label">
                    Gaming Mode
                  </label>
                  <div className="orbit-setting-desc">
                    Suppresses visual distractions while keeping the System Tray and global
                    shortcut available. Wake word stays off by default (PTT-only once audio is
                    connected).
                  </div>
                </div>
                <OrbitSwitch
                  id="sw-gaming-mode"
                  label="Gaming Mode"
                  checked={snap?.gaming_mode ?? false}
                  disabled={!controlsReady || isBusy}
                  onChange={toggleGamingMode}
                />
              </div>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <label htmlFor="sw-hide-gaming" className="orbit-setting-label">
                    Hide Capsule in Gaming Mode
                  </label>
                  <div className="orbit-setting-desc">
                    Automatically hides the capsule and calls WebView2 <code>TrySuspend</code> when
                    Gaming Mode is turned on.
                  </div>
                </div>
                <OrbitSwitch
                  id="sw-hide-gaming"
                  label="Hide Capsule in Gaming Mode"
                  checked={snap?.hide_capsule_in_gaming_mode ?? true}
                  disabled={!controlsReady || isBusy}
                  onChange={(next) => updatePrefs(next, snap?.suppress_on_fullscreen ?? true)}
                />
              </div>

              <div className="orbit-setting-row">
                <div className="orbit-setting-copy">
                  <label htmlFor="sw-suppress-fs" className="orbit-setting-label">
                    Suppress Over Fullscreen Apps
                  </label>
                  <div className="orbit-setting-desc">
                    Passively hides the capsule over borderless or exclusive fullscreen windows.
                    Standard maximized desktop windows remain unaffected.
                  </div>
                </div>
                <OrbitSwitch
                  id="sw-suppress-fs"
                  label="Suppress Over Fullscreen Apps"
                  checked={snap?.suppress_on_fullscreen ?? true}
                  disabled={!controlsReady || isBusy}
                  onChange={(next) => updatePrefs(snap?.hide_capsule_in_gaming_mode ?? true, next)}
                />
              </div>
            </section>
          </div>
        )}

        {activeTab === "advanced" && (
          <div className="orbit-settings-stack">
            <section className="orbit-card" aria-label="Shell runtime diagnostics">
              <h2>Runtime &amp; Suspension</h2>
              <div className="orbit-kv-list">
                <span className="orbit-kv-key">Host Process</span>
                <span className="orbit-kv-val">
                  PID {snap?.pid ?? "…"} · {snap?.lifecycle_state ?? "Loading…"}
                </span>

                <span className="orbit-kv-key">Overlay Flags</span>
                <span className="orbit-kv-val">
                  <code>{snap?.ex_style_hex ?? "…"}</code>
                </span>

                <span className="orbit-kv-key">Fullscreen Detector</span>
                <span className="orbit-kv-val">
                  {snap?.fullscreen_suppressed
                    ? `Suppressed (${snap.fullscreen_kind})`
                    : `Clear (${snap?.fullscreen_kind ?? "none"})`}
                </span>

                <span className="orbit-kv-key">WebView2 TrySuspend</span>
                <span className="orbit-kv-val">
                  {snap
                    ? `${snap.webview_suspend.successes}/${snap.webview_suspend.attempts} succeeded · Suspended=${snap.webview_suspend.is_currently_suspended ? "Yes" : "No"}`
                    : "…"}
                </span>

                <span className="orbit-kv-key">Last Resume Latency</span>
                <span className="orbit-kv-val">
                  {snap?.webview_suspend.last_resume_latency_ms !== null &&
                  snap?.webview_suspend.last_resume_latency_ms !== undefined
                    ? `${snap.webview_suspend.last_resume_latency_ms} ms`
                    : "N/A"}
                </span>
              </div>
            </section>

            <section className="orbit-card" aria-label="Local IPC diagnostics">
              <div className="orbit-card-head-row">
                <h2>Local .NET 10 IPC</h2>
                <span className={`orbit-badge ${snap?.ipc.connected ? "ok" : "warn"}`}>
                  {snap?.ipc.connected ? "Connected" : "Offline"}
                </span>
              </div>
              <div className="orbit-kv-list">
                <span className="orbit-kv-key">Named Pipe</span>
                <span className="orbit-kv-val">
                  <code>{snap?.ipc.pipe_name ?? "…"}</code>
                </span>

                <span className="orbit-kv-key">Last Round-Trip</span>
                <span className="orbit-kv-val">
                  {snap?.ipc.last_ping_rtt_ms !== null && snap?.ipc.last_ping_rtt_ms !== undefined
                    ? `${snap.ipc.last_ping_rtt_ms} ms`
                    : "N/A"}{" "}
                  ({snap?.ipc.messages_sent ?? 0} sent)
                </span>

                <span className="orbit-kv-key">Last Detail</span>
                <span className="orbit-kv-val">
                  {snap?.ipc.last_core_message ?? snap?.ipc.last_error ?? "None"}
                </span>
              </div>

              <div className="orbit-btn-row" style={{ marginTop: 12 }}>
                <button
                  type="button"
                  className="orbit-btn primary"
                  disabled={!controlsReady || isBusy}
                  onClick={pingIpc}
                >
                  {busyAction === "ping-ipc" ? "Pinging…" : "Ping IPC Stub"}
                </button>
              </div>
            </section>
          </div>
        )}

        {statusMsg && (
          <div
            className={`orbit-alert ${statusMsg.kind}`}
            role={statusMsg.kind === "error" ? "alert" : "status"}
            style={{ marginTop: 14 }}
          >
            {statusMsg.text}
          </div>
        )}
      </main>
    </div>
  );
}
