# build-deblot-taxonomy.ps1 - Generates debloat.json from the Win11Debloat reference.
#
# Run once (or when the reference is re-synced) to regenerate debloat.json:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-deblot-taxonomy.ps1
#
# The output is checked into the repo so the app never depends on the
# reference checkout at build or run time.

param(
    [string]$ReferenceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) '.scratch\ref\Win11Debloat'),
    [string]$OutputPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'debloat.json')
)

$ErrorActionPreference = 'Stop'

$featuresPath = Join-Path $ReferenceRoot 'Config\Features.json'
$appsPath = Join-Path $ReferenceRoot 'Config\Apps.json'
$regfilesPath = Join-Path $ReferenceRoot 'Regfiles'

foreach ($p in @($featuresPath, $appsPath, $regfilesPath)) {
    if (-not (Test-Path -LiteralPath $p)) {
        throw "Reference file not found: $p"
    }
}

$refFeatures = Get-Content -LiteralPath $featuresPath -Raw -Encoding UTF8 | ConvertFrom-Json
$refApps = Get-Content -LiteralPath $appsPath -Raw -Encoding UTF8 | ConvertFrom-Json

# ---------------------------------------------------------------------------
# Categories. Names are the display labels; ids are stable and snake_case so
# they can be used as API allowlist entries.
# ---------------------------------------------------------------------------
$categoryOrder = @(
    [PSCustomObject]@{ id = 'privacy';        name = 'Privacy & Suggested Content' }
    [PSCustomObject]@{ id = 'apps';           name = 'App Removal' }
    [PSCustomObject]@{ id = 'ai';             name = 'AI & Copilot' }
    [PSCustomObject]@{ id = 'start_menu';     name = 'Start Menu & Search' }
    [PSCustomObject]@{ id = 'taskbar';        name = 'Taskbar' }
    [PSCustomObject]@{ id = 'explorer';       name = 'File Explorer' }
    [PSCustomObject]@{ id = 'appearance';     name = 'Appearance' }
    [PSCustomObject]@{ id = 'system';         name = 'System' }
    [PSCustomObject]@{ id = 'gaming';         name = 'Gaming' }
    [PSCustomObject]@{ id = 'multitasking';   name = 'Multi-tasking' }
    [PSCustomObject]@{ id = 'windows_update'; name = 'Windows Update' }
    [PSCustomObject]@{ id = 'other';          name = 'Other' }
)

# Map the reference category names onto our stable ids.
$categoryIdByRefName = @{}
foreach ($c in $categoryOrder) { $categoryIdByRefName[$c.name] = $c.id }

# ---------------------------------------------------------------------------
# Feature selection.
#
# Only "debloat"-shaped changes are exposed. Purely cosmetic or environment
# preferences (taskbar alignment, Alt-Tab tab counts, Start layout, Explorer
# launch folder, dark mode, transparency) are deliberately excluded: they
# change how the machine looks rather than removing bloat, and several of them
# are mutually exclusive groups that would need their own UI to be safe.
# ---------------------------------------------------------------------------
$excludedFeatures = @{
    'EnableDarkMode'                = $true
    'DisableTransparency'           = $true
    'DisableAnimations'             = $true
    'RevertContextMenu'             = $true
    'TaskbarAlignLeft'              = $true
    'HideSearchTb'                  = $true
    'ShowSearchIconTb'              = $true
    'ShowSearchLabelTb'             = $true
    'ShowSearchBoxTb'               = $true
    'HideTaskview'                  = $true
    'HideChat'                      = $true
    'EnableEndTask'                 = $true
    'EnableLastActiveClick'         = $true
    'CombineTaskbarAlways'          = $true
    'CombineMMTaskbarAlways'        = $true
    'CombineTaskbarWhenFull'        = $true
    'CombineMMTaskbarWhenFull'      = $true
    'CombineTaskbarNever'           = $true
    'CombineMMTaskbarNever'         = $true
    'MMTaskbarModeAll'              = $true
    'MMTaskbarModeMainActive'       = $true
    'MMTaskbarModeActive'           = $true
    'ExplorerToHome'                = $true
    'ExplorerToThisPC'              = $true
    'ExplorerToDownloads'           = $true
    'ExplorerToOneDrive'            = $true
    'ShowKnownFileExt'              = $true
    'ShowHiddenFolders'             = $true
    'HideDupliDrive'                = $true
    'HideHome'                      = $true
    'HideGallery'                   = $true
    'HideOnedrive'                  = $true
    'Hide3dObjects'                 = $true
    'HideMusic'                     = $true
    'AddFoldersToThisPC'            = $true
    'HideIncludeInLibrary'          = $true
    'HideGiveAccessTo'              = $true
    'HideShare'                     = $true
    'ShowDriveLettersFirst'         = $true
    'ShowDriveLettersLast'          = $true
    'ShowNetworkDriveLettersFirst'  = $true
    'HideDriveLetters'              = $true
    'StartAllAppsCategory'          = $true
    'StartAllAppsGrid'              = $true
    'StartAllAppsList'              = $true
    'DisableBraveBloat'             = $true
    'DisableMouseAcceleration'      = $true
    'DisableStickyKeys'             = $true
    'DisableGameBarIntegration'     = $true
    'DisableStartWebView2'          = $true
    'DisableSuggestions'            = $true
    'DisableSettingsHome'           = $true
    'DisableClickToDo'              = $true
}

