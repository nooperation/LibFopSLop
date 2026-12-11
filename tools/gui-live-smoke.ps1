#requires -Version 5.1
<#
.SYNOPSIS
  End-to-end live smoke test for the Avalonia viewer using the smoke-test accounts.

.DESCRIPTION
  Reads the DPAPI-protected login digest from %LOCALAPPDATA%\LibFopSLop\smoke-test.json,
  starts the Debug viewer with the test auto-login hook, verifies the connected UI through
  Windows UI Automation, exercises the inventory and preferences windows, and has the second
  smoke account send a nearby chat message that the viewer must display.

  Credentials and the digest are never printed. Use -KeepOpen to inspect the viewer afterwards.
#>
param(
    [switch]$KeepOpen,
    [switch]$SkipPeerChat,
    [switch]$OnlyScriptDialog,
    [switch]$OnlyInventoryCreate,
    [switch]$OnlyPickTeleport,
    [switch]$OnlyGroupLeave,
    [switch]$OnlyAboutLand,
    [switch]$OnlyGroupInfo,
    [switch]$OnlyLibraryActions,
    [switch]$OnlyLandmarkTeleport,
    [switch]$OnlyStaleLandmark,
    [string]$LandmarkName = 'Derpyland Square',
    [switch]$OnlyMap,
    [switch]$OnlyNeighbors,
    [switch]$OnlyCrossRegionNearby,
    [switch]$OnlyWalkTo,
    [switch]$OnlyFollow,
    [switch]$OnlyThemeColors,
    [switch]$OnlyRequestDialogs,
    [switch]$OnlyProfileLeave,
    [switch]$OnlyDisconnect,
    [switch]$OnlyStatus,
    [switch]$OnlyGroupModeration,
    [switch]$OnlyProfileImage,
    [switch]$OnlyGroupNotice,
    [switch]$OnlyGroupChat,
    [switch]$OnlyPresence,
    [switch]$OnlyPictureInfo,
    [int]$AccountIndex = 0,
    [int]$TimeoutSeconds = 120,
    [int]$DiagnosticsPort = 0,
    [string]$StatusPath,
    [int]$StatusDelaySeconds = 8,
    [switch]$SelectWorldForStatus,
    [string]$StartLocation,
    [string]$ViewportScreenshotPath
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$viewerExe = Join-Path $repo 'LibFopSLop.Avalonia\bin\Debug\net11.0\LibFopSLop.Avalonia.exe'
$liveProject = Join-Path $repo 'LibFopSLop.LiveTests\LibFopSLop.LiveTests.csproj'
$smokePath = Join-Path $env:LOCALAPPDATA 'LibFopSLop\smoke-test.json'

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Security
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class GuiSmokeNative {
  public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr w, IntPtr l);
  [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")] private static extern bool SetForegroundWindowNative(IntPtr hWnd);
  [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
  [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
  [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
  // The process that owns the top-level window under a screen point. If this is not the viewer,
  // an unrelated dialog is covering the automation target (a real failure mode: an IDE file
  // dialog stole a right-click meant for the inventory row).
  public static uint ProcessAtPoint(int x, int y) {
    var hwnd = WindowFromPoint(new POINT { X = x, Y = y });
    uint pid;
    GetWindowThreadProcessId(hwnd, out pid);
    return pid;
  }
  // A background process cannot normally call SetForegroundWindow. Attach to the foreground
  // thread for the duration of the call so the automation's mouse and keyboard input reach the
  // viewer even when the terminal that launched the smoke test is active.
  public static bool SetForegroundWindow(IntPtr hWnd) {
    if (hWnd == IntPtr.Zero) { return false; }
    ShowWindow(hWnd, 5);
    uint foregroundPid;
    var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out foregroundPid);
    var currentThread = GetCurrentThreadId();
    var attached = false;
    if (foregroundThread != 0 && foregroundThread != currentThread) {
      attached = AttachThreadInput(currentThread, foregroundThread, true);
    }
    var result = SetForegroundWindowNative(hWnd);
    BringWindowToTop(hWnd);
    if (attached) { AttachThreadInput(currentThread, foregroundThread, false); }
    return result;
  }
  public static IntPtr ForegroundWindow() {
    return GetForegroundWindow();
  }
  public static IntPtr Find(uint processId, string titlePart) {    IntPtr found = IntPtr.Zero;
    EnumWindows((h, l) => {
      uint pid; GetWindowThreadProcessId(h, out pid);
      if (pid == processId && IsWindowVisible(h)) {
        var sb = new StringBuilder(512); GetWindowText(h, sb, 512);
        if (sb.ToString().IndexOf(titlePart, StringComparison.OrdinalIgnoreCase) >= 0) { found = h; return false; }
      }
      return true;
    }, IntPtr.Zero);
    return found;
  }
}
'@

function Get-SmokeProfile([int]$index) {
    if (-not (Test-Path $smokePath)) { throw "smoke-test.json is missing." }
    $json = Get-Content $smokePath -Raw | ConvertFrom-Json
    $client = $json.clients[$index]
    if ($null -eq $client -or [string]::IsNullOrWhiteSpace($client.username)) { throw "Smoke account $index is missing." }
    if ([string]::IsNullOrWhiteSpace($client.protectedPassword)) {
        throw "Smoke account $index has no protectedPassword. Run: dotnet run --project LibFopSLop.Cli -- --live-smoke-test --protect-credentials"
    }
    $encrypted = [Convert]::FromBase64String($client.protectedPassword)
    $digest = [System.Security.Cryptography.ProtectedData]::Unprotect(
        $encrypted,
        $null,
        [System.Security.Cryptography.DataProtectionScope]::CurrentUser)
    [pscustomobject]@{
        Username = [string]$client.username
        Location = [string]$client.location
        DigestBase64 = [Convert]::ToBase64String($digest)
    }
}

function Wait-ProcessWindow($process, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 500
        $process.Refresh()
        if ($process.HasExited) { return $false }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { return $true }
    }
    return $false
}

function Get-UiaRoot($process) {
    $process.Refresh()
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw "The viewer has no main window." }
    [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
}

function Find-UiaByName($root, [string]$name) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-UiaEditByName($root, [string]$name) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $matches = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($element in $matches) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit') {
            return $element
        }
    }
    return $null
}

function Find-UiaByTypeAndName($root, $controlType, [string]$name) {
    $condition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $controlType)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $name)))
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

# Menu headers can include an ellipsis. Search by prefix so the script stays ASCII-only and
# Windows PowerShell 5.1 does not reinterpret a UTF-8 ellipsis as a different character.
function Find-UiaMenuItemStartingWith($root, [string]$prefix) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::MenuItem)
    $items = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
    foreach ($item in $items) {
        if ($item.Current.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $item
        }
    }
    return $null
}

function Wait-UiaByName($root, [string]$name, [int]$seconds = 8) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $found = Find-UiaByName $root $name
        if ($null -ne $found) { return $found }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

function Invoke-Menu($root, [string]$menuName, [string]$itemName) {
    $menu = Find-UiaByName $root $menuName
    if ($null -eq $menu) { throw "Menu '$menuName' was not found." }
    $expand = $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $expand.Expand()
        Start-Sleep -Milliseconds 500
        $item = Wait-UiaByName $root $itemName 6
        if ($null -ne $item) {
            $invoke = $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
            $invoke.Invoke()
            Start-Sleep -Milliseconds 1200
            return
        }
        $expand.Collapse()
        Start-Sleep -Milliseconds 300
    }
    throw "Menu item '$itemName' was not found."
}

function Wait-WindowTitle($process, [string]$titlePart, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 400
        $handle = [GuiSmokeNative]::Find([uint32]$process.Id, $titlePart)
        if ($handle -ne [IntPtr]::Zero) { return $handle }
    }
    return [IntPtr]::Zero
}

function Close-NativeWindow([IntPtr]$handle) {
    if ($handle -ne [IntPtr]::Zero) {
        [GuiSmokeNative]::PostMessage($handle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
        Start-Sleep -Milliseconds 600
    }
}

# A resident or another smoke process can send a conference invitation during the run. It is modal
# and would steal keyboard focus from the transcript menus, so dismiss it before SendKeys checks.
function Dismiss-ConferenceInvitation($process) {
    $handle = Wait-WindowTitle $process 'Conference invitation' 1
    if ($handle -eq [IntPtr]::Zero) { return }
    $invitationRoot = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
    $decline = Find-UiaByTypeAndName $invitationRoot ([System.Windows.Automation.ControlType]::Button) 'Decline'
    if ($null -ne $decline) {
        try {
            $decline.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 800
            return
        }
        catch {
        }
    }

    Close-NativeWindow $handle
}

function Save-Screenshot([IntPtr]$handle, [string]$name) {
    $rect = New-Object GuiSmokeNative+RECT
    [GuiSmokeNative]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $width = $rect.Right - $rect.Left
    $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return $null }
    $bitmap = New-Object System.Drawing.Bitmap($width, $height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
    $path = Join-Path $env:TEMP $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
    return $path
}

function Test-MainWindowConnected($process) {
    try {
        $root = Get-UiaRoot $process
        $regionButton = Find-UiaByName $root 'Open About Land'
        $transcript = Find-UiaByName $root 'Nearby chat transcript'
        $profileButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'My profile'
        return ($null -ne $regionButton -and $null -ne $transcript -and $null -ne $profileButton -and $profileButton.Current.IsEnabled)
    }
    catch {
        return $false
    }
}

function Find-TranscriptText($process, [string]$listName, [string]$text) {
    $root = Get-UiaRoot $process
    $transcript = Find-UiaByName $root $listName
    if ($null -eq $transcript) { return $null }
    $all = $transcript.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $all) {
        if ($element.Current.Name -like ("*" + $text + "*")) { return $element }
    }
    return $null
}

function Find-UiaByAutomationId($root, [string]$automationId) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Read-UiaTextElement($element, [string]$label) {
    if ($null -eq $element) { return $null }
    try {
        $pattern = $element.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern)
        $text = $pattern.DocumentRange.GetText(-1)
        if ([string]::IsNullOrWhiteSpace($text) -eq $false) { return $text }
    }
    catch { }
    try {
        $value = $element.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ([string]::IsNullOrWhiteSpace($value) -eq $false) { return $value }
    }
    catch { }
    foreach ($child in $element.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
        if ($child.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' -and
            [string]::IsNullOrWhiteSpace($child.Current.Name) -eq $false -and
            $child.Current.Name -ne $label) {
            return $child.Current.Name
        }
    }
    return $element.Current.Name
}

function Read-UiaTextByName($root, [string]$name, [int]$seconds = 10) {
    return Read-UiaTextElement (Wait-UiaByName $root $name $seconds) $name
}

function Read-UiaTextById($root, [string]$automationId, [int]$seconds = 10) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $element = Find-UiaByAutomationId $root $automationId
        if ($null -ne $element) {
            $text = Read-UiaTextElement $element $automationId
            if ([string]::IsNullOrWhiteSpace($text) -eq $false) { return $text }
        }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

# The compact map status line carries detailed diagnostics in its UIA HelpText instead of an
# expanded details pane.
function Read-UiaHelpTextById($root, [string]$automationId, [int]$seconds = 10) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $element = Find-UiaByAutomationId $root $automationId
        if ($null -ne $element) {
            $text = $element.Current.HelpText
            if ([string]::IsNullOrWhiteSpace($text) -eq $false) { return $text }
        }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

function Expand-UiaSection($root, [string]$name) {
    $section = Wait-UiaByName $root $name 10
    if ($null -eq $section) { return $false }
    try {
        $section.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 300
        return $true
    }
    catch { }
    try {
        $section.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 300
        return $true
    }
    catch { }
    return $false
}

function Find-UiaButtonStartingWith($root, [string]$prefix) {
    $all = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $all) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' -and
            $element.Current.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $element
        }
    }
    return $null
}

function Copy-AllTranscriptText($viewer, [string]$transcriptName) {
    $root = Get-UiaRoot $viewer
    $transcript = Find-UiaByName $root $transcriptName
    if ($null -eq $transcript) { return $null }
    $all = $transcript.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $textElement = $null
    foreach ($element in $all) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' -and
            -not [string]::IsNullOrWhiteSpace($element.Current.Name)) {
            $textElement = $element
            break
        }
    }
    if ($null -eq $textElement) { $textElement = $transcript }

    [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
    try { $textElement.SetFocus() } catch { }
    Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait('^a')
    Start-Sleep -Milliseconds 300
    [System.Windows.Forms.SendKeys]::SendWait('^c')
    Start-Sleep -Milliseconds 500
    return Get-Clipboard -Raw
}

function Find-VisibleTextContaining($root, [string]$text) {
    $all = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $all) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.Text' -and
            $element.Current.Name -like ('*' + $text + '*')) {
            $rect = $element.Current.BoundingRectangle
            if ($rect.Width -gt 400 -and $rect.Height -gt 20) {
                return $element
            }
        }
    }
    return $null
}

function Find-UiaListStartingWith($root, [string]$prefix) {
    $all = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $all) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.List' -and
            $element.Current.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $element
        }
    }
    return $null
}

