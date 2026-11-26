param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path,
    [string]$OutputDirectory = (Join-Path $env:TEMP "SoundForgePhaseBuild"),
    [string]$DataRoot = (Join-Path $env:TEMP ("SoundForge-Shutdown-Acceptance-" + [guid]::NewGuid().ToString("N")))
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms

New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
$tonePath = Join-Path $DataRoot "shutdown-active-tone.wav"
$frameCount = 48000 * 20
$dataBytes = $frameCount * 4
$stream = [IO.File]::Create($tonePath)
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([Text.Encoding]::ASCII.GetBytes("RIFF")); $writer.Write([int](36 + $dataBytes)); $writer.Write([Text.Encoding]::ASCII.GetBytes("WAVE"))
    $writer.Write([Text.Encoding]::ASCII.GetBytes("fmt ")); $writer.Write([int]16); $writer.Write([Int16]1); $writer.Write([Int16]2)
    $writer.Write([int]48000); $writer.Write([int](48000 * 4)); $writer.Write([Int16]4); $writer.Write([Int16]16)
    $writer.Write([Text.Encoding]::ASCII.GetBytes("data")); $writer.Write([int]$dataBytes)
    for ($frame = 0; $frame -lt $frameCount; $frame++) {
        $sample = [int16]([Math]::Sin($frame * 2 * [Math]::PI * 440 / 48000) * 9000)
        $writer.Write($sample); $writer.Write($sample)
    }
}
finally { $writer.Dispose(); $stream.Dispose() }

$oldDataRoot = $env:SOUNDFORGE_DATA_ROOT
$env:SOUNDFORGE_DATA_ROOT = [IO.Path]::GetFullPath($DataRoot)
$startedAt = Get-Date
$launcher = $null
$appWindow = $null
$root = [System.Windows.Automation.AutomationElement]::RootElement

function Get-SoundForgeWindow {
    $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($candidate in $windows) {
        if ($candidate.Current.Name -eq "SoundForge" -and $candidate.Current.ProcessId -ne $PID) {
            $process = Get-Process -Id $candidate.Current.ProcessId -ErrorAction SilentlyContinue
            if ($null -ne $process -and $process.StartTime -ge $startedAt.AddSeconds(-2)) { return $candidate }
        }
    }
    return $null
}

function Get-Button([string]$name) {
    $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $name)
    return $appWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Invoke-Button([string]$name) {
    $button = Get-Button $name
    if ($null -eq $button) { throw "Button '$name' was not found." }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

try {
    $project = Join-Path $RepositoryRoot "src\SoundForge.App\SoundForge.App.csproj"
    $arguments = 'run --project "' + $project + '" --configuration Debug --no-build --no-restore --property:OutDir=' + $OutputDirectory.Replace('\','/')
    $launcher = Start-Process -FilePath (Join-Path $env:ProgramFiles "dotnet\dotnet.exe") -ArgumentList $arguments -WorkingDirectory $RepositoryRoot -PassThru
    for ($attempt = 0; $attempt -lt 120 -and $null -eq $appWindow; $attempt++) {
        $launcher.Refresh()
        if ($launcher.HasExited) { throw "dotnet run exited early with code $($launcher.ExitCode)." }
        $appWindow = Get-SoundForgeWindow
        if ($null -eq $appWindow) { Start-Sleep -Milliseconds 100 }
    }
    if ($null -eq $appWindow) { throw "The SoundForge WPF window did not appear." }
    Write-Output "DOTNET RUN LAUNCH OK · launcher PID $($launcher.Id) · app PID $($appWindow.Current.ProcessId) · profile $env:SOUNDFORGE_DATA_ROOT"

    $soundboardNavigation = Get-Button "Soundboard"
    if ($null -eq $soundboardNavigation) { throw "The Soundboard navigation control was not found." }
    $soundboardNavigation.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $readyCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, "Ready")
    $readyState = $null
    for ($attempt = 0; $attempt -lt 60 -and $null -eq $readyState; $attempt++) {
        $readyState = $appWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $readyCondition)
        if ($null -eq $readyState) { Start-Sleep -Milliseconds 100; $appWindow = Get-SoundForgeWindow }
    }
    if ($null -eq $readyState) {
        throw "The playback renderer did not report Ready before the shutdown fixture was played."
    }

    Invoke-Button "Add sounds"
    $dialog = $null
    $dialogCancel = $null
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    for ($attempt = 0; $attempt -lt 30 -and $null -eq $dialog; $attempt++) {
        $cancelCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, "Cancel")
        $cancelButton = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cancelCondition)
        if ($null -ne $cancelButton) {
            $dialogCancel = $cancelButton
            $dialog = $cancelButton
            while ($null -ne $dialog -and $dialog.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) {
                $dialog = $walker.GetParent($dialog)
            }
        }
        if ($null -eq $dialog) { Start-Sleep -Milliseconds 100 }
    }
    if ($null -eq $dialog) { throw "The native audio file picker did not open." }
    [System.Windows.Forms.SendKeys]::SendWait("%n")
    [System.Windows.Forms.SendKeys]::SendWait($tonePath)
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
    Start-Sleep -Seconds 2
    $appWindow = Get-SoundForgeWindow
    if ($null -eq $appWindow) { throw "SoundForge closed while importing the shutdown fixture." }
    $tile = Get-Button "shutdown-active-tone"
    if ($null -eq $tile) { throw "The generated WAV did not appear as a Soundboard tile; import dialog automation did not complete." }
    $tile.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $playingCondition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, "Playing")
    $playingState = $null
    for ($attempt = 0; $attempt -lt 20 -and $null -eq $playingState; $attempt++) {
        Start-Sleep -Milliseconds 50
        $appWindow = Get-SoundForgeWindow
        $playingState = $appWindow.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $playingCondition)
    }
    if ($null -eq $playingState) { throw "The Soundboard tile did not expose an active Playing instance before shutdown." }
    Write-Output "SOUNDBOARD TILE ACTIVE · renderer Ready · 20-second test tone"
    Start-Sleep -Milliseconds 250

    $appPid = $appWindow.Current.ProcessId
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $appWindow.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    for ($attempt = 0; $attempt -lt 120; $attempt++) {
        Start-Sleep -Milliseconds 100
        $appProcess = Get-Process -Id $appPid -ErrorAction SilentlyContinue
        $launcher.Refresh()
        if ($null -eq $appProcess -and $launcher.HasExited) { break }
    }
    $timer.Stop()
    $appProcess = Get-Process -Id $appPid -ErrorAction SilentlyContinue
    $launcher.Refresh()
    if ($null -ne $appProcess -or -not $launcher.HasExited) {
        throw "Graceful close did not exit both processes. app PID=$appPid alive=$($null -ne $appProcess); dotnet run PID=$($launcher.Id) alive=$(-not $launcher.HasExited)"
    }
    Write-Output "CLEAN X-CLOSE EXIT · both app and dotnet run ended in $($timer.ElapsedMilliseconds) ms"
}
catch {
    Write-Error $_.Exception.ToString()
    if ($null -ne $appWindow) {
        try { $appWindow.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
        catch { Write-Warning "Normal close request could not be sent: $($_.Exception.Message)" }
    }
    if ($null -ne $launcher) {
        $launcher.Refresh()
        if (-not $launcher.HasExited) {
            if (-not $launcher.WaitForExit(8000)) { Write-Warning "The launcher remains alive; it was left running for inspection. PID=$($launcher.Id)" }
        }
    }
    exit 1
}
finally { $env:SOUNDFORGE_DATA_ROOT = $oldDataRoot }
