use serde::Serialize;
use std::fs;
use std::path::PathBuf;
use std::sync::Mutex;
use std::time::{Instant, SystemTime, UNIX_EPOCH};
use tauri::window::{Effect, EffectsBuilder};
use tauri::{LogicalPosition, Manager, Position, State};

struct HostConfig {
    entry_instant: Instant,
    process_entry_utc_ms: u128,
    demo_mode: bool,
    static_rest: bool,
    bench_out_path: Option<PathBuf>,
    stress_out_path: Option<PathBuf>,
    bench_state: Option<String>,
    capture_screenshots_dir: Option<PathBuf>,
    frost_mode: String,
    backdrop_kind: Option<String>,
    hold_seconds: u64,
    native_backdrop_status: Mutex<String>,
}

#[derive(Serialize)]
struct LaunchContextDto {
    process_entry_utc_ms: u128,
    demo_mode: bool,
    static_rest: bool,
    bench_mode: bool,
    stress_mode: bool,
    bench_state: Option<String>,
    capture_screenshots_mode: bool,
    frost_mode: String,
    native_backdrop_status: String,
    backdrop_kind: Option<String>,
    hold_seconds: u64,
}

#[derive(Serialize)]
struct LifecycleMarkDto {
    kind: String,
    utc_ms: u128,
    elapsed_from_entry_ms: f64,
}

fn now_utc_ms() -> u128 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis())
        .unwrap_or(0)
}

fn parse_cli_args(entry_instant: Instant, entry_utc_ms: u128) -> HostConfig {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut demo_mode = false;
    let mut static_rest = false;
    let mut bench_out_path = None;
    let mut stress_out_path = None;
    let mut bench_state = None;
    let mut capture_screenshots_dir = None;
    let mut frost_mode = String::from("simulated");
    let mut backdrop_kind = None;
    let mut hold_seconds = 0u64;

    let mut i = 0;
    while i < args.len() {
        let a = args[i].to_ascii_lowercase();
        match a.as_str() {
            "--demo" => demo_mode = true,
            "--static-rest" => static_rest = true,
            "--bench" if i + 1 < args.len() => {
                i += 1;
                bench_out_path = Some(PathBuf::from(&args[i]));
            }
            "--stress" if i + 1 < args.len() => {
                i += 1;
                stress_out_path = Some(PathBuf::from(&args[i]));
            }
            "--bench-state" if i + 1 < args.len() => {
                i += 1;
                let s = args[i].to_ascii_lowercase();
                if s == "static-rest" {
                    static_rest = true;
                }
                bench_state = Some(s);
            }
            "--capture-screenshots" if i + 1 < args.len() => {
                i += 1;
                capture_screenshots_dir = Some(PathBuf::from(&args[i]));
            }
            "--frost" if i + 1 < args.len() => {
                i += 1;
                frost_mode = args[i].to_ascii_lowercase();
            }
            "--backdrop" => {
                if i + 1 < args.len() && !args[i + 1].starts_with("--") {
                    i += 1;
                    backdrop_kind = Some(args[i].to_ascii_lowercase());
                } else {
                    backdrop_kind = Some(String::from("aurora"));
                }
            }
            "--hold-seconds" if i + 1 < args.len() => {
                i += 1;
                hold_seconds = args[i].parse::<u64>().unwrap_or(0);
            }
            _ => {}
        }
        i += 1;
    }

    HostConfig {
        entry_instant,
        process_entry_utc_ms: entry_utc_ms,
        demo_mode,
        static_rest,
        bench_out_path,
        stress_out_path,
        bench_state,
        capture_screenshots_dir,
        frost_mode,
        backdrop_kind,
        hold_seconds,
        native_backdrop_status: Mutex::new(String::from("SimulatedFrost")),
    }
}

#[tauri::command]
fn get_launch_context(cfg: State<'_, HostConfig>) -> LaunchContextDto {
    let status = cfg
        .native_backdrop_status
        .lock()
        .map(|g| g.clone())
        .unwrap_or_else(|_| String::from("Unknown"));

    LaunchContextDto {
        process_entry_utc_ms: cfg.process_entry_utc_ms,
        demo_mode: cfg.demo_mode,
        static_rest: cfg.static_rest,
        bench_mode: cfg.bench_out_path.is_some(),
        stress_mode: cfg.stress_out_path.is_some(),
        bench_state: cfg.bench_state.clone(),
        capture_screenshots_mode: cfg.capture_screenshots_dir.is_some(),
        frost_mode: cfg.frost_mode.clone(),
        native_backdrop_status: status,
        backdrop_kind: cfg.backdrop_kind.clone(),
        hold_seconds: cfg.hold_seconds,
    }
}

