use crate::taxonomy::{CleanupGroup, CleanupTarget};
use regex::Regex;
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::OnceLock;

/// System-critical paths that OmniClean must NEVER empty or delete.
pub const PROTECTED_PATHS: &[&str] = &[
    r"C:\Windows\WinSxS",
    r"C:\Windows\Installer",
    r"C:\Windows\servicing",
    r"C:\Windows\System32\DriverStore",
    r"C:\Windows\System32\config",
    r"C:\Windows\System32\spool\drivers",
    r"C:\ProgramData\Package Cache",
    r"C:\Program Files",
    r"C:\Program Files (x86)",
];

const GPU_CACHE_NAMES: &[&str] = &[
    "DXCache",
    "DxcCache",
    "GLCache",
    "VkCache",
    "VulkanCache",
    "D3DSCache",
    "ShaderCache",
    "GrShaderCache",
    "ComputeCache",
    "PipelineCache",
    "DawnCache",
    "DawnGraphiteCache",
    "DawnWebGPUCache",
    "shadercache",
    "NV_Cache",
    "PPCache",
    "DisplayCache",
];

const VENDOR_TOKENS: &[&str] = &[
    "nvidia",
    "amd",
    "intel",
    "qualcomm",
    "via",
    "mesa",
    "broadcom",
    "imagination",
    "arm",
    "d3d",
    "gpu",
    "graphics",
    "radeon",
    "geforce",
    "arc",
];

const CHROMIUM_SUBS: &[&str] = &[
    "Cache",
    "Code Cache",
    "GPUCache",
    "DawnCache",
    "DawnGraphiteCache",
    "DawnWebGPUCache",
    "GrShaderCache",
    "ShaderCache",
];

const EDITOR_SUBS: &[&str] = &[
    "Cache",
    "Code Cache",
    "GPUCache",
    "CachedData",
    "CachedExtensions",
    "CachedExtensionVSIXs",
    "logs",
    "Crashpad",
    "DawnGraphiteCache",
    "DawnWebGPUCache",
    r"Service Worker\CacheStorage",
];

/// Returns true if `path` is a reparse point (junction or symlink) on Windows.
#[cfg(target_os = "windows")]
pub fn is_reparse_point(path: &Path) -> bool {
    use std::os::windows::fs::MetadataExt;
    const FILE_ATTRIBUTE_REPARSE_POINT: u32 = 0x0400;
    match std::fs::symlink_metadata(path) {
        Ok(meta) => (meta.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT) != 0,
        Err(_) => false,
    }
}

#[cfg(not(target_os = "windows"))]
pub fn is_reparse_point(path: &Path) -> bool {
    std::fs::symlink_metadata(path)
        .map(|m| m.file_type().is_symlink())
        .unwrap_or(false)
}

pub fn normalize_path(path: &Path) -> String {
    let s = path.to_string_lossy().replace('/', "\\");
    s.trim_end_matches('\\').to_lowercase()
}

fn is_same_or_under(path_norm: &str, guard: &str) -> bool {
    let g = guard.replace('/', "\\");
    let g = g.trim_end_matches('\\').to_lowercase();
    if g.is_empty() {
        return false;
    }
    path_norm == g || path_norm.starts_with(&format!("{g}\\"))
}

/// Returns true if `path` is empty or lies inside any protected Windows system location.
pub fn is_protected_path(path: &Path) -> bool {
    let norm = normalize_path(path);
    if norm.is_empty() {
        return true;
    }

    if let Ok(local_app) = std::env::var("LOCALAPPDATA") {
        if !local_app.is_empty() {
            let local_guards = [
                format!(r"{local_app}\Package Cache"),
                format!(r"{local_app}\Docker\wsl"),
                format!(r"{local_app}\Docker\vfs"),
            ];
            for g in &local_guards {
                if is_same_or_under(&norm, g) {
                    return true;
                }
            }
        }
    }

    for guard in PROTECTED_PATHS {
        if is_same_or_under(&norm, guard) {
            return true;
        }
    }
    false
}

fn env_token_re() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"%([A-Za-z_][A-Za-z0-9_]*)%").expect("env regex"))
}

/// Expands `%VAR%` tokens against the process environment.
/// Unknown tokens cause the entire path to collapse to empty string so
/// literal `%FOO%` paths are never touched.
pub fn expand_env_tokens(raw: &str) -> String {
    if raw.is_empty() {
        return String::new();
    }
    let replaced = env_token_re().replace_all(raw, |caps: &regex::Captures| {
        std::env::var(&caps[1]).unwrap_or_default()
    });
    if replaced.contains('%') {
        String::new()
    } else {
        replaced.into_owned()
    }
}

