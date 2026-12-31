pub mod ipc_client;
pub mod lifecycle;
pub mod shortcut;
pub mod tray;
pub mod webview_lifecycle;
pub mod win32_overlay;

use std::fs;
use std::path::PathBuf;
use std::sync::{
    atomic::{AtomicBool, AtomicIsize, AtomicU64, Ordering},
    Arc, Condvar, Mutex,
};
use std::time::{Duration, Instant};
use tauri::{AppHandle, Emitter, Manager, RunEvent, WebviewUrl, WebviewWindow, WebviewWindowBuilder, WindowEvent};
use tauri_plugin_autostart::ManagerExt as AutostartManagerExt;
use tauri_plugin_global_shortcut::{GlobalShortcutExt, ShortcutState};

use crate::ipc_client::ShellUserIntent;
use crate::lifecycle::{
    default_settings_path, load_settings_from_disk, now_utc_ms, save_settings_atomic,
    validate_visual_state_request, write_telemetry_atomic, IpcRuntimeStatus, OrbitVisualState,
    ShellLifecycleState, ShellRuntimeSnapshot, ShellSettings, ShortcutRuntimeStatus,
    VisualStateSource, WebViewSuspendSnapshot,
};
use crate::shortcut::validate_shell_shortcut;
use crate::tray::{build_system_tray, TrayHandles};

pub struct CliLaunchConfig {
    pub entry_instant: Instant,
    pub process_entry_utc_ms: u128,
    pub settings_path: PathBuf,
    pub telemetry_path: Option<PathBuf>,
    pub pipe_override: Option<String>,
    pub evidence_dir: Option<PathBuf>,
    pub automation_harness: bool,
    pub start_hidden: bool,
    pub open_mission_control_on_start: bool,
    pub open_settings_on_start: bool,
}

pub struct ShellCoreState {
    pub cli: CliLaunchConfig,
    pub real_pipe_path: String,
    pub capsule_hwnd: AtomicIsize,
    pub shutting_down: AtomicBool,
    pub is_dragging: AtomicBool,
    pub secondary_revealed: AtomicBool,
    pub ipc_seq: AtomicU64,
    pub worker_wake: Arc<(Mutex<bool>, Condvar)>,
    pub inner: Mutex<ShellMutableData>,
    pub tray_handles: Mutex<Option<TrayHandles>>,
}

pub struct ShellMutableData {
    pub settings: ShellSettings,
    pub lifecycle: ShellLifecycleState,
    pub capsule_visible: bool,
    pub capsule_collapsed: bool,
    pub capsule_x: i32,
    pub capsule_y: i32,
    pub capsule_dpi: u32,
    pub startup_to_first_frame_ms: Option<f64>,
    pub startup_to_interactive_ms: Option<f64>,
    pub visual_state: OrbitVisualState,
    pub visual_state_source: VisualStateSource,
    pub fullscreen_suppressed: bool,
    pub fullscreen_kind: String,
    pub autostart_enabled: bool,
    pub mission_control_open: bool,
    pub settings_open: bool,
    pub second_instance_activations: u64,
    pub last_second_instance_args: Vec<String>,
    pub shortcut: ShortcutRuntimeStatus,
    pub webview_suspend: WebViewSuspendSnapshot,
    pub ipc: IpcRuntimeStatus,
    pub status_banner: Option<String>,
    pub ex_style_bitmask: u64,
}

fn parse_cli_args(entry_instant: Instant, process_entry_utc_ms: u128) -> CliLaunchConfig {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut settings_path = default_settings_path();
    let mut telemetry_path = None;
    let mut pipe_override = None;
    let mut evidence_dir = None;
    let mut automation_harness = false;
    let mut start_hidden = false;
    let mut open_mission_control_on_start = false;
    let mut open_settings_on_start = false;

    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--settings-file" if i + 1 < args.len() => {
                i += 1;
                settings_path = PathBuf::from(&args[i]);
            }
            "--telemetry-file" if i + 1 < args.len() => {
                i += 1;
                telemetry_path = Some(PathBuf::from(&args[i]));
            }
            "--pipe-name" if i + 1 < args.len() => {
                i += 1;
                pipe_override = Some(args[i].clone());
            }
            "--evidence-dir" if i + 1 < args.len() => {
                i += 1;
                evidence_dir = Some(PathBuf::from(&args[i]));
            }
            "--automation-harness" => automation_harness = true,
            "--hidden" => start_hidden = true,
            "--mission-control" => open_mission_control_on_start = true,
            "--settings" => open_settings_on_start = true,
            _ => {}
        }
        i += 1;
    }

    CliLaunchConfig {
        entry_instant,
        process_entry_utc_ms,
        settings_path,
        telemetry_path,
        pipe_override,
        evidence_dir,
        automation_harness,
        start_hidden,
        open_mission_control_on_start,
        open_settings_on_start,
    }
}

pub fn build_snapshot(state: &ShellCoreState) -> ShellRuntimeSnapshot {
    let g = state.inner.lock().unwrap();
    ShellRuntimeSnapshot {
        pid: std::process::id(),
        capsule_hwnd: state.capsule_hwnd.load(Ordering::SeqCst),
        ex_style_hex: format!("0x{:08X}", g.ex_style_bitmask),
        process_entry_utc_ms: state.cli.process_entry_utc_ms,
        snapshot_utc_ms: now_utc_ms(),
        startup_to_first_frame_ms: g.startup_to_first_frame_ms,
        startup_to_interactive_ms: g.startup_to_interactive_ms,
        lifecycle_state: g.lifecycle,
        capsule_visible: g.capsule_visible,
        capsule_collapsed: g.capsule_collapsed,
        capsule_x: g.capsule_x,
        capsule_y: g.capsule_y,
        capsule_dpi: g.capsule_dpi,
        visual_state: g.visual_state,
        visual_state_source: g.visual_state_source,
        voice_input_requested: g.settings.voice_input_requested,
        voice_engine_status: String::from("Voice engine not connected yet (P0-07 shell only)"),
        gaming_mode: g.settings.gaming_mode,
        hide_capsule_in_gaming_mode: g.settings.hide_capsule_in_gaming_mode,
        suppress_on_fullscreen: g.settings.suppress_on_fullscreen,
        fullscreen_suppressed: g.fullscreen_suppressed,
        fullscreen_kind: g.fullscreen_kind.clone(),
        autostart_enabled: g.autostart_enabled,
        mission_control_open: g.mission_control_open,
        settings_open: g.settings_open,
        second_instance_activations: g.second_instance_activations,
        last_second_instance_args: g.last_second_instance_args.clone(),
        shortcut: g.shortcut.clone(),
        webview_suspend: g.webview_suspend.clone(),
        ipc: g.ipc.clone(),
        status_banner: g.status_banner.clone(),
    }
}

