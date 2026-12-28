#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use chrono::Local;
use omniclean_core::{
    cleaner::{run_clean, safe_target_ids},
    debloat::{load_debloat_catalogue, validate_debloat_catalogue},
    logs_dir,
    taxonomy::{load_taxonomy, validate_taxonomy},
};
use std::process::ExitCode;
use std::sync::atomic::AtomicBool;
use tao::{
    dpi::LogicalSize,
    event::{Event, WindowEvent},
    event_loop::{ControlFlow, EventLoopBuilder},
    window::{Icon, WindowBuilder},
};
use wry::{WebContext, WebViewBuilder};

const APP_ICON_RGBA: &[u8] = include_bytes!("../assets/icon64.rgba");

fn load_window_icon() -> Option<Icon> {
    Icon::from_rgba(APP_ICON_RGBA.to_vec(), 64, 64).ok()
}

#[derive(Debug)]
enum UserEvent {
    Minimize,
    ToggleMaximize,
    Close,
    DragWindow,
}

fn webview_data_dir() -> std::path::PathBuf {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(std::path::PathBuf::from)
        .unwrap_or_else(omniclean_core::appdata_dir);
    let dir = base.join("OmniClean").join("WebView2");
    let _ = std::fs::create_dir_all(&dir);
    dir
}

fn report_fatal_error(title: &str, detail: &str) {
    let dir = logs_dir();
    let _ = std::fs::create_dir_all(&dir);
    let stamp = Local::now().format("%Y%m%d-%H%M%S");
    let path = dir.join(format!("startup-error-{stamp}.log"));
    let _ = std::fs::write(
        &path,
        format!(
            "OmniClean v{} Startup Error\nTimestamp: {}\n{}: {}\n",
            omniclean_core::APP_VERSION,
            Local::now().to_rfc3339(),
            title,
            detail
        ),
    );
    #[cfg(target_os = "windows")]
    {
        use std::ffi::OsStr;
        use std::os::windows::ffi::OsStrExt;
        use windows::core::PCWSTR;
        use windows::Win32::UI::WindowsAndMessaging::{MessageBoxW, MB_ICONERROR, MB_OK};
        let to_wide = |s: &str| -> Vec<u16> {
            OsStr::new(s)
                .encode_wide()
                .chain(std::iter::once(0))
                .collect()
        };
        let w_title = to_wide(&format!("OmniClean — {title}"));
        let w_body = to_wide(&format!(
            "{detail}\n\nDetails were saved to:\n{}",
            path.display()
        ));
        unsafe {
            MessageBoxW(
                None,
                PCWSTR(w_body.as_ptr()),
                PCWSTR(w_title.as_ptr()),
                MB_OK | MB_ICONERROR,
            );
        }
    }
}

#[cfg(target_os = "windows")]
fn focus_existing_window() {
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use windows::core::PCWSTR;
    use windows::Win32::UI::WindowsAndMessaging::{
        FindWindowW, SetForegroundWindow, ShowWindow, SW_RESTORE,
    };
    let title: Vec<u16> = OsStr::new(&format!("OmniClean {}", omniclean_core::APP_VERSION_TAG))
        .encode_wide()
        .chain(std::iter::once(0))
        .collect();
    unsafe {
        if let Ok(hwnd) = FindWindowW(None, PCWSTR(title.as_ptr())) {
            if !hwnd.0.is_null() {
                let _ = ShowWindow(hwnd, SW_RESTORE);
                let _ = SetForegroundWindow(hwnd);
            }
        }
    }
}

fn install_crash_hook() {
    std::panic::set_hook(Box::new(|info| {
        let dir = logs_dir();
        let _ = std::fs::create_dir_all(&dir);
        let stamp = Local::now().format("%Y%m%d-%H%M%S");
        let path = dir.join(format!("crash-{stamp}.log"));
        let msg = format!(
            "OmniClean v{} Crash Report\nTimestamp: {}\n{}\n",
            omniclean_core::APP_VERSION,
            Local::now().to_rfc3339(),
            info
        );
        let _ = std::fs::write(path, msg);
    }));
}

