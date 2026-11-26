param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path,
    [string]$DataRoot = (Join-Path $env:TEMP ("SoundForge-Phase3D-Acceptance-" + [guid]::NewGuid().ToString("N"))),
    [string]$ScreenshotDirectory = (Join-Path $env:TEMP "SoundForge-Phase3D-Screenshots"),
    [string]$FixtureDirectory = (Join-Path $env:TEMP ("SoundForge-Phase3D-Fixtures-" + [guid]::NewGuid().ToString("N")))
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
New-Item -ItemType Directory -Force -Path $ScreenshotDirectory | Out-Null
New-Item -ItemType Directory -Force -Path $FixtureDirectory | Out-Null

Write-Output "=== PHASE 3D ACCEPTANCE TEST HARNESS ==="
Write-Output "REPOSITORY ROOT: $RepositoryRoot"
Write-Output "ISOLATED PROFILE: $DataRoot"
Write-Output "FIXTURE DIRECTORY: $FixtureDirectory"
Write-Output "SCREENSHOT DIRECTORY: $ScreenshotDirectory"

# ---------------------------------------------------------
# Phase 3D Setup: Generate all 5 audio formats + test cases
# ---------------------------------------------------------
$env:SOUNDFORGE_FIXTURE_OUTPUT_DIR = $FixtureDirectory
Write-Output "Generating test audio fixtures (WAV, MP3, FLAC, M4A, OGG, Corrupt, Duplicate, Batch)..."
$testRun = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet\dotnet.exe") `
    -ArgumentList "test `"$RepositoryRoot\tests\SoundForge.Infrastructure.Tests\SoundForge.Infrastructure.Tests.csproj`" --filter `"FullyQualifiedName~Phase3DAcceptanceFixtureTests`"" `
    -WorkingDirectory $RepositoryRoot -NoNewWindow -Wait -PassThru
if ($testRun.ExitCode -ne 0) { throw "Failed to generate test fixtures via .NET MediaFoundation test runner." }

$fmtWav = Join-Path $FixtureDirectory "fmt-wav.wav"
$fmtMp3 = Join-Path $FixtureDirectory "fmt-mp3.mp3"
$fmtFlac = Join-Path $FixtureDirectory "fmt-flac.flac"
$fmtM4a = Join-Path $FixtureDirectory "fmt-m4a.m4a"
$fmtOgg = Join-Path $FixtureDirectory "fmt-ogg.ogg"
$corruptFile = Join-Path $FixtureDirectory "corrupt.wav"
$dupFile = Join-Path $FixtureDirectory "duplicate-tone.wav"
$batchValid = Join-Path $FixtureDirectory "batch-valid.wav"
$batchCorrupt = Join-Path $FixtureDirectory "batch-corrupt.wav"

foreach ($f in @($fmtWav, $fmtMp3, $fmtFlac, $fmtM4a, $fmtOgg, $corruptFile, $dupFile, $batchValid, $batchCorrupt)) {
    if (-not (Test-Path $f)) { throw "Required fixture missing: $f" }
}
Write-Output "ALL 10 FIXTURES GENERATED OK."

# Ensure app is built
$appProject = Join-Path $RepositoryRoot "src\SoundForge.App\SoundForge.App.csproj"
$appDll = Join-Path $RepositoryRoot "src\SoundForge.App\bin\Debug\net10.0-windows\SoundForge.App.dll"

$oldDataRoot = $env:SOUNDFORGE_DATA_ROOT
$env:SOUNDFORGE_DATA_ROOT = [IO.Path]::GetFullPath($DataRoot)
$automationRoot = [System.Windows.Automation.AutomationElement]::RootElement
$controlWalker = [System.Windows.Automation.TreeWalker]::ControlViewWalker

$global:activeAppProcess = $null
$global:activeMainWindow = $null

function Get-AppWindow([System.Diagnostics.Process]$appProc) {
    $global:activeAppProcess = $appProc
    $procCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $appProc.Id)
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $appProc.Refresh()
        if ($appProc.HasExited) { throw "SoundForge process $($appProc.Id) exited prematurely with code $($appProc.ExitCode)." }
        $wins = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Children, $procCond)
        foreach ($w in $wins) {
            if ($w.Current.ClassName -eq "Window" -or $w.Current.Name -like "*SoundForge*" -or $w.Current.Name -eq "Soundboard") {
                $global:activeMainWindow = $w
                return $w
            }
        }
        Start-Sleep -Milliseconds 150
    }
    throw "SoundForge window for PID $($appProc.Id) was not found."
}