/// Case-insensitive wildcard match supporting `*` and `?`.
pub fn wildcard_match(name: &str, pattern: &str) -> bool {
    if pattern == "*" {
        return true;
    }
    if !pattern.contains('*') && !pattern.contains('?') {
        return name.eq_ignore_ascii_case(pattern);
    }

    let n_chars: Vec<char> = name.to_lowercase().chars().collect();
    let p_chars: Vec<char> = pattern.to_lowercase().chars().collect();
    let (mut n, mut m) = (0usize, 0usize);
    let mut star: Option<usize> = None;
    let mut match_idx = 0usize;

    while n < n_chars.len() {
        if m < p_chars.len() && (p_chars[m] == '?' || p_chars[m] == n_chars[n]) {
            n += 1;
            m += 1;
        } else if m < p_chars.len() && p_chars[m] == '*' {
            star = Some(m);
            m += 1;
            match_idx = n;
        } else if let Some(s) = star {
            m = s + 1;
            match_idx += 1;
            n = match_idx;
        } else {
            return false;
        }
    }
    while m < p_chars.len() && p_chars[m] == '*' {
        m += 1;
    }
    m == p_chars.len()
}

fn child_dirs(dir: &Path) -> Vec<PathBuf> {
    let Ok(rd) = std::fs::read_dir(dir) else {
        return Vec::new();
    };
    let mut out = Vec::new();
    for entry in rd.flatten() {
        let p = entry.path();
        if p.is_dir() && !is_reparse_point(&p) {
            out.push(p);
        }
    }
    out
}

fn resolve_pattern(base: &Path, segments: &[&str], dirs_only: bool) -> Vec<PathBuf> {
    let mut results = Vec::new();
    if segments.is_empty() || !base.is_dir() {
        return results;
    }

    let mut stack = vec![(base.to_path_buf(), 0usize)];
    let mut seen = HashSet::new();

    while let Some((dir, idx)) = stack.pop() {
        let seg = segments[idx];
        if seg == "**" {
            if idx + 1 < segments.len() {
                stack.push((dir.clone(), idx + 1));
            }
            for child in child_dirs(&dir) {
                stack.push((child, idx));
            }
            continue;
        }

        let is_last = idx + 1 == segments.len();
        let Ok(rd) = std::fs::read_dir(&dir) else {
            continue;
        };
        for entry in rd.flatten() {
            let p = entry.path();
            if is_reparse_point(&p) {
                continue;
            }
            let Some(name) = p.file_name().and_then(|s| s.to_str()) else {
                continue;
            };
            if !wildcard_match(name, seg) {
                continue;
            }
            if is_last {
                if dirs_only && !p.is_dir() {
                    continue;
                }
                let norm = normalize_path(&p);
                if seen.insert(norm) {
                    results.push(p);
                }
            } else if p.is_dir() {
                stack.push((p, idx + 1));
            }
        }
    }
    results
}

fn resolve_absolute_pattern(pattern: &str) -> Vec<PathBuf> {
    let segments: Vec<&str> = pattern
        .split(['\\', '/'])
        .filter(|s| !s.is_empty())
        .collect();
    if segments.is_empty() {
        return Vec::new();
    }

    let mut idx = 0;
    while idx < segments.len() && !segments[idx].contains('*') && !segments[idx].contains('?') {
        idx += 1;
    }

    let mut base_str = segments[..idx].join("\\");
    if idx == 1 && base_str.len() == 2 && base_str.ends_with(':') {
        base_str.push('\\');
    }
    let base = PathBuf::from(&base_str);

    if idx >= segments.len() {
        return if base.exists() { vec![base] } else { Vec::new() };
    }
    resolve_pattern(&base, &segments[idx..], false)
}

fn get_dirs_by_name(root: &Path, names: &[&str], max_depth: usize) -> Vec<PathBuf> {
    let mut found = Vec::new();
    if !root.is_dir() {
        return found;
    }
    let name_set: HashSet<String> = names.iter().map(|n| n.to_lowercase()).collect();
    let mut seen = HashSet::new();
    let mut stack = vec![(root.to_path_buf(), 0usize)];

    while let Some((dir, depth)) = stack.pop() {
        for child in child_dirs(&dir) {
            if let Some(fname) = child.file_name().and_then(|s| s.to_str()) {
                if name_set.contains(&fname.to_lowercase()) {
                    let norm = normalize_path(&child);
                    if seen.insert(norm) {
                        found.push(child.clone());
                    }
                }
            }
            if depth + 1 < max_depth {
                stack.push((child, depth + 1));
            }
        }
    }
    found
}

