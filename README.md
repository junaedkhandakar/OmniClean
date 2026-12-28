# OmniClean

Version: 3.1.1
Universal Windows Storage Optimizer and Performance Utility.

OmniClean is a native, lightweight Rust Windows desktop application engineered to inspect system drives, reclaim disk space from redundant caches, discover large or duplicate files, uninstall apps with leftover detection, debloat Windows, trim idle memory working sets, and monitor live system telemetry. It ships as a Windows Setup installer (`OmniClean-Setup-v3.1.1.exe`) or a single portable `OmniClean.exe` with zero .NET, Node.js, or PowerShell runtime dependencies, plus an optional local web mode.

OmniClean runs in two modes from the same Rust binary:

| Mode | Entry point | Stack |
| :--- | :--- | :--- |
| **Native Desktop** | `OmniClean.exe` or `OmniClean-Setup-v3.1.1.exe` | Pure Rust + `tao` / `wry` Windows 11 Acrylic UI + native Win32/WinRT/WMI APIs |
| **Web (`--serve`)** | `OmniClean.exe --serve --open` (or `Launch.bat`) | Built-in Rust `axum` loopback server (`127.0.0.1`) + embedded browser UI |

The capabilities matrix below describes the desktop edition in full; the local web mode, API, and security model are documented in the [Web Edition](#web-edition) section.

![OmniClean v3.1.1 Dashboard](docs/screenshot.png)

---

## Capabilities Matrix

### What OmniClean Can Do

1. **Storage Drive Analysis and Multi-Volume Support**
   - Automatically detects all active local fixed drives (C:, D:, E:, etc.).
   - Computes capacity, free space, used space, and usage percentage with color-coded safety indicators.
   - Monitors storage metrics dynamically before and after cleaning routines.

2. **Multi-Target Cache and Garbage Purging**
   - **Windows Recycle Bin**: Cleans all user recycle bins via native Win32 `SHEmptyRecycleBin` APIs without confirmation prompts or sound disruptions.
   - **User & System Temp**: Clears temporary directories (`%TEMP%` and `C:\Windows\Temp`).
   - **Universal Browser Cache**: Purges temporary disk cache, GPU shader caches, and code caches across Google Chrome, Microsoft Edge, Brave Browser, Mozilla Firefox, Opera, Vivaldi, Arc, CentBrowser, Chromium, Coc Coc and Yandex - every profile of every installed browser, not just the default one.
   - **Windows Update Downloads**: Removes stale download payloads in `C:\Windows\SoftwareDistribution\Download` after updates are applied.
   - **Crash Dumps and WER**: Clears user crash dump repositories (`%LOCALAPPDATA%\CrashDumps`) and Windows Error Reporting queue and archive directories.
   - **Vendor-Agnostic Graphics Cache**: Clears DirectX, D3D bytecode, Vulkan, OpenGL and Mesa shader caches for **NVIDIA, AMD and Intel** alike, plus Steam shader pre-caches and WineD3D software-rasterizer caches. Vendor driver download archives are cleared for each vendor separately.
   - **CapCut Version Management**: Scans video editing installation folders and prunes obsolete version builds while safeguarding the active build.
   - **VS Code Development Caches**: Purges cached extension `.vsix` installers, Crashpad reports, and editor cached data.
   - **Developer Package Caches**: Clears `npm`, `pip`, `yarn`, `nuget`, `cargo`, `gradle` and `go` module caches to reclaim disk space from accumulated packages.
   - **Discord Media & Shader Caches**: Clears discord cache folders without resetting account sessions.
   - **41 cleanup targets in 6 groups**, all driven by one shared taxonomy file (`targets.json`) - see *Shared Cleanup Taxonomy* below.

3. **Deep Storage Analysis**
   - Walks an entire volume - not just the user profile - to find the files actually eating the disk.
   - Reparse points (junctions and symlinks) are skipped, so a link pointing back up the tree can never turn the walk into an infinite loop.
   - Reports the largest individual files, the folders that hold them, and a breakdown by file type.
   - Available in the web edition as *Deep Scan* and in the native edition as *Scan for Large Files* (cancellable at any time).

4. **Dry Run Simulation Mode**
   - Provides a non-destructive simulation toggle (`Dry Run (Simulation Only)`).
   - Allows users to preview potential disk space reclamation and inspect affected directory paths without deleting a single file.

5. **Working Set Memory Optimization**
   - Flushes idle memory pages across active processes via the Windows PSAPI `EmptyWorkingSet` subsystem.
   - Reclaims physical RAM without terminating or restarting background applications.
   - Features real-time RAM load percentage and capacity tracking.

6. **Large File Discovery and Size Filters**
   - Scans user directories recursively to locate hidden files exceeding 100 MB.
   - Features 1-click filter pills: All (>100 MB), Media/Archives (>500 MB), and Huge (>1 GB).
   - Displays file extension badges, file names, file paths, size badges, and provides instant buttons to reveal files in Windows Explorer or safely delete them.

7. **Cryptographic Duplicate File Finder and 1-Click Clean**
   - Employs a fast two-phase duplicate discovery algorithm:
     - Phase 1: Groups candidates by exact file byte size.
     - Phase 2: Computes full-file SHA-256 cryptographic hashes (streamed over the entire file) for size-matched files to ensure 100% byte-level certainty before identifying duplicates.
   - Distinguishes original files with green protected badges and redundant copies with copy badges.
   - Features a 1-click `Delete All Duplicate Copies` action that safely eliminates all duplicate files while keeping 100% of original files intact.

8. **Windows Startup Application Manager**
   - Reads configured auto-launch applications from the Windows Registry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` and `HKLM\Software\Microsoft\Windows\CurrentVersion\Run`).
   - Interactive toggle switches: Click to toggle between ACTIVE (emerald badge) and DISABLED (slate badge) states to accelerate PC boot times.
   - Disabling an entry parks it under `HKCU\Software\OmniClean\DisabledStartup` instead of deleting it, so it can be restored at any time. Machine-wide (HKLM) entries report clearly when Administrator rights are required.

9. **Silent Background Automation**
   - Supports seamless integration with Windows Task Scheduler via native command line execution.
   - Schedules weekly maintenance runs executing `OmniClean.exe --silent-clean` in headless mode.

10. **Diagnostic Activity Logging and Export**
   - Displays real-time operation timestamps and progress details in a built-in terminal console.
   - Provides `Clear` and `Export Log` actions to save cleanup histories and scan reports as standard text files.

11. **Windows Debloater**
    - Removes the built-in bloat that Windows 10/11 ships with: **39 privacy, ads and tracking tweaks** across 12 categories, plus **162 removable AppX applications** grouped by safety tier (Safe, Recommended, Third-Party).
    - Every tweak is backed by a paired apply/undo registry file in `regfiles/`, so a run can be reverted. A registry backup is written before the first change.
    - **Preview is the default.** The dry run reports exactly what *would* change without touching the machine; live changes require an explicit confirmation and Administrator rights for machine-wide tweaks.
    - **Safe / Select All / Clear presets.** The Safe preset selects only safe apps and privacy tweaks - a third-party app is never selected automatically.
    - **Live progress instead of a log file.** Both editions stream the engine's progress as it happens: a progress bar, the current item, running counters, a per-item result list and a final applied/skipped/failed summary.
    - Shared by both modes through one embedded catalogue (`debloat.json`), one native Rust registry/WinRT engine (`debloat.rs`), and one set of registry files (`regfiles/`), so desktop and web modes can never disagree about what a tweak does.

12. **Hardware and System Telemetry HUD**
    - Identifies processor architecture, core counts, CPU model, total physical RAM, and live system uptime without requiring external diagnostic tools.

13. **Safety, Auditability, and Control (v1.0.4)**
    - Every cleanup asks for confirmation with an impact summary (selected targets + estimated reclaim) before anything is deleted.
    - Each run writes a deletion manifest to `%APPDATA%\OmniClean\logs\` recording every removed item, every failure with its reason, and a final summary - fully auditable cleanups.
    - Large-file and duplicate scans can be stopped at any time with dedicated Stop buttons.
    - A single-instance guard prevents two OmniClean windows from scanning or cleaning concurrently.
    - Unhandled errors are captured to crash logs instead of closing silently.

14. **Dashboard and Live Telemetry (v3.1.1)**
    - Neutral-black Windows 11 Acrylic Bento dashboard showing live system health at a glance.
    - Explainable 0–100 Health Score radial ring with clickable deduction chips (free-space ratio, reclaimable cache size, startup load, memory pressure).
    - Live CPU & Memory dual-chart (`Both | CPU | RAM`), Storage & Resource Breakdown donut, physical NVMe/SSD SMART health via WMI, mounted volumes, and quick actions.
    - **Manual scan on demand**: startup never auto-scans drives — only a silent update check runs on launch; scans run only when you click **Scan Drive** / **Rescan** or **Refresh**.

15. **Per-Task Animated Progress Bars (v3.1.1)**
    - Every task — Storage Cleaner, Large Files, Duplicates, Debloater, App Uninstaller, Restore, and Updates — has its own independent animated progress bar inside its own page with live elapsed timers, status icons, and completion feedback.

16. **Built-in Auto-Updater & Windows Installer (v3.1.1)**
    - Checks GitHub Releases automatically on launch via native WinHttp (and on demand via **Check for Updates** in Settings).
    - Prompts before downloading, verifies the binary against `SHA256SUMS.txt`, swaps the executable safely, and restarts into the new version.
    - Ships as both a standard Inno Setup Windows installer (`OmniClean-Setup-v3.1.1.exe`) and a standalone portable `OmniClean.exe`.

17. **App Uninstaller with Leftovers (v3.0.0)**
    - Lists installed programs from `HKLM`, `HKLM\WOW6432Node` and `HKCU` uninstall keys with publisher, version, size and install date, plus search and sort.
    - Uninstalling runs the program's own registered command directly — never through a shell string — so a registry value can never become an arbitrary command line.
    - **Leftover removal is always a separate step**: candidate folders and `Run` values are listed first, filtered through the existing protected-path guard, and deleted only after an explicit confirmation. Everything is written to a manifest.

18. **Cleanup History and Reports (v3.0.0)**
    - Every operation type (clean, debloat, uninstall, restore) appends to an index kept beside the manifests in `%APPDATA%\OmniClean\logs`.
    - The History page filters by type and date range, totals the space reclaimed over time, shows the real per-item manifest lines, exports to CSV, opens the manifest and prunes old entries under a retention setting.

19. **Restore Points, Undo & Preferences (v3.0.0)**
    - Creates a Windows System Restore point via `SRSetRestorePoint` before a destructive run when enabled. When System Protection is off or Administrator rights are missing, the reason is reported — the operation is never blocked silently.
    - Debloat tweaks applied by a live run can be reverted individually or as a whole using the paired undo registry files shipped in `regfiles/`.
    - Startup entries parked under `HKCU\Software\OmniClean\DisabledStartup` can all be restored in one click.
    - Preferences (default dry-run, restore point before cleanup, history retention) persist to `%APPDATA%\OmniClean\settings.json`.

---

### What OmniClean Does Not Do (Safety Boundaries)

OmniClean is intentionally engineered with strict safety constraints to prevent data loss or system instability:

1. **Does Not Delete Personal User Documents**
   - OmniClean never touches or removes user files in Documents, Desktop, Pictures, Music, or OneDrive directories during general storage cleanups.
   - Duplicates and large files are only removed when manually reviewed and explicitly deleted by the user.

2. **Does Not Erase Browser Logins, Passwords, or Cookies**
   - Browser cleaning is strictly constrained to cached media, shaders, and temporary rendering files (`Cache`, `Code Cache`, `GPUCache`).
   - Saved passwords, cookies, session tokens, bookmarks, and browsing history are never modified.

3. **Does Not Perform Destructive Registry Cleaning**
   - OmniClean does not run speculative registry sweeps that can corrupt COM interfaces, file associations, or system stability.
   - Registry interaction is exclusively limited to reading and toggling documented startup keys under `Software\Microsoft\Windows\CurrentVersion\Run`, plus the explicit, user-selected debloat tweaks - each of which has a matching undo file and a registry backup taken beforehand.

4. **Does Not Perform SSD Defragmentation**
   - Solid State Drives (SSDs) and NVMe drives experience unnecessary flash cell wear when subjected to traditional defragmentation. OmniClean does not defragment storage media.

5. **Does Not Modify Windows Protected System Files**
   - OmniClean respects Windows File Protection and System File Checker (`SFC`) boundaries. Crucial system DLLs, driver stores, and WinSxS components remain untouched.

6. **Does Not Run Unwanted Background Resident Processes**
   - OmniClean has zero tray icons, zero background daemon services, and zero continuous resource consumption when closed.
   - When automation is enabled, it relies entirely on the built-in Windows Task Scheduler.

---

## Technical Architecture

- **Language**: Pure Rust (Edition 2021) — zero .NET, Node.js, or PowerShell runtime dependencies.
- **Desktop Shell**: Native frameless Windows 11 Acrylic window via `tao` + `wry` (WebView2) + `window-vibrancy`, with WebView2 profile stored in `%LOCALAPPDATA%\OmniClean\WebView2` so `Program Files` installations work cleanly without elevation.
- **Workspace Layout**: Three Cargo crates compiled into a single `OmniClean.exe`:
  - `crates/omniclean-core` — shared engine: `taxonomy.rs`, `resolvers.rs`, `cleaner.rs` (Win32 `SHEmptyRecycleBinW` & `wuauserv` SCM), `analysis.rs` (whole-volume large-file walker, parallel `rayon` SHA-256 duplicate finder, startup registry manager), `debloat.rs` (native `.reg` parser/Win32 applier + WinRT `PackageManager` AppX remover), `uninstall.rs`, `restore.rs` (`SRSetRestorePointW`), `history.rs`, `telemetry.rs` (Win32 CPU/RAM/Power + native WMI SMART disk health), `settings.rs`, `scheduler.rs`, `updater.rs` (native WinHttp GitHub Releases updater with SHA-256 verification).
  - `crates/omniclean-web` — built-in `axum` loopback HTTP server (`127.0.0.1`) with Host/Origin guards, CSP headers, NDJSON streaming, embedded `desktop_ui/` Acrylic UI, and embedded `public/` web UI.
  - `crates/omniclean-app` — unified CLI & native desktop application with single-instance mutex + window focus, crash/startup error logging, and embedded `app.ico` / `app.manifest`.
- **Shared Cleanup Taxonomy & Debloat Catalogue**: `targets.json`, `debloat.json`, and `regfiles/` are embedded at compile time (with adjacent-file override support), so the desktop app and `--serve` web mode always share the exact same engine and data.
- **Installer**: Inno Setup 6 script (`installer/OmniClean.iss` + `build-installer.bat`) producing `OmniClean-Setup-v3.1.1.exe`.

---

## Compilation Instructions

### Option 1: Automated Scripts

```powershell
build.bat            # Compiles OmniClean.exe
build-installer.bat  # Compiles dist\OmniClean-Setup-v3.1.1.exe (requires Inno Setup 6)
```

### Option 2: Cargo CLI

```powershell
cargo build --release --bin omniclean
Copy-Item -Force target\release\omniclean.exe OmniClean.exe
cargo test --workspace
cargo clippy --workspace --all-targets -- -D warnings
```

---

## Command Line Usage

| Command | Functionality |
| :--- | :--- |
| `OmniClean.exe` | Launches the native Windows 11 Acrylic desktop GUI. |
| `OmniClean.exe --serve [--port 4982] [--open]` | Starts the built-in loopback Web Edition HTTP server (and optionally opens the browser). |
| `OmniClean.exe --silent-clean` | Executes a headless, background cleanup of safe temporary caches without opening the GUI window. |
| `OmniClean.exe --validate-taxonomy` | Validates the embedded `targets.json` cleanup taxonomy and exits with code 0 (valid) or 1 (invalid). |
| `OmniClean.exe --validate-debloat` | Validates the embedded `debloat.json` catalogue and all `regfiles/*.reg` files and exits with code 0 or 1. |

---

## Web Edition

A local, browser-based mode built directly into `OmniClean.exe` via `axum` — no Node.js or PowerShell required.

### Usage

| Command | Function |
| :--- | :--- |
| `Launch.bat` | Starts `OmniClean.exe --serve --open` and opens the UI in your browser. |
| `OmniClean.exe --serve --port 5000 --open` | Runs the local web server on a custom port. |
| `cargo test --workspace` | Runs the Rust unit and HTTP integration test suite (18 tests). |

### API

| Endpoint | Method | Description |
| :--- | :--- | :--- |
| `/api/status` | `GET` | Disk usage, category sizes, scheduler state, and system telemetry (`?drive=C:&fresh=true`). |
| `/api/clean` / `/api/clean/stream` | `POST` | Runs cleanup (`dryRun` defaults to `true`) and returns logs or NDJSON progress events. |
| `/api/debloat/apply` | `POST` | Applies or previews selected registry tweaks and AppX removals as an NDJSON stream. |
| `/api/schedule` | `POST` | Enables or disables the weekly Task Scheduler job (`StorageOptimizerAutoClean`, Sundays 12:00). |
| `/api/taxonomy` | `GET` | The grouped cleanup catalogue (6 groups, 41 targets) from `targets.json`. |
| `/api/largefiles` | `GET` | Whole-volume deep scan (`?drive=C:&minSizeMB=100&top=200`). |
| `/api/update/check` | `GET` | Checks GitHub Releases for a newer version and returns release metadata + checksums. |

### Security Model

- The server binds to `127.0.0.1` only and emits no CORS headers, so external web pages cannot read its responses.
- Requests carrying a foreign `Host` header (DNS rebinding) or `Origin` header (cross-site request) are rejected with `403`.
- Category and debloat IDs are validated against the embedded catalogues, and request bodies are size-capped.
- Static responses carry strict Content-Security-Policy, `X-Content-Type-Options`, `X-Frame-Options: DENY`, and `Referrer-Policy: no-referrer` headers.
- **Preview by default**: `POST /api/clean` and `POST /api/debloat/apply` treat `dryRun` as `true` unless explicitly set to `false`, and live runs require confirmation.
- Only cache folders are touched — browser profiles, cookies, bookmarks, and saved passwords are never read or deleted.
- A protected-path guard blocks `WinSxS`, `Installer`, `servicing`, `DriverStore`, `System32\config`, `Package Cache`, `Docker\wsl`, and `Program Files`.

---

## Release Versioning Cadence

OmniClean follows a structured incremental release model:
- Patch versions increment by 0.0.1 from .0 up to .5 (e.g., 1.0.0 -> 1.0.1 -> 1.0.2 -> 1.0.3 -> 1.0.4 -> 1.0.5).
- Upon reaching the .5 boundary, the minor index advances (e.g., 1.0.5 -> 1.1.0 -> 1.1.1 ... -> 1.1.5 -> 1.2.0).
- Major version increments advance with key platform milestones (e.g., 2.0.0 -> 2.0.5 -> 2.1.0 -> 3.0.0).

### Release History

- **v3.1.1** - Native WinHttp auto-updater with SHA-256 verification, Inno Setup Windows installer (`OmniClean-Setup-v3.1.1.exe`), minimal geometric app icon, independent per-task animated progress bars, manual scan on demand, and `%LOCALAPPDATA%\OmniClean\WebView2` profile support for `Program Files` installs.
- **v3.1.0** - Complete pure Rust rewrite (3-crate Cargo workspace) with neutral-black Windows 11 Acrylic desktop UI, live CPU/RAM dual-chart, storage breakdown donut, NVMe SMART health, and built-in `axum` web mode.
- **v3.0.0** - Dashboard with explainable health score, cleanup history and CSV export, app uninstaller with separate leftover removal, and restore points / debloat undo.
- **v2.0.0** - Windows Debloater: 39 privacy/ads/tracking tweaks and 162 removable AppX apps from one shared catalogue with preview-by-default.
- **v1.2.0** - Shared cleanup taxonomy, whole-volume deep scan, and product site.
- **v1.1.0** - Safety-first cleanup, drive support, and parity fixes.

---

## Repository and CI/CD Pipeline

- **Source Repository**: `https://github.com/junaedkhandakar/OmniClean.git`
- **CI Pipeline**: `.github/workflows/ci.yml` runs `cargo clippy` and `cargo test --workspace` on every push and pull request.
- **Release Automation**: `.github/workflows/release.yml` automatically compiles and publishes `OmniClean.exe`, `OmniClean-Setup-vX.Y.Z.exe`, and `SHA256SUMS.txt` on tag pushes (`v*`).
- **Binary Distribution**: Executables and installers are distributed exclusively through GitHub Releases; no binary `.exe` files are tracked in Git.

---

## License

Copyright (c) 2026 Junaed Khandakar. All Rights Reserved.

Official releases may be used for personal, non-commercial use. Copying, modifying, redistributing, or reusing the source code without prior written permission is prohibited. See [LICENSE](LICENSE) for full terms.
