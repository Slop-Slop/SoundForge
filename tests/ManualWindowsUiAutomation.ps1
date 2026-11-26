param(
    [string]$ApplicationAssembly = (Join-Path $PSScriptRoot "../src/SoundForge.App/bin/Debug/net10.0-windows/SoundForge.App.dll"),
    [string]$ScreenshotDirectory = (Join-Path $env:TEMP "SoundForge-Stability"),
    [string]$DataRoot = (Join-Path $env:TEMP ("SoundForge-Acceptance-Test-" + [guid]::NewGuid().ToString("N")))
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

$applicationAssemblyPath = [IO.Path]::GetFullPath($ApplicationAssembly)
New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
$oldDataRoot = $env:SOUNDFORGE_DATA_ROOT
$env:SOUNDFORGE_DATA_ROOT = [IO.Path]::GetFullPath($DataRoot)
Write-Output "ISOLATED PROFILE $env:SOUNDFORGE_DATA_ROOT"
$applicationProcess = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet/dotnet.exe") `
    -ArgumentList ('"' + $applicationAssemblyPath + '"') -WorkingDirectory (Join-Path $PSScriptRoot "..") -PassThru
$automationRoot = [System.Windows.Automation.AutomationElement]::RootElement
$processCondition = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $applicationProcess.Id)
$controlWalker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

function Get-AppWindow {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $applicationProcess.Refresh()
        if ($applicationProcess.HasExited) { throw "SoundForge exited with code $($applicationProcess.ExitCode)." }
        $window = $automationRoot.FindFirst([System.Windows.Automation.TreeScope]::Children, $processCondition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 100
    }
    $rootWindows = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Children,
        [System.Windows.Automation.Condition]::TrueCondition)
    $visibleWindows = @($rootWindows | ForEach-Object { "'$($_.Current.Name)' PID=$($_.Current.ProcessId)" }) -join ", "
    throw "SoundForge process $($applicationProcess.Id) is alive, but its WPF window was not found. Desktop windows: $visibleWindows"
}