/// Parses leading dotted numeric version tuple `(major, minor, patch, build)`.
pub fn parse_numeric_version(name: &str) -> Option<[u64; 4]> {
    static RE: OnceLock<Regex> = OnceLock::new();
    let re = RE.get_or_init(|| Regex::new(r"^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:\.(\d+))?").unwrap());
    let caps = re.captures(name)?;
    let p0 = caps.get(1)?.as_str().parse().ok()?;
    let p1 = caps.get(2).and_then(|m| m.as_str().parse().ok()).unwrap_or(0);
    let p2 = caps.get(3).and_then(|m| m.as_str().parse().ok()).unwrap_or(0);
    let p3 = caps.get(4).and_then(|m| m.as_str().parse().ok()).unwrap_or(0);
    Some([p0, p1, p2, p3])
}

/// Finds outdated versioned subdirectories under `root`, always preserving the newest version.
pub fn find_old_version_dirs(root: &Path) -> Vec<PathBuf> {
    if !root.is_dir() {
        return Vec::new();
    }
    static VER_RE: OnceLock<Regex> = OnceLock::new();
    let ver_re = VER_RE.get_or_init(|| Regex::new(r"^\d+(\.\d+)+").unwrap());

    let mut versioned: Vec<(PathBuf, [u64; 4], bool)> = Vec::new();
    for dir in child_dirs(root) {
        let Some(name) = dir.file_name().and_then(|s| s.to_str()) else {
            continue;
        };
        if !ver_re.is_match(name) {
            continue;
        }
        if let Some(ver) = parse_numeric_version(name) {
            let exact = name.chars().all(|c| c.is_ascii_digit() || c == '.');
            versioned.push((dir, ver, exact));
        }
    }

    if versioned.len() <= 1 {
        return Vec::new();
    }

    versioned.sort_by(|a, b| {
        a.1.cmp(&b.1)
            .then_with(|| a.2.cmp(&b.2))
            .then_with(|| a.0.cmp(&b.0))
    });

    // Keep the last (highest) entry; return all older entries.
    versioned.pop();
    versioned.into_iter().map(|(p, _, _)| p).collect()
}

fn resolve_static_paths(target: &CleanupTarget) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for raw in &target.paths {
        let expanded = expand_env_tokens(raw);
        if expanded.is_empty() || is_protected_path(Path::new(&expanded)) {
            continue;
        }
        out.extend(resolve_absolute_pattern(&expanded));
    }
    out
}

fn resolve_glob_paths(target: &CleanupTarget) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for root in target.glob_roots() {
        let base_str = expand_env_tokens(&root.base);
        if base_str.is_empty() || is_protected_path(Path::new(&base_str)) {
            continue;
        }
        let base = PathBuf::from(&base_str);
        for pattern in &root.patterns {
            let segs: Vec<&str> = pattern
                .split(['\\', '/'])
                .filter(|s| !s.is_empty())
                .collect();
            out.extend(resolve_pattern(&base, &segs, true));
        }
    }
    out
}

fn resolve_editor_paths(target: &CleanupTarget) -> Vec<PathBuf> {
    let mut out = Vec::new();
    let bases = [
        std::env::var("APPDATA").unwrap_or_default(),
        std::env::var("LOCALAPPDATA").unwrap_or_default(),
    ];
    for app in &target.apps {
        for base in &bases {
            if base.is_empty() {
                continue;
            }
            let root = PathBuf::from(base).join(app);
            if !root.is_dir() {
                continue;
            }
            for sub in EDITOR_SUBS {
                let p = root.join(sub);
                if p.exists() {
                    out.push(p);
                }
            }
        }
    }
    out
}

fn resolve_old_app_versions(target: &CleanupTarget) -> Vec<PathBuf> {
    let mut out = Vec::new();
    for raw in target.raw_roots() {
        let expanded = expand_env_tokens(raw);
        if expanded.is_empty() {
            continue;
        }
        out.extend(find_old_version_dirs(Path::new(&expanded)));
    }
    out
}

