use crate::history::append_history;
use crate::logs_dir;
use crate::resolvers::{
    get_icon_cache_files, is_protected_path, is_reparse_point, ResolvedTaxonomy,
};
use crate::taxonomy::{find_target, CleanupGroup, CleanupTarget};
use chrono::Local;
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::fs::OpenOptions;
use std::io::Write;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TargetScanResult {
    pub id: String,
    pub name: String,
    pub desc: String,
    pub group: String,
    pub group_id: String,
    pub kind: String,
    pub tier: String,
    pub requires_admin: bool,
    pub opt_in: bool,
    pub installed: bool,
    #[serde(rename = "sizeMB")]
    pub size_mb: f64,
    pub paths: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(tag = "type", rename_all = "lowercase")]
pub enum CleanEvent {
    Progress {
        step: usize,
        total: usize,
        label: String,
        detail: String,
    },
    Item {
        id: String,
        label: String,
        status: String, // "ok" | "skipped" | "failed"
        #[serde(rename = "freedMB")]
        freed_mb: f64,
        message: String,
    },
    Done {
        success: bool,
        #[serde(rename = "dryRun")]
        dry_run: bool,
        total: usize,
        processed: usize,
        failed: usize,
        #[serde(rename = "freedMB")]
        freed_mb: f64,
        manifest: Option<String>,
    },
}

#[derive(Debug, Clone)]
pub struct CleanSummary {
    pub success: bool,
    pub dry_run: bool,
    pub processed: usize,
    pub failed: usize,
    pub freed_mb: f64,
    pub manifest_path: Option<PathBuf>,
    pub logs: Vec<String>,
}

/// Walks files iteratively, skipping reparse points and checking `cancel`.
pub fn walk_files_size_bytes(root: &Path, cancel: &AtomicBool) -> u64 {
    if !root.exists() {
        return 0;
    }
    if root.is_file() {
        return std::fs::metadata(root).map(|m| m.len()).unwrap_or(0);
    }
    let mut total = 0u64;
    let mut stack = vec![root.to_path_buf()];
    while let Some(dir) = stack.pop() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let Ok(rd) = std::fs::read_dir(&dir) else {
            continue;
        };
        for entry in rd.flatten() {
            if cancel.load(Ordering::Relaxed) {
                break;
            }
            let p = entry.path();
            if is_reparse_point(&p) {
                continue;
            }
            if let Ok(meta) = entry.metadata() {
                if meta.is_dir() {
                    stack.push(p);
                } else {
                    total = total.saturating_add(meta.len());
                }
            }
        }
    }
    total
}

