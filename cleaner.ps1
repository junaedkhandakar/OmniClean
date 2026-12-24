# cleaner.ps1 - Storage Optimizer cleanup engine.
# Can be run silently on schedule, called on demand by server.js, or
# executed manually with -DryRun to preview what would be removed.
#
# IMPORTANT: -Categories receives a single comma-separated string.
# powershell.exe -File binds each CLI argument as a scalar, so a [string[]]
# parameter would arrive as ONE element ("a,b,c") and every -contains check
# would fail. Splitting here is what makes the clean action actually work.

param(
    [string]$Categories = "recycle_bin,temp_files,browser_cache,win_update,crash_dumps,nvidia_artifacts,capcut_old,vscode_cache,dev_cache,discord_cache",
    [switch]$DryRun,
    # Drive the drive-scoped targets (recycle bin) operate on.
    [string]$Drive = 'C:',
    # When set, emit newline-delimited JSON progress events instead of text logs.
    [switch]$JsonEvents
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'targets.ps1')

function Emit-CleanEvent([hashtable]$payload) {
    if (-not $JsonEvents) { return }
    $json = $payload | ConvertTo-Json -Compress -Depth 4
    Write-Output $json
}

function Log([string]$msg) {
    if ($JsonEvents) { return }
    $timestamp = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
    Write-Output "[$timestamp] $msg"
}

$activeDrive = Set-OmniCleanActiveDrive $Drive