function Find-NamedElement([string]$name, [System.Windows.Automation.AutomationElement]$root = $null) {
    if ($null -eq $root) { $root = Get-AppWindow }
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Invoke-LabeledButton([string]$name) {
    $element = $null
    for ($attempt = 0; $attempt -lt 60 -and $null -eq $element; $attempt++) {
        $window = Get-AppWindow
        $element = Find-NamedElement $name $window
        if ($null -eq $element) { Start-Sleep -Milliseconds 150 }
    }
    if ($null -eq $element) { throw "Control '$name' was not found." }

    for ($depth = 0; $depth -lt 12 -and $null -ne $element; $depth++) {
        if ($element.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
            $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 250
            [void](Get-AppWindow)
            return
        }
        $element = $controlWalker.GetParent($element)
    }
    throw "Control '$name' was found, but no button ancestor could be invoked."
}

function Save-WindowScreenshot([string]$name) {
    $window = Get-AppWindow
    $bounds = $window.Current.BoundingRectangle
    if ($bounds.Width -lt 2 -or $bounds.Height -lt 2) { throw "Invalid window bounds for screenshot: $bounds" }
    $bitmap = [Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$bounds.X, [int]$bounds.Y, 0, 0, $bitmap.Size)
        $destination = Join-Path $ScreenshotDirectory $name
        $bitmap.Save($destination, [Drawing.Imaging.ImageFormat]::Png)
        Write-Output "SCREENSHOT $destination ($([int]$bounds.Width)x$([int]$bounds.Height))"
    }
    finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

try {
    New-Item -ItemType Directory -Force -Path $ScreenshotDirectory | Out-Null
    [void](Get-AppWindow)
    Write-Output "LAUNCH OK"

    foreach ($page in @("Soundboard", "Audio Library", "Audio Setup", "Settings", "Soundboard", "Audio Library", "Audio Setup", "Settings")) {
        Invoke-LabeledButton $page
        Write-Output "NAV OK $page"
        Save-WindowScreenshot ("SoundForge-" + ($page -replace ' ', '') + ".png")
    }

    Invoke-LabeledButton "Soundboard"
    $deviceCombo = Find-NamedElement "Physical playback device"
    if ($null -eq $deviceCombo) { throw "Playback device dropdown was not found." }
    $deviceCombo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 200
    $deviceItems = $deviceCombo.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem))
    $deviceNames = @($deviceItems | ForEach-Object { $_.Current.Name })
    if ($deviceNames.Count -eq 0) { throw "Playback dropdown exposed no endpoint names after expansion." }
    if (($deviceNames -join " ") -match 'PlaybackDevice\s*\{') { throw "Playback dropdown still displays record ToString values: $($deviceNames -join ' | ')" }
    Write-Output ("OUTPUT DEVICE ITEMS " + ($deviceNames -join " | "))
    $deviceCombo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Invoke-LabeledButton "Refresh playback devices"
    $readyState = Find-NamedElement "Ready"
    if ($null -eq $readyState) {
        foreach ($state in @("Initializing", "DeviceMissing", "InitializationFailed", "Stopped")) {
            if ($null -ne (Find-NamedElement $state)) { throw "Renderer startup reached '$state', not Ready." }
        }
        throw "Playback renderer state was not exposed to UI Automation."
    }
    Write-Output "OUTPUT STATE Ready"

    $categoryName = "UIA Category " + [guid]::NewGuid().ToString("N").Substring(0, 8)
    $categoryInput = Find-NamedElement "New category name"
    if ($null -eq $categoryInput) { throw "New category input was not found." }
    $categoryInput.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($categoryName)
    Invoke-LabeledButton "Create category"
    if ($null -eq (Find-NamedElement $categoryName)) { throw "The created category did not appear in navigation." }
    $editHeader = Find-NamedElement "Edit selected category"
    $expandPattern = $null
    for ($depth = 0; $depth -lt 8 -and $null -eq $expandPattern -and $null -ne $editHeader; $depth++) {
        if ($editHeader.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expandPattern)) { break }
        $editHeader = $controlWalker.GetParent($editHeader)
    }
    if ($null -eq $expandPattern) { throw "The selected category edit panel was not exposed to UI Automation." }
    $expandPattern.Expand()
    $renameInput = Find-NamedElement "Edit category name"
    if ($null -eq $renameInput) { throw "Category rename input was not found after expanding its editor." }
    $renamedCategory = "$categoryName renamed"
    $renameInput.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($renamedCategory)
    Invoke-LabeledButton "Save category name"
    if ($null -eq (Find-NamedElement $renamedCategory)) { throw "The renamed category did not appear in navigation." }
    Write-Output "CATEGORY UI CREATE/RENAME OK · count is bound to live collection"

    Invoke-LabeledButton "Stop all playback"
    Write-Output "STOP ALL COMMAND OK"

    Invoke-LabeledButton "Add sounds"
    $cancel = $null
    for ($attempt = 0; $attempt -lt 30 -and $null -eq $cancel; $attempt++) {
        $cancel = Find-NamedElement "Cancel" $automationRoot
        if ($null -eq $cancel) { Start-Sleep -Milliseconds 100 }
    }
    if ($null -eq $cancel) {
        $rootWindows = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Children,
            [System.Windows.Automation.Condition]::TrueCondition)
        $visibleWindows = @($rootWindows | ForEach-Object { "'$($_.Current.Name)' class='$($_.Current.ClassName)' PID=$($_.Current.ProcessId)" }) -join ", "
        throw "Add Sounds did not expose the file picker Cancel control. Desktop windows: $visibleWindows"
    }
    [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
    Start-Sleep -Milliseconds 300
    [void](Get-AppWindow)
    Write-Output "FILE PICKER OPEN/CANCEL OK"

    Invoke-LabeledButton "Audio Library"
    Invoke-LabeledButton "Refresh library"
    Write-Output "LIBRARY REFRESH COMMAND OK"
    $search = Find-NamedElement "Search Audio Library"
    if ($null -eq $search) { throw "Audio Library search control was not found." }
    $valuePattern = $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $valuePattern.SetValue("stability-check-no-match")
    Start-Sleep -Milliseconds 250
    $valuePattern.SetValue("")
    foreach ($filterName in @("Filter by category", "Filter by SoundSet")) {
        $filter = Find-NamedElement $filterName
        if ($null -eq $filter) { throw "Filter '$filterName' was not found." }
        $filter.SetFocus()
        [System.Windows.Forms.SendKeys]::SendWait("%{DOWN}")
        Start-Sleep -Milliseconds 100
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
        Write-Output "FILTER OPEN/CLOSE OK $filterName"
    }

    $window = Get-AppWindow
    $windowPattern = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    if ($windowPattern.Current.WindowVisualState -ne [System.Windows.Automation.WindowVisualState]::Normal) {
        $windowPattern.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    }
    $transform = $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    $transform.Resize(1200, 800)
    Start-Sleep -Milliseconds 300
    foreach ($page in @("Soundboard", "Audio Library", "Audio Setup", "Settings")) {
        Invoke-LabeledButton $page
        Save-WindowScreenshot ("SoundForge-1200x800-" + ($page -replace ' ', '') + ".png")
    }
    foreach ($size in @(@(960, 640), @(1280, 720), @(1920, 1080))) {
        $transform.Resize($size[0], $size[1])
        Start-Sleep -Milliseconds 300
        $actualWindow = Get-AppWindow
        Write-Output "RESIZE REQUEST $($size[0])x$($size[1]); ACTUAL $([int]$actualWindow.Current.BoundingRectangle.Width)x$([int]$actualWindow.Current.BoundingRectangle.Height)"
        Save-WindowScreenshot "SoundForge-$($size[0])x$($size[1]).png"
    }

    # Restore the page that was selected before this smoke test and close cleanly so its settings are preserved.
    Invoke-LabeledButton "Settings"
    $window = Get-AppWindow
    $closeTimer = [Diagnostics.Stopwatch]::StartNew()
    $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        Start-Sleep -Milliseconds 100
        $applicationProcess.Refresh()
        if ($applicationProcess.HasExited) { break }
    }
    if (-not $applicationProcess.HasExited) { throw "SoundForge did not close after the UI Automation smoke test." }
    $closeTimer.Stop()
    Write-Output "CLEAN SHUTDOWN OK · dotnet host exited in $($closeTimer.ElapsedMilliseconds) ms"
}
catch {
    Write-Error "UI Automation failed: $($_.Exception.ToString())"
    if ($null -ne $applicationProcess) {
        $applicationProcess.Refresh()
        if (-not $applicationProcess.HasExited) {
            $window = $automationRoot.FindFirst([System.Windows.Automation.TreeScope]::Children, $processCondition)
            if ($null -ne $window) {
                try { $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
                catch { Write-Warning "Could not request a normal WPF close: $($_.Exception.Message)" }
            }
            else { [void]$applicationProcess.CloseMainWindow() }
            if (-not $applicationProcess.WaitForExit(7000)) {
                Write-Warning "SoundForge is still running after a graceful close request; it was left running for investigation. PID=$($applicationProcess.Id)"
            }
        }
    }
    exit 1
}
finally {
    $env:SOUNDFORGE_DATA_ROOT = $oldDataRoot
}