#[cfg(target_os = "windows")]
pub fn query_recycle_bin_bytes(drive_letter: &str) -> u64 {
    use windows::core::PCWSTR;
    use windows::Win32::UI::Shell::{SHQueryRecycleBinW, SHQUERYRBINFO};

    let root = format!(r"{}:\", drive_letter.trim_end_matches(':'));
    let wide: Vec<u16> = root.encode_utf16().chain(std::iter::once(0)).collect();
    let mut info = SHQUERYRBINFO {
        cbSize: std::mem::size_of::<SHQUERYRBINFO>() as u32,
        i64Size: 0,
        i64NumItems: 0,
    };
    unsafe {
        if SHQueryRecycleBinW(PCWSTR(wide.as_ptr()), &mut info).is_ok() && info.i64Size > 0 {
            info.i64Size as u64
        } else {
            0
        }
    }
}

#[cfg(not(target_os = "windows"))]
pub fn query_recycle_bin_bytes(_drive_letter: &str) -> u64 {
    0
}

#[cfg(target_os = "windows")]
pub fn empty_recycle_bin(drive_letter: &str) -> Result<(), String> {
    use windows::core::PCWSTR;
    use windows::Win32::Foundation::HWND;
    use windows::Win32::UI::Shell::{
        SHEmptyRecycleBinW, SHERB_NOCONFIRMATION, SHERB_NOPROGRESSUI, SHERB_NOSOUND,
    };

    let root = format!(r"{}:\", drive_letter.trim_end_matches(':'));
    let wide: Vec<u16> = root.encode_utf16().chain(std::iter::once(0)).collect();
    let flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
    unsafe {
        match SHEmptyRecycleBinW(HWND::default(), PCWSTR(wide.as_ptr()), flags) {
            Ok(()) => Ok(()),
            Err(e) if e.code().0 == 0x8000FFFF_u32 as i32 => Ok(()),
            Err(e) => Err(format!("SHEmptyRecycleBinW failed: {e}")),
        }
    }
}

#[cfg(not(target_os = "windows"))]
pub fn empty_recycle_bin(_drive_letter: &str) -> Result<(), String> {
    Ok(())
}

/// Temporarily stops `wuauserv` when elevated; returns true if we stopped it and should restart it.
#[cfg(target_os = "windows")]
fn try_stop_wuauserv() -> bool {
    use windows::core::w;
    use windows::Win32::System::Services::{
        CloseServiceHandle, ControlService, OpenSCManagerW, OpenServiceW, SC_MANAGER_CONNECT,
        SERVICE_CONTROL_STOP, SERVICE_QUERY_STATUS, SERVICE_STATUS, SERVICE_STOP,
    };
    if !crate::is_administrator() {
        return false;
    }
    unsafe {
        let Ok(scm) = OpenSCManagerW(None, None, SC_MANAGER_CONNECT) else {
            return false;
        };
        let Ok(svc) = OpenServiceW(scm, w!("wuauserv"), SERVICE_STOP | SERVICE_QUERY_STATUS) else {
            let _ = CloseServiceHandle(scm);
            return false;
        };
        let mut status = SERVICE_STATUS::default();
        let stopped = ControlService(svc, SERVICE_CONTROL_STOP, &mut status).is_ok();
        let _ = CloseServiceHandle(svc);
        let _ = CloseServiceHandle(scm);
        if stopped {
            std::thread::sleep(std::time::Duration::from_millis(600));
        }
        stopped
    }
}

#[cfg(target_os = "windows")]
fn try_start_wuauserv() {
    use windows::core::w;
    use windows::Win32::System::Services::{
        CloseServiceHandle, OpenSCManagerW, OpenServiceW, StartServiceW, SC_MANAGER_CONNECT,
        SERVICE_START,
    };
    unsafe {
        if let Ok(scm) = OpenSCManagerW(None, None, SC_MANAGER_CONNECT) {
            if let Ok(svc) = OpenServiceW(scm, w!("wuauserv"), SERVICE_START) {
                let _ = StartServiceW(svc, None);
                let _ = CloseServiceHandle(svc);
            }
            let _ = CloseServiceHandle(scm);
        }
    }
}

#[cfg(not(target_os = "windows"))]
fn try_stop_wuauserv() -> bool {
    false
}
#[cfg(not(target_os = "windows"))]
fn try_start_wuauserv() {}

pub fn measure_target_mb(
    target: &CleanupTarget,
    resolved: &ResolvedTaxonomy,
    drive_letter: &str,
    cancel: &AtomicBool,
) -> (bool, f64) {
    if target.kind == "recycle" {
        let bytes = query_recycle_bin_bytes(drive_letter);
        return (true, bytes as f64 / (1024.0 * 1024.0));
    }
    if target.kind == "empty_dirs" {
        return (true, 0.0);
    }

    let paths = resolved.get(&target.id);
    if paths.is_empty() {
        return (false, 0.0);
    }

    let mut total_bytes = 0u64;
    let mode = target.cleanup_mode();
    for p in paths {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        if mode == "icons_only" {
            for f in get_icon_cache_files(p) {
                total_bytes = total_bytes
                    .saturating_add(std::fs::metadata(&f).map(|m| m.len()).unwrap_or(0));
            }
        } else {
            total_bytes = total_bytes.saturating_add(walk_files_size_bytes(p, cancel));
        }
    }
    (true, total_bytes as f64 / (1024.0 * 1024.0))
}

/// Scans every target in the taxonomy, reporting live progress.
pub fn scan_targets<F>(
    groups: &[CleanupGroup],
    drive_letter: &str,
    cancel: &AtomicBool,
    mut on_progress: F,
) -> Vec<TargetScanResult>
where
    F: FnMut(usize, usize, &str, f64),
{
    let resolved = ResolvedTaxonomy::resolve(groups, drive_letter);
    let targets: Vec<&CleanupTarget> = groups.iter().flat_map(|g| g.targets.iter()).collect();
    let total = targets.len();
    let mut results = Vec::with_capacity(total);
    let mut running_mb = 0.0;

    for (idx, t) in targets.into_iter().enumerate() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let (installed, size_mb) = measure_target_mb(t, &resolved, drive_letter, cancel);
        if installed {
            running_mb += size_mb;
        }
        on_progress(idx + 1, total, &t.name, running_mb);
        results.push(TargetScanResult {
            id: t.id.clone(),
            name: t.name.clone(),
            desc: t.desc.clone(),
            group: t.group.clone(),
            group_id: t.group_id.clone(),
            kind: t.kind.clone(),
            tier: t.effective_tier().to_string(),
            requires_admin: t.requires_admin,
            opt_in: t.opt_in,
            installed,
            size_mb,
            paths: resolved
                .get(&t.id)
                .iter()
                .map(|p| p.to_string_lossy().into_owned())
                .collect(),
        });
    }
    results
}

fn delete_path_contents(
    path: &Path,
    mode: &str,
    dry_run: bool,
    cancel: &AtomicBool,
    manifest: &mut Option<std::fs::File>,
) -> (u64, usize, usize) {
    if is_protected_path(path) || is_reparse_point(path) || !path.exists() {
        return (0, 0, 0);
    }

    let mut freed = 0u64;
    let mut deleted = 0usize;
    let mut failed = 0usize;

    let mut log_line = |line: &str| {
        if let Some(f) = manifest.as_mut() {
            let _ = writeln!(f, "{line}");
        }
    };

    if mode == "icons_only" {
        for f in get_icon_cache_files(path) {
            if cancel.load(Ordering::Relaxed) {
                break;
            }
            let sz = std::fs::metadata(&f).map(|m| m.len()).unwrap_or(0);
            if dry_run {
                freed = freed.saturating_add(sz);
                deleted += 1;
                log_line(&format!("[DRY-RUN] FILE {}", f.display()));
            } else {
                match std::fs::remove_file(&f) {
                    Ok(_) => {
                        freed = freed.saturating_add(sz);
                        deleted += 1;
                        log_line(&format!("[DELETED] FILE {}", f.display()));
                    }
                    Err(e) => {
                        failed += 1;
                        log_line(&format!("[FAILED] FILE {} ({e})", f.display()));
                    }
                }
            }
        }
        return (freed, deleted, failed);
    }

    if path.is_file() {
        let sz = std::fs::metadata(path).map(|m| m.len()).unwrap_or(0);
        if dry_run {
            log_line(&format!("[DRY-RUN] FILE {}", path.display()));
            return (sz, 1, 0);
        }
        return match std::fs::remove_file(path) {
            Ok(_) => {
                log_line(&format!("[DELETED] FILE {}", path.display()));
                (sz, 1, 0)
            }
            Err(e) => {
                log_line(&format!("[FAILED] FILE {} ({e})", path.display()));
                (0, 0, 1)
            }
        };
    }

    // Directory traversal: delete files first, then empty subdirs bottom-up.
    let mut dirs_postorder = Vec::new();
    let mut stack = vec![path.to_path_buf()];

    while let Some(dir) = stack.pop() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let Ok(rd) = std::fs::read_dir(&dir) else {
            continue;
        };
        for entry in rd.flatten() {
            if cancel.load(Ordering::Relaxed) {
                break;
            }
            let p = entry.path();
            if is_protected_path(&p) || is_reparse_point(&p) {
                continue;
            }
            if let Ok(meta) = entry.metadata() {
                if meta.is_dir() {
                    dirs_postorder.push(p.clone());
                    stack.push(p);
                } else {
                    let sz = meta.len();
                    if dry_run {
                        freed = freed.saturating_add(sz);
                        deleted += 1;
                    } else {
                        match std::fs::remove_file(&p) {
                            Ok(_) => {
                                freed = freed.saturating_add(sz);
                                deleted += 1;
                                log_line(&format!("[DELETED] FILE {}", p.display()));
                            }
                            Err(e) => {
                                failed += 1;
                                log_line(&format!("[FAILED] FILE {} ({e})", p.display()));
                            }
                        }
                    }
                }
            }
        }
    }

    // Remove subdirectories deepest-first.
    for d in dirs_postorder.into_iter().rev() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        if !dry_run {
            let _ = std::fs::remove_dir(&d);
        }
    }

    if mode == "remove_dir" && !dry_run && !cancel.load(Ordering::Relaxed) {
        let _ = std::fs::remove_dir(path);
    }

    (freed, deleted, failed)
}

