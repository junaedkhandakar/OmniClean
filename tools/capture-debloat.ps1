# Drives the native OmniClean debloater UI and captures the progress bar.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\capture-debloat.ps1
#
# It launches OmniClean.exe, opens the Windows Debloater tab, clicks
# "Preview Debloat", confirms the dialog, and captures the window while the
# progress bar is running.

param(
    [string]$OutPath = ".scratch\debloat-native.png",
    [string]$ProgressPath = ".scratch\debloat-progress.png",
    [int]$SettleSeconds = 10
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class DebloatCapture {
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
'@

# The app is Per-Monitor V2 aware, so the window has to be measured by a
# DPI-aware caller or the capture comes back at half size.
[void][DebloatCapture]::SetProcessDpiAwarenessContext([IntPtr](-4))

$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'OmniClean.exe'

Get-Process OmniClean -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 800

Start-Process -FilePath $exe -WorkingDirectory $repo | Out-Null
Start-Sleep -Seconds 6

$root = [System.Windows.Automation.AutomationElement]::RootElement

# Find the app window through the process main-window handle, the same way
# capture-window.ps1 does - the WPF window's automation class name is not
# stable enough to match on.
$process = Get-Process OmniClean -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $process) { throw 'OmniClean process not found' }

$window = $null
for ($i = 0; $i -lt 30 -and -not $window; $i++) {
    Start-Sleep -Milliseconds 500
    $process.Refresh()
    if ($process.MainWindowHandle -ne 0) {
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    }
}
if (-not $window) { throw 'OmniClean window not found' }

function Find-ByName([string]$name) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

# The styled buttons expose an empty accessible Name - the visible label is a
# child TextBlock - so they can only be targeted through their AutomationId,
# which WPF derives from the XAML x:Name.
function Find-ByAutomationId([string]$automationId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Invoke-Element($element) {
    # InvokePattern is the only one that reliably raises a WPF Button's
    # Click handler. A Button also advertises TogglePattern, and toggling it
    # silently does nothing to the click - so Toggle is never used here.
    try {
        $invoke = $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        return
    } catch { }

    # SelectionItemPattern is the fallback for a TabItem.
    try {
        $select = $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $select.Select()
        return
    } catch { }

    # Fall back to a physical click at the element's centre, which works for
    # the Win32 MessageBox buttons that expose no usable pattern.
    try {
        $rect = $element.Current.BoundingRectangle
        if ($rect.Width -gt 0 -and $rect.Height -gt 0) {
            $x = [int]($rect.X + $rect.Width / 2)
            $y = [int]($rect.Y + $rect.Height / 2)
            Add-Type -Name 'Win32Mouse' -Namespace 'Native' -MemberDefinition @'
[DllImport("user32.dll")]
public static extern bool SetCursorPos(int X, int Y);
[DllImport("user32.dll")]
public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, int dwExtraInfo);
'@ -ErrorAction SilentlyContinue
            [Native.Win32Mouse]::SetCursorPos($x, $y)
            Start-Sleep -Milliseconds 200
            [Native.Win32Mouse]::mouse_event(0x02, 0, 0, 0, 0)
            [Native.Win32Mouse]::mouse_event(0x04, 0, 0, 0, 0)
            return
        }
    } catch { }

    throw "Could not invoke element: $($element.Current.Name)"
}

# Grabs the app window off the screen. PrintWindow is not used here because
# the progress bar has to be captured while it is actually animating.
function Save-Screenshot([string]$path) {
    $rect = $window.Current.BoundingRectangle
    $width = [int]$rect.Width
    $height = [int]$rect.Height
    if ($width -le 0 -or $height -le 0) { throw 'Window has no visible bounds' }

    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.X, $rect.Y, 0, 0, $bitmap.Size)

    $outFull = [System.IO.Path]::GetFullPath($path)
    $outDir = [System.IO.Path]::GetDirectoryName($outFull)
    if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
    $bitmap.Save($outFull, [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
}

# Captures the window through PrintWindow, so the result does not depend on
# what happens to be on top of the app when the shot is taken.
function Save-Window([string]$path) {
    $handle = $process.MainWindowHandle
    if ($handle -eq 0) { throw 'The application window handle is gone' }

    $rect = New-Object DebloatCapture+RECT
    if (-not [DebloatCapture]::GetWindowRect($handle, [ref]$rect)) {
        throw 'Could not read the window rectangle.'
    }

    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { throw 'The window reported an empty rectangle.' }

    $bitmap = New-Object System.Drawing.Bitmap $width, $height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    # Flag 2 = PW_RENDERFULLCONTENT, required for composited / DWM windows.
    [void][DebloatCapture]::PrintWindow($handle, $hdc, 2)
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()

    $outFull = [System.IO.Path]::GetFullPath($path)
    $outDir = [System.IO.Path]::GetDirectoryName($outFull)
    if (-not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
    $bitmap.Save($outFull, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}

# ---- open the debloater tab ----------------------------------------------
# Bring the window to the foreground first: an invoke on a background
# window can be dropped by WPF.
Add-Type -Name 'OmniDebloatCapture' -Namespace 'Native' -MemberDefinition @'
[DllImport("user32.dll")]
public static extern bool SetForegroundWindow(IntPtr hWnd);
[DllImport("user32.dll")]
public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
'@ -ErrorAction SilentlyContinue
[Native.OmniDebloatCapture]::ShowWindow($process.MainWindowHandle, 9) | Out-Null
[Native.OmniDebloatCapture]::SetForegroundWindow($process.MainWindowHandle) | Out-Null
Start-Sleep -Milliseconds 800

# The styled nav buttons expose an empty accessible name, so they are
# targeted through their AutomationId (WPF maps x:Name onto it).
$nav = Find-ByAutomationId 'btnNavDebloat'
if (-not $nav) { throw 'Windows Debloater nav button not found' }
Invoke-Element $nav
Start-Sleep -Seconds 3

# Confirm the tab actually switched before going further.
if (-not (Find-ByAutomationId 'btnDebloatSafe')) {
    # Report what the window actually exposes, so a failure names the real
    # state instead of just "not found".
    $names = @()
    $buttonCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    foreach ($button in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $buttonCondition)) {
        $names += $button.Current.AutomationId
    }
    throw ('The debloater tab did not open (btnDebloatSafe not found). Buttons: ' + ($names -join ', '))
}

# ---- start the preview ----------------------------------------------------
# The catalogue loads asynchronously, so the Run button may not be enabled
# (and therefore may not be exposed) for a moment.
$run = $null
for ($i = 0; $i -lt 20 -and -not $run; $i++) {
    $run = Find-ByAutomationId 'btnDebloatRun'
    if (-not $run) { Start-Sleep -Milliseconds 500 }
}
if (-not $run) { throw 'Preview Debloat button (btnDebloatRun) not found' }
Invoke-Element $run
Start-Sleep -Seconds 2

# ---- confirm the dialog ---------------------------------------------------
# A WPF MessageBox is its own top-level window, so it has to be looked up
# among the desktop's children rather than under the app window.
$dialog = $null
for ($i = 0; $i -lt 20 -and -not $dialog; $i++) {
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    $dialogCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Window)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
            $process.Id)))
    $dialog = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Children, $dialogCondition)
    if (-not $dialog) { Start-Sleep -Milliseconds 400 }
}
if ($dialog) {
    # The native confirmation is a WPF MessageBox, so the accept button is
    # named "Yes".
    $accept = $null
    foreach ($candidate in @('Yes', 'OK', 'Run preview')) {
        $acceptCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $candidate)
        $accept = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $acceptCondition)
        if ($accept) { break }
    }
    if ($accept) {
        Invoke-Element $accept
        Write-Host 'Confirmed preview'
    } else {
        throw 'Preview dialog accept button not found'
    }
} else {
    throw 'Preview dialog not found'
}