pub fn broadcast_and_record(app: &AppHandle) -> ShellRuntimeSnapshot {
    let state = app.state::<Arc<ShellCoreState>>().inner().clone();
    let snap = build_snapshot(&state);
    let _ = write_telemetry_atomic(state.cli.telemetry_path.as_deref(), &snap);

    let app_ui = app.clone();
    let snap_ui = snap.clone();
    let state_ui = state.clone();
    let _ = app.run_on_main_thread(move || {
        // Avoid pushing IPC events to the suspended capsule webview (Microsoft docs: IPC can wake/delay TrySuspend).
        if snap_ui.capsule_visible {
            let _ = app_ui.emit_to("main", "orbit://shell-snapshot", &snap_ui);
        }
        if snap_ui.mission_control_open {
            let _ = app_ui.emit_to("mission-control", "orbit://shell-snapshot", &snap_ui);
        }
        if snap_ui.settings_open {
            let _ = app_ui.emit_to("settings", "orbit://shell-snapshot", &snap_ui);
        }
        if let Ok(tray_guard) = state_ui.tray_handles.lock() {
            if let Some(ref handles) = *tray_guard {
                let _ = handles.gaming_check.set_checked(snap_ui.gaming_mode);
                let _ = handles.autostart_check.set_checked(snap_ui.autostart_enabled);
            }
        }
    });

    let (lock, cvar) = &*state.worker_wake;
    if let Ok(mut active) = lock.lock() {
        *active = snap.capsule_visible && !state.shutting_down.load(Ordering::SeqCst);
        cvar.notify_all();
    }

    snap
}

fn dispatch_ipc_intent_async(app: &AppHandle, intent: ShellUserIntent) {
    let app_clone = app.clone();
    std::thread::spawn(move || {
        let state = app_clone.state::<Arc<ShellCoreState>>();
        let seq = state.ipc_seq.fetch_add(1, Ordering::SeqCst) + 1;
        let pipe_path = state.real_pipe_path.clone();

        #[cfg(windows)]
        {
            match ipc_client::send_intent_roundtrip(&pipe_path, seq, &intent) {
                Ok((resp, rtt_ms)) => {
                    let mut g = state.inner.lock().unwrap();
                    g.ipc.connected = true;
                    g.ipc.last_ping_rtt_ms = Some(rtt_ms);
                    g.ipc.messages_sent += 1;
                    if resp.kind == "rejection" {
                        g.ipc.rejections_received += 1;
                    }
                    g.ipc.last_core_message = Some(format!("{}:{}", resp.kind, resp.message_type));
                    g.ipc.last_error = None;
                }
                Err(err) => {
                    let mut g = state.inner.lock().unwrap();
                    g.ipc.connected = false;
                    g.ipc.last_error = Some(err);
                }
            }
            let _ = broadcast_and_record(&app_clone);
        }
    });
}

pub fn show_capsule_non_activating(app: &AppHandle, manual_override_gaming: bool) {
    let t0 = Instant::now();
    let state = app.state::<Arc<ShellCoreState>>();
    let Some(win) = app.get_webview_window("main") else {
        return;
    };

    let (hwnd_raw, collapsed) = {
        let mut g = state.inner.lock().unwrap();
        if g.settings.gaming_mode && g.settings.hide_capsule_in_gaming_mode && !manual_override_gaming {
            return;
        }
        g.fullscreen_suppressed = false;
        g.lifecycle = ShellLifecycleState::Resuming;
        g.capsule_visible = true;
        (state.capsule_hwnd.load(Ordering::SeqCst), g.capsule_collapsed)
    };

    #[cfg(windows)]
    {
        let app_for_show = app.clone();
        let win_for_show = win.clone();
        let _ = app.run_on_main_thread(move || {
            let app_for_cb = app_for_show.clone();
            let _ = webview_lifecycle::resume_capsule_webview(&win_for_show, move |resume_ms, detail| {
                let st = app_for_cb.state::<Arc<ShellCoreState>>();
                if let Ok(mut g) = st.inner.lock() {
                    g.webview_suspend.is_currently_suspended = false;
                    g.webview_suspend.last_resume_latency_ms = Some(resume_ms);
                    g.webview_suspend.last_detail = format!("Resumed ({})", detail);
                }
            });

            if hwnd_raw != 0 {
                let _ = win32_overlay::show_window_no_activate(hwnd_raw);
            }
        });
    }

    let show_ms = (t0.elapsed().as_secs_f64() * 1000.0 * 1000.0).round() / 1000.0;
    {
        let mut g = state.inner.lock().unwrap();
        g.lifecycle = if collapsed {
            ShellLifecycleState::RunningCollapsed
        } else {
            ShellLifecycleState::RunningVisible
        };
        g.webview_suspend.last_show_latency_ms = Some(show_ms);
    }

    let _ = broadcast_and_record(app);
    dispatch_ipc_intent_async(
        app,
        ShellUserIntent::SetCapsuleVisibility {
            visible: true,
            collapsed,
        },
    );
}

pub fn hide_capsule_and_suspend(app: &AppHandle) {
    hide_capsule_internal(app, false);
}

