use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

/// Explicit application lifecycle state machine (Part H).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ShellLifecycleState {
    Stopped,
    Starting,
    RunningVisible,
    RunningCollapsed,
    RunningHidden,
    Suspending,
    Suspended,
    Resuming,
    ShuttingDown,
}

impl ShellLifecycleState {
    pub fn is_capsule_shown(self) -> bool {
        matches!(self, Self::RunningVisible | Self::RunningCollapsed | Self::Resuming)
    }

    pub fn transition_to(self, next: Self) -> Result<Self, String> {
        let valid = match (self, next) {
            (_, Self::ShuttingDown) => true,
            (Self::ShuttingDown, Self::Stopped) => true,
            (Self::ShuttingDown, _) => false,
            (Self::Stopped, Self::Starting) => true,
            (
                Self::Starting,
                Self::RunningVisible | Self::RunningCollapsed | Self::RunningHidden,
            ) => true,
            (
                Self::RunningVisible,
                Self::RunningCollapsed
                | Self::RunningHidden
                | Self::Suspending
                | Self::RunningVisible,
            ) => true,
            (
                Self::RunningCollapsed,
                Self::RunningVisible
                | Self::RunningHidden
                | Self::Suspending
                | Self::RunningCollapsed,
            ) => true,
            (
                Self::RunningHidden,
                Self::Suspending
                | Self::Suspended
                | Self::Resuming
                | Self::RunningVisible
                | Self::RunningCollapsed
                | Self::RunningHidden,
            ) => true,
            (
                Self::Suspending,
                Self::Suspended
                | Self::RunningHidden
                | Self::Resuming
                | Self::RunningVisible
                | Self::RunningCollapsed,
            ) => true,
            (
                Self::Suspended,
                Self::Resuming | Self::RunningVisible | Self::RunningCollapsed | Self::Suspended,
            ) => true,
            (
                Self::Resuming,
                Self::RunningVisible | Self::RunningCollapsed | Self::RunningHidden,
            ) => true,
            _ => false,
        };

        if valid {
            Ok(next)
        } else {
            Err(format!(
                "Invalid shell lifecycle transition: {:?} -> {:?}",
                self, next
            ))
        }
    }
}

/// Deterministic orb visual state contract (Part E2).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum OrbitVisualState {
    Idle,
    Listening,
    Thinking,
    Speaking,
    Executing,
    Guardian,
    Blocked,
}

/// Origin tag separating UI demo previews from authorized engine notifications (Part E2).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum VisualStateSource {
    ShellDefault,
    DemoPreview,
    CoreIpcAuthorized,
}

