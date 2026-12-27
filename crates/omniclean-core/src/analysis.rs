use crate::resolvers::is_reparse_point;
use rayon::prelude::*;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::fs::File;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};

// =========================================================================
// 1. Large File Discovery (Whole-Volume Deep Scan)
// =========================================================================

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LargeFileInfo {
    pub path: String,
    pub name: String,
    pub extension: String,
    pub bytes: u64,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FolderRollup {
    pub path: String,
    pub bytes: u64,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
    pub files: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ExtensionRollup {
    pub extension: String,
    pub bytes: u64,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
    pub count: usize,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LargeFilesReport {
    pub drive: String,
    #[serde(rename = "minSizeMB")]
    pub min_size_mb: u64,
    pub scanned_dirs: u64,
    pub scanned_files: u64,
    pub cancelled: bool,
    pub files: Vec<LargeFileInfo>,
    pub folders: Vec<FolderRollup>,
    pub by_extension: Vec<ExtensionRollup>,
}

pub fn is_core_system_dir(path: &Path) -> bool {
    let s = path.to_string_lossy();
    if s.len() < 4 {
        return false;
    }
    let lower = s.to_lowercase();
    const SUFFIXES: &[&str] = &[
        r":\windows\winsxs",
        r":\windows\system32",
        r":\windows\syswow64",
        r":\windows\servicing",
        r":\windows\assembly",
        r":\windows\microsoft.net",
        r":\windows\installer",
        r":\system volume information",
        r":\$recycle.bin",
    ];
    SUFFIXES.iter().any(|suf| lower[1..].starts_with(suf))
}

/// Walks an entire volume (or arbitrary root directory) to find files >= `min_bytes`.
pub fn scan_large_files<F>(
    root: &Path,
    drive_label: &str,
    min_bytes: u64,
    top_limit: usize,
    cancel: &AtomicBool,
    mut on_progress: F,
) -> LargeFilesReport
where
    F: FnMut(u64, u64, usize, &str),
{
    let mut found = Vec::new();
    let mut folder_totals: HashMap<String, (u64, usize)> = HashMap::new();
    let mut ext_totals: HashMap<String, (u64, usize)> = HashMap::new();
    let mut scanned_dirs = 0u64;
    let mut scanned_files = 0u64;
    let mut cancelled = false;

    let mut stack = vec![root.to_path_buf()];

    while let Some(dir) = stack.pop() {
        if cancel.load(Ordering::Relaxed) {
            cancelled = true;
            break;
        }
        scanned_dirs += 1;

        let Ok(rd) = std::fs::read_dir(&dir) else {
            continue;
        };
        for entry in rd.flatten() {
            if cancel.load(Ordering::Relaxed) {
                cancelled = true;
                break;
            }
            let p = entry.path();
            if is_reparse_point(&p) {
                continue;
            }
            let Ok(meta) = entry.metadata() else {
                continue;
            };
            if meta.is_dir() {
                if !is_core_system_dir(&p) {
                    stack.push(p);
                }
            } else {
                scanned_files += 1;
                let len = meta.len();
                if len >= min_bytes {
                    let name = p
                        .file_name()
                        .and_then(|s| s.to_str())
                        .unwrap_or_default()
                        .to_string();
                    let ext = p
                        .extension()
                        .and_then(|s| s.to_str())
                        .map(|s| s.to_uppercase())
                        .unwrap_or_else(|| "FILE".to_string());
                    let parent = p
                        .parent()
                        .map(|pp| pp.to_string_lossy().into_owned())
                        .unwrap_or_default();

                    let f_entry = folder_totals.entry(parent).or_insert((0, 0));
                    f_entry.0 = f_entry.0.saturating_add(len);
                    f_entry.1 += 1;

                    let e_entry = ext_totals.entry(ext.clone()).or_insert((0, 0));
                    e_entry.0 = e_entry.0.saturating_add(len);
                    e_entry.1 += 1;

                    found.push(LargeFileInfo {
                        path: p.to_string_lossy().into_owned(),
                        name,
                        extension: ext,
                        bytes: len,
                        size_mb: len as f64 / (1024.0 * 1024.0),
                    });
                }
            }
        }

        if scanned_dirs % 25 == 0 {
            on_progress(
                scanned_dirs,
                scanned_files,
                found.len(),
                &dir.to_string_lossy(),
            );
        }
    }

    found.sort_by_key(|a| std::cmp::Reverse(a.bytes));
    if top_limit > 0 && found.len() > top_limit {
        found.truncate(top_limit);
    }

    let mut folders: Vec<FolderRollup> = folder_totals
        .into_iter()
        .map(|(path, (bytes, files))| FolderRollup {
            path,
            bytes,
            size_mb: bytes as f64 / (1024.0 * 1024.0),
            files,
        })
        .collect();
    folders.sort_by_key(|a| std::cmp::Reverse(a.bytes));
    folders.truncate(50);

    let mut by_extension: Vec<ExtensionRollup> = ext_totals
        .into_iter()
        .map(|(extension, (bytes, count))| ExtensionRollup {
            extension,
            bytes,
            size_mb: bytes as f64 / (1024.0 * 1024.0),
            count,
        })
        .collect();
    by_extension.sort_by_key(|a| std::cmp::Reverse(a.bytes));
    by_extension.truncate(30);

    LargeFilesReport {
        drive: drive_label.to_string(),
        min_size_mb: min_bytes / (1024 * 1024),
        scanned_dirs,
        scanned_files,
        cancelled,
        files: found,
        folders,
        by_extension,
    }
}

// =========================================================================
// 2. Two-Phase Cryptographic Duplicate Finder (Size -> Parallel SHA-256)
// =========================================================================

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DuplicateFileGroup {
    pub hash: String,
    pub bytes: u64,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
    pub paths: Vec<String>,
}

fn sha256_file(path: &Path, cancel: &AtomicBool) -> Option<String> {
    let mut f = File::open(path).ok()?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        if cancel.load(Ordering::Relaxed) {
            return None;
        }
        let n = f.read(&mut buf).ok()?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    Some(hex::encode(hasher.finalize()))
}

/// Scans `roots` for exact byte-identical duplicates (>= `min_bytes`).
pub fn find_duplicates<F>(
    roots: &[PathBuf],
    min_bytes: u64,
    cancel: &AtomicBool,
    mut on_progress: F,
) -> (Vec<DuplicateFileGroup>, bool)
where
    F: FnMut(&str, usize, usize),
{
    // Phase 1: group by exact byte size
    let mut by_size: HashMap<u64, Vec<PathBuf>> = HashMap::new();
    let mut scanned = 0usize;

    for root in roots {
        if !root.is_dir() {
            continue;
        }
        let mut stack = vec![root.clone()];
        while let Some(dir) = stack.pop() {
            if cancel.load(Ordering::Relaxed) {
                return (Vec::new(), true);
            }
            let Ok(rd) = std::fs::read_dir(&dir) else {
                continue;
            };
            for entry in rd.flatten() {
                if cancel.load(Ordering::Relaxed) {
                    return (Vec::new(), true);
                }
                let p = entry.path();
                if is_reparse_point(&p) {
                    continue;
                }
                let Ok(meta) = entry.metadata() else {
                    continue;
                };
                if meta.is_dir() {
                    if !is_core_system_dir(&p) {
                        stack.push(p);
                    }
                } else {
                    scanned += 1;
                    let len = meta.len();
                    if len >= min_bytes {
                        by_size.entry(len).or_default().push(p);
                    }
                    if scanned % 500 == 0 {
                        on_progress("Grouping files by size", scanned, 0);
                    }
                }
            }
        }
    }

    let candidates: Vec<(u64, PathBuf)> = by_size
        .into_iter()
        .filter(|(_, paths)| paths.len() >= 2)
        .flat_map(|(sz, paths)| paths.into_iter().map(move |p| (sz, p)))
        .collect();

    let total_candidates = candidates.len();
    if total_candidates == 0 {
        return (Vec::new(), false);
    }

    on_progress("Hashing candidate duplicates (SHA-256)", 0, total_candidates);

    // Phase 2: parallel SHA-256 hashing via rayon
    let hashed_count = AtomicUsize::new(0);
    let hashed: Vec<(String, u64, PathBuf)> = candidates
        .into_par_iter()
        .filter_map(|(sz, path)| {
            if cancel.load(Ordering::Relaxed) {
                return None;
            }
            let digest = sha256_file(&path, cancel)?;
            hashed_count.fetch_add(1, Ordering::Relaxed);
            Some((digest, sz, path))
        })
        .collect();

    if cancel.load(Ordering::Relaxed) {
        return (Vec::new(), true);
    }

    on_progress(
        "Finalizing duplicate groups",
        total_candidates,
        total_candidates,
    );

    let mut by_hash: HashMap<(String, u64), Vec<String>> = HashMap::new();
    for (h, sz, p) in hashed {
        by_hash
            .entry((h, sz))
            .or_default()
            .push(p.to_string_lossy().into_owned());
    }

    let mut groups: Vec<DuplicateFileGroup> = by_hash
        .into_iter()
        .filter(|(_, paths)| paths.len() >= 2)
        .map(|((hash, bytes), mut paths)| {
            paths.sort();
            DuplicateFileGroup {
                hash,
                bytes,
                size_mb: bytes as f64 / (1024.0 * 1024.0),
                paths,
            }
        })
        .collect();

    groups.sort_by(|a, b| {
        let wa = a.bytes * (a.paths.len().saturating_sub(1) as u64);
        let wb = b.bytes * (b.paths.len().saturating_sub(1) as u64);
        wb.cmp(&wa)
    });

    (groups, false)
}

/// Deletes all duplicate copies (`paths[1..]`) while preserving `paths[0]` (original).
pub fn delete_duplicate_copies(groups: &[DuplicateFileGroup]) -> (usize, usize, u64) {
    let mut deleted = 0usize;
    let mut failed = 0usize;
    let mut freed_bytes = 0u64;

    for g in groups {
        for copy in g.paths.iter().skip(1) {
            match std::fs::remove_file(copy) {
                Ok(_) => {
                    deleted += 1;
                    freed_bytes = freed_bytes.saturating_add(g.bytes);
                }
                Err(_) => {
                    failed += 1;
                }
            }
        }
    }
    (deleted, failed, freed_bytes)
}

// =========================================================================
// 3. Windows Startup Application Manager (HKCU / HKLM Run + Parked Keys)
// =========================================================================

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StartupAppItem {
    pub name: String,
    pub command: String,
    pub is_enabled: bool,
    pub is_machine: bool,
}

#[cfg(target_os = "windows")]
mod startup_win {
    use super::StartupAppItem;
    use windows::core::{PCWSTR, PWSTR};
    use windows::Win32::Foundation::ERROR_NO_MORE_ITEMS;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegCreateKeyExW, RegDeleteValueW, RegEnumValueW, RegOpenKeyExW, RegSetValueExW,
        HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_SET_VALUE, REG_OPTION_NON_VOLATILE,
        REG_SZ, REG_VALUE_TYPE,
    };

    const RUN_PATH: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
    const DISABLED_PATH: &str = r"Software\OmniClean\DisabledStartup";

    fn to_wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }

    fn enum_run_values(root: HKEY, subkey: &str) -> Vec<(String, String)> {
        let mut out = Vec::new();
        let sub_w = to_wide(subkey);
        unsafe {
            let mut hkey = HKEY::default();
            if RegOpenKeyExW(root, PCWSTR(sub_w.as_ptr()), 0, KEY_READ, &mut hkey).is_err() {
                return out;
            }
            let mut idx = 0u32;
            loop {
                let mut name_buf = [0u16; 512];
                let mut name_len = name_buf.len() as u32;
                let mut val_type = REG_VALUE_TYPE::default();
                let mut data_buf = [0u8; 4096];
                let mut data_len = data_buf.len() as u32;

                let res = RegEnumValueW(
                    hkey,
                    idx,
                    PWSTR(name_buf.as_mut_ptr()),
                    &mut name_len,
                    None,
                    Some(&mut val_type.0),
                    Some(data_buf.as_mut_ptr()),
                    Some(&mut data_len),
                );
                if res == ERROR_NO_MORE_ITEMS {
                    break;
                }
                idx += 1;
                if res.is_err() {
                    continue;
                }
                let name = String::from_utf16_lossy(&name_buf[..name_len as usize]);
                if name.is_empty() {
                    continue;
                }
                let u16_slice = std::slice::from_raw_parts(
                    data_buf.as_ptr() as *const u16,
                    (data_len as usize) / 2,
                );
                let val = String::from_utf16_lossy(u16_slice)
                    .trim_end_matches('\0')
                    .to_string();
                out.push((name, val));
            }
            let _ = RegCloseKey(hkey);
        }
        out
    }

    pub fn list_startup_apps() -> Vec<StartupAppItem> {
        let mut items = Vec::new();
        for (name, cmd) in enum_run_values(HKEY_CURRENT_USER, RUN_PATH) {
            items.push(StartupAppItem {
                name,
                command: cmd,
                is_enabled: true,
                is_machine: false,
            });
        }
        for (name, cmd) in enum_run_values(HKEY_LOCAL_MACHINE, RUN_PATH) {
            items.push(StartupAppItem {
                name,
                command: cmd,
                is_enabled: true,
                is_machine: true,
            });
        }
        for (name, cmd) in enum_run_values(HKEY_CURRENT_USER, DISABLED_PATH) {
            let (is_machine, clean_name) = if let Some(rest) = name.strip_prefix("HKLM:") {
                (true, rest.to_string())
            } else {
                (false, name)
            };
            items.push(StartupAppItem {
                name: clean_name,
                command: cmd,
                is_enabled: false,
                is_machine,
            });
        }
        items.sort_by_key(|a| a.name.to_lowercase());
        items
    }

    fn reg_set_sz(root: HKEY, subkey: &str, name: &str, value: &str) -> Result<(), String> {
        let sub_w = to_wide(subkey);
        let name_w = to_wide(name);
        let val_w = to_wide(value);
        let bytes = unsafe {
            std::slice::from_raw_parts(val_w.as_ptr() as *const u8, val_w.len() * 2)
        };
        unsafe {
            let mut hkey = HKEY::default();
            RegCreateKeyExW(
                root,
                PCWSTR(sub_w.as_ptr()),
                0,
                None,
                REG_OPTION_NON_VOLATILE,
                KEY_SET_VALUE,
                None,
                &mut hkey,
                None,
            )
            .ok()
            .map_err(|e| format!("Cannot open registry key {subkey}: {e}"))?;
            let res = RegSetValueExW(hkey, PCWSTR(name_w.as_ptr()), 0, REG_SZ, Some(bytes));
            let _ = RegCloseKey(hkey);
            res.ok()
                .map_err(|e| format!("Cannot write startup value '{name}': {e}"))
        }
    }

    fn reg_del_val(root: HKEY, subkey: &str, name: &str) -> Result<(), String> {
        let sub_w = to_wide(subkey);
        let name_w = to_wide(name);
        unsafe {
            let mut hkey = HKEY::default();
            RegOpenKeyExW(root, PCWSTR(sub_w.as_ptr()), 0, KEY_SET_VALUE, &mut hkey)
                .ok()
                .map_err(|e| format!("Cannot open registry key {subkey}: {e}"))?;
            let res = RegDeleteValueW(hkey, PCWSTR(name_w.as_ptr()));
            let _ = RegCloseKey(hkey);
            res.ok()
                .map_err(|e| format!("Cannot remove startup value '{name}': {e}"))
        }
    }

    pub fn toggle_startup_app(item: &StartupAppItem) -> Result<bool, String> {
        if item.is_machine && !crate::is_administrator() {
            return Err(format!(
                "'{}' is a machine-wide (HKLM) startup entry and requires Administrator rights.",
                item.name
            ));
        }
        let target_root = if item.is_machine {
            HKEY_LOCAL_MACHINE
        } else {
            HKEY_CURRENT_USER
        };
        let parked_name = if item.is_machine {
            format!("HKLM:{}", item.name)
        } else {
            item.name.clone()
        };

        if item.is_enabled {
            // Park under HKCU\Software\OmniClean\DisabledStartup, then delete from Run.
            reg_set_sz(HKEY_CURRENT_USER, DISABLED_PATH, &parked_name, &item.command)?;
            reg_del_val(target_root, RUN_PATH, &item.name)?;
            Ok(false)
        } else {
            // Restore to Run, then remove from DisabledStartup.
            reg_set_sz(target_root, RUN_PATH, &item.name, &item.command)?;
            let _ = reg_del_val(HKEY_CURRENT_USER, DISABLED_PATH, &parked_name);
            Ok(true)
        }
    }

    pub fn restore_all_disabled_startup() -> (usize, Vec<String>) {
        let items = list_startup_apps();
        let mut restored = 0usize;
        let mut errors = Vec::new();
        for item in items.into_iter().filter(|i| !i.is_enabled) {
            match toggle_startup_app(&item) {
                Ok(_) => restored += 1,
                Err(e) => errors.push(e),
            }
        }
        (restored, errors)
    }
}

#[cfg(target_os = "windows")]
pub use startup_win::{list_startup_apps, restore_all_disabled_startup, toggle_startup_app};

#[cfg(not(target_os = "windows"))]
pub fn list_startup_apps() -> Vec<StartupAppItem> {
    Vec::new()
}
#[cfg(not(target_os = "windows"))]
pub fn toggle_startup_app(_item: &StartupAppItem) -> Result<bool, String> {
    Err("Not supported on this platform".into())
}
#[cfg(not(target_os = "windows"))]
pub fn restore_all_disabled_startup() -> (usize, Vec<String>) {
    (0, Vec::new())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn duplicate_finder_detects_identical_files_and_preserves_original() {
        let dir = tempfile::tempdir().unwrap();
        let a = dir.path().join("a.bin");
        let b = dir.path().join("b.bin");
        let c = dir.path().join("c.bin");
        std::fs::write(&a, b"identical payload data 123456").unwrap();
        std::fs::write(&b, b"identical payload data 123456").unwrap();
        std::fs::write(&c, b"different payload data 999999").unwrap();

        let cancel = AtomicBool::new(false);
        let (groups, cancelled) = find_duplicates(&[dir.path().to_path_buf()], 1, &cancel, |_, _, _| {});
        assert!(!cancelled);
        assert_eq!(groups.len(), 1);
        assert_eq!(groups[0].paths.len(), 2);

        let (deleted, failed, freed) = delete_duplicate_copies(&groups);
        assert_eq!(deleted, 1);
        assert_eq!(failed, 0);
        assert_eq!(freed, 29);
        assert!(Path::new(&groups[0].paths[0]).exists());
        assert!(!Path::new(&groups[0].paths[1]).exists());
    }

    #[test]
    fn large_file_scanner_finds_files_above_threshold() {
        let dir = tempfile::tempdir().unwrap();
        std::fs::write(dir.path().join("small.txt"), vec![0u8; 100]).unwrap();
        std::fs::write(dir.path().join("big.bin"), vec![1u8; 4096]).unwrap();
        let cancel = AtomicBool::new(false);
        let report = scan_large_files(dir.path(), "T:", 2048, 50, &cancel, |_, _, _, _| {});
        assert!(!report.cancelled);
        assert_eq!(report.files.len(), 1);
        assert_eq!(report.files[0].name, "big.bin");
    }
}