fn hide_capsule_internal(app: &AppHandle, from_fullscreen_suppression: bool) {
    let t0 = Instant::now();
    let state = app.state::<Arc<ShellCoreState>>();
    let Some(win) = app.get_webview_window("main") else {
        return;
    };

    let (hwnd_raw, collapsed) = {
        let mut g = state.inner.lock().unwrap();
        if !g.capsule_visible && g.lifecycle != ShellLifecycleState::Starting {
            return;
        }
        g.capsule_visible = false;
        if from_fullscreen_suppression {
            g.fullscreen_suppressed = true;
        }
        g.lifecycle = ShellLifecycleState::Suspending;
        g.webview_suspend.attempts += 1;
        g.webview_suspend.last_attempt_utc_ms = now_utc_ms();
        (state.capsule_hwnd.load(Ordering::SeqCst), g.capsule_collapsed)
    };

    // Broadcast immediately so React stops requestAnimationFrame (0 ticks/sec) before TrySuspend.
    let _ = broadcast_and_record(app);

    #[cfg(windows)]
    {
        let app_for_hide = app.clone();
        let win_for_hide = win.clone();
        let _ = app.run_on_main_thread(move || {
            if hwnd_raw != 0 {
                let _ = win32_overlay::hide_window_no_activate(hwnd_raw);
            }

            let hide_ms = (t0.elapsed().as_secs_f64() * 1000.0 * 1000.0).round() / 1000.0;
            {
                let st = app_for_hide.state::<Arc<ShellCoreState>>();
                let mut g = st.inner.lock().unwrap();
                g.webview_suspend.last_hide_latency_ms = Some(hide_ms);
            }

            let app_for_cb = app_for_hide.clone();
            if let Err(dispatch_err) = webview_lifecycle::try_suspend_capsule_webview(
                &win_for_hide,
                move |hr_ok, is_successful, is_suspended_now, detail| {
                    let st = app_for_cb.state::<Arc<ShellCoreState>>();
                    {
                        let mut g = st.inner.lock().unwrap();
                        g.webview_suspend.last_hresult_ok = Some(hr_ok);
                        g.webview_suspend.last_is_successful = Some(is_successful);
                        g.webview_suspend.is_currently_suspended = is_suspended_now;
                        g.webview_suspend.last_detail = detail;

                        // Only mark Suspended if the capsule was not re-shown while TrySuspend was in flight.
                        if !g.capsule_visible {
                            if hr_ok && is_successful {
                                g.webview_suspend.successes += 1;
                                g.lifecycle = ShellLifecycleState::Suspended;
                            } else {
                                g.webview_suspend.failures += 1;
                                g.lifecycle = ShellLifecycleState::RunningHidden;
                            }
                        }
                    }
                    let _ = broadcast_and_record(&app_for_cb);
                },
            ) {
                let st = app_for_hide.state::<Arc<ShellCoreState>>();
                let mut g = st.inner.lock().unwrap();
                g.webview_suspend.failures += 1;
                g.webview_suspend.last_detail = dispatch_err;
                g.lifecycle = ShellLifecycleState::RunningHidden;
                drop(g);
                let _ = broadcast_and_record(&app_for_hide);
            }
        });
    }

    dispatch_ipc_intent_async(
        app,
        ShellUserIntent::SetCapsuleVisibility {
            visible: false,
            collapsed,
        },
    );
}

pub fn toggle_capsule_non_activating(app: &AppHandle) {
    let visible = {
        let state = app.state::<Arc<ShellCoreState>>();
        let g = state.inner.lock().unwrap();
        g.capsule_visible
    };
    if visible {
        hide_capsule_and_suspend(app);
    } else {
        show_capsule_non_activating(app, true);
    }
}

pub fn current_gaming_mode(app: &AppHandle) -> bool {
    let state = app.state::<Arc<ShellCoreState>>();
    let res = state.inner.lock().unwrap().settings.gaming_mode;
    res
}

pub fn apply_gaming_mode(app: &AppHandle, enabled: bool) -> ShellRuntimeSnapshot {
    let state = app.state::<Arc<ShellCoreState>>();
    let (should_hide, should_show) = {
        let mut g = state.inner.lock().unwrap();
        g.settings.gaming_mode = enabled;
        g.status_banner = Some(if enabled {
            String::from("Gaming Mode ON (D-021): Capsule suppressed; wake word off by default (audio not connected)")
        } else {
            String::from("Gaming Mode OFF: Normal desktop shell mode")
        });
        let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
        let hide_now = enabled && g.settings.hide_capsule_in_gaming_mode && g.capsule_visible;
        let show_now = !enabled && !g.capsule_visible;
        (hide_now, show_now)
    };

    dispatch_ipc_intent_async(app, ShellUserIntent::SetGamingMode { enabled });

    if should_hide {
        hide_capsule_and_suspend(app);
        build_snapshot(&state)
    } else if should_show {
        show_capsule_non_activating(app, true);
        build_snapshot(&state)
    } else {
        broadcast_and_record(app)
    }
}

pub fn current_autostart_state(app: &AppHandle) -> bool {
    app.autolaunch().is_enabled().unwrap_or(false)
}

pub fn apply_autostart_setting(app: &AppHandle, enabled: bool) -> Result<ShellRuntimeSnapshot, String> {
    if enabled {
        app.autolaunch()
            .enable()
            .map_err(|e| format!("Failed to enable Windows startup entry: {}", e))?;
    } else {
        app.autolaunch()
            .disable()
            .map_err(|e| format!("Failed to disable Windows startup entry: {}", e))?;
    }

    let verified = app.autolaunch().is_enabled().unwrap_or(false);
    let state = app.state::<Arc<ShellCoreState>>();
    {
        let mut g = state.inner.lock().unwrap();
        g.autostart_enabled = verified;
        g.status_banner = Some(format!(
            "Start with Windows (HKCU Run): {}",
            if verified { "ENABLED" } else { "DISABLED" }
        ));
    }
    Ok(broadcast_and_record(app))
}

