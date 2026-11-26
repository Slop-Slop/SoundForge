# ==============================================================================
# SoundForge Phase 3D.1 Acceptance Test Harness
# Scope:
#   1. Category operations (create, rename, assign, filter, delete)
#   2. SoundSet operations (create, rename, assign, filter, remove, delete)
#   3. Sound rename (edit name, save, verify on Soundboard & Audio Library)
#   4. Tile volume slider (adjust, save, verify persistence)
#   5. Navigation & filter switching after operations
#
# Constraints:
#   - Isolated test profile via $env:SOUNDFORGE_DATA_ROOT (never touch LocalAppData)
#   - Pure native Windows UI Automation (no brittle keystroke emulation)
# ==============================================================================

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepositoryRoot = [System.IO.Path]::GetFullPath((Join-Path $ScriptDir ".."))
$AppDll = Join-Path $RepositoryRoot "src\SoundForge.App\bin\Debug\net10.0-windows\SoundForge.App.dll"

if (-not (Test-Path $AppDll)) {
    throw "SoundForge.App.dll not found at $AppDll. Please build the solution first."
}

# Isolated profile and screenshot paths
$TempRunId = [Guid]::NewGuid().ToString("N")
$IsolatedDataRoot = Join-Path $env:TEMP "SoundForge-Phase3D1-Acceptance-$TempRunId"
$FixtureDirectory = Join-Path $env:TEMP "SoundForge-Phase3D1-Fixtures-$TempRunId"
$ScreenshotDirectory = Join-Path $RepositoryRoot "screenshots"

[System.IO.Directory]::CreateDirectory($IsolatedDataRoot) | Out-Null
[System.IO.Directory]::CreateDirectory($FixtureDirectory) | Out-Null
[System.IO.Directory]::CreateDirectory($ScreenshotDirectory) | Out-Null

Write-Output "=== SOUNDFORGE PHASE 3D.1 ACCEPTANCE TEST ==="
Write-Output "REPOSITORY ROOT:      $RepositoryRoot"
Write-Output "ISOLATED PROFILE:     $IsolatedDataRoot"
Write-Output "FIXTURE DIRECTORY:    $FixtureDirectory"
Write-Output "SCREENSHOT DIRECTORY: $ScreenshotDirectory"

# ------------------------------------------------------------------------------
# 1. Helper: Generate 16-bit 48kHz Stereo PCM WAV Fixtures Directly
# ------------------------------------------------------------------------------
function New-PcmWavFile([string]$path, [double]$freq, [double]$durationSeconds) {
    $sampleRate = 48000
    $channels = 2
    $bitsPerSample = 16
    $totalFrames = [int]($sampleRate * $durationSeconds)
    $subChunk2Size = $totalFrames * $channels * ($bitsPerSample / 8)
    $chunkSize = 36 + $subChunk2Size

    $fs = [System.IO.FileStream]::new($path, [System.IO.FileMode]::Create)
    $bw = [System.IO.BinaryWriter]::new($fs)
    try {
        $bw.Write([System.Text.Encoding]::ASCII.GetBytes("RIFF"))
        $bw.Write([int]$chunkSize)
        $bw.Write([System.Text.Encoding]::ASCII.GetBytes("WAVE"))

        $bw.Write([System.Text.Encoding]::ASCII.GetBytes("fmt "))
        $bw.Write([int]16)
        $bw.Write([int16]1)
        $bw.Write([int16]$channels)
        $bw.Write([int]$sampleRate)
        $byteRate = $sampleRate * $channels * ($bitsPerSample / 8)
        $bw.Write([int]$byteRate)
        $blockAlign = [int16]($channels * ($bitsPerSample / 8))
        $bw.Write([int16]$blockAlign)
        $bw.Write([int16]$bitsPerSample)

        $bw.Write([System.Text.Encoding]::ASCII.GetBytes("data"))
        $bw.Write([int]$subChunk2Size)

        for ($i = 0; $i -lt $totalFrames; $i++) {
            $t = $i / $sampleRate
            $sample = [int16]([Math]::Sin(2 * [Math]::PI * $freq * $t) * 12000)
            $bw.Write([int16]$sample)
            $bw.Write([int16]$sample)
        }
    } finally {
        $bw.Dispose()
        $fs.Dispose()
    }
}

