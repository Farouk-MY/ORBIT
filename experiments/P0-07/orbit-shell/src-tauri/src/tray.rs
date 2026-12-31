use tauri::{
    menu::{CheckMenuItem, CheckMenuItemBuilder, MenuBuilder, MenuItemBuilder, PredefinedMenuItem},
    tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent},
    AppHandle,
};

pub struct TrayHandles {
    pub gaming_check: CheckMenuItem<tauri::Wry>,
    pub autostart_check: CheckMenuItem<tauri::Wry>,
}

pub fn build_system_tray(
    app: &AppHandle,
    initial_gaming: bool,
    initial_autostart: bool,
) -> Result<TrayHandles, String> {
    let show_item = MenuItemBuilder::with_id("tray_show", "Show Capsule")
        .build(app)
        .map_err(|e| e.to_string())?;
    let hide_item = MenuItemBuilder::with_id("tray_hide", "Hide Capsule")
        .build(app)
        .map_err(|e| e.to_string())?;
    let sep_1 = PredefinedMenuItem::separator(app).map_err(|e| e.to_string())?;
    let mc_item = MenuItemBuilder::with_id("tray_mission_control", "Open Mission Control")
        .build(app)
        .map_err(|e| e.to_string())?;
    let settings_item = MenuItemBuilder::with_id("tray_settings", "Settings")
        .build(app)
        .map_err(|e| e.to_string())?;
    let sep_2 = PredefinedMenuItem::separator(app).map_err(|e| e.to_string())?;
    let gaming_check =
        CheckMenuItemBuilder::with_id("tray_gaming_mode", "Gaming Mode (D-021)")
            .checked(initial_gaming)
            .build(app)
            .map_err(|e| e.to_string())?;
    let autostart_check =
        CheckMenuItemBuilder::with_id("tray_autostart", "Start with Windows")
            .checked(initial_autostart)
            .build(app)
            .map_err(|e| e.to_string())?;
    let sep_3 = PredefinedMenuItem::separator(app).map_err(|e| e.to_string())?;
    let exit_item = MenuItemBuilder::with_id("tray_exit", "Exit ORBIT")
        .build(app)
        .map_err(|e| e.to_string())?;

    let menu = MenuBuilder::new(app)
        .items(&[
            &show_item,
            &hide_item,
            &sep_1,
            &mc_item,
            &settings_item,
            &sep_2,
            &gaming_check,
            &autostart_check,
            &sep_3,
            &exit_item,
        ])
        .build()
        .map_err(|e| e.to_string())?;

    let mut builder = TrayIconBuilder::with_id("orbit-tray")
        .menu(&menu)
        .tooltip("ORBIT Desktop Shell (Phase 0 — P0-07)")
        .show_menu_on_left_click(false)
        .on_menu_event(|app_handle, event| match event.id().as_ref() {
            "tray_show" => crate::show_capsule_non_activating(app_handle, true),
            "tray_hide" => crate::hide_capsule_and_suspend(app_handle),
            "tray_mission_control" => {
                let _ = crate::open_or_focus_mission_control(app_handle);
            }
            "tray_settings" => {
                let _ = crate::open_or_focus_settings(app_handle);
            }
            "tray_gaming_mode" => {
                let next = !crate::current_gaming_mode(app_handle);
                let _ = crate::apply_gaming_mode(app_handle, next);
            }
            "tray_autostart" => {
                let next = !crate::current_autostart_state(app_handle);
                let _ = crate::apply_autostart_setting(app_handle, next);
            }
            "tray_exit" => {
                crate::initiate_graceful_shutdown(app_handle);
            }
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                crate::toggle_capsule_non_activating(tray.app_handle());
            }
        });

    if let Some(icon) = app.default_window_icon() {
        builder = builder.icon(icon.clone());
    }

    builder.build(app).map_err(|e| e.to_string())?;

    Ok(TrayHandles {
        gaming_check,
        autostart_check,
    })
}