pub fn register_or_replace_shortcut(
    app: &AppHandle,
    candidate_raw: &str,
    persist_on_success: bool,
) -> Result<ShellRuntimeSnapshot, String> {
    let (parsed, normalized) = validate_shell_shortcut(candidate_raw)?;
    let state = app.state::<Arc<ShellCoreState>>();

    // Unregister existing ORBIT shortcut before applying the new one.
    let _ = app.global_shortcut().unregister_all();

    let reg_res = app
        .global_shortcut()
        .on_shortcut(parsed, move |app_handle, _sc, event| {
            if event.state == ShortcutState::Pressed {
                let st = app_handle.state::<Arc<ShellCoreState>>();
                {
                    let mut g = st.inner.lock().unwrap();
                    g.shortcut.trigger_count += 1;
                }
                toggle_capsule_non_activating(app_handle);
            }
        });

    match reg_res {
        Ok(()) => {
            let mut g = state.inner.lock().unwrap();
            g.shortcut.configured_shortcut = normalized.clone();
            g.shortcut.is_registered = true;
            g.shortcut.status_kind = String::from("registered");
            g.shortcut.last_error = None;
            if persist_on_success {
                g.settings.global_shortcut = normalized;
                let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
            }
            drop(g);
            Ok(broadcast_and_record(app))
        }
        Err(err) => {
            let err_msg = format!(
                "ERR_SHORTCUT_CONFLICT: Could not register '{}' — already in use by another application or reserved ({})",
                normalized, err
            );
            let mut g = state.inner.lock().unwrap();
            g.shortcut.configured_shortcut = normalized;
            g.shortcut.is_registered = false;
            g.shortcut.status_kind = String::from("conflict_or_failed");
            g.shortcut.last_error = Some(err_msg.clone());
            drop(g);
            let _ = broadcast_and_record(app);
            Err(err_msg)
        }
    }
}

pub fn open_or_focus_mission_control(app: &AppHandle) -> Result<ShellRuntimeSnapshot, String> {
    let app_clone = app.clone();
    std::thread::spawn(move || {
        let res = if let Some(existing) = app_clone.get_webview_window("mission-control") {
            let _ = existing.unminimize();
            let _ = existing.show();
            let _ = existing.set_focus();
            Ok(())
        } else {
            WebviewWindowBuilder::new(
                &app_clone,
                "mission-control",
                WebviewUrl::App(PathBuf::from("index.html#mission-control")),
            )
            .title("ORBIT — Mission Control (P0-07 Shell Foundation)")
            .inner_size(900.0, 610.0)
            .min_inner_size(760.0, 520.0)
            .center()
            .decorations(true)
            .transparent(false)
            .always_on_top(false)
            .skip_taskbar(false)
            .focused(true)
            .build()
            .map(|win| {
                let app_for_ev = app_clone.clone();
                win.on_window_event(move |ev| {
                    if matches!(ev, WindowEvent::Destroyed) {
                        let st = app_for_ev.state::<Arc<ShellCoreState>>();
                        if let Ok(mut g) = st.inner.lock() {
                            g.mission_control_open = false;
                        }
                        let _ = broadcast_and_record(&app_for_ev);
                    }
                });
            })
            .map_err(|e| format!("Failed to create Mission Control window: {}", e))
        };

        let st = app_clone.state::<Arc<ShellCoreState>>();
        match res {
            Ok(()) => {
                if let Ok(mut g) = st.inner.lock() {
                    g.mission_control_open = true;
                }
                dispatch_ipc_intent_async(&app_clone, ShellUserIntent::OpenMissionControl);
            }
            Err(err) => {
                if let Ok(mut g) = st.inner.lock() {
                    g.status_banner = Some(err);
                }
            }
        }
        let _ = broadcast_and_record(&app_clone);
    });

    let state = app.state::<Arc<ShellCoreState>>();
    Ok(build_snapshot(&state))
}

pub fn open_or_focus_settings(app: &AppHandle) -> Result<ShellRuntimeSnapshot, String> {
    let app_clone = app.clone();
    std::thread::spawn(move || {
        let res = if let Some(existing) = app_clone.get_webview_window("settings") {
            let _ = existing.unminimize();
            let _ = existing.show();
            let _ = existing.set_focus();
            Ok(())
        } else {
            WebviewWindowBuilder::new(
                &app_clone,
                "settings",
                WebviewUrl::App(PathBuf::from("index.html#settings")),
            )
            .title("ORBIT — Shell Settings")
            .inner_size(740.0, 560.0)
            .min_inner_size(640.0, 480.0)
            .center()
            .decorations(true)
            .transparent(false)
            .always_on_top(false)
            .skip_taskbar(false)
            .focused(true)
            .build()
            .map(|win| {
                let app_for_ev = app_clone.clone();
                win.on_window_event(move |ev| {
                    if matches!(ev, WindowEvent::Destroyed) {
                        let st = app_for_ev.state::<Arc<ShellCoreState>>();
                        if let Ok(mut g) = st.inner.lock() {
                            g.settings_open = false;
                        }
                        let _ = broadcast_and_record(&app_for_ev);
                    }
                });
            })
            .map_err(|e| format!("Failed to create Settings window: {}", e))
        };

        let st = app_clone.state::<Arc<ShellCoreState>>();
        match res {
            Ok(()) => {
                if let Ok(mut g) = st.inner.lock() {
                    g.settings_open = true;
                }
            }
            Err(err) => {
                if let Ok(mut g) = st.inner.lock() {
                    g.status_banner = Some(err);
                }
            }
        }
        let _ = broadcast_and_record(&app_clone);
    });

    let state = app.state::<Arc<ShellCoreState>>();
    Ok(build_snapshot(&state))
}

pub fn initiate_graceful_shutdown(app: &AppHandle) {
    let state = app.state::<Arc<ShellCoreState>>().inner().clone();
    if state.shutting_down.swap(true, Ordering::SeqCst) {
        return;
    }

    {
        let mut g = state.inner.lock().unwrap();
        g.lifecycle = ShellLifecycleState::ShuttingDown;
        g.shortcut.is_registered = false;
        g.shortcut.status_kind = String::from("unregistered");
    }

    let (lock, cvar) = &*state.worker_wake;
    if let Ok(mut active) = lock.lock() {
        *active = false;
        cvar.notify_all();
    }

    let snap = build_snapshot(&state);
    let _ = write_telemetry_atomic(state.cli.telemetry_path.as_deref(), &snap);

    // Unwind any incoming single-instance WM_COPYDATA callback first, then unregister shortcuts
    // and exit the Tauri event loop cleanly on a dedicated shutdown thread.
    let app_for_exit = app.clone();
    std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(25));
        let _ = app_for_exit.global_shortcut().unregister_all();
        app_for_exit.exit(0);
        std::thread::sleep(Duration::from_millis(1200));
        std::process::exit(0);
    });
}

