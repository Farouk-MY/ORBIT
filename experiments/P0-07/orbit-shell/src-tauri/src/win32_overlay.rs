#[cfg(windows)]
use std::collections::HashMap;
#[cfg(windows)]
use std::sync::{Mutex, OnceLock};

#[cfg(windows)]
use windows::Win32::{
    Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM},
    Graphics::Gdi::{
        GetMonitorInfoW, MonitorFromRect, MonitorFromWindow, MONITORINFO, MONITOR_DEFAULTTONEAREST,
        MONITOR_DEFAULTTONULL, MONITOR_DEFAULTTOPRIMARY,
    },
    UI::{
        HiDpi::GetDpiForWindow,
        Input::KeyboardAndMouse::{GetAsyncKeyState, VK_LBUTTON},
        Shell::{
            SHQueryUserNotificationState, QUNS_PRESENTATION_MODE, QUNS_RUNNING_D3D_FULL_SCREEN,
        },
        WindowsAndMessaging::{
            CallWindowProcW, GetClassNameW, GetCursorPos, GetForegroundWindow, GetWindowLongPtrW,
            GetWindowRect, GetWindowThreadProcessId, IsIconic, IsWindowVisible, SetWindowLongPtrW,
            SetWindowPos, ShowWindow, GWLP_WNDPROC, GWL_EXSTYLE, GWL_STYLE, HWND_TOPMOST,
            MA_NOACTIVATE, SWP_FRAMECHANGED, SWP_HIDEWINDOW, SWP_NOACTIVATE, SWP_NOMOVE,
            SWP_NOSIZE, SWP_NOZORDER, SWP_SHOWWINDOW, SW_HIDE, SW_SHOWNOACTIVATE, WM_MOUSEACTIVATE,
            WNDPROC, WS_CAPTION, WS_EX_APPWINDOW, WS_EX_LAYERED, WS_EX_NOACTIVATE,
            WS_EX_TOOLWINDOW, WS_EX_TRANSPARENT, WS_MAXIMIZE,
        },
    },
};

use crate::lifecycle::{clamp_window_to_work_area, default_top_center_position};

pub const WINDOW_LOGICAL_W: f64 = 260.0;
pub const WINDOW_LOGICAL_H: f64 = 100.0;
pub const MARGIN_X: f64 = 20.0;
pub const MARGIN_Y: f64 = 20.0;
pub const CAPSULE_W: f64 = 220.0;
pub const CAPSULE_H: f64 = 68.0;
pub const ORB_CENTER_X: f64 = 83.7;
pub const ORB_CENTER_Y: f64 = 34.2;

/// Analytic signed-distance / geometric hit test for the 220x68 capsule pill (or Ø48 collapsed pod)
/// plus the 60x16 secondary hover toolbar bridge inside the 260x100 logical host window.
/// Returns `true` when mouse events should be delivered to the capsule, and `false` when the cursor
/// is over an outer transparent region that must pass clicks through to underlying windows.
pub fn is_point_in_interactive_capsule(
    lx: f64,
    ly: f64,
    collapsed: bool,
    secondary_open_or_near: bool,
) -> bool {
    if !(0.0..=WINDOW_LOGICAL_W).contains(&lx) || !(0.0..=WINDOW_LOGICAL_H).contains(&ly) {
        return false;
    }

    if collapsed {
        let cx = MARGIN_X + ORB_CENTER_X; // 103.7
        let cy = MARGIN_Y + ORB_CENTER_Y; // 54.2
        let dx = lx - cx;
        let dy = ly - cy;
        let r = 25.5; // 24.0 pod radius + 1.5 px border hit comfort
        if dx * dx + dy * dy <= r * r {
            return true;
        }
        // Secondary toolbar bridge above collapsed orb pod: x in [71.7, 135.7], y in [1.0, 32.0]
        if secondary_open_or_near && (cx - 32.0..=cx + 32.0).contains(&lx) && (1.0..=32.0).contains(&ly) {
            return true;
        }
        false
    } else {
        // Rounded pill: (20, 20) .. (240, 88), radius 34 (+1.5 px border comfort)
        let pad = 1.5;
        let rx = MARGIN_X - pad;
        let ry = MARGIN_Y - pad;
        let rw = CAPSULE_W + pad * 2.0;
        let rh = CAPSULE_H + pad * 2.0;
        let rad = rh * 0.5;
        if point_in_round_rect(lx, ly, rx, ry, rw, rh, rad) {
            return true;
        }
        // Secondary toolbar bridge above right side of pill: x in [166.0, 230.0], y in [1.0, 22.0]
        if secondary_open_or_near && (166.0..=230.0).contains(&lx) && (1.0..=22.0).contains(&ly) {
            return true;
        }
        false
    }
}

