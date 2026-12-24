# OmniClean

Version: 3.0.0
Universal Windows Storage Optimizer and Performance Utility.

OmniClean is a native, lightweight Windows desktop application engineered to inspect system drives, reclaim disk space from redundant caches, discover large or duplicate files, trim idle memory working sets, and optimize overall system responsiveness. It ships as a single standalone executable with zero external runtime dependencies (native edition), plus an optional local web edition.

OmniClean ships in two editions that share the same goals:

| Edition | Entry point | Stack |
| :--- | :--- | :--- |
| **Native** | `OmniClean.exe` (built from `OmniClean.cs` via `build.bat`) | C# 5 / WPF, zero runtime dependencies |
| **Web** | `Launch.bat` (starts `server.js` + browser UI in `public/`) | Node.js backend, PowerShell engine (`scan.ps1`, `cleaner.ps1`, `targets.ps1`), browser front end |

The capabilities matrix below describes the native edition in full; the web edition's feature set, API and security model are documented in the [Web Edition](#web-edition) section.

![OmniClean dashboard](docs/screenshot.png)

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
    - Shared by both editions through one catalogue (`debloat.json`), one engine (`debloat.ps1`) and one set of registry files, so the native and web apps can never disagree about what a tweak does.

12. **Hardware and System Telemetry HUD**
    - Identifies processor architecture, core counts, CPU model, total physical RAM, and live system uptime without requiring external diagnostic tools.