# Human-readable labels for the features we do expose.
$featureLabels = @{
    'DisableTelemetry'                 = 'Disable Telemetry & Activity Tracking'
    'DisableNotifications'             = 'Disable Notifications'
    'DisableLocationServices'          = 'Disable Location Services'
    'DisableFindMyDevice'              = 'Disable Find My Device'
    'DisableLockscreenTips'            = 'Disable Lock Screen Tips'
    'DisableEdgeAds'                   = 'Disable Edge Ads & Suggestions'
    'DisableCopilot'                   = 'Disable Copilot'
    'DisableRecall'                    = 'Disable AI Recall'
    'DisableAISvcAutoStart'            = 'Disable AI Service Auto-Start'
    'DisableEdgeAI'                    = 'Disable Edge AI Features'
    'DisableChromeAI'                  = 'Disable Chrome AI Features'
    'DisablePaintAI'                   = 'Disable Paint AI Features'
    'DisableNotepadAI'                 = 'Disable Notepad AI Features'
    'DisableDVR'                       = 'Disable DVR (Game Bar Recording)'
    'DisableStartRecommended'          = 'Disable "Recommended" in Start Menu'
    'DisableStartAllApps'              = 'Disable All Apps List in Start Menu'
    'DisableStartPhoneLink'            = 'Disable Phone Link in Start Menu'
    'DisableBing'                      = 'Disable Bing Web Search in Start Menu'
    'DisableSettings365Ads'            = 'Disable Ads in Settings'
    'DisableSnapAssist'                = 'Disable Snap Assist'
    'DisableSnapLayouts'               = 'Disable Snap Layouts'
    'DisableWindowSnapping'            = 'Disable Window Snapping'
    'HideTabsInAltTab'                 = 'Hide Tabs in Alt+Tab'
    'DisableStorageSense'              = 'Disable Storage Sense'
    'DisableStartupDelay'              = 'Disable Startup Delay'
    'DisableFastStartup'               = 'Disable Fast Startup'
    'DisableBitlockerAutoEncryption'   = 'Disable BitLocker Auto-Encryption'
    'DisableModernStandbyNetworking'   = 'Disable Modern Standby Networking'
    'DisableUpdateASAP'                = 'Disable "Get Updates As Soon As Possible"'
    'PreventUpdateAutoReboot'          = 'Prevent Automatic Restart During Updates'
    'DisableDriverUpdates'             = 'Disable Windows Driver Updates'
    'DisableDeliveryOptimization'      = 'Disable Delivery Optimization (P2P)'
    'DisableDeviceAutoAppDownload'     = 'Disable Automatic App Download from Store'
}

# ---------------------------------------------------------------------------
# Build the feature list.
# ---------------------------------------------------------------------------
$features = New-Object System.Collections.Generic.List[object]

foreach ($f in $refFeatures.Features) {
    $id = [string]$f.FeatureId
    if ([string]::IsNullOrWhiteSpace($id)) { continue }
    if ($excludedFeatures.ContainsKey($id)) { continue }
    if ([string]::IsNullOrWhiteSpace([string]$f.RegistryKey)) { continue }

    $refCategory = [string]$f.Category
    $categoryId = if ($categoryIdByRefName.ContainsKey($refCategory)) {
        $categoryIdByRefName[$refCategory]
    } else {
        'other'
    }

    $label = if ($featureLabels.ContainsKey($id)) {
        $featureLabels[$id]
    } else {
        # Turn "DisableSomeThing" into "Disable Some Thing".
        ($id -replace '([a-z0-9])([A-Z])', '$1 $2')
    }

    $features.Add([PSCustomObject]@{
        id            = ($id -creplace '([a-z0-9])([A-Z])', '$1_$2').ToLowerInvariant()
        featureId     = $id
        label         = $label
        category      = $categoryId
        regFile       = [string]$f.RegistryKey
        undoRegFile   = [string]$f.RegistryUndoKey
        requiresAdmin = $true
        minBuild      = if ($f.MinVersion) { [int]$f.MinVersion } else { 0 }
        maxBuild      = if ($f.MaxVersion) { [int]$f.MaxVersion } else { 0 }
    })
}

