use crate::history::append_history;
use crate::local_appdata_dir;
use crate::telemetry::get_windows_build_number;
use chrono::Local;
use include_dir::{include_dir, Dir};
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};

pub const EMBEDDED_DEBLOAT_JSON: &str = include_str!("../../../debloat.json");
pub static EMBEDDED_REGFILES: Dir<'_> = include_dir!("$CARGO_MANIFEST_DIR/../../regfiles");

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DebloatCategory {
    pub id: String,
    pub name: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DebloatFeature {
    pub id: String,
    #[serde(default)]
    pub feature_id: String,
    pub label: String,
    pub category: String,
    #[serde(default)]
    pub reg_file: String,
    #[serde(default)]
    pub undo_reg_file: String,
    #[serde(default)]
    pub requires_admin: bool,
    #[serde(default)]
    pub min_build: u32,
    #[serde(default)]
    pub max_build: u32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DebloatApp {
    pub id: String,
    pub label: String,
    pub tier: String, // "safe" | "recommended" | "third_party"
    #[serde(default)]
    pub app_ids: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DebloatCatalogue {
    #[serde(rename = "Version", default)]
    pub version: String,
    #[serde(rename = "Source", default)]
    pub source: String,
    #[serde(rename = "Categories", default)]
    pub categories: Vec<DebloatCategory>,
    #[serde(rename = "Features", default)]
    pub features: Vec<DebloatFeature>,
    #[serde(rename = "Apps", default)]
    pub apps: Vec<DebloatApp>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "lowercase")]
pub enum DebloatEvent {
    Start {
        mode: String,
        undo: bool,
        build: u32,
        admin: bool,
        total: usize,
        features: usize,
        apps: usize,
    },
    Progress {
        step: usize,
        total: usize,
        label: String,
        status: String,
        #[serde(skip_serializing_if = "Option::is_none")]
        detail: Option<String>,
    },
    Item {
        kind: String, // "feature" | "app"
        id: String,
        label: String,
        status: String, // "ok" | "skipped" | "failed"
        message: String,
    },
    Done {
        success: bool,
        mode: String,
        undo: bool,
        applied: usize,
        failed: usize,
        skipped: usize,
        total: usize,
        backup: Option<String>,
    },
}

pub fn load_debloat_catalogue() -> Result<DebloatCatalogue, String> {
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let candidate = dir.join("debloat.json");
            if candidate.is_file() {
                if let Ok(raw) = std::fs::read_to_string(&candidate) {
                    if let Ok(cat) = parse_debloat_catalogue(&raw) {
                        if !cat.features.is_empty() {
                            return Ok(cat);
                        }
                    }
                }
            }
        }
    }
    parse_debloat_catalogue(EMBEDDED_DEBLOAT_JSON)
}

pub fn parse_debloat_catalogue(json: &str) -> Result<DebloatCatalogue, String> {
    serde_json::from_str(json).map_err(|e| format!("Invalid debloat.json: {e}"))
}

/// Reads a `.reg` file from an adjacent `regfiles/` directory first, falling back to embedded.
pub fn read_regfile(name: &str) -> Result<String, String> {
    if name.contains("..") || name.contains('/') || name.contains('\\') {
        return Err(format!("Invalid regfile name: {name}"));
    }
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let p = dir.join("regfiles").join(name);
            if p.is_file() {
                let bytes = std::fs::read(&p).map_err(|e| e.to_string())?;
                return Ok(decode_reg_bytes(&bytes));
            }
        }
    }
    if let Some(file) = EMBEDDED_REGFILES.get_file(name) {
        return Ok(decode_reg_bytes(file.contents()));
    }
    Err(format!("Registry file not found: {name}"))
}

fn decode_reg_bytes(bytes: &[u8]) -> String {
    // Handle UTF-16 LE BOM (standard regedit export format)
    if bytes.len() >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE {
        let u16s: Vec<u16> = bytes[2..]
            .as_chunks::<2>()
            .0
            .iter()
            .map(|c| u16::from_le_bytes([c[0], c[1]]))
            .collect();
        return String::from_utf16_lossy(&u16s);
    }
    // Strip optional UTF-8 BOM
    let slice = if bytes.len() >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF {
        &bytes[3..]
    } else {
        bytes
    };
    String::from_utf8_lossy(slice).into_owned()
}

