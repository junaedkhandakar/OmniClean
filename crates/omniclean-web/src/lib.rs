use axum::{
    body::Body,
    extract::{Query, Request, State},
    http::{header, HeaderMap, HeaderValue, Method, StatusCode},
    middleware::{self, Next},
    response::{IntoResponse, Response},
    routing::{get, post},
    Json, Router,
};
use bytes::Bytes;
use omniclean_core::{
    analysis::{
        delete_duplicate_copies, find_duplicates, list_startup_apps, restore_all_disabled_startup,
        scan_large_files, toggle_startup_app, DuplicateFileGroup, StartupAppItem,
    },
    cleaner::{run_clean, safe_target_ids, scan_targets, CleanEvent, TargetScanResult},
    debloat::{load_debloat_catalogue, run_debloat, DebloatCatalogue, DebloatEvent},
    history::{export_history_csv, load_history, prune_history},
    resolvers::is_protected_path,
    restore::{create_system_restore_point, load_restore_points},
    scheduler::{is_scheduled_clean_enabled, set_scheduled_clean},
    settings::AppSettings,
    taxonomy::{all_target_ids, load_taxonomy, CleanupGroup},
    telemetry::{
        compute_health_score, get_memory_metrics, get_power_metrics, get_system_summary,
        list_fixed_drives, optimize_ram_working_sets, query_physical_disks, CpuSampler,
        PhysicalDiskHealth,
    },
    uninstall::{
        list_installed_apps, remove_leftovers, run_uninstaller, scan_leftovers_for_apps,
        InstalledApp, LeftoverItem,
    },
    updater::{check_for_updates, download_and_install_update, UpdateInfo},
};
use rust_embed::Embed;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::net::SocketAddr;
use std::path::{Path, PathBuf};
use std::sync::{
    atomic::{AtomicBool, Ordering},
    Arc, Mutex,
};
use std::time::{Duration, Instant};
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;

#[derive(Embed)]
#[folder = "../../public/"]
struct PublicAssets;

#[derive(Embed)]
#[folder = "desktop_ui/"]
struct DesktopAssets;

const MAX_BODY_BYTES: usize = 64 * 1024;
const LEGACY_API_MAX_BODY: usize = 8 * 1024;
const STATUS_TTL: Duration = Duration::from_secs(20);
const CSP_HEADER: &str = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; font-src https://fonts.gstatic.com; connect-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";

#[derive(Clone)]
pub struct AppState {
    pub port: u16,
    pub desktop_mode: bool,
    pub groups: Arc<Vec<CleanupGroup>>,
    pub allowed_categories: Arc<HashSet<String>>,
    pub debloat: Arc<DebloatCatalogue>,
    pub allowed_features: Arc<HashSet<String>>,
    pub allowed_apps: Arc<HashSet<String>>,
    pub clean_in_progress: Arc<AtomicBool>,
    pub debloat_in_progress: Arc<AtomicBool>,
    pub status_cache: Arc<Mutex<HashMap<String, (Instant, serde_json::Value)>>>,
    pub last_scan: Arc<Mutex<Vec<TargetScanResult>>>,
    pub physical_disks: Arc<Mutex<Vec<PhysicalDiskHealth>>>,
    pub cpu_sampler: Arc<Mutex<CpuSampler>>,
}

impl AppState {
    pub fn new(port: u16) -> Result<Self, String> {
        Self::new_with_mode(port, false)
    }

    pub fn new_with_mode(port: u16, desktop_mode: bool) -> Result<Self, String> {
        let groups = load_taxonomy()?;
        let allowed_categories: HashSet<String> = all_target_ids(&groups).into_iter().collect();
        let debloat = load_debloat_catalogue()?;
        let allowed_features: HashSet<String> =
            debloat.features.iter().map(|f| f.id.clone()).collect();
        let allowed_apps: HashSet<String> = debloat.apps.iter().map(|a| a.id.clone()).collect();

        let mut sampler = CpuSampler::default();
        let _ = sampler.sample_percent();

        Ok(Self {
            port,
            desktop_mode,
            groups: Arc::new(groups),
            allowed_categories: Arc::new(allowed_categories),
            debloat: Arc::new(debloat),
            allowed_features: Arc::new(allowed_features),
            allowed_apps: Arc::new(allowed_apps),
            clean_in_progress: Arc::new(AtomicBool::new(false)),
            debloat_in_progress: Arc::new(AtomicBool::new(false)),
            status_cache: Arc::new(Mutex::new(HashMap::new())),
            last_scan: Arc::new(Mutex::new(Vec::new())),
            physical_disks: Arc::new(Mutex::new(Vec::new())),
            cpu_sampler: Arc::new(Mutex::new(sampler)),
        })
    }

    fn invalidate_status_cache(&self) {
        if let Ok(mut guard) = self.status_cache.lock() {
            guard.clear();
        }
    }
}