$alphaWav = Join-Path $FixtureDirectory "sfx-alpha.wav"
$betaWav = Join-Path $FixtureDirectory "sfx-beta.wav"
New-PcmWavFile $alphaWav 440.0 1.5
New-PcmWavFile $betaWav 880.0 1.5
Write-Output "Generated lightweight test audio fixtures: sfx-alpha.wav, sfx-beta.wav"

# ------------------------------------------------------------------------------
# 2. Setup UI Automation & Pattern Helpers
# ------------------------------------------------------------------------------
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win32 {
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);
}
"@

$oldDataRoot = $env:SOUNDFORGE_DATA_ROOT
$env:SOUNDFORGE_DATA_ROOT = [System.IO.Path]::GetFullPath($IsolatedDataRoot)
$automationRoot = [System.Windows.Automation.AutomationElement]::RootElement
$controlWalker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

$global:appProcess = $null

function Get-CurrentAppWindow {
    if ($null -eq $global:appProcess) { return $null }
    $global:appProcess.Refresh()
    if ($global:appProcess.HasExited) { return $null }

    $procCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$global:appProcess.Id)
    $wins = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Children, $procCond)
    foreach ($w in $wins) {
        if ($w.Current.Name -like "*SoundForge*") { return $w }
    }
    foreach ($w in $wins) {
        if ($w.Current.ClassName -eq "Window") { return $w }
    }
    return $null
}

function Wait-Element([string]$name, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $cond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $maxAttempts = $timeoutSeconds * 10
    for ($i = 0; $i -lt $maxAttempts; $i++) {
        $win = if ($null -ne $root) { $root } else { Get-CurrentAppWindow }
        if ($null -ne $win) {
            $elem = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($null -ne $elem) { return $elem }
            $all = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($all.Count -gt 0) { return $all[0] }
        }
        Start-Sleep -Milliseconds 100
    }
    return $null
}

function Invoke-ButtonByName([string]$name, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $maxAttempts = $timeoutSeconds * 10
    $nameCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $btnTypeCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $btnCond = [System.Windows.Automation.AndCondition]::new($nameCond, $btnTypeCond)

    for ($attempt = 0; $attempt -lt $maxAttempts; $attempt++) {
        $win = if ($null -ne $root) { $root } else { Get-CurrentAppWindow }
        if ($null -ne $win) {
            try { [void][Win32]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle) } catch { }

            # 1. Try direct Button search
            $button = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $btnCond)

            # 2. If not found directly, search all matching elements to materialize dynamic items
            if ($null -eq $button) {
                $allMatching = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
                if ($attempt -eq 0 -or $attempt % 20 -eq 0) {
                    Write-Output "[DEBUG] Direct button find for '$name' returned null. allMatching.Count = $($allMatching.Count)"
                    for ($m = 0; $m -lt $allMatching.Count; $m++) {
                        Write-Output "   -> allMatching[$m]: Name='$($allMatching[$m].Current.Name)', Type=$($allMatching[$m].Current.ControlType.ProgrammaticName)"
                    }
                }
                foreach ($item in $allMatching) {
                    if ($item.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
                        $button = $item
                        break
                    }
                }
                if ($null -eq $button) {
                    foreach ($item in $allMatching) {
                        $cur = $item
                        for ($depth = 0; $depth -lt 8 -and $null -ne $cur; $depth++) {
                            if ($cur.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
                                $button = $cur
                                break
                            }
                            $cur = $controlWalker.GetParent($cur)
                        }
                        if ($null -ne $button) { break }
                    }
                }
            }

            if ($null -ne $button) {
                try {
                    $invPattern = $null
                    if ($button.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$invPattern)) {
                        $invPattern.Invoke()
                        Start-Sleep -Milliseconds 300
                        return
                    } else {
                        if ($attempt -eq 0 -or $attempt % 20 -eq 0) {
                            Write-Output "[DEBUG] Button found (Name='$($button.Current.Name)', Type=$($button.Current.ControlType.ProgrammaticName)) but TryGetCurrentPattern returned false!"
                        }
                    }
                } catch {
                    if ($attempt -eq 0 -or $attempt % 20 -eq 0) {
                        Write-Output "[DEBUG] Button '$name' invoke threw: $($_.Exception.Message)"
                    }
                }
            } else {
                if ($attempt -eq 0 -or $attempt % 20 -eq 0) {
                    Write-Output "[DEBUG] Button '$name' could not be resolved from descendants."
                }
            }
        }
        Start-Sleep -Milliseconds 100
    }
    throw "Button '$name' could not be found or invoked after $timeoutSeconds seconds."
}