fn spawn_background_overlay_monitor(app: AppHandle, state: Arc<ShellCoreState>) {
    std::thread::spawn(move || {
        let mut fullscreen_tick: u32 = 0;

        while !state.shutting_down.load(Ordering::SeqCst) {
            // Sleep on Condvar with 0% CPU whenever capsule is hidden & not fullscreen-suppressed.
            {
                let (lock, cvar) = &*state.worker_wake;
                let mut active = lock.lock().unwrap();
                while !*active && !state.shutting_down.load(Ordering::SeqCst) {
                    let fullscreen_waiting = {
                        let g = state.inner.lock().unwrap();
                        g.fullscreen_suppressed
                    };
                    if fullscreen_waiting {
                        let (guard, _) = cvar
                            .wait_timeout(active, Duration::from_millis(750))
                            .unwrap();
                        active = guard;
                        break;
                    } else {
                        active = cvar.wait(active).unwrap();
                    }
                }
            }

            if state.shutting_down.load(Ordering::SeqCst) {
                break;
            }

            let hwnd_raw = state.capsule_hwnd.load(Ordering::SeqCst);
            if hwnd_raw == 0 {
                std::thread::sleep(Duration::from_millis(50));
                continue;
            }

            #[cfg(windows)]
            {
                let (visible, collapsed, suppress_enabled, currently_suppressed, gaming_mode) = {
                    let g = state.inner.lock().unwrap();
                    (
                        g.capsule_visible,
                        g.capsule_collapsed,
                        g.settings.suppress_on_fullscreen,
                        g.fullscreen_suppressed,
                        g.settings.gaming_mode,
                    )
                };

                if visible && !state.is_dragging.load(Ordering::SeqCst) {
                    let sec = state.secondary_revealed.load(Ordering::SeqCst);
                    if let Some(should_ignore) =
                        win32_overlay::compute_cursor_should_ignore(hwnd_raw, collapsed, sec)
                    {
                        let _ = app.run_on_main_thread(move || {
                            win32_overlay::set_click_through_style(hwnd_raw, should_ignore);
                        });
                    }
                }

                fullscreen_tick = fullscreen_tick.wrapping_add(1);
                // Check fullscreen geometry roughly once per ~750 ms (22 * 34 ms) when visible, or every wake when suppressed.
                if suppress_enabled && (!visible || fullscreen_tick % 22 == 0) {
                    let cls = win32_overlay::classify_foreground_fullscreen(hwnd_raw);
                    let cls_label = String::from(cls.as_label());
                    let kind_changed = {
                        let mut g = state.inner.lock().unwrap();
                        if g.fullscreen_kind != cls_label {
                            g.fullscreen_kind = cls_label;
                            true
                        } else {
                            false
                        }
                    };

                    if cls.should_suppress() && visible {
                        hide_capsule_internal(&app, true);
                    } else if !cls.should_suppress() && currently_suppressed && !gaming_mode {
                        show_capsule_non_activating(&app, false);
                    } else if kind_changed {
                        let _ = broadcast_and_record(&app);
                    }
                }
            }

            std::thread::sleep(Duration::from_millis(34));
        }
    });
}

fn handle_second_instance_args(app: &AppHandle, argv: Vec<String>) {
    let state = app.state::<Arc<ShellCoreState>>();
    let harness_allowed = state.cli.automation_harness;
    {
        let mut g = state.inner.lock().unwrap();
        g.second_instance_activations += 1;
        g.last_second_instance_args = argv.iter().skip(1).cloned().collect();
    }

    let mut handled_specific = false;
    let mut i = 1;
    while i < argv.len() {
        match argv[i].as_str() {
            "--mission-control" => {
                let _ = open_or_focus_mission_control(app);
                handled_specific = true;
            }
            "--settings" => {
                let _ = open_or_focus_settings(app);
                handled_specific = true;
            }
            "--hide" => {
                hide_capsule_and_suspend(app);
                handled_specific = true;
            }
            "--show" => {
                show_capsule_non_activating(app, true);
                handled_specific = true;
            }
            "--gaming-on" => {
                apply_gaming_mode(app, true);
                handled_specific = true;
            }
            "--gaming-off" => {
                apply_gaming_mode(app, false);
                handled_specific = true;
            }
            "--ping-ipc" => {
                dispatch_ipc_intent_async(app, ShellUserIntent::Ping);
                handled_specific = true;
            }
            "--test-autostart-enable" if harness_allowed => {
                let _ = apply_autostart_setting(app, true);
                handled_specific = true;
            }
            "--test-autostart-disable" if harness_allowed => {
                let _ = apply_autostart_setting(app, false);
                handled_specific = true;
            }
            "--test-shortcut" if harness_allowed && i + 1 < argv.len() => {
                i += 1;
                let _ = register_or_replace_shortcut(app, &argv[i], true);
                handled_specific = true;
            }
            "--exit" => {
                initiate_graceful_shutdown(app);
                return;
            }
            _ => {}
        }
        i += 1;
    }

    if !handled_specific {
        show_capsule_non_activating(app, true);
    } else {
        let _ = broadcast_and_record(app);
    }
}

// ======================= Validated Tauri Commands =======================

#[tauri::command]
fn get_shell_snapshot(state: tauri::State<'_, Arc<ShellCoreState>>) -> ShellRuntimeSnapshot {
    build_snapshot(&state)
}

#[tauri::command]
fn record_capsule_boot_mark(
    kind: String,
    app: AppHandle,
    state: tauri::State<'_, Arc<ShellCoreState>>,
) -> ShellRuntimeSnapshot {
    let elapsed_ms = (state.cli.entry_instant.elapsed().as_secs_f64() * 1000.0 * 1000.0).round() / 1000.0;
    {
        let mut g = state.inner.lock().unwrap();
        match kind.as_str() {
            "first_frame" if g.startup_to_first_frame_ms.is_none() => {
                g.startup_to_first_frame_ms = Some(elapsed_ms);
            }
            "interactive" if g.startup_to_interactive_ms.is_none() => {
                g.startup_to_interactive_ms = Some(elapsed_ms);
            }
            _ => {}
        }
    }
    broadcast_and_record(&app)
}

