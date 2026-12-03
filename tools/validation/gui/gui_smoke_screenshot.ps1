# gui_smoke_screenshot.ps1 - launch the GUI, drive it via UI Automation, and
# capture a window screenshot for visual verification of GUI changes.
#
# Usage:
#   pwsh tools/validation/gui/gui_smoke_screenshot.ps1 -ExePath <NeversoftMultitool.exe> -OutPng shot.png
#     [-NavItem "Meshes & Characters"]     # NavigationView item to select first
#     [-BrowsePath C:\some\folder]         # invoke "Browse folder..." and drive the picker dialog
#     [-Invoke "Collapse file list panel","Collapse side panel"]  # buttons to invoke by UIA name, in order
#     [-WaitForName "File Name"]           # poll until an element with this UIA name exists (e.g. scan done)
#     [-HoverOver "File Name"]             # park the cursor over this element before the screenshot
#     [-SettleSec 8]                       # extra wait before the screenshot (async work a selection kicked off)
#     [-KeepOpen]                          # leave the app running afterwards
#
# The app instance is launched fresh each run and closed at the end unless
# -KeepOpen is given, so it never touches an instance the user has open.

param(
    [Parameter(Mandatory)] [string]$ExePath,
    [Parameter(Mandatory)] [string]$OutPng,
    [string]$NavItem,
    [string]$BrowsePath,
    [string]$ArchivePath,
    [string[]]$Invoke,
    [string]$WaitForName,
    [string]$HoverOver,
    [switch]$SharedSource,
    [string]$AssetKind,
    [switch]$AuditExplore,
    [string]$Theme,
    [string]$Language,
    [string]$SaveAction,
    [string]$SavePath,
    [int]$SettleSec = 0,
    [switch]$KeepOpen
)

