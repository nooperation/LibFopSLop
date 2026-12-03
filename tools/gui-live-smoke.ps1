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
    [int]$AccountIndex = 0,
    [int]$TimeoutSeconds = 120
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
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
  public static IntPtr Find(uint processId, string titlePart) {
    IntPtr found = IntPtr.Zero;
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
        $connected = Find-UiaByName $root 'Connected'
        $transcript = Find-UiaByName $root 'Nearby chat transcript'
        return ($null -ne $connected -and $null -ne $transcript)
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
$watcher = $null
Remove-Item $viewerLog, $viewerErr, $peerLog, $peerErr, $watchLog, $watchErr -ErrorAction SilentlyContinue

try {
    if (-not (Test-Path $viewerExe)) {
        & dotnet build (Join-Path $repo 'LibFopSLop.Avalonia\LibFopSLop.Avalonia.csproj') -v q | Out-Null
    }
    & dotnet build $liveProject -v q | Out-Null

    $profile = Get-SmokeProfile $AccountIndex
    Write-Output ("SMOKE_ACCOUNT " + $profile.Username)

    $env:LIBFOPSLOP_VIEWER_TEST_USER = $profile.Username
    $env:LIBFOPSLOP_VIEWER_TEST_DIGEST = $profile.DigestBase64
    $env:LIBFOPSLOP_VIEWER_TEST_START = $profile.Location
    try {
        $viewer = Start-Process -FilePath $viewerExe -PassThru `
            -RedirectStandardOutput $viewerLog -RedirectStandardError $viewerErr
    }
    finally {
        Remove-Item Env:LIBFOPSLOP_VIEWER_TEST_USER, Env:LIBFOPSLOP_VIEWER_TEST_DIGEST, Env:LIBFOPSLOP_VIEWER_TEST_START -ErrorAction SilentlyContinue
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

    foreach ($movementName in @(
        'Hold to turn left', 'Hold to move forward', 'Hold to turn right',
        'Hold to move left', 'Hold to move backward', 'Hold to move right',
        'Browse attachments')) {
        if ($null -eq (Wait-UiaByName $root $movementName 8)) {
            throw "The movement pad control '$movementName' was not found."
        }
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

    # The left rail opens the people/world panels.
    $root = Get-UiaRoot $viewer
    $friendsButton = Wait-UiaByName $root 'Open friends' 8
    if ($null -eq $friendsButton) { throw "The Friends shortcut was not found." }
    $friendsButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $peopleWindow = Wait-WindowTitle $viewer 'People and world' 15
    if ($peopleWindow -eq [IntPtr]::Zero) { throw "The People and world window did not open." }
    $peopleRoot = [System.Windows.Automation.AutomationElement]::FromHandle($peopleWindow)
    if ($null -eq (Wait-UiaByName $peopleRoot 'Friends list' 15)) { throw "The friends list was not found in the People and world window." }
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
    $uuidRect = $uuidItem.Current.BoundingRectangle
    $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    try {
        $clickX = [int]($uuidRect.X + [Math]::Min(150, $uuidRect.Width / 2))
        $clickY = [int]($uuidRect.Y + $uuidRect.Height / 2)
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

    # Double-clicking a non-preview item opens the editable properties form.
    [GuiSmokeNative]::SetForegroundWindow($inventory) | Out-Null
    Start-Sleep -Milliseconds 300
    $uuidItem.SetFocus()
    $propertiesRect = $uuidItem.Current.BoundingRectangle
    $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    try {
        $clickX = [int]($propertiesRect.X + [Math]::Min(150, $propertiesRect.Width / 2))
        $clickY = [int]($propertiesRect.Y + $propertiesRect.Height / 2)
        [GuiSmokeNative]::SetCursorPos($clickX, $clickY) | Out-Null
        Start-Sleep -Milliseconds 250
        [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 120
        [GuiSmokeNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [GuiSmokeNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
    }
    finally {
        [GuiSmokeNative]::SetThreadDpiAwarenessContext($previousContext) | Out-Null
    }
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
    Write-Output 'GUI_PROFILE_OK'
    Close-NativeWindow $profileWindow

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Map'
    $map = Wait-WindowTitle $viewer 'Map' 15
    if ($map -eq [IntPtr]::Zero) { throw "The map window did not open." }
    $mapRoot = [System.Windows.Automation.AutomationElement]::FromHandle($map)
    if ($null -eq (Wait-UiaByName $mapRoot 'World map' 15)) { throw "The world map heading was not found." }
    if ($null -eq (Wait-UiaByName $mapRoot 'Regions in view' 15)) { throw "The world map region list was not found." }
    $zoomIn = Wait-UiaByName $mapRoot 'Zoom in' 5
    if ($null -eq $zoomIn) { throw "The map zoom-in button was not found." }
    $zoomIn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
    if ($null -eq (Wait-UiaByName $mapRoot 'Zoom 1 of 8' 5)) {
        throw "Zoom in did not move to the most detailed zoom level."
    }
    Write-Output 'GUI_MAP_OK'
    Save-Screenshot $map ('fopslop-live-map-' + $AccountIndex + '.png') | ForEach-Object { Write-Output ("SCREENSHOT " + $_) }
    Close-NativeWindow $map

    Start-Sleep -Milliseconds 800
    $root = Get-UiaRoot $viewer
    Invoke-Menu $root 'View' 'Preferences'
    $preferences = Wait-WindowTitle $viewer 'Preferences' 15
    if ($preferences -eq [IntPtr]::Zero) { throw "The preferences window did not open." }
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
        $composer = Find-UiaEditByName $root 'Message to nearby chat'
        if ($null -eq $composer) { throw "The message composer edit control was not found." }
        [GuiSmokeNative]::SetForegroundWindow($viewer.MainWindowHandle) | Out-Null
        try { $composer.SetFocus() } catch { }
        Start-Sleep -Milliseconds 600
        [System.Windows.Forms.SendKeys]::SendWait('^a')
        [System.Windows.Forms.SendKeys]::SendWait($outboundLine)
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
        $copyButton = Find-UiaByName $root 'Copy transcript'
        if ($null -eq $copyButton) { throw "The copy transcript button was not found." }
        $copyButton.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 800
        $clipboardText = Get-Clipboard -Raw
        if ($null -eq $clipboardText -or $clipboardText -notlike ("*" + $outboundLine + "*")) {
            $shot = Save-Screenshot $viewer.MainWindowHandle 'fopslop-live-own-echo-failure.png'
            throw "The viewer transcript did not include its own outgoing message. Screenshot: $shot"
        }
        Write-Output 'GUI_COPY_TRANSCRIPT_OK'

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
        $imRect = $imText.Current.BoundingRectangle
        $previousContext = [GuiSmokeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
        try {
            $clickX = [int]($imRect.X + [Math]::Min(120, $imRect.Width / 2))
            $clickY = [int]($imRect.Y + 20)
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
        if ($null -eq $menuItem) { throw "The chat sender context menu did not open." }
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
    if (Test-Path $viewerErr) {
        $tail = Get-Content $viewerErr -Tail 20
        if ($tail) { Write-Output ('VIEWER_STDERR ' + ($tail -join ' | ')) }
    }
    exit 1
}
finally {
    if ($null -ne $watcher -and -not $watcher.HasExited) {
        try { $watcher.Kill() } catch { }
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
