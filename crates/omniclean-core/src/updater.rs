use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::PathBuf;

pub const RELEASES_API_URL: &str =
    "https://api.github.com/repos/junaedkhandakar/OmniClean/releases/latest";

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct UpdateInfo {
    pub current_version: String,
    pub latest_version: String,
    pub update_available: bool,
    pub release_name: String,
    pub release_notes: String,
    pub html_url: String,
    pub exe_download_url: Option<String>,
    pub setup_download_url: Option<String>,
    pub checksums_url: Option<String>,
}

#[derive(Debug, Deserialize)]
struct GhAsset {
    name: String,
    browser_download_url: String,
}

#[derive(Debug, Deserialize)]
struct GhRelease {
    tag_name: String,
    #[serde(default)]
    name: String,
    #[serde(default)]
    body: String,
    #[serde(default)]
    html_url: String,
    #[serde(default)]
    assets: Vec<GhAsset>,
}

/// Parses a semver tag like `"v3.1.0"` or `"3.2.1"` into `(major, minor, patch)`.
pub fn parse_semver(tag: &str) -> Option<(u64, u64, u64)> {
    let clean = tag.trim().trim_start_matches(['v', 'V']);
    let core = clean.split(['-', '+']).next()?;
    let mut parts = core.split('.');
    let major = parts.next()?.parse().ok()?;
    let minor = parts.next().unwrap_or("0").parse().ok()?;
    let patch = parts.next().unwrap_or("0").parse().ok()?;
    Some((major, minor, patch))
}

pub fn is_newer_version(current: &str, latest: &str) -> bool {
    match (parse_semver(current), parse_semver(latest)) {
        (Some(c), Some(l)) => l > c,
        _ => false,
    }
}

/// Deletes any leftover `OmniClean.exe.old` from a previous in-place self-update.
pub fn cleanup_old_update_binary() {
    if let Ok(exe) = std::env::current_exe() {
        let mut old = exe.as_os_str().to_os_string();
        old.push(".old");
        let old_path = PathBuf::from(old);
        if old_path.exists() {
            let _ = std::fs::remove_file(old_path);
        }
    }
}