$ErrorActionPreference = 'Stop'
$helperSourceHash = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($BrowsePath) { $BrowsePath = [IO.Path]::GetFullPath($BrowsePath) }
if ($ArchivePath) { $ArchivePath = [IO.Path]::GetFullPath($ArchivePath) }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class GuiSmokeNative
{
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] public static extern IntPtr SendMessageText(IntPtr hWnd, uint msg, IntPtr wParam, string lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] public static extern IntPtr SendMessageGetText(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    // Deep search: EnumChildWindows already walks the whole subtree, which
    // GetDlgItem/FindWindowEx (direct children only) cannot.
    public static IntPtr FindDescendant(IntPtr parent, string className, int controlId)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parent, (h, l) =>
        {
            if (GetDlgCtrlID(h) != controlId) return true;
            var cls = new StringBuilder(256);
            GetClassName(h, cls, 256);
            if (cls.ToString() != className) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@

function Find-ByName([System.Windows.Automation.AutomationElement]$Root, [string]$Name, [int]$TimeoutSec = 10) {
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $element = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    throw "UIA element named '$Name' not found within ${TimeoutSec}s"
}

function Invoke-Element([System.Windows.Automation.AutomationElement]$Element) {
    # A name usually matches the TextBlock INSIDE a row, and the pattern lives on
    # the row container, so walk up until one of the two patterns is available.
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $name = $Element.Current.Name
    $current = $Element
    for ($depth = 0; $depth -lt 6 -and $current; $depth++) {
        $pattern = $null
        if ($current.TryGetCurrentPattern(
                [System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
            $pattern.Invoke(); return
        }
        if ($current.TryGetCurrentPattern(
                [System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) {
            $pattern.Select(); return
        }
        $current = $walker.GetParent($current)
    }
    throw "Element '$name' and its ancestors support neither Invoke nor SelectionItem"
}

function Find-ById([System.Windows.Automation.AutomationElement]$Root, [string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $element = $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if (-not $element) { throw "UIA element '$Id' not found in this application window" }
    return $element
}

function Expand-SidebarItem([System.Windows.Automation.AutomationElement]$Root, [string]$Id) {
    # Expand the owned NavigationView hierarchy before looking for virtualized children.
    $item = Find-ById $Root $Id
    $pattern = $item.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    if ($pattern.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) {
        $pattern.Expand()
        Start-Sleep -Milliseconds 300
    }
}

function Select-SidebarItem([System.Windows.Automation.AutomationElement]$Root, [string]$Id) {
    # Destination selection is a SelectionItem operation, including application Settings.
    if ($Id.StartsWith('Explore.')) { Expand-SidebarItem $Root 'Navigation.Explore' }
    if ($Id.StartsWith('Explore.AssetKind.')) { Expand-SidebarItem $Root 'Explore.assets' }
    $item = Find-ById $Root $Id
    $pattern = $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $pattern.Select()
    Start-Sleep -Milliseconds 300
    if (-not $pattern.Current.IsSelected) { throw "Sidebar destination '$Id' did not become selected" }
}

function Get-AssetDestination([string]$Name) {
    # Keep the existing human-readable -AssetKind values while accepting stable category identifiers.
    $destinations = @{
        'Textures' = 'Textures'
        'Bitmaps' = 'RleBitmaps'
        'RLE Bitmaps' = 'RleBitmaps'
        'RleBitmaps' = 'RleBitmaps'
        'Meshes and characters' = 'MeshConverter'
        'Meshes & Characters' = 'MeshConverter'
        'Meshes' = 'MeshConverter'
        'MeshConverter' = 'MeshConverter'
        'Audio' = 'AudioConverter'
        'AudioConverter' = 'AudioConverter'
        'Video' = 'VideoConverter'
        'VideoConverter' = 'VideoConverter'
    }
    if (-not $destinations.ContainsKey($Name)) { throw "Unknown asset category '$Name'" }
    return 'Explore.AssetKind.' + $destinations[$Name]
}

function Select-ComboItem([System.Windows.Automation.AutomationElement]$Root, [string]$Id, [string]$Name) {
    $combo = Find-ById $Root $Id
    $pattern = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $pattern.Expand()
    Start-Sleep -Milliseconds 300
    try { Invoke-Element (Find-ByName $Root $Name) }
    catch {
        # WinUI can invalidate a popup peer while closing it after a successful selection.
        # Accept that provider error only when the owned ComboBox confirms the requested value.
        $selection = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        if ($selection.Count -ne 1 -or $selection[0].Current.Name -ne $Name) { throw }
    }
    Start-Sleep -Seconds 1
}

function Complete-SavePicker([System.Windows.Automation.AutomationElement]$Root, [string]$Path) {
    $targetPath = [IO.Path]::GetFullPath($Path)
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ClassNameProperty, '#32770')
    $deadline = (Get-Date).AddSeconds(10)
    $dialog = $null
    do {
        $dialog = $Root.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if (-not $dialog) { Start-Sleep -Milliseconds 250 }
    } while (-not $dialog -and (Get-Date) -lt $deadline)
    if (-not $dialog) { throw 'The owned save dialog did not appear' }
    $handle = [IntPtr]$dialog.Current.NativeWindowHandle
    $edit = [GuiSmokeNative]::FindDescendant($handle, 'Edit', 1148)
    if ($edit -eq [IntPtr]::Zero) { $edit = [GuiSmokeNative]::FindDescendant($handle, 'Edit', 1152) }
    $ok = [GuiSmokeNative]::FindDescendant($handle, 'Button', 1)
    if ($edit -eq [IntPtr]::Zero -or $ok -eq [IntPtr]::Zero) { throw 'Owned save picker controls are unavailable' }
    [void][GuiSmokeNative]::SendMessageText($edit, 0x000C, [IntPtr]::Zero, $targetPath)
    $readBack = [Text.StringBuilder]::new(1024)
    [void][GuiSmokeNative]::SendMessageGetText($edit, 0x000D, [IntPtr]1024, $readBack)
    if ($readBack.ToString() -ne $targetPath) { throw 'Save path read-back did not match the explicit destination' }
    [void][GuiSmokeNative]::SendMessage($ok, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
    $deadline = (Get-Date).AddSeconds(45)
    while (-not (Test-Path -LiteralPath $targetPath) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 250 }
    if (-not (Test-Path -LiteralPath $targetPath)) { throw 'GUI export did not create the requested file' }
    return $targetPath
}

$process = Start-Process -FilePath $ExePath -PassThru -WindowStyle Hidden `
    -RedirectStandardOutput ($OutPng + '.stdout.log') -RedirectStandardError ($OutPng + '.stderr.log')
$originalPreferences = @{}
try {
    $deadline = (Get-Date).AddSeconds(30)
    while ($process.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline) {
        if ($process.HasExited) { throw "Application exited before opening its window; inspect $OutPng.stdout.log" }
        Start-Sleep -Milliseconds 500
        $process.Refresh()
    }
    if ($process.MainWindowHandle -eq 0) { throw "App window did not appear within 30s" }
    Start-Sleep -Seconds 3   # let the first tab finish loading

    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    [void][GuiSmokeNative]::SetForegroundWindow($process.MainWindowHandle)

    if ($NavItem) {
        if ($NavItem -eq 'Settings') { Select-SidebarItem $window 'Navigation.Settings' }
        elseif ($NavItem -in @('Data', 'Scripts')) { Select-SidebarItem $window 'Explore.data' }
        elseif ($NavItem -in @('Maps', 'Levels')) { Select-SidebarItem $window 'Explore.maps' }
        elseif ($NavItem -in @('Explore', 'Assets')) { Select-SidebarItem $window 'Explore.assets' }
        elseif ($NavItem.StartsWith('Explore.') -or $NavItem -eq 'Navigation.Settings') {
            Select-SidebarItem $window $NavItem
        }
        elseif ($NavItem -in @('Textures', 'Bitmaps', 'RLE Bitmaps', 'RleBitmaps', 'Meshes and characters',
                              'Meshes & Characters', 'Meshes', 'MeshConverter', 'Audio', 'AudioConverter', 'Video', 'VideoConverter')) {
            Select-SidebarItem $window (Get-AssetDestination $NavItem)
        }
        else { Invoke-Element (Find-ByName $window $NavItem) }
        Start-Sleep -Seconds 2
    }

    if ($BrowsePath) {
        if ($SharedSource) { Invoke-Element (Find-ById $window 'Explore.OpenFolder') }
        else { Invoke-Element (Find-ByName $window 'Browse folder...') }
        # The folder picker is a modal Win32 dialog (#32770) parented under the
        # app window itself, not a desktop top-level.
        $dialogCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ClassNameProperty, '#32770')
        $dialog = $null
        $deadline = (Get-Date).AddSeconds(10)
        while (-not $dialog -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 400
            $dialog = $window.FindFirst([System.Windows.Automation.TreeScope]::Children, $dialogCondition)
        }
        if (-not $dialog) { throw "Folder picker dialog did not appear" }

        # No global input (SendKeys would land wherever the user's focus is):
        # set the Folder edit's text via WM_SETTEXT, click Select Folder to
        # NAVIGATE into it, verify the breadcrumb, then click again to accept
        # the now-open folder. The commit button is IDOK (control id 1); it is
        # not exposed through UIA, so click it with BM_CLICK.
        $dialogHandle = [IntPtr]$dialog.Current.NativeWindowHandle
        $edit = [GuiSmokeNative]::FindDescendant($dialogHandle, 'Edit', 1152)
        if ($edit -eq [IntPtr]::Zero) { throw "Folder-name edit (id 1152) not found in picker dialog" }
        $okHandle = [GuiSmokeNative]::FindDescendant($dialogHandle, 'Button', 1)
        if ($okHandle -eq [IntPtr]::Zero) { throw "Select Folder button (IDOK) not found" }

        [void][GuiSmokeNative]::SendMessageText($edit, 0x000C, [IntPtr]::Zero, $BrowsePath) # WM_SETTEXT

        # NEVER commit an unverified folder (committing whatever the dialog
        # opened on would scan the wrong tree). GetWindowText cannot read a
        # cross-process edit control, so read back with WM_GETTEXT.
        $readBack = New-Object System.Text.StringBuilder 1024
        [void][GuiSmokeNative]::SendMessageGetText($edit, 0x000D, [IntPtr]1024, $readBack) # WM_GETTEXT
        if ($readBack.ToString() -ne $BrowsePath) {
            throw "Folder edit reads '$($readBack.ToString())' instead of '$BrowsePath'; not committing"
        }

        # Select Folder with a full path in the box accepts that path directly
        # and closes the dialog; with a relative/partial value it may only
        # navigate, leaving the dialog open - click again in that case.
        [void][GuiSmokeNative]::SendMessage($okHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) # BM_CLICK
        Start-Sleep -Milliseconds 1200
        if ([GuiSmokeNative]::IsWindow($dialogHandle)) {
            [void][GuiSmokeNative]::SendMessage($okHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
            Start-Sleep -Milliseconds 1200
            if ([GuiSmokeNative]::IsWindow($dialogHandle)) { throw "Folder picker did not accept '$BrowsePath'" }
        }
        Start-Sleep -Seconds 1
    }

    if ($ArchivePath) {
        # Same modal #32770 as the folder picker, but the file dialog's name box
        # is a ComboBoxEx32 > Edit rather than a bare Edit, so the control is
        # located by class walk rather than by id.
        if ($SharedSource) { Invoke-Element (Find-ById $window 'Explore.OpenArchive') }
        else { Invoke-Element (Find-ByName $window 'Select archive...') }
        $dialogCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ClassNameProperty, '#32770')
        $dialog = $null
        $deadline = (Get-Date).AddSeconds(10)
        while (-not $dialog -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 400
            $dialog = $window.FindFirst([System.Windows.Automation.TreeScope]::Children, $dialogCondition)
        }
        if (-not $dialog) { throw "File picker dialog did not appear" }

        $dialogHandle = [IntPtr]$dialog.Current.NativeWindowHandle
        $edit = [GuiSmokeNative]::FindDescendant($dialogHandle, 'Edit', 1148)
        if ($edit -eq [IntPtr]::Zero) {
            $edit = [GuiSmokeNative]::FindDescendant($dialogHandle, 'Edit', 1152)
        }
        if ($edit -eq [IntPtr]::Zero) { throw "File-name edit not found in picker dialog" }
        $okHandle = [GuiSmokeNative]::FindDescendant($dialogHandle, 'Button', 1)
        if ($okHandle -eq [IntPtr]::Zero) { throw "Open button (IDOK) not found" }

        [void][GuiSmokeNative]::SendMessageText($edit, 0x000C, [IntPtr]::Zero, $ArchivePath)
        $readBack = New-Object System.Text.StringBuilder 1024
        [void][GuiSmokeNative]::SendMessageGetText($edit, 0x000D, [IntPtr]1024, $readBack)
        if ($readBack.ToString() -ne $ArchivePath) {
            throw "File edit reads '$($readBack.ToString())' instead of '$ArchivePath'; not committing"
        }

        [void][GuiSmokeNative]::SendMessage($okHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
        Start-Sleep -Milliseconds 1500
        if ([GuiSmokeNative]::IsWindow($dialogHandle)) { throw "File picker did not accept '$ArchivePath'" }
        Start-Sleep -Seconds 1
    }

    if ($AuditExplore) {
        $expected = if ($ArchivePath) { [IO.Path]::GetFullPath($ArchivePath) } else { [IO.Path]::GetFullPath($BrowsePath) }
        $audit = @()
        foreach ($view in @('data', 'maps', 'assets')) {
            Select-SidebarItem $window "Explore.$view"
            Start-Sleep -Seconds 2
            $source = Find-ById $window 'Explore.SourcePath'
            $value = $source.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($value -ne $expected) { throw "Explore $view source '$value' differs from '$expected'" }
            $inputs = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new(
                    [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'InputPathText'))
            $visibleInput = @($inputs | Where-Object { -not $_.Current.IsOffscreen })
            foreach ($input in $visibleInput) {
                $nativeValue = $input.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
                if ($nativeValue -ne $expected) { throw "Native $view source '$nativeValue' differs from '$expected'" }
            }
            $audit += @{ view = $view; source = $value; visibleNativeInputs = $visibleInput.Count }
        }
        $audit | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath ($OutPng + '.audit.json')
    }

    if ($AssetKind) { Select-SidebarItem $window (Get-AssetDestination $AssetKind) }

    if ($WaitForName) {
        [void](Find-ByName $window $WaitForName -TimeoutSec 60)
        Start-Sleep -Seconds 1
    }

    foreach ($name in ($Invoke ?? @())) {
        Invoke-Element (Find-ByName $window $name)
        Start-Sleep -Seconds 1
    }

    if ($SavePath) {
        if (-not $SaveAction) { throw '-SavePath requires the exact -SaveAction button name' }
        if (Test-Path -LiteralPath $SavePath) { throw 'Use a new smoke output path so no overwrite prompt can be accepted accidentally' }
        Invoke-Element (Find-ByName $window $SaveAction)
        $savedPath = Complete-SavePicker $window $SavePath
        Write-Host "GUI export saved $savedPath"
    }

    if ($Theme -or $Language) {
        Select-SidebarItem $window 'Navigation.Settings'
        Start-Sleep -Seconds 1
        foreach ($setting in @(@('Settings.Theme', $Theme), @('Settings.Language', $Language))) {
            if (-not $setting[1]) { continue }
            $combo = Find-ById $window $setting[0]
            $selected = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            $originalPreferences[$setting[0]] = $selected[0].Current.Name
            Select-ComboItem $window $setting[0] $setting[1]
            $selected = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ($selected[0].Current.Name -ne $setting[1]) { throw "Preference $($setting[0]) did not select $($setting[1])" }
        }
    }

    # Work a selection kicks off asynchronously (a background scan, a preview
    # build) finishes after the invoke returns; give it time before capturing.
    if ($SettleSec -gt 0) { Start-Sleep -Seconds $SettleSec }

    if ($HoverOver) {
        if ([GuiSmokeNative]::GetForegroundWindow() -ne $process.MainWindowHandle) {
            throw 'Hover capture requires the owned application in the foreground; no cursor input was sent'
        }
        $target = Find-ByName $window $HoverOver
        $rect = $target.Current.BoundingRectangle
        [void][GuiSmokeNative]::SetCursorPos([int]($rect.X + $rect.Width / 2), [int]($rect.Y + $rect.Height / 2))
        Start-Sleep -Milliseconds 800
    }

    # Expose only the owned window temporarily without activating it. UIA can
    # succeed behind another application, so screen pixels require a separate
    # ownership check; an ignored SetForegroundWindow result is insufficient.
    $captureHandle = $process.MainWindowHandle
    [uint32]$captureOwner = 0
    [void][GuiSmokeNative]::GetWindowThreadProcessId($captureHandle, [ref]$captureOwner)
    if ($captureOwner -ne $process.Id) { throw 'Capture window ownership changed' }
    $bitmap = $null
    $graphics = $null
    try {
        [void][GuiSmokeNative]::ShowWindow($captureHandle, 4) # SW_SHOWNOACTIVATE
        if (-not [GuiSmokeNative]::SetWindowPos($captureHandle, [IntPtr](-1), 0, 0, 0, 0, 0x53)) {
            throw 'Could not expose the owned capture window'
        }
        Start-Sleep -Milliseconds 500
        $bounds = $window.Current.BoundingRectangle
        if ($bounds.Width -lt 100 -or $bounds.Height -lt 100) { throw 'Owned capture bounds are invalid' }
        $points = @(
            [Drawing.Point]::new([int]$bounds.Left + 24, [int]$bounds.Top + 48),
            [Drawing.Point]::new([int]$bounds.Right - 24, [int]$bounds.Top + 48),
            [Drawing.Point]::new([int]$bounds.Left + 24, [int]$bounds.Bottom - 24),
            [Drawing.Point]::new([int]$bounds.Right - 24, [int]$bounds.Bottom - 24),
            [Drawing.Point]::new([int]($bounds.Left + $bounds.Width / 2), [int]($bounds.Top + $bounds.Height / 2))
        )
        foreach ($point in $points) {
            $hit = [GuiSmokeNative]::WindowFromPoint($point)
            # WebView2 may own a child HWND; its top-level ancestor must still
            # be this exact owned application window.
            $hitRoot = [GuiSmokeNative]::GetAncestor($hit, 2)
            [void][GuiSmokeNative]::GetWindowThreadProcessId($hitRoot, [ref]$captureOwner)
            if ($hitRoot -ne $captureHandle -or $captureOwner -ne $process.Id) {
                throw 'Another window obscures the owned capture bounds'
            }
        }
        $bitmap = [Drawing.Bitmap]::new([int]$bounds.Width - 16, [int]$bounds.Height - 8)
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        $graphics.CopyFromScreen([int]$bounds.Left + 8, [int]$bounds.Top, 0, 0, $bitmap.Size)
        $colors = [Collections.Generic.HashSet[int]]::new()
        for ($row = 0; $row -lt 8; $row++) {
            for ($column = 0; $column -lt 8; $column++) {
                [void]$colors.Add($bitmap.GetPixel([int](($bitmap.Width - 1) * $column / 7),
                    [int](($bitmap.Height - 1) * $row / 7)).ToArgb())
            }
        }
        if ($colors.Count -lt 2) { throw 'Capture contains no rendered content' }
        $bitmap.Save($OutPng, [Drawing.Imaging.ImageFormat]::Png)
        $managedPayloadPath = [IO.Path]::ChangeExtension($ExePath, '.dll')
        $managedPayloadHash = if (Test-Path -LiteralPath $managedPayloadPath -PathType Leaf) {
            (Get-FileHash -LiteralPath $managedPayloadPath -Algorithm SHA256).Hash.ToLowerInvariant()
        } else { $null }
        @{
            processId = $process.Id; windowHandle = $captureHandle.ToInt64(); ownedCapturePoints = $points.Count
            helperSha256 = $helperSourceHash
            binarySha256 = (Get-FileHash -LiteralPath $ExePath -Algorithm SHA256).Hash.ToLowerInvariant()
            managedPayloadSha256 = $managedPayloadHash
            screenshotSha256 = (Get-FileHash -LiteralPath $OutPng -Algorithm SHA256).Hash.ToLowerInvariant()
        } | ConvertTo-Json | Set-Content -LiteralPath ($OutPng + '.capture.json')
    }
    finally {
        if ($graphics) { $graphics.Dispose() }
        if ($bitmap) { $bitmap.Dispose() }
        [void][GuiSmokeNative]::SetWindowPos($captureHandle, [IntPtr](-2), 0, 0, 0, 0, 0x13)
    }
    $elements = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    @($elements | ForEach-Object {
        @{ name = $_.Current.Name; id = $_.Current.AutomationId; type = $_.Current.ControlType.ProgrammaticName;
           offscreen = $_.Current.IsOffscreen; enabled = $_.Current.IsEnabled }
    }) | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath ($OutPng + '.uia.json')
    Write-Host "Saved $OutPng"
}
finally {
    try {
        if (-not $process.HasExited -and $originalPreferences.Count -gt 0) {
            foreach ($id in $originalPreferences.Keys) { Select-ComboItem $window $id $originalPreferences[$id] }
            Start-Sleep -Milliseconds 500
        }
    }
    finally {
        if (-not $KeepOpen -and -not $process.HasExited) {
            [void]$process.CloseMainWindow()
            if (-not $process.WaitForExit(5000)) { Stop-Process -Id $process.Id -Force }
        }
    }
}
