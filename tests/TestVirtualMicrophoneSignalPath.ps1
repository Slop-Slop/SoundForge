# TestVirtualMicrophoneSignalPath.ps1
param(
    [string]$DataRoot = (Join-Path $env:TEMP ("SoundForge-Acceptance-VMic-" + [guid]::NewGuid().ToString("N")))
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $DataRoot | Out-Null
$env:SOUNDFORGE_DATA_ROOT = [IO.Path]::GetFullPath($DataRoot)
Write-Output "Isolated test environment: $env:SOUNDFORGE_DATA_ROOT"

# Run dotnet test specifically for virtual microphone signal path
Write-Output "Running Virtual Microphone Signal Path and Normalization tests..."
dotnet test tests/SoundForge.Audio.Tests/SoundForge.Audio.Tests.csproj --filter FullyQualifiedName~VirtualMicrophoneTests
if ($LASTEXITCODE -ne 0) { throw "Audio unit tests failed with exit code $LASTEXITCODE" }

Write-Output "Running AudioSetupViewModel integration tests..."
dotnet test tests/SoundForge.App.Tests/SoundForge.App.Tests.csproj --filter FullyQualifiedName~AudioSetupViewModelTests
if ($LASTEXITCODE -ne 0) { throw "ViewModel integration tests failed with exit code $LASTEXITCODE" }

Write-Output "All Virtual Microphone automated tests PASSED!"
