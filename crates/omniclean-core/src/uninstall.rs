use crate::history::append_history;
use crate::logs_dir;
use crate::resolvers::{is_protected_path, is_reparse_point};
use chrono::{Local, NaiveDate};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::fs::OpenOptions;
use std::io::Write;
use std::path::{Path, PathBuf};
use std::process::Command;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct InstalledApp {
    pub name: String,
    pub publisher: String,
    pub version: String,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
    pub install_date: Option<String>, // YYYY-MM-DD
    pub uninstall_string: String,
    pub quiet_uninstall_string: String,
    pub is_machine: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LeftoverItem {
    pub path: String,
    pub is_directory: bool,
    pub is_registry_value: bool,
    pub registry_value_name: String,
}

#[cfg(target_os = "windows")]
fn read_uninstall_hive(
    root: windows::Win32::System::Registry::HKEY,
    subpath: &str,
    is_machine: bool,
    out: &mut Vec<InstalledApp>,
) {
    use windows::core::{PCWSTR, PWSTR};
    use windows::Win32::Foundation::ERROR_NO_MORE_ITEMS;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegEnumKeyExW, RegOpenKeyExW, RegQueryValueExW, HKEY, KEY_READ,
    };

    let to_wide = |s: &str| -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() };
    let read_str = |hkey: HKEY, name: &str| -> String {
        let nw = to_wide(name);
        let mut buf = [0u8; 2048];
        let mut len = buf.len() as u32;
        unsafe {
            if RegQueryValueExW(
                hkey,
                PCWSTR(nw.as_ptr()),
                None,
                None,
                Some(buf.as_mut_ptr()),
                Some(&mut len),
            )
            .is_ok()
                && len >= 2
            {
                let u16s =
                    std::slice::from_raw_parts(buf.as_ptr() as *const u16, (len as usize) / 2);
                return String::from_utf16_lossy(u16s)
                    .trim_end_matches('\0')
                    .trim()
                    .to_string();
            }
        }
        String::new()
    };
    let read_dword = |hkey: HKEY, name: &str| -> Option<u32> {
        let nw = to_wide(name);
        let mut val = 0u32;
        let mut len = std::mem::size_of::<u32>() as u32;
        unsafe {
            if RegQueryValueExW(
                hkey,
                PCWSTR(nw.as_ptr()),
                None,
                None,
                Some(&mut val as *mut u32 as *mut u8),
                Some(&mut len),
            )
            .is_ok()
            {
                return Some(val);
            }
        }
        None
    };

    let sw = to_wide(subpath);
    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(root, PCWSTR(sw.as_ptr()), 0, KEY_READ, &mut hkey).is_err() {
            return;
        }
        let mut idx = 0u32;
        loop {
            let mut name_buf = [0u16; 256];
            let mut name_len = name_buf.len() as u32;
            let res = RegEnumKeyExW(
                hkey,
                idx,
                PWSTR(name_buf.as_mut_ptr()),
                &mut name_len,
                None,
                PWSTR::null(),
                None,
                None,
            );
            if res == ERROR_NO_MORE_ITEMS {
                break;
            }
            idx += 1;
            if res.is_err() {
                continue;
            }
            let sub_name = String::from_utf16_lossy(&name_buf[..name_len as usize]);
            let sub_w = to_wide(&sub_name);
            let mut sub_hkey = HKEY::default();
            if RegOpenKeyExW(hkey, PCWSTR(sub_w.as_ptr()), 0, KEY_READ, &mut sub_hkey).is_err() {
                continue;
            }

            let display_name = read_str(sub_hkey, "DisplayName");
            let sys_comp = read_dword(sub_hkey, "SystemComponent").unwrap_or(0);
            let uninstall = read_str(sub_hkey, "UninstallString");
            let quiet = read_str(sub_hkey, "QuietUninstallString");

            if !display_name.is_empty()
                && sys_comp != 1
                && (!uninstall.is_empty() || !quiet.is_empty())
            {
                let size_kb = read_dword(sub_hkey, "EstimatedSize").unwrap_or(0);
                let raw_date = read_str(sub_hkey, "InstallDate");
                let install_date = if raw_date.len() == 8 {
                    NaiveDate::parse_from_str(&raw_date, "%Y%m%d")
                        .ok()
                        .map(|d| d.format("%Y-%m-%d").to_string())
                } else {
                    None
                };

                out.push(InstalledApp {
                    name: display_name,
                    publisher: read_str(sub_hkey, "Publisher"),
                    version: read_str(sub_hkey, "DisplayVersion"),
                    size_mb: size_kb as f64 / 1024.0,
                    install_date,
                    uninstall_string: uninstall,
                    quiet_uninstall_string: quiet,
                    is_machine,
                });
            }
            let _ = RegCloseKey(sub_hkey);
        }
        let _ = RegCloseKey(hkey);
    }
}