#[tauri::command]
fn set_secondary_toolbar_revealed(
    revealed: bool,
    state: tauri::State<'_, Arc<ShellCoreState>>,
) {
    state.secondary_revealed.store(revealed, Ordering::SeqCst);
}

#[tauri::command]
fn begin_capsule_drag(window: WebviewWindow, app: AppHandle) -> Result<(), String> {
    if window.label() != "main" {
        return Err(String::from("ERR_UNAUTHORIZED_WINDOW: drag allowed on 'main' only"));
    }
    let state = app.state::<Arc<ShellCoreState>>().inner().clone();
    if state.is_dragging.swap(true, Ordering::SeqCst) {
        return Ok(());
    }
    let app_clone = app.clone();
    std::thread::spawn(move || {
        #[cfg(windows)]
        {
            let hwnd_raw = state.capsule_hwnd.load(Ordering::SeqCst);
            if hwnd_raw != 0 {
                if let Some((fx, fy, fdpi)) = win32_overlay::run_non_activating_drag_loop(hwnd_raw)
                {
                    let mut g = state.inner.lock().unwrap();
                    g.capsule_x = fx;
                    g.capsule_y = fy;
                    g.capsule_dpi = fdpi;
                    g.settings.capsule_x = Some(fx);
                    g.settings.capsule_y = Some(fy);
                    g.settings.saved_dpi = Some(fdpi);
                    let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
                }
            }
        }
        state.is_dragging.store(false, Ordering::SeqCst);
        let _ = broadcast_and_record(&app_clone);
    });
    Ok(())
}

#[tauri::command]
fn nudge_capsule_position(
    dx_logical: f64,
    dy_logical: f64,
    window: WebviewWindow,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    if window.label() != "main" {
        return Err(String::from("ERR_UNAUTHORIZED_WINDOW"));
    }
    let state = app.state::<Arc<ShellCoreState>>();
    #[cfg(windows)]
    {
        let hwnd_raw = state.capsule_hwnd.load(Ordering::SeqCst);
        if let Some((rect, dpi)) = win32_overlay::query_window_geometry_and_dpi(hwnd_raw) {
            let scale = (dpi as f64) / 96.0;
            let nx = rect.left + (dx_logical * scale).round() as i32;
            let ny = rect.top + (dy_logical * scale).round() as i32;
            let (fx, fy, fdpi) =
                win32_overlay::apply_or_restore_capsule_position(hwnd_raw, Some(nx), Some(ny))?;
            let mut g = state.inner.lock().unwrap();
            g.capsule_x = fx;
            g.capsule_y = fy;
            g.capsule_dpi = fdpi;
            g.settings.capsule_x = Some(fx);
            g.settings.capsule_y = Some(fy);
            g.settings.saved_dpi = Some(fdpi);
            let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
        }
    }
    Ok(broadcast_and_record(&app))
}

#[tauri::command]
fn restore_default_capsule_position(
    window: WebviewWindow,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    if !matches!(window.label(), "settings" | "mission-control") {
        return Err(String::from(
            "ERR_UNAUTHORIZED_WINDOW: position reset requires Settings or Mission Control",
        ));
    }
    let state = app.state::<Arc<ShellCoreState>>();
    #[cfg(windows)]
    {
        let hwnd_raw = state.capsule_hwnd.load(Ordering::SeqCst);
        if hwnd_raw != 0 {
            let (fx, fy, fdpi) =
                win32_overlay::apply_or_restore_capsule_position(hwnd_raw, None, None)?;
            let mut g = state.inner.lock().unwrap();
            g.capsule_x = fx;
            g.capsule_y = fy;
            g.capsule_dpi = fdpi;
            g.settings.capsule_x = None;
            g.settings.capsule_y = None;
            g.settings.saved_dpi = Some(fdpi);
            g.status_banner = Some(String::from("Capsule restored to default top-center position"));
            let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
        }
    }
    Ok(broadcast_and_record(&app))
}

#[tauri::command]
fn set_capsule_collapsed(collapsed: bool, app: AppHandle) -> ShellRuntimeSnapshot {
    let state = app.state::<Arc<ShellCoreState>>();
    let visible = {
        let mut g = state.inner.lock().unwrap();
        g.capsule_collapsed = collapsed;
        g.settings.start_collapsed = collapsed;
        if g.capsule_visible {
            g.lifecycle = if collapsed {
                ShellLifecycleState::RunningCollapsed
            } else {
                ShellLifecycleState::RunningVisible
            };
        }
        let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
        g.capsule_visible
    };
    dispatch_ipc_intent_async(
        &app,
        ShellUserIntent::SetCapsuleVisibility { visible, collapsed },
    );
    broadcast_and_record(&app)
}

#[tauri::command]
fn set_capsule_visibility(visible: bool, app: AppHandle) -> ShellRuntimeSnapshot {
    if visible {
        show_capsule_non_activating(&app, true);
    } else {
        hide_capsule_and_suspend(&app);
    }
    let state = app.state::<Arc<ShellCoreState>>();
    build_snapshot(&state)
}

#[tauri::command]
fn set_voice_input_requested(requested: bool, app: AppHandle) -> ShellRuntimeSnapshot {
    let state = app.state::<Arc<ShellCoreState>>();
    {
        let mut g = state.inner.lock().unwrap();
        g.settings.voice_input_requested = requested;
        g.status_banner = Some(format!(
            "Mic preference saved ({}) — Voice engine not connected yet (P0-07 shell only)",
            if requested { "ON" } else { "OFF" }
        ));
        let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
    }
    dispatch_ipc_intent_async(&app, ShellUserIntent::VoiceInputRequested { requested });
    broadcast_and_record(&app)
}

#[tauri::command]
fn set_gaming_mode(enabled: bool, app: AppHandle) -> ShellRuntimeSnapshot {
    apply_gaming_mode(&app, enabled)
}