fn point_in_round_rect(px: f64, py: f64, x: f64, y: f64, w: f64, h: f64, r: f64) -> bool {
    if px < x || px > x + w || py < y || py > y + h {
        return false;
    }
    let rad = r.min(w * 0.5).min(h * 0.5);
    let inner_left = x + rad;
    let inner_right = x + w - rad;
    let inner_top = y + rad;
    let inner_bottom = y + h - rad;

    let cx = if px < inner_left {
        inner_left
    } else if px > inner_right {
        inner_right
    } else {
        px
    };
    let cy = if py < inner_top {
        inner_top
    } else if py > inner_bottom {
        inner_bottom
    } else {
        py
    };

    let dx = px - cx;
    let dy = py - cy;
    dx * dx + dy * dy <= rad * rad
}

#[cfg(windows)]
static ORIGINAL_WNDPROCS: OnceLock<Mutex<HashMap<isize, isize>>> = OnceLock::new();

#[cfg(windows)]
unsafe extern "system" fn non_activating_capsule_wndproc(
    hwnd: HWND,
    msg: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    if msg == WM_MOUSEACTIVATE {
        return LRESULT(MA_NOACTIVATE as isize);
    }

    let orig_ptr = ORIGINAL_WNDPROCS
        .get()
        .and_then(|m| m.lock().ok())
        .and_then(|map| map.get(&(hwnd.0 as isize)).copied())
        .unwrap_or(0);

    if orig_ptr != 0 {
        let prev: WNDPROC = unsafe { std::mem::transmute::<isize, WNDPROC>(orig_ptr) };
        unsafe { CallWindowProcW(prev, hwnd, msg, wparam, lparam) }
    } else {
        LRESULT(0)
    }
}

/// Applies `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` (clearing `WS_EX_APPWINDOW`) and subclasses
/// `WM_MOUSEACTIVATE` -> `MA_NOACTIVATE` so clicking the capsule never steals foreground focus
/// and omits the floating capsule from Alt+Tab and the taskbar (Part I1).
#[cfg(windows)]
pub fn apply_non_activating_overlay_styles(hwnd_raw: isize) -> Result<u64, String> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let cur_ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        let desired_ex = (cur_ex
            | (WS_EX_NOACTIVATE.0 as isize)
            | (WS_EX_TOOLWINDOW.0 as isize)
            | (WS_EX_LAYERED.0 as isize))
            & !(WS_EX_APPWINDOW.0 as isize);
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, desired_ex);

        let map_mutex = ORIGINAL_WNDPROCS.get_or_init(|| Mutex::new(HashMap::new()));
        if let Ok(mut map) = map_mutex.lock() {
            if !map.contains_key(&hwnd_raw) {
                let prev = SetWindowLongPtrW(
                    hwnd,
                    GWLP_WNDPROC,
                    non_activating_capsule_wndproc as *const () as usize as isize,
                );
                if prev != 0 {
                    map.insert(hwnd_raw, prev);
                }
            }
        }

        SetWindowPos(
            hwnd,
            Some(HWND_TOPMOST),
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_FRAMECHANGED,
        )
        .map_err(|e| format!("SetWindowPos failed: {}", e))?;

        let verify_ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE) as u64;
        Ok(verify_ex)
    }
}