fn clean_empty_dirs_under(root: &Path, dry_run: bool, cancel: &AtomicBool) -> usize {
    if !root.is_dir() || is_protected_path(root) || is_reparse_point(root) {
        return 0;
    }
    let mut removed = 0usize;
    let mut dirs = Vec::new();
    let mut stack = vec![root.to_path_buf()];
    while let Some(d) = stack.pop() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        if let Ok(rd) = std::fs::read_dir(&d) {
            for e in rd.flatten() {
                let p = e.path();
                if p.is_dir() && !is_reparse_point(&p) && !is_protected_path(&p) {
                    dirs.push(p.clone());
                    stack.push(p);
                }
            }
        }
    }
    for d in dirs.into_iter().rev() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let is_empty = std::fs::read_dir(&d)
            .map(|mut rd| rd.next().is_none())
            .unwrap_or(false);
        if is_empty && (dry_run || std::fs::remove_dir(&d).is_ok()) {
            removed += 1;
        }
    }
    removed
}

/// Runs a cleanup across `category_ids`, writing a deletion manifest, recording history,
/// and streaming `CleanEvent` updates.
pub fn run_clean<F>(
    groups: &[CleanupGroup],
    category_ids: &[String],
    drive_letter: &str,
    dry_run: bool,
    cancel: &AtomicBool,
    mut on_event: F,
) -> CleanSummary
where
    F: FnMut(CleanEvent),
{
    let resolved = ResolvedTaxonomy::resolve(groups, drive_letter);
    let wanted: HashSet<String> = category_ids.iter().map(|s| s.to_lowercase()).collect();

    let selected: Vec<&CleanupTarget> = groups
        .iter()
        .flat_map(|g| g.targets.iter())
        .filter(|t| wanted.contains(&t.id.to_lowercase()))
        .collect();

    let total = selected.len();
    let stamp = Local::now().format("%Y%m%d-%H%M%S").to_string();
    let manifest_path = logs_dir().join(format!("clean-{stamp}.log"));
    let _ = std::fs::create_dir_all(logs_dir());
    let mut manifest_file = OpenOptions::new()
        .create(true)
        .write(true)
        .truncate(true)
        .open(&manifest_path)
        .ok();

    if let Some(f) = manifest_file.as_mut() {
        let _ = writeln!(
            f,
            "OmniClean v{} Cleanup Manifest ({}) - Drive {}:",
            crate::APP_VERSION,
            if dry_run { "PREVIEW / DRY RUN" } else { "LIVE" },
            drive_letter.trim_end_matches(':')
        );
        let _ = writeln!(f, "Timestamp: {}", Local::now().to_rfc3339());
        let _ = writeln!(f, "------------------------------------------------------------");
    }

    let mut total_freed_mb = 0.0;
    let mut total_items = 0i64;
    let mut total_failed = 0usize;
    let mut processed = 0usize;
    let mut logs = Vec::new();

    for (idx, target) in selected.into_iter().enumerate() {
        if cancel.load(Ordering::Relaxed) {
            break;
        }
        let step = idx + 1;
        on_event(CleanEvent::Progress {
            step,
            total,
            label: format!(
                "{} {}",
                if dry_run { "Previewing" } else { "Cleaning" },
                target.name
            ),
            detail: format!("{step} / {total}"),
        });

        let mut target_freed_bytes = 0u64;
        let mut target_deleted = 0usize;
        let mut target_failed = 0usize;
        let mut status = "ok".to_string();
        let message;

        if target.kind == "recycle" {
            let before = query_recycle_bin_bytes(drive_letter);
            if dry_run {
                target_freed_bytes = before;
                message = format!(
                    "Would empty Recycle Bin (~{:.1} MB)",
                    before as f64 / (1024.0 * 1024.0)
                );
            } else {
                match empty_recycle_bin(drive_letter) {
                    Ok(_) => {
                        target_freed_bytes = before;
                        target_deleted = 1;
                        message = "Recycle Bin emptied".to_string();
                    }
                    Err(e) => {
                        status = "failed".to_string();
                        target_failed = 1;
                        message = e;
                    }
                }
            }
        } else if target.kind == "empty_dirs" {
            let mut removed = 0;
            for p in resolved.get(&target.id) {
                removed += clean_empty_dirs_under(p, dry_run, cancel);
            }
            target_deleted = removed;
            message = if dry_run {
                format!("Would remove {removed} empty folder(s)")
            } else {
                format!("Removed {removed} empty folder(s)")
            };
        } else {
            let stopped_wu = if !dry_run && target.id == "win_update" {
                try_stop_wuauserv()
            } else {
                false
            };

            let paths = resolved.get(&target.id);
            if paths.is_empty() {
                status = "skipped".to_string();
                message = "Not detected".to_string();
            } else {
                for p in paths {
                    if cancel.load(Ordering::Relaxed) {
                        break;
                    }
                    let (b, d, f) = delete_path_contents(
                        p,
                        target.cleanup_mode(),
                        dry_run,
                        cancel,
                        &mut manifest_file,
                    );
                    target_freed_bytes = target_freed_bytes.saturating_add(b);
                    target_deleted += d;
                    target_failed += f;
                }
                let mb = target_freed_bytes as f64 / (1024.0 * 1024.0);
                message = if dry_run {
                    format!("Would reclaim {:.1} MB ({target_deleted} items)", mb)
                } else {
                    format!("Reclaimed {:.1} MB ({target_deleted} items)", mb)
                };
            }

            if stopped_wu {
                try_start_wuauserv();
            }
        }

        let freed_mb = target_freed_bytes as f64 / (1024.0 * 1024.0);
        total_freed_mb += freed_mb;
        total_items += target_deleted as i64;
        if status == "failed" || target_failed > 0 {
            total_failed += target_failed.max(1);
        }
        processed += 1;

        let log_entry = format!("[{}] {}: {}", status.to_uppercase(), target.name, message);
        logs.push(log_entry.clone());
        if let Some(f) = manifest_file.as_mut() {
            let _ = writeln!(f, "{log_entry}");
        }

        on_event(CleanEvent::Item {
            id: target.id.clone(),
            label: target.name.clone(),
            status,
            freed_mb,
            message,
        });
    }

    if let Some(f) = manifest_file.as_mut() {
        let _ = writeln!(f, "------------------------------------------------------------");
        let _ = writeln!(
            f,
            "Summary: processed={processed}/{total}, items={total_items}, failed={total_failed}, freed={total_freed_mb:.2} MB"
        );
    }

    let summary_text = if dry_run {
        format!(
            "Previewed {processed} target(s): ~{} estimated",
            crate::format_size_mb(total_freed_mb)
        )
    } else {
        format!(
            "Cleaned {processed} target(s): {} reclaimed",
            crate::format_size_mb(total_freed_mb)
        )
    };

    let manifest_str = manifest_path.to_string_lossy().into_owned();
    append_history(
        "clean",
        dry_run,
        total_items,
        total_failed as i64,
        total_freed_mb,
        Some(&manifest_str),
        &summary_text,
    );

    let success = total_failed == 0 && !cancel.load(Ordering::Relaxed);
    on_event(CleanEvent::Done {
        success,
        dry_run,
        total,
        processed,
        failed: total_failed,
        freed_mb: total_freed_mb,
        manifest: Some(manifest_str),
    });

    CleanSummary {
        success,
        dry_run,
        processed,
        failed: total_failed,
        freed_mb: total_freed_mb,
        manifest_path: Some(manifest_path),
        logs,
    }
}

