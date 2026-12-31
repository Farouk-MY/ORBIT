use std::str::FromStr;
use tauri_plugin_global_shortcut::{Code, Modifiers, Shortcut};

/// Validates a candidate global shortcut string before registration (Part G).
/// Enforces:
/// 1. Valid accelerator syntax supported by `tauri-plugin-global-shortcut`.
/// 2. At least one modifier (`Ctrl`, `Alt`, `Shift`, or `Super`) so normal typing keys are never hijacked.
/// 3. Strict exclusion of `Ctrl+Alt+Backspace` (reserved exclusively for Policy Broker Emergency Stop, P0-09).
/// 4. Strict exclusion of critical OS shortcuts (`Alt+Tab`, `Alt+F4`, `Ctrl+Alt+Delete`, `Super+L`).
pub fn validate_shell_shortcut(raw: &str) -> Result<(Shortcut, String), String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Err(String::from("ERR_EMPTY_SHORTCUT: Shortcut cannot be empty."));
    }

    let parsed = Shortcut::from_str(trimmed)
        .map_err(|e| format!("ERR_INVALID_SHORTCUT_SYNTAX: '{}' is invalid ({})", trimmed, e))?;

    let mods = parsed.mods;
    if !mods.intersects(Modifiers::CONTROL | Modifiers::ALT | Modifiers::SHIFT | Modifiers::SUPER) {
        return Err(String::from(
            "ERR_MISSING_MODIFIER: Global shortcut must include at least one modifier (Ctrl, Alt, Shift, or Super).",
        ));
    }

    // Hard safety boundary: NEVER conflict with Policy Broker Emergency Stop (Ctrl+Alt+Backspace).
    if mods == (Modifiers::CONTROL | Modifiers::ALT) && parsed.key == Code::Backspace {
        return Err(String::from(
            "ERR_RESERVED_EMERGENCY_STOP: Ctrl+Alt+Backspace is reserved exclusively for the independent Policy Broker Emergency Stop.",
        ));
    }

    // Reject critical OS system combinations.
    if (mods == Modifiers::ALT && (parsed.key == Code::Tab || parsed.key == Code::F4))
        || (mods == (Modifiers::CONTROL | Modifiers::ALT) && parsed.key == Code::Delete)
        || (mods == Modifiers::SUPER && parsed.key == Code::KeyL)
    {
        return Err(format!(
            "ERR_RESERVED_SYSTEM_SHORTCUT: '{}' is reserved by Windows.",
            trimmed
        ));
    }

    Ok((parsed, normalize_shortcut_display(parsed)))
}

pub fn normalize_shortcut_display(shortcut: Shortcut) -> String {
    let mut parts: Vec<String> = Vec::new();
    if shortcut.mods.contains(Modifiers::CONTROL) {
        parts.push(String::from("Ctrl"));
    }
    if shortcut.mods.contains(Modifiers::ALT) {
        parts.push(String::from("Alt"));
    }
    if shortcut.mods.contains(Modifiers::SHIFT) {
        parts.push(String::from("Shift"));
    }
    if shortcut.mods.contains(Modifiers::SUPER) {
        parts.push(String::from("Super"));
    }
    let key_raw = format!("{:?}", shortcut.key);
    let clean_key = key_raw
        .strip_prefix("Key")
        .or_else(|| key_raw.strip_prefix("Digit"))
        .unwrap_or(&key_raw);
    parts.push(clean_key.to_string());
    parts.join("+")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn p007_shortcut_accepts_default_ctrl_alt_o() {
        let (_, display) = validate_shell_shortcut("Ctrl+Alt+O").unwrap();
        assert_eq!(display, "Ctrl+Alt+O");
    }

    #[test]
    fn p007_shortcut_blocks_emergency_stop_ctrl_alt_backspace() {
        let err = validate_shell_shortcut("Ctrl+Alt+Backspace").unwrap_err();
        assert!(err.contains("ERR_RESERVED_EMERGENCY_STOP"));
    }

    #[test]
    fn p007_shortcut_blocks_unmodified_keys_and_system_combos() {
        assert!(validate_shell_shortcut("O").is_err());
        assert!(validate_shell_shortcut("Space").is_err());
        assert!(validate_shell_shortcut("Alt+Tab").is_err());
        assert!(validate_shell_shortcut("Alt+F4").is_err());
        assert!(validate_shell_shortcut("Ctrl+Alt+Delete").is_err());
    }
}
