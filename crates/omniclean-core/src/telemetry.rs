use serde::{Deserialize, Serialize};

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DriveInfoMetrics {
    pub letter: String, // e.g. "C:"
    pub label: String,
    pub total_bytes: u64,
    pub free_bytes: u64,
    pub used_bytes: u64,
    pub used_pct: f64,
    pub free_pct: f64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MemoryMetrics {
    pub load_pct: u32,
    pub total_bytes: u64,
    pub avail_bytes: u64,
    pub used_bytes: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PowerMetrics {
    pub on_ac: bool,
    pub has_battery: bool,
    pub battery_pct: u8,
    pub charging: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PhysicalDiskHealth {
    pub model: String,
    pub media_type: String,
    pub bus_type: String,
    pub health_status: String,
    pub size_gb: u64,
    pub temp_c: Option<i32>,
    pub wear_pct: Option<u32>,
    pub power_on_hours: Option<u32>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct SystemSummary {
    pub cpu_model: String,
    pub logical_cores: usize,
    pub os_build: u32,
    pub uptime_secs: u64,
    pub is_admin: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct HealthFactor {
    pub label: String,
    pub impact: i32,
    pub detail: String,
}

/// Computes explainable 0-100 health score matching OmniClean v3.0.2 weights.
pub fn compute_health_score(
    drive_free_pct: f64,
    drive_letter: &str,
    reclaimable_mb: f64,
    startup_enabled: usize,
    ram_load_pct: u32,
    disks: &[PhysicalDiskHealth],
) -> (i32, Vec<HealthFactor>) {
    let mut factors = Vec::new();

    for d in disks {
        if !d.health_status.is_empty() && !d.health_status.eq_ignore_ascii_case("Healthy") {
            factors.push(HealthFactor {
                label: "Disk health warning".into(),
                impact: 25,
                detail: format!("{} reports status: {}.", d.model, d.health_status),
            });
        }
    }

    if drive_free_pct < 10.0 {
        factors.push(HealthFactor {
            label: "Low free space".into(),
            impact: 30,
            detail: format!("Only {:.1}% of drive {} is free.", drive_free_pct, drive_letter),
        });
    } else if drive_free_pct < 20.0 {
        factors.push(HealthFactor {
            label: "Free space is tightening".into(),
            impact: 15,
            detail: format!("Only {:.1}% of drive {} is free.", drive_free_pct, drive_letter),
        });
    }

    if reclaimable_mb > 0.0 {
        let impact = ((reclaimable_mb / 1024.0) * 5.0).min(25.0) as i32;
        if impact > 0 {
            factors.push(HealthFactor {
                label: "Reclaimable caches".into(),
                impact,
                detail: format!(
                    "{} of temporary data can be reclaimed.",
                    crate::format_size_mb(reclaimable_mb)
                ),
            });
        }
    }

    if startup_enabled > 12 {
        factors.push(HealthFactor {
            label: "Heavy startup load".into(),
            impact: 15,
            detail: format!("{startup_enabled} programs launch at sign-in."),
        });
    } else if startup_enabled > 7 {
        factors.push(HealthFactor {
            label: "Startup load".into(),
            impact: 7,
            detail: format!("{startup_enabled} programs launch at sign-in."),
        });
    }

    if ram_load_pct > 90 {
        factors.push(HealthFactor {
            label: "Memory pressure".into(),
            impact: 15,
            detail: format!("RAM is {ram_load_pct}% used."),
        });
    } else if ram_load_pct > 75 {
        factors.push(HealthFactor {
            label: "Memory load".into(),
            impact: 7,
            detail: format!("RAM is {ram_load_pct}% used."),
        });
    }

    let total_deduction: i32 = factors.iter().map(|f| f.impact).sum();
    let score = (100 - total_deduction).clamp(0, 100);
    (score, factors)
}

#[derive(Default)]
pub struct CpuSampler {
    prev_idle: u64,
    prev_kernel: u64,
    prev_user: u64,
    initialized: bool,
}

impl CpuSampler {
    #[cfg(target_os = "windows")]
    pub fn sample_percent(&mut self) -> u32 {
        use windows::Win32::Foundation::FILETIME;
        use windows::Win32::System::Threading::GetSystemTimes;

        let to_u64 = |ft: FILETIME| ((ft.dwHighDateTime as u64) << 32) | (ft.dwLowDateTime as u64);
        let (mut idle, mut kernel, mut user) =
            (FILETIME::default(), FILETIME::default(), FILETIME::default());
        unsafe {
            if GetSystemTimes(Some(&mut idle), Some(&mut kernel), Some(&mut user)).is_err() {
                return 0;
            }
        }
        let (i, k, u) = (to_u64(idle), to_u64(kernel), to_u64(user));
        let pct = if self.initialized {
            let di = i.saturating_sub(self.prev_idle);
            let dk = k.saturating_sub(self.prev_kernel);
            let du = u.saturating_sub(self.prev_user);
            let total = dk.saturating_add(du);
            if total > 0 {
                let busy = total.saturating_sub(di) as f64 / total as f64 * 100.0;
                busy.clamp(0.0, 100.0).round() as u32
            } else {
                0
            }
        } else {
            0
        };
        self.prev_idle = i;
        self.prev_kernel = k;
        self.prev_user = u;
        self.initialized = true;
        pct
    }

    #[cfg(not(target_os = "windows"))]
    pub fn sample_percent(&mut self) -> u32 {
        0
    }
}

#[cfg(target_os = "windows")]
pub fn list_fixed_drives() -> Vec<DriveInfoMetrics> {
    use windows::core::PCWSTR;
    use windows::Win32::Storage::FileSystem::{
        GetDiskFreeSpaceExW, GetDriveTypeW, GetLogicalDrives, GetVolumeInformationW,
    };

    const DRIVE_FIXED: u32 = 3;
    let mask = unsafe { GetLogicalDrives() };
    let mut drives = Vec::new();

    for bit in 0..26u32 {
        if (mask & (1 << bit)) == 0 {
            continue;
        }
        let letter_char = (b'A' + bit as u8) as char;
        let root = format!(r"{letter_char}:\");
        let wide: Vec<u16> = root.encode_utf16().chain(std::iter::once(0)).collect();
        let dtype = unsafe { GetDriveTypeW(PCWSTR(wide.as_ptr())) };
        if dtype != DRIVE_FIXED {
            continue;
        }

        let mut avail = 0u64;
        let mut total = 0u64;
        let mut free = 0u64;
        let ok = unsafe {
            GetDiskFreeSpaceExW(
                PCWSTR(wide.as_ptr()),
                Some(&mut avail),
                Some(&mut total),
                Some(&mut free),
            )
            .is_ok()
        };
        if !ok || total == 0 {
            continue;
        }

        let mut vol_name = [0u16; 261];
        let label = unsafe {
            if GetVolumeInformationW(
                PCWSTR(wide.as_ptr()),
                Some(&mut vol_name),
                None,
                None,
                None,
                None,
            )
            .is_ok()
            {
                let len = vol_name.iter().position(|&c| c == 0).unwrap_or(0);
                String::from_utf16_lossy(&vol_name[..len])
            } else {
                String::new()
            }
        };

        let used = total.saturating_sub(avail);
        let used_pct = (used as f64 / total as f64 * 100.0).clamp(0.0, 100.0);
        let free_pct = (avail as f64 / total as f64 * 100.0).clamp(0.0, 100.0);

        drives.push(DriveInfoMetrics {
            letter: format!("{letter_char}:"),
            label: if label.is_empty() {
                "Local Disk".into()
            } else {
                label
            },
            total_bytes: total,
            free_bytes: avail,
            used_bytes: used,
            used_pct,
            free_pct,
        });
    }
    drives
}

#[cfg(not(target_os = "windows"))]
pub fn list_fixed_drives() -> Vec<DriveInfoMetrics> {
    Vec::new()
}

#[cfg(target_os = "windows")]
pub fn get_memory_metrics() -> MemoryMetrics {
    use windows::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};

    let mut ms = MEMORYSTATUSEX {
        dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    unsafe {
        if GlobalMemoryStatusEx(&mut ms).is_ok() {
            return MemoryMetrics {
                load_pct: ms.dwMemoryLoad,
                total_bytes: ms.ullTotalPhys,
                avail_bytes: ms.ullAvailPhys,
                used_bytes: ms.ullTotalPhys.saturating_sub(ms.ullAvailPhys),
            };
        }
    }
    MemoryMetrics {
        load_pct: 0,
        total_bytes: 0,
        avail_bytes: 0,
        used_bytes: 0,
    }
}

#[cfg(not(target_os = "windows"))]
pub fn get_memory_metrics() -> MemoryMetrics {
    MemoryMetrics {
        load_pct: 0,
        total_bytes: 0,
        avail_bytes: 0,
        used_bytes: 0,
    }
}

/// Flushes idle working-set pages across active user processes via `K32EmptyWorkingSet`.
/// Returns `(processes_trimmed, reclaimed_mb)`.
#[cfg(target_os = "windows")]
pub fn optimize_ram_working_sets() -> (usize, f64) {
    use windows::Win32::Foundation::CloseHandle;
    use windows::Win32::System::ProcessStatus::{K32EmptyWorkingSet, K32EnumProcesses};
    use windows::Win32::System::Threading::{
        OpenProcess, PROCESS_QUERY_INFORMATION, PROCESS_SET_QUOTA,
    };

    let before = get_memory_metrics().avail_bytes;
    let mut pids = vec![0u32; 4096];
    let mut bytes_returned = 0u32;
    let mut trimmed = 0usize;

    unsafe {
        if K32EnumProcesses(
            pids.as_mut_ptr(),
            (pids.len() * std::mem::size_of::<u32>()) as u32,
            &mut bytes_returned,
        )
        .as_bool()
        {
            let count = bytes_returned as usize / std::mem::size_of::<u32>();
            for &pid in &pids[..count] {
                if pid == 0 {
                    continue;
                }
                if let Ok(handle) =
                    OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_SET_QUOTA, false, pid)
                {
                    if K32EmptyWorkingSet(handle).as_bool() {
                        trimmed += 1;
                    }
                    let _ = CloseHandle(handle);
                }
            }
        }
    }

    let after = get_memory_metrics().avail_bytes;
    let delta_mb = after.saturating_sub(before) as f64 / (1024.0 * 1024.0);
    (trimmed, delta_mb)
}

#[cfg(not(target_os = "windows"))]
pub fn optimize_ram_working_sets() -> (usize, f64) {
    (0, 0.0)
}

#[cfg(target_os = "windows")]
pub fn get_power_metrics() -> PowerMetrics {
    use windows::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS};

    let mut sps = SYSTEM_POWER_STATUS::default();
    unsafe {
        if GetSystemPowerStatus(&mut sps).is_ok() {
            let has_battery = sps.BatteryFlag != 128 && sps.BatteryFlag != 255;
            return PowerMetrics {
                on_ac: sps.ACLineStatus == 1,
                has_battery,
                battery_pct: if sps.BatteryLifePercent <= 100 {
                    sps.BatteryLifePercent
                } else {
                    100
                },
                charging: (sps.BatteryFlag & 8) != 0,
            };
        }
    }
    PowerMetrics {
        on_ac: true,
        has_battery: false,
        battery_pct: 100,
        charging: false,
    }
}

#[cfg(not(target_os = "windows"))]
pub fn get_power_metrics() -> PowerMetrics {
    PowerMetrics {
        on_ac: true,
        has_battery: false,
        battery_pct: 100,
        charging: false,
    }
}

#[cfg(target_os = "windows")]
pub fn get_windows_build_number() -> u32 {
    use windows::core::w;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_LOCAL_MACHINE, KEY_READ,
    };

    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            w!(r"SOFTWARE\Microsoft\Windows NT\CurrentVersion"),
            0,
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return 0;
        }
        let mut buf = [0u8; 128];
        let mut len = buf.len() as u32;
        let ok = RegQueryValueExW(
            hkey,
            w!("CurrentBuildNumber"),
            None,
            None,
            Some(buf.as_mut_ptr()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if ok && len >= 2 {
            let u16s = std::slice::from_raw_parts(buf.as_ptr() as *const u16, (len as usize) / 2);
            let s = String::from_utf16_lossy(u16s);
            return s.trim_end_matches('\0').trim().parse().unwrap_or(0);
        }
    }
    0
}

#[cfg(not(target_os = "windows"))]
pub fn get_windows_build_number() -> u32 {
    0
}

#[cfg(target_os = "windows")]
fn read_cpu_model() -> String {
    use windows::core::w;
    use windows::Win32::System::Registry::{
        RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_LOCAL_MACHINE, KEY_READ,
    };

    unsafe {
        let mut hkey = HKEY::default();
        if RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            w!(r"HARDWARE\DESCRIPTION\System\CentralProcessor\0"),
            0,
            KEY_READ,
            &mut hkey,
        )
        .is_err()
        {
            return "Unknown CPU".into();
        }
        let mut buf = [0u8; 512];
        let mut len = buf.len() as u32;
        let ok = RegQueryValueExW(
            hkey,
            w!("ProcessorNameString"),
            None,
            None,
            Some(buf.as_mut_ptr()),
            Some(&mut len),
        )
        .is_ok();
        let _ = RegCloseKey(hkey);
        if ok && len >= 2 {
            let u16s = std::slice::from_raw_parts(buf.as_ptr() as *const u16, (len as usize) / 2);
            return String::from_utf16_lossy(u16s)
                .trim_end_matches('\0')
                .trim()
                .to_string();
        }
    }
    "Unknown CPU".into()
}

pub fn get_system_summary() -> SystemSummary {
    #[cfg(target_os = "windows")]
    let uptime_secs = unsafe { windows::Win32::System::SystemInformation::GetTickCount64() / 1000 };
    #[cfg(not(target_os = "windows"))]
    let uptime_secs = 0;

    #[cfg(target_os = "windows")]
    let cpu_model = read_cpu_model();
    #[cfg(not(target_os = "windows"))]
    let cpu_model = "Unknown CPU".to_string();

    SystemSummary {
        cpu_model,
        logical_cores: std::thread::available_parallelism()
            .map(|n| n.get())
            .unwrap_or(1),
        os_build: get_windows_build_number(),
        uptime_secs,
        is_admin: crate::is_administrator(),
    }
}

/// Queries physical disks & SMART reliability counters natively via WMI
/// (`root\Microsoft\Windows\Storage` -> `MSFT_PhysicalDisk` + `MSFT_StorageReliabilityCounter`)
/// without invoking PowerShell.
#[cfg(target_os = "windows")]
pub fn query_physical_disks() -> Vec<PhysicalDiskHealth> {
    use std::collections::HashMap;
    use wmi::{COMLibrary, Variant, WMIConnection};

    let Ok(com) = COMLibrary::without_security().or_else(|_| COMLibrary::new()) else {
        return Vec::new();
    };
    let Ok(wmi_con) = WMIConnection::with_namespace_path(r"root\Microsoft\Windows\Storage", com)
    else {
        return Vec::new();
    };

    let Ok(disks): Result<Vec<HashMap<String, Variant>>, _> = wmi_con.raw_query(
        "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size FROM MSFT_PhysicalDisk",
    ) else {
        return Vec::new();
    };

    type ReliabilityTuple = (Option<i32>, Option<u32>, Option<u32>);
    let mut reliability: HashMap<String, ReliabilityTuple> = HashMap::new();
    if let Ok(counters) = wmi_con.raw_query::<HashMap<String, Variant>>(
        "SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter",
    ) {
        for c in counters {
            let id = variant_to_string(c.get("DeviceId"));
            let temp = variant_to_i32(c.get("Temperature"));
            let wear = variant_to_u32(c.get("Wear"));
            let hours = variant_to_u32(c.get("PowerOnHours"));
            if !id.is_empty() {
                reliability.insert(id, (temp, wear, hours));
            }
        }
    }

    let mut out = Vec::new();
    for d in disks {
        let dev_id = variant_to_string(d.get("DeviceId"));
        let model = variant_to_string(d.get("FriendlyName"));
        let media_code = variant_to_u32(d.get("MediaType")).unwrap_or(0);
        let media_type = match media_code {
            3 => "HDD",
            4 => "SSD",
            5 => "SCM",
            _ => "Disk",
        }
        .to_string();
        let bus_code = variant_to_u32(d.get("BusType")).unwrap_or(0);
        let bus_type = match bus_code {
            7 => "USB",
            11 => "SATA",
            17 => "NVMe",
            10 => "SAS",
            _ => "",
        }
        .to_string();
        let health_code = variant_to_u32(d.get("HealthStatus")).unwrap_or(0);
        let health_status = match health_code {
            0 => "Healthy",
            1 => "Warning",
            2 => "Unhealthy",
            _ => "Unknown",
        }
        .to_string();
        let size_bytes = variant_to_u64(d.get("Size")).unwrap_or(0);
        let size_gb = (size_bytes as f64 / (1024.0 * 1024.0 * 1024.0)).round() as u64;
        let (temp_c, wear_pct, power_on_hours) =
            reliability.get(&dev_id).copied().unwrap_or((None, None, None));

        out.push(PhysicalDiskHealth {
            model: if model.is_empty() {
                "Physical Disk".into()
            } else {
                model
            },
            media_type,
            bus_type,
            health_status,
            size_gb,
            temp_c: temp_c.filter(|&t| t > 0),
            wear_pct,
            power_on_hours: power_on_hours.filter(|&h| h > 0),
        });
    }
    out
}

#[cfg(target_os = "windows")]
fn variant_to_string(v: Option<&wmi::Variant>) -> String {
    match v {
        Some(wmi::Variant::String(s)) => s.trim().to_string(),
        Some(wmi::Variant::UI4(n)) => n.to_string(),
        Some(wmi::Variant::UI2(n)) => n.to_string(),
        Some(wmi::Variant::I4(n)) => n.to_string(),
        _ => String::new(),
    }
}

#[cfg(target_os = "windows")]
fn variant_to_u32(v: Option<&wmi::Variant>) -> Option<u32> {
    match v {
        Some(wmi::Variant::UI1(n)) => Some(*n as u32),
        Some(wmi::Variant::UI2(n)) => Some(*n as u32),
        Some(wmi::Variant::UI4(n)) => Some(*n),
        Some(wmi::Variant::I2(n)) if *n >= 0 => Some(*n as u32),
        Some(wmi::Variant::I4(n)) if *n >= 0 => Some(*n as u32),
        Some(wmi::Variant::String(s)) => s.trim().parse().ok(),
        _ => None,
    }
}

#[cfg(target_os = "windows")]
fn variant_to_i32(v: Option<&wmi::Variant>) -> Option<i32> {
    match v {
        Some(wmi::Variant::I2(n)) => Some(*n as i32),
        Some(wmi::Variant::I4(n)) => Some(*n),
        Some(wmi::Variant::UI1(n)) => Some(*n as i32),
        Some(wmi::Variant::UI2(n)) => Some(*n as i32),
        Some(wmi::Variant::UI4(n)) => Some(*n as i32),
        Some(wmi::Variant::String(s)) => s.trim().parse().ok(),
        _ => None,
    }
}

#[cfg(target_os = "windows")]
fn variant_to_u64(v: Option<&wmi::Variant>) -> Option<u64> {
    match v {
        Some(wmi::Variant::UI8(n)) => Some(*n),
        Some(wmi::Variant::UI4(n)) => Some(*n as u64),
        Some(wmi::Variant::I8(n)) if *n >= 0 => Some(*n as u64),
        Some(wmi::Variant::String(s)) => s.trim().parse().ok(),
        _ => None,
    }
}

#[cfg(not(target_os = "windows"))]
pub fn query_physical_disks() -> Vec<PhysicalDiskHealth> {
    Vec::new()
}

pub fn format_uptime(secs: u64) -> String {
    let days = secs / 86400;
    let hours = (secs % 86400) / 3600;
    let mins = (secs % 3600) / 60;
    if days > 0 {
        format!("{days}d {hours}h {mins}m")
    } else if hours > 0 {
        format!("{hours}h {mins}m")
    } else {
        format!("{mins}m")
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn health_score_deducts_correctly() {
        let (score, factors) = compute_health_score(8.5, "C:", 2048.0, 14, 92, &[]);
        // -30 (free <10%) -10 (2GB caches) -15 (startup >12) -15 (RAM >90%) = 30
        assert_eq!(score, 30);
        assert_eq!(factors.len(), 4);
    }
}