function Set-InputValue([string]$name, [string]$value, [System.Windows.Automation.AutomationElement]$root = $null) {
    $elem = Wait-Element $name $root 10
    if ($null -eq $elem) { throw "Input '$name' was not found." }
    $valPattern = $null
    if ($elem.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$valPattern)) {
        $valPattern.SetValue($value)
    } else {
        throw "ValuePattern not supported on input '$name'."
    }
    Start-Sleep -Milliseconds 150
}

function Expand-ExpanderByName([string]$headerName, [int]$timeoutSeconds = 5) {
    $expander = Wait-Element $headerName $null $timeoutSeconds
    if ($null -eq $expander) { throw "Expander '$headerName' not found." }
    $expPattern = $null
    for ($d = 0; $d -lt 8 -and $null -ne $expander; $d++) {
        if ($expander.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$expPattern)) { break }
        $expander = $controlWalker.GetParent($expander)
    }
    if ($null -eq $expPattern) { throw "ExpandCollapse pattern not found on '$headerName'." }
    if ($expPattern.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) {
        $expPattern.Expand()
        Start-Sleep -Milliseconds 250
    }
}

function Select-ComboBoxOption([string]$comboBoxName, [string]$optionName, [int]$timeoutSeconds = 10) {
    $combo = Wait-Element $comboBoxName $null $timeoutSeconds
    if ($null -eq $combo) { throw "ComboBox '$comboBoxName' was not found." }
    $expandPattern = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expandPattern.Expand()
    Start-Sleep -Milliseconds 300

    $itemCond = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $optionName),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    )
    $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $itemCond)
    if ($null -eq $item) {
        # Fallback to name search inside combo
        $nameCond = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $optionName)
        $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
    }
    if ($null -eq $item) {
        throw "Option '$optionName' not found inside ComboBox '$comboBoxName'."
    }

    $selPattern = $null
    for ($d = 0; $d -lt 6 -and $null -ne $item; $d++) {
        if ($item.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selPattern)) {
            $selPattern.Select()
            break
        }
        $item = $controlWalker.GetParent($item)
    }
    if ($null -eq $selPattern) {
        throw "SelectionItemPattern could not be invoked for option '$optionName'."
    }
    Start-Sleep -Milliseconds 200
    try { $expandPattern.Collapse() } catch { }
    Start-Sleep -Milliseconds 150
}

function Select-DataGridRow([string]$soundName, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $row = Wait-Element $soundName $root $timeoutSeconds
    if ($null -eq $row) { throw "DataGrid row '$soundName' not found." }
    $cur = $row
    $selPattern = $null
    for ($d = 0; $d -lt 8 -and $null -ne $cur; $d++) {
        if ($cur.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selPattern)) {
            $selPattern.Select()
            Start-Sleep -Milliseconds 200
            return
        }
        $cur = $controlWalker.GetParent($cur)
    }
    throw "SelectionItemPattern not found for DataGrid row '$soundName'."
}

function Set-CheckBoxState([string]$name, [bool]$desiredState, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $cb = Wait-Element $name $root $timeoutSeconds
    if ($null -eq $cb) { throw "CheckBox '$name' was not found." }
    $togglePattern = $null
    if ($cb.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$togglePattern)) {
        $target = if ($desiredState) { [System.Windows.Automation.ToggleState]::On } else { [System.Windows.Automation.ToggleState]::Off }
        if ($togglePattern.Current.ToggleState -ne $target) {
            $togglePattern.Toggle()
            Start-Sleep -Milliseconds 250
        }
    } else {
        throw "TogglePattern not supported on CheckBox '$name'."
    }
}