# ---------------------------------------------------------------------------
# Build the app list. Apps are grouped by their recommendation tier so the UI
# can offer "safe" and "recommended" presets.
# ---------------------------------------------------------------------------
$appLabels = @{
    'Microsoft.BingNews'                    = 'Microsoft News'
    'Microsoft.BingWeather'                 = 'Microsoft Weather'
    'Microsoft.BingSports'                  = 'Microsoft Sports'
    'Microsoft.BingFinance'                 = 'Microsoft Money'
    'Microsoft.BingFoodAndDrink'            = 'Microsoft Food & Drink'
    'Microsoft.BingHealthAndFitness'        = 'Microsoft Health & Fitness'
    'Microsoft.BingTravel'                  = 'Microsoft Travel'
    'Microsoft.BingRewards'                 = 'Microsoft Rewards'
    'Clipchamp.Clipchamp'                   = 'Clipchamp'
    'Microsoft.3DBuilder'                   = '3D Builder'
    'Microsoft.MixedReality.Portal'         = 'Mixed Reality Portal'
    'Microsoft.MicrosoftSolitaireCollection' = 'Microsoft Solitaire Collection'
    'Microsoft.YourPhone'                   = 'Phone Link'
    'MicrosoftTeams'                        = 'Microsoft Teams (personal)'
    'Microsoft.GetHelp'                     = 'Get Help'
    'Microsoft.Getstarted'                  = 'Microsoft Tips'
    'Microsoft.MicrosoftOfficeHub'          = 'Microsoft Office Hub'
    'Microsoft.MicrosoftPowerToys'          = 'Microsoft PowerToys'
    'Microsoft.WindowsFeedbackHub'          = 'Feedback Hub'
    'Microsoft.Todos'                       = 'Microsoft To Do'
    'Microsoft.People'                      = 'Microsoft People'
    'Microsoft.MicrosoftStickyNotes'        = 'Sticky Notes'
    'Microsoft.OneNote'                     = 'OneNote (Sticky Notes edition)'
    'Microsoft.549981C3F5F10'               = 'Cortana'
    'MicrosoftWindows.Client.WebExperience' = 'Widgets'
    'Microsoft.BingSearch'                  = 'Microsoft Bing Search'
    'Microsoft.Copilot'                     = 'Microsoft Copilot'
    'XP9CXNGPPJ97XX'                       = 'Microsoft Copilot (preview)'
    'Microsoft.XboxGameOverlay'             = 'Xbox Game Bar Overlay'
    'Microsoft.XboxGamingOverlay'           = 'Xbox Game Bar'
    'Microsoft.GamingApp'                   = 'Xbox Gaming Companion'
    'Microsoft.XboxIdentityProvider'        = 'Xbox Identity Provider'
    'Microsoft.XboxSpeechToTextOverlay'     = 'Xbox Speech To Text'
    'Microsoft.XboxLiveReporting'           = 'Xbox Live Reporting'
    'Microsoft.XboxGameChat'                = 'Xbox Game Chat'
    'Microsoft.StartExperiencesApp'         = 'Windows Spotlight / Start Experience'
    'Microsoft.WindowsCamera'               = 'Windows Camera'
    'Microsoft.WindowsMaps'                 = 'Windows Maps'
    'Microsoft.WindowsSoundRecorder'        = 'Windows Sound Recorder'
    'Microsoft.Photos'                      = 'Microsoft Photos'
    'Microsoft.Print3D'                     = 'Print 3D'
    'Microsoft.3DViewer'                    = '3D Viewer'
    'Microsoft.SkypeApp'                    = 'Skype'
    'Microsoft.ZuneMusic'                   = 'Media Player / Groove Music'
    'Microsoft.ZuneVideo'                   = 'Films & TV'
    'Microsoft.ZunePhotoGallery'            = 'Microsoft Photos (legacy)'
    'Microsoft.ADSCMicrosoftClient'         = 'Windows Feedback Hub'
    'Microsoft.Windows.AIHub'               = 'Microsoft AI Hub'
    'Microsoft.Microsoft3DViewer'           = '3D Viewer'
    'Microsoft.MicrosoftJournal'            = 'Microsoft Journal'
    'Microsoft.Messaging'                   = 'Microsoft Messaging'
    'Microsoft.OneConnect'                  = 'Microsoft 365 Connect'
    'Microsoft.PowerBIForWindows'           = 'Microsoft Power BI for Windows'
    'Microsoft.Office.OneNote'              = 'OneNote (Office)'
    'Microsoft.XboxApp'                     = 'Xbox App'
    'MicrosoftCorporationII.MicrosoftFamily' = 'Microsoft Family'
    'MicrosoftCorporationII.QuickAssist'   = 'Quick Assist'
    'MicrosoftWindows.CrossDevice'          = 'Windows Cross Device'
    'Microsoft.windowscommunicationsapps'   = 'Windows Communications Apps'
    'MSTeams'                              = 'Microsoft Teams'
}

