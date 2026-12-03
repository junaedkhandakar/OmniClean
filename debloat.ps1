# debloat.ps1 - Windows debloat engine.
#
# Applies the debloat features and app removals described in debloat.json.
# Can be run from server.js, from the native engine, or manually.
#
# IMPORTANT: -Features and -Apps each receive a single comma-separated string.
# powershell.exe -File binds each CLI argument as a scalar, so a [string[]]
# parameter would arrive as ONE element ("a,b") and every -contains check would
# fail. Splitting here is what makes the apply action actually work.
#
# IMPORTANT: -ProgressFile receives the path of a file that the caller tails
# for live progress. The engine writes one JSON object per line:
#   {"type":"progress","step":3,"total":12,"label":"...","status":"running"}
#   {"type":"item","kind":"feature|app","id":"...","label":"...","status":"ok|failed|skipped","message":"..."}
#   {"type":"done","success":true,...}
# The console ALSO prints the same JSON lines, so a caller that only reads
# stdout gets identical information. Progress is reported per item, so the
# UI's progress bar tracks real work rather than a log tail.

param(
    [string]$Features = "",
    [string]$Apps = "",
    [switch]$DryRun,
    [switch]$Undo,
    # Path for the live progress file. Optional; stdout is always used too.
    [string]$ProgressFile = "",
    # Comma-separated ids of features whose registry change must NOT be
    # applied (used internally to record skips).
    [string]$ExcludeFeatures = ""
)

$ErrorActionPreference = "Stop"

$script:Root = $PSScriptRoot
$script:TaxonomyPath = Join-Path $script:Root 'debloat.json'
$script:RegfilesDir = Join-Path $script:Root 'regfiles'

# ---- progress plumbing ----------------------------------------------------

$script:ProgressPath = $ProgressFile
$script:ProgressWriter = $null
if ($ProgressFile) {
    try {
        $dir = Split-Path -Parent $ProgressFile
        if ($dir -and -not (Test-Path -LiteralPath $dir)) {
            New-Item -ItemType Directory -Force -Path $dir | Out-Null
        }
        # Truncate any previous run's progress.
        [System.IO.File]::WriteAllText($ProgressFile, '')
        $script:ProgressWriter = New-Object System.IO.StreamWriter($ProgressFile, $true)
        $script:ProgressWriter.AutoFlush = $true
    } catch {
        $script:ProgressWriter = $null
    }
}

function Write-ProgressEvent {
    param([hashtable]$Data)

    $json = $Data | ConvertTo-Json -Compress -Depth 5

    if ($script:ProgressWriter) {
        try {
            $script:ProgressWriter.WriteLine($json)
        } catch {
            # A broken progress pipe must never abort the debloat run.
        }
    }

    # stdout carries the same events so a caller reading only stdout gets
    # structured progress instead of having to parse free text.
    Write-Output $json
}

function Close-ProgressStream {
    if ($script:ProgressWriter) {
        try { $script:ProgressWriter.Flush(); $script:ProgressWriter.Close() } catch { }
        $script:ProgressWriter = $null
    }
}

# ---- helpers --------------------------------------------------------------

function Get-CurrentWindowsBuild {
    try {
        $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
        return [int]$os.BuildNumber
    } catch {
        return [int]([System.Environment]::OSVersion.Version.Build)
    }
}

function Test-IsAdmin {
    try {
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $principal = New-Object Security.Principal.WindowsPrincipal($identity)
        return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    } catch {
        return $false
    }
}

# Resolve the target user hive so per-user registry settings land in the
# profile of the user running the app, not whatever account the process
# happens to be impersonating.
function Get-CurrentUserSid {
    try {
        return ([Security.Principal.WindowsIdentity]::GetCurrent()).User.Value
    } catch {
        return $null
    }
}