# ---- capture while the progress bar runs ---------------------------------
# The bar's value is readable through UI Automation, so the run is polled and
# the shot is taken while it sits strictly between empty and full. That is
# the only way to prove the bar advances while the engine is still working.
$bar = Find-ByAutomationId 'debloatProgressBar'
$midFlight = $false
for ($i = 0; $i -lt 40 -and -not $midFlight; $i++) {
    if ($bar) {
        try {
            $value = $bar.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).Current.Value
            if ($value -gt 0 -and $value -lt 100) {
                Write-Host "Progress bar is mid-flight at $value%."
                # PrintWindow captures the window's own content, so the frame
                # cannot drift ahead of the value that was just observed.
                Save-Window (Join-Path $repo $ProgressPath)
                $midFlight = $true
            }
        } catch { }
    }
    if (-not $midFlight) { Start-Sleep -Milliseconds 100 }
}

if (-not $midFlight) {
    Write-Host 'The run finished before a mid-flight frame could be captured.'
}

# The finished run raises a completion MessageBox, which sits on top of the
# progress panel. Dismiss it so the summary counters are visible.
$finished = $false
for ($i = 0; $i -lt 30 -and -not $finished; $i++) {
    Start-Sleep -Milliseconds 500
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    $dialogCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Window)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty,
            $process.Id)))
    $doneDialog = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Children, $dialogCondition)
    if ($doneDialog) {
        $okCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'OK')
        $ok = $doneDialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $okCondition)
        if ($ok) {
            Invoke-Element $ok
            $finished = $true
            Write-Host 'Dismissed the completion dialog.'
        }
    }
}

Start-Sleep -Milliseconds 800
Save-Window (Join-Path $repo $OutPath)
Write-Host 'Captured the completed run.'

Get-Process OmniClean -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