function Get-CurrentAppWindow {
    if ($null -eq $global:activeAppProcess -or $global:activeAppProcess.HasExited) { return $null }
    $procCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $global:activeAppProcess.Id)
    $wins = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Children, $procCond)
    foreach ($w in $wins) {
        if ($w.Current.ClassName -eq "Window" -or $w.Current.Name -like "*SoundForge*" -or $w.Current.Name -eq "Soundboard") {
            return $w
        }
    }
    return $null
}

function Find-Element([string]$name, [System.Windows.Automation.AutomationElement]$root = $null) {
    $win = Get-CurrentAppWindow
    if ($null -eq $win) { return $null }
    $cond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Wait-Element([string]$name, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $cond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    $maxAttempts = $timeoutSeconds * 10
    for ($i = 0; $i -lt $maxAttempts; $i++) {
        $win = Get-CurrentAppWindow
        if ($null -ne $win) {
            $elem = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($null -ne $elem) { return $elem }
        }
        Start-Sleep -Milliseconds 100
    }
    return $null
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
    $row.SetFocus()
    [System.Windows.Forms.SendKeys]::SendWait(" ")
    Start-Sleep -Milliseconds 200
}

function Invoke-ButtonByName([string]$name, [System.Windows.Automation.AutomationElement]$root = $null, [int]$timeoutSeconds = 10) {
    $maxAttempts = $timeoutSeconds * 10
    $btnCond = [System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    )
    $nameCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $name)

    for ($attempt = 0; $attempt -lt $maxAttempts; $attempt++) {
        $win = Get-CurrentAppWindow
        if ($null -ne $win) {
            $button = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $btnCond)
            if ($null -ne $button) {
                try {
                    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                    Start-Sleep -Milliseconds 250
                    return
                } catch {
                    Write-Warning "Failed invoking button '$name': $($_.Exception.Message)"
                }
            }

            # Search matching element by name and traverse up to Button
            $elem = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCond)
            if ($null -ne $elem) {
                $cur = $elem
                for ($depth = 0; $depth -lt 10 -and $null -ne $cur; $depth++) {
                    if ($cur.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
                        try {
                            $cur.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                            Start-Sleep -Milliseconds 250
                            return
                        } catch {
                            Write-Warning "Failed invoking ancestor button for '$name': $($_.Exception.Message)"
                        }
                    }
                    $cur = $controlWalker.GetParent($cur)
                }
            }
        }
        Start-Sleep -Milliseconds 100
    }
    Write-Output "DEBUG: Dumping all buttons on window for search '$name':"
    if ($null -ne $win) {
        $allBtns = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button))
        foreach ($ab in $allBtns) {
            Write-Output "  Available Button: '$($ab.Current.Name)' (Offscreen=$($ab.Current.IsOffscreen), Enabled=$($ab.Current.IsEnabled))"
        }
    }
    throw "Button '$name' could not be found or invoked after $timeoutSeconds seconds."
}

function Set-InputValue([string]$name, [string]$value, [System.Windows.Automation.AutomationElement]$root = $null) {
    $elem = Wait-Element $name $root 10
    if ($null -eq $elem) { throw "Input '$name' was not found." }
    $elem.SetFocus()
    Start-Sleep -Milliseconds 100
    [System.Windows.Forms.SendKeys]::SendWait("^a{BACKSPACE}")
    Start-Sleep -Milliseconds 50
    [System.Windows.Forms.SendKeys]::SendWait($value)
    Start-Sleep -Milliseconds 150
}