pub fn validate_visual_state_request(
    state: OrbitVisualState,
    source: VisualStateSource,
) -> Result<(), String> {
    if state == OrbitVisualState::Guardian && source != VisualStateSource::CoreIpcAuthorized {
        return Err(String::from(
            "ERR_GUARDIAN_SOURCE_REQUIRED: 'guardian' visual state is restricted to an authorized Policy Broker / Guardian engine source (not connected in P0-07).",
        ));
    }
    Ok(())
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ShortcutRuntimeStatus {
    pub configured_shortcut: String,
    pub is_registered: bool,
    pub status_kind: String,
    pub last_error: Option<String>,
    pub trigger_count: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct WebViewSuspendSnapshot {
    pub attempts: u64,
    pub successes: u64,
    pub failures: u64,
    pub is_currently_suspended: bool,
    pub last_attempt_utc_ms: u128,
    pub last_hresult_ok: Option<bool>,
    pub last_is_successful: Option<bool>,
    pub last_resume_latency_ms: Option<f64>,
    pub last_show_latency_ms: Option<f64>,
    pub last_hide_latency_ms: Option<f64>,
    pub last_detail: String,
}

impl Default for WebViewSuspendSnapshot {
    fn default() -> Self {
        Self {
            attempts: 0,
            successes: 0,
            failures: 0,
            is_currently_suspended: false,
            last_attempt_utc_ms: 0,
            last_hresult_ok: None,
            last_is_successful: None,
            last_resume_latency_ms: None,
            last_show_latency_ms: None,
            last_hide_latency_ms: None,
            last_detail: String::from("Not attempted yet"),
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct IpcRuntimeStatus {
    pub pipe_name: String,
    pub connected: bool,
    pub last_ping_rtt_ms: Option<f64>,
    pub messages_sent: u64,
    pub rejections_received: u64,
    pub last_core_message: Option<String>,
    pub last_error: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ShellSettings {
    pub schema_version: u32,
    pub global_shortcut: String,
    pub capsule_x: Option<i32>,
    pub capsule_y: Option<i32>,
    pub saved_dpi: Option<u32>,
    pub gaming_mode: bool,
    pub hide_capsule_in_gaming_mode: bool,
    pub suppress_on_fullscreen: bool,
    pub start_collapsed: bool,
    pub voice_input_requested: bool,
}

impl Default for ShellSettings {
    fn default() -> Self {
        Self {
            schema_version: 1,
            global_shortcut: String::from("Ctrl+Alt+O"),
            capsule_x: None,
            capsule_y: None,
            saved_dpi: None,
            gaming_mode: false,
            hide_capsule_in_gaming_mode: true,
            suppress_on_fullscreen: true,
            start_collapsed: false,
            voice_input_requested: true,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ShellRuntimeSnapshot {
    pub pid: u32,
    pub capsule_hwnd: isize,
    pub ex_style_hex: String,
    pub process_entry_utc_ms: u128,
    pub snapshot_utc_ms: u128,
    pub startup_to_first_frame_ms: Option<f64>,
    pub startup_to_interactive_ms: Option<f64>,
    pub lifecycle_state: ShellLifecycleState,
    pub capsule_visible: bool,
    pub capsule_collapsed: bool,
    pub capsule_x: i32,
    pub capsule_y: i32,
    pub capsule_dpi: u32,
    pub visual_state: OrbitVisualState,
    pub visual_state_source: VisualStateSource,
    pub voice_input_requested: bool,
    pub voice_engine_status: String,
    pub gaming_mode: bool,
    pub hide_capsule_in_gaming_mode: bool,
    pub suppress_on_fullscreen: bool,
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
}

pub fn now_utc_ms() -> u128 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0)
}

pub fn default_settings_path() -> PathBuf {
    if let Ok(local_app_data) = std::env::var("LOCALAPPDATA") {
        PathBuf::from(local_app_data)
            .join("Orbit")
            .join("P0-07")
            .join("shell-settings.json")
    } else {
        PathBuf::from("shell-settings.json")
    }
}

pub fn load_settings_from_disk(path: &Path) -> ShellSettings {
    match fs::read_to_string(path) {
        Ok(raw) => serde_json::from_str::<ShellSettings>(&raw).unwrap_or_default(),
        Err(_) => ShellSettings::default(),
    }
}

pub fn save_settings_atomic(path: &Path, settings: &ShellSettings) -> Result<(), String> {
    if let Some(parent) = path.parent() {
        if !parent.as_os_str().is_empty() {
            fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
    }
    let json = serde_json::to_string_pretty(settings).map_err(|e| e.to_string())?;
    let tmp = path.with_extension("json.tmp");
    fs::write(&tmp, json.as_bytes()).map_err(|e| e.to_string())?;
    fs::rename(&tmp, path).or_else(|_| {
        fs::copy(&tmp, path).map_err(|e| e.to_string())?;
        let _ = fs::remove_file(&tmp);
        Ok(())
    })
}

pub fn write_telemetry_atomic(
    telemetry_path: Option<&Path>,
    snapshot: &ShellRuntimeSnapshot,
) -> Result<(), String> {
    let Some(path) = telemetry_path else {
        return Ok(());
    };
    if let Some(parent) = path.parent() {
        if !parent.as_os_str().is_empty() {
            fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
    }
    let json = serde_json::to_string_pretty(snapshot).map_err(|e| e.to_string())?;
    let tmp = path.with_extension("telemetry.tmp");
    fs::write(&tmp, json.as_bytes()).map_err(|e| e.to_string())?;
    fs::rename(&tmp, path).or_else(|_| {
        fs::copy(&tmp, path).map_err(|e| e.to_string())?;
        let _ = fs::remove_file(&tmp);
        Ok(())
    })
}

/// Computes the default top-center physical position (8 logical px below work-area top).
pub fn default_top_center_position(
    work_left: i32,
    work_top: i32,
    work_right: i32,
    work_bottom: i32,
    win_phys_w: i32,
    win_phys_h: i32,
    dpi: u32,
) -> (i32, i32) {
    let scale = (dpi.max(96) as f64) / 96.0;
    let top_offset_phys = (8.0 * scale).round() as i32;
    let work_w = (work_right - work_left).max(win_phys_w);
    let x = work_left + (work_w - win_phys_w) / 2;
    let y = work_top + top_offset_phys;
    clamp_window_to_work_area(
        x,
        y,
        win_phys_w,
        win_phys_h,
        work_left,
        work_top,
        work_right,
        work_bottom,
    )
}

/// Clamps the host window inside the monitor's usable work area (`rcWork`), ensuring the
/// capsule never lands off-screen if a secondary monitor disappears or DPI/resolution changes.
pub fn clamp_window_to_work_area(
    x: i32,
    y: i32,
    win_phys_w: i32,
    win_phys_h: i32,
    work_left: i32,
    work_top: i32,
    work_right: i32,
    work_bottom: i32,
) -> (i32, i32) {
    let max_x = (work_right - win_phys_w).max(work_left);
    let max_y = (work_bottom - win_phys_h).max(work_top);
    (x.clamp(work_left, max_x), y.clamp(work_top, max_y))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn p007_lifecycle_transitions_enforce_state_machine() {
        let s = ShellLifecycleState::Stopped;
        let s = s.transition_to(ShellLifecycleState::Starting).unwrap();
        let s = s
            .transition_to(ShellLifecycleState::RunningVisible)
            .unwrap();
        let s = s
            .transition_to(ShellLifecycleState::RunningCollapsed)
            .unwrap();
        let s = s.transition_to(ShellLifecycleState::RunningHidden).unwrap();
        let s = s.transition_to(ShellLifecycleState::Suspending).unwrap();
        let s = s.transition_to(ShellLifecycleState::Suspended).unwrap();
        let s = s.transition_to(ShellLifecycleState::Resuming).unwrap();
        let s = s
            .transition_to(ShellLifecycleState::RunningVisible)
            .unwrap();
        let s = s.transition_to(ShellLifecycleState::ShuttingDown).unwrap();
        assert!(s.transition_to(ShellLifecycleState::RunningVisible).is_err());
        let s = s.transition_to(ShellLifecycleState::Stopped).unwrap();
        assert_eq!(s, ShellLifecycleState::Stopped);
    }

    #[test]
    fn p007_guardian_state_rejected_without_authorized_source() {
        assert!(
            validate_visual_state_request(
                OrbitVisualState::Guardian,
                VisualStateSource::DemoPreview
            )
            .is_err()
        );
        assert!(
            validate_visual_state_request(
                OrbitVisualState::Guardian,
                VisualStateSource::ShellDefault
            )
            .is_err()
        );
        assert!(
            validate_visual_state_request(
                OrbitVisualState::Guardian,
                VisualStateSource::CoreIpcAuthorized
            )
            .is_ok()
        );
        assert!(
            validate_visual_state_request(
                OrbitVisualState::Listening,
                VisualStateSource::DemoPreview
            )
            .is_ok()
        );
    }

    #[test]
    fn p007_bounds_clamping_recovers_offscreen_and_missing_monitor_positions() {
        // 1920x1080 @ 125% DPI (120 DPI), taskbar at bottom (rcWork: 0, 0, 1920, 1032), window 325x125 phys
        let (dx, dy) = default_top_center_position(0, 0, 1920, 1032, 325, 125, 120);
        assert_eq!(dx, (1920 - 325) / 2);
        assert_eq!(dy, 10);

        // Disappeared right monitor (x=4200, y=300) clamps cleanly inside primary work area
        let (cx, cy) = clamp_window_to_work_area(4200, 300, 325, 125, 0, 0, 1920, 1032);
        assert_eq!(cx, 1920 - 325);
        assert_eq!(cy, 300);

        // Negative disappeared left/top monitor (-3000, -1500) clamps to (0, 0)
        let (nx, ny) = clamp_window_to_work_area(-3000, -1500, 325, 125, 0, 0, 1920, 1032);
        assert_eq!(nx, 0);
        assert_eq!(ny, 0);
    }
}