#[tauri::command]
fn update_visibility_preferences(
    hide_capsule_in_gaming_mode: bool,
    suppress_on_fullscreen: bool,
    window: WebviewWindow,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    if window.label() != "settings" {
        return Err(String::from(
            "ERR_UNAUTHORIZED_WINDOW: preferences can only be changed from Settings",
        ));
    }
    let state = app.state::<Arc<ShellCoreState>>();
    {
        let mut g = state.inner.lock().unwrap();
        g.settings.hide_capsule_in_gaming_mode = hide_capsule_in_gaming_mode;
        g.settings.suppress_on_fullscreen = suppress_on_fullscreen;
        let _ = save_settings_atomic(&state.cli.settings_path, &g.settings);
    }
    Ok(broadcast_and_record(&app))
}

#[tauri::command]
fn update_global_shortcut(
    shortcut: String,
    window: WebviewWindow,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    if window.label() != "settings" {
        return Err(String::from(
            "ERR_UNAUTHORIZED_WINDOW: shortcut reconfiguration requires Settings window",
        ));
    }
    register_or_replace_shortcut(&app, &shortcut, true)
}

#[tauri::command]
fn set_autostart_enabled(
    enabled: bool,
    window: WebviewWindow,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    if window.label() != "settings" {
        return Err(String::from(
            "ERR_UNAUTHORIZED_WINDOW: Windows startup setting requires Settings window",
        ));
    }
    apply_autostart_setting(&app, enabled)
}

#[tauri::command]
fn open_mission_control(app: AppHandle) -> Result<ShellRuntimeSnapshot, String> {
    open_or_focus_mission_control(&app)
}

#[tauri::command]
fn open_settings(app: AppHandle) -> Result<ShellRuntimeSnapshot, String> {
    open_or_focus_settings(&app)
}

#[tauri::command]
fn request_demo_visual_state(
    visual_state: OrbitVisualState,
    app: AppHandle,
) -> Result<ShellRuntimeSnapshot, String> {
    validate_visual_state_request(visual_state, VisualStateSource::DemoPreview)?;
    let state = app.state::<Arc<ShellCoreState>>();
    {
        let mut g = state.inner.lock().unwrap();
        g.visual_state = visual_state;
        g.visual_state_source = if visual_state == OrbitVisualState::Idle {
            VisualStateSource::ShellDefault
        } else {
            VisualStateSource::DemoPreview
        };
        g.status_banner = if visual_state == OrbitVisualState::Idle {
            None
        } else {
            Some(format!("Demo visual preview: {:?} (no live engine)", visual_state))
        };
    }
    Ok(broadcast_and_record(&app))
}

#[tauri::command]
fn ping_core_ipc(app: AppHandle) -> Result<ShellRuntimeSnapshot, String> {
    let state = app.state::<Arc<ShellCoreState>>();
    let seq = state.ipc_seq.fetch_add(1, Ordering::SeqCst) + 1;
    let pipe_path = state.real_pipe_path.clone();

    #[cfg(windows)]
    {
        match ipc_client::send_intent_roundtrip(&pipe_path, seq, &ShellUserIntent::Ping) {
            Ok((resp, rtt_ms)) => {
                let mut g = state.inner.lock().unwrap();
                g.ipc.connected = true;
                g.ipc.last_ping_rtt_ms = Some(rtt_ms);
                g.ipc.messages_sent += 1;
                g.ipc.last_core_message = Some(format!("{}:{}", resp.kind, resp.message_type));
                g.ipc.last_error = None;
            }
            Err(err) => {
                let mut g = state.inner.lock().unwrap();
                g.ipc.connected = false;
                g.ipc.last_error = Some(err);
            }
        }
    }
    Ok(broadcast_and_record(&app))
}

#[tauri::command]
fn save_evidence_png(
    file_name: String,
    png_bytes: Vec<u8>,
    state: tauri::State<'_, Arc<ShellCoreState>>,
) -> Result<(), String> {
    let base_dir = state
        .cli
        .evidence_dir
        .as_ref()
        .ok_or_else(|| String::from("ERR_EVIDENCE_DISABLED: --evidence-dir not provided on host CLI"))?;

    if file_name.is_empty()
        || !file_name.ends_with(".png")
        || file_name.contains("..")
        || !file_name
            .chars()
            .all(|c| c.is_ascii_alphanumeric() || c == '_' || c == '-' || c == '.')
    {
        return Err(format!("Rejected unsafe screenshot filename '{}'", file_name));
    }

    fs::create_dir_all(base_dir).map_err(|e| e.to_string())?;
    fs::write(base_dir.join(&file_name), png_bytes).map_err(|e| e.to_string())
}

