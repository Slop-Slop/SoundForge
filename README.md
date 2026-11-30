# SoundForge

SoundForge is an offline-first native Windows 10/11 desktop soundboard with VB-CABLE virtual microphone mixing and non-destructive per-sound audio processing, built with C#, .NET 10, WPF, NAudio/WASAPI, and SQLite.

## Download & Install (Windows x64)

Download the latest standalone single-EXE Windows installer from GitHub Releases (self-contained `.NET` runtime — no `.NET Desktop Runtime` or SDK installation required):

**➡️ [Download SoundForge 1.2.0 for Windows x64](https://github.com/Slop-Slop/SoundForge/releases/latest)**

1. **Download the Windows x64 installer** (`SoundForge-Setup-1.2.0-win-x64.exe`) from the [Latest Release](https://github.com/Slop-Slop/SoundForge/releases/latest) page.
2. **Run the installer** (per-user install to `%LocalAppData%\Programs\SoundForge\` — no administrator privileges required, and upgrades over `1.0.0` / `1.1.0` clean old runtime DLLs while preserving your library and settings).
3. **Launch SoundForge** from the **Desktop** or **Start Menu** shortcut.
4. **Configure your physical microphone and output devices** in **Audio Setup**, or toggle between **Arcade After Hours (Dark Mode)** and **Arcade Day Shift (Light Mode)** in the header or **Settings**.

> **Local-first storage:** Your imported sounds, SQLite database, settings, and logs stay strictly on your PC under `%LocalAppData%\SoundForge\` and are preserved across upgrades and uninstalls.

## Features

- **Retro Arcade Audio Console UI & Dual-Theme System:** Numbered backlit Soundboard pads with category swatches, hardware Audio Library effects rack, Audio Setup signal-flow console, and instant live switching + persistence between **Dark Mode (*Arcade After Hours*)** and **Light Mode (*Arcade Day Shift*)**.
- **Soundboard with Simultaneous Playback:** Trigger multiple sound effects at once via a shared 48 kHz stereo float WASAPI engine with per-instance Pause, Resume, Stop, volume sliders, and **Stop all**.
- **Flexible Audio Routing Modes:** Switch between **Physical Only** (speakers/headphones), **Virtual Microphone Only** (stream into calls quietly), and **Both** (synchronized dual playback with independent physical and virtual cursors).
- **Physical Microphone Passthrough (VB-CABLE):** Lock-free ring-buffer capture normalizes WASAPI microphone streams (including 24-bit and float `WaveFormatExtensible`) and mixes your voice seamlessly with soundboard clips, with independent mute and gain controls.
- **Per-Sound Playback Speed & Pitch Shifting:** Adjust **Playback Speed** (`0.50×`–`2.00×`, natural pitch/duration change) and **Pitch Shift** (`-12` to `+12` semitones, duration-preserving STFT) independently per clip without modifying original imported files.
- **Reverb & Echo / Delay:** Built-in off-callback **Reverb** (`Small Room`, `Large Room`, `Hall`, `Cathedral`) and **Echo / Delay** (`Slapback`, `Tight Echo`, `Long Echo`, `Ambient Repeat`) with preserved decay tails, independent bypass switches, and resets.
- **Distortion & Saturation:** Five distortion modes per sound — **Soft Clip**, **Hard Clip**, **Overdrive**, **Saturation**, and **Bitcrusher** (4–16 bit depth and `4–48 kHz` sample-rate reduction) — plus presets (`Warm Soft Clip`, `Punchy Hard Clip`, `Crunch Overdrive`, `Tape Saturation`, `Retro Bitcrusher`).
- **Audio Library, Categories & SoundSets:** Organize clips with search, categories, multi-membership SoundSets, managed content-hashed storage, and persisted per-sound volume, speed, pitch, and effects settings.
- **Format Support:** Decodes local **WAV**, **MP3**, **FLAC**, **OGG Vorbis**, and **M4A / AAC** files non-destructively (keeping original source files untouched).

## Virtual Microphone Prerequisites (VB-CABLE)

SoundForge mixes your microphone and soundboard into a virtual audio cable driver. **VB-CABLE is third-party software and is not bundled or redistributed with SoundForge** — install [VB-Audio Virtual Cable](https://vb-audio.com/Cable/) separately if you want to feed soundboard audio into Discord, Zoom, Google Meet, or OBS.

After installing VB-CABLE:

1. In Windows (`mmsys.cpl` → **Recording** → **CABLE Output** → **Properties** → **Levels**), confirm the recording level is set to **100%** and unmuted.
2. In SoundForge **Audio Setup**:
   - **Virtual Microphone Output:** Select **`CABLE Input (VB-Audio Virtual Cable)`**.
   - **Physical Microphone:** Select your real headset/desk microphone.
   - **Local Physical Playback:** Select your headphones or speakers.
3. In Discord / Meet / Zoom / OBS Audio Settings:
   - **Input Device (Microphone):** Select **`CABLE Output (VB-Audio Virtual Cable)`**.
   - **Output Device (Speakers/Headphones):** Keep your normal headphones or speakers.
   - *(Tip for Discord)* Disable aggressive Noise Suppression or lower manual Input Sensitivity (for example `-55 dB`) so quiet soundboard clips are not gated out.

## Documentation

- [Architecture Overview](docs/ARCHITECTURE.md)
- [Audio Routing Design](docs/AUDIO_ROUTING.md)
- [Development & Packaging Guide](docs/DEVELOPMENT.md)
- [Roadmap](docs/ROADMAP.md)
- [Third-Party Notices](THIRD-PARTY-NOTICES.md)

## Building from Source (Developers)

Requirements: **Windows 10/11 x64** and **[.NET 10 SDK](https://dotnet.microsoft.com/)** (`10.0.400`, pinned in `global.json`). Optionally install [Inno Setup 6](https://jrsoftware.org/isinfo.php) to compile the setup executable.

```powershell
dotnet restore SoundForge.sln
dotnet build SoundForge.sln --configuration Debug
dotnet test SoundForge.sln --configuration Debug
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

For isolated testing without modifying your personal `%LocalAppData%\SoundForge\` profile:

```powershell
$env:SOUNDFORGE_DATA_ROOT = "$env:TEMP\SoundForge-Test"
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

To package a self-contained Release build and installer:

```powershell
dotnet publish .\src\SoundForge.App\SoundForge.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none -p:PublishTrimmed=false -p:PublishAot=false -o .\artifacts\publish\win-x64
& "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe" .\installer\SoundForge.iss
```

## Licensing & Third-Party Software

- SoundForge itself does not yet specify a repository `LICENSE` file; all rights are retained by the repository owner unless a license is explicitly added.
- Third-party libraries distributed with the Windows release are documented in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- VB-CABLE is not included or redistributed by SoundForge.