/// Enumerates installed applications from HKLM, HKLM\WOW6432Node, and HKCU.
pub fn list_installed_apps() -> Vec<InstalledApp> {
    let mut found = Vec::new();
    #[cfg(target_os = "windows")]
    {
        use windows::Win32::System::Registry::{HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
        read_uninstall_hive(
            HKEY_LOCAL_MACHINE,
            r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            true,
            &mut found,
        );
        read_uninstall_hive(
            HKEY_LOCAL_MACHINE,
            r"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            true,
            &mut found,
        );
        read_uninstall_hive(
            HKEY_CURRENT_USER,
            r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            false,
            &mut found,
        );
    }

    let mut seen = HashSet::new();
    let mut unique = Vec::new();
    for app in found {
        let key = format!("{}|{}", app.name.to_lowercase(), app.version.to_lowercase());
        if seen.insert(key) {
            unique.push(app);
        }
    }
    unique.sort_by_key(|a| a.name.to_lowercase());
    unique
}

/// Parses a Windows command line safely into `(executable, args)` without invoking a shell.
#[cfg(target_os = "windows")]
pub fn parse_command_line(cmd: &str) -> Result<(String, Vec<String>), String> {
    use windows::core::PCWSTR;
    use windows::Win32::Foundation::LocalFree;
    use windows::Win32::UI::Shell::CommandLineToArgvW;

    let trimmed = cmd.trim();
    if trimmed.is_empty() {
        return Err("Empty uninstall command".into());
    }
    let wide: Vec<u16> = trimmed.encode_utf16().chain(std::iter::once(0)).collect();
    let mut argc = 0i32;
    unsafe {
        let argv = CommandLineToArgvW(PCWSTR(wide.as_ptr()), &mut argc);
        if argv.is_null() || argc <= 0 {
            return Err("Failed to parse uninstall command".into());
        }
        let mut parts = Vec::with_capacity(argc as usize);
        for i in 0..argc as isize {
            let ptr = *argv.offset(i);
            if !ptr.is_null() {
                parts.push(ptr.to_string().unwrap_or_default());
            }
        }
        let _ = LocalFree(windows::Win32::Foundation::HLOCAL(argv as *mut _));
        if parts.is_empty() {
            return Err("Empty parsed command".into());
        }
        let exe = parts.remove(0);
        Ok((exe, parts))
    }
}

#[cfg(not(target_os = "windows"))]
pub fn parse_command_line(cmd: &str) -> Result<(String, Vec<String>), String> {
    let mut parts = cmd.split_whitespace().map(|s| s.to_string());
    let exe = parts.next().ok_or("Empty command")?;
    Ok((exe, parts.collect()))
}

/// Runs an app's registered uninstaller directly via `Command` (never through `cmd /c`).
pub fn run_uninstaller(app: &InstalledApp) -> Result<i32, String> {
    let raw_cmd = if !app.uninstall_string.is_empty() {
        &app.uninstall_string
    } else {
        &app.quiet_uninstall_string
    };
    let (exe, args) = parse_command_line(raw_cmd)?;
    let status = Command::new(&exe)
        .args(&args)
        .status()
        .map_err(|e| format!("Failed to launch uninstaller '{exe}': {e}"))?;
    let code = status.code().unwrap_or(-1);
    append_history(
        "uninstall",
        false,
        1,
        if status.success() { 0 } else { 1 },
        0.0,
        None,
        &format!("Ran uninstaller for {} (exit {code})", app.name),
    );
    Ok(code)
}

/// Scans `%APPDATA%`, `%LOCALAPPDATA%`, and `%ProgramData%` for candidate leftover folders
/// matching the app name or publisher, strictly filtered by `is_protected_path`.
pub fn scan_leftovers_for_apps(apps: &[InstalledApp]) -> Vec<LeftoverItem> {
    let mut found = Vec::new();
    let mut seen = HashSet::new();

    let roots: Vec<PathBuf> = ["APPDATA", "LOCALAPPDATA", "ProgramData"]
        .into_iter()
        .filter_map(|k| std::env::var(k).ok())
        .filter(|s| !s.is_empty())
        .map(PathBuf::from)
        .collect();

    for app in apps {
        let mut tokens = Vec::new();
        let name_clean = app.name.trim().to_lowercase();
        if name_clean.len() >= 4 {
            tokens.push(name_clean);
        }
        for root in &roots {
            let Ok(rd) = std::fs::read_dir(root) else {
                continue;
            };
            for entry in rd.flatten() {
                let p = entry.path();
                if !p.is_dir() || is_reparse_point(&p) || is_protected_path(&p) {
                    continue;
                }
                let Some(fname) = p.file_name().and_then(|s| s.to_str()) else {
                    continue;
                };
                let flower = fname.to_lowercase();
                if flower.len() < 4 {
                    continue;
                }
                let matched = tokens
                    .iter()
                    .any(|t| flower == *t || t.starts_with(&flower) || flower.starts_with(t));
                if matched {
                    let ps = p.to_string_lossy().into_owned();
                    if seen.insert(ps.to_lowercase()) {
                        found.push(LeftoverItem {
                            path: ps,
                            is_directory: true,
                            is_registry_value: false,
                            registry_value_name: String::new(),
                        });
                    }
                }
            }
        }
    }

    found
}

/// Removes confirmed leftover items, writing an auditable manifest and history entry.
pub fn remove_leftovers(items: &[LeftoverItem]) -> (usize, usize, Option<String>) {
    let stamp = Local::now().format("%Y%m%d-%H%M%S").to_string();
    let manifest_path = logs_dir().join(format!("uninstall-leftovers-{stamp}.log"));
    let _ = std::fs::create_dir_all(logs_dir());
    let mut mf = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(true)
        .open(&manifest_path)
        .ok();

    let mut removed = 0usize;
    let mut failed = 0usize;

    for item in items {
        if item.is_registry_value {
            continue;
        }
        let p = Path::new(&item.path);
        if is_protected_path(p) || is_reparse_point(p) {
            failed += 1;
            if let Some(f) = mf.as_mut() {
                let _ = writeln!(f, "[BLOCKED] {}", item.path);
            }
            continue;
        }
        let res = if item.is_directory {
            std::fs::remove_dir_all(p)
        } else {
            std::fs::remove_file(p)
        };
        match res {
            Ok(_) => {
                removed += 1;
                if let Some(f) = mf.as_mut() {
                    let _ = writeln!(f, "[DELETED] {}", item.path);
                }
            }
            Err(e) => {
                failed += 1;
                if let Some(f) = mf.as_mut() {
                    let _ = writeln!(f, "[FAILED] {} ({e})", item.path);
                }
            }
        }
    }

    let manifest_str = manifest_path.to_string_lossy().into_owned();
    append_history(
        "uninstall",
        false,
        removed as i64,
        failed as i64,
        0.0,
        Some(&manifest_str),
        &format!("Removed {removed} leftover item(s) ({failed} failed)"),
    );
    (removed, failed, Some(manifest_str))
}