13. **Safety, Auditability, and Control (v1.0.4)**
    - Every cleanup asks for confirmation with an impact summary (selected targets + estimated reclaim) before anything is deleted.
    - Each run writes a deletion manifest to `%APPDATA%\OmniClean\logs\` recording every removed item, every failure with its reason, and a final summary - fully auditable cleanups.
    - Large-file and duplicate scans can be stopped at any time with dedicated Stop buttons.
    - A single-instance guard prevents two OmniClean windows from scanning or cleaning concurrently.
    - Unhandled errors are captured to crash logs instead of closing silently.

14. **Dashboard and Health Score (v3.0.0)**
    - A home page that answers one question at a glance: is this machine healthy, and what is the safest thing to do about it.
    - The 0-100 health score is explainable - free-space ratio, reclaimable cache size, startup load and memory pressure each list the exact points they cost, so the number is never a black box.
    - Tiles cover drive capacity (drawn as a ring), reclaimable caches, the last cleanup result, startup impact, memory load and uptime.
    - One primary action, **Quick Clean (Preview)**, selects the recommended preset and runs a non-destructive preview. A live cleanup still requires the usual confirmation.

15. **Global Progress Strip with Cancel (v3.0.0)**
    - Every long-running operation - storage scan, cleanup, large-file walk, duplicate hashing, debloat, uninstall and restore - reports into one shared progress hub.
    - A strip docked under the title bar shows the operation, the current item, `n / total`, a percent bar, elapsed time and a single **Cancel** button.
    - Only one operation runs at a time, so two scans can never compete. Cancelling leaves the UI in a clean, re-runnable state.
    - Operations that previously had no progress now report it: the storage scan counts categories and running size, the large-file walk shows folders/files scanned, and the duplicate finder separates size grouping from SHA-256 hashing.

16. **App Uninstaller with Leftovers (v3.0.0)**
    - Lists installed programs from `HKLM`, `HKLM\WOW6432Node` and `HKCU` uninstall keys with publisher, version, size and install date, plus search and sort.
    - Uninstalling runs the program's own registered command through `ProcessStartInfo` - never through a shell string - so a registry value can never become an arbitrary command line.
    - **Leftover removal is always a separate step**: candidate folders and `Run` values are listed first, filtered through the existing protected-path guard, and deleted only after an explicit confirmation. Everything is written to a manifest.

17. **Cleanup History and Reports (v3.0.0)**
    - Every operation type (clean, debloat, uninstall, restore) appends to an index kept beside the manifests in `%APPDATA%\OmniClean\logs`.
    - The History page filters by type and date range, totals the space reclaimed over time, shows the real per-item manifest lines, exports to CSV, opens the manifest and prunes old entries under a retention setting.

18. **Restore Points and Undo (v3.0.0)**
    - Creates a Windows System Restore point via `SRSetRestorePoint` before a destructive run when the user asks for one. When System Protection is off or Administrator rights are missing, the reason is reported - the operation is never blocked silently.
    - Debloat tweaks applied by a live run can be reverted individually or as a whole, using the paired undo registry files already shipped in `regfiles/`.
    - Startup entries parked under `HKCU\Software\OmniClean\DisabledStartup` can all be restored in one click.

19. **Themes and Preferences (v3.0.0)**
    - Dark, Light and System themes plus five accent colours, applied live. Every colour in the window resolves through `DynamicResource`, so a theme switch repaints the whole shell.
    - Preferences (theme, accent, default dry-run, restore point before cleanup, history retention, startup page) persist to `%APPDATA%\OmniClean\settings.json`.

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

- **Language**: C# 5 / .NET Framework 4.5+ (Natively pre-installed on Windows 10, Windows 11, and Windows Server).
- **GUI Engine**: Windows Presentation Foundation (WPF) with a themeable design system (Dark / Light / System plus accent colours) and hardware acceleration (native DWM rounded corners and drop shadow on Windows 11).
- **Source Layout**: Thirteen partial-class files - `OmniClean.cs` (window, embedded XAML UI, and wiring), `OmniClean.Engine.cs` (cleanup pipeline and deletion audit trail), `OmniClean.Analysis.cs` (large files, duplicates, startup optimizer), `OmniClean.Taxonomy.cs` (taxonomy loader and a dependency-free JSON reader), `OmniClean.Resolvers.cs` (path resolution per target kind), `OmniClean.Debloat.cs` (debloater catalogue, presets, and live progress streaming), `OmniClean.Theme.cs` (themeable brushes and persisted settings), `OmniClean.Progress.cs` (the shared progress hub), `OmniClean.Dashboard.cs` (home page and health score), `OmniClean.History.cs` (operation index and History page), `OmniClean.Restore.cs` (restore points and undo), `OmniClean.Uninstall.cs` (installed programs, uninstaller and leftovers).
- **Shared Cleanup Taxonomy**: `targets.json` defines every cleanup target in 6 groups. The web engine reads it through `targets.ps1`, the native engine embeds it as a manifest resource, and `lib/taxonomy.js` reads it for the API allowlist. A category therefore cannot exist on one side only, and adding a new target needs no code change in either engine.
- **Shared Debloat Catalogue**: `debloat.json` defines every debloat tweak and removable app. The web engine reads it through `debloat.ps1`, the native engine embeds it as a manifest resource, and `lib/debloat.js` reads it for the API allowlist. `regfiles/` holds the paired apply/undo registry files that every tweak references.
- **Navigation Layout**: Left sidebar navigation with ten entries and active indicator bars, a global progress strip under the title bar, and a compact footer showing version, active theme and the last run.
- **Interactive Feedback**: Dynamic card hover effects with illumination highlights.
- **Binary Footprint**: ~234 KB standalone executable with embedded application icon, DPI-aware manifest (Per-Monitor V2), version metadata, and the shared cleanup taxonomy.
- **External Dependencies**: Zero for the native executable. No NuGet dependencies, no Python runtime, and no Node.js runtime are required to build or run `OmniClean.exe` (Node.js is only needed for the optional Web Edition).
- **Build System**: Compiles using the native Microsoft Visual C# compiler (`csc.exe`).

---

## Compilation Instructions

OmniClean can be compiled directly on any Windows workstation without installing Visual Studio or third-party SDKs.

### Option 1: Automated Script

Execute `build.bat` from the root directory.

### Option 2: PowerShell Compilation

`build.rsp` holds the compiler flags, so `build.bat`, the CI workflow and a
manual build can never drift apart.

```powershell
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc "@build.rsp"
```

---

## Command Line Usage

| Command | Functionality |
| :--- | :--- |
| `OmniClean.exe` | Launches the interactive graphical user interface. |
| `OmniClean.exe --silent-clean` | Executes a headless, background cleanup of temporary caches without opening the GUI window. |
| `OmniClean.exe --validate-xaml` | Parses the embedded UI markup and exits with code 0 (valid) or 1 (invalid); used by CI to catch UI regressions. |
| `OmniClean.exe --validate-taxonomy` | Loads the embedded `targets.json` cleanup taxonomy and exits with code 0 (valid) or 1 (invalid); used by CI so a broken taxonomy can never ship. |

---

## Web Edition

A local, browser-based companion built around a Node.js backend and the same PowerShell cleanup philosophy.

### Requirements

- Windows 10/11 (the cleanup engine is PowerShell-based)
- Node.js 18 or newer available on `PATH`

### Usage

| Command | Function |
| :--- | :--- |
| `Launch.bat` | Starts the local engine (if not already running) and opens the UI in an app window (Chrome/Edge, falls back to the default browser). |
| `Launch.bat stop` | Stops the background engine. |
| `Launch.bat restart` | Restarts the background engine. |
| `npm start` | Starts the backend directly at `http://127.0.0.1:4982`. |
| `set PORT=5000` then `npm start` | Runs the backend on a different port. |
| `npm test` | Runs the smoke test suite (`test/smoke.test.js`). |