function Invoke-RegFileImport {
    param(
        [string]$RegFilePath,
        [string]$TargetUserSid
    )

    if (-not (Test-Path -LiteralPath $RegFilePath)) {
        throw "Registry file not found: $RegFilePath"
    }

    # reg.exe reads the file itself, so HKCU\... entries land in the hive of
    # the account that owns the profile. When we are elevated but a different
    # user owns the profile, the file's HKCU keys would land in the admin's
    # hive instead - so the HKCU parts are rewritten to the target SID.
    $content = Get-Content -LiteralPath $RegFilePath -Raw -Encoding UTF8
    $tempFile = [System.IO.Path]::GetTempFileName()

    try {
        if ($TargetUserSid) {
            $content = $content -replace 'HKEY_CURRENT_USER', "HKEY_USERS\$TargetUserSid"
        }
        [System.IO.File]::WriteAllText($tempFile, $content, (New-Object System.Text.UTF8Encoding($false)))

        $output = & reg.exe import $tempFile 2>&1
        $exitCode = $LASTEXITCODE

        if ($exitCode -ne 0) {
            $text = ($output | Out-String).Trim()
            throw "reg.exe import failed (exit $exitCode): $text"
        }
        return $true
    } finally {
        Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
    }
}

# ---- taxonomy loading -----------------------------------------------------

if (-not (Test-Path -LiteralPath $script:TaxonomyPath)) {
    Write-Output (@{ type = 'done'; success = $false; error = "debloat.json not found" } | ConvertTo-Json -Compress)
    exit 2
}

$taxonomy = Get-Content -LiteralPath $script:TaxonomyPath -Raw -Encoding UTF8 | ConvertFrom-Json

$featureById = @{}
foreach ($f in $taxonomy.Features) { $featureById[[string]$f.id] = $f }
$appById = @{}
foreach ($a in $taxonomy.Apps) { $appById[[string]$a.id] = $a }