// =========================================================================
// Native .reg Parser & Win32 Applier
// =========================================================================

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RegRoot {
    Hkcu,
    Hklm,
    Hkcr,
    Hku,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RegValueData {
    Sz(String),
    ExpandSz(Vec<u8>),
    MultiSz(Vec<u8>),
    Dword(u32),
    Qword(u64),
    Binary(Vec<u8>),
    Delete,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RegOp {
    DeleteKey {
        root: RegRoot,
        subkey: String,
    },
    SetKey {
        root: RegRoot,
        subkey: String,
        values: Vec<(String, RegValueData)>,
    },
}

const PROTECTED_REG_PREFIXES: &[&str] = &[
    "sam\\",
    "security\\",
    "bcd00000000",
    r"system\currentcontrolset\control\session manager\knowndlls",
    r"system\currentcontrolset\control\lsa",
];

pub fn is_protected_reg_path(subkey: &str) -> bool {
    let lower = subkey.to_lowercase();
    PROTECTED_REG_PREFIXES
        .iter()
        .any(|p| lower == p.trim_end_matches('\\') || lower.starts_with(p))
}

fn parse_reg_root(path: &str) -> Result<(RegRoot, String), String> {
    let (head, rest) = path
        .split_once('\\')
        .ok_or_else(|| format!("Invalid registry key path: {path}"))?;
    let root = match head.to_uppercase().as_str() {
        "HKEY_CURRENT_USER" | "HKCU" => RegRoot::Hkcu,
        "HKEY_LOCAL_MACHINE" | "HKLM" => RegRoot::Hklm,
        "HKEY_CLASSES_ROOT" | "HKCR" => RegRoot::Hkcr,
        "HKEY_USERS" | "HKU" => RegRoot::Hku,
        other => return Err(format!("Unsupported registry root: {other}")),
    };
    Ok((root, rest.to_string()))
}

fn unescape_reg_string(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut chars = s.chars();
    while let Some(c) = chars.next() {
        if c == '\\' {
            match chars.next() {
                Some('\\') => out.push('\\'),
                Some('"') => out.push('"'),
                Some('n') => out.push('\n'),
                Some('r') => out.push('\r'),
                Some(other) => {
                    out.push('\\');
                    out.push(other);
                }
                None => out.push('\\'),
            }
        } else {
            out.push(c);
        }
    }
    out
}

fn parse_hex_bytes(hex_csv: &str) -> Result<Vec<u8>, String> {
    let mut bytes = Vec::new();
    for part in hex_csv.split(',') {
        let p = part.trim();
        if p.is_empty() {
            continue;
        }
        let b = u8::from_str_radix(p, 16)
            .map_err(|_| format!("Invalid hex byte '{p}' in .reg file"))?;
        bytes.push(b);
    }
    Ok(bytes)
}

/// Parses a Windows Registry Editor `.reg` file into structured `RegOp`s.
pub fn parse_reg_file(content: &str) -> Result<Vec<RegOp>, String> {
    // Join backslash line continuations first.
    let mut logical_lines: Vec<String> = Vec::new();
    let mut current = String::new();
    for raw_line in content.lines() {
        let trimmed = raw_line.trim();
        if current.is_empty() {
            if trimmed.is_empty() || trimmed.starts_with(';') || trimmed.starts_with('#') {
                continue;
            }
            if trimmed.eq_ignore_ascii_case("Windows Registry Editor Version 5.00")
                || trimmed.eq_ignore_ascii_case("REGEDIT4")
            {
                continue;
            }
        }
        if let Some(stripped) = trimmed.strip_suffix('\\') {
            current.push_str(stripped);
        } else {
            current.push_str(trimmed);
            logical_lines.push(std::mem::take(&mut current));
        }
    }
    if !current.is_empty() {
        logical_lines.push(current);
    }

    type ActiveKey = (RegRoot, String, Vec<(String, RegValueData)>);
    let mut ops: Vec<RegOp> = Vec::new();
    let mut active_key: Option<ActiveKey> = None;

    let flush = |active: &mut Option<ActiveKey>, ops: &mut Vec<RegOp>| {
        if let Some((root, subkey, values)) = active.take() {
            ops.push(RegOp::SetKey {
                root,
                subkey,
                values,
            });
        }
    };

    for line in logical_lines {
        if line.starts_with('[') && line.ends_with(']') {
            flush(&mut active_key, &mut ops);
            let inner = &line[1..line.len() - 1];
            if let Some(del_path) = inner.strip_prefix('-') {
                let (root, subkey) = parse_reg_root(del_path)?;
                if is_protected_reg_path(&subkey) {
                    return Err(format!("Refusing to touch protected key: {subkey}"));
                }
                ops.push(RegOp::DeleteKey { root, subkey });
            } else {
                let (root, subkey) = parse_reg_root(inner)?;
                if is_protected_reg_path(&subkey) {
                    return Err(format!("Refusing to touch protected key: {subkey}"));
                }
                active_key = Some((root, subkey, Vec::new()));
            }
            continue;
        }

        let Some((_, _, ref mut values)) = active_key else {
            continue;
        };

        // Parse `"Name"=Value` or `@=Value`
        let (name, val_raw) = if let Some(rest) = line.strip_prefix("@=") {
            (String::new(), rest.trim())
        } else if line.starts_with('"') {
            // Find closing unescaped quote
            let mut end_idx = None;
            let bytes = line.as_bytes();
            let mut i = 1;
            while i < bytes.len() {
                if bytes[i] == b'\\' {
                    i += 2;
                    continue;
                }
                if bytes[i] == b'"' {
                    end_idx = Some(i);
                    break;
                }
                i += 1;
            }
            let end = end_idx.ok_or_else(|| format!("Malformed value name: {line}"))?;
            let raw_name = &line[1..end];
            let rest = line[end + 1..].trim_start();
            let val_part = rest
                .strip_prefix('=')
                .ok_or_else(|| format!("Missing '=' in line: {line}"))?;
            (unescape_reg_string(raw_name), val_part.trim())
        } else {
            continue;
        };

        let data = if val_raw == "-" {
            RegValueData::Delete
        } else if val_raw.starts_with('"') && val_raw.ends_with('"') && val_raw.len() >= 2 {
            RegValueData::Sz(unescape_reg_string(&val_raw[1..val_raw.len() - 1]))
        } else if let Some(hex_str) = val_raw
            .strip_prefix("dword:")
            .or_else(|| val_raw.strip_prefix("DWORD:"))
        {
            let v = u32::from_str_radix(hex_str.trim(), 16)
                .map_err(|_| format!("Invalid dword '{hex_str}'"))?;
            RegValueData::Dword(v)
        } else if let Some(hex_str) = val_raw.strip_prefix("hex(b):") {
            let bytes = parse_hex_bytes(hex_str)?;
            if bytes.len() != 8 {
                return Err(format!("Expected 8 bytes for QWORD, got {}", bytes.len()));
            }
            let arr: [u8; 8] = bytes.try_into().unwrap();
            RegValueData::Qword(u64::from_le_bytes(arr))
        } else if let Some(hex_str) = val_raw.strip_prefix("hex(2):") {
            RegValueData::ExpandSz(parse_hex_bytes(hex_str)?)
        } else if let Some(hex_str) = val_raw.strip_prefix("hex(7):") {
            RegValueData::MultiSz(parse_hex_bytes(hex_str)?)
        } else if let Some(hex_str) = val_raw.strip_prefix("hex:") {
            RegValueData::Binary(parse_hex_bytes(hex_str)?)
        } else if let Some(hex_str) = val_raw.strip_prefix("hex(0):") {
            RegValueData::Binary(parse_hex_bytes(hex_str)?)
        } else {
            return Err(format!("Unsupported registry value syntax: {val_raw}"));
        };

        values.push((name, data));
    }

    flush(&mut active_key, &mut ops);
    Ok(ops)
}

#[cfg(target_os = "windows")]
fn apply_reg_ops(ops: &[RegOp]) -> Result<(), String> {
    use windows::core::PCWSTR;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegCreateKeyExW, RegDeleteTreeW, RegDeleteValueW, RegOpenKeyExW,
        RegSetValueExW, HKEY, HKEY_CLASSES_ROOT, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, HKEY_USERS,
        KEY_SET_VALUE, KEY_WRITE, REG_BINARY, REG_DWORD, REG_EXPAND_SZ, REG_MULTI_SZ,
        REG_OPTION_NON_VOLATILE, REG_QWORD, REG_SZ,
    };

    let to_hkey = |r: &RegRoot| match r {
        RegRoot::Hkcu => HKEY_CURRENT_USER,
        RegRoot::Hklm => HKEY_LOCAL_MACHINE,
        RegRoot::Hkcr => HKEY_CLASSES_ROOT,
        RegRoot::Hku => HKEY_USERS,
    };
    let to_wide = |s: &str| -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() };

    for op in ops {
        match op {
            RegOp::DeleteKey { root, subkey } => {
                let sub_w = to_wide(subkey);
                unsafe {
                    let _ = RegDeleteTreeW(to_hkey(root), PCWSTR(sub_w.as_ptr()));
                }
            }
            RegOp::SetKey {
                root,
                subkey,
                values,
            } => {
                let sub_w = to_wide(subkey);
                unsafe {
                    let mut hkey = HKEY::default();
                    let create_res = RegCreateKeyExW(
                        to_hkey(root),
                        PCWSTR(sub_w.as_ptr()),
                        0,
                        None,
                        REG_OPTION_NON_VOLATILE,
                        KEY_WRITE | KEY_SET_VALUE,
                        None,
                        &mut hkey,
                        None,
                    );
                    if create_res.is_err() {
                        // If key creation fails (e.g. only deleting a value), try opening.
                        if RegOpenKeyExW(
                            to_hkey(root),
                            PCWSTR(sub_w.as_ptr()),
                            0,
                            KEY_SET_VALUE,
                            &mut hkey,
                        )
                        .is_err()
                        {
                            return Err(format!(
                                "Failed to open/create registry key {subkey}: {:?}",
                                create_res
                            ));
                        }
                    }

                    for (name, val) in values {
                        let name_w = to_wide(name);
                        let name_ptr = if name.is_empty() {
                            PCWSTR::null()
                        } else {
                            PCWSTR(name_w.as_ptr())
                        };
                        match val {
                            RegValueData::Delete => {
                                let _ = RegDeleteValueW(hkey, name_ptr);
                            }
                            RegValueData::Sz(s) => {
                                let w = to_wide(s);
                                let bytes = std::slice::from_raw_parts(
                                    w.as_ptr() as *const u8,
                                    w.len() * 2,
                                );
                                RegSetValueExW(hkey, name_ptr, 0, REG_SZ, Some(bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                            RegValueData::Dword(v) => {
                                let bytes = v.to_le_bytes();
                                RegSetValueExW(hkey, name_ptr, 0, REG_DWORD, Some(&bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                            RegValueData::Qword(v) => {
                                let bytes = v.to_le_bytes();
                                RegSetValueExW(hkey, name_ptr, 0, REG_QWORD, Some(&bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                            RegValueData::ExpandSz(bytes) => {
                                RegSetValueExW(hkey, name_ptr, 0, REG_EXPAND_SZ, Some(bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                            RegValueData::MultiSz(bytes) => {
                                RegSetValueExW(hkey, name_ptr, 0, REG_MULTI_SZ, Some(bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                            RegValueData::Binary(bytes) => {
                                RegSetValueExW(hkey, name_ptr, 0, REG_BINARY, Some(bytes))
                                    .ok()
                                    .map_err(|e| format!("RegSetValueExW({name}) failed: {e}"))?;
                            }
                        }
                    }
                    let _ = RegCloseKey(hkey);
                }
            }
        }
    }
    Ok(())
}

#[cfg(not(target_os = "windows"))]
fn apply_reg_ops(_ops: &[RegOp]) -> Result<(), String> {
    Ok(())
}

/// Creates a registry backup in `%LOCALAPPDATA%\OmniClean\backups\debloat-*.reg`.
fn create_registry_backup() -> Result<PathBuf, String> {
    let backup_dir = local_appdata_dir().join("backups");
    std::fs::create_dir_all(&backup_dir).map_err(|e| e.to_string())?;
    let stamp = Local::now().format("%Y%m%d-%H%M%S").to_string();
    let backup_path = backup_dir.join(format!("debloat-{stamp}.reg"));

    let mut cmd = std::process::Command::new("reg.exe");
    cmd.args([
        "export",
        r"HKCU\Software\Microsoft\Windows\CurrentVersion",
        &backup_path.to_string_lossy(),
        "/y",
    ]);
    #[cfg(target_os = "windows")]
    {
        use std::os::windows::process::CommandExt;
        cmd.creation_flags(0x08000000);
    }
    let out = cmd.output().map_err(|e| format!("reg.exe export failed: {e}"))?;
    if out.status.success() {
        Ok(backup_path)
    } else {
        Err(String::from_utf8_lossy(&out.stderr).trim().to_string())
    }
}

/// Removes matching AppX packages natively using WinRT `PackageManager` (zero PowerShell).
#[cfg(target_os = "windows")]
fn remove_appx_packages_native(app_ids: &[String]) -> (usize, Vec<String>) {
    use windows::core::HSTRING;
    use windows::Management::Deployment::PackageManager;

    let mut removed = 0usize;
    let mut errors = Vec::new();

    let pm = match PackageManager::new() {
        Ok(pm) => pm,
        Err(e) => {
            errors.push(format!("WinRT PackageManager unavailable: {e}"));
            return (0, errors);
        }
    };

    let Ok(packages) = pm.FindPackagesByUserSecurityId(&HSTRING::new()) else {
        errors.push("Failed to enumerate installed AppX packages".to_string());
        return (0, errors);
    };

    let lower_patterns: Vec<String> = app_ids.iter().map(|s| s.to_lowercase()).collect();

    for pkg in packages {
        let Ok(id) = pkg.Id() else {
            continue;
        };
        let Ok(name_h) = id.Name() else {
            continue;
        };
        let Ok(full_h) = id.FullName() else {
            continue;
        };
        let name_lower = name_h.to_string().to_lowercase();
        let full_lower = full_h.to_string().to_lowercase();

        let matches = lower_patterns
            .iter()
            .any(|pat| name_lower.contains(pat) || full_lower.contains(pat));
        if !matches {
            continue;
        }

        match pm.RemovePackageAsync(&full_h) {
            Ok(op) => match op.get() {
                Ok(res) => {
                    if res.IsRegistered().unwrap_or(false)
                        || res.ExtendedErrorCode().map(|h| h.is_err()).unwrap_or(false)
                    {
                        let msg = res
                            .ErrorText()
                            .map(|s| s.to_string())
                            .unwrap_or_else(|_| "Removal error".into());
                        errors.push(format!("{full_h}: {msg}"));
                    } else {
                        removed += 1;
                    }
                }
                Err(e) => errors.push(format!("{full_h}: {e}")),
            },
            Err(e) => errors.push(format!("{full_h}: {e}")),
        }
    }

    (removed, errors)
}

#[cfg(not(target_os = "windows"))]
fn remove_appx_packages_native(_app_ids: &[String]) -> (usize, Vec<String>) {
    (0, Vec::new())
}

/// Runs a debloat (or undo) operation, streaming `DebloatEvent` updates and recording history.
pub fn run_debloat<F>(
    catalogue: &DebloatCatalogue,
    feature_ids: &[String],
    app_ids: &[String],
    dry_run: bool,
    undo: bool,
    cancel: &AtomicBool,
    mut on_event: F,
) -> (usize, usize, usize)
where
    F: FnMut(DebloatEvent),
{
    let feat_map: HashMap<&str, &DebloatFeature> = catalogue
        .features
        .iter()
        .map(|f| (f.id.as_str(), f))
        .collect();
    let app_map: HashMap<&str, &DebloatApp> =
        catalogue.apps.iter().map(|a| (a.id.as_str(), a)).collect();

    let build = get_windows_build_number();
    let is_admin = crate::is_administrator();
    let mode = if dry_run { "dryrun" } else { "live" }.to_string();

    let needs_backup = !undo
        && !dry_run
        && feature_ids
            .iter()
            .any(|id| feat_map.get(id.as_str()).is_some_and(|f| !f.reg_file.is_empty()));

    let total = feature_ids.len() + app_ids.len() + usize::from(needs_backup);
    on_event(DebloatEvent::Start {
        mode: mode.clone(),
        undo,
        build,
        admin: is_admin,
        total,
        features: feature_ids.len(),
        apps: app_ids.len(),
    });

    let mut step = 0usize;
    let mut applied = 0usize;
    let mut failed = 0usize;
    let mut skipped = 0usize;
    let mut backup_path: Option<String> = None;

    if needs_backup {
        step += 1;
        on_event(DebloatEvent::Progress {
            step,
            total,
            label: "Creating registry backup".into(),
            status: "running".into(),
            detail: None,
        });
        match create_registry_backup() {
            Ok(p) => {
                let s = p.to_string_lossy().into_owned();
                backup_path = Some(s.clone());
                on_event(DebloatEvent::Progress {
                    step,
                    total,
                    label: "Creating registry backup".into(),
                    status: "done".into(),
                    detail: Some(s),
                });
            }
            Err(e) => {
                failed += 1;
                on_event(DebloatEvent::Progress {
                    step,
                    total,
                    label: "Creating registry backup".into(),
                    status: "failed".into(),
                    detail: Some(e),
                });
            }
        }
    }

    // Phase 2: Registry features
    for fid in feature_ids {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        step += 1;
        let Some(feat) = feat_map.get(fid.as_str()) else {
            skipped += 1;
            continue;
        };

        if (feat.min_build > 0 && build > 0 && build < feat.min_build)
            || (feat.max_build > 0 && build > 0 && build > feat.max_build)
        {
            skipped += 1;
            let msg = format!("Build guard ({}-{})", feat.min_build, feat.max_build);
            on_event(DebloatEvent::Item {
                kind: "feature".into(),
                id: feat.id.clone(),
                label: feat.label.clone(),
                status: "skipped".into(),
                message: msg,
            });
            continue;
        }

        if feat.requires_admin && !is_admin && !dry_run {
            skipped += 1;
            on_event(DebloatEvent::Item {
                kind: "feature".into(),
                id: feat.id.clone(),
                label: feat.label.clone(),
                status: "skipped".into(),
                message: "Administrator rights required".into(),
            });
            continue;
        }

        let reg_name = if undo {
            &feat.undo_reg_file
        } else {
            &feat.reg_file
        };
        if reg_name.is_empty() {
            skipped += 1;
            on_event(DebloatEvent::Item {
                kind: "feature".into(),
                id: feat.id.clone(),
                label: feat.label.clone(),
                status: "skipped".into(),
                message: "No registry file available".into(),
            });
            continue;
        }

        on_event(DebloatEvent::Progress {
            step,
            total,
            label: feat.label.clone(),
            status: "running".into(),
            detail: None,
        });

        if dry_run {
            applied += 1;
            let msg = if undo { "Would revert" } else { "Would apply" };
            on_event(DebloatEvent::Item {
                kind: "feature".into(),
                id: feat.id.clone(),
                label: feat.label.clone(),
                status: "ok".into(),
                message: msg.into(),
            });
            continue;
        }

        let res = read_regfile(reg_name)
            .and_then(|txt| parse_reg_file(&txt))
            .and_then(|ops| apply_reg_ops(&ops));

        match res {
            Ok(()) => {
                applied += 1;
                on_event(DebloatEvent::Item {
                    kind: "feature".into(),
                    id: feat.id.clone(),
                    label: feat.label.clone(),
                    status: "ok".into(),
                    message: if undo { "Reverted" } else { "Applied" }.into(),
                });
            }
            Err(e) => {
                failed += 1;
                on_event(DebloatEvent::Item {
                    kind: "feature".into(),
                    id: feat.id.clone(),
                    label: feat.label.clone(),
                    status: "failed".into(),
                    message: e,
                });
            }
        }
    }

    // Phase 3: AppX removals
    for aid in app_ids {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        step += 1;
        let Some(app) = app_map.get(aid.as_str()) else {
            skipped += 1;
            continue;
        };
        on_event(DebloatEvent::Progress {
            step,
            total,
            label: app.label.clone(),
            status: "running".into(),
            detail: None,
        });

        if dry_run {
            applied += 1;
            on_event(DebloatEvent::Item {
                kind: "app".into(),
                id: app.id.clone(),
                label: app.label.clone(),
                status: "ok".into(),
                message: "Would remove".into(),
            });
            continue;
        }

        let (removed, errs) = remove_appx_packages_native(&app.app_ids);
        if removed > 0 {
            applied += 1;
            on_event(DebloatEvent::Item {
                kind: "app".into(),
                id: app.id.clone(),
                label: app.label.clone(),
                status: "ok".into(),
                message: format!("{removed} package(s) removed"),
            });
        } else if !errs.is_empty() {
            failed += 1;
            on_event(DebloatEvent::Item {
                kind: "app".into(),
                id: app.id.clone(),
                label: app.label.clone(),
                status: "failed".into(),
                message: errs[0].clone(),
            });
        } else {
            applied += 1;
            on_event(DebloatEvent::Item {
                kind: "app".into(),
                id: app.id.clone(),
                label: app.label.clone(),
                status: "ok".into(),
                message: "Not installed".into(),
            });
        }
    }

    let summary = format!(
        "{} debloat: {applied} applied, {skipped} skipped, {failed} failed",
        if undo {
            "Undo"
        } else if dry_run {
            "Preview"
        } else {
            "Live"
        }
    );
    append_history(
        "debloat",
        dry_run,
        applied as i64,
        failed as i64,
        0.0,
        backup_path.as_deref(),
        &summary,
    );

    on_event(DebloatEvent::Done {
        success: failed == 0,
        mode,
        undo,
        applied,
        failed,
        skipped,
        total,
        backup: backup_path,
    });

    (applied, skipped, failed)
}

/// Validates debloat.json consistency and parses every referenced `.reg` file.
pub fn validate_debloat_catalogue(cat: &DebloatCatalogue) -> Result<String, String> {
    if cat.features.is_empty() || cat.apps.is_empty() {
        return Err("Debloat catalogue is empty".into());
    }
    let mut feat_ids = HashSet::new();
    for f in &cat.features {
        if !feat_ids.insert(f.id.clone()) {
            return Err(format!("Duplicate feature id '{}'", f.id));
        }
        if !f.reg_file.is_empty() {
            let txt = read_regfile(&f.reg_file)?;
            parse_reg_file(&txt).map_err(|e| format!("{}: {e}", f.reg_file))?;
        }
        if !f.undo_reg_file.is_empty() {
            let txt = read_regfile(&f.undo_reg_file)?;
            parse_reg_file(&txt).map_err(|e| format!("{}: {e}", f.undo_reg_file))?;
        }
    }

    let mut app_ids = HashSet::new();
    for a in &cat.apps {
        if !app_ids.insert(a.id.clone()) {
            return Err(format!("Duplicate app id '{}'", a.id));
        }
        if !matches!(a.tier.as_str(), "safe" | "recommended" | "thirdparty" | "third_party") {
            return Err(format!("App '{}' has invalid tier '{}'", a.id, a.tier));
        }
    }

    Ok(format!(
        "OK: {} categories, {} features, {} apps, all regfiles validated.",
        cat.categories.len(),
        cat.features.len(),
        cat.apps.len()
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn embedded_debloat_catalogue_and_all_regfiles_are_valid() {
        let cat = parse_debloat_catalogue(EMBEDDED_DEBLOAT_JSON).expect("parse debloat.json");
        let msg = validate_debloat_catalogue(&cat).expect("validate debloat.json + regfiles");
        assert!(msg.starts_with("OK:"));
        assert!(cat.features.len() >= 35);
        assert!(cat.apps.len() >= 150);
    }

    #[test]
    fn dry_run_debloat_never_modifies_system() {
        let cat = parse_debloat_catalogue(EMBEDDED_DEBLOAT_JSON).unwrap();
        let cancel = AtomicBool::new(false);
        let mut events = Vec::new();
        let (applied, skipped, failed) = run_debloat(
            &cat,
            &[cat.features[0].id.clone()],
            &[cat.apps[0].id.clone()],
            true,
            false,
            &cancel,
            |ev| events.push(ev),
        );
        assert_eq!(applied, 2);
        assert_eq!(skipped, 0);
        assert_eq!(failed, 0);
        assert!(matches!(events.last(), Some(DebloatEvent::Done { success: true, .. })));
    }
}