#[cfg(windows)]
pub fn show_window_no_activate(hwnd_raw: isize) -> Result<(), String> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let _ = ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        SetWindowPos(
            hwnd,
            Some(HWND_TOPMOST),
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW,
        )
        .map_err(|e| format!("SetWindowPos(SWP_SHOWWINDOW|SWP_NOACTIVATE) failed: {}", e))
    }
}

#[cfg(windows)]
pub fn hide_window_no_activate(hwnd_raw: isize) -> Result<(), String> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let _ = ShowWindow(hwnd, SW_HIDE);
        let _ = SetWindowPos(
            hwnd,
            None,
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW,
        );
        Ok(())
    }
}

#[cfg(windows)]
pub fn set_click_through_style(hwnd_raw: isize, ignore_cursor: bool) {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let cur_ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        let currently_transparent = (cur_ex & (WS_EX_TRANSPARENT.0 as isize)) != 0;
        if currently_transparent == ignore_cursor {
            return;
        }
        let next_ex = if ignore_cursor {
            cur_ex | (WS_EX_TRANSPARENT.0 as isize) | (WS_EX_LAYERED.0 as isize)
        } else {
            cur_ex & !(WS_EX_TRANSPARENT.0 as isize)
        };
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE, next_ex);
    }
}

#[cfg(windows)]
pub fn query_window_geometry_and_dpi(hwnd_raw: isize) -> Option<(RECT, u32)> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let mut rect = RECT::default();
        GetWindowRect(hwnd, &mut rect).ok()?;
        let dpi = GetDpiForWindow(hwnd).max(96);
        Some((rect, dpi))
    }
}

/// Positions the capsule at a saved `(x, y)` (clamped to the nearest monitor's `rcWork`) or at
/// the primary monitor's top-center (`8` logical px from top) if no saved position exists.
#[cfg(windows)]
pub fn apply_or_restore_capsule_position(
    hwnd_raw: isize,
    saved_x: Option<i32>,
    saved_y: Option<i32>,
) -> Result<(i32, i32, u32), String> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let dpi = GetDpiForWindow(hwnd).max(96);
        let scale = (dpi as f64) / 96.0;
        let win_w = (WINDOW_LOGICAL_W * scale).round() as i32;
        let win_h = (WINDOW_LOGICAL_H * scale).round() as i32;

        let (target_x, target_y) = if let (Some(sx), Some(sy)) = (saved_x, saved_y) {
            let probe = RECT {
                left: sx,
                top: sy,
                right: sx + win_w,
                bottom: sy + win_h,
            };
            let hmon = MonitorFromRect(&probe, MONITOR_DEFAULTTONEAREST);
            let mut mi = MONITORINFO {
                cbSize: std::mem::size_of::<MONITORINFO>() as u32,
                ..Default::default()
            };
            if GetMonitorInfoW(hmon, &mut mi).as_bool() {
                clamp_window_to_work_area(
                    sx,
                    sy,
                    win_w,
                    win_h,
                    mi.rcWork.left,
                    mi.rcWork.top,
                    mi.rcWork.right,
                    mi.rcWork.bottom,
                )
            } else {
                (sx.max(0), sy.max(0))
            }
        } else {
            let primary_probe = RECT {
                left: 0,
                top: 0,
                right: 1,
                bottom: 1,
            };
            let hmon = MonitorFromRect(&primary_probe, MONITOR_DEFAULTTOPRIMARY);
            let mut mi = MONITORINFO {
                cbSize: std::mem::size_of::<MONITORINFO>() as u32,
                ..Default::default()
            };
            if GetMonitorInfoW(hmon, &mut mi).as_bool() {
                default_top_center_position(
                    mi.rcWork.left,
                    mi.rcWork.top,
                    mi.rcWork.right,
                    mi.rcWork.bottom,
                    win_w,
                    win_h,
                    dpi,
                )
            } else {
                (400, 10)
            }
        };

        SetWindowPos(
            hwnd,
            Some(HWND_TOPMOST),
            target_x,
            target_y,
            0,
            0,
            SWP_NOSIZE | SWP_NOACTIVATE,
        )
        .map_err(|e| format!("SetWindowPos position failed: {}", e))?;

        Ok((target_x, target_y, dpi))
    }
}