The engine logs to `server.log` next to `Launch.bat`.

### Architecture

| File | Role |
| :--- | :--- |
| `targets.ps1` | Single source of truth for cleanable categories, shared by scan and clean. |
| `scan.ps1` | Emits one JSON document: disk metrics, category sizes, scheduler state, system telemetry. |
| `cleaner.ps1` | Deletes the requested categories. Accepts `-Categories "id1,id2"` and `-DryRun` (preview only). |
| `server.js` | Static file host + JSON API, bound to loopback only. |
| `public/` | Browser UI. |

### API

| Endpoint | Method | Description |
| :--- | :--- | :--- |
| `/api/status` | `GET` | Disk usage, category sizes, scheduler state, system info (cached ~20 s). |
| `/api/clean` | `POST` | Body `{"categories": ["recycle_bin", ...], "dryRun": true, "drive": "C:"}` - runs `cleaner.ps1` and returns its log lines plus refreshed disk stats. **`dryRun` defaults to `true`**, so a cleanup never deletes unless the caller explicitly passes `"dryRun": false`. |
| `/api/schedule` | `POST` | Body `{"enable": true}` or `{"enable": false}` - creates/removes a weekly Task Scheduler job (`StorageOptimizerAutoClean`, Sundays 12:00). |
| `/api/taxonomy` | `GET` | The grouped cleanup catalogue (6 groups, 41 targets) as declared in `targets.json`. |
| `/api/largefiles` | `GET` | Deep scan of a volume. Query `?drive=C:&minSizeMB=100&top=200` - returns the largest files, the folders holding them and a breakdown by file type. |

`/api/status` also accepts `?drive=C:` to report on a specific volume, and
returns the list of local fixed drives for the drive picker.

### Security Model

- The server binds to `127.0.0.1` only and emits no CORS headers, so web pages other than the UI cannot read its responses.
- Requests carrying a foreign `Host` header (DNS rebinding) or `Origin` header (cross-site request) are rejected with `403`.
- Category ids are validated against a fixed allowlist in `server.js` and executed via `execFile` (never through a shell), so request data can never become a shell command.
- Static file serving resolves paths and refuses anything outside `public/`.
- `cleaner.ps1` independently re-validates its `-Categories` input and supports `-DryRun`.
- **Preview by default.** `POST /api/clean` treats `dryRun` as `true` unless the request explicitly says `false`, and the UI ships with *Preview only* switched on. A live run additionally requires an explicit confirmation dialog.
- Request bodies are capped at 8 KB and category ids must match `^[a-z][a-z0-9_]*$`.
- Static responses carry a strict Content-Security-Policy, `X-Content-Type-Options`, `X-Frame-Options: DENY` and `Referrer-Policy: no-referrer`.
- Only cache folders are ever touched - browser profiles, cookies, bookmarks and saved passwords are never read or deleted.
- A protected-path guard exists in **both** engines: `WinSxS`, `Installer`, `servicing`, `DriverStore`, `System32\config`, `Package Cache`, `Docker\wsl` and `Program Files` can never be emptied, even if a taxonomy entry points at them. A test asserts no taxonomy entry targets one of those locations.
- The deep scan is read-only - it reports what it finds and never deletes anything.