fn resolve_browser_caches() -> Vec<PathBuf> {
    let mut out = Vec::new();
    let local_app = std::env::var("LOCALAPPDATA").unwrap_or_default();
    let app_data = std::env::var("APPDATA").unwrap_or_default();

    let mut roots = Vec::new();
    for base in [&local_app, &app_data] {
        if !base.is_empty() {
            roots.extend(get_dirs_by_name(Path::new(base), &["User Data"], 3));
        }
    }
    if !local_app.is_empty() {
        let opera = PathBuf::from(&local_app).join("Opera Software");
        if opera.is_dir() {
            roots.extend(child_dirs(&opera));
        }
    }

    let mut seen_roots = HashSet::new();
    for root in roots {
        if !seen_roots.insert(normalize_path(&root)) {
            continue;
        }
        let mut profiles = Vec::new();
        for dir in child_dirs(&root) {
            let name = dir
                .file_name()
                .and_then(|s| s.to_str())
                .unwrap_or_default();
            let lower = name.to_lowercase();
            if name == "Default"
                || lower.starts_with("profile ")
                || lower.starts_with("guest")
                || lower.starts_with("system profile")
            {
                profiles.push(dir);
            }
        }
        let scan_dirs = if profiles.is_empty() {
            vec![root]
        } else {
            profiles
        };
        for pdir in scan_dirs {
            for sub in CHROMIUM_SUBS {
                let p = pdir.join(sub);
                if p.exists() {
                    out.push(p);
                }
            }
        }
    }

    for base in [&local_app, &app_data] {
        if base.is_empty() {
            continue;
        }
        for prof_root in get_dirs_by_name(Path::new(base), &["Profiles"], 4) {
            let norm = normalize_path(&prof_root);
            if !norm.ends_with(r"\mozilla\firefox\profiles")
                && !norm.ends_with(r"\seamonkey\profiles")
            {
                continue;
            }
            for profile in child_dirs(&prof_root) {
                for sub in ["cache2", "startupCache", "jumpListCache", "OfflineCache"] {
                    let p = profile.join(sub);
                    if p.exists() {
                        out.push(p);
                    }
                }
            }
        }
    }
    out
}

fn resolve_gpu_caches() -> Vec<PathBuf> {
    let mut out = Vec::new();
    let local_app = std::env::var("LOCALAPPDATA").unwrap_or_default();
    let prog_data = std::env::var("ProgramData").unwrap_or_default();

    for base in [&local_app, &prog_data] {
        if base.is_empty() {
            continue;
        }
        out.extend(get_dirs_by_name(Path::new(base), GPU_CACHE_NAMES, 3));
        for vendor in child_dirs(Path::new(base)) {
            let vname = vendor
                .file_name()
                .and_then(|s| s.to_str())
                .unwrap_or_default()
                .to_lowercase();
            if !VENDOR_TOKENS.iter().any(|t| vname.contains(t)) {
                continue;
            }
            for child in child_dirs(&vendor) {
                let cname = child
                    .file_name()
                    .and_then(|s| s.to_str())
                    .unwrap_or_default();
                let is_known = GPU_CACHE_NAMES
                    .iter()
                    .any(|g| g.eq_ignore_ascii_case(cname));
                let is_payload = matches!(
                    cname,
                    "Downloader"
                        | "ota-artifacts"
                        | "Download"
                        | "PPCache"
                        | "CN"
                        | "DisplayCache"
                        | "Caches"
                );
                if is_known || is_payload {
                    out.push(child);
                }
            }
        }
    }
    out
}

pub fn get_temp_roots() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    if let Ok(temp) = std::env::var("TEMP") {
        let p = PathBuf::from(temp);
        if p.is_dir() {
            roots.push(p);
        }
    }
    if let Ok(win) = std::env::var("WINDIR") {
        let p = PathBuf::from(win).join("Temp");
        if p.is_dir() {
            roots.push(p);
        }
    }
    if let Ok(local) = std::env::var("LOCALAPPDATA") {
        let p = PathBuf::from(local).join("Temp");
        if p.is_dir() && !roots.iter().any(|r| normalize_path(r) == normalize_path(&p)) {
            roots.push(p);
        }
    }
    roots
}

pub fn is_icon_cache_file(name: &str) -> bool {
    static RE: OnceLock<Regex> = OnceLock::new();
    let re = RE.get_or_init(|| {
        Regex::new(r"(?i)^(thumbcache|iconcache).*\.db(-wal|-shm|-journal)?$").unwrap()
    });
    re.is_match(name)
}

pub fn get_icon_cache_files(folder: &Path) -> Vec<PathBuf> {
    let mut files = Vec::new();
    if folder.is_file() {
        if let Some(name) = folder.file_name().and_then(|s| s.to_str()) {
            if is_icon_cache_file(name) {
                files.push(folder.to_path_buf());
            }
        }
        return files;
    }
    if let Ok(rd) = std::fs::read_dir(folder) {
        for entry in rd.flatten() {
            let p = entry.path();
            if p.is_file() {
                if let Some(name) = p.file_name().and_then(|s| s.to_str()) {
                    if is_icon_cache_file(name) {
                        files.push(p);
                    }
                }
            }
        }
    }
    files
}