fn is_valid_drive(d: &str) -> bool {
    let b = d.as_bytes();
    b.len() == 2 && b[0].is_ascii_alphabetic() && b[1] == b':'
}

fn json_error(status: StatusCode, msg: impl Into<String>) -> Response {
    let mut resp = (status, Json(serde_json::json!({ "error": msg.into() }))).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

fn add_api_headers(headers: &mut HeaderMap) {
    headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    headers.insert(
        header::X_CONTENT_TYPE_OPTIONS,
        HeaderValue::from_static("nosniff"),
    );
}

async fn security_middleware(
    State(state): State<AppState>,
    req: Request,
    next: Next,
) -> Response {
    let allowed_hosts = [
        format!("127.0.0.1:{}", state.port),
        format!("localhost:{}", state.port),
        format!("[::1]:{}", state.port),
    ];
    let allowed_origins = [
        format!("http://127.0.0.1:{}", state.port),
        format!("http://localhost:{}", state.port),
    ];

    let host = req
        .headers()
        .get(header::HOST)
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");
    if !allowed_hosts.iter().any(|h| h.eq_ignore_ascii_case(host)) {
        return json_error(StatusCode::FORBIDDEN, "Forbidden host");
    }

    if let Some(origin) = req.headers().get(header::ORIGIN).and_then(|v| v.to_str().ok()) {
        if !allowed_origins
            .iter()
            .any(|o| o.eq_ignore_ascii_case(origin))
        {
            return json_error(StatusCode::FORBIDDEN, "Forbidden origin");
        }
    }

    if req.method() == Method::OPTIONS {
        return StatusCode::NO_CONTENT.into_response();
    }

    let limit = if req.uri().path() == "/api/clean" || req.uri().path() == "/api/debloat/apply" {
        LEGACY_API_MAX_BODY
    } else {
        MAX_BODY_BYTES
    };
    if let Some(cl) = req
        .headers()
        .get(header::CONTENT_LENGTH)
        .and_then(|v| v.to_str().ok())
        .and_then(|s| s.parse::<usize>().ok())
    {
        if cl > limit {
            return json_error(StatusCode::PAYLOAD_TOO_LARGE, "Request body too large");
        }
    }

    next.run(req).await
}

pub fn build_router(state: AppState) -> Router {
    Router::new()
        // Shared Web + Desktop API
        .route("/api/status", get(handle_status))
        .route("/api/taxonomy", get(handle_taxonomy))
        .route("/api/clean", post(handle_clean_json))
        .route("/api/clean/stream", post(handle_clean_stream))
        .route("/api/debloat/catalogue", get(handle_debloat_catalogue))
        .route("/api/debloat/apply", post(handle_debloat_apply))
        .route("/api/largefiles", get(handle_largefiles))
        .route("/api/schedule", post(handle_schedule))
        // Full Desktop App API (all 10 views)
        .route("/api/vitals", get(handle_vitals))
        .route("/api/disks", get(handle_disks))
        .route("/api/ram/flush", post(handle_ram_flush))
        .route("/api/safe-targets", get(handle_safe_targets))
        .route("/api/largefiles/delete", post(handle_largefile_delete))
        .route("/api/largefiles/reveal", post(handle_largefile_reveal))
        .route("/api/duplicates", get(handle_duplicates))
        .route("/api/duplicates/delete", post(handle_duplicates_delete))
        .route("/api/startup", get(handle_startup_list))
        .route("/api/startup/toggle", post(handle_startup_toggle))
        .route("/api/startup/restore-all", post(handle_startup_restore_all))
        .route("/api/uninstall", get(handle_uninstall_list))
        .route("/api/uninstall/run", post(handle_uninstall_run))
        .route("/api/uninstall/leftovers", post(handle_uninstall_leftovers))
        .route(
            "/api/uninstall/leftovers/remove",
            post(handle_uninstall_leftovers_remove),
        )
        .route("/api/history", get(handle_history_list))
        .route("/api/history/manifest", get(handle_history_manifest))
        .route("/api/history/csv", get(handle_history_csv))
        .route("/api/history/prune", post(handle_history_prune))
        .route("/api/restore", get(handle_restore_list))
        .route("/api/restore/create", post(handle_restore_create))
        .route("/api/settings", get(handle_settings_get).post(handle_settings_save))
        .route("/api/update/check", get(handle_update_check))
        .route("/api/update/install", post(handle_update_install))
        .fallback(get(handle_static))
        .layer(middleware::from_fn_with_state(
            state.clone(),
            security_middleware,
        ))
        .with_state(state)
}

/// Runs the loopback HTTP server on `127.0.0.1:<port>` (Web Edition `--serve`).
pub async fn serve(port: u16) -> Result<(), String> {
    let state = AppState::new_with_mode(port, false)?;
    let app = build_router(state);
    let addr = SocketAddr::from(([127, 0, 0, 1], port));
    let listener = tokio::net::TcpListener::bind(addr)
        .await
        .map_err(|e| format!("Failed to bind 127.0.0.1:{port}: {e}"))?;
    tracing::info!("OmniClean Web Edition running at http://127.0.0.1:{port}");
    println!("OmniClean Web Edition running at http://127.0.0.1:{port}");
    axum::serve(listener, app)
        .await
        .map_err(|e| format!("Server error: {e}"))
}

/// Starts an in-process loopback server on an ephemeral `127.0.0.1:0` port serving
/// the embedded Acrylic Desktop UI for the native WebView2 window.
pub fn spawn_desktop_backend() -> Result<u16, String> {
    let std_listener = std::net::TcpListener::bind("127.0.0.1:0")
        .map_err(|e| format!("Failed to bind ephemeral loopback port: {e}"))?;
    let port = std_listener
        .local_addr()
        .map_err(|e| e.to_string())?
        .port();
    std_listener.set_nonblocking(true).map_err(|e| e.to_string())?;

    let state = AppState::new_with_mode(port, true)?;
    let bg_disks = state.physical_disks.clone();
    std::thread::spawn(move || {
        let disks = query_physical_disks();
        if let Ok(mut g) = bg_disks.lock() {
            *g = disks;
        }
    });

    std::thread::spawn(move || {
        let Ok(rt) = tokio::runtime::Runtime::new() else {
            return;
        };
        rt.block_on(async move {
            let Ok(listener) = tokio::net::TcpListener::from_std(std_listener) else {
                return;
            };
            let app = build_router(state);
            let _ = axum::serve(listener, app).await;
        });
    });

    Ok(port)
}

// =========================================================================
// Core & Desktop API Handlers
// =========================================================================

async fn handle_vitals(State(state): State<AppState>) -> Response {
    let cpu_pct = state
        .cpu_sampler
        .lock()
        .map(|mut s| s.sample_percent())
        .unwrap_or(0);
    let mem = get_memory_metrics();
    let power = get_power_metrics();
    let sys = get_system_summary();
    let drives = list_fixed_drives();
    let disks = state
        .physical_disks
        .lock()
        .map(|g| g.clone())
        .unwrap_or_default();
    let reclaim_mb: f64 = state
        .last_scan
        .lock()
        .map(|g| g.iter().filter(|r| r.installed).map(|r| r.size_mb).sum())
        .unwrap_or(0.0);
    let startup_apps = list_startup_apps();
    let startup_active = startup_apps.iter().filter(|s| s.is_enabled).count();
    let active_drive = drives.first();
    let free_pct = active_drive.map(|d| d.free_pct).unwrap_or(100.0);
    let drive_letter = active_drive.map(|d| d.letter.as_str()).unwrap_or("C:");
    let (health_score, health_factors) = compute_health_score(
        free_pct,
        drive_letter,
        reclaim_mb,
        startup_active,
        mem.load_pct,
        &disks,
    );
    let hostname = std::env::var("COMPUTERNAME").unwrap_or_else(|_| "WINDOWS-PC".into());

    let mut resp = Json(serde_json::json!({
        "version": omniclean_core::APP_VERSION_TAG,
        "hostname": hostname,
        "cpuPct": cpu_pct,
        "memory": mem,
        "power": power,
        "system": sys,
        "drives": drives,
        "disks": disks,
        "reclaimableMB": reclaim_mb,
        "startupActive": startup_active,
        "healthScore": health_score,
        "healthFactors": health_factors,
    }))
    .into_response();
    add_api_headers(resp.headers_mut());
    resp
}

#[derive(Deserialize)]
struct DisksQuery {
    refresh: Option<bool>,
}

async fn handle_disks(State(state): State<AppState>, Query(q): Query<DisksQuery>) -> Response {
    let need_refresh = q.refresh.unwrap_or(false)
        || state
            .physical_disks
            .lock()
            .map(|g| g.is_empty())
            .unwrap_or(true);
    let disks = if need_refresh {
        let fetched = tokio::task::spawn_blocking(query_physical_disks)
            .await
            .unwrap_or_default();
        if let Ok(mut g) = state.physical_disks.lock() {
            *g = fetched.clone();
        }
        fetched
    } else {
        state
            .physical_disks
            .lock()
            .map(|g| g.clone())
            .unwrap_or_default()
    };
    let mut resp = Json(serde_json::json!({ "disks": disks })).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

async fn handle_ram_flush() -> Response {
    let (trimmed, mb) = tokio::task::spawn_blocking(optimize_ram_working_sets)
        .await
        .unwrap_or((0, 0.0));
    let mem = get_memory_metrics();
    let mut resp = Json(serde_json::json!({
        "trimmed": trimmed,
        "reclaimedMB": mb,
        "memory": mem,
    }))
    .into_response();
    add_api_headers(resp.headers_mut());
    resp
}

async fn handle_safe_targets(State(state): State<AppState>) -> Response {
    let ids = safe_target_ids(&state.groups);
    let mut resp = Json(serde_json::json!({ "ids": ids })).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

#[derive(Deserialize)]
struct StatusQuery {
    drive: Option<String>,
    fresh: Option<bool>,
}

async fn handle_status(State(state): State<AppState>, Query(q): Query<StatusQuery>) -> Response {
    let drive = match q.drive {
        Some(d) => {
            if !is_valid_drive(&d) {
                return json_error(StatusCode::BAD_REQUEST, "Invalid drive parameter");
            }
            d.to_uppercase()
        }
        None => "C:".to_string(),
    };

    if !q.fresh.unwrap_or(false) {
        if let Ok(guard) = state.status_cache.lock() {
            if let Some((ts, val)) = guard.get(&drive) {
                if ts.elapsed() < STATUS_TTL {
                    let mut resp = Json(val.clone()).into_response();
                    add_api_headers(resp.headers_mut());
                    return resp;
                }
            }
        }
    }

    let groups = state.groups.clone();
    let drive_clone = drive.clone();
    let last_scan_ref = state.last_scan.clone();
    let payload = tokio::task::spawn_blocking(move || {
        build_status_json(&groups, &drive_clone, &last_scan_ref)
    })
    .await
    .unwrap_or_else(|_| serde_json::json!({ "error": "Status task panicked" }));

    if let Ok(mut guard) = state.status_cache.lock() {
        guard.insert(drive, (Instant::now(), payload.clone()));
    }

    let mut resp = Json(payload).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

fn build_status_json(
    groups: &[CleanupGroup],
    drive: &str,
    last_scan: &Arc<Mutex<Vec<TargetScanResult>>>,
) -> serde_json::Value {
    let cancel = AtomicBool::new(false);
    let scanned = scan_targets(groups, drive, &cancel, |_, _, _, _| {});
    if let Ok(mut g) = last_scan.lock() {
        *g = scanned.clone();
    }
    let drives = list_fixed_drives();
    let active_disk = drives
        .iter()
        .find(|d| d.letter.eq_ignore_ascii_case(drive))
        .or_else(|| drives.first());
    let mem = get_memory_metrics();
    let sys = get_system_summary();
    let scheduled = is_scheduled_clean_enabled();

    let disk_json = if let Some(d) = active_disk {
        serde_json::json!({
            "drive": d.letter,
            "totalGB": (d.total_bytes as f64 / (1024.0 * 1024.0 * 1024.0)),
            "freeGB": (d.free_bytes as f64 / (1024.0 * 1024.0 * 1024.0)),
            "usedGB": (d.used_bytes as f64 / (1024.0 * 1024.0 * 1024.0)),
            "usedPct": d.used_pct,
        })
    } else {
        serde_json::json!({})
    };

    serde_json::json!({
        "version": omniclean_core::APP_VERSION,
        "drive": drive,
        "disk": disk_json,
        "drives": drives,
        "categories": scanned,
        "groups": groups,
        "scheduled": scheduled,
        "memory": mem,
        "system": sys,
    })
}

async fn handle_taxonomy(State(state): State<AppState>) -> Response {
    let mut resp = Json(serde_json::json!({ "groups": *state.groups })).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

async fn handle_debloat_catalogue(State(state): State<AppState>) -> Response {
    let mut resp = Json(&*state.debloat).into_response();
    add_api_headers(resp.headers_mut());
    resp
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CleanRequest {
    categories: Option<Vec<String>>,
    dry_run: Option<bool>,
    drive: Option<String>,
}

async fn parse_limited_json<T: serde::de::DeserializeOwned>(
    body: Bytes,
    limit: usize,
) -> Result<T, Response> {
    if body.len() > limit {
        return Err(json_error(
            StatusCode::PAYLOAD_TOO_LARGE,
            "Request body too large",
        ));
    }
    serde_json::from_slice(&body)
        .map_err(|e| json_error(StatusCode::BAD_REQUEST, format!("Invalid JSON: {e}")))
}

fn validate_clean_req(
    state: &AppState,
    req: CleanRequest,
) -> Result<(Vec<String>, bool, String), Response> {
    let cats = req.categories.unwrap_or_default();
    if cats.is_empty() || !cats.iter().all(|c| state.allowed_categories.contains(c)) {
        return Err(json_error(
            StatusCode::BAD_REQUEST,
            "Invalid categories: must be a non-empty array of known category ids",
        ));
    }
    let dry_run = req.dry_run != Some(false);
    let drive = match req.drive {
        Some(d) if is_valid_drive(&d) => d.to_uppercase(),
        _ => "C:".to_string(),
    };
    Ok((cats, dry_run, drive))
}

async fn handle_clean_json(State(state): State<AppState>, body: Bytes) -> Response {
    let req: CleanRequest = match parse_limited_json(body, LEGACY_API_MAX_BODY).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let (cats, dry_run, drive) = match validate_clean_req(&state, req) {
        Ok(v) => v,
        Err(resp) => return resp,
    };
    if state
        .clean_in_progress
        .compare_exchange(false, true, Ordering::SeqCst, Ordering::SeqCst)
        .is_err()
    {
        return json_error(StatusCode::CONFLICT, "A cleanup is already running");
    }

    let groups = state.groups.clone();
    let flag = state.clean_in_progress.clone();
    let summary = tokio::task::spawn_blocking(move || {
        let cancel = AtomicBool::new(false);
        let res = run_clean(&groups, &cats, &drive, dry_run, &cancel, |_| {});
        flag.store(false, Ordering::SeqCst);
        res
    })
    .await;

    state.invalidate_status_cache();

    match summary {
        Ok(s) => {
            let mut resp = Json(serde_json::json!({
                "success": s.success,
                "dryRun": s.dry_run,
                "freedMB": s.freed_mb,
                "logs": s.logs,
            }))
            .into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Err(e) => {
            state.clean_in_progress.store(false, Ordering::SeqCst);
            json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string())
        }
    }
}

async fn handle_clean_stream(State(state): State<AppState>, body: Bytes) -> Response {
    let req: CleanRequest = match parse_limited_json(body, LEGACY_API_MAX_BODY).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let (cats, dry_run, drive) = match validate_clean_req(&state, req) {
        Ok(v) => v,
        Err(resp) => return resp,
    };
    if state
        .clean_in_progress
        .compare_exchange(false, true, Ordering::SeqCst, Ordering::SeqCst)
        .is_err()
    {
        return json_error(StatusCode::CONFLICT, "A cleanup is already running");
    }

    let (tx, rx) = mpsc::channel::<Result<Bytes, std::io::Error>>(64);
    let state_bg = state.clone();

    tokio::task::spawn_blocking(move || {
        let cancel = AtomicBool::new(false);
        let _ = run_clean(
            &state_bg.groups,
            &cats,
            &drive,
            dry_run,
            &cancel,
            |ev: CleanEvent| {
                if let Ok(mut line) = serde_json::to_string(&ev) {
                    line.push('\n');
                    let _ = tx.blocking_send(Ok(Bytes::from(line)));
                }
            },
        );
        state_bg.invalidate_status_cache();
        state_bg.clean_in_progress.store(false, Ordering::SeqCst);
    });

    let stream = ReceiverStream::new(rx);
    let mut resp = Response::new(Body::from_stream(stream));
    resp.headers_mut().insert(
        header::CONTENT_TYPE,
        HeaderValue::from_static("application/x-ndjson; charset=utf-8"),
    );
    add_api_headers(resp.headers_mut());
    resp
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct DebloatRequest {
    #[serde(default)]
    features: Vec<String>,
    #[serde(default)]
    apps: Vec<String>,
    dry_run: Option<bool>,
    #[serde(default)]
    undo: bool,
}

async fn handle_debloat_apply(State(state): State<AppState>, body: Bytes) -> Response {
    let req: DebloatRequest = match parse_limited_json(body, LEGACY_API_MAX_BODY).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };

    if req.features.is_empty() && req.apps.is_empty() {
        return json_error(
            StatusCode::BAD_REQUEST,
            "No debloat features or apps selected",
        );
    }
    let feats_ok = req
        .features
        .iter()
        .all(|f| state.allowed_features.contains(f));
    let apps_ok = req.apps.iter().all(|a| state.allowed_apps.contains(a));
    if !feats_ok || !apps_ok {
        return json_error(
            StatusCode::BAD_REQUEST,
            "Invalid features or apps: must be arrays of known debloat ids",
        );
    }

    let dry_run = req.dry_run != Some(false);
    let undo = req.undo;

    if state
        .debloat_in_progress
        .compare_exchange(false, true, Ordering::SeqCst, Ordering::SeqCst)
        .is_err()
    {
        return json_error(
            StatusCode::CONFLICT,
            "A debloat run is already in progress",
        );
    }

    let (tx, rx) = mpsc::channel::<Result<Bytes, std::io::Error>>(64);
    let state_bg = state.clone();

    tokio::task::spawn_blocking(move || {
        let cancel = AtomicBool::new(false);
        let _ = run_debloat(
            &state_bg.debloat,
            &req.features,
            &req.apps,
            dry_run,
            undo,
            &cancel,
            |ev: DebloatEvent| {
                if let Ok(mut line) = serde_json::to_string(&ev) {
                    line.push('\n');
                    let _ = tx.blocking_send(Ok(Bytes::from(line)));
                }
            },
        );
        state_bg.debloat_in_progress.store(false, Ordering::SeqCst);
    });

    let stream = ReceiverStream::new(rx);
    let mut resp = Response::new(Body::from_stream(stream));
    resp.headers_mut().insert(
        header::CONTENT_TYPE,
        HeaderValue::from_static("application/x-ndjson; charset=utf-8"),
    );
    add_api_headers(resp.headers_mut());
    resp
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct LargeFilesQuery {
    drive: Option<String>,
    #[serde(rename = "minSizeMB")]
    min_size_mb: Option<u64>,
    top: Option<usize>,
}

async fn handle_largefiles(Query(q): Query<LargeFilesQuery>) -> Response {
    let drive = q.drive.unwrap_or_else(|| "C:".to_string()).to_uppercase();
    if !is_valid_drive(&drive) {
        return json_error(StatusCode::BAD_REQUEST, "Invalid drive parameter");
    }
    let min_mb = q.min_size_mb.unwrap_or(100);
    if !(1..=102_400).contains(&min_mb) {
        return json_error(
            StatusCode::BAD_REQUEST,
            "minSizeMB must be between 1 and 102400",
        );
    }
    let top = q.top.unwrap_or(200).clamp(1, 1000);
    let root = PathBuf::from(format!(r"{drive}\"));
    let min_bytes = min_mb * 1024 * 1024;

    let report = tokio::task::spawn_blocking(move || {
        let cancel = AtomicBool::new(false);
        scan_large_files(&root, &drive, min_bytes, top, &cancel, |_, _, _, _| {})
    })
    .await;

    match report {
        Ok(r) => {
            let mut resp = Json(r).into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

#[derive(Deserialize)]
struct PathPayload {
    path: String,
}

async fn handle_largefile_delete(body: Bytes) -> Response {
    let req: PathPayload = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let p = Path::new(&req.path);
    if is_protected_path(p) {
        return json_error(StatusCode::FORBIDDEN, "Refusing to delete protected path");
    }
    match std::fs::remove_file(p) {
        Ok(()) => Json(serde_json::json!({ "success": true })).into_response(),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

async fn handle_largefile_reveal(body: Bytes) -> Response {
    let req: PathPayload = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let _ = std::process::Command::new("explorer.exe")
        .arg(format!("/select,{}", req.path))
        .spawn();
    Json(serde_json::json!({ "success": true })).into_response()
}

async fn handle_duplicates() -> Response {
    let res = tokio::task::spawn_blocking(|| {
        let mut roots = Vec::new();
        if let Ok(profile) = std::env::var("USERPROFILE") {
            for sub in ["Downloads", "Documents", "Desktop", "Pictures", "Videos", "Music"] {
                let p = PathBuf::from(&profile).join(sub);
                if p.is_dir() {
                    roots.push(p);
                }
            }
        }
        let cancel = AtomicBool::new(false);
        find_duplicates(&roots, 1024 * 1024, &cancel, |_, _, _| {})
    })
    .await;
    match res {
        Ok((groups, cancelled)) => {
            Json(serde_json::json!({ "groups": groups, "cancelled": cancelled })).into_response()
        }
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

#[derive(Deserialize)]
struct DupesDeleteReq {
    groups: Vec<DuplicateFileGroup>,
}

async fn handle_duplicates_delete(body: Bytes) -> Response {
    let req: DupesDeleteReq = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let (deleted, failed, freed_bytes) =
        tokio::task::spawn_blocking(move || delete_duplicate_copies(&req.groups))
            .await
            .unwrap_or((0, 0, 0));
    Json(serde_json::json!({
        "deleted": deleted,
        "failed": failed,
        "freedBytes": freed_bytes,
    }))
    .into_response()
}

async fn handle_startup_list() -> Response {
    let items = tokio::task::spawn_blocking(list_startup_apps)
        .await
        .unwrap_or_default();
    Json(serde_json::json!({ "items": items })).into_response()
}

async fn handle_startup_toggle(body: Bytes) -> Response {
    let item: StartupAppItem = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    match tokio::task::spawn_blocking(move || toggle_startup_app(&item)).await {
        Ok(Ok(enabled)) => Json(serde_json::json!({ "success": true, "enabled": enabled })).into_response(),
        Ok(Err(e)) => json_error(StatusCode::BAD_REQUEST, e),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

async fn handle_startup_restore_all() -> Response {
    let (restored, errors) = tokio::task::spawn_blocking(restore_all_disabled_startup)
        .await
        .unwrap_or((0, Vec::new()));
    Json(serde_json::json!({ "restored": restored, "errors": errors })).into_response()
}

async fn handle_uninstall_list() -> Response {
    let apps = tokio::task::spawn_blocking(list_installed_apps)
        .await
        .unwrap_or_default();
    Json(serde_json::json!({ "apps": apps })).into_response()
}

async fn handle_uninstall_run(body: Bytes) -> Response {
    let app: InstalledApp = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    match tokio::task::spawn_blocking(move || run_uninstaller(&app)).await {
        Ok(Ok(code)) => Json(serde_json::json!({ "success": true, "exitCode": code })).into_response(),
        Ok(Err(e)) => json_error(StatusCode::BAD_REQUEST, e),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

#[derive(Deserialize)]
struct LeftoversScanReq {
    apps: Vec<InstalledApp>,
}

async fn handle_uninstall_leftovers(body: Bytes) -> Response {
    let req: LeftoversScanReq = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let items = tokio::task::spawn_blocking(move || scan_leftovers_for_apps(&req.apps))
        .await
        .unwrap_or_default();
    Json(serde_json::json!({ "items": items })).into_response()
}

#[derive(Deserialize)]
struct LeftoversRemoveReq {
    items: Vec<LeftoverItem>,
}

async fn handle_uninstall_leftovers_remove(body: Bytes) -> Response {
    let req: LeftoversRemoveReq = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    let (removed, failed, manifest) =
        tokio::task::spawn_blocking(move || remove_leftovers(&req.items))
            .await
            .unwrap_or((0, 0, None));
    Json(serde_json::json!({
        "removed": removed,
        "failed": failed,
        "manifest": manifest,
    }))
    .into_response()
}

async fn handle_history_list() -> Response {
    let entries = load_history();
    Json(serde_json::json!({ "entries": entries })).into_response()
}

#[derive(Deserialize)]
struct ManifestQuery {
    path: String,
}

async fn handle_history_manifest(Query(q): Query<ManifestQuery>) -> Response {
    let content = std::fs::read_to_string(&q.path)
        .unwrap_or_else(|_| format!("Manifest file not found: {}", q.path));
    Json(serde_json::json!({ "content": content })).into_response()
}

async fn handle_history_csv() -> Response {
    let csv = export_history_csv(&load_history());
    let mut resp = Response::new(Body::from(csv));
    resp.headers_mut().insert(
        header::CONTENT_TYPE,
        HeaderValue::from_static("text/csv; charset=utf-8"),
    );
    resp
}

async fn handle_history_prune() -> Response {
    let days = AppSettings::load().history_retention_days;
    let removed = prune_history(days);
    Json(serde_json::json!({ "removed": removed })).into_response()
}

async fn handle_restore_list() -> Response {
    let points = load_restore_points();
    Json(serde_json::json!({ "points": points })).into_response()
}

async fn handle_restore_create() -> Response {
    let rp = tokio::task::spawn_blocking(|| {
        create_system_restore_point("OmniClean manual restore point", "manual")
    })
    .await;
    match rp {
        Ok(entry) => Json(entry).into_response(),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

async fn handle_settings_get() -> Response {
    let settings = AppSettings::load();
    let scheduled = is_scheduled_clean_enabled();
    Json(serde_json::json!({ "settings": settings, "scheduled": scheduled })).into_response()
}

async fn handle_settings_save(body: Bytes) -> Response {
    let settings: AppSettings = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    match settings.save() {
        Ok(()) => Json(serde_json::json!({ "success": true })).into_response(),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e),
    }
}

async fn handle_update_check() -> Response {
    match tokio::task::spawn_blocking(check_for_updates).await {
        Ok(Ok(info)) => {
            let mut resp = Json(info).into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Ok(Err(e)) => json_error(StatusCode::BAD_GATEWAY, e),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

async fn handle_update_install(body: Bytes) -> Response {
    let info: UpdateInfo = match parse_limited_json(body, MAX_BODY_BYTES).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };
    match tokio::task::spawn_blocking(move || download_and_install_update(&info)).await {
        Ok(Ok(msg)) => {
            let mut resp =
                Json(serde_json::json!({ "success": true, "restarting": true, "message": msg }))
                    .into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Ok(Err(e)) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e),
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

#[derive(Deserialize)]
struct ScheduleRequest {
    enable: bool,
}

#[derive(Serialize)]
struct ScheduleResponse {
    success: bool,
    enabled: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    error: Option<String>,
}

async fn handle_schedule(State(state): State<AppState>, body: Bytes) -> Response {
    let req: ScheduleRequest = match parse_limited_json(body, LEGACY_API_MAX_BODY).await {
        Ok(r) => r,
        Err(resp) => return resp,
    };

    let enable = req.enable;
    let res = tokio::task::spawn_blocking(move || set_scheduled_clean(enable)).await;
    state.invalidate_status_cache();

    match res {
        Ok(Ok(())) => {
            let mut resp = Json(ScheduleResponse {
                success: true,
                enabled: enable,
                error: None,
            })
            .into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Ok(Err(e)) => {
            let mut resp = (
                StatusCode::INTERNAL_SERVER_ERROR,
                Json(ScheduleResponse {
                    success: false,
                    enabled: enable,
                    error: Some(e),
                }),
            )
                .into_response();
            add_api_headers(resp.headers_mut());
            resp
        }
        Err(e) => json_error(StatusCode::INTERNAL_SERVER_ERROR, e.to_string()),
    }
}

// =========================================================================
// Embedded Static UI (desktop_ui/ for native app, public/ for --serve)
// =========================================================================

async fn handle_static(State(state): State<AppState>, uri: axum::http::Uri) -> Response {
    let raw_path = uri.path().trim_start_matches('/');
    if raw_path.contains("..") || raw_path.contains('\\') {
        return json_error(StatusCode::FORBIDDEN, "Forbidden path");
    }
    let rel = if raw_path.is_empty() {
        "index.html"
    } else {
        raw_path
    };

    let asset = if state.desktop_mode {
        DesktopAssets::get(rel)
    } else {
        PublicAssets::get(rel)
    };

    match asset {
        Some(content) => {
            let mime = mime_guess::from_path(rel).first_or_octet_stream();
            let mut resp = Response::new(Body::from(content.data.into_owned()));
            let headers = resp.headers_mut();
            if let Ok(ct) = HeaderValue::from_str(mime.as_ref()) {
                headers.insert(header::CONTENT_TYPE, ct);
            }
            headers.insert(
                header::X_CONTENT_TYPE_OPTIONS,
                HeaderValue::from_static("nosniff"),
            );
            headers.insert(
                header::REFERRER_POLICY,
                HeaderValue::from_static("no-referrer"),
            );
            headers.insert(header::X_FRAME_OPTIONS, HeaderValue::from_static("DENY"));
            headers.insert(
                header::CONTENT_SECURITY_POLICY,
                HeaderValue::from_static(CSP_HEADER),
            );
            headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
            resp
        }
        None => (StatusCode::NOT_FOUND, "Not Found").into_response(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use http_body_util::BodyExt;
    use tower::ServiceExt;

    fn test_app() -> Router {
        let state = AppState::new(4982).expect("init state");
        build_router(state)
    }

    #[tokio::test]
    async fn rejects_foreign_host_and_origin() {
        let app = test_app();

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/api/taxonomy")
                    .header(header::HOST, "evil.com:4982")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::FORBIDDEN);

        let res2 = app
            .oneshot(
                Request::builder()
                    .uri("/api/taxonomy")
                    .header(header::HOST, "127.0.0.1:4982")
                    .header(header::ORIGIN, "https://evil.com")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res2.status(), StatusCode::FORBIDDEN);
    }

    #[tokio::test]
    async fn rejects_oversized_body_and_unknown_ids() {
        let app = test_app();

        let huge = vec![b'a'; 10_000];
        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/api/clean")
                    .header(header::HOST, "127.0.0.1:4982")
                    .header(header::CONTENT_LENGTH, huge.len())
                    .body(Body::from(huge))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::PAYLOAD_TOO_LARGE);

        let bad = r#"{"categories":["temp_files; whoami"],"dryRun":true}"#;
        let res2 = app
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/api/clean")
                    .header(header::HOST, "127.0.0.1:4982")
                    .body(Body::from(bad))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res2.status(), StatusCode::BAD_REQUEST);
    }

    #[tokio::test]
    async fn serves_taxonomy_and_static_index_with_security_headers() {
        let app = test_app();

        let res = app
            .clone()
            .oneshot(
                Request::builder()
                    .uri("/api/taxonomy")
                    .header(header::HOST, "127.0.0.1:4982")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::OK);
        let bytes = res.into_body().collect().await.unwrap().to_bytes();
        let val: serde_json::Value = serde_json::from_slice(&bytes).unwrap();
        assert_eq!(val["groups"].as_array().unwrap().len(), 6);

        let idx = app
            .oneshot(
                Request::builder()
                    .uri("/")
                    .header(header::HOST, "127.0.0.1:4982")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(idx.status(), StatusCode::OK);
        assert_eq!(idx.headers().get(header::X_FRAME_OPTIONS).unwrap(), "DENY");
        assert!(idx.headers().contains_key(header::CONTENT_SECURITY_POLICY));
    }

    #[tokio::test]
    async fn debloat_apply_dry_run_streams_ndjson() {
        let app = test_app();
        let body = r#"{"features":["disable_telemetry"],"apps":[],"dryRun":true}"#;
        let res = app
            .oneshot(
                Request::builder()
                    .method(Method::POST)
                    .uri("/api/debloat/apply")
                    .header(header::HOST, "127.0.0.1:4982")
                    .body(Body::from(body))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(res.status(), StatusCode::OK);
        let bytes = res.into_body().collect().await.unwrap().to_bytes();
        let text = String::from_utf8(bytes.to_vec()).unwrap();
        let lines: Vec<&str> = text.lines().collect();
        assert!(lines.len() >= 3);
        let last: serde_json::Value = serde_json::from_str(lines.last().unwrap()).unwrap();
        assert_eq!(last["type"], "done");
        assert_eq!(last["success"], true);
        assert_eq!(last["mode"], "dryrun");
    }
}
