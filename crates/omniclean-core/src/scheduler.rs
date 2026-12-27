use std::process::Command;

pub const NATIVE_TASK_NAME: &str = "OmniCleanUniversalAutoClean";
pub const WEB_TASK_NAME: &str = "StorageOptimizerAutoClean";

#[cfg(target_os = "windows")]
fn hide_window(cmd: &mut Command) {
    use std::os::windows::process::CommandExt;
    const CREATE_NO_WINDOW: u32 = 0x08000000;
    cmd.creation_flags(CREATE_NO_WINDOW);
}

#[cfg(not(target_os = "windows"))]
fn hide_window(_cmd: &mut Command) {}

/// Returns true if either OmniClean scheduled task exists in Windows Task Scheduler.
pub fn is_scheduled_clean_enabled() -> bool {
    for name in [NATIVE_TASK_NAME, WEB_TASK_NAME] {
        let mut cmd = Command::new("schtasks.exe");
        cmd.args(["/query", "/tn", name]);
        hide_window(&mut cmd);
        if let Ok(out) = cmd.output() {
            if out.status.success() {
                return true;
            }
        }
    }
    false
}

/// Enables or disables the weekly Sunday 12:00 silent cleanup task.
pub fn set_scheduled_clean(enable: bool) -> Result<(), String> {
    if enable {
        let exe = std::env::current_exe()
            .map(|p| p.to_string_lossy().into_owned())
            .unwrap_or_else(|_| "OmniClean.exe".to_string());
        let task_cmd = format!("\"{exe}\" --silent-clean");
        let mut cmd = Command::new("schtasks.exe");
        cmd.args([
            "/create",
            "/tn",
            NATIVE_TASK_NAME,
            "/tr",
            &task_cmd,
            "/sc",
            "weekly",
            "/d",
            "SUN",
            "/st",
            "12:00",
            "/f",
        ]);
        hide_window(&mut cmd);
        let out = cmd.output().map_err(|e| format!("Failed to run schtasks: {e}"))?;
        if out.status.success() {
            Ok(())
        } else {
            let err = String::from_utf8_lossy(&out.stderr).trim().to_string();
            let msg = if err.is_empty() {
                String::from_utf8_lossy(&out.stdout).trim().to_string()
            } else {
                err
            };
            Err(format!("schtasks failed: {msg}"))
        }
    } else {
        let mut any_ok = false;
        let mut last_err = String::new();
        for name in [NATIVE_TASK_NAME, WEB_TASK_NAME] {
            let mut cmd = Command::new("schtasks.exe");
            cmd.args(["/delete", "/tn", name, "/f"]);
            hide_window(&mut cmd);
            if let Ok(out) = cmd.output() {
                if out.status.success() {
                    any_ok = true;
                } else {
                    last_err = String::from_utf8_lossy(&out.stderr).trim().to_string();
                }
            }
        }
        if any_ok || !is_scheduled_clean_enabled() {
            Ok(())
        } else {
            Err(format!("Failed to remove scheduled task: {last_err}"))
        }
    }
}
