use crate::logs_dir;
use chrono::{DateTime, Duration, Local};
use serde::{Deserialize, Serialize};
use std::path::PathBuf;

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HistoryEntry {
    pub timestamp: DateTime<Local>,
    #[serde(rename = "type")]
    pub op_type: String, // "clean" | "debloat" | "uninstall" | "restore"
    #[serde(default)]
    pub dry_run: bool,
    #[serde(default)]
    pub items: i64,
    #[serde(default)]
    pub failures: i64,
    #[serde(default, rename = "freedMB")]
    pub freed_mb: f64,
    #[serde(default)]
    pub manifest: String,
    #[serde(default)]
    pub summary: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
struct HistoryFile {
    #[serde(default)]
    entries: Vec<HistoryEntry>,
}

pub fn history_index_path() -> PathBuf {
    logs_dir().join("history.json")
}

pub fn load_history() -> Vec<HistoryEntry> {
    let path = history_index_path();
    let Ok(raw) = std::fs::read_to_string(&path) else {
        return Vec::new();
    };
    let mut parsed: HistoryFile = serde_json::from_str(&raw).unwrap_or_default();
    parsed.entries.sort_by_key(|a| std::cmp::Reverse(a.timestamp));
    parsed.entries
}

pub fn save_history(entries: &[HistoryEntry]) -> Result<(), String> {
    let dir = logs_dir();
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    let file = HistoryFile {
        entries: entries.to_vec(),
    };
    let json = serde_json::to_string_pretty(&file).map_err(|e| e.to_string())?;
    std::fs::write(history_index_path(), json).map_err(|e| e.to_string())
}

pub fn append_history(
    op_type: &str,
    dry_run: bool,
    items: i64,
    failures: i64,
    freed_mb: f64,
    manifest: Option<&str>,
    summary: &str,
) -> HistoryEntry {
    let entry = HistoryEntry {
        timestamp: Local::now(),
        op_type: op_type.to_string(),
        dry_run,
        items,
        failures,
        freed_mb,
        manifest: manifest.unwrap_or_default().to_string(),
        summary: summary.to_string(),
    };
    let mut all = load_history();
    all.insert(0, entry.clone());
    let _ = save_history(&all);
    entry
}

pub fn prune_history(retention_days: i32) -> usize {
    if retention_days <= 0 {
        return 0;
    }
    let cutoff = Local::now() - Duration::days(retention_days as i64);
    let entries = load_history();
    let mut kept = Vec::with_capacity(entries.len());
    let mut removed = 0usize;

    for e in entries {
        if e.timestamp >= cutoff {
            kept.push(e);
        } else {
            removed += 1;
            if !e.manifest.is_empty() {
                let _ = std::fs::remove_file(&e.manifest);
            }
        }
    }
    if removed > 0 {
        let _ = save_history(&kept);
    }
    removed
}

pub fn export_history_csv(entries: &[HistoryEntry]) -> String {
    let mut out = String::from("Timestamp,Type,Mode,Items,Failures,FreedMB,Summary,Manifest\r\n");
    for e in entries {
        let mode = if e.dry_run { "Preview" } else { "Live" };
        out.push_str(&format!(
            "{},{},{},{},{},{:.2},{},{}\r\n",
            csv_escape(&e.timestamp.to_rfc3339()),
            csv_escape(&e.op_type),
            mode,
            e.items,
            e.failures,
            e.freed_mb,
            csv_escape(&e.summary),
            csv_escape(&e.manifest)
        ));
    }
    out
}

fn csv_escape(s: &str) -> String {
    if s.contains([',', '"', '\r', '\n']) {
        format!("\"{}\"", s.replace('"', "\"\""))
    } else {
        s.to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn csv_export_escapes_commas_and_quotes() {
        let e = HistoryEntry {
            timestamp: Local::now(),
            op_type: "clean".into(),
            dry_run: false,
            items: 5,
            failures: 0,
            freed_mb: 123.45,
            manifest: r"C:\logs\m.log".into(),
            summary: r#"Cleaned "Temp", 5 targets"#.into(),
        };
        let csv = export_history_csv(&[e]);
        assert!(csv.contains("\"Cleaned \"\"Temp\"\", 5 targets\""));
    }
}
