use crate::appdata_dir;
use serde::{Deserialize, Serialize};
use std::path::PathBuf;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct AppSettings {
    #[serde(default = "default_theme")]
    pub theme: String, // "dark" | "light" | "system"
    #[serde(default = "default_accent")]
    pub accent: String, // "ink" | "sky" | "mint" | "violet" | "amber" | "rose"
    #[serde(default = "default_true")]
    pub default_dry_run: bool,
    #[serde(default = "default_retention")]
    pub history_retention_days: i32,
    #[serde(default)]
    pub restore_point_before_clean: bool,
    #[serde(default)]
    pub startup_page: usize,
}

fn default_theme() -> String {
    "dark".to_string()
}
fn default_accent() -> String {
    "ink".to_string()
}
fn default_true() -> bool {
    true
}
fn default_retention() -> i32 {
    90
}

impl Default for AppSettings {
    fn default() -> Self {
        Self {
            theme: default_theme(),
            accent: default_accent(),
            default_dry_run: true,
            history_retention_days: 90,
            restore_point_before_clean: false,
            startup_page: 0,
        }
    }
}

impl AppSettings {
    pub fn path() -> PathBuf {
        appdata_dir().join("settings.json")
    }

    pub fn load() -> Self {
        let path = Self::path();
        let Ok(raw) = std::fs::read_to_string(&path) else {
            return Self::default();
        };
        serde_json::from_str(&raw).unwrap_or_default()
    }

    pub fn save(&self) -> Result<(), String> {
        let path = Self::path();
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent).map_err(|e| e.to_string())?;
        }
        let json = serde_json::to_string_pretty(self).map_err(|e| e.to_string())?;
        std::fs::write(&path, json).map_err(|e| e.to_string())
    }

    /// Resolves whether the active theme is light (including Windows System theme lookup).
    pub fn is_light_theme(&self) -> bool {
        if self.theme.eq_ignore_ascii_case("light") {
            return true;
        }
        if self.theme.eq_ignore_ascii_case("dark") {
            return false;
        }
        detect_windows_light_theme()
    }
}

#[cfg(target_os = "windows")]
pub fn detect_windows_light_theme() -> bool {
    use windows::core::w;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_CURRENT_USER, KEY_READ,
    };

    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_CURRENT_USER,
            w!(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"),
            0,
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return false;
        }
        let mut val: u32 = 0;
        let mut size = std::mem::size_of::<u32>() as u32;
        let ok = RegQueryValueExW(
            hkey,
            w!("AppsUseLightTheme"),
            None,
            None,
            Some(&mut val as *mut u32 as *mut u8),
            Some(&mut size),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        ok && val == 1
    }
}

#[cfg(not(target_os = "windows"))]
pub fn detect_windows_light_theme() -> bool {
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn settings_json_roundtrip_matches_v3_schema() {
        let s = AppSettings::default();
        let json = serde_json::to_string(&s).unwrap();
        assert!(json.contains("\"defaultDryRun\":true"));
        assert!(json.contains("\"historyRetentionDays\":90"));
        assert!(json.contains("\"restorePointBeforeClean\":false"));
        let back: AppSettings = serde_json::from_str(&json).unwrap();
        assert_eq!(back.theme, "dark");
        assert_eq!(back.accent, "ink");
    }
}
