# SoundForge

SoundForge is an offline-first native Windows soundboard and virtual microphone mixer built with C#, .NET 10, WPF, NAudio/WASAPI, and SQLite.

## Features

- **Soundboard & Library Management:** Import WAV, MP3, FLAC, OGG Vorbis, and M4A (AAC) files into a local content-hashed managed store (`%LocalAppData%\SoundForge\`), organize by Categories and SoundSets, set per-sound volumes, and play multiple clips simultaneously.
- **Physical Playback Engine:** Real-time 48 kHz stereo float mixer streaming to your chosen WASAPI render endpoint (headphones/speakers) with per-instance Pause, Resume, Stop, Volume, and Stop All controls.
- **Virtual Microphone Mixer (VB-CABLE):** Lock-free SPSC ring-buffer microphone capture normalized from arbitrary WASAPI formats (including `WaveFormatExtensible` IEEE float and 24-bit/16-bit PCM) mixed with soundboard playback into `CABLE Input (VB-Audio Virtual Cable)` for Discord, Zoom, Google Meet, and OBS.

## Architecture

```text
SoundForge.App            (WPF UI, ViewModels, DI Composition Root)
  ├── SoundForge.Core           (Platform-neutral models & interfaces)
  ├── SoundForge.Audio          (NAudio/WASAPI capture & render, decoders, mixers)
  └── SoundForge.Infrastructure (SQLite persistence, JSON settings, managed storage)
```

## Prerequisites

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.400` pinned in `global.json`)
- Optional for Virtual Microphone routing: [VB-CABLE Virtual Audio Device](https://vb-audio.com/Cable/) (installed separately by the user)

## Build, Test, and Run

From the `SoundForge/` directory in PowerShell:

```powershell
dotnet restore SoundForge.sln
dotnet build SoundForge.sln --configuration Debug
dotnet test SoundForge.sln --configuration Debug
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

For isolated testing without modifying `%LocalAppData%\SoundForge\`:

```powershell
$env:SOUNDFORGE_DATA_ROOT = "$env:TEMP\SoundForge-Test"
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

## Virtual Microphone Setup (Discord / Meet / Zoom)

1. Press `Win + R`, run `mmsys.cpl` → **Recording** → **CABLE Output** → **Properties** → **Levels**, and ensure the level is set to **100%** (unmuted).
2. In SoundForge **Audio Setup**:
   - **Physical Microphone:** Select your real microphone.
   - **Virtual Microphone Output:** Select `CABLE Input (VB-Audio Virtual Cable)`.
   - **Local Physical Playback:** Select your headphones/speakers.
3. In Discord / Meet / Zoom:
   - Set **Input Device** to `CABLE Output (VB-Audio Virtual Cable)` and **Output Device** to your physical headphones/speakers.
   - If Discord suppresses short or quiet soundboard effects, set **Noise Suppression** to **None** and lower manual **Input Sensitivity** (e.g. `-55 dB`).