/// Resolution map produced by the 5-phase exclusive path claimer.
pub struct ResolvedTaxonomy {
    pub paths_by_id: HashMap<String, Vec<PathBuf>>,
}

impl ResolvedTaxonomy {
    pub fn resolve(groups: &[CleanupGroup], drive_letter: &str) -> Self {
        let targets: Vec<&CleanupTarget> = groups.iter().flat_map(|g| g.targets.iter()).collect();
        let mut claimed: HashSet<String> = HashSet::new();
        let mut map: HashMap<String, Vec<PathBuf>> = HashMap::new();

        let accept = |candidates: Vec<PathBuf>, claimed: &mut HashSet<String>| -> Vec<PathBuf> {
            let mut accepted = Vec::new();
            for c in candidates {
                if !c.exists() || is_protected_path(&c) {
                    continue;
                }
                let norm = normalize_path(&c);
                if norm.is_empty() {
                    continue;
                }
                let overlaps = claimed.iter().any(|ex| {
                    ex == &norm
                        || norm.starts_with(&format!("{ex}\\"))
                        || ex.starts_with(&format!("{norm}\\"))
                });
                if overlaps {
                    continue;
                }
                claimed.insert(norm);
                accepted.push(c);
            }
            accepted
        };

        // Phase 1: explicit paths
        for t in &targets {
            if t.kind == "paths" {
                map.insert(t.id.clone(), accept(resolve_static_paths(t), &mut claimed));
            }
        }
        // Phase 2: specific app families
        for t in &targets {
            if t.kind == "editor_cache" {
                map.insert(t.id.clone(), accept(resolve_editor_paths(t), &mut claimed));
            } else if t.kind == "old_app_versions" {
                map.insert(
                    t.id.clone(),
                    accept(resolve_old_app_versions(t), &mut claimed),
                );
            }
        }
        // Phase 3: browsers
        for t in &targets {
            if t.kind == "browser_cache" {
                map.insert(t.id.clone(), accept(resolve_browser_caches(), &mut claimed));
            }
        }
        // Phase 4: graphics caches
        for t in &targets {
            if t.kind == "gpu_cache" {
                map.insert(t.id.clone(), accept(resolve_gpu_caches(), &mut claimed));
            }
        }
        // Phase 5: broad pattern-based discovery
        for t in &targets {
            if t.kind == "glob" {
                map.insert(t.id.clone(), accept(resolve_glob_paths(t), &mut claimed));
            }
        }
        // Remaining special targets
        let drive_clean = drive_letter.trim_end_matches(':');
        for t in &targets {
            if map.contains_key(&t.id) {
                continue;
            }
            if t.kind == "recycle" {
                map.insert(
                    t.id.clone(),
                    vec![PathBuf::from(format!(r"{drive_clean}:\$Recycle.Bin"))],
                );
            } else if t.kind == "empty_dirs" {
                map.insert(t.id.clone(), get_temp_roots());
            } else {
                map.insert(t.id.clone(), Vec::new());
            }
        }

        Self { paths_by_id: map }
    }

    pub fn get(&self, id: &str) -> &[PathBuf] {
        self.paths_by_id
            .get(id)
            .map(|v| v.as_slice())
            .unwrap_or(&[])
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn protected_paths_are_blocked() {
        assert!(is_protected_path(Path::new(r"C:\Windows\WinSxS")));
        assert!(is_protected_path(Path::new(r"C:\Windows\WinSxS\Temp")));
        assert!(is_protected_path(Path::new(r"C:\Program Files\Foo")));
        assert!(!is_protected_path(Path::new(r"C:\Windows\Temp")));
    }

    #[test]
    fn wildcard_matching_works() {
        assert!(wildcard_match("Cache_Data", "Cache*"));
        assert!(wildcard_match("thumbcache_256.db", "thumbcache_*.db"));
        assert!(!wildcard_match("cookies.sqlite", "*cache*"));
    }

    #[test]
    fn version_comparison_keeps_newest_numeric_build() {
        let dir = tempfile::tempdir().unwrap();
        std::fs::create_dir(dir.path().join("2.9.1")).unwrap();
        std::fs::create_dir(dir.path().join("2.10.0")).unwrap();
        std::fs::create_dir(dir.path().join("2.10.0-beta")).unwrap();
        let old = find_old_version_dirs(dir.path());
        assert_eq!(old.len(), 2);
        assert!(!old.iter().any(|p| p.ends_with("2.10.0")));
    }
}