function Select-UnreadConversation($viewer, $root) {
    $all = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $names = @()
    $target = $null
    foreach ($element in $all) {
        if ($element.Current.ControlType.ProgrammaticName -eq 'ControlType.ListItem') {
            $name = $element.Current.Name
            $names += $name
            if ($name -like '*unread*') { $target = $element }
        }
    }
    if ($null -eq $target) {
        Write-Output ('UIA_LIST_ITEMS ' + ($names -join ' | '))
        return $false
    }

    [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
    try { $target.SetFocus() } catch { }
    Start-Sleep -Milliseconds 350
    $selection = $target.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selection.Select()
    Start-Sleep -Milliseconds 900
    if ($selection.Current.IsSelected) { return $true }

    # Some Avalonia item peers only move selection through keyboard navigation.
    try { $target.SetFocus() } catch { }
    [System.Windows.Forms.SendKeys]::SendWait('{DOWN}')
    Start-Sleep -Milliseconds 900
    return $selection.Current.IsSelected
}

$smokeStarted = Get-Date
$viewer = $null
$viewerLog = Join-Path $env:TEMP 'fopslop-gui-live-stdout.log'
$viewerErr = Join-Path $env:TEMP 'fopslop-gui-live-stderr.log'
$peerLog = Join-Path $env:TEMP 'fopslop-gui-live-peer.log'
$peerErr = Join-Path $env:TEMP 'fopslop-gui-live-peer-err.log'
$watchLog = Join-Path $env:TEMP 'fopslop-gui-live-watch.log'
$watchErr = Join-Path $env:TEMP 'fopslop-gui-live-watch-err.log'
$neighborLog = Join-Path $env:TEMP 'fopslop-gui-live-neighbor.log'
$neighborErr = Join-Path $env:TEMP 'fopslop-gui-live-neighbor-err.log'
$fixtureLog = Join-Path $env:TEMP 'fopslop-gui-live-script-fixture.log'
$fixtureErr = Join-Path $env:TEMP 'fopslop-gui-live-script-fixture-err.log'
$watcher = $null
$fixture = $null
$neighborPeer = $null
Remove-Item $viewerLog, $viewerErr, $peerLog, $peerErr, $watchLog, $watchErr, $neighborLog, $neighborErr, $fixtureLog, $fixtureErr -ErrorAction SilentlyContinue

try {
    if (-not (Test-Path $viewerExe)) {
        & dotnet build (Join-Path $repo 'LibFopSLop.Avalonia\LibFopSLop.Avalonia.csproj') -v q | Out-Null
    }
    & dotnet build $liveProject -v q | Out-Null

    if (-not $OnlyStaleLandmark -and ($OnlyScriptDialog -or $OnlyInventoryCreate -or $OnlyPickTeleport -or $OnlyGroupLeave -or $OnlyAboutLand -or $OnlyLandmarkTeleport -or $OnlyProfileLeave -or $OnlyDisconnect -or $OnlyProfileImage -or $OnlyGroupNotice)) {
        # The fixture/creation checks use the disposable smoke account; the GUI owns it.
        $AccountIndex = 1
    }
    $profile = Get-SmokeProfile $AccountIndex
    Write-Output ("SMOKE_ACCOUNT " + $profile.Username)

    $env:LIBFOPSLOP_VIEWER_TEST_USER = $profile.Username
    $env:LIBFOPSLOP_VIEWER_TEST_DIGEST = $profile.DigestBase64
    $env:LIBFOPSLOP_VIEWER_TEST_START = $profile.Location
    if (-not [string]::IsNullOrWhiteSpace($StartLocation)) {
        # Benchmarks can log in directly at a named region (e.g. a sparse sandbox) without changing the profile.
        $env:LIBFOPSLOP_VIEWER_TEST_START = $StartLocation
    }
    if ($OnlyDisconnect) {
        $env:LIBFOPSLOP_VIEWER_TEST_DISCONNECT = '1'
    }
    if ($OnlyNeighbors) {
        # Opt the GUI session into neighbouring simulator circuits without changing saved preferences.
        $env:LIBFOPSLOP_VIEWER_TEST_NEIGHBOR_REGIONS = '8'
    }
    if ($DiagnosticsPort -gt 0) {
        $env:LIBFOPSLOP_DIAGNOSTICS_PORT = [string]$DiagnosticsPort
    }
    $themeSettingsPath = $null
    if ($OnlyThemeColors) {
        # Keep palette edits out of the developer's saved settings. The fixed name is overwritten
        # on each run because the focused check exits the script before the outer cleanup runs.
        $themeSettingsPath = Join-Path ([System.IO.Path]::GetTempPath()) 'fopslop-theme-settings.json'
        Remove-Item -LiteralPath $themeSettingsPath -ErrorAction SilentlyContinue
        Set-Content -LiteralPath $themeSettingsPath -Value '{}' -Encoding utf8
        $env:LIBFOPSLOP_VIEWER_TEST_SETTINGS = $themeSettingsPath
        $env:LIBFOPSLOP_VIEWER_TEST_THEME = 'Dark'
    }
    try {
        $viewer = Start-Process -FilePath $viewerExe -PassThru `
            -RedirectStandardOutput $viewerLog -RedirectStandardError $viewerErr
    }
    finally {
        Remove-Item Env:LIBFOPSLOP_VIEWER_TEST_USER, Env:LIBFOPSLOP_VIEWER_TEST_DIGEST, Env:LIBFOPSLOP_VIEWER_TEST_START, Env:LIBFOPSLOP_VIEWER_TEST_DISCONNECT, Env:LIBFOPSLOP_VIEWER_TEST_NEIGHBOR_REGIONS, Env:LIBFOPSLOP_VIEWER_TEST_SETTINGS, Env:LIBFOPSLOP_VIEWER_TEST_THEME, Env:LIBFOPSLOP_DIAGNOSTICS_PORT -ErrorAction SilentlyContinue
    }

    if (-not (Wait-ProcessWindow $viewer 20)) { throw "The viewer window did not appear." }
    $connected = $false
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $viewer.Refresh()
        if ($viewer.HasExited) { throw "The viewer exited before connecting." }
        if (Test-MainWindowConnected $viewer) { $connected = $true; break }
        Start-Sleep -Seconds 2
    }

    if (-not $connected) {
        $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-login-failure.png'
        throw "The viewer did not reach the connected main window. Screenshot: $shot"
    }

    Write-Output 'GUI_LOGIN_OK'

    if ($StatusPath -and $DiagnosticsPort -gt 0) {
        if ($SelectWorldForStatus) {
            try {
                Invoke-RestMethod "http://127.0.0.1:$DiagnosticsPort/input" -Method Post -ContentType 'application/json' `
                    -Body '{"action":"selectWorld"}' -TimeoutSec 15 | Out-Null
            }
            catch {
                Write-Output ('STATUS_SELECT_WORLD_FAILED ' + $_.Exception.Message)
            }
        }
        Start-Sleep -Seconds $StatusDelaySeconds
        try {
            Invoke-RestMethod "http://127.0.0.1:$DiagnosticsPort/status" -TimeoutSec 15 |
                ConvertTo-Json -Depth 12 |
                Set-Content -LiteralPath $StatusPath -Encoding utf8
            Write-Output 'STATUS_CAPTURED'
        }
        catch {
            Write-Output ('STATUS_CAPTURE_FAILED ' + $_.Exception.Message)
        }

        if ($ViewportScreenshotPath) {
            try {
                Invoke-WebRequest "http://127.0.0.1:$DiagnosticsPort/screenshot" -OutFile $ViewportScreenshotPath -TimeoutSec 30 | Out-Null
                Write-Output 'VIEWPORT_SCREENSHOT_OK'
            }
            catch {
                Write-Output ('VIEWPORT_SCREENSHOT_FAILED ' + $_.Exception.Message)
            }
        }
    }

    if ($OnlyStatus) {
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyNeighbors) {
        Start-Sleep -Seconds 2
        # The peer walks into a region next to the GUI session, near their shared border.
        $neighborArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-neighbor', '--location', $profile.Location)
        $neighborPeer = Start-Process -FilePath 'dotnet' -ArgumentList $neighborArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $neighborLog -RedirectStandardError $neighborErr
        $positioned = $false
        $neighborRegion = ''
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if ($neighborPeer.HasExited) {
                $peerError = if (Test-Path $neighborErr) { Get-Content $neighborErr -Raw } else { '' }
                throw ("The neighbour peer exited before positioning. " + $peerError)
            }
            if (Test-Path $neighborLog) {
                foreach ($line in (Get-Content $neighborLog)) {
                    if ($line -like '*"code":"Positioned"*') {
                        $payload = $line | ConvertFrom-Json
                        $neighborRegion = [string]$payload.region
                        $positioned = $true
                        break
                    }
                }
            }
            if ($positioned) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $positioned) { throw "The neighbour peer did not report its position." }
        Write-Output 'GUI_NEIGHBOR_PEER_POSITIONED'

        $root = Get-UiaRoot $viewer
        $deadline = (Get-Date).AddSeconds(90)
        $summary = ''
        $summaryReady = $false
        while ((Get-Date) -lt $deadline) {
            try { $summary = Read-UiaTextById $root 'NearbyRegionsSummary' 1 } catch { $summary = '' }
            if ($null -ne $summary -and $summary -like '*connected nearby region*' -and $summary -like ('*' + $neighborRegion + '*')) {
                $summaryReady = $true
                break
            }
            Start-Sleep -Milliseconds 700
        }
        if (-not $summaryReady) { throw "The viewer did not report the connected nearby region. Summary: $summary" }
        Write-Output ('GUI_NEIGHBOR_REGIONS_OK ' + $summary)

        $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
        if ($null -eq $nearbyList) { throw "The nearby people list was not found for the neighbour check." }
        $deadline = (Get-Date).AddSeconds(90)
        $neighborRow = $null
        while ((Get-Date) -lt $deadline) {
            $items = $nearbyList.FindAll(
                [System.Windows.Automation.TreeScope]::Children,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::ListItem)))
            foreach ($item in $items) {
                $names = New-Object System.Collections.Generic.List[string]
                $names.Add($item.Current.Name)
                foreach ($descendant in $item.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ([string]::IsNullOrWhiteSpace($descendant.Current.Name) -eq $false) { $names.Add($descendant.Current.Name) }
                }
                $joined = $names -join ' | '
                if ($joined -match ' m · ' -or ($neighborRegion.Length -gt 0 -and $joined -like ('*' + $neighborRegion + '*'))) {
                    $neighborRow = $item
                    break
                }
            }
            if ($null -ne $neighborRow) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($null -eq $neighborRow) { throw "The nearby list did not show the resident from the connected neighbouring region." }
        Write-Output 'GUI_NEIGHBOR_NEARBY_OK'
        $neighborShot = Save-Screenshot $viewer.MainWindowHandle ('fopslop-live-neighbors-' + $AccountIndex + '.png')
        Write-Output ("SCREENSHOT " + $neighborShot)
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyCrossRegionNearby) {
        Start-Sleep -Seconds 2
        $sourceRegion = [System.Uri]::UnescapeDataString(($profile.Location -split '/')[0].Trim())
        if ([string]::IsNullOrWhiteSpace($sourceRegion) -or $sourceRegion -eq 'last') {
            $currentSummary = Read-UiaTextById (Get-UiaRoot $viewer) 'RegionSummary' 10
            if ($null -ne $currentSummary -and $currentSummary -match '^(.+?)\s+\d+,\s*\d+,\s*\d+') {
                $sourceRegion = $Matches[1].Trim()
            }
        }
        $neighborArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-neighbor', '--location', $profile.Location)
        $neighborPeer = Start-Process -FilePath 'dotnet' -ArgumentList $neighborArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $neighborLog -RedirectStandardError $neighborErr
        $positioned = $false
        $neighborRegion = ''
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if ($neighborPeer.HasExited) {
                $peerError = if (Test-Path $neighborErr) { Get-Content $neighborErr -Raw } else { '' }
                throw ("The cross-region peer exited before positioning. " + $peerError)
            }
            if (Test-Path $neighborLog) {
                foreach ($line in (Get-Content $neighborLog)) {
                    if ($line -like '*"code":"Positioned"*') {
                        $payload = $line | ConvertFrom-Json
                        $neighborRegion = [string]$payload.region
                        $positioned = $true
                        break
                    }
                }
            }
            if ($positioned) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $positioned) { throw "The cross-region peer did not report its position." }
        Write-Output ('GUI_CROSS_REGION_PEER_POSITIONED ' + $neighborRegion)

        $root = Get-UiaRoot $viewer
        $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
        if ($null -eq $nearbyList) { throw "The nearby people list was not found for the cross-region check." }
        $nearbyItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $neighborRow = $null
        $peerName = ''
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            $items = $nearbyList.FindAll([System.Windows.Automation.TreeScope]::Children, $nearbyItemCondition)
            foreach ($item in $items) {
                $names = New-Object System.Collections.Generic.List[string]
                $names.Add($item.Current.Name)
                foreach ($descendant in $item.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ([string]::IsNullOrWhiteSpace($descendant.Current.Name) -eq $false) { $names.Add($descendant.Current.Name) }
                }
                $joined = $names -join ' | '
                if ($joined -match ' m · ' -or ($neighborRegion.Length -gt 0 -and $joined -like ('*' + $neighborRegion + '*'))) {
                    $neighborRow = $item
                    $peerName = ($item.Current.Name -split ',')[0].Trim()
                    break
                }
            }
            if ($null -ne $neighborRow) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($null -eq $neighborRow) { throw "The nearby list did not show the cross-region resident." }

        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        $neighborRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $neighborRow.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $walkToMenu = $null
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline -and $null -eq $walkToMenu) {
            $walkToMenu = $desktop.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::NameProperty, 'Walk to')))
            if ($null -eq $walkToMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $walkToMenu) { throw "The Walk to menu item did not open for the cross-region check." }
        $walkToMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $crossed = $false
        $reached = $false
        $movementStatus = ''
        $regionSummary = ''
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            $root = Get-UiaRoot $viewer
            $movementStatus = Read-UiaTextById $root 'MovementStatus' 1
            $regionSummary = Read-UiaTextById $root 'RegionSummary' 1
            if ($null -ne $regionSummary -and $regionSummary -like ('*' + $neighborRegion + '*')) { $crossed = $true }
            if ($null -ne $movementStatus -and $movementStatus -like '*Reached *') { $reached = $true; break }
            if ($null -ne $movementStatus -and $movementStatus -like '*Could not reach*') { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $crossed) {
            throw "The viewer did not enter the peer's region. Region: $regionSummary Movement: $movementStatus"
        }
        if (-not $reached) {
            throw "The viewer crossed the border but did not reach the peer. Movement: $movementStatus"
        }
        Write-Output ('GUI_CROSS_REGION_WALK_OK ' + $regionSummary + ' | ' + $movementStatus)

        $root = Get-UiaRoot $viewer
        $regionSummary = Read-UiaTextById $root 'RegionSummary' 10
        if ($null -eq $regionSummary -or $regionSummary -notlike ('*' + $neighborRegion + '*')) {
            throw "The viewer left the peer's region before the nearby check. Region: $regionSummary"
        }
        Write-Output ('GUI_CROSS_REGION_ENTERED_OK ' + $regionSummary)

        $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
        $closeResidentVisible = $false
        $visibleCount = 0
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            $items = $nearbyList.FindAll([System.Windows.Automation.TreeScope]::Children, $nearbyItemCondition)
            $visibleCount = $items.Count
            foreach ($item in $items) {
                # The walk ends within 1.5 m of the target; a row that close proves the list kept
                # the resident after the crossing even when display-name resolution changes.
                if ($item.Current.Name -match '(\d+)\s+meters?\s+away') {
                    if ([int]$Matches[1] -le 5) { $closeResidentVisible = $true; break }
                }
            }
            if ($closeResidentVisible) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($visibleCount -eq 0) { throw "The nearby people list was empty after crossing the region." }
        if (-not $closeResidentVisible) { throw "The nearby people list did not show anyone close after crossing the region." }
        Write-Output ('GUI_CROSS_REGION_NEARBY_OK count=' + $visibleCount + ' target=' + $peerName)

        $sourceSummary = ''
        $sourceReconnected = $false
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            $root = Get-UiaRoot $viewer
            $sourceSummary = Read-UiaTextById $root 'NearbyRegionsSummary' 1
            if ($null -ne $sourceSummary -and $sourceSummary -like ('*' + $sourceRegion + '*')) {
                $sourceReconnected = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $sourceReconnected) {
            throw "The region we came from was not reconnected. Summary: $sourceSummary Source: $sourceRegion"
        }
        Write-Output ('GUI_CROSS_REGION_SOURCE_OK ' + $sourceRegion)

        $sourceRowVisible = $false
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            $root = Get-UiaRoot $viewer
            $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
            if ($null -ne $nearbyList) {
                $items = $nearbyList.FindAll([System.Windows.Automation.TreeScope]::Children, $nearbyItemCondition)
                foreach ($item in $items) {
                    if ($item.Current.Name -like ('*' + $sourceRegion + '*')) { $sourceRowVisible = $true; break }
                }
            }
            if ($sourceRowVisible) { break }
            Start-Sleep -Milliseconds 500
        }
        if (-not $sourceRowVisible) {
            throw "Nearby did not show anyone from the region we came from: $sourceRegion"
        }
        Write-Output ('GUI_CROSS_REGION_SOURCE_NEARBY_OK ' + $sourceRegion)
        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-cross-region-nearby.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyWalkTo) {
        Start-Sleep -Seconds 2
        # A peer guarantees a nearby row to walk toward.
        $watchArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-watch', '--location', $profile.Location)
        $watcher = Start-Process -FilePath 'dotnet' -ArgumentList $watchArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $watchLog -RedirectStandardError $watchErr
        $watching = $false
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-Date) -lt $deadline) {
            if ($watcher.HasExited) { throw "The walk-to peer exited before it was ready." }
            if (Test-Path $watchLog) {
                $watchText = Get-Content $watchLog -Raw
                if ($watchText -like '*"code":"Watching"*') { $watching = $true; break }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $watching) { throw "The walk-to peer did not become ready." }

        $root = Get-UiaRoot $viewer
        $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
        if ($null -eq $nearbyList) { throw "The nearby people list was not found for the walk-to check." }
        $nearbyItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $nearbyItem = $null
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-Date) -lt $deadline) {
            $items = $nearbyList.FindAll([System.Windows.Automation.TreeScope]::Children, $nearbyItemCondition)
            if ($items.Count -gt 0) { $nearbyItem = $items[0]; break }
            Start-Sleep -Milliseconds 500
        }
        if ($null -eq $nearbyItem) { throw "The nearby list had no resident to walk toward." }

        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        $nearbyItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $nearbyItem.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $walkToMenu = $null
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline -and $null -eq $walkToMenu) {
            $walkToMenu = $desktop.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::NameProperty, 'Walk to')))
            if ($null -eq $walkToMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $walkToMenu) { throw "The Walk to menu item did not open." }
        $walkToMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $terminal = ''
        $lastStatus = ''
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline) {
            $root = Get-UiaRoot $viewer
            $lastStatus = Read-UiaTextById $root 'StatusDetail' 1
            if ($null -ne $lastStatus -and $lastStatus -like '*Reached *') { $terminal = 'reached'; break }
            if ($null -ne $lastStatus -and $lastStatus -like '*Could not reach*') { $terminal = 'blocked'; break }
            Start-Sleep -Milliseconds 500
        }
        if ($terminal -eq '') { throw "The viewer did not finish the Walk to command. Last status: $lastStatus" }
        Write-Output ("GUI_WALK_TO_OK " + $terminal)
        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-walk-to.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyFollow) {
        Start-Sleep -Seconds 2
        # A peer guarantees a nearby row to follow.
        $watchArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-watch', '--location', $profile.Location)
        $watcher = Start-Process -FilePath 'dotnet' -ArgumentList $watchArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $watchLog -RedirectStandardError $watchErr
        $watching = $false
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-Date) -lt $deadline) {
            if ($watcher.HasExited) { throw "The follow peer exited before it was ready." }
            if (Test-Path $watchLog) {
                $watchText = Get-Content $watchLog -Raw
                if ($watchText -like '*"code":"Watching"*') { $watching = $true; break }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $watching) { throw "The follow peer did not become ready." }

        function Start-FollowFromNearby {
            $root = Get-UiaRoot $viewer
            $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
            if ($null -eq $nearbyList) { throw "The nearby people list was not found for the follow check." }
            $nearbyItemCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ListItem)
            $nearbyItem = $null
            $deadline = (Get-Date).AddSeconds(60)
            while ((Get-Date) -lt $deadline) {
                $items = $nearbyList.FindAll([System.Windows.Automation.TreeScope]::Children, $nearbyItemCondition)
                if ($items.Count -gt 0) { $nearbyItem = $items[0]; break }
                Start-Sleep -Milliseconds 500
            }
            if ($null -eq $nearbyItem) { throw "The nearby list had no resident to follow." }
            [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
            $nearbyItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $nearbyItem.SetFocus()
            Start-Sleep -Milliseconds 400
            [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
            $desktop = [System.Windows.Automation.AutomationElement]::RootElement
            $followMenu = $null
            $deadline = (Get-Date).AddSeconds(8)
            while ((Get-Date) -lt $deadline -and $null -eq $followMenu) {
                $followMenu = $desktop.FindFirst(
                    [System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::NameProperty, 'Follow')))
                if ($null -eq $followMenu) { Start-Sleep -Milliseconds 300 }
            }
            if ($null -eq $followMenu) { throw "The Follow menu item did not open." }
            $followMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }

        function Wait-FollowMarker([bool]$expected) {
            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline) {
                $root = Get-UiaRoot $viewer
                $marker = Find-UiaByAutomationId $root 'FollowStatus'
                if ($expected -and $null -ne $marker) { return (Read-UiaTextElement $marker 'FollowStatus') }
                if (-not $expected -and $null -eq $marker) { return '' }
                Start-Sleep -Milliseconds 300
            }
            return $null
        }

        Start-FollowFromNearby
        $followText = Wait-FollowMarker $true
        if ($null -eq $followText -or $followText -notlike 'Following *') {
            throw "The follow status marker was not shown. Last value: $followText"
        }
        Write-Output ("GUI_FOLLOW_MARKER_OK " + $followText)

        $stopFollowing = Find-UiaByAutomationId (Get-UiaRoot $viewer) 'StopFollowing'
        if ($null -eq $stopFollowing) { throw "The Stop following button was not found." }
        $stopFollowing.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if ($null -eq (Wait-FollowMarker $false)) { throw "The follow status marker remained after Stop." }
        $stoppedText = Read-UiaTextById (Get-UiaRoot $viewer) 'StatusDetail' 10
        if ($stoppedText -notlike '*Stopped following*') {
            throw "The viewer did not report that following stopped. Last status: $stoppedText"
        }
        Write-Output 'GUI_FOLLOW_STOP_OK'

        Start-FollowFromNearby
        if ($null -eq (Wait-FollowMarker $true)) { throw "The follow status marker did not return." }
        $jump = Find-UiaByTypeAndName (Get-UiaRoot $viewer) ([System.Windows.Automation.ControlType]::Button) 'Jump'
        if ($null -eq $jump) { throw "The Jump button was not found for the manual-movement follow check." }
        $jump.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if ($null -eq (Wait-FollowMarker $false)) { throw "Manual movement did not stop following." }
        $manualText = Read-UiaTextById (Get-UiaRoot $viewer) 'StatusDetail' 10
        if ($manualText -notlike '*Stopped following*') {
            throw "The viewer did not report that manual movement stopped following. Last status: $manualText"
        }
        Write-Output 'GUI_FOLLOW_MANUAL_STOP_OK'

        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-follow.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyThemeColors) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Preferences'
        $preferences = Wait-WindowTitle $viewer 'Preferences' 20
        if ($preferences -eq [IntPtr]::Zero) { throw "The preferences window did not open for the theme-color check." }
        $preferencesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($preferences)

        $themeCombo = Find-UiaByTypeAndName $preferencesRoot ([System.Windows.Automation.ControlType]::ComboBox) 'Theme'
        if ($null -eq $themeCombo) { throw "The Theme selector was not found." }
        $themeCombo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 600
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $customTheme = Find-UiaByTypeAndName $desktop ([System.Windows.Automation.ControlType]::ListItem) 'Custom'
        if ($null -eq $customTheme) { throw "The Custom theme option was not found." }
        $customTheme.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800

        $chatColorsTab = Wait-UiaByName $preferencesRoot 'Chat colors preferences' 10
        if ($null -eq $chatColorsTab) { throw "The Chat colors preferences tab was not found." }
        $chatColorsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        $editThemeCombo = Find-UiaByTypeAndName $preferencesRoot ([System.Windows.Automation.ControlType]::ComboBox) 'Edit colors for theme'
        if ($null -eq $editThemeCombo) { throw "The edit-theme selector was not found." }
        $editThemeName = ''
        try {
            $selected = $editThemeCombo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selected.Count -gt 0) { $editThemeName = $selected[0].Current.Name }
        }
        catch { }
        if ($editThemeName -eq '') {
            try { $editThemeName = $editThemeCombo.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { }
        }
        if ($editThemeName -ne 'Custom') { throw "Selecting the Custom theme did not switch the color editor to it: $editThemeName" }
        $messageTextColor = Find-UiaEditByName $preferencesRoot 'Message text color'
        if ($null -eq $messageTextColor) { throw "The message-text color editor was not found." }
        $messageTextColor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('#00FF00')
        Start-Sleep -Milliseconds 500
        $saveTheme = Wait-UiaByName $preferencesRoot 'Save preferences' 10
        if ($null -eq $saveTheme) { throw "The Save preferences button was not found for the theme-color check." }
        $saveTheme.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1800

        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Preferences'
        $preferences = Wait-WindowTitle $viewer 'Preferences' 20
        if ($preferences -eq [IntPtr]::Zero) { throw "The preferences window did not reopen after saving the theme." }
        $preferencesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($preferences)
        $chatColorsTab = Wait-UiaByName $preferencesRoot 'Chat colors preferences' 10
        if ($null -eq $chatColorsTab) { throw "The Chat colors tab was missing after saving." }
        $chatColorsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        $editThemeCombo = Find-UiaByTypeAndName $preferencesRoot ([System.Windows.Automation.ControlType]::ComboBox) 'Edit colors for theme'
        if ($null -eq $editThemeCombo) { throw "The edit-theme selector was missing after reopening." }
        $editThemeName = ''
        try {
            $selected = $editThemeCombo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selected.Count -gt 0) { $editThemeName = $selected[0].Current.Name }
        }
        catch { }
        if ($editThemeName -eq '') {
            try { $editThemeName = $editThemeCombo.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { }
        }
        if ($editThemeName -ne 'Custom') { throw "The reopened color editor was not on the saved Custom theme: $editThemeName" }
        $messageTextColor = Find-UiaEditByName $preferencesRoot 'Message text color'
        if ($null -eq $messageTextColor) { throw "The custom message-text color editor was not found after reopening." }
        $savedColor = $messageTextColor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ($savedColor -ne '#00FF00') { throw "The custom message-text color did not persist: $savedColor" }
        Close-NativeWindow $preferences
        Write-Output ("GUI_THEME_COLORS_OK " + $savedColor)
        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-theme-colors.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyRequestDialogs) {
        Start-Sleep -Seconds 2
        # Read the signed-in resident's public UUID from the self profile.
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'My profile'
        $profileWindow = Wait-WindowTitle $viewer 'Profile' 20
        if ($profileWindow -eq [IntPtr]::Zero) { throw "The self profile did not open for the request-dialog check." }
        $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
        $uuidBox = Wait-UiaByName $profileRoot 'Resident UUID' 15
        if ($null -eq $uuidBox) { throw "The self profile UUID box was not found." }
        $selfId = $uuidBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        $parsedId = [Guid]::Empty
        if (-not [Guid]::TryParse($selfId, [ref]$parsedId)) { throw "The self profile UUID was not a valid resident id." }
        Close-NativeWindow $profileWindow

        Remove-Item $watchLog, $watchErr -ErrorAction SilentlyContinue
        $requestArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-teleport-request', '--target', $selfId, '--location', $profile.Location)
        $watcher = Start-Process -FilePath 'dotnet' -ArgumentList $requestArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $watchLog -RedirectStandardError $watchErr
        $requestSent = $false
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if ($watcher.HasExited) {
                $requestError = if (Test-Path $watchErr) { Get-Content $watchErr -Raw } else { '' }
                throw ("The teleport-request peer exited before sending. " + $requestError)
            }
            if (Test-Path $watchLog) {
                $requestText = Get-Content $watchLog -Raw
                if ($requestText -like '*"code":"Sent"*') { $requestSent = $true; break }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $requestSent) { throw "The teleport-request peer did not send its request." }
        $teleportDialog = Wait-WindowTitle $viewer 'Teleport request' 25
        if ($teleportDialog -eq [IntPtr]::Zero) { throw "The incoming teleport request did not show a dialog." }
        $teleportDialogRoot = [System.Windows.Automation.AutomationElement]::FromHandle($teleportDialog)
        if ($null -eq (Wait-UiaByName $teleportDialogRoot 'Block' 10)) {
            throw "The teleport request dialog did not offer Block."
        }
        $teleportDecline = Wait-UiaByName $teleportDialogRoot 'Decline' 10
        if ($null -eq $teleportDecline) { throw "The teleport request dialog did not offer Decline." }
        $teleportDecline.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 1
        if (-not $watcher.HasExited) { try { $watcher.Kill() } catch { } }
        Write-Output 'GUI_TELEPORT_REQUEST_DIALOG_OK'

        Remove-Item $watchLog, $watchErr -ErrorAction SilentlyContinue
        $friendArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-friend-offer', '--target', $selfId, '--location', $profile.Location)
        $watcher = Start-Process -FilePath 'dotnet' -ArgumentList $friendArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $watchLog -RedirectStandardError $watchErr
        $friendSent = $false
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if ($watcher.HasExited) {
                $friendError = if (Test-Path $watchErr) { Get-Content $watchErr -Raw } else { '' }
                throw ("The friend-offer peer exited before sending. " + $friendError)
            }
            if (Test-Path $watchLog) {
                $friendText = Get-Content $watchLog -Raw
                if ($friendText -like '*"code":"Sent"*') { $friendSent = $true; break }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $friendSent) { throw "The friend-offer peer did not send its offer." }
        $friendDialog = Wait-WindowTitle $viewer 'Friendship offer' 25
        if ($friendDialog -eq [IntPtr]::Zero) { throw "The incoming friendship offer did not show a dialog." }
        $friendDialogRoot = [System.Windows.Automation.AutomationElement]::FromHandle($friendDialog)
        if ($null -eq (Wait-UiaByName $friendDialogRoot 'Block' 10)) {
            throw "The friendship offer dialog did not offer Block."
        }
        $friendDecline = Wait-UiaByName $friendDialogRoot 'Decline' 10
        if ($null -eq $friendDecline) { throw "The friendship offer dialog did not offer Decline." }
        $friendDecline.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 1
        Write-Output 'GUI_FRIEND_OFFER_DIALOG_OK'
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyGroupChat) {
        $groupChatLog = Join-Path $env:TEMP 'fopslop-gui-group-chat.log'
        $groupChatErr = Join-Path $env:TEMP 'fopslop-gui-group-chat-err.log'
        Remove-Item $groupChatLog, $groupChatErr -ErrorAction SilentlyContinue
        $groupArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-group-chat')
        $fixture = Start-Process -FilePath 'dotnet' -ArgumentList $groupArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $groupChatLog -RedirectStandardError $groupChatErr
        $sent = $null
        $deadline = (Get-Date).AddSeconds(180)
        while ((Get-Date) -lt $deadline -and $null -eq $sent) {
            if ($fixture.HasExited) {
                $err = if (Test-Path $groupChatErr) { Get-Content $groupChatErr -Raw } else { '' }
                throw ("The group-chat bot exited before sending its first message. " + $err)
            }
            if (Test-Path $groupChatLog) {
                foreach ($line in (Get-Content $groupChatLog -ErrorAction SilentlyContinue)) {
                    if ($line -like '*"code":"Sent"*') {
                        $sent = $line | ConvertFrom-Json
                        break
                    }
                }
            }
            if ($null -eq $sent) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $sent) { throw "The group-chat bot did not send its first message." }
        Write-Output ("GUI_GROUP_CHAT_BOT_SENT " + $sent.groupName + " " + $sent.text)

        $root = Get-UiaRoot $viewer
        $conversations = Wait-UiaByName $root 'Conversations' 15
        if ($null -eq $conversations) { throw "The conversation list was not found." }
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $row = $null
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline -and $null -eq $row) {
            $items = $conversations.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)
            foreach ($candidate in $items) {
                if ($candidate.Current.Name.StartsWith($sent.groupName, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $row = $candidate
                    break
                }
            }
            if ($null -eq $row) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $row) { throw "The group chat did not open a conversation tab." }
        $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800

        $transcriptName = "Group chat in " + $sent.groupName
        $transcript = Wait-UiaByName $root $transcriptName 20
        if ($null -eq $transcript) { throw "The group chat transcript was not found." }
        $groupText = Read-UiaTextElement $transcript $transcriptName
        if ($groupText -notlike ('*' + $sent.text + '*')) {
            throw "The group chat transcript did not include the invitation's first message."
        }
        $conferenceDialog = Wait-WindowTitle $viewer 'Conference invitation' 2
        if ($conferenceDialog -ne [IntPtr]::Zero) {
            Close-NativeWindow $conferenceDialog
            throw "The group chat still opened a conference invitation dialog."
        }
        Write-Output 'GUI_GROUP_CHAT_AUTO_OPEN_OK'

        $participantToggle = Wait-UiaByName $root 'Show chat participants' 15
        if ($null -eq $participantToggle) { throw "The group chat participant button was not found." }
        $participantToggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        $participants = Wait-UiaByName $root 'Chat participants' 10
        if ($null -eq $participants) { throw "The group chat participant list did not open." }
        $participantRows = 0
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $participantRows -lt 2) {
            $participantRows = $participants.FindAll(
                [System.Windows.Automation.TreeScope]::Children, $listItemCondition).Count
            if ($participantRows -lt 2) { Start-Sleep -Milliseconds 500 }
        }
        if ($participantRows -lt 2) { throw "The group chat participant list did not show both residents." }
        Write-Output ("GUI_GROUP_CHAT_PARTICIPANTS_OK " + $participantRows)
        $groupInfoButton = Wait-UiaByName $root 'Open group info for this group chat' 10
        if ($null -eq $groupInfoButton) { throw "The group chat group-info button was not found." }
        $groupInfoButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupInfoWindow = Wait-WindowTitle $viewer 'Group' 15
        if ($groupInfoWindow -eq [IntPtr]::Zero) { throw "The group chat group-info button did not open Group Info." }
        Write-Output 'GUI_GROUP_CHAT_INFO_OK'
        Close-NativeWindow $groupInfoWindow
        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-group-chat.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        $root = Get-UiaRoot $viewer
        $conversations = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Conversations'
        if ($null -eq $conversations) { throw "The conversation list was not found for the leave check." }
        $conversationItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $groupRow = $null
        foreach ($candidate in $conversations.FindAll([System.Windows.Automation.TreeScope]::Children, $conversationItemCondition)) {
            if ($candidate.Current.Name.StartsWith($sent.groupName, [System.StringComparison]::OrdinalIgnoreCase)) {
                $groupRow = $candidate
                break
            }
        }
        if ($null -eq $groupRow) { throw "The group chat conversation row was not found for the leave check." }
        $groupRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        try { $groupRow.SetFocus() } catch { }
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $leaveItem = $null
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline -and $null -eq $leaveItem) {
            $leaveCondition = New-Object System.Windows.Automation.AndCondition(
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::MenuItem)),
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::NameProperty,
                    'Leave group chat')))
            $leaveItem = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $leaveCondition)
            if ($null -eq $leaveItem) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $leaveItem) { throw "The group chat Leave menu item did not open." }
        $leaveItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $conversations = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Conversations'
        $stillOpen = $false
        foreach ($candidate in $conversations.FindAll([System.Windows.Automation.TreeScope]::Children, $conversationItemCondition)) {
            if ($candidate.Current.Name.StartsWith($sent.groupName, [System.StringComparison]::OrdinalIgnoreCase)) {
                $stillOpen = $true
                break
            }
        }
        if ($stillOpen) { throw "The group chat conversation stayed open after Leave group chat." }
        Write-Output 'GUI_GROUP_CHAT_LEAVE_OK'
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyPictureInfo) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $profileButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'My profile'
        if ($null -eq $profileButton) { throw "The My profile button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $profileButton.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        $profileButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $profileWindow = Wait-WindowTitle $viewer 'Profile' 20
        if ($profileWindow -eq [IntPtr]::Zero) { throw "The profile window did not open." }
        $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
        $imageButton = $null
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq $imageButton) {
            foreach ($button in $profileRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    (New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                        [System.Windows.Automation.ControlType]::Button)))) {
                if ($button.Current.Name.StartsWith('Profile picture of', [System.StringComparison]::Ordinal)) {
                    $imageButton = $button
                    break
                }
            }
            if ($null -eq $imageButton) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $imageButton) { throw "The profile picture button was not found." }
        $imageButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $pictureWindow = Wait-WindowTitle $viewer 'Profile picture' 15
        if ($pictureWindow -eq [IntPtr]::Zero) { throw "The picture viewer did not open." }
        $pictureRoot = [System.Windows.Automation.AutomationElement]::FromHandle($pictureWindow)
        $uploaderLine = $null
        $deadline = (Get-Date).AddSeconds(25)
        while ((Get-Date) -lt $deadline -and $null -eq $uploaderLine) {
            foreach ($element in $pictureRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.Condition]::TrueCondition)) {
                if ($element.Current.Name.StartsWith('Uploaded by', [System.StringComparison]::Ordinal)) {
                    $uploaderLine = $element
                    break
                }
                if ($element.Current.Name.StartsWith('Asset:', [System.StringComparison]::Ordinal)) {
                    throw "The picture viewer still shows the asset UUID line: $($element.Current.Name)"
                }
            }
            if ($null -eq $uploaderLine) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $uploaderLine) { throw "The picture viewer did not show uploader information." }
        Write-Output ("GUI_PICTURE_UPLOADER_OK " + $uploaderLine.Current.Name)
        Save-Screenshot $pictureWindow 'fopslop-live-picture-info.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Close-NativeWindow $pictureWindow
        Close-NativeWindow $profileWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyPresence) {
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Preferences'
        $preferences = Wait-WindowTitle $viewer 'Preferences' 15
        if ($preferences -eq [IntPtr]::Zero) { throw "The preferences window did not open." }
        $preferencesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($preferences)
        $accessibilityTab = Wait-UiaByName $preferencesRoot 'Accessibility preferences' 10
        if ($null -eq $accessibilityTab) { throw "The Accessibility preferences tab was not found." }
        $accessibilityTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $presenceToggle = Wait-UiaByName $preferencesRoot 'Announce residents entering and leaving the region' 10
        if ($null -eq $presenceToggle) { throw "The region-presence announcement option was not found." }
        $toggle = $presenceToggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $originalPresenceState = [string]$toggle.Current.ToggleState
        if ($originalPresenceState -ne 'On') { $toggle.Toggle() }
        $savePreferences = Wait-UiaByName $preferencesRoot 'Save preferences' 10
        if ($null -eq $savePreferences) { throw "The Save preferences button was not found." }
        $savePreferences.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 1200

        Remove-Item $peerLog, $peerErr -ErrorAction SilentlyContinue
        $peerArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-chat', '--location', $profile.Location)
        $peer = Start-Process -FilePath 'dotnet' -ArgumentList $peerArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $peerLog -RedirectStandardError $peerErr
        if (-not $peer.WaitForExit(120000)) { $peer.Kill(); throw "The presence peer process timed out." }
        $peerText = if (Test-Path $peerLog) { Get-Content $peerLog -Raw } else { '' }
        if ($peerText -notmatch '"code"\s*:\s*"Passed"') { throw "The presence peer chat live test did not pass." }

        $root = Get-UiaRoot $viewer
        $conversations = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Conversations'
        if ($null -eq $conversations) { throw "The conversation list was not found." }
        $conversationItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $nearbyRow = $null
        foreach ($candidate in $conversations.FindAll([System.Windows.Automation.TreeScope]::Children, $conversationItemCondition)) {
            if ($candidate.Current.Name.StartsWith('Nearby', [System.StringComparison]::OrdinalIgnoreCase)) {
                $nearbyRow = $candidate
                break
            }
        }
        if ($null -eq $nearbyRow) { throw "The Nearby conversation row was not found." }
        $nearbyRow.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 600

        $hasAdd = $false
        $hasRemove = $false
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and (-not $hasAdd -or -not $hasRemove)) {
            $root = Get-UiaRoot $viewer
            if ($null -ne (Find-VisibleTextContaining $root 'Add player:')) { $hasAdd = $true }
            if ($null -ne (Find-VisibleTextContaining $root 'Remove player:')) { $hasRemove = $true }
            if (-not $hasAdd -or -not $hasRemove) { Start-Sleep -Milliseconds 500 }
        }
        if (-not $hasAdd) { throw "The viewer did not announce the resident entering the region." }
        if (-not $hasRemove) { throw "The viewer did not announce the resident leaving the region." }
        Write-Output 'GUI_REGION_PRESENCE_OK'
        Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-presence.png' |
            ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        if ($originalPresenceState -ne 'On') {
            $root = Get-UiaRoot $viewer
            Invoke-Menu $root 'View' 'Preferences'
            $restorePreferences = Wait-WindowTitle $viewer 'Preferences' 15
            if ($restorePreferences -ne [IntPtr]::Zero) {
                $restoreRoot = [System.Windows.Automation.AutomationElement]::FromHandle($restorePreferences)
                $restoreTab = Wait-UiaByName $restoreRoot 'Accessibility preferences' 10
                if ($null -ne $restoreTab) {
                    $restoreTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                    Start-Sleep -Milliseconds 500
                }
                $restoreToggle = Wait-UiaByName $restoreRoot 'Announce residents entering and leaving the region' 10
                if ($null -ne $restoreToggle) {
                    $restorePattern = $restoreToggle.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                    if ([string]$restorePattern.Current.ToggleState -eq 'On') { $restorePattern.Toggle() }
                    $restoreSave = Wait-UiaByName $restoreRoot 'Save preferences' 10
                    if ($null -ne $restoreSave) {
                        $restoreSave.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    }
                }
            }
        }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyScriptDialog) {
        $fixtureArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-script-fixture')
        $fixture = Start-Process -FilePath 'dotnet' -ArgumentList $fixtureArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $fixtureLog -RedirectStandardError $fixtureErr
        $fixtureReady = $null
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline -and $null -eq $fixtureReady) {
            if ($fixture.HasExited) { throw "The script fixture exited before it was ready." }
            if (Test-Path $fixtureLog) {
                foreach ($line in (Get-Content $fixtureLog -ErrorAction SilentlyContinue)) {
                    if ($line -like '*"code":"Ready"*') {
                        $fixtureReady = $line | ConvertFrom-Json
                        break
                    }
                }
            }
            if ($null -eq $fixtureReady) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $fixtureReady) { throw "The script fixture did not become ready." }
        Write-Output ("GUI_SCRIPT_FIXTURE_READY " + $fixtureReady.objectId)
        $fixtureName = 'LibFopSLop GUI fixture ' + $fixtureReady.nonce.Substring(0, 8)
        $dialogWindow = Wait-WindowTitle $viewer $fixtureName 60
        if ($dialogWindow -eq [IntPtr]::Zero) { throw "The script dialog window did not open." }
        $dialogRoot = [System.Windows.Automation.AutomationElement]::FromHandle($dialogWindow)
        $dialogMessage = $null
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $null -eq $dialogMessage) {
            $dialogMessage = Find-UiaByAutomationId $dialogRoot 'ScriptDialogMessage'
            if ($null -eq $dialogMessage) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $dialogMessage) { throw "The script dialog message control was not found." }
        if ($dialogMessage.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit') {
            throw "The script dialog message is still presented as an editable text box."
        }
        $dialogMessageText = Read-UiaTextElement $dialogMessage 'ScriptDialogMessage'
        if ([string]::IsNullOrWhiteSpace($dialogMessageText)) {
            throw "The script dialog message text could not be read as selectable text."
        }
        if ($null -ne (Find-UiaEditByName $dialogRoot 'Script dialog message')) {
            throw "The script dialog message still exposes a duplicate editable text box."
        }
        Write-Output 'GUI_SCRIPT_DIALOG_SELECTABLE_OK'
        $chooseButton = Wait-UiaByName $dialogRoot 'Reply with Choose' 10
        if ($null -eq $chooseButton) { throw "The script dialog reply buttons were not found." }
        if ($null -eq (Wait-UiaByName $dialogRoot 'Reply with Skip' 5)) {
            throw "The script dialog did not expose every reply button."
        }
        Save-Screenshot $dialogWindow 'fopslop-live-script-dialog.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        $chooseButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $editCondition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$viewer.Id)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Edit)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty, 'Text answer')))
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $textAnswer = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $textAnswer) {
            $textAnswer = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
            if ($null -eq $textAnswer) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $textAnswer) { throw "The script text-box answer control was not found." }
        $textAnswer.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('GUI text answer')
        $submitButton = Wait-UiaByName $desktop 'Submit text answer' 10
        if ($null -eq $submitButton) { throw "The script text-box Submit button was not found." }
        $textWindow = [GuiSmokeNative]::Find([uint32]$viewer.Id, $fixtureName)
        if ($textWindow -ne [IntPtr]::Zero) {
            Save-Screenshot $textWindow 'fopslop-live-script-textbox.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        }
        $submitButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        if (-not $fixture.WaitForExit(60000)) {
            throw "The script fixture did not observe the GUI dialog and text-box answers."
        }
        $fixtureOutput = Get-Content $fixtureLog -Raw
        if ($fixtureOutput -notlike '*GuiConfirmedButtonAndTextbox*') {
            throw "The script fixture did not confirm both answers."
        }
        Write-Output 'GUI_SCRIPT_DIALOG_OK'
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyInventoryCreate) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $inventoryButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Inventory'
        if ($null -eq $inventoryButton) { throw "The Inventory left-rail button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $inventoryButton.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($inventoryButton.Current.IsEnabled -eq $false) { throw "The Inventory button stayed disabled." }
        Write-Output 'GUI_INVENTORY_CREATE_STEP open-inventory'
        $inventoryButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $inventory = Wait-WindowTitle $viewer 'Inventory' 20
        if ($inventory -eq [IntPtr]::Zero) { throw "The inventory window did not open for creation checks." }
        $inventoryRoot = [System.Windows.Automation.AutomationElement]::FromHandle($inventory)
        $inventoryTree = Wait-UiaByName $inventoryRoot 'Inventory folders and items' 15
        if ($null -eq $inventoryTree) { throw "The inventory tree was not found for creation checks." }
        $treeItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TreeItem)
        $rootPattern = '^My Inventory, folder, (\d+) subfolders, (\d+) items$'
        $beforeFolders = -1
        $beforeItems = -1
        $rootItem = $null
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline -and $beforeItems -lt 0) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                if ($treeItem.Current.Name -match $rootPattern) {
                    $beforeFolders = [int]$Matches[1]
                    $beforeItems = [int]$Matches[2]
                    $rootItem = $treeItem
                    break
                }
            }
            if ($beforeItems -lt 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($beforeItems -lt 0) { throw "The inventory root count was not readable before creation." }
        try {
            $rootItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            $rootItem.SetFocus()
        }
        catch {
            Start-Sleep -Milliseconds 500
        }

        $nonce = Get-Date -Format 'HHmmss'
        $folderName = "GUI create test $nonce"
        $notecardName = "GUI notecard $nonce"
        $scriptName = "GUI script $nonce"

        function Invoke-TextPrompt([string]$title, [string]$value) {
            $promptWindow = Wait-WindowTitle $viewer $title 20
            if ($promptWindow -eq [IntPtr]::Zero) { throw "The '$title' prompt did not open." }
            $promptRoot = [System.Windows.Automation.AutomationElement]::FromHandle($promptWindow)
            $valueBox = Wait-UiaByName $promptRoot 'Value' 10
            if ($null -eq $valueBox) { throw "The '$title' value field was not found." }
            $valueBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($value)
            $ok = Find-UiaByTypeAndName $promptRoot ([System.Windows.Automation.ControlType]::Button) 'OK'
            if ($null -eq $ok) { throw "The '$title' OK button was not found." }
            Write-Output ("GUI_INVENTORY_CREATE_STEP prompt-ok " + $title)
            $ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 1200
        }

        $newFolder = Wait-UiaByName $inventoryRoot 'New folder' 10
        if ($null -eq $newFolder) { throw "The New folder button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $newFolder.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($newFolder.Current.IsEnabled -eq $false) { throw "The New folder button stayed disabled." }
        Write-Output 'GUI_INVENTORY_CREATE_STEP new-folder'
        $newFolder.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Write-Output 'GUI_INVENTORY_CREATE_STEP folder-prompt'
        Invoke-TextPrompt 'New folder' $folderName
        $folderItem = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $folderItem) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                if ($treeItem.Current.Name.StartsWith($folderName + ', folder', [System.StringComparison]::Ordinal)) {
                    $folderItem = $treeItem
                    break
                }
            }
            if ($null -eq $folderItem) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $folderItem) { throw "The new folder did not appear in the inventory tree." }

        $newNotecard = Wait-UiaByName $inventoryRoot 'New notecard' 10
        if ($null -eq $newNotecard) { throw "The New notecard button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $newNotecard.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($newNotecard.Current.IsEnabled -eq $false) { throw "The New notecard button stayed disabled." }
        Write-Output 'GUI_INVENTORY_CREATE_STEP notecard'
        $newNotecard.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Invoke-TextPrompt 'New notecard' $notecardName
        $notecardEditor = Wait-WindowTitle $viewer 'Notecard' 30
        if ($notecardEditor -eq [IntPtr]::Zero) { throw "The notecard editor did not open." }
        Close-NativeWindow $notecardEditor

        $newScript = Wait-UiaByName $inventoryRoot 'New script' 10
        if ($null -eq $newScript) { throw "The New script button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $newScript.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($newScript.Current.IsEnabled -eq $false) { throw "The New script button stayed disabled." }
        Write-Output 'GUI_INVENTORY_CREATE_STEP script'
        $newScript.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Invoke-TextPrompt 'New script' $scriptName
        $scriptEditor = Wait-WindowTitle $viewer 'Script' 30
        if ($scriptEditor -eq [IntPtr]::Zero) { throw "The script editor did not open." }
        Close-NativeWindow $scriptEditor

        $foundNotecard = $false
        $foundScript = $false
        $folderSummary = ''
        $afterFolders = -1
        $afterItems = -1
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and ($foundNotecard -eq $false -or $foundScript -eq $false -or $afterItems -lt 0)) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                $name = $treeItem.Current.Name
                if ($name.StartsWith($notecardName + ',', [System.StringComparison]::Ordinal)) { $foundNotecard = $true }
                if ($name.StartsWith($scriptName + ',', [System.StringComparison]::Ordinal)) { $foundScript = $true }
                if ($name.StartsWith($folderName + ', folder', [System.StringComparison]::Ordinal)) { $folderSummary = $name }
                if ($name -match $rootPattern) {
                    $afterFolders = [int]$Matches[1]
                    $afterItems = [int]$Matches[2]
                }
            }
            if ($foundNotecard -eq $false -or $foundScript -eq $false -or $afterItems -lt 0) {
                Start-Sleep -Milliseconds 500
            }
        }
        if ($foundNotecard -eq $false) { throw "The new notecard did not appear in the inventory tree." }
        if ($foundScript -eq $false) { throw "The new script did not appear in the inventory tree." }
        if ($folderSummary -notlike '*2 items*') { throw "The new folder did not count the two created items." }
        if ($afterItems -lt $beforeItems + 2) { throw "The inventory root item count did not include the created items." }
        if ($afterFolders -lt $beforeFolders + 1) { throw "The inventory root folder count did not include the created folder." }
        Write-Output ("GUI_INVENTORY_CREATE_OK beforeFolders=" + $beforeFolders + " afterFolders=" + $afterFolders + " beforeItems=" + $beforeItems + " afterItems=" + $afterItems)
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyPickTeleport) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $profileButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'My profile'
        if ($null -eq $profileButton) { throw "The My profile left-rail button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $profileButton.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($profileButton.Current.IsEnabled -eq $false) { throw "The My profile button stayed disabled." }
        Write-Output 'GUI_PICK_CREATE_STEP open-profile'
        $profileButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $profileWindow = Wait-WindowTitle $viewer 'Profile' 20
        if ($profileWindow -eq [IntPtr]::Zero) { throw "The profile window did not open for pick checks." }
        $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
        $picksTab = Wait-UiaByName $profileRoot 'Picks tab' 10
        if ($null -eq $picksTab) { throw "The profile Picks tab was not found." }
        $picksTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 600

        $nonce = Get-Date -Format 'HHmmss'
        $pickName = "GUI pick $nonce"
        $newPick = Wait-UiaByName $profileRoot 'New pick' 10
        if ($null -eq $newPick) { throw "The New pick button was not found." }
        $newPick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $pickEditor = Wait-WindowTitle $viewer 'Edit pick' 15
        if ($pickEditor -eq [IntPtr]::Zero) { throw "The pick editor did not open." }
        $pickEditorRoot = [System.Windows.Automation.AutomationElement]::FromHandle($pickEditor)
        $pickNameBox = Wait-UiaByName $pickEditorRoot 'Pick name' 10
        if ($null -eq $pickNameBox) { throw "The pick name field was not found." }
        $pickNameBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($pickName)
        $savePick = Find-UiaByTypeAndName $pickEditorRoot ([System.Windows.Automation.ControlType]::Button) 'Save pick'
        if ($null -eq $savePick) { throw "The Save pick button was not found." }
        Write-Output 'GUI_PICK_CREATE_STEP save'
        $savePick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $pickElement = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $pickElement) {
            $pickElement = Find-UiaByName $profileRoot ('Pick ' + $pickName)
            if ($null -eq $pickElement) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $pickElement) { throw "The new pick did not appear in the profile." }
        $listItem = $pickElement
        while ($null -ne $listItem -and $listItem.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) {
            $listItem = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($listItem)
        }
        if ($null -eq $listItem) { throw "The new pick row was not selectable." }
        $listItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()

        $teleportPick = Find-UiaByTypeAndName $profileRoot ([System.Windows.Automation.ControlType]::Button) 'Teleport'
        if ($null -eq $teleportPick) { throw "The profile pick Teleport button was not found." }
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline -and $teleportPick.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 500 }
        if ($teleportPick.Current.IsEnabled -eq $false) {
            $shot = Save-Screenshot $profileWindow 'fopslop-live-pick-disabled.png'
            throw ("The pick Teleport button stayed disabled. Screenshot: " + $shot)
        }
        Write-Output 'GUI_PICK_TELEPORT_OK'

        $deletePick = Find-UiaByTypeAndName $profileRoot ([System.Windows.Automation.ControlType]::Button) 'Delete pick'
        if ($null -ne $deletePick -and $deletePick.Current.IsEnabled) {
            $deletePick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $confirmWindow = Wait-WindowTitle $viewer 'Delete pick' 10
            if ($confirmWindow -ne [IntPtr]::Zero) {
                $confirmRoot = [System.Windows.Automation.AutomationElement]::FromHandle($confirmWindow)
                $yes = Find-UiaByTypeAndName $confirmRoot ([System.Windows.Automation.ControlType]::Button) 'Yes, continue'
                if ($null -ne $yes) { $yes.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
                Start-Sleep -Milliseconds 1200
            }
        }
        Close-NativeWindow $profileWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyGroupLeave) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Search directory'
        $searchWindow = Wait-WindowTitle $viewer 'Search directory' 20
        if ($searchWindow -eq [IntPtr]::Zero) { throw "The directory search window did not open." }
        $searchRoot = [System.Windows.Automation.AutomationElement]::FromHandle($searchWindow)

        $category = Wait-UiaByName $searchRoot 'Search category' 10
        if ($null -eq $category) { throw "The search category selector was not found." }
        $category.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 500
        $groupsOption = Find-UiaByTypeAndName $category ([System.Windows.Automation.ControlType]::ListItem) 'Groups'
        if ($null -eq $groupsOption) {
            $desktop = [System.Windows.Automation.AutomationElement]::RootElement
            $groupsOption = Find-UiaByTypeAndName $desktop ([System.Windows.Automation.ControlType]::ListItem) 'Groups'
        }
        if ($null -eq $groupsOption) { throw "The Groups search category was not found." }
        $groupsOption.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500

        $searchText = Wait-UiaByName $searchRoot 'Search text' 10
        if ($null -eq $searchText) { throw "The search text field was not found." }
        $searchText.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('sandbox')
        $searchButton = Wait-UiaByName $searchRoot 'Search' 10
        if ($null -eq $searchButton) { throw "The Search button was not found." }
        $searchButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $results = Wait-UiaByName $searchRoot 'Search results' 10
        if ($null -eq $results) { throw "The search results list was not found." }
        $resultCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $firstResult = $null
        $deadline = (Get-Date).AddSeconds(40)
        while ((Get-Date) -lt $deadline -and $null -eq $firstResult) {
            $resultItems = $results.FindAll([System.Windows.Automation.TreeScope]::Children, $resultCondition)
            if ($resultItems.Count -gt 0) { $firstResult = $resultItems[0] }
            if ($null -eq $firstResult) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $firstResult) { throw "The group search returned no results." }
        $firstResult.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500

        $groupInfo = Wait-UiaByName $searchRoot 'Group info' 10
        if ($null -eq $groupInfo) { throw "The Group info action was not available for the search result." }
        $groupInfo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupWindow = Wait-WindowTitle $viewer 'Group' 20
        if ($groupWindow -eq [IntPtr]::Zero) { throw "The Group Info window did not open from the search result." }
        $groupRoot = [System.Windows.Automation.AutomationElement]::FromHandle($groupWindow)
        Start-Sleep -Seconds 5
        $leave = Find-UiaByTypeAndName $groupRoot ([System.Windows.Automation.ControlType]::Button) 'Leave group'
        if ($null -eq $leave) { throw "The Group Info Leave group button was not found." }
        if ($leave.Current.IsEnabled) {
            $shot = Save-Screenshot $groupWindow 'fopslop-live-group-leave-enabled.png'
            throw ("Leave group was enabled for a group the search account has not joined. Screenshot: " + $shot)
        }
        Write-Output 'GUI_GROUP_LEAVE_DISABLED_OK'
        Close-NativeWindow $groupWindow
        Close-NativeWindow $searchWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyAboutLand) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $regionButton = Wait-UiaByName $root 'Open About Land' 10
        if ($null -eq $regionButton) { throw "The About Land region button was not found." }
        $regionButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $aboutWindow = Wait-WindowTitle $viewer 'About Land' 25
        if ($aboutWindow -eq [IntPtr]::Zero) { throw "The About Land window did not open." }
        $aboutRoot = [System.Windows.Automation.AutomationElement]::FromHandle($aboutWindow)
        Start-Sleep -Seconds 8
        $aboutAllCondition = [System.Windows.Automation.Condition]::TrueCondition

        function Select-AboutTab([string]$name) {
            $tab = Wait-UiaByName $aboutRoot $name 10
            if ($null -eq $tab) { throw "The About Land '$name' was not found." }
            $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 500
        }

        function Read-AboutEdit([string]$name) {
            $edit = Find-UiaEditByName $aboutRoot $name
            if ($null -eq $edit) { return $null }
            try { return $edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { return $edit.Current.Name }
        }

        Select-AboutTab 'General land information'
        $description = Read-UiaTextById $aboutRoot 'ParcelDescription' 15
        if ([string]::IsNullOrWhiteSpace($description)) { throw "About Land General did not show a parcel description state." }
        $ownerLink = Find-UiaByAutomationId $aboutRoot 'OwnerProfileLink'
        if ($null -eq $ownerLink) { throw "About Land General did not expose the owner profile link." }
        if ($ownerLink.Current.Name -like '*Owned by*') { throw "About Land still labels the owner as boilerplate instead of a plain profile link." }
        Save-Screenshot $aboutWindow 'fopslop-live-about-land-general.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        Select-AboutTab 'Covenant tab'
        $covenant = Read-UiaTextById $aboutRoot 'CovenantText' 15
        if ($null -eq $covenant) { throw "About Land Covenant did not expose covenant text." }

        Select-AboutTab 'Objects tab'
        $objectOwners = Find-UiaByTypeAndName $aboutRoot ([System.Windows.Automation.ControlType]::List) 'Object owners on this parcel'
        if ($null -eq $objectOwners) { throw "About Land Objects did not expose the object-owner list." }
        $objectOwnerCount = $objectOwners.FindAll([System.Windows.Automation.TreeScope]::Children, $aboutAllCondition).Count

        Select-AboutTab 'Options tab'
        foreach ($optionName in @('Everyone can edit terrain', 'Everyone can fly', 'Everyone can build', 'Group can build',
                'Everyone can run scripts', 'Group can run scripts', 'Safe no damage', 'No pushing',
                'Show place in search', 'Moderate content', 'Avatars on other parcels can see and chat with avatars on this parcel',
                'Parcel snapshot UUID', 'Set landing point to my position', 'Clear landing point',
                'Teleport to landing point', 'Teleport routing')) {
            if ($null -eq (Find-UiaByName $aboutRoot $optionName)) {
                throw "About Land Options is missing '$optionName'."
            }
        }
        Save-Screenshot $aboutWindow 'fopslop-live-about-land-options.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        Select-AboutTab 'Media tab'
        $mediaType = Read-AboutEdit 'Parcel media type'
        $mediaUrl = Read-AboutEdit 'Parcel media home page'
        $mediaDescription = Read-AboutEdit 'Parcel media description'
        $mediaTexture = Read-AboutEdit 'Parcel media replacement texture UUID'
        $mediaWidth = Read-AboutEdit 'Parcel media width'
        $mediaHeight = Read-AboutEdit 'Parcel media height'
        if ($null -eq $mediaType -or $null -eq $mediaUrl -or $null -eq $mediaDescription -or
            $null -eq $mediaTexture -or $null -eq $mediaWidth -or $null -eq $mediaHeight) {
            throw "About Land Media did not expose every editable media field."
        }
        if ($null -eq (Find-UiaByName $aboutRoot 'Auto scale parcel media')) { throw "About Land Media is missing auto scale." }
        if ($null -eq (Find-UiaByName $aboutRoot 'Loop parcel media')) { throw "About Land Media is missing loop." }
        Save-Screenshot $aboutWindow 'fopslop-live-about-land-media.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        Select-AboutTab 'Sound tab'
        $musicUrl = Read-AboutEdit 'Parcel music URL'
        if ($null -eq $musicUrl) { throw "About Land Sound did not expose the music URL field." }
        foreach ($soundName in @('Restrict gesture and object sounds to this parcel', 'Allow avatar sounds from everyone',
                'Allow avatar sounds from group members', 'Enable voice on this parcel',
                'Restrict voice to this parcel', 'Restrict media on a prim to this parcel')) {
            if ($null -eq (Find-UiaByName $aboutRoot $soundName)) {
                throw "About Land Sound is missing '$soundName'."
            }
        }
        if ($null -eq (Find-UiaByName $aboutRoot 'Save land changes')) { throw "About Land did not expose Save changes." }
        Save-Screenshot $aboutWindow 'fopslop-live-about-land-sound.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        Select-AboutTab 'Access tab'
        $allowed = Find-UiaByTypeAndName $aboutRoot ([System.Windows.Automation.ControlType]::List) 'Allowed residents'
        $banned = Find-UiaByTypeAndName $aboutRoot ([System.Windows.Automation.ControlType]::List) 'Banned residents'
        if ($null -eq $allowed -or $null -eq $banned) { throw "About Land Access did not expose both resident lists." }

        Select-AboutTab 'Experiences tab'
        $experiences = Find-UiaByTypeAndName $aboutRoot ([System.Windows.Automation.ControlType]::List) 'Parcel experiences'
        if ($null -eq $experiences) { throw "About Land Experiences did not expose the experience list." }

        Select-AboutTab 'Environment tab'
        $environment = Read-UiaTextById $aboutRoot 'EnvironmentSummary' 15
        if ([string]::IsNullOrWhiteSpace($environment)) { throw "About Land Environment did not show environment settings." }

        Write-Output ("GUI_ABOUT_LAND_CONTENT_OK description=" + $description.Length + " covenant=" + $covenant.Length + " objectOwners=" + $objectOwnerCount + " media=" + $mediaUrl.Length + " music=" + $musicUrl.Length + " environment=" + $environment.Length)
        Save-Screenshot $aboutWindow 'fopslop-live-about-land.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Close-NativeWindow $aboutWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyMap) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Map'
        $map = Wait-WindowTitle $viewer 'Map' 20
        if ($map -eq [IntPtr]::Zero) { throw "The world map window did not open." }
        $mapRoot = [System.Windows.Automation.AutomationElement]::FromHandle($map)
        $initialViewport = ''
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline) {
            $initialViewport = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($initialViewport -match 'Map surface (\d+) by (\d+)') { break }
            Start-Sleep -Milliseconds 300
        }
        if ($initialViewport -notmatch 'Map surface (\d+) by (\d+)') {
            throw "The map did not report its drawable viewport size: $initialViewport"
        }
        $initialWidth = [int]$Matches[1]
        $initialHeight = [int]$Matches[2]

        [GuiSmokeNative]::ShowWindow($map, 3) | Out-Null
        $maximizedWidth = $initialWidth
        $maximizedHeight = $initialHeight
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline -and ($maximizedWidth -lt $initialWidth + 100 -or $maximizedHeight -lt $initialHeight + 100)) {
            $maximizedViewport = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($maximizedViewport -match 'Map surface (\d+) by (\d+)') {
                $maximizedWidth = [int]$Matches[1]
                $maximizedHeight = [int]$Matches[2]
            }
            if ($maximizedWidth -lt $initialWidth + 100 -or $maximizedHeight -lt $initialHeight + 100) {
                Start-Sleep -Milliseconds 300
            }
        }
        if ($maximizedWidth -lt $initialWidth + 100 -or $maximizedHeight -lt $initialHeight + 100) {
            throw "Maximizing the map window did not enlarge the map surface. Before ${initialWidth}x${initialHeight}, after ${maximizedWidth}x${maximizedHeight}."
        }
        Write-Output ("GUI_MAP_MAXIMIZE_OK width=" + $maximizedWidth + " height=" + $maximizedHeight)

        $searchFocus = Find-UiaEditByName $mapRoot 'Region name to find'
        if ($null -eq $searchFocus) { throw "The map region search box was not found for the focus check." }
        $focusDeadline = (Get-Date).AddSeconds(5)
        $searchHasFocus = $false
        while ((Get-Date) -lt $focusDeadline) {
            if ($searchFocus.Current.HasKeyboardFocus) { $searchHasFocus = $true; break }
            Start-Sleep -Milliseconds 200
        }
        if (-not $searchHasFocus) { throw "Opening the world map did not focus the region name box." }
        Write-Output 'GUI_MAP_SEARCH_FOCUS_OK'

        $zoomIn = Wait-UiaByName $mapRoot 'Zoom in' 10
        if ($null -eq $zoomIn) { throw "The map zoom-in button was not found." }
        $zoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $dots = 0
        $labels = 0
        $deadline = (Get-Date).AddSeconds(35)
        while ((Get-Date) -lt $deadline -and ($dots -le 0 -or $labels -le 0)) {
            $detailText = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($detailText -match '(\d+) anonymous resident dots') { $dots = [int]$Matches[1] }
            if ($detailText -match '(\d+) region names') { $labels = [int]$Matches[1] }
            if ($dots -le 0 -or $labels -le 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($labels -le 0) { throw "The map did not draw region names for the visible regions." }
        if ($dots -le 0) { throw "The map did not load anonymous resident dots for the visible regions." }

        $statusText = ''
        $regionsLoaded = 0
        $matchedOnce = $false
        $deadline = (Get-Date).AddSeconds(25)
        while ((Get-Date) -lt $deadline) {
            $statusText = Read-UiaTextById $mapRoot 'MapStatus' 1
            $detailText = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($null -ne $statusText -and $statusText -match '(\d+) regions loaded') {
                $regionsLoaded = [int]$Matches[1]
            }
            if ($null -ne $detailText -and $detailText -match '(\d+) region names') {
                $labels = [int]$Matches[1]
            }
            if ($regionsLoaded -gt 0 -and $labels -eq $regionsLoaded) {
                if ($matchedOnce) { break }
                $matchedOnce = $true
            }
            else {
                $matchedOnce = $false
            }
            Start-Sleep -Milliseconds 700
        }
        if ($regionsLoaded -le 0) { throw "The map status did not report its loaded region count: $statusText" }
        if ($labels -ne $regionsLoaded) {
            throw "The map drew $labels region labels but loaded $regionsLoaded regions."
        }
        $regionList = Find-UiaByAutomationId $mapRoot 'MapRegionList'
        if ($null -eq $regionList) { throw "The Regions in view list was not found." }
        Write-Output ("GUI_MAP_LABELS_OK labels=" + $labels + " regions=" + $regionsLoaded)
        Write-Output ("GUI_MAP_DOTS_OK " + $dots)

        # The estimate layer has its own toggle. Hiding it must remove the anonymous dots while
        # connected regions continue to use live named dots.
        $estimateFilter = Wait-UiaByName $mapRoot 'Show estimated resident dots' 10
        if ($null -eq $estimateFilter) { throw "The estimated resident dot layer toggle was not found." }
        $estimateToggle = $estimateFilter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $estimateToggle.Toggle()
        Start-Sleep -Milliseconds 700
        $hiddenEstimates = Read-UiaHelpTextById $mapRoot 'MapStatus' 5
        if ($hiddenEstimates -notmatch 'Estimated resident dots are hidden') {
            throw "Hiding the estimated resident dot layer did not update the map summary: $hiddenEstimates"
        }
        $estimateToggle.Toggle()
        Start-Sleep -Milliseconds 700
        $restoredEstimates = Read-UiaHelpTextById $mapRoot 'MapStatus' 5
        if ($restoredEstimates -notmatch '(\d+) anonymous resident dots') {
            throw "Showing the estimated resident dot layer again did not restore the dot summary: $restoredEstimates"
        }
        Write-Output 'GUI_MAP_ESTIMATE_TOGGLE_OK'

        $zoomOut = Wait-UiaByName $mapRoot 'Zoom out' 10
        if ($null -eq $zoomOut) { throw "The map zoom-out button was not found." }
        $zoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $zoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if ($null -eq (Wait-UiaByName $mapRoot 'Zoom 3 of 8' 10)) { throw "Zoom out did not reach zoom level 3." }

        $labels = 0
        $regionsLoaded = 0
        $matchedOnce = $false
        $deadline = (Get-Date).AddSeconds(35)
        while ((Get-Date) -lt $deadline) {
            $statusText = Read-UiaTextById $mapRoot 'MapStatus' 1
            $detailText = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($null -ne $statusText -and $statusText -match '(\d+) regions loaded') {
                $regionsLoaded = [int]$Matches[1]
            }
            if ($null -ne $detailText -and $detailText -match '(\d+) region names') {
                $labels = [int]$Matches[1]
            }
            if ($regionsLoaded -gt 2 -and $labels -eq $regionsLoaded) {
                if ($matchedOnce) { break }
                $matchedOnce = $true
            }
            else {
                $matchedOnce = $false
            }
            Start-Sleep -Milliseconds 700
        }
        if ($regionsLoaded -le 2 -or $labels -ne $regionsLoaded) {
            throw "Zoomed-out map labels did not match its regions: labels=$labels regions=$regionsLoaded."
        }
        Write-Output ("GUI_MAP_ZOOM_LABELS_OK labels=" + $labels + " regions=" + $regionsLoaded)

        # A single click must move the destination fields and leave a visible target marker.
        $regionList = Find-UiaByAutomationId $mapRoot 'MapRegionList'
        $targetXEdit = Find-UiaEditByName $mapRoot 'Destination X'
        $targetYEdit = Find-UiaEditByName $mapRoot 'Destination Y'
        if ($null -eq $regionList) {
            throw "The region list was not found for the target-marker check."
        }
        if ($null -eq $targetXEdit) { throw "The Destination X field was not found." }
        if ($null -eq $targetYEdit) { throw "The Destination Y field was not found." }
        $beforeTargetX = $targetXEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        $beforeTargetY = $targetYEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        $listBounds = $regionList.Current.BoundingRectangle
        $clickX = [int]($listBounds.Left - 200)
        $clickY = [int]($listBounds.Top + $listBounds.Height * 0.6)
        [GuiSmokeNative]::SetForegroundWindow($map) | Out-Null
        [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
        Start-Sleep -Milliseconds 200
        [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 700
        $afterTargetX = $targetXEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        $afterTargetY = $targetYEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
        if ($afterTargetX -eq $beforeTargetX -and $afterTargetY -eq $beforeTargetY) {
            throw "A single map click did not update the destination point."
        }
        Write-Output ("GUI_MAP_TARGET_MARKER_OK " + $afterTargetX + "," + $afterTargetY)

        # Zoom fully out. The region and resident-dot requests must stay bounded, the map must
        # keep drawing the nearest regions, and no map refresh error may appear.
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq (Find-UiaByName $mapRoot 'Zoom 8 of 8')) {
            if ($zoomOut.Current.IsEnabled) {
                $zoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            }
            Start-Sleep -Milliseconds 350
        }
        if ($null -eq (Find-UiaByName $mapRoot 'Zoom 8 of 8')) { throw "Zoom out did not reach zoom level 8." }
        if ($null -eq (Find-UiaByName $mapRoot 'Show infohubs')) { throw "The infohub layer filter was not found." }
        if ($null -eq (Find-UiaByName $mapRoot 'Show land for sale')) { throw "The land-for-sale layer filter was not found." }
        foreach ($eventFilter in @('Show general events', 'Show moderate events', 'Show adult events')) {
            if ($null -eq (Find-UiaByName $mapRoot $eventFilter)) { throw "The '$eventFilter' filter was not found." }
        }

        $deadline = (Get-Date).AddSeconds(90)
        $limitStatus = ''
        $limitLabels = -1
        $limitDots = ''
        $limitMarkers = ''
        while ((Get-Date) -lt $deadline) {
            $limitStatus = Read-UiaTextById $mapRoot 'MapStatus' 1
            $limitDetail = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            $limitLabels = -1
            if ($null -ne $limitDetail -and $limitDetail -match '(\d+) region names') {
                $limitLabels = [int]$Matches[1]
            }
            if ($null -ne $limitDetail -and $limitDetail -match '\d+ infohub icons, \d+ land-for-sale icons, \d+ event icons shown') {
                $limitMarkers = $limitDetail
            }
            if ($null -ne $limitStatus -and $limitStatus -like 'Showing the central*' -and
                $limitLabels -eq 0 -and $limitDetail -like '*zoom 3 or closer*' -and
                $null -ne $limitMarkers) {
                break
            }
            Start-Sleep -Milliseconds 700
        }
        if ($limitStatus -notlike 'Showing the central*') {
            throw "The fully zoomed-out map did not report its region limit: $limitStatus"
        }
        if ($limitLabels -ne 0) {
            throw "Region names were not hidden beyond zoom level 3: $limitLabels"
        }
        if ($limitDetail -notlike '*zoom 3 or closer*') {
            throw "The fully zoomed-out map did not hide resident dots: $limitDetail"
        }
        $deadline = (Get-Date).AddSeconds(90)
        $landSaleCount = 0
        $eventCount = 0
        while ((Get-Date) -lt $deadline) {
            $limitMarkers = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($null -eq $limitMarkers) { Start-Sleep -Milliseconds 500; continue }
            if ($limitMarkers -match '(\d+) infohub icons, (\d+) land-for-sale icons, (\d+) event icons shown') {
                $landSaleCount = [int]$Matches[2]
                $eventCount = [int]$Matches[3]
                if ($landSaleCount -gt 0 -and $eventCount -gt 0) { break }
            }
            Start-Sleep -Milliseconds 700
        }
        if ($limitMarkers -notmatch '(\d+) infohub icons, (\d+) land-for-sale icons, (\d+) event icons shown') {
            throw "The map marker summary was not available: $limitMarkers"
        }
        $markerTotal = [int]$Matches[1] + [int]$Matches[2] + [int]$Matches[3]
        if ($markerTotal -le 0) {
            throw "The map did not load any infohub, land-for-sale, or event markers: $limitMarkers"
        }
        $initialInfohubs = [int]$Matches[1]
        $initialEvents = [int]$Matches[3]
        $infohubFilter = Wait-UiaByName $mapRoot 'Show infohubs' 10
        $generalEventFilter = Wait-UiaByName $mapRoot 'Show general events' 10
        if ($null -eq $infohubFilter -or $null -eq $generalEventFilter) {
            throw "The map layer filters were not found."
        }
        $infohubToggle = $infohubFilter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $infohubToggle.Toggle()
        Start-Sleep -Milliseconds 500
        $filteredMarkers = Read-UiaHelpTextById $mapRoot 'MapStatus' 5
        if ($filteredMarkers -notmatch '0 infohub icons,') {
            throw "Hiding infohubs did not remove their markers: $filteredMarkers"
        }
        $infohubToggle.Toggle()
        Start-Sleep -Milliseconds 500
        $restoredMarkers = Read-UiaHelpTextById $mapRoot 'MapStatus' 5
        if ($restoredMarkers -notmatch '(\d+) infohub icons,' -or [int]$Matches[1] -ne $initialInfohubs) {
            throw "Showing infohubs again did not restore their markers: $restoredMarkers"
        }
        $generalEventToggle = $generalEventFilter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $generalEventToggle.Toggle()
        Start-Sleep -Milliseconds 500
        $filteredEvents = Read-UiaHelpTextById $mapRoot 'MapStatus' 5
        if ($filteredEvents -match '(\d+) event icons shown' -and [int]$Matches[1] -ge $initialEvents) {
            throw "Hiding general events did not reduce the event marker count: $filteredEvents"
        }
        $generalEventToggle.Toggle()
        Write-Output 'GUI_MAP_LAYER_FILTERS_OK'
        $mapError = Find-UiaByAutomationId $mapRoot 'MapError'
        if ($null -ne $mapError) { throw "The fully zoomed-out map reported an error: $($mapError.Current.Name)" }
        Write-Output ("GUI_MAP_ZOOM_LIMIT_OK labels=" + $limitLabels + " " + $limitMarkers)

        # The four welcome-area infohubs meet at the Ahern/Morris/Dore/Bonifacio corner.
        $mapSearch = Find-UiaEditByName $mapRoot 'Region name to find'
        if ($null -eq $mapSearch) { throw "The map region search box was not found." }
        $mapSearch.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Ahern')
        Start-Sleep -Milliseconds 300
        $mapFind = Find-UiaByTypeAndName $mapRoot ([System.Windows.Automation.ControlType]::Button) 'Find'
        if ($null -eq $mapFind) { throw "The map Find button was not found." }
        [GuiSmokeNative]::SetForegroundWindow($map) | Out-Null
        try { $mapSearch.SetFocus() } catch { }
        Start-Sleep -Milliseconds 300
        [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
        $ahernFound = $false
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline) {
            $ahernStatus = Read-UiaTextById $mapRoot 'MapStatus' 1
            if ($null -ne $ahernStatus -and $ahernStatus -like '*Ahern*') {
                $ahernFound = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $ahernFound) { throw "The map did not find Ahern." }
        $mapZoomIn = Wait-UiaByName $mapRoot 'Zoom in' 10
        if ($null -eq $mapZoomIn) { throw "The map zoom-in button was not found for the infohub check." }
        for ($index = 0; $index -lt 6; $index++) {
            $mapZoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 400
        }

        # At the most detailed tile level the map keeps magnifying the drawing so it can match
        # the mini map's maximum detail. Confirm the extra three zoom steps are reachable.
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline) {
            if ($mapZoomIn.Current.IsEnabled) {
                $mapZoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 350
            }
            else {
                break
            }
        }
        $detailZoomText = Read-UiaTextById $mapRoot 'MapZoomText' 6
        if ($detailZoomText -notlike '*detail 8*') {
            throw "The world map did not reach its maximum detail zoom: $detailZoomText"
        }
        Write-Output ("GUI_MAP_DETAIL_ZOOM_OK " + $detailZoomText)

        Start-Sleep -Seconds 2
        Save-Screenshot $map 'fopslop-live-map-ahern.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_MAP_AHERN_OK'
        Save-Screenshot $map 'fopslop-live-map-focused.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Close-NativeWindow $map
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyGroupInfo) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $groupsButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Open groups'
        if ($null -eq $groupsButton) { throw "The Groups left-rail button was not found." }
        $groupsButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $peopleWindow = Wait-WindowTitle $viewer 'People and world' 20
        if ($peopleWindow -eq [IntPtr]::Zero) { throw "The People and world window did not open." }
        $peopleRoot = [System.Windows.Automation.AutomationElement]::FromHandle($peopleWindow)
        $groupsTab = Wait-UiaByName $peopleRoot 'Groups panel' 10
        if ($null -eq $groupsTab) { throw "The Groups panel tab was not found." }
        $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $groupsList = Wait-UiaByName $peopleRoot 'Groups list' 10
        if ($null -eq $groupsList) { throw "The Groups list was not found." }
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $firstGroup = $null
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq $firstGroup) {
            $groupItems = $groupsList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)
            if ($groupItems.Count -gt 0) {
                foreach ($candidate in $groupItems) {
                    if ($candidate.Current.Name.StartsWith('Bad Coders', [System.StringComparison]::Ordinal)) {
                        $firstGroup = $candidate
                        break
                    }
                }
                if ($null -eq $firstGroup) { $firstGroup = $groupItems[0] }
            }
            if ($null -eq $firstGroup) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $firstGroup) { throw "The Groups list was empty." }
        $firstGroup.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $firstGroup.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $groupMenuCondition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::MenuItem)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                'View Info')))
        $groupMenu = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $groupMenu) {
            $groupMenu = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $groupMenuCondition)
            if ($null -eq $groupMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $groupMenu) { throw "The group context menu did not open." }
        $groupMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupWindow = Wait-WindowTitle $viewer 'Group' 20
        if ($groupWindow -eq [IntPtr]::Zero) { throw "The Group Info window did not open." }
        $groupRoot = [System.Windows.Automation.AutomationElement]::FromHandle($groupWindow)
        $groupDescription = Read-UiaTextById $groupRoot 'GroupDescription' 30
        if ([string]::IsNullOrWhiteSpace($groupDescription)) { throw "Group General did not show the description as readable text." }
        if ($null -ne (Find-UiaEditByName $groupRoot 'Group description')) { throw "Group description is still presented as an editable-looking text box." }
        if ($null -eq (Find-UiaByAutomationId $groupRoot 'MyGroupSettings')) { throw "The compact My group settings section was not found." }
        $founderLink = Find-UiaButtonStartingWith $groupRoot 'Open group founder'
        if ($null -eq $founderLink) {
            throw "The group founder was not exposed as a clickable profile link."
        }
        $founderLink.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $founderProfile = Wait-WindowTitle $viewer 'Profile' 20
        if ($founderProfile -eq [IntPtr]::Zero) { throw "The founder link did not open a profile." }
        Close-NativeWindow $founderProfile
        $membersTab = Wait-UiaByName $groupRoot 'Group members and roles tab' 10
        if ($null -eq $membersTab) { throw "The group members and roles tab was not found." }
        $membersTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $membersList = Wait-UiaByName $groupRoot 'Group members' 10
        if ($null -eq $membersList) { throw "The group members list was not found." }
        $deadline = (Get-Date).AddSeconds(45)
        $memberCount = 0
        while ((Get-Date) -lt $deadline -and $memberCount -eq 0) {
            $memberCount = $membersList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition).Count
            if ($memberCount -eq 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($memberCount -eq 0) { throw "The group members list did not auto-load." }

        $reloadRoles = Wait-UiaByName $groupRoot 'Reload roles' 10
        if ($null -eq $reloadRoles) { throw "The Reload roles button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $reloadRoles.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        if ($reloadRoles.Current.IsEnabled) {
            $reloadRoles.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        $memberItems = $membersList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)
        if ($memberItems.Count -eq 0) { throw "The group members list was empty after loading." }
        $memberItems[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        $assignedRoles = $null
        $abilities = $null
        $roleCheckCount = 0
        $abilityCheckCount = 0
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::CheckBox)
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline -and $roleCheckCount -eq 0) {
            $assignedRoles = Find-UiaByAutomationId $groupRoot 'AssignedRolesList'
            $abilities = Find-UiaByAutomationId $groupRoot 'MemberAbilitiesList'
            if ($null -ne $assignedRoles) {
                $roleCheckCount = $assignedRoles.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition).Count
            }
            if ($null -ne $abilities) {
                $abilityCheckCount = $abilities.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition).Count
            }
            if ($roleCheckCount -eq 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($roleCheckCount -eq 0) { throw "The selected member did not show any assigned-role checkboxes." }
        if ($abilityCheckCount -eq 0) { throw "The selected member did not show any human-readable ability checkboxes." }
        $rawPowerText = $null
        foreach ($textElement in $groupRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Text)))) {
            if ($textElement.Current.Name -match 'powers?\s*[:=]?\s*\d{4,}') { $rawPowerText = $textElement.Current.Name; break }
        }
        if ($null -ne $rawPowerText) { throw "Raw group powers were shown: $rawPowerText" }
        $roleCount = $roleCheckCount
        Save-Screenshot $groupWindow 'fopslop-live-group-members.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

        $landTab = Wait-UiaByName $groupRoot 'Group land and money tab' 10
        $landTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 1
        $loadAccount = Wait-UiaByName $groupRoot 'Load group account' 10
        if ($null -ne $loadAccount -and $loadAccount.Current.IsEnabled) {
            $loadAccount.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        $deadline = (Get-Date).AddSeconds(60)
        $accountText = ''
        while ((Get-Date) -lt $deadline -and $accountText.Length -eq 0) {
            $accountText = Read-UiaTextById $groupRoot 'GroupAccountSummary' 1
            if ($null -eq $accountText) { $accountText = '' }
            if ($accountText -like 'Loading the group account*' -or $accountText.Length -eq 0) {
                $accountText = ''
                Start-Sleep -Milliseconds 500
            }
        }
        if ($accountText -notlike '*Balance: L$*') { throw "The group account summary did not load." }

        $experiencesTab = Wait-UiaByName $groupRoot 'Group experiences tab' 10
        $experiencesTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 1
        $loadExperiences = Wait-UiaByName $groupRoot 'Load group experiences' 10
        if ($null -ne $loadExperiences -and $loadExperiences.Current.IsEnabled) {
            $loadExperiences.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        $experiencesList = Wait-UiaByName $groupRoot 'Group experiences' 10
        if ($null -eq $experiencesList) { throw "The group experiences list was not found." }
        Start-Sleep -Seconds 3
        Write-Output ("GUI_GROUP_INFO_SECTIONS_OK members=" + $memberCount + " roles=" + $roleCount)
        Save-Screenshot $groupWindow 'fopslop-live-group-info.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Close-NativeWindow $groupWindow
        Close-NativeWindow $peopleWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyLibraryActions) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $inventoryButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Inventory'
        if ($null -eq $inventoryButton) { throw "The Inventory left-rail button was not found." }
        $inventoryButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $inventory = Wait-WindowTitle $viewer 'Inventory' 20
        if ($inventory -eq [IntPtr]::Zero) { throw "The inventory window did not open for Library checks." }
        $inventoryRoot = [System.Windows.Automation.AutomationElement]::FromHandle($inventory)
        $inventoryTree = Wait-UiaByName $inventoryRoot 'Inventory folders and items' 15
        if ($null -eq $inventoryTree) { throw "The inventory tree was not found for Library checks." }
        $treeItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TreeItem)
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement

        function Get-TreeItemByPrefix([string]$prefix, $parentItem) {
            $deadline = (Get-Date).AddSeconds(30)
            while ((Get-Date) -lt $deadline) {
                foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                    if ($treeItem.Current.Name.StartsWith($prefix, [System.StringComparison]::Ordinal) -eq $false) { continue }
                    if ($null -eq $parentItem) { return $treeItem }
                    $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                    if ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem) {
                        if (($parent.GetRuntimeId() -join ':') -eq ($parentItem.GetRuntimeId() -join ':')) { return $treeItem }
                    }
                }
                Start-Sleep -Milliseconds 500
            }
            return $null
        }

        function Invoke-InventoryMenu([string]$menuPrefix, $item) {
            [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
            Start-Sleep -Milliseconds 300
            $item.SetFocus()
            $rect = $item.Current.BoundingRectangle
            $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
            try {
                $clickX = [int]($rect.X + [Math]::Min(150, $rect.Width / 2))
                $clickY = [int]($rect.Y + $rect.Height / 2)
                [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
                Start-Sleep -Milliseconds 250
                [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
                [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
            }
            finally {
                [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
            }
            Start-Sleep -Milliseconds 500
            [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
            $menuItem = $null
            $deadline = (Get-Date).AddSeconds(6)
            while ((Get-Date) -lt $deadline -and $null -eq $menuItem) {
                $menuItem = Find-UiaMenuItemStartingWith $desktop $menuPrefix
                if ($null -eq $menuItem) { Start-Sleep -Milliseconds 300 }
            }
            if ($null -eq $menuItem) { throw "The inventory menu did not expose '$menuPrefix'." }
            $menuItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 800
        }

        function Wait-AnnouncementText([string]$needle, [int]$seconds = 30) {
            $deadline = (Get-Date).AddSeconds($seconds)
            while ((Get-Date) -lt $deadline) {
                foreach ($scanRoot in @($inventoryRoot, (Get-UiaRoot $viewer))) {
                    foreach ($element in $scanRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        if ($element.Current.Name -like ('*' + $needle + '*')) { return $true }
                    }
                }
                Start-Sleep -Milliseconds 500
            }
            return $false
        }

        $libraryRoot = Get-TreeItemByPrefix 'Library, folder' $null
        if ($null -eq $libraryRoot) { throw "The Library root was not found in the inventory tree." }
        $libraryRoot.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Seconds 2
        Write-Output 'GUI_LIBRARY_STEP root-expanded'

        $clothing = Get-TreeItemByPrefix 'Body Parts, folder' $libraryRoot
        if ($null -eq $clothing) { throw "The Library Body Parts folder was not found." }
        $clothing.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Seconds 2
        Write-Output 'GUI_LIBRARY_STEP body-parts-expanded'

        $wearable = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $wearable) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                $name = $treeItem.Current.Name
                if ($name -notmatch ', Body Part(,|$)') { continue }
                $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                if ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem -and ($parent.GetRuntimeId() -join ':') -eq ($clothing.GetRuntimeId() -join ':')) {
                    $wearable = $treeItem
                    break
                }
            }
            if ($null -eq $wearable) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $wearable) { throw "No wearable Library item was found in Body Parts." }
        $wearableName = $wearable.Current.Name.Split(',')[0]
        Write-Output ("GUI_LIBRARY_STEP wearable " + $wearableName)

        Invoke-InventoryMenu 'Wear' $wearable
        if (-not (Wait-AnnouncementText ('Wearing ' + $wearableName) 45)) {
            throw "Wearing the Library item was not confirmed."
        }
        Write-Output 'GUI_LIBRARY_WEAR_OK'

        $objectsFolder = Get-TreeItemByPrefix 'Objects, folder' $libraryRoot
        if ($null -eq $objectsFolder) { throw "The Library Objects folder was not found." }
        $objectsFolder.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Seconds 2
        $objectItem = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $objectItem) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                $name = $treeItem.Current.Name
                if ($name -notmatch ', Object(,|$)') { continue }
                $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                if ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem -and ($parent.GetRuntimeId() -join ':') -eq ($objectsFolder.GetRuntimeId() -join ':')) {
                    $objectItem = $treeItem
                    break
                }
            }
            if ($null -eq $objectItem) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $objectItem) { throw "No Library object item was found in Objects." }

        Invoke-InventoryMenu 'Attach to point' $objectItem
        $attachButton = $null
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $null -eq $attachButton) {
            $attachButton = Find-UiaByTypeAndName $desktop ([System.Windows.Automation.ControlType]::Button) 'Attach'
            if ($null -eq $attachButton) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $attachButton) { throw "The attach-point window did not open." }
        $attachButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if (-not (Wait-AnnouncementText 'attached it' 45)) {
            throw "Attaching the Library item was not confirmed."
        }
        Write-Output 'GUI_LIBRARY_ATTACH_OK'

        $rezFolder = Get-TreeItemByPrefix 'Sculpt Prims - Examples, folder' $objectsFolder
        $rezItem = $objectItem
        if ($null -ne $rezFolder) {
            $rezFolder.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
            Start-Sleep -Seconds 2
            $deadline = (Get-Date).AddSeconds(20)
            while ((Get-Date) -lt $deadline) {
                $candidateItem = $null
                foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                    if ($treeItem.Current.Name -notmatch ', Object(,|$)') { continue }
                    $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                    if ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem -and ($parent.GetRuntimeId() -join ':') -eq ($rezFolder.GetRuntimeId() -join ':')) {
                        $candidateItem = $treeItem
                        break
                    }
                }
                if ($null -ne $candidateItem) { $rezItem = $candidateItem; break }
                Start-Sleep -Milliseconds 500
            }
        }

        Invoke-InventoryMenu 'Rez in world' $rezItem
        if (-not (Wait-AnnouncementText 'rezzed it nearby' 60)) {
            throw "Rezzing the Library item was not confirmed."
        }
        Write-Output 'GUI_LIBRARY_REZ_OK'
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyLandmarkTeleport -or $OnlyStaleLandmark) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $inventoryButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Inventory'
        if ($null -eq $inventoryButton) { throw "The Inventory left-rail button was not found." }
        $inventoryButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $inventory = Wait-WindowTitle $viewer 'Inventory' 20
        if ($inventory -eq [IntPtr]::Zero) { throw "The inventory window did not open for landmark checks." }
        $inventoryRoot = [System.Windows.Automation.AutomationElement]::FromHandle($inventory)
        $inventoryTree = Wait-UiaByName $inventoryRoot 'Inventory folders and items' 15
        if ($null -eq $inventoryTree) { throw "The inventory tree was not found for landmark checks." }
        $treeItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::TreeItem)
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement

        function Get-LandmarkTreeItem([string]$prefix, $parentItem) {
            $deadline = (Get-Date).AddSeconds(30)
            while ((Get-Date) -lt $deadline) {
                foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                    if ($treeItem.Current.Name.StartsWith($prefix, [System.StringComparison]::Ordinal) -eq $false) { continue }
                    if ($null -eq $parentItem) { return $treeItem }
                    $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                    if ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem -and ($parent.GetRuntimeId() -join ':') -eq ($parentItem.GetRuntimeId() -join ':')) {
                        return $treeItem
                    }
                }
                Start-Sleep -Milliseconds 500
            }
            return $null
        }

        $personalRoot = Get-LandmarkTreeItem 'My Inventory, folder' $null
        if ($null -eq $personalRoot) { throw "The My Inventory root was not found." }
        if ($OnlyStaleLandmark) {
            $refreshInventory = Find-UiaByTypeAndName $inventoryRoot ([System.Windows.Automation.ControlType]::Button) 'Refresh'
            if ($null -ne $refreshInventory) {
                $refreshInventory.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Seconds 3
                $personalRoot = Get-LandmarkTreeItem 'My Inventory, folder' $null
                if ($null -eq $personalRoot) { throw "The My Inventory root was not found after refreshing inventory." }
            }
        }
        $personalRoot.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        $landmarksFolder = Get-LandmarkTreeItem 'Landmarks, folder' $personalRoot
        if ($null -eq $landmarksFolder -and -not $OnlyStaleLandmark) { throw "The personal Landmarks folder was not found." }
        if ($null -ne $landmarksFolder) {
            $landmarksFolder.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        }
        Start-Sleep -Seconds 2

        $landmark = $null
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline -and $null -eq $landmark) {
            foreach ($treeItem in $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $treeItemCondition)) {
                if ($OnlyStaleLandmark) {
                    if ($treeItem.Current.Name.StartsWith($LandmarkName + ', Landmark', [System.StringComparison]::Ordinal) -eq $false) { continue }
                }
                elseif ($treeItem.Current.Name -notmatch ', Landmark(,|$)') { continue }
                $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
                if ($null -eq $parent -or $parent.Current.ControlType -ne [System.Windows.Automation.ControlType]::TreeItem) { continue }
                $parentId = $parent.GetRuntimeId() -join ':'
                $isRootChild = $parentId -eq ($personalRoot.GetRuntimeId() -join ':')
                $isLandmarksChild = $null -ne $landmarksFolder -and $parentId -eq ($landmarksFolder.GetRuntimeId() -join ':')
                if ($isLandmarksChild -or ($OnlyStaleLandmark -and $isRootChild)) {
                    $landmark = $treeItem
                    break
                }
            }
            if ($null -eq $landmark) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $landmark) {
            if ($OnlyStaleLandmark) { throw "The accepted landmark '$LandmarkName' was not found in My Inventory or Landmarks." }
            throw "No personal landmark was found."
        }
        $landmarkName = $landmark.Current.Name.Split(',')[0]
        Write-Output ("GUI_LANDMARK_STEP selected " + $landmarkName)

        [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
        Start-Sleep -Milliseconds 300
        $landmark.SetFocus()
        $rect = $landmark.Current.BoundingRectangle
        $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            $clickX = [int]($rect.X + [Math]::Min(150, $rect.Width / 2))
            $clickY = [int]($rect.Y + $rect.Height / 2)
            [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
            Start-Sleep -Milliseconds 250
            [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
            [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
        }
        finally {
            [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
        }
        Start-Sleep -Milliseconds 500
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $teleportItem = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $teleportItem) {
            $teleportItem = Find-UiaMenuItemStartingWith $desktop 'Teleport to landmark'
            if ($null -eq $teleportItem) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $teleportItem) { throw "The landmark teleport menu item was not found." }
        $teleportItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        if ($OnlyStaleLandmark) {
            $failure = $null
            $deadline = (Get-Date).AddSeconds(70)
            while ((Get-Date) -lt $deadline -and $null -eq $failure) {
                try {
                    foreach ($element in (Get-UiaRoot $viewer).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                        if ($element.Current.Name -like '*The landmark teleport failed:*') {
                            $failure = $element.Current.Name
                            break
                        }
                    }
                }
                catch { }
                if ($null -eq $failure) { Start-Sleep -Milliseconds 500 }
            }
            if ($null -eq $failure) { throw "The stale landmark teleport did not report a failure." }
            Write-Output ("GUI_STALE_LANDMARK_MESSAGE " + $failure)
            if ($failure -notlike '*no longer exist*' -and $failure -notlike '*not available*') {
                throw "The stale landmark failure was not clear about the unavailable destination: $failure"
            }
            Write-Output 'GUI_STALE_LANDMARK_OK'
            Write-Output 'GUI_LIVE_SMOKE_PASSED'
            exit 0
        }

        $deadline = (Get-Date).AddSeconds(90)
        $arrived = $false
        while ((Get-Date) -lt $deadline -and $arrived -eq $false) {
            try {
                $viewerRootNow = Get-UiaRoot $viewer
                foreach ($element in $viewerRootNow.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ($element.Current.Name -like 'Arrived in*' -or $element.Current.Name -like 'Entered region*') { $arrived = $true; break }
                }
            }
            catch {
                # The main window's automation peer is briefly unavailable during a region transition.
            }
            if ($arrived -eq $false) { Start-Sleep -Milliseconds 500 }
        }
        if ($arrived -eq $false) { throw "The landmark teleport did not report arrival." }
        Write-Output 'GUI_LANDMARK_TELEPORT_OK'

        $viewerRootNow = Get-UiaRoot $viewer
        $regionButton = Wait-UiaByName $viewerRootNow 'Open About Land' 10
        if ($null -eq $regionButton) { throw "The About Land button was not found after the landmark teleport." }
        $regionButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $aboutWindow = Wait-WindowTitle $viewer 'About Land' 20
        if ($aboutWindow -eq [IntPtr]::Zero) { throw "About Land did not open after the landmark teleport." }
        $aboutRoot = [System.Windows.Automation.AutomationElement]::FromHandle($aboutWindow)
        Start-Sleep -Seconds 5
        $soundTab = Wait-UiaByName $aboutRoot 'Sound tab' 10
        if ($null -ne $soundTab) {
            $soundTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 500
            $musicEdit = Find-UiaEditByName $aboutRoot 'Parcel music URL'
            $musicUrl = ''
            if ($null -ne $musicEdit) {
                try { $musicUrl = $musicEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } catch { $musicUrl = '' }
            }
            Close-NativeWindow $aboutWindow
            if ([string]::IsNullOrWhiteSpace($musicUrl) -or $musicUrl -eq 'No music stream.') {
                Write-Output 'GUI_PARCEL_MUSIC_NO_STREAM'
            }
            else {
                $playMusic = Find-UiaByTypeAndName $viewerRootNow ([System.Windows.Automation.ControlType]::Button) 'Play parcel music'
                if ($null -eq $playMusic) { throw "The Play parcel music button was not found." }
                $playMusic.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $started = $false
                $failed = $false
                $deadline = (Get-Date).AddSeconds(20)
                while ((Get-Date) -lt $deadline -and $started -eq $false -and $failed -eq $false) {
                    try {
                        foreach ($element in (Get-UiaRoot $viewer).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                            if ($element.Current.Name -like '*Parcel music started*') { $started = $true; break }
                            if ($element.Current.Name -like '*Parcel music could not be played*') { $failed = $true; break }
                        }
                    }
                    catch { }
                    if ($started -eq $false -and $failed -eq $false) { Start-Sleep -Milliseconds 500 }
                }
                if ($failed) { throw "The parcel music stream could not be played." }
                if ($started -eq $false) { throw "Parcel music did not confirm playback." }
                $volumeSlider = Wait-UiaByName $viewerRootNow 'Parcel music volume' 5
                if ($null -ne $volumeSlider) {
                    try { $volumeSlider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(40) } catch { }
                }
                $stopMusic = Find-UiaByTypeAndName $viewerRootNow ([System.Windows.Automation.ControlType]::Button) 'Stop parcel music'
                if ($null -ne $stopMusic) { $stopMusic.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
                Write-Output 'GUI_PARCEL_MUSIC_OK'
            }
        }
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyProfileLeave) {
        Start-Sleep -Seconds 2
        $peerProfile = Get-SmokeProfile (1 - $AccountIndex)
        $root = Get-UiaRoot $viewer
        Invoke-Menu $root 'View' 'Search directory'
        $searchWindow = Wait-WindowTitle $viewer 'Search directory' 20
        if ($searchWindow -eq [IntPtr]::Zero) { throw "The directory search window did not open." }
        $searchRoot = [System.Windows.Automation.AutomationElement]::FromHandle($searchWindow)
        $category = Wait-UiaByName $searchRoot 'Search category' 10
        if ($null -eq $category) { throw "The search category selector was not found." }
        $category.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        Start-Sleep -Milliseconds 500
        $peopleOption = Find-UiaByTypeAndName $category ([System.Windows.Automation.ControlType]::ListItem) 'People'
        if ($null -eq $peopleOption) {
            $desktop = [System.Windows.Automation.AutomationElement]::RootElement
            $peopleOption = Find-UiaByTypeAndName $desktop ([System.Windows.Automation.ControlType]::ListItem) 'People'
        }
        if ($null -eq $peopleOption) { throw "The People search category was not found." }
        $peopleOption.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $searchText = Wait-UiaByName $searchRoot 'Search text' 10
        $searchText.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($peerProfile.Username)
        $searchButton = Wait-UiaByName $searchRoot 'Search' 10
        $searchButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $results = Wait-UiaByName $searchRoot 'Search results' 10
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $firstResult = $null
        $deadline = (Get-Date).AddSeconds(40)
        while ((Get-Date) -lt $deadline -and $null -eq $firstResult) {
            $resultItems = $results.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)
            if ($resultItems.Count -gt 0) { $firstResult = $resultItems[0] }
            if ($null -eq $firstResult) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $firstResult) { throw "The people search returned no results." }
        $firstResult.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        [GuiSmokeNative]::SetForegroundWindow($searchWindow) | Out-Null
        $firstResult.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $profileMenuItem = $null
        $deadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $deadline -and $null -eq $profileMenuItem) {
            $profileMenuItem = $desktop.FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::NameProperty, 'View profile')))
            if ($null -eq $profileMenuItem) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $profileMenuItem) { throw "The person result context menu did not offer View profile." }
        $profileMenuItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $profileWindow = Wait-WindowTitle $viewer 'Profile' 20
        if ($profileWindow -eq [IntPtr]::Zero) { throw "The resident profile window did not open." }
        $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
        foreach ($actionName in @('Offer teleport', 'Pay', 'Instant message', 'Block')) {
            if ($null -eq (Wait-UiaByName $profileRoot $actionName 10)) {
                throw "The resident profile action '$actionName' was not found."
            }
        }
        if ($null -eq (Find-UiaByName $profileRoot 'Add friend') -and $null -eq (Find-UiaByName $profileRoot 'Remove friend')) {
            throw "The resident profile friend action was not found."
        }
        $groupsTab = Wait-UiaByName $profileRoot 'Groups tab' 15
        if ($null -eq $groupsTab) { throw "The profile Groups tab was not found." }
        $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $profileGroups = Wait-UiaByName $profileRoot 'Profile groups' 15
        if ($null -eq $profileGroups) { throw "The profile groups list was not found." }
        Start-Sleep -Milliseconds 800
        $profileGroupItems = $profileGroups.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)
        if ($profileGroupItems.Count -eq 0) { throw "The resident profile had no visible groups." }
        $checkedGroups = 0
        $verified = $false
        foreach ($profileGroup in $profileGroupItems) {
            if ($checkedGroups -ge 12) { break }
            $checkedGroups++
            $profileGroup.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Milliseconds 1200
            $membershipState = ''
            $deadline = (Get-Date).AddSeconds(10)
            while ((Get-Date) -lt $deadline -and $membershipState.Length -eq 0) {
                foreach ($element in $profileRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ($element.Current.Name -like '*You are not a member*') { $membershipState = 'nonmember'; break }
                    if ($element.Current.Name -like '*You are a member*') { $membershipState = 'member'; break }
                }
                if ($membershipState.Length -eq 0) { Start-Sleep -Milliseconds 300 }
            }
            if ($membershipState -eq 'nonmember') {
                $leave = Find-UiaByTypeAndName $profileRoot ([System.Windows.Automation.ControlType]::Button) 'Leave'
                if ($null -eq $leave) { throw "The profile Leave button was not found." }
                if ($leave.Current.IsEnabled) {
                    $shot = Save-Screenshot $profileWindow 'fopslop-live-profile-leave-enabled.png'
                    throw ("Profile Leave was enabled for a non-member group. Screenshot: " + $shot)
                }
                $verified = $true
                break
            }
        }
        if ($verified -eq $false) { throw "No non-member group was found in the resident profile." }
        Write-Output ("GUI_PROFILE_LEAVE_DISABLED_OK groupsChecked=" + $checkedGroups)
        Close-NativeWindow $profileWindow
        Close-NativeWindow $searchWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyDisconnect) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        if ($null -eq (Find-UiaByName $root 'Nearby chat transcript')) { throw "The transcript was not visible before the disconnect test." }
        Invoke-Menu $root 'File' 'Simulate disconnect (test)'
        $disconnectedTitle = Wait-UiaByName ([System.Windows.Automation.AutomationElement]::RootElement) 'You have been disconnected' 20
        if ($null -eq $disconnectedTitle) { throw "The disconnected notice did not appear." }
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $keepButton = Wait-UiaByName $desktop 'Keep chat open' 10
        if ($null -eq $keepButton) { throw "The Keep chat open button was not found." }
        if ($null -eq (Wait-UiaByName $desktop 'Sign in again' 10)) { throw "The disconnected notice did not offer Sign in again." }
        Write-Output 'GUI_DISCONNECT_NOTICE_OK'
        $keepButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 1
        $root = Get-UiaRoot $viewer
        if ($null -eq (Find-UiaByName $root 'Nearby chat transcript')) {
            throw "The transcript was not kept open after choosing Keep chat open."
        }
        $reconnect = Wait-UiaByName $root 'Sign in again' 10
        if ($null -eq $reconnect) { throw "The reconnect bar was not shown." }
        Write-Output 'GUI_DISCONNECT_KEEP_CHAT_OK'
        $reconnect.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if ($null -eq (Wait-UiaByName $root 'Sign-in form' 10)) {
            throw "Sign in again did not return to the sign-in form."
        }
        Write-Output 'GUI_DISCONNECT_SIGNIN_OK'
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyProfileImage) {
        Start-Sleep -Seconds 2
        $nonce = Get-Date -Format 'HHmmss'
        $imagePath = Join-Path $env:TEMP ("fopslop-oversized-profile-" + $nonce + '.png')
        $bitmap = [System.Drawing.Bitmap]::new(1024, 768)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $graphics.Clear([System.Drawing.Color]::CornflowerBlue)
        $graphics.Dispose()
        $bitmap.Save($imagePath, [System.Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
        Write-Output ("GUI_PROFILE_IMAGE_FILE " + $imagePath)

        $root = Get-UiaRoot $viewer
        $profileButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'My profile'
        if ($null -eq $profileButton) { throw "The My profile left-rail button was not found." }
        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline -and $profileButton.Current.IsEnabled -eq $false) { Start-Sleep -Milliseconds 300 }
        $profileButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $profileWindow = Wait-WindowTitle $viewer 'Profile' 20
        if ($profileWindow -eq [IntPtr]::Zero) { throw "The profile window did not open for the image test." }
        $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
        Start-Sleep -Seconds 1

        $uploadButton = $null
        foreach ($button in $profileRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Button)))) {
            if ($button.Current.Name.StartsWith('Upload picture', [System.StringComparison]::Ordinal)) {
                $uploadButton = $button
                break
            }
        }
        if ($null -eq $uploadButton) { throw "The Upload picture button was not found." }
        [GuiSmokeNative]::SetForegroundWindow($profileWindow) | Out-Null
        $uploadButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 2
        [System.Windows.Forms.SendKeys]::SendWait('%n')
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait($imagePath)
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')

        $imageStatus = ''
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline -and $imageStatus.Length -eq 0) {
            foreach ($element in $profileRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                if ($element.Current.Name -like 'Profile picture uploaded*') { $imageStatus = 'uploaded'; break }
                if ($element.Current.Name -like 'Picture upload failed*') { $imageStatus = $element.Current.Name; break }
            }
            if ($imageStatus.Length -eq 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($imageStatus -eq '') { throw "The oversized profile image upload did not report a result." }
        if ($imageStatus -ne 'uploaded') { throw $imageStatus }
        Write-Output 'GUI_PROFILE_IMAGE_UPLOAD_OK'

        $removeButton = Find-UiaByTypeAndName $profileRoot ([System.Windows.Automation.ControlType]::Button) 'Remove picture'
        if ($null -ne $removeButton -and $removeButton.Current.IsEnabled) {
            $removeButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Seconds 2
        }
        Remove-Item $imagePath -ErrorAction SilentlyContinue
        Close-NativeWindow $profileWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyGroupModeration) {
        Start-Sleep -Seconds 2
        $root = Get-UiaRoot $viewer
        $groupsButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Open groups'
        $groupsButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $peopleWindow = Wait-WindowTitle $viewer 'People and world' 20
        if ($peopleWindow -eq [IntPtr]::Zero) { throw "The People and world window did not open." }
        $peopleRoot = [System.Windows.Automation.AutomationElement]::FromHandle($peopleWindow)
        $groupsTab = Wait-UiaByName $peopleRoot 'Groups panel' 10
        $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $groupsList = Wait-UiaByName $peopleRoot 'Groups list' 10
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $badCoders = $null
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq $badCoders) {
            foreach ($item in $groupsList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)) {
                if ($item.Current.Name.StartsWith('Bad Coders', [System.StringComparison]::Ordinal)) { $badCoders = $item; break }
            }
            if ($null -eq $badCoders) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $badCoders) { throw "Bad Coders was not found in the Groups list." }
        $badCoders.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $badCoders.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $viewInfo = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $viewInfo) {
            $viewInfo = Find-UiaMenuItemStartingWith $desktop 'View Info'
            if ($null -eq $viewInfo) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $viewInfo) { throw "The group context menu did not expose View Info." }
        $viewInfo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupWindow = Wait-WindowTitle $viewer 'Group' 20
        if ($groupWindow -eq [IntPtr]::Zero) { throw "The Group Info window did not open." }
        $groupRoot = [System.Windows.Automation.AutomationElement]::FromHandle($groupWindow)
        $membersTab = Wait-UiaByName $groupRoot 'Group members and roles tab' 10
        $membersTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $membersList = Wait-UiaByName $groupRoot 'Group members' 10
        $deadline = (Get-Date).AddSeconds(45)
        $member = $null
        while ((Get-Date) -lt $deadline -and $null -eq $member) {
            foreach ($candidate in $membersList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)) {
                if ($candidate.Current.Name -notlike '*owner*' -and $candidate.Current.Name -like '*nopbot*') { $member = $candidate; break }
            }
            if ($null -eq $member) {
                foreach ($candidate in $membersList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)) {
                    if ($candidate.Current.Name -notlike '*owner*') { $member = $candidate; break }
                }
            }
            if ($null -eq $member) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $member) { throw "No non-owner group member was available for moderation checks." }
        $member.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 800
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::CheckBox)
        $deadline = (Get-Date).AddSeconds(45)
        $roleCheckCount = 0
        while ((Get-Date) -lt $deadline -and $roleCheckCount -eq 0) {
            $assignedRoles = Find-UiaByAutomationId $groupRoot 'AssignedRolesList'
            if ($null -ne $assignedRoles) {
                $roleCheckCount = $assignedRoles.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition).Count
            }
            if ($roleCheckCount -eq 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($roleCheckCount -eq 0) { throw "No group role checkboxes were available for moderation checks." }
        $enabledRoleCount = 0
        foreach ($roleCheck in $assignedRoles.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition)) {
            if ($roleCheck.Current.IsEnabled) { $enabledRoleCount++ }
        }
        if ($enabledRoleCount -eq 0) { throw "The selected member did not expose any changeable role checkboxes." }

        function Close-ModerationConfirm([string]$title) {
            $confirmWindow = Wait-WindowTitle $viewer $title 10
            if ($confirmWindow -eq [IntPtr]::Zero) { throw "The '$title' confirmation did not open." }
            $confirmRoot = [System.Windows.Automation.AutomationElement]::FromHandle($confirmWindow)
            $no = Find-UiaByTypeAndName $confirmRoot ([System.Windows.Automation.ControlType]::Button) 'No, cancel'
            if ($null -eq $no) { throw "The '$title' No button was not found." }
            $no.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 600
        }

        foreach ($action in @(
            @('Ban group member', 'Ban group member?'),
            @('Eject group member', 'Eject group member?'))) {
            $button = Find-UiaByTypeAndName $groupRoot ([System.Windows.Automation.ControlType]::Button) $action[0]
            if ($null -eq $button) { throw "The '$($action[0])' button was not found." }
            if ($button.Current.IsEnabled -eq $false) { throw "The '$($action[0])' button stayed disabled." }
            $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Close-ModerationConfirm $action[1]
        }
        Write-Output ("GUI_GROUP_ROLE_CHECKBOXES_OK " + $roleCheckCount)
        Write-Output 'GUI_GROUP_MODERATION_OK'
        Close-NativeWindow $groupWindow
        Close-NativeWindow $peopleWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    if ($OnlyGroupNotice) {
        Start-Sleep -Seconds 2
        $fixtureArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-group-notice-fixture')
        $fixture = Start-Process -FilePath 'dotnet' -ArgumentList $fixtureArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $fixtureLog -RedirectStandardError $fixtureErr
        $fixtureReady = $null
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline -and $null -eq $fixtureReady) {
            if ($fixture.HasExited) { throw "The group notice fixture exited before it was ready." }
            if (Test-Path $fixtureLog) {
                foreach ($line in (Get-Content $fixtureLog -ErrorAction SilentlyContinue)) {
                    if ($line -like '*"code":"Ready"*') { $fixtureReady = $line | ConvertFrom-Json; break }
                }
            }
            if ($null -eq $fixtureReady) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $fixtureReady) { throw "The group notice fixture did not become ready." }
        Write-Output ("GUI_GROUP_NOTICE_FIXTURE_READY " + $fixtureReady.subject)

        $root = Get-UiaRoot $viewer
        $groupsButton = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Open groups'
        $groupsButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $peopleWindow = Wait-WindowTitle $viewer 'People and world' 20
        if ($peopleWindow -eq [IntPtr]::Zero) { throw "The People and world window did not open." }
        $peopleRoot = [System.Windows.Automation.AutomationElement]::FromHandle($peopleWindow)
        $groupsTab = Wait-UiaByName $peopleRoot 'Groups panel' 10
        $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $groupsList = Wait-UiaByName $peopleRoot 'Groups list' 10
        $listItemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $badCoders = $null
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq $badCoders) {
            foreach ($item in $groupsList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)) {
                if ($item.Current.Name.StartsWith('Bad Coders', [System.StringComparison]::Ordinal)) { $badCoders = $item; break }
            }
            if ($null -eq $badCoders) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $badCoders) { throw "Bad Coders was not found in the Groups list." }
        $badCoders.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $badCoders.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $viewInfo = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $viewInfo) {
            $viewInfo = Find-UiaMenuItemStartingWith $desktop 'View Info'
            if ($null -eq $viewInfo) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $viewInfo) { throw "The group context menu did not expose View Info." }
        $viewInfo.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupWindow = Wait-WindowTitle $viewer 'Group' 20
        if ($groupWindow -eq [IntPtr]::Zero) { throw "The Group Info window did not open." }
        $groupRoot = [System.Windows.Automation.AutomationElement]::FromHandle($groupWindow)
        $noticesTab = Wait-UiaByName $groupRoot 'Group notices tab' 10
        $noticesTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        if ($null -eq (Wait-UiaByName $groupRoot 'Refresh notices' 10)) { throw "The Refresh notices button was not found." }

        # The tab must load notices without pressing Refresh.
        $noticeList = Wait-UiaByName $groupRoot 'Group notices' 10
        if ($null -eq $noticeList) { throw "The group notices list was not found." }
        $notice = $null
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline -and $null -eq $notice) {
            foreach ($item in $noticeList.FindAll([System.Windows.Automation.TreeScope]::Children, $listItemCondition)) {
                if ($item.Current.Name -like ('*' + $fixtureReady.subject + '*')) { $notice = $item; break }
            }
            if ($null -eq $notice) { Start-Sleep -Milliseconds 500 }
        }
        if ($null -eq $notice) { throw "The fixture notice did not appear in the group notices list." }
        $notice.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()

        $unexpectedOffer = Wait-WindowTitle $viewer 'Inventory offer' 2
        if ($unexpectedOffer -ne [IntPtr]::Zero) {
            Close-NativeWindow $unexpectedOffer
            throw "Selecting the notice opened an inventory offer automatically."
        }
        $showAttachment = Wait-UiaByName $groupRoot 'Show attachment' 15
        if ($null -eq $showAttachment) { throw "The Show attachment button did not appear." }
        $showAttachment.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 500
        $receiveAttachment = Wait-UiaByName $groupRoot 'Receive notice attachment' 10
        if ($null -eq $receiveAttachment) { throw "The Receive attachment button did not appear." }
        $receiveAttachment.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $offerWindow = Wait-WindowTitle $viewer 'Inventory offer' 30
        if ($offerWindow -eq [IntPtr]::Zero) { throw "The notice attachment inventory offer did not appear." }
        [GuiSmokeNative]::SetForegroundWindow($offerWindow) | Out-Null
        Start-Sleep -Milliseconds 500
        $officeRoot = [System.Windows.Automation.AutomationElement]::FromHandle($offerWindow)
        $offerMessage = $null
        $deadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $deadline -and $null -eq $offerMessage) {
            $offerMessage = Find-UiaByAutomationId $officeRoot 'OfferDetails'
            if ($null -eq $offerMessage) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $offerMessage) { throw "The offer details text control was not found." }
        if ($offerMessage.Current.ControlType.ProgrammaticName -eq 'ControlType.Edit') {
            throw "Offer details are still presented as an editable text box."
        }
        $offerMessageText = Read-UiaTextElement $offerMessage 'OfferDetails'
        if ([string]::IsNullOrWhiteSpace($offerMessageText)) {
            throw "The offer details could not be read as selectable text."
        }
        if ($null -ne (Find-UiaEditByName $officeRoot 'Notification details')) {
            throw "The offer details still expose a duplicate editable text box."
        }
        Write-Output 'GUI_OFFER_SELECTABLE_TEXT_OK'
        $accept = $null
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $null -eq $accept) {
            foreach ($scanRoot in @($officeRoot, $desktop)) {
                foreach ($button in $scanRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                        (New-Object System.Windows.Automation.PropertyCondition(
                            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                            [System.Windows.Automation.ControlType]::Button)))) {
                    if ($button.Current.Name.StartsWith('Accept', [System.StringComparison]::OrdinalIgnoreCase)) {
                        $accept = $button
                        break
                    }
                }
                if ($null -ne $accept) { break }
            }
            if ($null -eq $accept) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $accept) { throw "The inventory offer Accept button was not found." }
        $accept.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        $accepted = $false
        $deadline = (Get-Date).AddSeconds(20)
        while ((Get-Date) -lt $deadline -and $accepted -eq $false) {
            try {
                foreach ($element in (Get-UiaRoot $viewer).FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
                    if ($element.Current.Name -like '*Accepted the inventory offer*') { $accepted = $true; break }
                }
            }
            catch { }
            if ($accepted -eq $false) { Start-Sleep -Milliseconds 500 }
        }
        if ($accepted -eq $false) { throw "The notice attachment offer was not accepted." }
        Write-Output 'GUI_GROUP_NOTICE_ATTACHMENT_OK'
        Close-NativeWindow $groupWindow
        Close-NativeWindow $peopleWindow
        Write-Output 'GUI_LIVE_SMOKE_PASSED'
        exit 0
    }

    # Let the roster, balance, parcel, and radar initialization finish before inspecting.
    Start-Sleep -Seconds 10
    $viewer.Refresh()
    $root = Get-UiaRoot $viewer
    if ($null -ne (Find-UiaByName $root 'No region')) {
        $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-region-failure.png'
        throw "The connected window still shows 'No region'. Screenshot: $shot"
    }
    $mainShot = Save-Screenshot $viewer.MainWindowHandle ('fopslop-live-main-' + $AccountIndex + '.png')
    Write-Output ("SCREENSHOT " + $mainShot)

    foreach ($toolbarName in @('Open About Land', 'Play parcel music', 'Stop parcel music', 'Parcel music volume')) {
        if ($null -eq (Find-UiaByName $root $toolbarName)) {
            throw "The connected toolbar is missing '$toolbarName'."
        }
    }
    Write-Output 'GUI_TOOLBAR_OK'

    $playParcelMusic = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Play parcel music'
    $stopParcelMusic = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Stop parcel music'
    if ($null -eq $playParcelMusic -or $null -eq $stopParcelMusic) { throw "The toolbar parcel music buttons were not found." }
    $parcelMusicHelp = ''
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline) {
        $parcelMusicHelp = $playParcelMusic.Current.HelpText
        if ($parcelMusicHelp -like '*Parcel music:*' -or $parcelMusicHelp -like '*no music stream*') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($parcelMusicHelp -like '*no music stream*') {
        if ($playParcelMusic.Current.IsEnabled -or $stopParcelMusic.Current.IsEnabled) {
            throw "Parcel music buttons stayed enabled on a parcel with no stream."
        }
        Write-Output 'GUI_PARCEL_MUSIC_DISABLED_OK'
    }
    else {
        if ($parcelMusicHelp -notlike '*Parcel music:*') { throw "The parcel music state was not exposed: $parcelMusicHelp" }
        if ($playParcelMusic.Current.IsEnabled -eq $false) { throw "The parcel music Play button was disabled despite a stream." }
        Write-Output 'GUI_PARCEL_MUSIC_ENABLED_OK'
    }

    foreach ($movementName in @(
        'Hold to turn left', 'Hold to move forward', 'Hold to turn right',
        'Hold to move left', 'Hold to move backward', 'Hold to move right',
        'Hold to move up', 'Hold to move down')) {
        if ($null -eq (Wait-UiaByName $root $movementName 8)) {
            throw "The movement pad control '$movementName' was not found."
        }
    }
    if ($null -ne (Find-UiaByName $root 'Browse attachments')) {
        throw "The movement pad still duplicates the Attachments shortcut."
    }
    if ($null -eq (Wait-UiaByName $root 'Center local map on me' 8)) {
        throw "The local map recenter control was not found."
    }
    Write-Output 'GUI_MOVEMENT_PAD_OK'

    # The nearby list is the primary people surface: no per-row profile/chat buttons, a
    # clearable filter, and the same right-click actions as a chat sender.
    $root = Get-UiaRoot $viewer
    $nearbyList = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Nearby people'
    if ($null -eq $nearbyList) { throw "The nearby people list was not found." }
    $nearbyItems = $nearbyList.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)))
    if ($nearbyItems.Count -gt 0) {
        Dismiss-ConferenceInvitation $viewer
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        $nearbyPerson = $nearbyItems[0]
        $nearbyPerson.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $nearbyPerson.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $nearbyMenuCondition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::MenuItem)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                'View profile')))
        $nearbyMenu = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $nearbyMenu) {
            $nearbyMenu = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nearbyMenuCondition)
            if ($null -eq $nearbyMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $nearbyMenu) { throw "The nearby person context menu did not open." }
        $walkToCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'Walk to')
        if ($null -eq $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $walkToCondition)) {
            throw "The nearby person context menu did not offer Walk to."
        }
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Write-Output 'GUI_NEARBY_MENU_OK'
    }
    else {
        Write-Output 'GUI_NEARBY_MENU_SKIPPED'
    }

    $nearbyFilter = Find-UiaEditByName $root 'Filter nearby people'
    if ($null -eq $nearbyFilter) { throw "The nearby people filter was not found." }
    $filterValue = $nearbyFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $filterValue.SetValue('zzz-no-such-nearby-person')
    Start-Sleep -Milliseconds 700
    $clearFilter = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Clear nearby people filter'
    if ($null -eq $clearFilter) { throw "The clear nearby filter button was not shown while filtering." }
    $clearFilter.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 700
    if ($filterValue.Current.Value -ne '') { throw "The nearby filter was not cleared." }
    Write-Output 'GUI_NEARBY_FILTER_OK'

    # The local map can zoom beyond the native tile resolution so nearby people separate.
    $nearbyZoomIn = Wait-UiaByName $root 'Zoom nearby map in' 8
    $nearbyZoomOut = Wait-UiaByName $root 'Zoom nearby map out' 8
    if ($null -eq $nearbyZoomIn -or $null -eq $nearbyZoomOut) { throw "The nearby map zoom controls were not found." }
    $nearbyZoomStatus = Read-UiaTextById $root 'LocalMapZoomStatus' 5
    if ($nearbyZoomStatus -notmatch '^\s*1') { throw "The nearby map did not start at 1x: $nearbyZoomStatus" }
    $nearbyZoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $nearbyZoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    $nearbyZoomStatus = Read-UiaTextById $root 'LocalMapZoomStatus' 5
    if ($nearbyZoomStatus -notmatch '^\s*4') { throw "The nearby map did not zoom to 4x: $nearbyZoomStatus" }
    $nearbyZoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $nearbyZoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $nearbyZoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $nearbyZoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $nearbyZoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    $nearbyZoomStatus = Read-UiaTextById $root 'LocalMapZoomStatus' 5
    if ($nearbyZoomStatus -notmatch '^1/8') { throw "The nearby map did not zoom out to 1/8: $nearbyZoomStatus" }
    for ($i = 0; $i -lt 3; $i++) {
        $nearbyZoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 300
    }
    $nearbyZoomStatus = Read-UiaTextById $root 'LocalMapZoomStatus' 5
    if ($nearbyZoomStatus -notmatch '^1[^/]') { throw "The nearby map did not return to 1x: $nearbyZoomStatus" }
    Write-Output 'GUI_LOCAL_MAP_ZOOM_OK'

    # Drag the local map and confirm its centre moved; the Center button returns it.
    $localMapCenterButton = Wait-UiaByName $root 'Center local map on me' 8
    if ($null -eq $localMapCenterButton) { throw "The local map recenter control was not found." }
    $beforeLocalMapHelp = $localMapCenterButton.Current.HelpText
    $nearbyBounds = $nearbyList.Current.BoundingRectangle
    $localMapStartX = [int]($nearbyBounds.Left + $nearbyBounds.Width / 2)
    $localMapStartY = [int]($nearbyBounds.Top - 118)
    [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
    [GuiSmokeNative]::SetCursorPos($localMapStartX, $localMapStartY) | Out-Null
    Start-Sleep -Milliseconds 200
    [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 150
    [GuiSmokeNative]::SetCursorPos($localMapStartX + 60, $localMapStartY) | Out-Null
    Start-Sleep -Milliseconds 150
    [GuiSmokeNative]::SetCursorPos($localMapStartX + 120, $localMapStartY) | Out-Null
    Start-Sleep -Milliseconds 200
    [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 600
    $afterLocalMapHelp = $localMapCenterButton.Current.HelpText
    if ($afterLocalMapHelp -eq $beforeLocalMapHelp) {
        throw "Dragging the local map did not change its centre: $afterLocalMapHelp"
    }
    $panCentre = [regex]::Match($afterLocalMapHelp, 'Local map centre ([0-9]+(?:\.[0-9]+)?), ([0-9]+(?:\.[0-9]+)?)')
    if (-not $panCentre.Success) { throw "The local map did not report its panned centre: $afterLocalMapHelp" }
    $panGridX = [int][Math]::Floor([double]$panCentre.Groups[1].Value)
    $panGridY = [int][Math]::Floor([double]$panCentre.Groups[2].Value)
    $remoteDotsLoaded = $false
    $remoteHelp = $afterLocalMapHelp
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $remoteHelp = $localMapCenterButton.Current.HelpText
        if ($remoteHelp -match 'Remote dots cover grid (\d+), (\d+)') {
            $remoteGridX = [int]$Matches[1]
            $remoteGridY = [int]$Matches[2]
            if ($remoteGridX -eq $panGridX -and $remoteGridY -eq $panGridY) {
                $remoteDotsLoaded = $true
                break
            }
        }
        Start-Sleep -Milliseconds 400
    }
    if (-not $remoteDotsLoaded) {
        throw "The panned mini map did not fetch dots for grid ${panGridX},${panGridY}: $remoteHelp"
    }
    Write-Output ("GUI_LOCAL_MAP_REMOTE_DOTS_OK grid=" + $panGridX + "," + $panGridY)
    $localMapCenterButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 600
    $restoredLocalMapHelp = $localMapCenterButton.Current.HelpText
    if ($restoredLocalMapHelp -eq $afterLocalMapHelp) {
        throw "The local map center control did not restore the centre: $restoredLocalMapHelp"
    }
    Write-Output 'GUI_LOCAL_MAP_PAN_OK'

    # The left rail opens the people/world panels.
    $root = Get-UiaRoot $viewer
    $friendsButton = Wait-UiaByName $root 'Open friends' 8
    if ($null -eq $friendsButton) { throw "The Friends shortcut was not found." }
    $friendsButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $peopleWindow = Wait-WindowTitle $viewer 'People and world' 15
    if ($peopleWindow -eq [IntPtr]::Zero) { throw "The People and world window did not open." }
    $peopleRoot = [System.Windows.Automation.AutomationElement]::FromHandle($peopleWindow)
    $friendsList = Wait-UiaByName $peopleRoot 'Friends list' 15
    if ($null -eq $friendsList) { throw "The friends list was not found in the People and world window." }
    if ($null -ne (Find-UiaByName $peopleRoot 'World panel')) { throw "The removed World tab is still present." }
    if ($null -ne (Find-UiaByTypeAndName $peopleRoot ([System.Windows.Automation.ControlType]::Button) 'World')) {
        throw "The removed World left-rail button is still present."
    }

    $friendItemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $friendItem = $null
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and $null -eq $friendItem) {
        $friendItems = $friendsList.FindAll([System.Windows.Automation.TreeScope]::Children, $friendItemCondition)
        if ($friendItems.Count -gt 0) { $friendItem = $friendItems[0] }
        if ($null -eq $friendItem) { Start-Sleep -Milliseconds 400 }
    }
    if ($null -eq $friendItem) { throw "The friends list was empty." }
    $friendCheckBoxCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::CheckBox)
    $friendRights = $friendItem.FindAll([System.Windows.Automation.TreeScope]::Descendants, $friendCheckBoxCondition)
    if ($friendRights.Count -ne 3) {
        throw "A friend row should have three inline rights checkboxes, found $($friendRights.Count)."
    }
    foreach ($rightsName in @('can see when I am online', 'can see my map location', 'can modify my objects')) {
        $matchingRight = $null
        foreach ($candidate in $friendRights) {
            if ($candidate.Current.Name -like "*$rightsName*") { $matchingRight = $candidate; break }
        }
        if ($null -eq $matchingRight) { throw "The friend rights checkbox '$rightsName' was not found." }
    }
    if ($null -ne (Find-UiaByName $peopleRoot 'Rights')) { throw "The old Rights button is still present." }
    $rightToggle = $friendRights[0].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $initialRightState = $rightToggle.Current.ToggleState
    $rightToggle.Toggle()
    Start-Sleep -Milliseconds 700
    if ($rightToggle.Current.ToggleState -eq $initialRightState) {
        throw "The inline friend right did not update immediately when toggled."
    }
    $rightToggle.Toggle()
    Start-Sleep -Milliseconds 700
    if ($rightToggle.Current.ToggleState -ne $initialRightState) {
        throw "The inline friend right did not restore after the second toggle."
    }
    Write-Output 'GUI_FRIENDS_RIGHTS_TOGGLE_OK'
    $friendItem.SetFocus()
    Start-Sleep -Milliseconds 400
    [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
    $friendMenuItem = $null
    $deadline = (Get-Date).AddSeconds(6)
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    $friendMenuCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::MenuItem)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            'View profile')))
    while ((Get-Date) -lt $deadline -and $null -eq $friendMenuItem) {
        $friendMenuItem = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $friendMenuCondition)
        if ($null -eq $friendMenuItem) { Start-Sleep -Milliseconds 300 }
    }
    if ($null -eq $friendMenuItem) { throw "The friend right-click menu did not open." }
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
    Save-Screenshot $peopleWindow 'fopslop-live-people.png' | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
    Write-Output 'GUI_FRIENDS_INLINE_RIGHTS_OK'

    $groupsTab = Wait-UiaByName $peopleRoot 'Groups panel' 8
    if ($null -eq $groupsTab) { throw "The Groups panel tab was not found." }
    $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $groupsList = Wait-UiaByName $peopleRoot 'Groups list' 10
    if ($null -eq $groupsList) { throw "The Groups list was not found." }
    $groupItemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $groupItems = $groupsList.FindAll([System.Windows.Automation.TreeScope]::Children, $groupItemCondition)
    if ($groupItems.Count -gt 0) {
        $firstGroup = $groupItems[0]
        $firstGroup.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $firstGroup.SetFocus()
        Start-Sleep -Milliseconds 400
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $groupMenuCondition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::MenuItem)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                'View Info')))
        $groupMenu = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $groupMenu) {
            $groupMenu = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $groupMenuCondition)
            if ($null -eq $groupMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $groupMenu) { throw "The group context menu did not open." }
        $groupMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $groupWindow = Wait-WindowTitle $viewer 'Group' 15
        if ($groupWindow -eq [IntPtr]::Zero) { throw "The Group Info window did not open." }
        $groupRoot = [System.Windows.Automation.AutomationElement]::FromHandle($groupWindow)
        foreach ($groupTabName in @('Group general tab', 'Group members and roles tab', 'Group notices tab', 'Group land and money tab', 'Group experiences tab')) {
            if ($null -eq (Wait-UiaByName $groupRoot $groupTabName 10)) {
                throw "The Group Info window is missing '$groupTabName'."
            }
        }
        $membersTab = Wait-UiaByName $groupRoot 'Group members and roles tab' 10
        if ($null -eq $membersTab) { throw "The Group members and roles tab was not found." }
        $membersTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 500
        $groupMembersList = Wait-UiaByName $groupRoot 'Group members' 10
        if ($null -eq $groupMembersList) { throw "The group members list was not found." }
        $groupMemberCount = 0
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline -and $groupMemberCount -le 0) {
            $groupMemberItems = $groupMembersList.FindAll([System.Windows.Automation.TreeScope]::Children, $groupItemCondition)
            $groupMemberCount = $groupMemberItems.Count
            if ($groupMemberCount -le 0) { Start-Sleep -Milliseconds 500 }
        }
        if ($groupMemberCount -le 0) { throw "The group members list did not auto-load." }
        Write-Output ("GUI_GROUP_MEMBERS_OK " + $groupMemberCount)
        $sortLastLogin = Wait-UiaByName $groupRoot 'Sort group members by last login' 10
        if ($null -eq $sortLastLogin) { throw "The group member last-login sort header was not found." }
        $sortLastLogin.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 800
        if ($sortLastLogin.Current.HelpText -notlike '*descending*') {
            throw "Clicking the last-login header did not apply descending sort: $($sortLastLogin.Current.HelpText)"
        }
        Write-Output 'GUI_GROUP_MEMBER_SORT_OK'
        Write-Output 'GUI_GROUP_INFO_OK'
        Close-NativeWindow $groupWindow
    }
    else {
        Write-Output 'GUI_GROUP_INFO_SKIPPED'
    }
    Write-Output 'GUI_PEOPLE_OK'
    Close-NativeWindow $peopleWindow

    # Attachments is also a quick shortcut in the left rail.
    $root = Get-UiaRoot $viewer
    $attachmentsShortcut = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::Button) 'Attachments'
    if ($null -eq $attachmentsShortcut) { throw "The Attachments left-rail shortcut was not found." }
    $attachmentsShortcut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $shortcutWindow = Wait-WindowTitle $viewer 'Attachments' 15
    if ($shortcutWindow -eq [IntPtr]::Zero) { throw "The Attachments shortcut did not open the window." }
    Write-Output 'GUI_ATTACHMENTS_SHORTCUT_OK'
    Close-NativeWindow $shortcutWindow

    # Exercise two secondary windows in the connected session.
    Invoke-Menu $root 'View' 'Inventory browser'
    $inventory = Wait-WindowTitle $viewer 'Inventory' 15
    if ($inventory -eq [IntPtr]::Zero) { throw "The inventory window did not open." }
    $inventoryRoot = [System.Windows.Automation.AutomationElement]::FromHandle($inventory)
    $inventoryTree = Wait-UiaByName $inventoryRoot 'Inventory folders and items' 15
    if ($null -eq $inventoryTree) { throw "The inventory tree was not found." }
    $rootCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::TreeItem)
    $firstInventoryItem = $null
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and $null -eq $firstInventoryItem) {
        $treeItems = $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $rootCondition)
        foreach ($treeItem in $treeItems) {
            if ($treeItem.Current.Name -like 'My Inventory, folder*') {
                $firstInventoryItem = $treeItem
                break
            }
        }
        if ($null -eq $firstInventoryItem) { Start-Sleep -Milliseconds 500 }
    }
    if ($null -eq $firstInventoryItem) { throw "The inventory root folder did not expose an accessible name." }
    $inventoryCount = 0
    $deadline = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $deadline -and $inventoryCount -le 0) {
        $treeItems = $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $rootCondition)
        foreach ($treeItem in $treeItems) {
            if ($treeItem.Current.Name -match '^My Inventory, folder, \d+ subfolders, (\d+) items$') {
                $inventoryCount = [int]$Matches[1]
                if ($inventoryCount -gt 0) { break }
            }
        }
        if ($inventoryCount -le 0) { Start-Sleep -Milliseconds 500 }
    }
    if ($inventoryCount -le 0) { throw "The My Inventory root did not report a recursive item count." }
    Write-Output ("GUI_INVENTORY_COUNTS_OK " + $inventoryCount)
    Write-Output 'GUI_INVENTORY_OK'

    # Expand first-level folders until item rows are realized. Item rows should expose permission
    # tags, and every item's context menu has Copy UUID.
    $taggedItem = $null
    $anyItem = $null
    $attempted = New-Object 'System.Collections.Generic.HashSet[string]'
    $deadline = (Get-Date).AddSeconds(45)
    $expandedFolders = 0
    while ((Get-Date) -lt $deadline -and $null -eq $taggedItem -and $expandedFolders -lt 25) {
        $treeItems = $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $rootCondition)
        $folderToExpand = $null
        foreach ($treeItem in $treeItems) {
            if ($treeItem.Current.ControlType -ne [System.Windows.Automation.ControlType]::TreeItem) { continue }
            if ($treeItem.Current.Name -notlike '*, folder*' -or $treeItem.Current.Name -like 'My Inventory, folder*') { continue }
            $depth = 0
            $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($treeItem)
            while ($null -ne $parent -and $parent.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem) {
                $depth++
                $parent = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($parent)
            }
            if ($depth -ne 1) { continue }
            $key = ($treeItem.GetRuntimeId() -join ':')
            if ($attempted.Add($key)) {
                $folderToExpand = $treeItem
                break
            }
        }
        if ($null -ne $folderToExpand) {
            try {
                $expand = $folderToExpand.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                if ($expand.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) {
                    $expand.Expand()
                    $expandedFolders++
                    Start-Sleep -Milliseconds 1200
                }
            }
            catch {
                Start-Sleep -Milliseconds 200
            }
        }
        else {
            Start-Sleep -Milliseconds 500
        }

        $treeItems = $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $rootCondition)
        foreach ($treeItem in $treeItems) {
            $name = $treeItem.Current.Name
            if ($name -match ', \(No (Copy|Transfer|Modify)\)') {
                $taggedItem = $treeItem
                break
            }
            if ($null -eq $anyItem -and $name -and $name -notlike '*, folder*' -and $name -notlike '*Load more*') {
                $anyItem = $treeItem
            }
        }
    }

    if ($null -eq $taggedItem -and $null -eq $anyItem) {
        throw "No inventory items were exposed after expanding first-level folders."
    }
    if ($null -ne $taggedItem) {
        Write-Output 'GUI_INVENTORY_PERMISSIONS_OK'
    }
    else {
        Write-Output 'GUI_INVENTORY_PERMISSIONS_SKIPPED'
    }

    $uuidItem = if ($null -ne $taggedItem) { $taggedItem } else { $anyItem }
    [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
    Start-Sleep -Milliseconds 300
    # Prefer a row that is actually inside the inventory window. With a 3.9k-item tree the first
    # tagged item can be realized far below the viewport, so its automation rectangle is off-screen
    # and a synthetic click would never reach the viewer.
    $inventoryRect = $inventory.Current.BoundingRectangle
    $visibleItems = $inventoryTree.FindAll([System.Windows.Automation.TreeScope]::Descendants, $rootCondition)
    foreach ($treeItem in $visibleItems) {
        if ($treeItem.Current.ControlType -ne [System.Windows.Automation.ControlType]::TreeItem) { continue }
        $name = $treeItem.Current.Name
        if (-not $name -or $name -like '*, folder*' -or $name -like '*Load more*') { continue }
        $rowRect = $treeItem.Current.BoundingRectangle
        if ($rowRect.Width -gt 0 -and $rowRect.Height -gt 0 -and $treeItem.Current.IsOffscreen -eq $false -and $rowRect.Top -ge $inventoryRect.Top -and $rowRect.Bottom -le $inventoryRect.Bottom) {
            $uuidItem = $treeItem
            break
        }
    }
    try {
        $scrollPattern = $uuidItem.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern)
        $scrollPattern.ScrollIntoView()
        Start-Sleep -Milliseconds 400
    }
    catch {
    }
    $uuidRect = $uuidItem.Current.BoundingRectangle
    $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    try {
        $clickX = [int]($uuidRect.X + [Math]::Min(150, $uuidRect.Width / 2))
        $clickY = [int]($uuidRect.Y + $uuidRect.Height / 2)
        $virtualScreen = [System.Windows.Forms.SystemInformation]::VirtualScreen
        if ($clickX -lt $virtualScreen.Left -or $clickX -ge $virtualScreen.Right -or $clickY -lt $virtualScreen.Top -or $clickY -ge $virtualScreen.Bottom) {
            throw "SMOKE_BLOCKED the inventory row is off-screen at $clickX,$clickY after ScrollIntoView; the tree did not scroll the item into view."
        }
        # If an unrelated window (for example an IDE file dialog) covers the row, the right-click
        # lands on it and the menu check would report a false "Copy UUID missing" regression.
        # Wait briefly for the viewer to own the point, then fail with a distinct blocked marker.
        $ownerDeadline = (Get-Date).AddSeconds(10)
        while ((Get-Date) -lt $ownerDeadline -and [GuiSmokeNative]::ProcessAtPoint($clickX, $clickY) -ne [uint32]$viewer.Id) {
            [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
            Start-Sleep -Milliseconds 400
        }
        $pointOwner = [GuiSmokeNative]::ProcessAtPoint($clickX, $clickY)
        if ($pointOwner -ne [uint32]$viewer.Id) {
            $blocker = Get-Process -Id $pointOwner -ErrorAction SilentlyContinue
            $blockerName = if ($null -ne $blocker) { $blocker.ProcessName } else { 'unknown' }
            throw "SMOKE_BLOCKED an unrelated window (pid $pointOwner, $blockerName) covers the inventory item at $clickX,$clickY; close it and re-run."
        }
        [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
        Start-Sleep -Milliseconds 250
        [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    }
    finally {
        [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
    }
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
    $copyUuid = $null
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    $uuidMenuCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::MenuItem)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            'Copy UUID')))
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline -and $null -eq $copyUuid) {
        $copyUuid = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $uuidMenuCondition)
        if ($null -eq $copyUuid) { Start-Sleep -Milliseconds 300 }
    }
    if ($null -eq $copyUuid) { throw "The inventory item context menu did not expose Copy UUID." }
    $copyUuid.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 700
    $clipboardText = Get-Clipboard -Raw
    if ($clipboardText -notmatch '^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$') {
        throw "Copy UUID did not place an item UUID on the clipboard."
    }
    Write-Output 'GUI_INVENTORY_UUID_OK'

    # Open Properties from the item context menu. Double-click is type-dependent (textures,
    # sounds, animations and landmarks open preview windows, worn objects toggle), so invoking
    # the menu command is the deterministic path that still exercises the same properties form.
    [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
    Start-Sleep -Milliseconds 300
    $uuidItem.SetFocus()
    $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    try {
        [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
        Start-Sleep -Milliseconds 250
        [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    }
    finally {
        [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
    }
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
    # Match the prefix: the accessible name may use three periods instead of the ellipsis glyph.
    $menuItemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::MenuItem)
    $propertiesMenu = $null
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline -and $null -eq $propertiesMenu) {
        foreach ($menuItem in $desktop.FindAll([System.Windows.Automation.TreeScope]::Descendants, $menuItemCondition)) {
            if ($menuItem.Current.Name -like 'Properties*') {
                $propertiesMenu = $menuItem
                break
            }
        }
        if ($null -eq $propertiesMenu) { Start-Sleep -Milliseconds 300 }
    }
    if ($null -eq $propertiesMenu) { throw "The inventory item context menu did not expose Properties." }
    $propertiesMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $propertiesWindow = Wait-WindowTitle $viewer 'Item properties' 15
    if ($propertiesWindow -eq [IntPtr]::Zero) { throw "The item properties window did not open." }
    $propertiesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($propertiesWindow)
    if ($null -eq (Wait-UiaByName $propertiesRoot 'Item name' 10)) { throw "The item name field was not found." }
    if ($null -eq (Wait-UiaByName $propertiesRoot 'Next owner can transfer' 10)) { throw "The next-owner permissions were not found." }
    if ($null -eq (Wait-UiaByName $propertiesRoot 'Open creator profile' 10)) { throw "The creator profile action was not found." }
    if ($null -eq (Wait-UiaByName $propertiesRoot 'Open owner profile' 10)) { throw "The owner profile action was not found." }
    Write-Output 'GUI_ITEM_PROPERTIES_OK'
    Save-Screenshot $propertiesWindow ('fopslop-live-properties-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
    Close-NativeWindow $propertiesWindow

    # Current Outfit has a name filter and a type filter like the inventory tree.
    $outfitTab = Wait-UiaByName $inventoryRoot 'Current outfit' 10
    if ($null -eq $outfitTab) { throw "The Current outfit tab was not found." }
    $outfitTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    $outfitFilter = Find-UiaEditByName $inventoryRoot 'Filter worn items'
    if ($null -eq $outfitFilter) { throw "The Current Outfit name filter was not found." }
    if ($null -eq (Wait-UiaByName $inventoryRoot 'Current outfit type filter' 10)) {
        throw "The Current Outfit type filter was not found."
    }
    $wornItems = Wait-UiaByName $inventoryRoot 'Worn items' 10
    if ($null -eq $wornItems) { throw "The Current Outfit worn-items list was not found." }
    $outfitFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('zzz-no-such-worn-item')
    Start-Sleep -Milliseconds 500
    if ($outfitFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -ne 'zzz-no-such-worn-item') {
        throw "The Current Outfit filter did not accept input."
    }
    $refreshOutfit = Wait-UiaByName $inventoryRoot 'Refresh outfit' 10
    if ($null -ne $refreshOutfit -and $refreshOutfit.Current.IsEnabled) {
        $refreshOutfit.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Seconds 4
    }
    $outfitFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('fox - tail')
    $wornItemCondition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $tailEntry = $null
    $deadline = (Get-Date).AddSeconds(45)
    while ((Get-Date) -lt $deadline -and $null -eq $tailEntry) {
        foreach ($wornItem in $wornItems.FindAll([System.Windows.Automation.TreeScope]::Children, $wornItemCondition)) {
            if ($wornItem.Current.Name -like '*anthro - fox - tail*') {
                $tailEntry = $wornItem
                break
            }
        }
        if ($null -eq $tailEntry) { Start-Sleep -Milliseconds 500 }
    }
    if ($null -eq $tailEntry) {
        # The smoke avatar's scripted tail is no longer attached on every login; the live
        # outfit-links probe verifies the orphan-attachment correlation instead.
        Write-Output 'GUI_OUTFIT_ATTACHMENT_SKIPPED'
    }
    else {
        if ($tailEntry.Current.Name -notlike '*attached to*') {
            throw "The attached fox tail did not report its attachment point: $($tailEntry.Current.Name)"
        }
        Write-Output ("GUI_OUTFIT_ATTACHMENT_OK " + $tailEntry.Current.Name)
    }
    $outfitFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    $wornRows = $wornItems.FindAll([System.Windows.Automation.TreeScope]::Children, $wornItemCondition).Count
    if ($wornRows -le 0) {
        throw "Current Outfit showed no worn rows after clearing the filter."
    }
    $outfitFilter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    $inventoryTab = Wait-UiaByName $inventoryRoot 'Inventory tree' 10
    if ($null -ne $inventoryTab) {
        $inventoryTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    }
    Start-Sleep -Milliseconds 500
    Write-Output 'GUI_OUTFIT_FILTER_OK'

    Save-Screenshot $inventory ('fopslop-live-inventory-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
    Close-NativeWindow $inventory

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Nearby objects'
    $objectsWindow = Wait-WindowTitle $viewer 'Nearby objects' 15
    if ($objectsWindow -eq [IntPtr]::Zero) { throw "The nearby objects window did not open." }
    $objectsRoot = [System.Windows.Automation.AutomationElement]::FromHandle($objectsWindow)
    $objectsFilter = $null
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and $null -eq $objectsFilter) {
        $objectsFilter = Find-UiaEditByName $objectsRoot 'Filter nearby objects'
        if ($null -eq $objectsFilter) { Start-Sleep -Milliseconds 400 }
    }
    if ($null -eq $objectsFilter) { throw "The nearby objects filter was not found." }
    if ($null -eq (Find-UiaByName $objectsRoot 'Maximum object distance')) { throw "The object distance filter was not found." }
    if ($null -eq (Wait-UiaByName $objectsRoot 'Object owner filter' 10)) { throw "The object owner filter was not found." }
    $objectListCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::List)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            'Nearby objects')))
    $objectsList = $objectsRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $objectListCondition)
    if ($null -eq $objectsList) {
        throw "The nearby objects list was not found."
    }
    Write-Output 'GUI_OBJECTS_OK'
    Save-Screenshot $objectsWindow ('fopslop-live-objects-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }

    $objectRows = $objectsList.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)))
    if ($objectRows.Count -gt 0) {
        Dismiss-ConferenceInvitation $viewer
        [GuiSmokeNative]::SetForegroundWindow($objectsWindow) | Out-Null
        $firstObject = $objectRows[0]
        $objectRect = $firstObject.Current.BoundingRectangle
        $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            $clickX = [int]($objectRect.X + [Math]::Min(160, $objectRect.Width / 2))
            $clickY = [int]($objectRect.Y + $objectRect.Height / 2)
            [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
            Start-Sleep -Milliseconds 250
            [GuiSmokeNative]::mouse_event(0x0008, 0, 0, 0, [UIntPtr]::Zero)
            [GuiSmokeNative]::mouse_event(0x0010, 0, 0, 0, [UIntPtr]::Zero)
        }
        finally {
            [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
        }
        Start-Sleep -Milliseconds 500
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $objectMenu = $null
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $objectMenu) {
            $objectMenu = Find-UiaMenuItemStartingWith $desktop 'Properties'
            if ($null -eq $objectMenu) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $objectMenu) { throw "The nearby object context menu did not expose Properties." }
        $objectMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $objectPropertiesWindow = Wait-WindowTitle $viewer 'Object properties' 15
        if ($objectPropertiesWindow -eq [IntPtr]::Zero) { throw "The in-world object properties window did not open." }
        $objectPropertiesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($objectPropertiesWindow)
        if ($null -eq (Wait-UiaByName $objectPropertiesRoot 'Copy object UUID' 10)) { throw "The object properties UUID action was not found." }
        if ($null -eq (Wait-UiaByName $objectPropertiesRoot 'Object properties' 10)) { throw "The object properties heading was not found." }
        Save-Screenshot $objectPropertiesWindow ('fopslop-live-object-properties-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
        Write-Output 'GUI_OBJECT_PROPERTIES_OK'
        Close-NativeWindow $objectPropertiesWindow
    }

    Close-NativeWindow $objectsWindow

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Attachments'
    $attachmentsWindow = Wait-WindowTitle $viewer 'Attachments' 15
    if ($attachmentsWindow -eq [IntPtr]::Zero) { throw "The attachments window did not open." }
    $attachmentsRoot = [System.Windows.Automation.AutomationElement]::FromHandle($attachmentsWindow)
    if ($null -eq (Wait-UiaByName $attachmentsRoot 'Attachment wearer filter' 10)) { throw "The attachment wearer filter was not found." }
    if ($null -eq (Wait-UiaByName $attachmentsRoot 'Attachment avatar filter' 10)) { throw "The attachment avatar filter was not found." }
    $attachmentsListCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::List)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty,
            'Attachments')))
    $attachmentsList = $attachmentsRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $attachmentsListCondition)
    if ($null -eq $attachmentsList) {
        throw "The attachments list was not found."
    }

    $attachmentRows = $attachmentsList.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)))
    if ($attachmentRows.Count -eq 0) {
        throw "The attachments window showed no attachment rows for an avatar that reports worn attachments."
    }
    Write-Output ("GUI_ATTACHMENTS_OK rows=" + $attachmentRows.Count)

    Dismiss-ConferenceInvitation $viewer
    [GuiSmokeNative]::SetForegroundWindow($attachmentsWindow) | Out-Null
    $firstAttachment = $attachmentRows[0]
    $attachmentRect = $firstAttachment.Current.BoundingRectangle
    $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    try {
        $clickX = [int]($attachmentRect.X + [Math]::Min(180, $attachmentRect.Width / 2))
        $clickY = [int]($attachmentRect.Y + $attachmentRect.Height / 2)
        [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
        Start-Sleep -Milliseconds 250
        [GuiSmokeNative]::mouse_event(0x0008, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0010, 0, 0, 0, [UIntPtr]::Zero)
    }
    finally {
        [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
    }
    Start-Sleep -Milliseconds 500
    $desktop = [System.Windows.Automation.AutomationElement]::RootElement
    $attachmentMenu = $null
    $deadline = (Get-Date).AddSeconds(6)
    while ((Get-Date) -lt $deadline -and $null -eq $attachmentMenu) {
        $attachmentMenu = Find-UiaMenuItemStartingWith $desktop 'Properties'
        if ($null -eq $attachmentMenu) { Start-Sleep -Milliseconds 300 }
    }
    if ($null -eq $attachmentMenu) { throw "The attachments context menu did not expose Properties." }
    $attachmentMenu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $attachmentPropertiesWindow = Wait-WindowTitle $viewer 'Object properties' 15
    if ($attachmentPropertiesWindow -eq [IntPtr]::Zero) { throw "The attachment properties window did not open." }
    $attachmentPropertiesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($attachmentPropertiesWindow)
    if ($null -eq (Wait-UiaByName $attachmentPropertiesRoot 'Copy attachment item UUID' 10)) { throw "The attachment properties UUID action was not found." }
    Write-Output 'GUI_ATTACHMENT_PROPERTIES_OK'
    Close-NativeWindow $attachmentPropertiesWindow
    Close-NativeWindow $attachmentsWindow

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'My profile'
    $profileWindow = Wait-WindowTitle $viewer 'Profile' 15
    if ($profileWindow -eq [IntPtr]::Zero) { throw "The self profile window did not open." }
    $profileRoot = [System.Windows.Automation.AutomationElement]::FromHandle($profileWindow)
    if ($null -eq (Wait-UiaByName $profileRoot 'About tab' 15)) { throw "The profile About tab was not found." }
    if ($null -eq (Wait-UiaByName $profileRoot 'Profile description' 15)) { throw "The profile editor field was not found." }
    if ($null -eq (Wait-UiaByName $profileRoot 'Resident UUID' 10)) { throw "The profile UUID box was not found." }
    if ($null -eq (Wait-UiaByName $profileRoot 'Member since' 10)) { throw "The profile member-since box was not found." }
    if ($null -eq (Wait-UiaByName $profileRoot 'Account' 10)) { throw "The profile account box was not found." }
    if ($null -eq (Wait-UiaByName $profileRoot 'Partner' 10)) { throw "The profile partner box was not found." }
    $findOnMap = Wait-UiaByName $profileRoot 'Find on map' 10
    if ($null -eq $findOnMap -or $findOnMap.Current.IsEnabled -eq $false) { throw "The self profile Find on map action was not available." }
    $previousTabLeft = $null
    foreach ($tabName in @('About tab', 'Groups tab', 'Picks tab', 'First life tab', 'Notes tab')) {
        $tab = Wait-UiaByName $profileRoot $tabName 10
        if ($null -eq $tab) { throw "The profile '$tabName' tab was not found." }
        if ($null -ne $previousTabLeft -and $tab.Current.BoundingRectangle.Left -le $previousTabLeft) {
            throw "The profile tabs are not in the requested order."
        }
        $previousTabLeft = $tab.Current.BoundingRectangle.Left
    }
    $groupsTab = Wait-UiaByName $profileRoot 'Groups tab' 10
    $groupsTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 500
    if ($null -eq (Wait-UiaByName $profileRoot 'Profile groups' 15)) { throw "The profile groups list was not found in the Groups tab." }
    $findOnMap.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $profileMap = Wait-WindowTitle $viewer 'Map' 15
    if ($profileMap -eq [IntPtr]::Zero) { throw "Find on map did not open the world map." }
    Write-Output 'GUI_PROFILE_MAP_OK'
    Close-NativeWindow $profileMap
    Write-Output 'GUI_PROFILE_OK'
    Write-Output 'GUI_PROFILE_DETAILS_OK'
    Close-NativeWindow $profileWindow

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    $regionButton = Wait-UiaByName $root 'Open About Land' 10
    if ($null -eq $regionButton) { throw "The About Land region button was not found." }
    $regionButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $aboutLand = Wait-WindowTitle $viewer 'About Land' 20
    if ($aboutLand -eq [IntPtr]::Zero) { throw "The About Land window did not open." }
    $aboutRoot = [System.Windows.Automation.AutomationElement]::FromHandle($aboutLand)
    foreach ($tabName in @('General land information', 'Covenant tab', 'Objects tab', 'Options tab', 'Media tab', 'Sound tab', 'Access tab', 'Experiences tab', 'Environment tab')) {
        if ($null -eq (Wait-UiaByName $aboutRoot $tabName 15)) {
            throw "The About Land window is missing the '$tabName' tab."
        }
    }
    Write-Output 'GUI_ABOUT_LAND_OK'
    Close-NativeWindow $aboutLand

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Map'
    $map = Wait-WindowTitle $viewer 'Map' 15
    if ($map -eq [IntPtr]::Zero) { throw "The map window did not open." }
    $mapRoot = [System.Windows.Automation.AutomationElement]::FromHandle($map)
    if ($null -eq (Wait-UiaByName $mapRoot 'World map' 15)) { throw "The world map heading was not found." }
    if ($null -eq (Wait-UiaByName $mapRoot 'Regions in view' 15)) { throw "The world map region list was not found." }
    if ($null -eq (Wait-UiaByName $mapRoot 'Show infohubs' 5)) { throw "The infohub layer filter was not found in the full smoke run." }
    # Zoom out one step so the viewport covers regions beyond the current one. The current and
    # connected regions deliberately suppress anonymous estimate dots, so a tight zoom on an empty
    # home region would have no anonymous dots to report.
    $zoomOut = Wait-UiaByName $mapRoot 'Zoom out' 5
    if ($null -eq $zoomOut) { throw "The map zoom-out button was not found." }
    $zoomOut.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    if ($null -eq (Wait-UiaByName $mapRoot 'Zoom 3 of 8' 5)) {
        throw "Zoom out did not move to zoom level 3."
    }
    $mapDotCount = 0
    $deadline = (Get-Date).AddSeconds(25)
    while ((Get-Date) -lt $deadline -and $mapDotCount -le 0) {
        try {
            $mapDetails = Read-UiaHelpTextById $mapRoot 'MapStatus' 1
            if ($null -ne $mapDetails -and $mapDetails -match '(\d+) anonymous resident dots') {
                $mapDotCount = [int]$Matches[1]
            }
        }
        catch {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-map-dots-failure.png'
            throw ("The map dot summary could not be read: " + $_.Exception.Message + " Screenshot: " + $shot)
        }
        if ($mapDotCount -le 0) { Start-Sleep -Milliseconds 500 }
    }
    if ($mapDotCount -le 0) { throw "The world map did not report any anonymous resident dots." }
    Write-Output ("GUI_MAP_DOTS_OK " + $mapDotCount)
    Write-Output 'GUI_MAP_OK'
    Save-Screenshot $map ('fopslop-live-map-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
    Close-NativeWindow $map

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Preferences'
    $preferences = Wait-WindowTitle $viewer 'Preferences' 15
    if ($preferences -eq [IntPtr]::Zero) { throw "The preferences window did not open." }
    $preferencesRoot = [System.Windows.Automation.AutomationElement]::FromHandle($preferences)
    $worldTab = Wait-UiaByName $preferencesRoot 'World preferences' 10
    if ($null -eq $worldTab) { throw "The World preferences tab was not found." }
    $worldTab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $neighborRegions = Wait-UiaByName $preferencesRoot 'Nearby regions to connect' 10
    if ($null -eq $neighborRegions) { throw "The nearby-region connection preference was not found." }
    if ($null -eq (Wait-UiaByName $preferencesRoot 'Chat colors preferences' 10)) {
        throw "The Chat colors preferences tab was not found."
    }
    Write-Output 'GUI_PREFERENCES_OK'
    Close-NativeWindow $preferences

    if (-not $SkipPeerChat) {
        # Outgoing path: the peer watches, the GUI composer sends.
        $outboundNonce = [Guid]::NewGuid().ToString('N').Substring(0, 8)
        $outboundLine = "GUI outbound smoke $outboundNonce"
        $watchArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-watch', '--location', $profile.Location)
        $watcher = Start-Process -FilePath 'dotnet' -ArgumentList $watchArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $watchLog -RedirectStandardError $watchErr
        $watching = $false
        $deadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $deadline) {
            if ($watcher.HasExited) { throw "The peer watcher exited before it was ready." }
            if (Test-Path $watchLog) {
                $watchText = Get-Content $watchLog -Raw
                if ($watchText -like '*"code":"Watching"*') { $watching = $true; break }
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $watching) { throw "The peer watcher did not become ready." }

        $root = Get-UiaRoot $viewer
        $conversations = Find-UiaByTypeAndName $root ([System.Windows.Automation.ControlType]::List) 'Conversations'
        if ($null -ne $conversations) {
            $conversationItemCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ListItem)
            foreach ($conversationItem in $conversations.FindAll([System.Windows.Automation.TreeScope]::Children, $conversationItemCondition)) {
                if ($conversationItem.Current.Name.StartsWith('Nearby', [System.StringComparison]::OrdinalIgnoreCase)) {
                    [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
                    $conversationItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                    Start-Sleep -Milliseconds 700
                    break
                }
            }
        }
        $root = Get-UiaRoot $viewer
        $composer = Find-UiaByAutomationId $root 'MessageComposer'
        if ($null -eq $composer) { throw "The message composer edit control was not found." }
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        try { $composer.SetFocus() } catch { }
        Start-Sleep -Milliseconds 600
        # SendKeys loses characters while Avalonia renders the transcript. Set the value through
        # the text box's ValuePattern so the outgoing line reaches the composer intact.
        $composer.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($outboundLine)
        Start-Sleep -Milliseconds 800
        $sendButton = Wait-UiaByName $root 'Send message' 6
        if ($null -eq $sendButton) { throw "The send button was not found." }
        if ($sendButton.Current.IsEnabled -eq $false) { throw "The send button stayed disabled after entering text." }
        $sendButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

        if (-not $watcher.WaitForExit(60000)) { $watcher.Kill(); throw "The peer watcher timed out." }
        $outboundReceived = $false
        if (Test-Path $watchLog) {
            $watchText = Get-Content $watchLog -Raw
            if ($watchText -like ('*"code":"Received"*' + '*' + $outboundLine + '*')) { $outboundReceived = $true }
        }
        if (-not $outboundReceived) {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-outbound-failure.png'
            throw "The peer did not receive the outgoing nearby chat. Screenshot: $shot"
        }
        Write-Output 'GUI_OUTBOUND_CHAT_OK'

        $root = Get-UiaRoot $viewer
        if ($null -ne (Find-UiaByName $root 'Copy transcript')) {
            throw "The removed Copy transcript button is still visible."
        }
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
        [System.Windows.Forms.SendKeys]::SendWait('^+c')
        Start-Sleep -Milliseconds 800
        $clipboardText = Get-Clipboard -Raw
        if ($null -eq $clipboardText -or $clipboardText -notlike ("*" + $outboundLine + "*")) {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-own-echo-failure.png'
            throw "The viewer transcript did not include its own outgoing message. Screenshot: $shot"
        }
        Write-Output 'GUI_TRANSCRIPT_COPY_SHORTCUT_OK'

        # Message bodies must be mouse-selectable and copyable, not just whole-transcript copies.
        Set-Clipboard -Value ' ' -ErrorAction SilentlyContinue
        $selectedText = Copy-AllTranscriptText $viewer 'Nearby chat transcript'
        if ([string]::IsNullOrWhiteSpace($selectedText) -or $selectedText -notlike ('*' + $outboundLine + '*')) {
            throw "Transcript text could not be selected and copied as one chat surface."
        }
        Write-Output 'GUI_TEXT_SELECTION_OK'

        # The find box is hidden until requested; filtering and Escape must both work.
        $root = Get-UiaRoot $viewer
        $findButton = Wait-UiaByName $root 'Find in transcript' 6
        if ($null -eq $findButton) { throw "The transcript find button was not found." }
        $findButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 600
        $findEdit = Find-UiaEditByName $root 'Find in transcript'
        if ($null -eq $findEdit) { throw "The transcript find box did not appear on demand." }
        $findText = 'zzz-no-transcript-match'
        $findEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($findText)
        $emptyState = Wait-UiaByName $root ('No messages match ' + $findText + '.') 6
        if ($null -eq $emptyState) { throw "The transcript filter did not hide non-matching messages." }
        try { $findEdit.SetFocus() } catch { }
        Start-Sleep -Milliseconds 300
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Start-Sleep -Milliseconds 800
        if ($null -eq (Find-TranscriptText $viewer 'Nearby chat transcript' $outboundLine)) {
            throw "Escape did not restore the transcript after filtering."
        }
        Write-Output 'GUI_FIND_OK'

        $peerArgs = @('run', '--project', $liveProject, '--no-build', '--', '--feature', 'gui-peer-chat', '--location', $profile.Location)
        $peer = Start-Process -FilePath 'dotnet' -ArgumentList $peerArgs -PassThru -NoNewWindow `
            -RedirectStandardOutput $peerLog -RedirectStandardError $peerErr
        if (-not $peer.WaitForExit(120000)) { $peer.Kill(); throw "The peer chat process timed out." }

        $line = $null
        $imLine = $null
        $peerPassed = $false
        if (Test-Path $peerLog) {
            foreach ($text in Get-Content $peerLog) {
                if ($text -match '"code"\s*:\s*"Passed"') { $peerPassed = $true }
                if ($text -match '"text"\s*:\s*"([^"]+)"') { $line = $Matches[1] }
                if ($text -match '"imText"\s*:\s*"([^"]+)"') { $imLine = $Matches[1] }
            }
        }
        if (-not $peerPassed) {
            $err = if (Test-Path $peerErr) { Get-Content $peerErr -Raw } else { '' }
            throw ("The peer chat live test did not pass. " + $err)
        }
        if ([string]::IsNullOrWhiteSpace($line)) { throw "The peer chat process did not report the sent message." }

        $nearbyReceived = $false
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            if ($null -ne (Find-TranscriptText $viewer 'Nearby chat transcript' $line)) {
                $nearbyReceived = $true
                break
            }
            Start-Sleep -Seconds 1
        }
        if (-not $nearbyReceived) {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-nearby-failure.png'
            throw "The viewer did not display the nearby shout. The peer may be muted; check the Mute list. Screenshot: $shot"
        }
        Write-Output 'GUI_NEARBY_CHAT_OK'

        $imReceived = $false
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-Date) -lt $deadline) {
            $root = Get-UiaRoot $viewer
            if (Select-UnreadConversation $viewer $root) {
                if ($null -ne (Find-VisibleTextContaining $root $imLine)) { $imReceived = $true }
            }
            if ($imReceived) { break }
            Start-Sleep -Seconds 1
        }
        if (-not $imReceived) {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-im-failure.png'
            throw "The viewer did not display the peer instant message. The peer may be muted; check the Mute list. Screenshot: $shot"
        }
        Write-Output 'GUI_IM_OK'

        # The chat-wide context menu is the keyboard-accessible sender action surface.
        $root = Get-UiaRoot $viewer
        $imText = Find-VisibleTextContaining $root $imLine
        if ($null -eq $imText) { throw "The instant-message transcript text was not found." }
        Dismiss-ConferenceInvitation $viewer
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        $transcript = Find-UiaByAutomationId $root 'ChatTranscript'
        if ($null -eq $transcript) { throw "The chat transcript control was not found." }
        try { $transcript.SetFocus() } catch { }
        Start-Sleep -Milliseconds 600
        Write-Output ("CHAT_MENU_FOCUS viewer=" + $viewer.MainWindowHandle + " foreground=" + [GuiSmokeNative]::ForegroundWindow())
        [System.Windows.Forms.SendKeys]::SendWait('+{F10}')
        $menuItem = $null
        $desktop = [System.Windows.Automation.AutomationElement]::RootElement
        $menuCondition = New-Object System.Windows.Automation.AndCondition(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::MenuItem)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty,
                'Copy mention URI')))
        $deadline = (Get-Date).AddSeconds(6)
        while ((Get-Date) -lt $deadline -and $null -eq $menuItem) {
            $menuItem = $desktop.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $menuCondition)
            if ($null -eq $menuItem) { Start-Sleep -Milliseconds 300 }
        }
        if ($null -eq $menuItem) {
            $menuTypeCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::MenuItem)
            $visibleMenuItems = @($desktop.FindAll(
                [System.Windows.Automation.TreeScope]::Descendants, $menuTypeCondition) |
                ForEach-Object { $_.Current.Name })
            Write-Output ("CHAT_MENU_ITEMS " + ($visibleMenuItems -join ' | '))
            throw "The chat sender context menu did not open."
        }
        $menuItem.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 700
        $clipboardText = Get-Clipboard -Raw
        if ($clipboardText -notlike 'secondlife:///app/agent/*/mention*') {
            throw "Copy mention URI did not place an SL mention URI on the clipboard."
        }
        Write-Output 'GUI_CHAT_MENU_OK'

        Start-Sleep -Milliseconds 500
        $chatShot = Save-Screenshot $viewer.MainWindowHandle ('fopslop-live-chat-' + $AccountIndex + '.png')
        Write-Output ("SCREENSHOT " + $chatShot)
    }

    # The login-time inventory cache should have written personal and Library folder maps
    # under LibFopSLop\viewer\<firstname.lastname>\cache during this run.
    $cacheDirectory = Join-Path $env:LOCALAPPDATA 'LibFopSLop\viewer'
    $cacheFile = $null
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline -and $null -eq $cacheFile) {
        $cacheFile = Get-ChildItem $cacheDirectory -Filter 'inventory-cache-*.json' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -gt $smokeStarted } |
            Select-Object -First 1
        if ($null -eq $cacheFile) { Start-Sleep -Seconds 1 }
    }
    if ($null -eq $cacheFile) { throw "The inventory cache was not written during the session." }
    $cacheDocument = Get-Content $cacheFile.FullName -Raw | ConvertFrom-Json
    $cacheFolders = @($cacheDocument.folders.PSObject.Properties).Count
    $libraryFolders = @($cacheDocument.libraryFolders.PSObject.Properties).Count
    if ($cacheFolders -eq 0) { throw "The inventory cache did not contain any personal folders." }
    if ($libraryFolders -eq 0) { throw "The inventory cache did not contain any Library folders." }
    Write-Output ("GUI_INVENTORY_CACHE_OK folders=" + $cacheFolders + " libraryFolders=" + $libraryFolders)

    Write-Output 'GUI_LIVE_SMOKE_PASSED'
    exit 0
}
catch {
    Write-Output ("GUI_LIVE_SMOKE_FAILED " + $_.Exception.Message)
    if ($null -ne $viewer -and -not $viewer.HasExited) {
        try {
            $failureShot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-failure.png'
            Write-Output ("SCREENSHOT " + $failureShot)
        }
        catch { }
    }
    if (Test-Path $viewerErr) {
        $tail = Get-Content $viewerErr -Tail 20
        if ($tail) { Write-Output ('VIEWER_STDERR ' + ($tail -join ' | ')) }
    }
    exit 1
}
finally {
    if ([string]::IsNullOrWhiteSpace($themeSettingsPath) -eq $false -and (Test-Path -LiteralPath $themeSettingsPath)) {
        Remove-Item -LiteralPath $themeSettingsPath -ErrorAction SilentlyContinue
    }
    if ($null -ne $fixture -and -not $fixture.HasExited) {
        try { $fixture.Kill() } catch { }
    }
    if ($null -ne $watcher -and -not $watcher.HasExited) {
        try { $watcher.Kill() } catch { }
    }
    if ($null -ne $neighborPeer -and -not $neighborPeer.HasExited) {
        try { $neighborPeer.Kill() } catch { }
    }
    if ($null -ne $viewer -and -not $viewer.HasExited) {
        $viewer.Refresh()
        if ($KeepOpen) {
            Write-Output 'KEEPING_VIEWER_OPEN'
        }
        else {
            $handle = [GuiSmokeNative]::Find([uint32]$viewer.Id, 'FopSLop Viewer')
            if ($handle -ne [IntPtr]::Zero) { Close-NativeWindow $handle }
            if (-not $viewer.WaitForExit(15000)) { $viewer.Kill() }
        }
    }
}