function Set-TileVolume([string]$tileDisplayName, [double]$volume, [System.Windows.Automation.AutomationElement]$root = $null) {
    $tileBtn = Wait-Element $tileDisplayName $root 10
    if ($null -eq $tileBtn) { throw "Tile '$tileDisplayName' not found." }

    $tileContainer = $tileBtn
    $sliderCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, "Tile volume slider")

    for ($d = 0; $d -lt 6 -and $null -ne $tileContainer; $d++) {
        $tileContainer = $controlWalker.GetParent($tileContainer)
        if ($null -ne $tileContainer) {
            $foundSlider = $tileContainer.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $sliderCond)
            if ($null -ne $foundSlider) { break }
        }
    }

    $slider = $tileContainer.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $sliderCond)
    if ($null -eq $slider) { throw "Tile volume slider not found for '$tileDisplayName'." }

    $rangePattern = $null
    if ($slider.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$rangePattern)) {
        $rangePattern.SetValue($volume)
    } else {
        throw "RangeValuePattern not supported on tile volume slider."
    }
    Start-Sleep -Milliseconds 150

    $saveBtnCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, "Save tile volume")
    $saveBtn = $tileContainer.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $saveBtnCond)
    if ($null -eq $saveBtn) { throw "Save tile volume button not found for '$tileDisplayName'." }
    $saveBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
}

function Confirm-ModalMessageBox([string]$buttonText = "Yes") {
    $btn = $null
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        $btn = Wait-Element $buttonText $automationRoot 1
        if ($null -ne $btn) { break }
        Start-Sleep -Milliseconds 100
    }
    if ($null -eq $btn) { throw "Modal dialog with '$buttonText' button was not found." }
    $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
}

function Save-Screenshot([string]$name, [System.Windows.Automation.AutomationElement]$win = $null) {
    try {
        $targetWin = if ($null -ne $win) { $win } else { Get-CurrentAppWindow }
        $bounds = if ($null -ne $targetWin) { $targetWin.Current.BoundingRectangle } else { [System.Windows.Forms.Screen]::PrimaryScreen.Bounds }
        if ($bounds.Width -lt 2 -or $bounds.Height -lt 2) {
            $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        }
        $bmp = [Drawing.Bitmap]::new([int]$bounds.Width, [int]$bounds.Height)
        $g = [Drawing.Graphics]::FromImage($bmp)
        try {
            $g.CopyFromScreen([int]$bounds.X, [int]$bounds.Y, 0, 0, $bmp.Size)
            $dest = Join-Path $ScreenshotDirectory $name
            $bmp.Save($dest, [Drawing.Imaging.ImageFormat]::Png)
            Write-Output "SCREENSHOT SAVED: $dest ($([int]$bounds.Width)x$([int]$bounds.Height))"
        } finally {
            $g.Dispose()
            $bmp.Dispose()
        }
    } catch {
        Write-Warning "Screenshot capture failed: $($_.Exception.Message)"
    }
}

function Handle-FileDialogInput([string]$filePath) {
    $cancelCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, "Cancel")
    $dialog = $null
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        $cancelBtn = $automationRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cancelCondition)
        if ($null -ne $cancelBtn) {
            $dialog = $cancelBtn
            while ($null -ne $dialog -and $dialog.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) {
                $dialog = $controlWalker.GetParent($dialog)
            }
            if ($null -ne $dialog) { break }
        }
        Start-Sleep -Milliseconds 100
    }
    if ($null -eq $dialog) { throw "OpenFileDialog did not appear." }

    try {
        [Win32]::SetForegroundWindow([IntPtr]$dialog.Current.NativeWindowHandle)
        $dialog.SetFocus()
    } catch { }
    Start-Sleep -Milliseconds 300

    $editCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    $editControl = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCond)
    if ($null -ne $editControl) {
        try {
            $editControl.SetFocus()
            Start-Sleep -Milliseconds 150
        } catch { }
    } else {
        [System.Windows.Forms.SendKeys]::SendWait("%n")
        Start-Sleep -Milliseconds 150
    }

    [System.Windows.Forms.SendKeys]::SendWait($filePath)
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
    Start-Sleep -Seconds 1
}