$apps = New-Object System.Collections.Generic.List[object]
foreach ($a in $refApps.Apps) {
    $rawIds = @($a.AppId | Where-Object { $_ -is [string] -and -not [string]::IsNullOrWhiteSpace($_) })
    if ($rawIds.Count -eq 0) { continue }

    # Prefer the canonical-looking id as the display key.
    $primary = $rawIds | Where-Object { $_ -notmatch '^[A-Z0-9]{12,}$' } | Select-Object -First 1
    if (-not $primary) { $primary = $rawIds[0] }

    $recommendation = [string]$a.Recommendation
    $tier = switch ($recommendation) {
        'safe'            { 'safe' }
        'recommended'     { 'recommended' }
        'not-recommended' { 'advanced' }
        default           { 'recommended' }
    }

    # The publisher segment of a package id is the part before the last dot.
    # "Microsoft.BingTranslator" -> publisher "Microsoft", name "BingTranslator".
    $publisher = ''
    $packageName = $primary
    if ($primary -match '^(.+)\.([^.]+)$') {
        $publisher = $Matches[1]
        $packageName = $Matches[2]
    }

    # A third-party publisher means the app was installed by the user, not
    # shipped with Windows. Removing those is a separate, riskier decision
    # than clearing out preinstalled bloat, so they are never auto-selected
    # and never land in the "safe" tier.
    #
    # The publisher segment is not always the vendor: some Microsoft packages
    # use their product as the prefix ("Clipchamp.Clipchamp",
    # "Microsoft.Office.OneNote"). So the check is "does the id start with a
    # known Microsoft-ish prefix" rather than an exact publisher match.
    $firstSegment = ($primary -split '\.')[0]
    $isThirdParty = $firstSegment -notmatch '^(Microsoft|MicrosoftWindows|MicrosoftCorporationII|Clipchamp|Windows|MSTeams|MicrosoftTeams)$' -and
        $firstSegment -notmatch '^\d+MICRO'

    if ($isThirdParty) {
        $tier = 'thirdparty'
    }

    $label = if ($appLabels.ContainsKey($primary)) {
        $appLabels[$primary]
    } else {
        # Split CamelCase into words, keeping digits and known short acronyms
        # (3D, AI, PC, TV, HD) glued to the word they belong to.
        $name = $packageName
        $name = $name -creplace '([A-Z]+)([A-Z][a-z])', '$1 $2'
        $name = $name -creplace '([a-z0-9])([A-Z])', '$1 $2'
        # "Microsoft3DViewer" -> "Microsoft 3D Viewer": a digit run is a word
        # of its own and the capital after it starts the next word.
        $name = $name -replace '([A-Za-z])(\d+)([A-Z])', '$1 $2 $3'
        $name = $name -replace '([A-Za-z])(\d+)$', '$1 $2'
        $name = $name -replace '[^A-Za-z0-9 ]', ' '
        $name = ($name -replace '\s+', ' ').Trim()
        if ($name) { $name } else { $primary }
    }

    $apps.Add([PSCustomObject]@{
        id            = $primary
        appIds        = @($rawIds)
        label         = $label
        tier          = $tier
        removalMethod = if ([string]$a.RemovalMethod -eq 'WinGet') { 'WinGet' } else { 'Appx' }
        default       = [bool]$a.SelectedByDefault
        publisher     = $publisher
        thirdParty    = [bool]$isThirdParty
    })
}

# ---------------------------------------------------------------------------
# Assemble and write.
# ---------------------------------------------------------------------------
$doc = [PSCustomObject]@{
    Version    = '1.0'
    Source     = 'https://github.com/Raphire/Win11Debloat'
    Categories = @($categoryOrder)
    Features   = $features.ToArray()
    Apps       = $apps.ToArray()
}

$json = $doc | ConvertTo-Json -Depth 6
[System.IO.File]::WriteAllText($OutputPath, $json, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Wrote $OutputPath"
Write-Host ("  features: {0}" -f $features.Count)
Write-Host ("  apps:     {0}" -f $apps.Count)