# --- Parse and validate requested categories (defense in depth:
# server.js also allowlists these before the script is ever spawned) ---
$requested = @($Categories -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$known = Get-OmniCleanTargetIds

if ($requested.Count -eq 0) {
    Emit-CleanEvent @{ type = 'done'; success = $false; error = 'No categories specified.'; total = 0; processed = 0; failed = 0; freedMB = 0 }
    Log "[ERROR] No categories specified."
    exit 2
}
$unknown = @($requested | Where-Object { $known -notcontains $_ })
if ($unknown.Count -gt 0) {
    Emit-CleanEvent @{ type = 'done'; success = $false; error = "Unknown category id(s): $($unknown -join ', ')"; total = 0; processed = 0; failed = 0; freedMB = 0 }
    Log "[ERROR] Unknown category id(s): $($unknown -join ', ')"
    exit 2
}

$mode = if ($DryRun) { "DRY RUN (no files will be deleted)" } else { "LIVE CLEAN" }
Log "Starting Storage Optimization [$mode] on $activeDrive..."
Log "Categories requested: $($requested -join ', ')"
Emit-CleanEvent @{ type = 'start'; total = $requested.Count; dryRun = [bool]$DryRun }

$beforeFree = $null
try {
    $beforeFree = (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$activeDrive'").FreeSpace
} catch { $beforeFree = $null }

$processed = 0
$failed = 0
$step = 0

foreach ($id in $requested) {
    $step++
    $target = Get-OmniCleanTargetById $id
    if (-not $target) {
        $failed++
        Log "[FAILED] Unknown category: $id"
        Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $id; status = 'done'; detail = 'Unknown category' }
        Emit-CleanEvent @{ type = 'item'; id = $id; label = $id; status = 'failed'; message = 'Unknown category' }
        continue
    }

    $targetName = [string]$target.name
    Emit-CleanEvent @{
        type = 'progress'
        step = $step
        total = $requested.Count
        label = $(if ($DryRun) { "Previewing $targetName..." } else { "Cleaning $targetName..." })
        status = 'running'
        detail = $(if ($DryRun) { 'Checking size...' } else { 'Removing temporary files...' })
    }

    try {
        $sizeMB = Get-OmniCleanTargetSizeMB $target

        if ($DryRun) {
            $processed++
            $msg = if ($sizeMB -gt 0) { "Would free ~$sizeMB MB" } else { "Already clean" }
            $itemStatus = if ($sizeMB -gt 0) { "ok" } else { "skipped" }
            Log "[DRY RUN] ${targetName}: would clean up to $sizeMB MB"
            foreach ($p in (Get-OmniCleanTargetPaths $target)) {
                Log "[DRY RUN]   -> $p"
            }
            Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $targetName; status = 'done'; detail = $msg }
            Emit-CleanEvent @{ type = 'item'; id = $id; label = $targetName; status = $itemStatus; message = $msg; sizeMB = $sizeMB }
            continue
        }

        if ($sizeMB -le 0) {
            $processed++
            Log "[OK] ${targetName}: already clean"
            Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $targetName; status = 'done'; detail = 'Already clean' }
            Emit-CleanEvent @{ type = 'item'; id = $id; label = $targetName; status = 'skipped'; message = 'Already clean'; sizeMB = 0 }
            continue
        }

        $locked = Remove-OmniCleanTarget $target
        $processed++
        $remainingMB = Get-OmniCleanTargetSizeMB $target
        $remainingPaths = @(Get-OmniCleanTargetPaths $target)
        $verState = if ($remainingPaths.Count -eq 0) { 'GONE' } elseif ($remainingMB -le 0) { 'EMPTY_DIR' } else { 'REMAINING' }
        $reclaimedEst = [math]::Round([math]::Max(0, $sizeMB - $remainingMB), 2)

        if ($verState -eq 'REMAINING') {
            $lockHint = if ($target.id -eq 'win_update') { 'locked by Windows Update' } elseif ($locked -gt 0) { "$locked in use" } else { 'in use' }
            $msg = "Cleaned $reclaimedEst MB ($remainingMB MB remaining, $lockHint)"
            Log "[PARTIAL] ${targetName}: $msg"
            Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $targetName; status = 'done'; detail = $msg }
            Emit-CleanEvent @{ type = 'item'; id = $id; label = $targetName; status = 'ok'; message = $msg; sizeMB = $sizeMB; remainingMB = $remainingMB; verification = $verState }
        } else {
            $msg = "Cleaned $reclaimedEst MB (0 MB remaining)"
            Log "[OK] ${targetName}: $msg"
            Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $targetName; status = 'done'; detail = $msg }
            Emit-CleanEvent @{ type = 'item'; id = $id; label = $targetName; status = 'ok'; message = $msg; sizeMB = $sizeMB; remainingMB = 0; verification = $verState }
        }
    } catch {
        $failed++
        $errMsg = $_.Exception.Message
        Log "[FAILED] ${targetName}: $errMsg"
        Emit-CleanEvent @{ type = 'progress'; step = $step; total = $requested.Count; label = $targetName; status = 'done'; detail = $errMsg }
        Emit-CleanEvent @{ type = 'item'; id = $id; label = $targetName; status = 'failed'; message = $errMsg }
    }
}

if ($DryRun) {
    Log "Dry run finished: $processed category(ies) inspected, nothing was deleted."
    Emit-CleanEvent @{ type = 'done'; success = ($failed -eq 0); dryRun = $true; total = $requested.Count; processed = $processed; failed = $failed; freedMB = 0 }
    exit 0
}

$freedMB = 0
$currentFreeGB = 0
try {
    $afterFree = (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$activeDrive'").FreeSpace
    if ($beforeFree -ne $null -and $afterFree -ne $null) {
        $freedMB = [math]::Round([math]::Max(0, ($afterFree - $beforeFree)) / 1MB, 2)
    }
    $currentFreeGB = [math]::Round($afterFree / 1GB, 2)
} catch { }
Log "Optimization finished: $processed/$($requested.Count) categories processed, freed $freedMB MB. Current ${activeDrive} free space: $currentFreeGB GB."
Emit-CleanEvent @{ type = 'done'; success = ($failed -eq 0); dryRun = $false; total = $requested.Count; processed = $processed; failed = $failed; freedMB = $freedMB; freeGB = $currentFreeGB }

if ($failed -gt 0) {
    Log "[ERROR] $failed category(ies) failed."
    exit 1
}
exit 0