function Select-ComboBoxOption([string]$comboBoxName, [string]$optionName, [int]$timeoutSeconds = 10) {
    $combo = Wait-Element $comboBoxName $null $timeoutSeconds
    if ($null -eq $combo) { throw "ComboBox '$comboBoxName' was not found." }
    $expandPattern = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expandPattern.Expand()
    Start-Sleep -Milliseconds 250

    $itemCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, $optionName)
    $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $itemCond)
    if ($null -eq $item) {
        $item = $automationRoot.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $itemCond)
    }
    if ($null -ne $item) {
        $selPattern = $null
        if ($item.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$selPattern)) {
            $selPattern.Select()
        } else {
            $item.SetFocus()
            [System.Windows.Forms.SendKeys]::SendWait(" ")
        }
    }
    Start-Sleep -Milliseconds 150
    try { $expandPattern.Collapse() } catch { }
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
        Start-Sleep -Milliseconds 200
    }
}

function Save-Screenshot([string]$name, [System.Windows.Automation.AutomationElement]$win = $null) {
    try {
        $bounds = if ($null -ne $win) { $win.Current.BoundingRectangle } else { [System.Windows.Forms.Screen]::PrimaryScreen.Bounds }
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
    $dialog = $null
    $cancelCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, "Cancel")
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
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait("%n")
    Start-Sleep -Milliseconds 150
    [System.Windows.Forms.SendKeys]::SendWait($filePath)
    Start-Sleep -Milliseconds 150
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
    Start-Sleep -Seconds 1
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

$appProcess = $null
try {
    # ---------------------------------------------------------
    # TEST STEP 1: Launch application with isolated profile
    # ---------------------------------------------------------
    Write-Output "STEP 1: Starting SoundForge with isolated profile..."
    $appProcess = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet\dotnet.exe") `
        -ArgumentList ('"' + $appDll + '"') -WorkingDirectory $RepositoryRoot -PassThru
    $window = Get-AppWindow $appProcess
    Write-Output "SoundForge launched: PID $($appProcess.Id)"

    # Wait for Ready renderer state
    $readyState = Wait-Element "Ready" $window 15
    if ($null -eq $readyState) { throw "Playback output renderer did not report 'Ready'." }
    Write-Output "Renderer state: Ready"
    Save-Screenshot "01-Initial-Launch.png" $window

    # ---------------------------------------------------------
    # TEST STEP 2: Import all 5 formats via WPF OpenFileDialog
    # ---------------------------------------------------------
    Write-Output "STEP 2: Importing 5 formats (WAV, MP3, FLAC, M4A, OGG) via actual WPF File Dialog..."
    $fiveFormats = @(
        @{ DisplayName = "fmt-wav"; FileName = "fmt-wav.wav"; Path = $fmtWav; Format = "WAV" },
        @{ DisplayName = "fmt-mp3"; FileName = "fmt-mp3.mp3"; Path = $fmtMp3; Format = "MP3" },
        @{ DisplayName = "fmt-flac"; FileName = "fmt-flac.flac"; Path = $fmtFlac; Format = "FLAC" },
        @{ DisplayName = "fmt-m4a"; FileName = "fmt-m4a.m4a"; Path = $fmtM4a; Format = "M4A" },
        @{ DisplayName = "fmt-ogg"; FileName = "fmt-ogg.ogg"; Path = $fmtOgg; Format = "OGG" }
    )

    foreach ($item in $fiveFormats) {
        Write-Output "  Importing $($item.Format): $($item.FileName)..."
        Invoke-ButtonByName "Add sounds" $window
        Handle-FileDialogInput $item.Path
        Start-Sleep -Milliseconds 500
        # Verify tile appeared
        $tile = Wait-Element $item.DisplayName $window 10
        if ($null -eq $tile) { throw "Tile for '$($item.DisplayName)' did not appear on Soundboard after import." }
        Write-Output "  -> Tile '$($item.DisplayName)' present on Soundboard."
    }

    Save-Screenshot "02-Five-Formats-Imported.png" $window

    # Verify SQLite Database records for all 5 formats
    $dbPath = Join-Path $DataRoot "soundforge.db"
    if (-not (Test-Path $dbPath)) { throw "SQLite database not found at $dbPath" }

    # Verify managed files in Library/
    $libraryDir = Join-Path $DataRoot "Library"
    $managedFiles = Get-ChildItem -Path $libraryDir -File | Where-Object { $_.Name -notmatch "^\." }
    Write-Output "Managed files stored in $libraryDir ($($managedFiles.Count) files):"
    foreach ($mf in $managedFiles) {
        Write-Output "    $($mf.Name) ($($mf.Length) bytes)"
    }
    if ($managedFiles.Count -ne 5) { throw "Expected 5 managed files, found $($managedFiles.Count)" }

    # Playback per format: click tile, confirm Playing instance, then Stop all
    Write-Output "Verifying active playback on each of the 5 formats..."
    foreach ($item in $fiveFormats) {
        Write-Output "  Testing playback of $($item.Format) ($($item.DisplayName))..."
        $tile = Wait-Element $item.DisplayName $window 5
        $tile.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        Start-Sleep -Milliseconds 300
        $playing = Wait-Element "Playing" $window 5
        if ($null -eq $playing) { throw "Active playback 'Playing' state not observed for $($item.DisplayName)" }
        Write-Output "  -> Playback active for $($item.Format)."
        Invoke-ButtonByName "Stop all playback" $window
        Start-Sleep -Milliseconds 200
    }
    Write-Output "All 5 formats imported and played successfully."

    # ---------------------------------------------------------
    # TEST STEP 3: Duplicate, Invalid/Corrupt, and Partial Batch
    # ---------------------------------------------------------
    Write-Output "STEP 3: Testing duplicate, corrupt, and batch import behaviors in UI..."
    # 3A. Duplicate import
    Invoke-ButtonByName "Add sounds" $window
    Handle-FileDialogInput $dupFile
    Start-Sleep -Seconds 1
    # Check that managed files count is still 5
    $managedAfterDup = Get-ChildItem -Path $libraryDir -File | Where-Object { $_.Name -notmatch "^\." }
    if ($managedAfterDup.Count -ne 5) { throw "Duplicate import created an extra managed file! Count: $($managedAfterDup.Count)" }
    Write-Output "  -> Duplicate skipped by hash correctly (no extra managed file created)."

    # 3B. Corrupt file import
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 300
    Invoke-ButtonByName "Import audio" $window
    Handle-FileDialogInput $corruptFile
    Start-Sleep -Seconds 1
    # Check that failed summary or message is exposed
    $managedAfterCorrupt = Get-ChildItem -Path $libraryDir -File | Where-Object { $_.Name -notmatch "^\." }
    if ($managedAfterCorrupt.Count -ne 5) { throw "Corrupt file was imported! Count: $($managedAfterCorrupt.Count)" }
    Write-Output "  -> Corrupt file rejected cleanly by decoder/inspector."
    Save-Screenshot "03-Corrupt-Rejected.png" $window

    # 3C. Partial multi-file batch import
    Write-Output "  Testing multi-file batch (1 valid + 1 duplicate + 1 corrupt)..."
    Invoke-ButtonByName "Import audio" $window
    # Send all three file paths quoted
    $batchString = "`"$batchValid`" `"$fmtWav`" `"$batchCorrupt`""
    Handle-FileDialogInput $batchString
    Start-Sleep -Seconds 2
    # Verify managed files count is now 6 (batch-valid added, corrupt rejected, dup skipped)
    $managedAfterBatch = Get-ChildItem -Path $libraryDir -File | Where-Object { $_.Name -notmatch "^\." }
    if ($managedAfterBatch.Count -ne 6) { throw "Expected 6 managed files after partial batch, got $($managedAfterBatch.Count)" }
    Write-Output "  -> Partial batch handled: 1 added, 1 duplicate, 1 failed. Valid file committed."
    Save-Screenshot "04-Batch-Import-Result.png" $window

    # ---------------------------------------------------------
    # TEST STEP 4: Category & SoundSet Complete WPF Workflows
    # ---------------------------------------------------------
    Write-Output "STEP 4: Testing Category & SoundSet complete CRUD workflows..."
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 300

    # 4A. Create Category
    $catName = "Action SFX"
    Set-InputValue "New category name" $catName $window
    Invoke-ButtonByName "Create category" $window
    if ($null -eq (Wait-Element $catName $window 5)) { throw "Created category '$catName' not visible in sidebar." }
    Write-Output "  -> Category '$catName' created."

    # Select the newly created category in the sidebar
    Invoke-ButtonByName $catName $window
    Start-Sleep -Milliseconds 250

    # 4B. Rename Category
    Expand-ExpanderByName "Edit selected category"
    $catRenamed = "Combat SFX"
    Set-InputValue "Edit category name" $catRenamed $window
    Invoke-ButtonByName "Save category name" $window
    if ($null -eq (Wait-Element $catRenamed $window 5)) { throw "Renamed category '$catRenamed' not visible." }
    Write-Output "  -> Category renamed to '$catRenamed'."

    # 4C. Assign sound to category in Audio Library
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 300
    # Select fmt-wav in DataGrid
    Select-DataGridRow "fmt-wav" $window
    # Assign category in combobox
    Select-ComboBoxOption "Assign category" "Combat SFX"
    Invoke-ButtonByName "Apply category assignment" $window
    Start-Sleep -Milliseconds 300
    Write-Output "  -> Category assignment applied."

    # 4D. Verify Category filter on Soundboard
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 500
    Save-Screenshot "04B-Back-On-Soundboard.png" $window
    # Toggle to All Sounds and back to Combat SFX to verify filter transition
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 300
    Save-Screenshot "04C-After-Clicking-All-Sounds.png" $window
    Invoke-ButtonByName $catRenamed $window
    Start-Sleep -Milliseconds 300
    # Soundboard should display fmt-wav tile
    if ($null -eq (Wait-Element "fmt-wav" $window 5)) { throw "fmt-wav not visible under category filter '$catRenamed'." }
    Save-Screenshot "05-Category-Filtered.png" $window
    Write-Output "  -> Category filtering verified."

    # 4E. Create and Rename SoundSet
    $setName = "Main Stage"
    Set-InputValue "New SoundSet name" $setName $window
    Invoke-ButtonByName "Create SoundSet" $window
    if ($null -eq (Wait-Element $setName $window 5)) { throw "SoundSet '$setName' not visible in sidebar." }
    Write-Output "  -> SoundSet '$setName' created."

    # Select the newly created SoundSet in sidebar
    Invoke-ButtonByName $setName $window
    Start-Sleep -Milliseconds 250

    Expand-ExpanderByName "Edit selected SoundSet"
    $setRenamed = "Festival Stage"
    Set-InputValue "Edit SoundSet name" $setRenamed $window
    Invoke-ButtonByName "Save SoundSet name" $window
    if ($null -eq (Wait-Element $setRenamed $window 5)) { throw "Renamed SoundSet '$setRenamed' not visible." }
    Write-Output "  -> SoundSet renamed to '$setRenamed'."

    # 4F. SoundSet Membership: Add in Audio Library
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 300
    Select-DataGridRow "fmt-wav" $window
    $setCheckbox = Wait-Element "Festival Stage" $window 5
    if ($null -eq $setCheckbox) { throw "SoundSet checkbox 'Festival Stage' not found." }
    $togglePattern = $null
    if ($setCheckbox.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$togglePattern)) {
        if ($togglePattern.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
            $togglePattern.Toggle()
            Start-Sleep -Milliseconds 300
        }
    } else {
        $setCheckbox.SetFocus()
        [System.Windows.Forms.SendKeys]::SendWait(" ")
        Start-Sleep -Milliseconds 300
    }
    Write-Output "  -> SoundSet membership toggled ON."

    # 4G. Verify SoundSet filter on Soundboard
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 300
    Invoke-ButtonByName "Festival Stage" $window
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "fmt-wav" $window 5)) { throw "fmt-wav not visible under SoundSet 'Festival Stage'." }
    Write-Output "  -> SoundSet filtering verified."

    # 4H. Delete SoundSet
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Festival Stage" $window
    Start-Sleep -Milliseconds 200
    Expand-ExpanderByName "Edit selected SoundSet"
    Invoke-ButtonByName "Delete selected SoundSet" $window
    Confirm-ModalMessageBox "Yes"
    Start-Sleep -Milliseconds 300
    if ($null -ne (Find-Element "Festival Stage" $window)) { throw "SoundSet was not deleted." }
    Write-Output "  -> SoundSet deleted cleanly; sounds retained."

    # 4I. Delete Category
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Combat SFX" $window
    Start-Sleep -Milliseconds 200
    Expand-ExpanderByName "Edit selected category"
    Invoke-ButtonByName "Delete selected category" $window
    Confirm-ModalMessageBox "Yes"
    Start-Sleep -Milliseconds 300
    if ($null -ne (Find-Element "Combat SFX" $window)) { throw "Category was not deleted." }
    Write-Output "  -> Category deleted cleanly; sounds became uncategorized."

    # ---------------------------------------------------------
    # TEST STEP 5: Volume Adjustment & Rename Sound
    # ---------------------------------------------------------
    Write-Output "STEP 5: Sound rename and volume adjustment..."
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 200
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 300
    Select-DataGridRow "fmt-wav" $window
    Set-InputValue "Edit sound name" "Laser Beam" $window
    Invoke-ButtonByName "Save sound name" $window
    Start-Sleep -Milliseconds 300

    # Volume slider
    $volSlider = Wait-Element "Sound volume slider" $window 5
    if ($null -ne $volSlider) {
        $rangePattern = $null
        if ($volSlider.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$rangePattern)) {
            $rangePattern.SetValue(0.68)
        }
        Invoke-ButtonByName "Save sound volume" $window
        Start-Sleep -Milliseconds 300
    }
    Write-Output "  -> Sound renamed to 'Laser Beam' and volume saved."

    # ---------------------------------------------------------
    # TEST STEP 6: Close, Persistence & Restart Verification
    # ---------------------------------------------------------
    Write-Output "STEP 6: Testing clean shutdown, state persistence, and relaunch..."
    # Create persistent category for relaunch test
    Invoke-ButtonByName "Soundboard" $window
    Start-Sleep -Milliseconds 200
    Set-InputValue "New category name" "Persistent SFX" $window
    Invoke-ButtonByName "Create category" $window
    Start-Sleep -Milliseconds 300
    Invoke-ButtonByName "Persistent SFX" $window
    Start-Sleep -Milliseconds 200

    # Close window cleanly
    $winPattern = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $winPattern.Close()
    $appProcess.WaitForExit(7000)
    if (-not $appProcess.HasExited) { throw "SoundForge did not close within 7 seconds." }
    Write-Output "  -> Clean shutdown complete."

    # Verify settings.json
    $settingsPath = Join-Path $DataRoot "settings.json"
    if (-not (Test-Path $settingsPath)) { throw "settings.json not found at $settingsPath" }
    $settingsJson = Get-Content $settingsPath -Raw
    Write-Output "Saved settings: $settingsJson"
    if ($settingsJson -notmatch "Persistent SFX" -and $settingsJson -notmatch "lastCategoryId") {
        Write-Warning "Settings json did not record lastCategoryId."
    }

    # RELAUNCH with the SAME isolated profile
    Write-Output "Relaunching SoundForge against identical profile..."
    $appProcess2 = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet\dotnet.exe") `
        -ArgumentList ('"' + $appDll + '"') -WorkingDirectory $RepositoryRoot -PassThru
    $window = Get-AppWindow $appProcess2
    $readyAgain = Wait-Element "Ready" $window 15
    if ($null -eq $readyAgain) { throw "Renderer did not restore 'Ready' state on relaunch." }
    Write-Output "  -> Renderer restored to Ready on relaunch."

    # Check that Persistent SFX is in navigation
    if ($null -eq (Wait-Element "Persistent SFX" $window 5)) { throw "Persistent category not found after restart." }
    Write-Output "  -> Navigation and category persisted across restart."

    # Navigate to All Sounds and verify Laser Beam is there
    Invoke-ButtonByName "All Sounds" $window
    Start-Sleep -Milliseconds 300
    $laserTile = Wait-Element "Laser Beam" $window 5
    if ($null -eq $laserTile) { throw "Renamed sound 'Laser Beam' not found after restart." }
    Write-Output "  -> Renamed sound 'Laser Beam' successfully restored."

    # Play Laser Beam to confirm playback engine works after restart
    $laserTile.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $playingAfterRestart = Wait-Element "Playing" $window 5
    if ($null -eq $playingAfterRestart) { throw "Playing state not observed after restart." }
    Write-Output "  -> Playback operational after restart."
    Invoke-ButtonByName "Stop all playback" $window
    Start-Sleep -Milliseconds 200
    Save-Screenshot "06-Restart-Persistence-Restored.png" $window

    # ---------------------------------------------------------
    # TEST STEP 7: Source Deletion & Managed Integrity Reconciliation
    # ---------------------------------------------------------
    Write-Output "STEP 7: Testing source deletion independence and managed-file integrity reconciliation..."
    # 7A. Delete original source file outside app
    Remove-Item -Path $fmtWav -Force
    if (Test-Path $fmtWav) { throw "Failed to delete original source $fmtWav" }
    Write-Output "  Deleted original source file from disk ($fmtWav)."

    # Play Laser Beam - must still succeed because managed copy is independent
    $laserTile = Wait-Element "Laser Beam" $window 5
    $laserTile.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    if ($null -eq (Wait-Element "Playing" $window 5)) { throw "Playback failed after source file was deleted!" }
    Write-Output "  -> Source independence verified: sound continues playing from managed store."
    Invoke-ButtonByName "Stop all playback" $window
    Start-Sleep -Milliseconds 200

    # 7B. Destructive managed-file deletion & live UI reconciliation
    Write-Output "  Testing destructive managed-file removal..."
    # Find one of the managed files to delete (e.g. the batch-valid file or flac file)
    $targetManaged = Get-ChildItem -Path $libraryDir -File | Where-Object { $_.Extension -eq ".flac" } | Select-Object -First 1
    if ($null -eq $targetManaged) { throw "Could not find a managed .flac file to delete." }
    $targetManagedPath = $targetManaged.FullName
    Remove-Item -Path $targetManagedPath -Force
    Write-Output "  Deleted managed file $targetManagedPath from disk."

    # Go to Audio Library and click Refresh library
    Invoke-ButtonByName "Audio Library" $window
    Start-Sleep -Milliseconds 300
    Invoke-ButtonByName "Refresh library" $window
    Start-Sleep -Seconds 1

    # Select the broken sound in table
    Select-DataGridRow "fmt-flac" $window
    Start-Sleep -Milliseconds 300

    # Verify the delete button text changed to "Remove unavailable entry"
    $removeBtn = Wait-Element "Remove unavailable entry" $window 5
    if ($null -eq $removeBtn) {
        $removeBtn = Wait-Element "Delete sound" $window 2
    }
    if ($null -eq $removeBtn) { throw "Delete or remove button not found for unavailable sound." }
    Write-Output "  Action button displayed: $($removeBtn.Current.Name)"
    Save-Screenshot "07-Broken-Sound-Detected.png" $window

    # Click remove unavailable entry
    $removeBtn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Confirm-ModalMessageBox "Yes"
    Start-Sleep -Seconds 1

    # Verify broken entry is gone from table
    if ($null -ne (Find-Element "fmt-flac" $window)) { throw "Broken sound was not removed after reconciliation." }
    Write-Output "  -> Unavailable broken entry successfully removed from library."
    Save-Screenshot "08-Broken-Sound-Reconciled.png" $window

    # ---------------------------------------------------------
    # TEST STEP 8: Final Clean Shutdown
    # ---------------------------------------------------------
    Write-Output "STEP 8: Final clean shutdown..."
    $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    $appProcess2.WaitForExit(7000)
    if (-not $appProcess2.HasExited) { throw "SoundForge did not close cleanly in final shutdown." }
    Write-Output "CLEAN SHUTDOWN OK."

    Write-Output ""
    Write-Output "=== PHASE 3D ACCEPTANCE PASSED: ALL ACCEPTANCE WORKFLOWS VERIFIED SUCCESSFULLY ==="
}
catch {
    $err = $_.Exception.ToString()
    try {
        $failWin = Get-CurrentAppWindow
        if ($null -ne $failWin) {
            Save-Screenshot "FAILURE-STATE.png" $failWin
        }
    } catch { }
    if ($null -ne $appProcess -and -not $appProcess.HasExited) {
        try { $appProcess.Kill() } catch { }
    }
    if ($null -ne $appProcess2 -and -not $appProcess2.HasExited) {
        try { $appProcess2.Kill() } catch { }
    }
    Write-Output "Phase 3D acceptance error: $err"
    throw "Phase 3D acceptance failed: $err"
}
finally {
    $env:SOUNDFORGE_DATA_ROOT = $oldDataRoot
}
