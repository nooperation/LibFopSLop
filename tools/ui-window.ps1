#requires -Version 5.1
<#
.SYNOPSIS
  UI Automation helpers for inspecting and driving viewer windows (dialogs, floaters, menus) from a
  terminal, when the diagnostics server has no action for the thing under test.

.DESCRIPTION
  Verbs:
    list    -ProcessId <pid>                 List the process's top-level windows (handle, visible, title, rect).
    read    -Handle <hwnd> [-SelectTab name] Dump tabs, text, edits, check boxes, combos and buttons of a window;
                                             optionally select a tab first.
    invoke  -Handle <hwnd> -Name <name>      Press Escape (closes open menus), then Invoke the first descendant
                                             with that automation name.
    capture -ProcessId <pid> -OutputPath <png>  Bring the main window forward and save a primary-screen PNG.
    window  -Handle <hwnd> -OutputPath <png>    Save just that window (PrintWindow, full content), even when it is
                                             covered or the terminal holds the foreground.

  Prefer the diagnostics server (tools/sl.ps1) for world state; use this for Avalonia UI the server
  does not expose. Capture is a desktop screenshot: DIP-scaled and includes other windows.

.EXAMPLE
  tools/ui-window.ps1 list -ProcessId 1234
  tools/ui-window.ps1 read -Handle 655432 -SelectTab General
  tools/ui-window.ps1 invoke -Handle 655432 -Name 'Take Copy'
  tools/ui-window.ps1 capture -ProcessId 1234 -OutputPath agent-temp/ui/shot.png
#>
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('list', 'read', 'invoke', 'capture', 'window')]
    [string]$Verb,
    [int]$ProcessId,
    [long]$Handle,
    [string]$Name,
    [string]$SelectTab,
    [string]$OutputPath
)

$ErrorActionPreference = 'Stop'

function Get-RootElement {
    if ($Handle -eq 0) {
        throw '-Handle is required (use the list verb to find it).'
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes
    $root = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Handle)
    if ($null -eq $root) {
        throw "No automation element for window $Handle."
    }

    return $root
}

function Find-Descendants($root, [System.Windows.Automation.ControlType]$type) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $type)
    return $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

