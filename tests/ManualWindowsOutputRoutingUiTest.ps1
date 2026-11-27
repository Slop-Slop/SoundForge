param(
    [string]$ApplicationAssembly = (Join-Path $PSScriptRoot "../src/SoundForge.App/bin/Debug/net10.0-windows/SoundForge.App.dll"),
    [string]$DataRoot = (Join-Path $env:TEMP ("SoundForge-Routing-UIA-" + [guid]::NewGuid().ToString("N")))
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$applicationAssemblyPath = [IO.Path]::GetFullPath($ApplicationAssembly)
New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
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
        if ($applicationProcess.HasExited) { throw "SoundForge exited prematurely with code $($applicationProcess.ExitCode)." }
        $window = $automationRoot.FindFirst([System.Windows.Automation.TreeScope]::Children, $processCondition)
        if ($null -ne $window) { return $window }
        Start-Sleep -Milliseconds 100
    }
    throw "SoundForge main window not found."
}

function Find-NamedElement([string]$name) {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        $window = Get-AppWindow
        $condition = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, $name)
        $found = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -ne $found) { return $found }
        Start-Sleep -Milliseconds 100
    }
    throw "Control '$name' was not found."
}

function Invoke-NavButton([string]$name) {
    $el = Find-NamedElement $name
    for ($depth = 0; $depth -lt 12 -and $null -ne $el; $depth++) {
        if ($el.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button) {
            $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            Start-Sleep -Milliseconds 250
            return
        }
        $el = $controlWalker.GetParent($el)
    }
    throw "Button ancestor not found for '$name'."
}

function Select-OutputMode([string]$label, [string]$expectedModeJson) {
    $radio = Find-NamedElement $label
    $selPattern = $radio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    $selPattern.Select()
    Start-Sleep -Milliseconds 250
    if (-not $selPattern.Current.IsSelected) { throw "RadioButton '$label' did not become selected." }

    $settingsPath = Join-Path $env:SOUNDFORGE_DATA_ROOT "settings.json"
    $saved = $false
    for ($i = 0; $i -lt 20; $i++) {
        if (Test-Path $settingsPath) {
            $json = Get-Content $settingsPath -Raw
            if ($json -match ('"outputMode":\s*"' + $expectedModeJson + '"')) {
                $saved = $true
                break
            }
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not $saved) { throw "settings.json did not persist outputMode='$expectedModeJson'." }
    Write-Output "MODE OK $label -> $expectedModeJson"
}

try {
    $window = Get-AppWindow
    Write-Output "LAUNCH OK"

    Invoke-NavButton "Audio Setup"
    Write-Output "NAV OK Audio Setup"

    $bothRadio = Find-NamedElement "Both"
    $bothSel = $bothRadio.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if (-not $bothSel.Current.IsSelected) { throw "Default output mode 'Both' was not selected initially." }
    Write-Output "DEFAULT MODE OK Both"

    # Confirm redundant checkbox is removed
    $oldCheckboxCond = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, "Mix soundboard clips into virtual mic")
    if ($null -ne $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $oldCheckboxCond)) {
        throw "Redundant checkbox 'Mix soundboard clips into virtual mic' should have been removed."
    }
    Write-Output "REDUNDANT CHECKBOX REMOVED OK"

    Select-OutputMode "Physical Only" "PhysicalOnly"
    Select-OutputMode "Virtual Microphone Only" "VirtualOnly"
    Select-OutputMode "Both" "Both"

    # Switch to VirtualOnly before closing to test clean Soundboard navigation + shutdown
    Select-OutputMode "Virtual Microphone Only" "VirtualOnly"
    Invoke-NavButton "Soundboard"
    Write-Output "NAV OK Soundboard"

    $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    if (-not $applicationProcess.WaitForExit(10000)) {
        throw "Application did not exit cleanly within timeout."
    }
    Write-Output "CLEAN SHUTDOWN OK (exit $($applicationProcess.ExitCode))"
}
finally {
    if (-not $applicationProcess.HasExited) {
        $applicationProcess.Kill()
    }
    if (Test-Path $env:SOUNDFORGE_DATA_ROOT) {
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $env:SOUNDFORGE_DATA_ROOT
    }
}