# ------------------------------------------------------------------------------
# 3. Main Test Execution
# ------------------------------------------------------------------------------
try {
    Write-Output "Starting SoundForge process with isolated profile..."
    $global:appProcess = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet\dotnet.exe") `
        -ArgumentList ('"' + $AppDll + '"') -WorkingDirectory $RepositoryRoot -PassThru

    $window = $null
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $window = Get-CurrentAppWindow
        if ($null -ne $window) { break }
        Start-Sleep -Milliseconds 150
    }
    if ($null -eq $window) { throw "SoundForge window was not found." }
    Write-Output "SoundForge launched: PID $($global:appProcess.Id), Window: '$($window.Current.Name)'"

    # Await Ready state
    $readyState = Wait-Element "Ready" $window 15
    if ($null -eq $readyState) { throw "Renderer did not report Ready state." }
    Write-Output "Audio engine state: Ready"

    # Step 1: Import 2 test sounds via OpenFileDialog
    Write-Output "`n[1/5] Importing 2 test sounds (sfx-alpha, sfx-beta)..."
    Invoke-ButtonByName "Add sounds" $window
    Handle-FileDialogInput $alphaWav
    if ($null -eq (Wait-Element "sfx-alpha" $window 10)) { throw "sfx-alpha tile did not appear." }
    Write-Output "  -> sfx-alpha imported successfully."

    Invoke-ButtonByName "Add sounds" $window
    Handle-FileDialogInput $betaWav
    if ($null -eq (Wait-Element "sfx-beta" $window 10)) { throw "sfx-beta tile did not appear." }
    Write-Output "  -> sfx-beta imported successfully."

    Save-Screenshot "Phase3D1-01-Sounds-Imported.png" $window

    # --------------------------------------------------------------------------
    # Step 2: Category Operations
    # --------------------------------------------------------------------------
    Write-Output "`n[2/5] Testing Category Operations..."
    # 2A. Create category
    Set-InputValue "New category name" "Action SFX" $window
    Invoke-ButtonByName "Create category" $window
    if ($null -eq (Wait-Element "Action SFX" $window 5)) { throw "Created category 'Action SFX' not found in sidebar." }
    Write-Output "  -> Category 'Action SFX' created."

    # 2B. Select category and rename
    Invoke-ButtonByName "Action SFX" $window
    Expand-ExpanderByName "Edit selected category"
    Set-InputValue "Edit category name" "Combat SFX" $window
    Invoke-ButtonByName "Save category name" $window
    if ($null -eq (Wait-Element "Combat SFX" $window 5)) { throw "Renamed category 'Combat SFX' not found in sidebar." }
    Write-Output "  -> Category renamed to 'Combat SFX'."

    # 2C. Assign sfx-alpha to Combat SFX in Audio Library
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 400
    Select-DataGridRow "sfx-alpha" $window
    Select-ComboBoxOption "Assign category" "Combat SFX"
    Invoke-ButtonByName "Apply category assignment" $window
    Start-Sleep -Milliseconds 300
    Write-Output "  -> 'sfx-alpha' assigned to 'Combat SFX'."

    # 2D. Verify Category filter on Soundboard
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 400
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 300
    Invoke-ButtonByName "Combat SFX" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "sfx-alpha" $window 5)) { throw "sfx-alpha not shown under Combat SFX filter." }
    if ($null -ne (Wait-Element "sfx-beta" $window 1)) { throw "sfx-beta should NOT be shown under Combat SFX filter." }
    Write-Output "  -> Combat SFX filter verified: only sfx-alpha visible."

    # 2E. Verify Uncategorized filter
    Invoke-ButtonByName "Uncategorized" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "sfx-beta" $window 5)) { throw "sfx-beta not shown under Uncategorized filter." }
    if ($null -ne (Wait-Element "sfx-alpha" $window 1)) { throw "sfx-alpha should NOT be shown under Uncategorized filter." }
    Write-Output "  -> Uncategorized filter verified: only sfx-beta visible."

    # 2F. Verify All Sounds filter
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "sfx-alpha" $window 5)) { throw "sfx-alpha not shown under All Sounds filter." }
    if ($null -eq (Wait-Element "sfx-beta" $window 5)) { throw "sfx-beta not shown under All Sounds filter." }
    Write-Output "  -> All Sounds filter verified: both sfx-alpha and sfx-beta visible."

    Save-Screenshot "Phase3D1-02-Category-Operations-Verified.png" $window

    # --------------------------------------------------------------------------
    # Step 3: SoundSet Operations
    # --------------------------------------------------------------------------
    Write-Output "`n[3/5] Testing SoundSet Operations..."
    # 3A. Create SoundSet
    Set-InputValue "New SoundSet name" "Main Stage" $window
    Invoke-ButtonByName "Create SoundSet" $window
    if ($null -eq (Wait-Element "Main Stage" $window 5)) { throw "Created SoundSet 'Main Stage' not found in sidebar." }
    Write-Output "  -> SoundSet 'Main Stage' created."

    # 3B. Select SoundSet and rename
    Invoke-ButtonByName "Main Stage" $window
    Expand-ExpanderByName "Edit selected SoundSet"
    Set-InputValue "Edit SoundSet name" "Festival Stage" $window
    Invoke-ButtonByName "Save SoundSet name" $window
    if ($null -eq (Wait-Element "Festival Stage" $window 5)) { throw "Renamed SoundSet 'Festival Stage' not found in sidebar." }
    Write-Output "  -> SoundSet renamed to 'Festival Stage'."

    # 3C. Add sfx-alpha to Festival Stage in Audio Library
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 400
    Select-DataGridRow "sfx-alpha" $window
    Set-CheckBoxState "Festival Stage" $true $window
    Start-Sleep -Milliseconds 300
    Write-Output "  -> 'sfx-alpha' added to SoundSet 'Festival Stage'."

    # 3D. Verify SoundSet filter on Soundboard
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 400
    Invoke-ButtonByName "Festival Stage" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "sfx-alpha" $window 5)) { throw "sfx-alpha not shown under Festival Stage filter." }
    if ($null -ne (Wait-Element "sfx-beta" $window 1)) { throw "sfx-beta should NOT be shown under Festival Stage filter." }
    Write-Output "  -> Festival Stage filter verified: only sfx-alpha visible."

    # 3E. Remove sound from SoundSet
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 400
    Select-DataGridRow "sfx-alpha" $window
    Set-CheckBoxState "Festival Stage" $false $window
    Start-Sleep -Milliseconds 300
    Write-Output "  -> 'sfx-alpha' removed from SoundSet 'Festival Stage'."

    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 400
    Invoke-ButtonByName "Festival Stage" $window
    Start-Sleep -Milliseconds 300
    if ($null -ne (Wait-Element "sfx-alpha" $window 1)) { throw "sfx-alpha still shown under Festival Stage after removal!" }
    Write-Output "  -> SoundSet removal verified: Festival Stage is empty."

    # 3F. Delete SoundSet
    Invoke-ButtonByName "Festival Stage" $window
    Expand-ExpanderByName "Edit selected SoundSet"
    Invoke-ButtonByName "Delete selected SoundSet" $window
    Confirm-ModalMessageBox "Yes"
    Start-Sleep -Milliseconds 300
    if ($null -ne (Wait-Element "Festival Stage" $window 1)) { throw "Festival Stage was not deleted from sidebar." }
    Write-Output "  -> SoundSet 'Festival Stage' deleted cleanly."

    # 3G. Delete Category
    Invoke-ButtonByName "Combat SFX" $window
    Expand-ExpanderByName "Edit selected category"
    Invoke-ButtonByName "Delete selected category" $window
    Confirm-ModalMessageBox "Yes"
    Start-Sleep -Milliseconds 300
    if ($null -ne (Wait-Element "Combat SFX" $window 1)) { throw "Combat SFX was not deleted from sidebar." }
    Write-Output "  -> Category 'Combat SFX' deleted cleanly."

    # Verify both sounds are now uncategorized
    Invoke-ButtonByName "Uncategorized" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "sfx-alpha" $window 5)) { throw "sfx-alpha should be uncategorized after category deletion." }
    if ($null -eq (Wait-Element "sfx-beta" $window 5)) { throw "sfx-beta should be uncategorized." }
    Write-Output "  -> Uncategorized verified: both sounds retained after category deletion."

    Save-Screenshot "Phase3D1-03-SoundSet-And-Category-Deleted.png" $window

    # --------------------------------------------------------------------------
    # Step 4: Sound Rename
    # --------------------------------------------------------------------------
    Write-Output "`n[4/5] Testing Sound Rename..."
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 400
    Select-DataGridRow "sfx-alpha" $window
    Set-InputValue "Edit sound name" "Laser Cannon" $window
    Invoke-ButtonByName "Save sound name" $window
    Start-Sleep -Milliseconds 300

    # Verify DataGrid reflects new name
    if ($null -eq (Wait-Element "Laser Cannon" $window 5)) { throw "DataGrid did not reflect renamed sound 'Laser Cannon'." }
    Write-Output "  -> Sound renamed to 'Laser Cannon' in Audio Library."

    # Verify Soundboard tile reflects new name
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 400
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "Laser Cannon" $window 5)) { throw "Soundboard tile did not reflect renamed sound 'Laser Cannon'." }
    Write-Output "  -> Soundboard tile 'Laser Cannon' verified."

    Save-Screenshot "Phase3D1-04-Sound-Renamed.png" $window

    # --------------------------------------------------------------------------
    # Step 5: Tile Volume Slider Adjustment & Persistence
    # --------------------------------------------------------------------------
    Write-Output "`n[5/5] Testing Tile Volume Slider & Persistence..."
    Set-TileVolume "Laser Cannon" 0.72 $window
    Write-Output "  -> Tile volume slider adjusted to 0.72 and saved on Soundboard."

    # Check Audio Library volume
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 400
    Select-DataGridRow "Laser Cannon" $window
    Start-Sleep -Milliseconds 200
    if ($null -eq (Wait-Element "72%" $window 5)) { throw "Volume percentage 72% not displayed in Audio Library." }
    Write-Output "  -> Volume 72% verified in Audio Library view."

    # Verify SQLite database persisted volume
    $dbPath = Join-Path $IsolatedDataRoot "soundforge.db"
    if (Test-Path $dbPath) {
        Add-Type -Path (Join-Path $RepositoryRoot "src\SoundForge.App\bin\Debug\net10.0-windows\Microsoft.Data.Sqlite.dll")
        $conn = [Microsoft.Data.Sqlite.SqliteConnection]::new("Data Source=$dbPath")
        $conn.Open()
        try {
            $cmd = $conn.CreateCommand()
            $cmd.CommandText = "SELECT Volume FROM Sounds WHERE DisplayName = 'Laser Cannon';"
            $volResult = $cmd.ExecuteScalar()
            $volDouble = [Convert]::ToDouble($volResult)
            if ([Math]::Abs($volDouble - 0.72) -gt 0.02) {
                throw "Database persisted volume was $volDouble, expected ~0.72."
            }
            Write-Output "  -> Database record verified: Volume = $volDouble."
        } finally {
            $conn.Close()
        }
    }

    Save-Screenshot "Phase3D1-05-Volume-Slider-Saved.png" $window

    # --------------------------------------------------------------------------
    # Step 6: Navigation & Clean Exit
    # --------------------------------------------------------------------------
    Write-Output "`nVerifying navigation cycles..."
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Audio Setup" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Settings" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 200
    Save-Screenshot "Phase3D1-06-Navigation-Verified.png" $window
    Write-Output "  -> Navigation transitions verified."

    # Clean shutdown
    Write-Output "Closing SoundForge cleanly..."
    $winPattern = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $winPattern.Close()
    $global:appProcess.WaitForExit(7000)
    if (-not $global:appProcess.HasExited) { throw "SoundForge did not exit cleanly within 7 seconds." }
    Write-Output "Clean exit verified."

    Write-Output "`n=== PHASE 3D.1 ACCEPTANCE PASSED: ALL 5 UI OPERATIONS VERIFIED ==="
}
catch {
    $err = $_.Exception.ToString()
    Write-Warning "PHASE 3D.1 ERROR: $err"
    try {
        $failWin = Get-CurrentAppWindow
        Save-Screenshot "Phase3D1-FAILURE-STATE.png" $failWin
    } catch {
        Write-Warning "Failed taking failure screenshot: $($_.Exception.Message)"
    }
    if ($null -ne $global:appProcess -and -not $global:appProcess.HasExited) {
        try { $global:appProcess.Kill() } catch { }
    }
    throw "Phase 3D.1 acceptance failed: $err"
}
finally {
    $env:SOUNDFORGE_DATA_ROOT = $oldDataRoot
    try {
        if (Test-Path $FixtureDirectory) { Remove-Item -Path $FixtureDirectory -Recurse -Force -ErrorAction SilentlyContinue }
    } catch { }
}