// ======================= Application Entry =======================

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let entry_instant = Instant::now();
    let process_entry_utc_ms = now_utc_ms();
    let cli = parse_cli_args(entry_instant, process_entry_utc_ms);
    let initial_settings = load_settings_from_disk(&cli.settings_path);

    #[cfg(windows)]
    let real_pipe_path = cli
        .pipe_override
        .clone()
        .unwrap_or_else(ipc_client::default_pipe_full_path);
    #[cfg(not(windows))]
    let real_pipe_path = String::from("unix-unsupported");

    let display_pipe_name = if cli.pipe_override.is_some() {
        real_pipe_path.clone()
    } else {
        String::from(r"\\.\pipe\Orbit.Core.P007.v1.<CURRENT_USER_SID>")
    };

    let initial_collapsed = initial_settings.start_collapsed;
    let initial_shortcut = initial_settings.global_shortcut.clone();
    let start_hidden =
        cli.start_hidden || (initial_settings.gaming_mode && initial_settings.hide_capsule_in_gaming_mode);

    let core_state = Arc::new(ShellCoreState {
        cli,
        real_pipe_path,
        capsule_hwnd: AtomicIsize::new(0),
        shutting_down: AtomicBool::new(false),
        is_dragging: AtomicBool::new(false),
        secondary_revealed: AtomicBool::new(false),
        ipc_seq: AtomicU64::new(0),
        worker_wake: Arc::new((Mutex::new(!start_hidden), Condvar::new())),
        inner: Mutex::new(ShellMutableData {
            settings: initial_settings,
            lifecycle: ShellLifecycleState::Starting,
            capsule_visible: !start_hidden,
            capsule_collapsed: initial_collapsed,
            capsule_x: 0,
            capsule_y: 0,
            capsule_dpi: 96,
            startup_to_first_frame_ms: None,
            startup_to_interactive_ms: None,
            visual_state: OrbitVisualState::Idle,
            visual_state_source: VisualStateSource::ShellDefault,
            fullscreen_suppressed: false,
            fullscreen_kind: String::from("none"),
            autostart_enabled: false,
            mission_control_open: false,
            settings_open: false,
            second_instance_activations: 0,
            last_second_instance_args: Vec::new(),
            shortcut: ShortcutRuntimeStatus {
                configured_shortcut: initial_shortcut.clone(),
                is_registered: false,
                status_kind: String::from("unregistered"),
                last_error: None,
                trigger_count: 0,
            },
            webview_suspend: WebViewSuspendSnapshot::default(),
            ipc: IpcRuntimeStatus {
                pipe_name: display_pipe_name,
                connected: false,
                last_ping_rtt_ms: None,
                messages_sent: 0,
                rejections_received: 0,
                last_core_message: None,
                last_error: Some(String::from("Not probed yet")),
            },
            status_banner: None,
            ex_style_bitmask: 0,
        }),
        tray_handles: Mutex::new(None),
    });

    let app = tauri::Builder::default()
        // 1. Single-instance plugin MUST be registered first (Part H).
        .plugin(tauri_plugin_single_instance::init(|app_handle, argv, _cwd| {
            handle_second_instance_args(app_handle, argv);
        }))
        // 2. Global shortcut plugin (Part G).
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        // 3. Current-user Windows autostart plugin, strictly opt-in / off by default (Part L).
        .plugin(
            tauri_plugin_autostart::Builder::new()
                .app_name("ORBIT.P007.Shell")
                .arg("--autostart")
                .build(),
        )
        .manage(core_state.clone())
        .setup(move |app| {
            let handle = app.handle().clone();
            let autostart_now = handle.autolaunch().is_enabled().unwrap_or(false);
            let (gaming_now, saved_x, saved_y) = {
                let mut g = core_state.inner.lock().unwrap();
                g.autostart_enabled = autostart_now;
                (
                    g.settings.gaming_mode,
                    g.settings.capsule_x,
                    g.settings.capsule_y,
                )
            };

            // Initialize single System Tray icon & menu (Part F).
            let tray_handles = build_system_tray(&handle, gaming_now, autostart_now)?;
            if let Ok(mut tg) = core_state.tray_handles.lock() {
                *tg = Some(tray_handles);
            }

            // Harden "main" floating capsule window with Win32 WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW,
            // WM_MOUSEACTIVATE -> MA_NOACTIVATE subclass, and DPI/work-area clamped position (Part I).
            if let Some(main_win) = app.get_webview_window("main") {
                #[cfg(windows)]
                if let Ok(hwnd) = main_win.hwnd() {
                    let hwnd_raw = hwnd.0 as isize;
                    core_state.capsule_hwnd.store(hwnd_raw, Ordering::SeqCst);

                    if let Ok(ex_mask) = win32_overlay::apply_non_activating_overlay_styles(hwnd_raw)
                    {
                        core_state.inner.lock().unwrap().ex_style_bitmask = ex_mask;
                    }
                    if let Ok((fx, fy, fdpi)) =
                        win32_overlay::apply_or_restore_capsule_position(hwnd_raw, saved_x, saved_y)
                    {
                        let mut g = core_state.inner.lock().unwrap();
                        g.capsule_x = fx;
                        g.capsule_y = fy;
                        g.capsule_dpi = fdpi;
                    }
                }

                // Prevent capsule Close / Alt+F4 from terminating ORBIT; hide to tray instead (Part F / H).
                let handle_for_close = handle.clone();
                main_win.on_window_event(move |ev| {
                    if let WindowEvent::CloseRequested { api, .. } = ev {
                        let st = handle_for_close.state::<Arc<ShellCoreState>>();
                        if !st.shutting_down.load(Ordering::SeqCst) {
                            api.prevent_close();
                            hide_capsule_and_suspend(&handle_for_close);
                        }
                    }
                });
            }

            // Register initial global shortcut with conflict handling (Part G).
            let _ = register_or_replace_shortcut(&handle, &initial_shortcut, false);

            // Transition Starting -> initial running state.
            if start_hidden {
                hide_capsule_and_suspend(&handle);
            } else {
                {
                    let mut g = core_state.inner.lock().unwrap();
                    g.lifecycle = if initial_collapsed {
                        ShellLifecycleState::RunningCollapsed
                    } else {
                        ShellLifecycleState::RunningVisible
                    };
                }
                let _ = broadcast_and_record(&handle);
            }

            if core_state.cli.open_mission_control_on_start {
                let _ = open_or_focus_mission_control(&handle);
            }
            if core_state.cli.open_settings_on_start {
                let _ = open_or_focus_settings(&handle);
            }

            // Non-blocking initial Named Pipe probe (succeeds if .NET 10 stub is online, clean offline status otherwise).
            dispatch_ipc_intent_async(&handle, ShellUserIntent::GetCoreStatus);

            // Start hit-test + fullscreen suppression monitor thread (sleeps at 0% CPU when hidden).
            spawn_background_overlay_monitor(handle, core_state.clone());

            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            get_shell_snapshot,
            record_capsule_boot_mark,
            set_secondary_toolbar_revealed,
            begin_capsule_drag,
            nudge_capsule_position,
            restore_default_capsule_position,
            set_capsule_collapsed,
            set_capsule_visibility,
            set_voice_input_requested,
            set_gaming_mode,
            update_visibility_preferences,
            update_global_shortcut,
            set_autostart_enabled,
            open_mission_control,
            open_settings,
            request_demo_visual_state,
            ping_core_ipc,
            save_evidence_png
        ])
        .build(tauri::generate_context!())
        .expect("error while building ORBIT P0-07 Tauri desktop shell");

    app.run(|app_handle, event| {
        if let RunEvent::ExitRequested { api, .. } = event {
            let st = app_handle.state::<Arc<ShellCoreState>>();
            if !st.shutting_down.load(Ordering::SeqCst) {
                api.prevent_exit();
            } else if let Ok(mut g) = st.inner.lock() {
                g.lifecycle = ShellLifecycleState::Stopped;
            }
        }
    });
}