switch ($Verb) {
    'list' {
        if ($ProcessId -eq 0) {
            throw '-ProcessId is required.'
        }

        Add-Type -Namespace FopSlopUi -Name Windows -MemberDefinition @'
public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
[DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
[DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int maxCount);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
'@
        $windows = New-Object System.Collections.Generic.List[object]
        $callback = {
            param([IntPtr]$hWnd, [IntPtr]$lParam)
            $windowPid = 0
            [FopSlopUi.Windows]::GetWindowThreadProcessId($hWnd, [ref]$windowPid) | Out-Null
            if ($windowPid -eq $ProcessId) {
                $builder = New-Object System.Text.StringBuilder 512
                [FopSlopUi.Windows]::GetWindowText($hWnd, $builder, $builder.Capacity) | Out-Null
                $rect = New-Object FopSlopUi.Windows+RECT
                [FopSlopUi.Windows]::GetWindowRect($hWnd, [ref]$rect) | Out-Null
                $windows.Add([pscustomobject]@{
                    Handle = $hWnd.ToInt64()
                    Visible = [FopSlopUi.Windows]::IsWindowVisible($hWnd)
                    Title = $builder.ToString()
                    Left = $rect.Left
                    Top = $rect.Top
                    Width = $rect.Right - $rect.Left
                    Height = $rect.Bottom - $rect.Top
                })
            }
            return $true
        }

        [FopSlopUi.Windows]::EnumWindows($callback, [IntPtr]::Zero) | Out-Null
        $windows | Sort-Object Visible -Descending | Format-Table -AutoSize | Out-String -Width 200
    }

    'read' {
        $root = Get-RootElement
        $tabs = Find-Descendants $root ([System.Windows.Automation.ControlType]::TabItem)
        if ($tabs.Count -gt 0) {
            'TABS: ' + (($tabs | ForEach-Object { $_.Current.Name }) -join ' | ')
        }

        if ([string]::IsNullOrWhiteSpace($SelectTab) -eq $false) {
            $target = $tabs | Where-Object { $_.Current.Name -eq $SelectTab } | Select-Object -First 1
            if ($null -eq $target) {
                throw "No tab named $SelectTab."
            }

            $pattern = $null
            if ($target.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
                ([System.Windows.Automation.SelectionItemPattern]$pattern).Select()
                Start-Sleep -Milliseconds 300
            }
        }

        "WINDOW: $($root.Current.Name)"
        foreach ($text in (Find-Descendants $root ([System.Windows.Automation.ControlType]::Text))) {
            if ([string]::IsNullOrWhiteSpace($text.Current.Name) -eq $false) {
                "TEXT: $($text.Current.Name)"
            }
        }

        foreach ($edit in (Find-Descendants $root ([System.Windows.Automation.ControlType]::Edit))) {
            $pattern = $null
            if ($edit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$pattern)) {
                $valuePattern = [System.Windows.Automation.ValuePattern]$pattern
                "EDIT: $($edit.Current.Name) = $($valuePattern.Current.Value) (readOnly=$($valuePattern.Current.IsReadOnly))"
            }
        }

        foreach ($check in (Find-Descendants $root ([System.Windows.Automation.ControlType]::CheckBox))) {
            $pattern = $null
            if ($check.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) {
                "CHECK: $($check.Current.Name) = $(([System.Windows.Automation.TogglePattern]$pattern).Current.ToggleState) enabled=$($check.Current.IsEnabled)"
            }
        }

        foreach ($combo in (Find-Descendants $root ([System.Windows.Automation.ControlType]::ComboBox))) {
            $selection = ''
            $pattern = $null
            if ($combo.TryGetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern, [ref]$pattern)) {
                $selected = ([System.Windows.Automation.SelectionPattern]$pattern).Current.GetSelection()
                if ($selected.Length -gt 0) {
                    $selection = $selected[0].Current.Name
                }
            }

            "COMBO: $($combo.Current.Name) = $selection enabled=$($combo.Current.IsEnabled)"
        }

        foreach ($button in (Find-Descendants $root ([System.Windows.Automation.ControlType]::Button))) {
            "BUTTON: $($button.Current.Name) enabled=$($button.Current.IsEnabled)"
        }
    }

    'invoke' {
        if ([string]::IsNullOrWhiteSpace($Name)) {
            throw '-Name is required.'
        }

        Add-Type -Namespace FopSlopUi -Name Keys -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
'@
        [FopSlopUi.Keys]::keybd_event(0x1B, 0, 0, [UIntPtr]::Zero)
        [FopSlopUi.Keys]::keybd_event(0x1B, 0, 0x0002, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 250

        $root = Get-RootElement
        $condition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
        $target = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $target) {
            throw "No element named '$Name'."
        }

        $pattern = $null
        if ($target.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern) -eq $false) {
            throw "Element '$Name' does not support Invoke."
        }

        ([System.Windows.Automation.InvokePattern]$pattern).Invoke()
        "invoked $Name"
    }

    'window' {
        if ($Handle -eq 0 -or [string]::IsNullOrWhiteSpace($OutputPath)) {
            throw '-Handle and -OutputPath are required.'
        }

        Add-Type -AssemblyName System.Drawing
        Add-Type -Namespace FopSlopUi -Name Print -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
'@
        # Physical pixels: without this a scaled display reports a smaller rect and the capture is clipped.
        [FopSlopUi.Print]::SetProcessDPIAware() | Out-Null
        $rect = New-Object FopSlopUi.Print+Rect
        [FopSlopUi.Print]::GetWindowRect([IntPtr]$Handle, [ref]$rect) | Out-Null
        $width = $rect.Right - $rect.Left
        $height = $rect.Bottom - $rect.Top
        $bitmap = New-Object System.Drawing.Bitmap $width, $height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            # PW_RENDERFULLCONTENT (2): includes DirectComposition content such as the Avalonia scene.
            $ok = [FopSlopUi.Print]::PrintWindow([IntPtr]$Handle, $hdc, 2)
            $graphics.ReleaseHdc($hdc)
            if (-not $ok) {
                throw "PrintWindow failed for $Handle."
            }

            $directory = Split-Path -Parent $OutputPath
            if ([string]::IsNullOrWhiteSpace($directory) -eq $false -and (Test-Path -LiteralPath $directory) -eq $false) {
                New-Item -ItemType Directory -Path $directory | Out-Null
            }

            $bitmap.Save($OutputPath, [System.Drawing.Imaging.ImageFormat]::Png)
            "$OutputPath ${width}x${height}"
        }
        finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }

    'capture' {
        if ($ProcessId -eq 0 -or [string]::IsNullOrWhiteSpace($OutputPath)) {
            throw '-ProcessId and -OutputPath are required.'
        }

        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        Add-Type -Namespace FopSlopUi -Name Focus -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
'@
        $process = Get-Process -Id $ProcessId
        if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
            throw "Process $ProcessId has no main window."
        }

        [FopSlopUi.Focus]::ShowWindow($process.MainWindowHandle, 9) | Out-Null
        [FopSlopUi.Focus]::SetForegroundWindow($process.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 700

        $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $bitmap = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
            $directory = Split-Path -Parent $OutputPath
            if ([string]::IsNullOrWhiteSpace($directory) -eq $false -and (Test-Path -LiteralPath $directory) -eq $false) {
                New-Item -ItemType Directory -Path $directory | Out-Null
            }

            $bitmap.Save($OutputPath, [System.Drawing.Imaging.ImageFormat]::Png)
        }
        finally {
            $graphics.Dispose()
            $bitmap.Dispose()
        }

        $OutputPath
    }
}