/// Pure read-only cursor hit-test query safe to call from the background monitor thread.
/// Returns `Some(should_ignore_cursor)` so callers can dispatch `set_click_through_style` on the UI thread.
#[cfg(windows)]
pub fn compute_cursor_should_ignore(
    hwnd_raw: isize,
    collapsed: bool,
    secondary_revealed: bool,
) -> Option<bool> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let mut pt = POINT::default();
        if GetCursorPos(&mut pt).is_err() {
            return None;
        }
        let mut rect = RECT::default();
        if GetWindowRect(hwnd, &mut rect).is_err() {
            return None;
        }
        let cur_ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
        let currently_ignoring = (cur_ex & (WS_EX_TRANSPARENT.0 as isize)) != 0;

        let should_ignore = if pt.x < rect.left || pt.x > rect.right || pt.y < rect.top || pt.y > rect.bottom {
            true
        } else {
            let dpi = GetDpiForWindow(hwnd).max(96);
            let scale = (dpi as f64) / 96.0;
            let lx = ((pt.x - rect.left) as f64) / scale;
            let ly = ((pt.y - rect.top) as f64) / scale;
            !is_point_in_interactive_capsule(lx, ly, collapsed, secondary_revealed || ly <= 34.0)
        };

        if should_ignore == currently_ignoring {
            None
        } else {
            Some(should_ignore)
        }
    }
}

/// Evaluates current cursor position against the capsule's analytic rounded-pill + secondary-bar
/// shape and toggles `WS_EX_TRANSPARENT` so outer margins pass clicks through cleanly.
/// Returns `true` if the cursor is currently inside or near the interactive area.
#[cfg(windows)]
#[allow(dead_code)]
pub fn step_cursor_hit_test(hwnd_raw: isize, collapsed: bool, secondary_revealed: bool) -> bool {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        let mut pt = POINT::default();
        if GetCursorPos(&mut pt).is_err() {
            return false;
        }
        let mut rect = RECT::default();
        if GetWindowRect(hwnd, &mut rect).is_err() {
            return false;
        }
        if pt.x < rect.left || pt.x > rect.right || pt.y < rect.top || pt.y > rect.bottom {
            set_click_through_style(hwnd_raw, true);
            return false;
        }

        let dpi = GetDpiForWindow(hwnd).max(96);
        let scale = (dpi as f64) / 96.0;
        let lx = ((pt.x - rect.left) as f64) / scale;
        let ly = ((pt.y - rect.top) as f64) / scale;

        let interactive =
            is_point_in_interactive_capsule(lx, ly, collapsed, secondary_revealed || ly <= 34.0);
        set_click_through_style(hwnd_raw, !interactive);
        interactive
    }
}