/// Safe default targets (Tier A and non-opt-in Tier B, non-admin unless elevated).
pub fn safe_target_ids(groups: &[CleanupGroup]) -> Vec<String> {
    let is_admin = crate::is_administrator();
    groups
        .iter()
        .flat_map(|g| g.targets.iter())
        .filter(|t| {
            !t.opt_in
                && (t.effective_tier() == "A" || t.effective_tier() == "B")
                && (!t.requires_admin || is_admin)
        })
        .map(|t| t.id.clone())
        .collect()
}

/// Helper to validate that a category ID exists in taxonomy.
pub fn is_valid_category_id(groups: &[CleanupGroup], id: &str) -> bool {
    find_target(groups, id).is_some()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn dry_run_never_deletes_files_and_live_run_deletes() {
        let dir = tempfile::tempdir().unwrap();
        let file = dir.path().join("cache.tmp");
        std::fs::write(&file, vec![42u8; 4096]).unwrap();

        let cancel = AtomicBool::new(false);
        let mut manifest = None;
        let (freed, count, failed) =
            delete_path_contents(dir.path(), "contents", true, &cancel, &mut manifest);
        assert_eq!(freed, 4096);
        assert_eq!(count, 1);
        assert_eq!(failed, 0);
        assert!(file.exists(), "Dry run must never delete files");

        let (freed2, count2, failed2) =
            delete_path_contents(dir.path(), "contents", false, &cancel, &mut manifest);
        assert_eq!(freed2, 4096);
        assert_eq!(count2, 1);
        assert_eq!(failed2, 0);
        assert!(!file.exists(), "Live run should delete targeted file");
    }
}