/// Performs an HTTPS GET request natively via Windows `WinHttp` (zero OpenSSL/extra crates,
/// respects Windows system proxy and TLS certificates, follows redirects automatically).
#[cfg(target_os = "windows")]
pub fn winhttp_get_bytes(url: &str) -> Result<Vec<u8>, String> {
    use windows::core::{PCWSTR, PWSTR};
    use windows::Win32::Networking::WinHttp::{
        WinHttpCloseHandle, WinHttpConnect, WinHttpCrackUrl, WinHttpOpen, WinHttpOpenRequest,
        WinHttpQueryDataAvailable, WinHttpQueryHeaders, WinHttpReadData, WinHttpReceiveResponse,
        WinHttpSendRequest, WinHttpSetOption, WinHttpSetTimeouts, URL_COMPONENTS,
        WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, WINHTTP_FLAG_SECURE,
        WINHTTP_OPTION_REDIRECT_POLICY, WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS,
        WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_QUERY_STATUS_CODE,
    };

    let to_wide = |s: &str| -> Vec<u16> { s.encode_utf16().chain(std::iter::once(0)).collect() };
    let url_w = to_wide(url);

    let mut host_buf = [0u16; 256];
    let mut path_buf = [0u16; 2048];
    let mut comps = URL_COMPONENTS {
        dwStructSize: std::mem::size_of::<URL_COMPONENTS>() as u32,
        lpszHostName: PWSTR(host_buf.as_mut_ptr()),
        dwHostNameLength: host_buf.len() as u32,
        lpszUrlPath: PWSTR(path_buf.as_mut_ptr()),
        dwUrlPathLength: path_buf.len() as u32,
        ..Default::default()
    };

    unsafe {
        WinHttpCrackUrl(&url_w[..url_w.len() - 1], 0, &mut comps)
            .map_err(|e| format!("Invalid URL '{url}': {e}"))?;

        let host = String::from_utf16_lossy(&host_buf[..comps.dwHostNameLength as usize]);
        let path = String::from_utf16_lossy(&path_buf[..comps.dwUrlPathLength as usize]);
        let host_w = to_wide(&host);
        let path_w = to_wide(if path.is_empty() { "/" } else { &path });
        let ua_w = to_wide(&format!("OmniClean/{}", crate::APP_VERSION));
        let get_w = to_wide("GET");

        let h_session = WinHttpOpen(
            PCWSTR(ua_w.as_ptr()),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            PCWSTR::null(),
            PCWSTR::null(),
            0,
        );
        if h_session.is_null() {
            return Err("WinHttpOpen failed".into());
        }

        // 8s resolve/connect, 30s send/receive
        let _ = WinHttpSetTimeouts(h_session, 8_000, 8_000, 30_000, 30_000);
        let redir_policy = WINHTTP_OPTION_REDIRECT_POLICY_ALWAYS;
        let _ = WinHttpSetOption(
            Some(h_session),
            WINHTTP_OPTION_REDIRECT_POLICY,
            Some(&redir_policy.to_ne_bytes()),
        );

        let h_connect = WinHttpConnect(h_session, PCWSTR(host_w.as_ptr()), comps.nPort, 0);
        if h_connect.is_null() {
            let _ = WinHttpCloseHandle(h_session);
            return Err(format!("WinHttpConnect failed for {host}"));
        }

        let flags = if comps.nPort == 443 {
            WINHTTP_FLAG_SECURE
        } else {
            windows::Win32::Networking::WinHttp::WINHTTP_OPEN_REQUEST_FLAGS(0)
        };
        let h_req = WinHttpOpenRequest(
            h_connect,
            PCWSTR(get_w.as_ptr()),
            PCWSTR(path_w.as_ptr()),
            PCWSTR::null(),
            PCWSTR::null(),
            std::ptr::null(),
            flags,
        );
        if h_req.is_null() {
            let _ = WinHttpCloseHandle(h_connect);
            let _ = WinHttpCloseHandle(h_session);
            return Err("WinHttpOpenRequest failed".into());
        }

        let headers_w = to_wide("Accept: application/vnd.github+json\r\n");
        let send_res = WinHttpSendRequest(
            h_req,
            Some(&headers_w[..headers_w.len() - 1]),
            None,
            0,
            0,
            0,
        );
        if send_res.is_err() {
            let _ = WinHttpCloseHandle(h_req);
            let _ = WinHttpCloseHandle(h_connect);
            let _ = WinHttpCloseHandle(h_session);
            return Err("Failed to send HTTPS request (offline or blocked)".into());
        }

        if WinHttpReceiveResponse(h_req, std::ptr::null_mut()).is_err() {
            let _ = WinHttpCloseHandle(h_req);
            let _ = WinHttpCloseHandle(h_connect);
            let _ = WinHttpCloseHandle(h_session);
            return Err("Failed to receive HTTPS response".into());
        }

        let mut status_code = 0u32;
        let mut status_len = std::mem::size_of::<u32>() as u32;
        let _ = WinHttpQueryHeaders(
            h_req,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            PCWSTR::null(),
            Some(&mut status_code as *mut u32 as *mut _),
            &mut status_len,
            std::ptr::null_mut(),
        );
        if !(200..300).contains(&status_code) {
            let _ = WinHttpCloseHandle(h_req);
            let _ = WinHttpCloseHandle(h_connect);
            let _ = WinHttpCloseHandle(h_session);
            return Err(format!("HTTP {status_code} from {url}"));
        }

        let mut data = Vec::new();
        loop {
            let mut avail = 0u32;
            if WinHttpQueryDataAvailable(h_req, &mut avail).is_err() || avail == 0 {
                break;
            }
            let mut chunk = vec![0u8; avail as usize];
            let mut read = 0u32;
            if WinHttpReadData(
                h_req,
                chunk.as_mut_ptr() as *mut _,
                avail,
                &mut read,
            )
            .is_err()
                || read == 0
            {
                break;
            }
            chunk.truncate(read as usize);
            data.extend_from_slice(&chunk);
        }

        let _ = WinHttpCloseHandle(h_req);
        let _ = WinHttpCloseHandle(h_connect);
        let _ = WinHttpCloseHandle(h_session);
        Ok(data)
    }
}

#[cfg(not(target_os = "windows"))]
pub fn winhttp_get_bytes(_url: &str) -> Result<Vec<u8>, String> {
    Err("WinHttp is only supported on Windows".into())
}

