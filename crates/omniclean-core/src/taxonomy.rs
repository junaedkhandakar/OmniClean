use serde::{Deserialize, Serialize};
use std::collections::HashSet;
use std::path::PathBuf;

pub const EMBEDDED_TARGETS_JSON: &str = include_str!("../../../targets.json");

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CleanupRoot {
    pub base: String,
    #[serde(default)]
    pub patterns: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(untagged)]
pub enum RootEntry {
    Glob(CleanupRoot),
    Raw(String),
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CleanupTarget {
    pub id: String,
    pub name: String,
    #[serde(default)]
    pub desc: String,
    pub kind: String,
    #[serde(default)]
    pub paths: Vec<String>,
    #[serde(default)]
    pub cleanup: String,
    #[serde(default)]
    pub tier: String,
    #[serde(default)]
    pub roots: Vec<RootEntry>,
    #[serde(default)]
    pub apps: Vec<String>,
    #[serde(default)]
    pub requires_admin: bool,
    #[serde(default)]
    pub opt_in: bool,
    #[serde(skip_deserializing, default)]
    pub group: String,
    #[serde(skip_deserializing, default)]
    pub group_id: String,
}

impl CleanupTarget {
    pub fn cleanup_mode(&self) -> &str {
        if self.cleanup.is_empty() {
            "contents"
        } else {
            &self.cleanup
        }
    }

    pub fn effective_tier(&self) -> &str {
        if !self.tier.is_empty() {
            &self.tier
        } else if self.opt_in {
            "C"
        } else {
            "B"
        }
    }

    pub fn glob_roots(&self) -> Vec<&CleanupRoot> {
        self.roots
            .iter()
            .filter_map(|r| match r {
                RootEntry::Glob(g) => Some(g),
                RootEntry::Raw(_) => None,
            })
            .collect()
    }

    pub fn raw_roots(&self) -> Vec<&str> {
        self.roots
            .iter()
            .filter_map(|r| match r {
                RootEntry::Raw(s) => Some(s.as_str()),
                RootEntry::Glob(_) => None,
            })
            .collect()
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct CleanupGroup {
    pub id: String,
    pub name: String,
    #[serde(default)]
    pub icon: String,
    #[serde(default)]
    pub targets: Vec<CleanupTarget>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct TaxonomyFile {
    #[serde(default)]
    pub version: u32,
    #[serde(default)]
    pub groups: Vec<CleanupGroup>,
}

/// Loads `targets.json` from beside the executable first (allowing runtime updates),
/// falling back to the compile-time embedded copy.
pub fn load_taxonomy() -> Result<Vec<CleanupGroup>, String> {
    if let Ok(exe) = std::env::current_exe() {
        if let Some(dir) = exe.parent() {
            let candidates = [
                dir.join("targets.json"),
                dir.join("..").join("..").join("targets.json"),
            ];
            for path in candidates {
                if path.is_file() {
                    if let Ok(raw) = std::fs::read_to_string(&path) {
                        if let Ok(groups) = parse_taxonomy(&raw) {
                            if !groups.is_empty() {
                                return Ok(groups);
                            }
                        }
                    }
                }
            }
        }
    }
    parse_taxonomy(EMBEDDED_TARGETS_JSON)
}

pub fn parse_taxonomy(json: &str) -> Result<Vec<CleanupGroup>, String> {
    let mut parsed: TaxonomyFile =
        serde_json::from_str(json).map_err(|e| format!("Invalid targets.json: {e}"))?;
    for group in &mut parsed.groups {
        let gname = group.name.clone();
        let gid = group.id.clone();
        for target in &mut group.targets {
            target.group = gname.clone();
            target.group_id = gid.clone();
            if target.tier.is_empty() {
                target.tier = if target.opt_in {
                    "C".to_string()
                } else {
                    "B".to_string()
                };
            }
        }
    }
    Ok(parsed.groups)
}

pub fn all_targets(groups: &[CleanupGroup]) -> Vec<&CleanupTarget> {
    groups.iter().flat_map(|g| g.targets.iter()).collect()
}

pub fn all_target_ids(groups: &[CleanupGroup]) -> Vec<String> {
    all_targets(groups).into_iter().map(|t| t.id.clone()).collect()
}

pub fn find_target<'a>(groups: &'a [CleanupGroup], id: &str) -> Option<&'a CleanupTarget> {
    groups
        .iter()
        .flat_map(|g| g.targets.iter())
        .find(|t| t.id.eq_ignore_ascii_case(id))
}

/// Validates taxonomy structure, unique IDs, valid kinds/tiers, and ensures no
/// static path points at a protected system location.
pub fn validate_taxonomy(groups: &[CleanupGroup]) -> Result<String, String> {
    if groups.is_empty() {
        return Err("Taxonomy has no groups".to_string());
    }
    let valid_kinds: HashSet<&str> = [
        "paths",
        "glob",
        "recycle",
        "empty_dirs",
        "browser_cache",
        "gpu_cache",
        "old_app_versions",
        "editor_cache",
    ]
    .into_iter()
    .collect();
    let valid_tiers: HashSet<&str> = ["A", "B", "C"].into_iter().collect();

    let mut seen_ids = HashSet::new();
    let mut count = 0usize;

    for g in groups {
        if g.id.is_empty() || g.name.is_empty() {
            return Err("Group missing id or name".to_string());
        }
        for t in &g.targets {
            if t.id.is_empty() || t.name.is_empty() {
                return Err(format!("Target in group '{}' missing id or name", g.id));
            }
            if !seen_ids.insert(t.id.clone()) {
                return Err(format!("Duplicate target id '{}'", t.id));
            }
            if !valid_kinds.contains(t.kind.as_str()) {
                return Err(format!("Target '{}' has unknown kind '{}'", t.id, t.kind));
            }
            if !valid_tiers.contains(t.effective_tier()) {
                return Err(format!("Target '{}' has invalid tier '{}'", t.id, t.tier));
            }
            for raw in &t.paths {
                let expanded = crate::resolvers::expand_env_tokens(raw);
                if !expanded.is_empty() && crate::resolvers::is_protected_path(&PathBuf::from(&expanded)) {
                    return Err(format!(
                        "Target '{}' points at protected path '{}'",
                        t.id, expanded
                    ));
                }
            }
            count += 1;
        }
    }

    Ok(format!(
        "OK: {} groups, {} targets validated.",
        groups.len(),
        count
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn embedded_taxonomy_is_valid() {
        let groups = parse_taxonomy(EMBEDDED_TARGETS_JSON).expect("parse targets.json");
        let msg = validate_taxonomy(&groups).expect("validate targets.json");
        assert!(msg.starts_with("OK:"));
        assert_eq!(groups.len(), 6);
        assert!(all_targets(&groups).len() >= 40);
    }
}
