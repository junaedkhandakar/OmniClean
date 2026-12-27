use crate::history::append_history;
use crate::logs_dir;
use chrono::{DateTime, Local};
use serde::{Deserialize, Serialize};
use std::path::PathBuf;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RestorePointEntry {
    pub timestamp: DateTime<Local>,
    pub reason: String,
    pub operation: String,
    pub succeeded: bool,
    pub note: String,
}

#[derive(Debug, Default, Serialize, Deserialize)]
struct RestoreIndexFile {
    #[serde(default)]
    points: Vec<RestorePointEntry>,
}

pub fn restore_index_path() -> PathBuf {
    logs_dir().join("restore-points.json")
}

pub fn load_restore_points() -> Vec<RestorePointEntry> {
    let Ok(raw) = std::fs::read_to_string(restore_index_path()) else {
        return Vec::new();
    };
    let mut parsed: RestoreIndexFile = serde_json::from_str(&raw).unwrap_or_default();
    parsed.points.sort_by_key(|a| std::cmp::Reverse(a.timestamp));
    parsed.points
}

pub fn save_restore_points(points: &[RestorePointEntry]) -> Result<(), String> {
    std::fs::create_dir_all(logs_dir()).map_err(|e| e.to_string())?;
    let file = RestoreIndexFile {
        points: points.to_vec(),
    };
    let json = serde_json::to_string_pretty(&file).map_err(|e| e.to_string())?;
    std::fs::write(restore_index_path(), json).map_err(|e| e.to_string())
}

#[cfg(target_os = "windows")]
#[repr(C, packed)]
struct RestorePtInfoW {
    dw_event_type: u32,
    dw_restore_pt_type: u32,
    ll_sequence_number: i64,
    sz_description: [u16; 256],
}

#[cfg(target_os = "windows")]
#[repr(C, packed)]
struct StateMgrStatus {
    n_status: u32,
    ll_sequence_number: i64,
}

#[cfg(target_os = "windows")]
type SrSetRestorePointWFn =
    unsafe extern "system" fn(*const RestorePtInfoW, *mut StateMgrStatus) -> i32;

/// Creates a Windows System Restore Point via `SRSetRestorePointW` (loaded from `srclient.dll` / `advapi32.dll`).
/// Never blocks silently: returns `(succeeded, human_readable_note)`.
#[cfg(target_os = "windows")]
pub fn create_system_restore_point(reason: &str, operation: &str) -> RestorePointEntry {
    use windows::core::{s, w};
    use windows::Win32::System::LibraryLoader::{GetProcAddress, LoadLibraryW};

    let (succeeded, note) = if !crate::is_administrator() {
        (
            false,
            "A restore point was not created: Administrator rights are required. Start OmniClean as Administrator to enable this.".to_string(),
        )
    } else {
        unsafe {
            let lib = LoadLibraryW(w!("srclient.dll")).or_else(|_| LoadLibraryW(w!("advapi32.dll")));
            match lib {
                Ok(hmod) => match GetProcAddress(hmod, s!("SRSetRestorePointW")) {
                    Some(proc_addr) => {
                        let func: SrSetRestorePointWFn = std::mem::transmute(proc_addr);
                        let mut desc = [0u16; 256];
                        for (i, ch) in reason.encode_utf16().take(255).enumerate() {
                            desc[i] = ch;
                        }
                        let begin = RestorePtInfoW {
                            dw_event_type: 100,       // BEGIN_SYSTEM_CHANGE
                            dw_restore_pt_type: 12,   // MODIFY_SETTINGS
                            ll_sequence_number: 0,
                            sz_description: desc,
                        };
                        let mut status = StateMgrStatus {
                            n_status: 0,
                            ll_sequence_number: 0,
                        };
                        let ok = func(&begin, &mut status) != 0;
                        if ok {
                            let end = RestorePtInfoW {
                                dw_event_type: 101, // END_SYSTEM_CHANGE
                                dw_restore_pt_type: 12,
                                ll_sequence_number: status.ll_sequence_number,
                                sz_description: desc,
                            };
                            let mut end_status = StateMgrStatus {
                                n_status: 0,
                                ll_sequence_number: 0,
                            };
                            let _ = func(&end, &mut end_status);
                            (true, format!("Restore point created ({reason})."))
                        } else {
                            let code = status.n_status;
                            (
                                false,
                                format!("Windows refused the restore point (status {code}). System Protection may be switched off for this drive."),
                            )
                        }
                    }
                    None => (
                        false,
                        "SRSetRestorePointW is unavailable on this Windows installation."
                            .to_string(),
                    ),
                },
                Err(e) => (
                    false,
                    format!("Could not load System Restore library: {e}"),
                ),
            }
        }
    };

    let entry = RestorePointEntry {
        timestamp: Local::now(),
        reason: reason.to_string(),
        operation: operation.to_string(),
        succeeded,
        note,
    };

    let mut all = load_restore_points();
    all.insert(0, entry.clone());
    let _ = save_restore_points(&all);
    append_history(
        "restore",
        false,
        i64::from(succeeded),
        i64::from(!succeeded),
        0.0,
        None,
        reason,
    );
    entry
}

#[cfg(not(target_os = "windows"))]
pub fn create_system_restore_point(reason: &str, operation: &str) -> RestorePointEntry {
    RestorePointEntry {
        timestamp: Local::now(),
        reason: reason.to_string(),
        operation: operation.to_string(),
        succeeded: false,
        note: "System Restore is only supported on Windows.".to_string(),
    }
}
