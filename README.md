# SoundForge

**SoundForge** is an offline-first native Windows 10/11 desktop soundboard and virtual microphone mixer built with **C#**, **.NET 10**, **WPF**, **NAudio/WASAPI**, and **SQLite**.

Play multiple local sound clips simultaneously through a shared **48 kHz stereo float WASAPI** mixer, sculpt each sound non-destructively with per-clip **Pitch, Speed, Distortion, Delay, and Reverb**, and optionally mix your physical microphone into **VB-CABLE** for Discord, OBS, Zoom, or Google Meet — all from a single self-contained Windows installer with zero runtime dependencies.

[Download & Install](#download--install-windows-x64) · [How to Run & Quick Start](#how-to-run--quick-start) · [Virtual Mic Setup (VB-CABLE)](#virtual-microphone-setup-discord-obs-zoom-meet) · [Features & DSP](#features--signal-chain) · [Technical Specs](#technical-specifications--storage) · [Troubleshooting](#troubleshooting) · [Build from Source](#building-from-source-developers)

---

## Requirements at a Glance

| Requirement | Details |
|---|---|
| **Operating System** | Windows 10 or Windows 11 (`x64` / 64-bit) |
| **.NET Runtime** | **Not required** (bundled inside the self-contained single-file executable) |
| **Administrator Rights** | **Not required** (installs per-user to `%LocalAppData%\Programs\SoundForge\`) |
| **Audio Hardware** | Any Windows WASAPI output device (speakers/headphones) |
| **Virtual Mic Driver** | **Optional** — [VB-CABLE](https://www.vb-cable.com/) is only needed for routing audio into calls/streams |

---

## Download & Install (Windows x64)

### Step 1: Download the Installer

- **Direct Installer (`v1.2.0`):** **[SoundForge-Setup-1.2.0-win-x64.exe](https://github.com/Slop-Slop/SoundForge/releases/download/v1.2.0/SoundForge-Setup-1.2.0-win-x64.exe)** (`~45.1 MiB` / `47,266,734 bytes`)
- **All Releases & Notes:** **[GitHub Latest Release](https://github.com/Slop-Slop/SoundForge/releases/latest)**

<details>
<summary>Optional: Verify the installer SHA-256 checksum in PowerShell</summary>

```powershell
Get-FileHash "$env:USERPROFILE\Downloads\SoundForge-Setup-1.2.0-win-x64.exe" -Algorithm SHA256
```

Expected `1.2.0` SHA-256 hash:

```text
8D718ABF8D51DF89C9C38ED8E71C2CCB6E723E2E35DD4231F2C296C35A03344D
```

</details>

### Step 2: Run the Setup Wizard

1. Double-click **`SoundForge-Setup-1.2.0-win-x64.exe`**.
2. **If Windows Defender SmartScreen appears** (*"Windows protected your PC"* because the open-source installer is currently unsigned):
   - Click **More info** -> **Run anyway**.
3. Follow the Inno Setup wizard:
   - Installs strictly for your Windows user account under `%LocalAppData%\Programs\SoundForge\` (no UAC admin prompt).
   - Optionally check **Create a desktop icon**.
   - Leave **Launch SoundForge** checked at the end (or launch later from the **Start Menu** or **Desktop** shortcut).

> **Upgrading from `1.0.0` or `1.1.0`:** Run the new installer directly over your existing installation. Setup automatically cleans up legacy loose runtime DLLs while keeping your SQLite database, imported audio library, effects presets, and settings intact under `%LocalAppData%\SoundForge\`.

---

## How to Run & Quick Start

You can start playing sound clips to your headphones or speakers **immediately** after launch — no virtual audio driver is required for local playback.

1. **Launch SoundForge** from the Desktop shortcut, Start Menu, or installer finish screen.
2. **Verify your playback device** *(first launch auto-selects your default Windows output)*:
   - Open **Audio Setup** in the left navigation rail.
   - Under **Local Physical Playback**, confirm your headphones or speakers are selected and click **Use output** if you change devices.
   - If you do not have VB-CABLE installed yet, select **Physical Only** as the routing mode (you can add VB-CABLE anytime later).
3. **Import your audio clips**:
   - Drag and drop `.wav`, `.mp3`, `.flac`, `.ogg`, or `.m4a` files directly onto **Soundboard** or **Audio Library**, **or** click **Import** to browse via file picker.
   - SoundForge hashes and copies files into its managed library — your original files are never modified, moved, or deleted.
4. **Play & Layer Sounds**:
   - Open **Soundboard** and click any numbered pad to trigger playback.
   - Trigger multiple clips simultaneously (or stack the same clip multiple times), adjust per-instance volume, **Pause / Resume**, **Stop**, or hit **Stop all** in the active playback panel.
5. **Sculpt Per-Sound Effects & Switch Themes**:
   - Open **Audio Library**, select any clip, and tune **Volume**, **Playback Speed**, **Pitch Shift**, **Distortion**, **Delay**, and **Reverb**, then click **Preview** and **Save**.
   - Use the header theme toggle (or **Settings**) to switch live between **Arcade After Hours** (Dark Mode) and **Arcade Day Shift** (Light Mode) without interrupting active audio.

---

## Virtual Microphone Setup (Discord, OBS, Zoom, Meet)

Want friends in Discord or viewers on stream to hear your soundboard mixed cleanly with your microphone? SoundForge routes your mic + soundboard clips into a virtual cable driver.

> **Important:** **VB-CABLE is third-party software and is NOT bundled or redistributed with SoundForge.** If VB-CABLE is not installed, SoundForge detects that it is missing, keeps physical playback working normally, and provides a direct link to the official site.

### Step 1: Install VB-CABLE
1. Download and install the free **VB-CABLE Virtual Audio Device** from **[vb-cable.com](https://www.vb-cable.com/)** (reboot Windows if prompted by the driver installer).
2. Open Windows Sound settings (`Win + R` -> type `mmsys.cpl` -> **Enter**):
   - Go to the **Recording** tab -> double-click **CABLE Output** -> **Levels** tab.
   - Confirm the level is **100%** and not muted.

### Step 2: Configure SoundForge (`Audio Setup`)
1. Open **Audio Setup** in SoundForge and click **Refresh devices** (or restart SoundForge if you just installed VB-CABLE).
2. Assign the three endpoints:
   - **Virtual Microphone Output:** `CABLE Input (VB-Audio Virtual Cable)` -> **Use output**
   - **Physical Microphone:** Your real headset or desk microphone
   - **Local Physical Playback:** Your headphones or speakers
3. Choose your **Soundboard Routing Mode**:
   - **Physical Only** — Hear clips yourself; callers do not hear them.
   - **Virtual Microphone Only** — Stream clips into your call/OBS without playing them in your own headphones.
   - **Both** — Synchronized dual playback with independent physical and virtual mix cursors.
4. Keep **Physical Mic Passthrough** enabled (with independent gain and mute controls) so your voice mixes seamlessly alongside soundboard clips.

### Step 3: Select `CABLE Output` in Discord / OBS / Zoom / Meet
1. In your communication or streaming app's Audio Settings:
   - **Input Device (Microphone):** Choose **`CABLE Output (VB-Audio Virtual Cable)`**.
   - **Output Device (Speakers):** Keep your normal **headphones or speakers** (do *not* set your speakers to CABLE Input).
2. **Discord tip:** Disable aggressive **Krisp / Noise Suppression** or switch **Input Sensitivity** from Auto to manual (for example around `-55 dB`) if Discord aggressively gates out music or quiet sound effects.

---

## Features & Signal Chain

### Soundboard & Multi-Output Routing
- **Retro Arcade Audio Console UI:** Numbered backlit pads with category color swatches, search filtering, **Categories** (one per sound), and **SoundSets** (multi-membership collections).
- **Concurrent Shared Mixer:** Single `IAudioPlaybackEngine` running at **48 kHz, stereo, 32-bit float** over WASAPI with clamp clipping protection, deterministic async shutdown, and independent `PhysicalOnly`, `VirtualOnly`, and `Both` routing.
- **Lock-Free Microphone Mixing:** Dedicated SPSC ring buffer normalizes WASAPI capture formats (including 24-bit and float `WaveFormatExtensible`) into the 48 kHz virtual mic bus with zero disk I/O or blocking locks on real-time audio callbacks.

### Non-Destructive DSP Effects Chain (`Audio Library`)
All effects are computed **off the real-time audio callback** before playback in the order `Pitch -> Speed -> Distortion -> Delay -> Reverb`, preserving decay tails and keeping managed audio files untouched:

| Processor | Range / Options | Built-in Presets & Notes |
|---|---|---|
| **Pitch Shift** | `-12` to `+12` semitones | Duration-preserving STFT phase vocoder (`SmbPitchShifter`) |
| **Playback Speed** | `0.50×` to `2.00×` | Independent resampling rate (`WdlResampler`); natural pitch/time scaling |
| **Distortion** | **Soft Clip**, **Hard Clip**, **Overdrive**, **Saturation**, **Bitcrusher** | Presets: *Warm Soft Clip*, *Punchy Hard Clip*, *Crunch Overdrive*, *Tape Saturation*, *Retro Bitcrusher* (4–16 bit depth, `4–48 kHz` sample-rate decimation) |
| **Echo / Delay** | Delay time, feedback, wet/dry mix, bypass | Presets: *Slapback*, *Tight Echo*, *Long Echo*, *Ambient Repeat* |
| **Reverb** | Room size, damping, wet/dry mix, bypass | Presets: *Small Room*, *Large Room*, *Hall*, *Cathedral* |

---

## Technical Specifications & Storage

### Supported Audio Formats
| Format | Decoder Path | Notes |
|---|---|---|
| **WAV** (PCM / IEEE Float) | `NAudio` WaveFileReader | Decoded directly and resampled to 48 kHz stereo float |
| **MP3** | `NAudio` + Windows Media Foundation | Uses built-in Windows codecs |
| **FLAC** | `NAudio` + Windows Media Foundation | Uses built-in Windows 10/11 FLAC support |
| **M4A / AAC** | `NAudio` + Windows Media Foundation | AAC inside `.m4a` container (standalone raw `.aac` / `.opus` not supported) |
| **OGG Vorbis** | `NAudio.Vorbis` (`NVorbis`) | Pure managed decoder; no external codec binary required |

### Local Storage & Endpoint Safety
- **Installed Binary (`SoundForge.App.exe`):** `%LocalAppData%\Programs\SoundForge\`
- **User Data Root (100% offline/local):** `%LocalAppData%\SoundForge\`
  - `soundforge.db` — SQLite library metadata, categories, SoundSets, speed/pitch/FX parameters
  - `Library\` — Content-hashed managed copies of imported audio
  - `settings.json` — Theme choice, window placement, routing mode, saved WASAPI **endpoint IDs** (never fragile device indexes)
  - `Logs\` — Local rolling diagnostic logs
- **No Silent Fallback:** If a saved audio device or VB-CABLE is disconnected/missing, SoundForge clearly reports `DeviceMissing` instead of secretly blasting soundboard audio out of the wrong device.

### Further Documentation
- [Architecture Overview](docs/ARCHITECTURE.md)
- [Audio Routing & Mixing Design](docs/AUDIO_ROUTING.md)
- [Development & Packaging Guide](docs/DEVELOPMENT.md)
- [Project Roadmap](docs/ROADMAP.md)
- [Third-Party Notices](THIRD-PARTY-NOTICES.md)

---

## Troubleshooting

<details>
<summary><strong>Windows says "Windows protected your PC" (SmartScreen)</strong></summary>

Because SoundForge is an open-source desktop release without a paid commercial Authenticode certificate, Windows Defender SmartScreen displays a warning for newly downloaded executables. Click **More info** -> **Run anyway**, and optionally verify the SHA-256 hash listed in [Download & Install](#download--install-windows-x64).

</details>

<details>
<summary><strong>I don't see VB-CABLE or virtual microphone routing says missing</strong></summary>

VB-CABLE is optional and not included in the SoundForge installer. Install it from [vb-cable.com](https://www.vb-cable.com/), restart SoundForge (or click **Refresh devices** in **Audio Setup**), and select `CABLE Input (VB-Audio Virtual Cable)`. If you only want speaker/headphone playback, click **Physical Only** in **Audio Setup**.

</details>

<details>
<summary><strong>Discord / Zoom isn't picking up quiet clips or my mic</strong></summary>

1. Confirm Discord/Zoom **Input Device** is set to **`CABLE Output (VB-Audio Virtual Cable)`** (not `CABLE Input`).
2. Confirm `mmsys.cpl` -> **Recording** -> **CABLE Output** -> **Levels** is `100%` and unmuted.
3. In SoundForge **Audio Setup**, check that **Physical Mic Passthrough** is enabled and unmuted, and that routing is set to **Virtual Microphone Only** or **Both**.
4. In Discord Voice & Video settings, try turning off aggressive **Noise Suppression** or lowering manual **Input Sensitivity** if sound effects get cut off.

</details>

<details>
<summary><strong>A USB headset was unplugged and Soundboard Play buttons are disabled</strong></summary>

By design, SoundForge will never silently reroute audio to a different device if your configured endpoint vanishes. Reconnect your headset, open **Audio Setup**, click **Refresh devices**, and click **Use output** (or pick another output device explicitly).

</details>

---

## Building from Source (Developers)

Requirements: **Windows 10/11 x64** and **[.NET 10 SDK](https://dotnet.microsoft.com/)** (`10.0.400`, pinned in `global.json`). Optionally install **[Inno Setup 6](https://jrsoftware.org/isinfo.php)** to build the setup executable.

```powershell
dotnet restore SoundForge.sln
dotnet build SoundForge.sln --configuration Debug
dotnet test SoundForge.sln --configuration Debug
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

To run against an isolated test profile without touching your real `%LocalAppData%\SoundForge\` library:

```powershell
$env:SOUNDFORGE_DATA_ROOT = "$env:TEMP\SoundForge-Test"
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

To publish the self-contained single-file `win-x64` binary and compile the Inno Setup installer:

```powershell
dotnet publish .\src\SoundForge.App\SoundForge.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none -p:PublishTrimmed=false -p:PublishAot=false -o .\artifacts\publish\win-x64
& "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe" .\installer\SoundForge.iss
```

---

## Licensing & Third-Party Software

- SoundForge does not currently declare a repository `LICENSE` file; all rights remain with the repository owner unless an explicit license is added.
- Third-party components bundled with SoundForge are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- VB-CABLE is external third-party software and is not bundled or redistributed with SoundForge.