#[cfg(target_os = "windows")]
struct SingleInstanceGuard(windows::Win32::Foundation::HANDLE);

#[cfg(target_os = "windows")]
impl SingleInstanceGuard {
    fn try_acquire() -> Option<Self> {
        use windows::core::w;
        use windows::Win32::Foundation::{GetLastError, ERROR_ALREADY_EXISTS};
        use windows::Win32::System::Threading::CreateMutexW;

        unsafe {
            let handle =
                CreateMutexW(None, false, w!("Local\\OmniCleanSingleInstanceMutex")).ok()?;
            if GetLastError() == ERROR_ALREADY_EXISTS {
                let _ = windows::Win32::Foundation::CloseHandle(handle);
                return None;
            }
            Some(Self(handle))
        }
    }
}

#[cfg(target_os = "windows")]
impl Drop for SingleInstanceGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = windows::Win32::Foundation::CloseHandle(self.0);
        }
    }
}

fn main() -> ExitCode {
    install_crash_hook();
    omniclean_core::updater::cleanup_old_update_binary();

    let args: Vec<String> = std::env::args().skip(1).collect();

    if args.iter().any(|a| a == "--validate-taxonomy") {
        return match load_taxonomy().and_then(|g| validate_taxonomy(&g)) {
            Ok(msg) => {
                let _ = std::fs::write("taxonomy-validation.log", format!("{msg}\n"));
                println!("{msg}");
                ExitCode::SUCCESS
            }
            Err(e) => {
                let _ = std::fs::write("taxonomy-validation.log", format!("ERROR: {e}\n"));
                eprintln!("ERROR: {e}");
                ExitCode::FAILURE
            }
        };
    }

    if args.iter().any(|a| a == "--validate-debloat") {
        return match load_debloat_catalogue().and_then(|c| validate_debloat_catalogue(&c)) {
            Ok(msg) => {
                let _ = std::fs::write("debloat-validation.log", format!("{msg}\n"));
                println!("{msg}");
                ExitCode::SUCCESS
            }
            Err(e) => {
                let _ = std::fs::write("debloat-validation.log", format!("ERROR: {e}\n"));
                eprintln!("ERROR: {e}");
                ExitCode::FAILURE
            }
        };
    }

    if args.iter().any(|a| a == "--silent-clean") {
        let Ok(groups) = load_taxonomy() else {
            return ExitCode::FAILURE;
        };
        let ids = safe_target_ids(&groups);
        let cancel = AtomicBool::new(false);
        let summary = run_clean(&groups, &ids, "C:", false, &cancel, |_| {});
        return if summary.success {
            ExitCode::SUCCESS
        } else {
            ExitCode::FAILURE
        };
    }

    if args.iter().any(|a| a == "--serve") {
        let mut port: u16 = std::env::var("PORT")
            .ok()
            .and_then(|s| s.parse().ok())
            .unwrap_or(4982);
        if let Some(pos) = args.iter().position(|a| a == "--port") {
            if let Some(p) = args.get(pos + 1).and_then(|s| s.parse().ok()) {
                port = p;
            }
        }
        let open_browser = args.iter().any(|a| a == "--open");
        if open_browser {
            let url = format!("http://127.0.0.1:{port}");
            let _ = std::process::Command::new("cmd")
                .args(["/C", "start", "", &url])
                .spawn();
        }
        let rt = match tokio::runtime::Runtime::new() {
            Ok(r) => r,
            Err(e) => {
                eprintln!("Tokio runtime error: {e}");
                return ExitCode::FAILURE;
            }
        };
        return match rt.block_on(omniclean_web::serve(port)) {
            Ok(()) => ExitCode::SUCCESS,
            Err(e) => {
                eprintln!("{e}");
                ExitCode::FAILURE
            }
        };
    }

    // Native Desktop WebView2 Mode with Windows 11 Acrylic Vibrancy
    #[cfg(target_os = "windows")]
    let _guard = match SingleInstanceGuard::try_acquire() {
        Some(g) => g,
        None => {
            focus_existing_window();
            return ExitCode::SUCCESS;
        }
    };

    let port = match omniclean_web::spawn_desktop_backend() {
        Ok(p) => p,
        Err(e) => {
            report_fatal_error("Startup Failed", &format!("Failed to start local backend: {e}"));
            return ExitCode::FAILURE;
        }
    };

    let event_loop = EventLoopBuilder::<UserEvent>::with_user_event().build();
    let proxy = event_loop.create_proxy();

    let window = match WindowBuilder::new()
        .with_title(format!("OmniClean {}", omniclean_core::APP_VERSION_TAG))
        .with_window_icon(load_window_icon())
        .with_inner_size(LogicalSize::new(1240.0, 800.0))
        .with_min_inner_size(LogicalSize::new(960.0, 640.0))
        .with_decorations(false)
        .with_transparent(true)
        .build(&event_loop)
    {
        Ok(w) => w,
        Err(e) => {
            report_fatal_error("Window Error", &format!("Failed to create application window: {e}"));
            return ExitCode::FAILURE;
        }
    };

    // Apply neutral dark Windows 11 Acrylic vibrancy (10, 10, 12, 205) + rounded corners
    #[cfg(target_os = "windows")]
    {
        let _ = window_vibrancy::apply_acrylic(&window, Some((10, 10, 12, 230)));
        use tao::platform::windows::WindowExtWindows;
        use windows::Win32::Foundation::HWND;
        use windows::Win32::Graphics::Dwm::{DwmSetWindowAttribute, DWMWINDOWATTRIBUTE};
        let hwnd = HWND(window.hwnd() as *mut core::ffi::c_void);
        unsafe {
            let dark: i32 = 1;
            let _ = DwmSetWindowAttribute(
                hwnd,
                DWMWINDOWATTRIBUTE(20),
                &dark as *const _ as *const _,
                std::mem::size_of::<i32>() as u32,
            );
            let round: i32 = 2;
            let _ = DwmSetWindowAttribute(
                hwnd,
                DWMWINDOWATTRIBUTE(33),
                &round as *const _ as *const _,
                std::mem::size_of::<i32>() as u32,
            );
        }
    }

    let url = format!("http://127.0.0.1:{port}/");
    let mut web_context = WebContext::new(Some(webview_data_dir()));
    let _webview = match WebViewBuilder::with_web_context(&mut web_context)
        .with_transparent(true)
        .with_url(&url)
        .with_ipc_handler(move |req| match req.body().as_str() {
            "minimize" => {
                let _ = proxy.send_event(UserEvent::Minimize);
            }
            "maximize" => {
                let _ = proxy.send_event(UserEvent::ToggleMaximize);
            }
            "close" => {
                let _ = proxy.send_event(UserEvent::Close);
            }
            "drag" => {
                let _ = proxy.send_event(UserEvent::DragWindow);
            }
            _ => {}
        })
        .build(&window)
    {
        Ok(wv) => wv,
        Err(e) => {
            report_fatal_error(
                "WebView2 Error",
                &format!(
                    "Failed to initialize Microsoft Edge WebView2 Runtime: {e}\n\nPlease ensure WebView2 Runtime is installed."
                ),
            );
            return ExitCode::FAILURE;
        }
    };

    event_loop.run(move |event, _, control_flow| {
        *control_flow = ControlFlow::Wait;
        match event {
            Event::WindowEvent {
                event: WindowEvent::CloseRequested,
                ..
            } => *control_flow = ControlFlow::Exit,
            Event::UserEvent(UserEvent::Minimize) => window.set_minimized(true),
            Event::UserEvent(UserEvent::ToggleMaximize) => {
                window.set_maximized(!window.is_maximized());
            }
            Event::UserEvent(UserEvent::Close) => *control_flow = ControlFlow::Exit,
            Event::UserEvent(UserEvent::DragWindow) => {
                let _ = window.drag_window();
            }
            _ => {}
        }
    });
}