/// Runs a non-activating drag loop using `SetWindowPos(..., SWP_NOACTIVATE)` until the left
/// mouse button is released, then clamps the window to `rcWork` and returns the final `(x, y, dpi)`.
#[cfg(windows)]
pub fn run_non_activating_drag_loop(hwnd_raw: isize) -> Option<(i32, i32, u32)> {
    let hwnd = HWND(hwnd_raw as *mut core::ffi::c_void);
    unsafe {
        set_click_through_style(hwnd_raw, false);
        let mut start_pt = POINT::default();
        let mut start_rect = RECT::default();
        GetCursorPos(&mut start_pt).ok()?;
        GetWindowRect(hwnd, &mut start_rect).ok()?;

        let mut last_x = start_rect.left;
        let mut last_y = start_rect.top;

        // Track up to 30 seconds max safety bound while VK_LBUTTON is physically held.
        let started = std::time::Instant::now();
        while started.elapsed().as_secs() < 30 {
            let down = (GetAsyncKeyState(VK_LBUTTON.0 as i32) as u16 & 0x8000) != 0;
            if !down {
                break;
            }
            let mut cur_pt = POINT::default();
            if GetCursorPos(&mut cur_pt).is_ok() {
                let nx = start_rect.left + (cur_pt.x - start_pt.x);
                let ny = start_rect.top + (cur_pt.y - start_pt.y);
                if nx != last_x || ny != last_y {
                    last_x = nx;
                    last_y = ny;
                    let _ = SetWindowPos(
                        hwnd,
                        Some(HWND_TOPMOST),
                        nx,
                        ny,
                        0,
                        0,
                        SWP_NOSIZE | SWP_NOACTIVATE,
                    );
                }
            }
            std::thread::sleep(std::time::Duration::from_millis(8));
        }

        apply_or_restore_capsule_position(hwnd_raw, Some(last_x), Some(last_y)).ok()
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum FullscreenClassification {
    None,
    MaximizedDesktopWindow,
    BorderlessFullscreen,
    ExclusiveD3DFullscreen,
    PresentationMode,
}

impl FullscreenClassification {
    pub fn should_suppress(&self) -> bool {
        matches!(
            self,
            Self::BorderlessFullscreen | Self::ExclusiveD3DFullscreen | Self::PresentationMode
        )
    }

    pub fn as_label(&self) -> &'static str {
        match self {
            Self::None => "none",
            Self::MaximizedDesktopWindow => "maximized_desktop_window",
            Self::BorderlessFullscreen => "borderless_fullscreen",
            Self::ExclusiveD3DFullscreen => "exclusive_d3d_fullscreen",
            Self::PresentationMode => "presentation_mode",
        }
    }
}

/// Passive user-mode fullscreen detection (Part I4):
/// - Never hooks D3D/DXGI or injects into external processes.
/// - Distinguishes standard maximized windows (`rcWork`, or `WS_MAXIMIZE | WS_CAPTION` not exceeding `rcWork`)
///   from borderless fullscreen windows (`rcMonitor`) and OS-reported `QUNS_RUNNING_D3D_FULL_SCREEN`.
#[cfg(windows)]
pub fn classify_foreground_fullscreen(capsule_hwnd_raw: isize) -> FullscreenClassification {
    let capsule_hwnd = HWND(capsule_hwnd_raw as *mut core::ffi::c_void);
    let self_pid = std::process::id();

    unsafe {
        if let Ok(quns) = SHQueryUserNotificationState() {
            if quns == QUNS_RUNNING_D3D_FULL_SCREEN {
                return FullscreenClassification::ExclusiveD3DFullscreen;
            }
            if quns == QUNS_PRESENTATION_MODE {
                return FullscreenClassification::PresentationMode;
            }
        }

        let fg = GetForegroundWindow();
        if fg.0.is_null() || fg == capsule_hwnd {
            return FullscreenClassification::None;
        }
        if !IsWindowVisible(fg).as_bool() || IsIconic(fg).as_bool() {
            return FullscreenClassification::None;
        }

        let mut fg_pid = 0u32;
        GetWindowThreadProcessId(fg, Some(&mut fg_pid));
        if fg_pid == 0 || fg_pid == self_pid {
            return FullscreenClassification::None;
        }

        // Ignore Explorer desktop wallpaper / taskbar shell surfaces (`Progman`, `WorkerW`, `Shell_TrayWnd`).
        let mut class_buf = [0u16; 128];
        let class_len = GetClassNameW(fg, &mut class_buf);
        if class_len > 0 {
            let class_name = String::from_utf16_lossy(&class_buf[..class_len as usize]);
            if matches!(
                class_name.as_str(),
                "Progman" | "WorkerW" | "Shell_TrayWnd" | "Shell_SecondaryTrayWnd"
            ) {
                return FullscreenClassification::None;
            }
        }

        let cap_mon = MonitorFromWindow(capsule_hwnd, MONITOR_DEFAULTTONEAREST);
        let fg_mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONULL);
        if fg_mon.0.is_null() || fg_mon != cap_mon {
            return FullscreenClassification::None;
        }

        let mut mi = MONITORINFO {
            cbSize: std::mem::size_of::<MONITORINFO>() as u32,
            ..Default::default()
        };
        if !GetMonitorInfoW(fg_mon, &mut mi).as_bool() {
            return FullscreenClassification::None;
        }

        let mut fg_rect = RECT::default();
        if GetWindowRect(fg, &mut fg_rect).is_err() {
            return FullscreenClassification::None;
        }

        let style = GetWindowLongPtrW(fg, GWL_STYLE) as u32;
        // Note: Modern Electron/custom-titlebar desktop apps (e.g. VS Code, Antigravity IDE, browsers)
        // set WS_MAXIMIZE when maximized even when omitting WS_CAPTION, and on Windows 11 with auto-hide
        // taskbar rcWork equals rcMonitor (1920x1080). Any window with WS_MAXIMIZE is a maximized desktop
        // window, NOT a borderless fullscreen game.
        let is_maximized_window = (style & WS_MAXIMIZE.0) != 0;

        let covers_full_monitor = fg_rect.left <= mi.rcMonitor.left
            && fg_rect.top <= mi.rcMonitor.top
            && fg_rect.right >= mi.rcMonitor.right
            && fg_rect.bottom >= mi.rcMonitor.bottom;

        if is_maximized_window {
            return FullscreenClassification::MaximizedDesktopWindow;
        }

        if covers_full_monitor && (style & WS_CAPTION.0) == 0 {
            return FullscreenClassification::BorderlessFullscreen;
        }

        FullscreenClassification::None
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn p007_analytic_hit_test_passes_outer_corners_and_captures_pill_and_toolbar() {
        // Outer transparent corners of 260x100 host window MUST be click-through (false)
        assert!(!is_point_in_interactive_capsule(4.0, 4.0, false, false));
        assert!(!is_point_in_interactive_capsule(255.0, 4.0, false, false));
        assert!(!is_point_in_interactive_capsule(4.0, 95.0, false, false));
        assert!(!is_point_in_interactive_capsule(255.0, 95.0, false, false));
        // Rounded corner exterior just outside R=34 curve at (22, 22)
        assert!(!is_point_in_interactive_capsule(22.0, 22.0, false, false));

        // Center of House, Orb, Waveform, and Switches MUST be interactive (true)
        assert!(is_point_in_interactive_capsule(51.0, 54.0, false, false)); // House
        assert!(is_point_in_interactive_capsule(103.7, 54.2, false, false)); // Orb
        assert!(is_point_in_interactive_capsule(148.0, 54.2, false, false)); // Waveform
        assert!(is_point_in_interactive_capsule(207.0, 47.0, false, false)); // Mic switch
        assert!(is_point_in_interactive_capsule(207.0, 61.0, false, false)); // Gaming switch

        // Secondary toolbar zone at (198, 10) is interactive when hovered/open
        assert!(is_point_in_interactive_capsule(198.0, 10.0, false, true));

        // When collapsed to Ø48 at (103.7, 54.2), old house (51, 54) and switches (207, 54) become click-through!
        assert!(!is_point_in_interactive_capsule(51.0, 54.0, true, false));
        assert!(!is_point_in_interactive_capsule(207.0, 54.0, true, false));
        assert!(is_point_in_interactive_capsule(103.7, 54.2, true, false));
    }
}
