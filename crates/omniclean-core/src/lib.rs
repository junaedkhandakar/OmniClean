pub mod analysis;
pub mod cleaner;
pub mod debloat;
pub mod history;
pub mod resolvers;
pub mod restore;
pub mod scheduler;
pub mod settings;
pub mod taxonomy;
pub mod telemetry;
pub mod uninstall;
pub mod updater;

use std::path::PathBuf;

pub const APP_VERSION: &str = "3.1.1";
pub const APP_VERSION_TAG: &str = "v3.1.1";

/// Returns `%APPDATA%\OmniClean` (falling back to `.` if unset).
pub fn appdata_dir() -> PathBuf {
    if let Ok(appdata) = std::env::var("APPDATA") {
        if !appdata.is_empty() {
            return PathBuf::from(appdata).join("OmniClean");
        }
    }
    PathBuf::from(".omniclean")
}

/// Returns `%LOCALAPPDATA%\OmniClean` (falling back to `%APPDATA%\OmniClean`).
pub fn local_appdata_dir() -> PathBuf {
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        if !local.is_empty() {
            return PathBuf::from(local).join("OmniClean");
        }
    }
    appdata_dir()
}

/// Returns `%APPDATA%\OmniClean\logs`.
pub fn logs_dir() -> PathBuf {
    appdata_dir().join("logs")
}

/// Returns true if the current Windows process token is elevated (Administrator).
#[cfg(target_os = "windows")]
pub fn is_administrator() -> bool {
    use windows::Win32::Foundation::{CloseHandle, HANDLE};
    use windows::Win32::Security::{
        GetTokenInformation, TokenElevation, TOKEN_ELEVATION, TOKEN_QUERY,
    };
    use windows::Win32::System::Threading::{GetCurrentProcess, OpenProcessToken};

    unsafe {
        let mut token = HANDLE::default();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token).is_err() {
            return false;
        }
        let mut elevation = TOKEN_ELEVATION::default();
        let mut ret_len = 0u32;
        let ok = GetTokenInformation(
            token,
            TokenElevation,
            Some(&mut elevation as *mut _ as *mut _),
            std::mem::size_of::<TOKEN_ELEVATION>() as u32,
            &mut ret_len,
        )
        .is_ok();
        let _ = CloseHandle(token);
        ok && elevation.TokenIsElevated != 0
    }
}

#[cfg(not(target_os = "windows"))]
pub fn is_administrator() -> bool {
    false
}

/// Formats megabytes as `X.XX GB` or `X.X MB`.
pub fn format_size_mb(mb: f64) -> String {
    if mb >= 1024.0 {
        format!("{:.2} GB", mb / 1024.0)
    } else if mb >= 0.05 {
        format!("{:.1} MB", mb)
    } else {
        "0.0 MB".to_string()
    }
}

/// Formats raw bytes into human-readable units.
pub fn format_bytes(bytes: u64) -> String {
    const KB: f64 = 1024.0;
    const MB: f64 = 1024.0 * 1024.0;
    const GB: f64 = 1024.0 * 1024.0 * 1024.0;
    let b = bytes as f64;
    if b >= GB {
        format!("{:.2} GB", b / GB)
    } else if b >= MB {
        format!("{:.1} MB", b / MB)
    } else if b >= KB {
        format!("{:.1} KB", b / KB)
    } else {
        format!("{bytes} B")
    }
}