/// Checks GitHub Releases for a newer OmniClean version.
pub fn check_for_updates() -> Result<UpdateInfo, String> {
    let bytes = winhttp_get_bytes(RELEASES_API_URL)?;
    let release: GhRelease =
        serde_json::from_slice(&bytes).map_err(|e| format!("Invalid GitHub release JSON: {e}"))?;

    let latest_clean = release
        .tag_name
        .trim()
        .trim_start_matches(['v', 'V'])
        .to_string();
    let update_available = is_newer_version(crate::APP_VERSION, &latest_clean);

    let exe_download_url = release
        .assets
        .iter()
        .find(|a| a.name.eq_ignore_ascii_case("OmniClean.exe"))
        .map(|a| a.browser_download_url.clone());

    let setup_download_url = release
        .assets
        .iter()
        .find(|a| {
            let lower = a.name.to_lowercase();
            lower.starts_with("omniclean-setup") && lower.ends_with(".exe")
        })
        .map(|a| a.browser_download_url.clone());

    let checksums_url = release
        .assets
        .iter()
        .find(|a| a.name.eq_ignore_ascii_case("SHA256SUMS.txt"))
        .map(|a| a.browser_download_url.clone());

    Ok(UpdateInfo {
        current_version: crate::APP_VERSION.to_string(),
        latest_version: latest_clean,
        update_available,
        release_name: if release.name.is_empty() {
            release.tag_name
        } else {
            release.name
        },
        release_notes: release.body.chars().take(1200).collect(),
        html_url: release.html_url,
        exe_download_url,
        setup_download_url,
        checksums_url,
    })
}

fn parse_expected_sha256(sums_text: &str, filename: &str) -> Option<String> {
    let target = filename.to_lowercase();
    for line in sums_text.lines() {
        let mut parts = line.split_whitespace();
        let hash = parts.next()?;
        let name = parts.next()?.trim_start_matches('*').to_lowercase();
        if name == target && hash.len() == 64 {
            return Some(hash.to_lowercase());
        }
    }
    None
}

/// Downloads the latest `OmniClean.exe`, verifies its SHA-256 against `SHA256SUMS.txt`
/// (when published), swaps the running executable in-place, and launches the new version.
pub fn download_and_install_update(info: &UpdateInfo) -> Result<String, String> {
    let url = info
        .exe_download_url
        .as_deref()
        .ok_or_else(|| "Release does not contain OmniClean.exe asset".to_string())?;

    let new_bytes = winhttp_get_bytes(url)?;
    if new_bytes.len() < 100_000 {
        return Err("Downloaded file is unexpectedly small; aborting update.".into());
    }

    // Verify SHA-256 checksum if SHA256SUMS.txt is published in the release
    if let Some(sums_url) = info.checksums_url.as_deref() {
        if let Ok(sums_bytes) = winhttp_get_bytes(sums_url) {
            let sums_txt = String::from_utf8_lossy(&sums_bytes);
            if let Some(expected) = parse_expected_sha256(&sums_txt, "OmniClean.exe") {
                let actual = hex::encode(Sha256::digest(&new_bytes));
                if actual != expected {
                    return Err(format!(
                        "SHA-256 verification failed (expected {expected}, got {actual})"
                    ));
                }
            }
        }
    }

    let current_exe =
        std::env::current_exe().map_err(|e| format!("Cannot resolve current executable: {e}"))?;
    let mut new_os = current_exe.as_os_str().to_os_string();
    new_os.push(".new");
    let new_path = PathBuf::from(new_os);

    let mut old_os = current_exe.as_os_str().to_os_string();
    old_os.push(".old");
    let old_path = PathBuf::from(old_os);

    std::fs::write(&new_path, &new_bytes)
        .map_err(|e| format!("Failed to write update file (check folder permissions): {e}"))?;

    let _ = std::fs::remove_file(&old_path);
    if let Err(e) = std::fs::rename(&current_exe, &old_path) {
        let _ = std::fs::remove_file(&new_path);
        return Err(format!("Failed to stage current binary: {e}"));
    }

    if let Err(e) = std::fs::rename(&new_path, &current_exe) {
        let _ = std::fs::rename(&old_path, &current_exe);
        return Err(format!("Failed to activate updated binary: {e}"));
    }

    let _ = std::process::Command::new(&current_exe).spawn();
    Ok(format!("Updated to v{} — restarting OmniClean...", info.latest_version))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn semver_comparison_detects_newer_versions() {
        assert!(is_newer_version("3.1.0", "3.1.1"));
        assert!(is_newer_version("3.1.0", "v3.2.0"));
        assert!(is_newer_version("3.1.0", "4.0.0"));
        assert!(!is_newer_version("3.1.0", "v3.1.0"));
        assert!(!is_newer_version("3.1.0", "3.0.2"));
    }

    #[test]
    fn parses_sha256sums_correctly() {
        let hash = "a".repeat(64);
        let sums = format!("{hash} *OmniClean.exe\r\n");
        assert_eq!(parse_expected_sha256(&sums, "OmniClean.exe"), Some(hash));
    }
}