$requestedFeatures = @($Features -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$requestedApps = @($Apps -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$excludedFeatures = @($ExcludeFeatures -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$unknown = @($requestedFeatures | Where-Object { -not $featureById.ContainsKey($_) })
if ($unknown.Count -gt 0) {
    Write-Output (@{ type = 'done'; success = $false; error = "Unknown feature id(s): $($unknown -join ', ')" } | ConvertTo-Json -Compress)
    exit 2
}

$unknownApps = @($requestedApps | Where-Object { -not $appById.ContainsKey($_) })
if ($unknownApps.Count -gt 0) {
    Write-Output (@{ type = 'done'; success = $false; error = "Unknown app id(s): $($unknownApps -join ', ')" } | ConvertTo-Json -Compress)
    exit 2
}

if ($requestedFeatures.Count -eq 0 -and $requestedApps.Count -eq 0) {
    Write-Output (@{ type = 'done'; success = $false; error = 'No features or apps requested' } | ConvertTo-Json -Compress)
    exit 2
}

# ---- run context ----------------------------------------------------------

$build = Get-CurrentWindowsBuild
$isAdmin = Test-IsAdmin
$userSid = Get-CurrentUserSid
$mode = if ($DryRun) { 'dryrun' } else { 'live' }
$direction = if ($Undo) { 'undo' } else { 'apply' }

# Each requested feature or app is one step in the progress bar. Registry
# backups are an extra leading step so the total reflects the real work.
$needsBackup = $false
if (-not $Undo) {
    foreach ($fid in $requestedFeatures) {
        if ($featureById[$fid].regFile) { $needsBackup = $true; break }
    }
}

$totalSteps = $requestedFeatures.Count + $requestedApps.Count
if ($needsBackup -and -not $DryRun) { $totalSteps++ }

Write-ProgressEvent @{
    type    = 'start'
    mode    = $mode
    undo    = [bool]$Undo
    build   = $build
    admin   = $isAdmin
    total   = $totalSteps
    features = $requestedFeatures.Count
    apps    = $requestedApps.Count
}

$step = 0
$failures = 0
$skipped = 0
$succeeded = 0
$backupPath = $null

try {
    # ---- Phase 1: registry backup -----------------------------------------
    if ($needsBackup -and -not $DryRun) {
        $step++
        Write-ProgressEvent @{
            type = 'progress'; step = $step; total = $totalSteps
            label = 'Creating registry backup'; status = 'running'
        }

        try {
            $backupDir = Join-Path $env:LOCALAPPDATA 'OmniClean\backups'
            if (-not (Test-Path -LiteralPath $backupDir)) {
                New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
            }
            $stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
            $backupPath = Join-Path $backupDir "debloat-$stamp.reg"

            # Export the keys the selected features touch, so a failed run can
            # be rolled back by the user.
            $hive = Join-Path $backupDir "debloat-$stamp-hive.reg"
            & reg.exe export 'HKCU\Software\Microsoft\Windows\CurrentVersion' $hive /y | Out-Null
            & reg.exe export 'HKLM\SOFTWARE\Policies' $hive /y 2>$null | Out-Null

            Copy-Item -LiteralPath $hive -Destination $backupPath -Force
            Remove-Item -LiteralPath $hive -Force -ErrorAction SilentlyContinue

            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = 'Creating registry backup'; status = 'done'
                detail = $backupPath
            }
        } catch {
            $failures++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = 'Creating registry backup'; status = 'failed'
                detail = $_.Exception.Message
            }
        }
    }

    # ---- Phase 2: registry-backed features --------------------------------
    foreach ($fid in $requestedFeatures) {
        $step++
        $feature = $featureById[$fid]
        $label = [string]$feature.label

        if ($excludedFeatures -contains $fid) {
            $skipped++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'skipped'; detail = 'Excluded'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'skipped'; message = 'Excluded'
            }
            continue
        }

        # Build-range guard: a tweak for Windows 10 can break Windows 11.
        $minBuild = [int]$feature.minBuild
        $maxBuild = [int]$feature.maxBuild
        if (($minBuild -gt 0 -and $build -lt $minBuild) -or ($maxBuild -gt 0 -and $build -gt $maxBuild)) {
            $skipped++
            $range = if ($minBuild -gt 0 -and $maxBuild -gt 0) { "build $minBuild-$maxBuild" }
                     elseif ($minBuild -gt 0) { "build $minBuild or newer" }
                     else { "build $maxBuild or older" }
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'skipped'; detail = "Requires $range"
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'skipped'; message = "Requires $range"
            }
            continue
        }

        # Admin-only features cannot be applied without elevation. In a dry
        # run we still preview them, so the user can see exactly what a
        # privileged run would do.
        if ($feature.requiresAdmin -and -not $isAdmin -and -not $DryRun) {
            $skipped++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'skipped'; detail = 'Administrator rights required'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'skipped'; message = 'Administrator rights required'
            }
            continue
        }

        $regFileName = if ($Undo) { [string]$feature.undoRegFile } else { [string]$feature.regFile }
        if ([string]::IsNullOrWhiteSpace($regFileName)) {
            $skipped++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'skipped'; detail = 'No undo data available'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'skipped'; message = 'No undo data available'
            }
            continue
        }

        Write-ProgressEvent @{
            type = 'progress'; step = $step; total = $totalSteps
            label = $label; status = 'running'
        }

        if ($DryRun) {
            $succeeded++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'done'; detail = 'Would apply'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'ok'; message = 'Would apply'
            }
            continue
        }

        try {
            $regPath = Join-Path $script:RegfilesDir $regFileName
            Invoke-RegFileImport -RegFilePath $regPath -TargetUserSid $userSid | Out-Null
            $succeeded++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'done'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'ok'; message = 'Applied'
            }
        } catch {
            $failures++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'failed'; detail = $_.Exception.Message
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'feature'; id = $fid; label = $label
                status = 'failed'; message = $_.Exception.Message
            }
        }
    }

    # ---- Phase 3: app removals --------------------------------------------
    foreach ($aid in $requestedApps) {
        $step++
        $app = $appById[$aid]
        $label = [string]$app.label

        Write-ProgressEvent @{
            type = 'progress'; step = $step; total = $totalSteps
            label = $label; status = 'running'
        }

        if ($DryRun) {
            $succeeded++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'done'; detail = 'Would remove'
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'app'; id = $aid; label = $label
                status = 'ok'; message = 'Would remove'
            }
            continue
        }

        try {
            $removed = 0
            $errors = New-Object System.Collections.Generic.List[string]

            foreach ($appId in @($app.appIds)) {
                try {
                    # Remove the package for the current user, and the
                    # provisioned package so it is not reinstalled on the
                    # next Windows Update.
                    $packages = @(Get-AppxPackage -Name "*$appId*" -ErrorAction SilentlyContinue)
                    foreach ($pkg in $packages) {
                        try {
                            Remove-AppxPackage -Package $pkg.PackageFullName -ErrorAction Stop
                            $removed++
                        } catch {
                            $errors.Add("$appId : $($_.Exception.Message)")
                        }
                    }

                    $provisioned = @(Get-AppxProvisionedPackage -Online -ErrorAction SilentlyContinue |
                        Where-Object { $_.DisplayName -like "*$appId*" -or $_.PackageName -like "*$appId*" })
                    foreach ($pkg in $provisioned) {
                        try {
                            Remove-ProvisionedAppxPackage -Online -PackageName $pkg.PackageName -AllUsers -ErrorAction Stop | Out-Null
                            $removed++
                        } catch {
                            # Provisioned removal needs elevation; a failure
                            # here is not fatal because the user package is
                            # already gone.
                            $errors.Add("$appId (provisioned) : $($_.Exception.Message)")
                        }
                    }
                } catch {
                    $errors.Add("$appId : $($_.Exception.Message)")
                }
            }

            if ($removed -gt 0) {
                $succeeded++
                Write-ProgressEvent @{
                    type = 'progress'; step = $step; total = $totalSteps
                    label = $label; status = 'done'; detail = "$removed package(s) removed"
                }
                Write-ProgressEvent @{
                    type = 'item'; kind = 'app'; id = $aid; label = $label
                    status = 'ok'; message = "$removed package(s) removed"
                }
            } elseif ($errors.Count -gt 0) {
                $failures++
                $message = ($errors | Select-Object -First 1)
                Write-ProgressEvent @{
                    type = 'progress'; step = $step; total = $totalSteps
                    label = $label; status = 'failed'; detail = $message
                }
                Write-ProgressEvent @{
                    type = 'item'; kind = 'app'; id = $aid; label = $label
                    status = 'failed'; message = $message
                }
            } else {
                # The app was not installed - that is a success, not a failure.
                $succeeded++
                Write-ProgressEvent @{
                    type = 'progress'; step = $step; total = $totalSteps
                    label = $label; status = 'done'; detail = 'Not installed'
                }
                Write-ProgressEvent @{
                    type = 'item'; kind = 'app'; id = $aid; label = $label
                    status = 'ok'; message = 'Not installed'
                }
            }
        } catch {
            $failures++
            Write-ProgressEvent @{
                type = 'progress'; step = $step; total = $totalSteps
                label = $label; status = 'failed'; detail = $_.Exception.Message
            }
            Write-ProgressEvent @{
                type = 'item'; kind = 'app'; id = $aid; label = $label
                status = 'failed'; message = $_.Exception.Message
            }
        }
    }

    # ---- Summary -----------------------------------------------------------
    Write-ProgressEvent @{
        type = 'done'
        success = ($failures -eq 0)
        mode = $mode
        undo = [bool]$Undo
        applied = $succeeded
        failed = $failures
        skipped = $skipped
        total = $totalSteps
        backup = $backupPath
    }

    if ($failures -gt 0) { exit 1 }
    exit 0
} finally {
    Close-ProgressStream
}