#[tauri::command]
fn record_lifecycle_mark(kind: String, cfg: State<'_, HostConfig>) -> LifecycleMarkDto {
    let elapsed_ms = cfg.entry_instant.elapsed().as_secs_f64() * 1000.0;
    let rounded = (elapsed_ms * 1000.0).round() / 1000.0;
    LifecycleMarkDto {
        kind,
        utc_ms: now_utc_ms(),
        elapsed_from_entry_ms: rounded,
    }
}

/// Narrow host-path-locked benchmark/stress report writer:
/// The frontend CANNOT choose the file path; output goes strictly to the host CLI `--bench` or `--stress` path.
#[tauri::command]
fn write_host_report(
    report_kind: String,
    json_payload: String,
    cfg: State<'_, HostConfig>,
) -> Result<(), String> {
    let target = match report_kind.as_str() {
        "bench" => cfg.bench_out_path.as_ref(),
        "stress" => cfg.stress_out_path.as_ref(),
        _ => return Err(format!("Unsupported report_kind '{}'", report_kind)),
    }
    .ok_or_else(|| format!("No host CLI output path was authorized for '{}'", report_kind))?;

    if let Some(parent) = target.parent() {
        if !parent.as_os_str().is_empty() {
            fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
    }
    fs::write(target, json_payload.as_bytes()).map_err(|e| e.to_string())
}

/// Narrow screenshot capture writer used only when `--capture-screenshots <dir>` is passed on the host CLI.
/// Rejects path traversal or arbitrary extensions.
#[tauri::command]
fn save_screenshot_png(
    file_name: String,
    png_bytes: Vec<u8>,
    cfg: State<'_, HostConfig>,
) -> Result<(), String> {
    let base_dir = cfg
        .capture_screenshots_dir
        .as_ref()
        .ok_or_else(|| String::from("Screenshot capture was not enabled via host CLI"))?;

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
    let out_path = base_dir.join(&file_name);
    fs::write(out_path, png_bytes).map_err(|e| e.to_string())
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let entry_instant = Instant::now();
    let entry_utc_ms = now_utc_ms();
    let host_cfg = parse_cli_args(entry_instant, entry_utc_ms);

    tauri::Builder::default()
        .manage(host_cfg)
        .setup(|app| {
            if let Some(win) = app.get_webview_window("main") {
                // Position top-center of primary monitor (8 logical px from top), matching WPF
                if let Ok(Some(mon)) = win.primary_monitor() {
                    let scale = mon.scale_factor();
                    let mon_pos = mon.position();
                    let mon_size = mon.size();
                    let logical_w = (mon_size.width as f64) / scale;
                    let logical_x = ((mon_pos.x as f64) / scale) + (logical_w - 300.0) * 0.5;
                    let logical_y = ((mon_pos.y as f64) / scale) + 8.0;
                    let _ = win.set_position(Position::Logical(LogicalPosition::new(
                        logical_x.round(),
                        logical_y.round(),
                    )));
                }

                // Section 12 native Windows backdrop tests (when requested via --frost)
                let cfg = app.state::<HostConfig>();
                let status_str = match cfg.frost_mode.as_str() {
                    "acrylic" | "dwm-acrylic" => {
                        let eff = EffectsBuilder::new().effect(Effect::Acrylic).build();
                        match win.set_effects(eff) {
                            Ok(()) => String::from("TauriEffectAcrylic(Ok)"),
                            Err(e) => format!("TauriEffectAcrylic(Err:{})", e),
                        }
                    }
                    "mica" => {
                        let eff = EffectsBuilder::new().effect(Effect::Mica).build();
                        match win.set_effects(eff) {
                            Ok(()) => String::from("TauriEffectMica(Ok)"),
                            Err(e) => format!("TauriEffectMica(Err:{})", e),
                        }
                    }
                    "css-backdrop" => String::from("CssBackdropFilterBlur16px"),
                    _ => String::from("SimulatedFrost"),
                };
                if let Ok(mut guard) = cfg.native_backdrop_status.lock() {
                    *guard = status_str;
                }
            }
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            get_launch_context,
            record_lifecycle_mark,
            write_host_report,
            save_screenshot_png
        ])
        .run(tauri::generate_context!())
        .expect("error while running ORBIT P0-06 Tauri prototype");
}