### Debloater Safety

- **Preview by default.** `POST /api/debloat/apply` treats `dryRun` as `true` unless the request explicitly says `false`, and the UI ships with *Preview only* switched on. A live run additionally requires an explicit confirmation dialog, and machine-wide tweaks additionally require Administrator rights.
- Feature and app ids are validated against an allowlist derived from `debloat.json` itself, so the API can never accept an id the catalogue does not define. `debloat.ps1` re-validates the same ids independently before it touches the registry.
- Every registry file is applied through `regimport`, never through a shell string, and every tweak ships with a matching undo file. A registry backup is written before the first change.
- The debloat catalogue is shared by both editions through one `debloat.json`, one `debloat.ps1` and one `regfiles/` directory, so the native and web apps cannot drift apart on what a tweak does.
- A test asserts that no registry file targets a protected system location.

### Testing

`npm test` starts the server on a test port and verifies the API contract, the security boundaries above, and that `cleaner.ps1` receives comma-separated categories as separate ids (a regression here would silently disable all cleaning). The suite also checks that the native `CURRENT_VERSION`, `package.json` and this README all state the same version, and that the category allowlist in `server.js` matches `targets.ps1`. The only cleaner invocations in tests use `-DryRun` or an invalid id, so the suite never deletes files.

The debloater is covered by its own tests: the catalogue's internal consistency (unique ids, known tiers, every registry file present), the engine's dry-run guarantee that a real change is never reported as applied, the API's rejection of unknown ids, command-injection payloads, foreign `Origin` headers and oversized bodies, and the browser panel's behaviour. The browser tests load the real `public/debloat.js` against a small DOM shim and drive the whole journey - load the catalogue, pick a preset, toggle a target, confirm, watch the progress bar advance through a chunk-split event stream, and report a failed run instead of finishing quietly.

---

## Release Versioning Cadence

OmniClean follows a structured incremental release model:
- Patch versions increment by 0.0.1 from .0 up to .5 (e.g., 1.0.0 -> 1.0.1 -> 1.0.2 -> 1.0.3 -> 1.0.4 -> 1.0.5).
- Upon reaching the .5 boundary, the minor index advances (e.g., 1.0.5 -> 1.1.0 -> 1.1.1 ... -> 1.1.5 -> 1.2.0).
- Major version increments advance with key platform milestones (e.g., 2.0.0 -> 2.0.5 -> 2.1.0 -> 3.0.0).

### Release History

- **v3.0.0** - New UI for the native edition: Dashboard with an explainable health score, a global progress strip with cancel for every long-running operation, cleanup history and CSV export, an app uninstaller with separate leftover removal, restore points and debloat undo, and Dark/Light/System themes with accent colours.
- **v2.0.0** - Windows Debloater for both editions. 39 privacy/ads/tracking tweaks and 162 removable AppX apps from one shared catalogue, preview-by-default with confirmation, and a live progress bar replacing the log console.
- **v1.2.0** - Shared cleanup taxonomy, whole-volume deep scan, and product site.
- **v1.1.0** - Safety-first cleanup, drive support, and parity fixes.

---

## Repository and CI/CD Pipeline

- **Source Repository**: `https://github.com/junaedkhandakar/OmniClean.git`
- **CI Pipeline**: `.github/workflows/ci.yml` runs the web edition test suite and a native compile check on every push and pull request.
- **Release Automation**: GitHub Actions workflow (`.github/workflows/release.yml`) automatically compiles and attaches `OmniClean.exe` to official GitHub Releases on tag pushes (`v1.0.1`, `v*`).
- **Binary Distribution**: Standalone executables are distributed exclusively through GitHub Releases; no binary `.exe` files are tracked in the Git repository tree.

---

## License

This project is licensed under the MIT License. Free for personal, organizational, and educational use.
