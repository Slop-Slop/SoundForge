# SoundForge Engineering Handoff

**Prepared:** 2026-11-20  
**Workspace:** `C:\Users\Asus\Documents\AI Slop\Codex\SoundForge`  
**Purpose:** Transfer project ownership to an agent without relying on conversation history.

## 1. Product and platform

SoundForge is an offline-first native Windows desktop soundboard. Users import audio, organize it by Category and SoundSet, set per-sound gain, and play multiple sounds simultaneously. The longer-term product goal is a system-wide audio source and virtual microphone for Discord, Meet, Zoom, Teams, OBS, games and other microphone clients. Future routing will combine physical microphone capture with soundboard clips and render the mix to a virtual device such as VB-CABLE.

The supported development target is Windows 10/11 x64, C#, .NET 10 and WPF using native Windows audio APIs. WSL/Linux cannot launch the WPF app or perform WASAPI/hardware acceptance testing. The parent workspace has an unrelated TypeScript project; keep all SoundForge files in this project directory.

## 2. Current technology and packages

Package versions are centrally pinned in `Directory.Packages.props`; `global.json` selects .NET SDK 10.0.400 with latest-feature roll-forward and Microsoft Testing Platform.

| Dependency | Pinned version | Current use | Licensing/deployment note |
|---|---:|---|---|
| .NET/WPF | SDK 10.0.400; `net10.0-windows` | Desktop runtime, WPF views and Windows APIs | Build/run on Windows. |
| CommunityToolkit.Mvvm | 8.4.2 | Observable ViewModels and relay/async commands in App | MIT. |
| Microsoft.Extensions.Hosting | 10.0.15 | Generic Host, startup/shutdown, DI composition | MIT. DI is supplied through Hosting; there is no separately pinned direct DI package. |
| Microsoft.Extensions.Logging.Abstractions | 10.0.15 | Infrastructure and App logging contracts | MIT. |
| Microsoft.Extensions.Logging.Debug | 10.0.15 | Debug output provider in App | MIT. |
| Microsoft.Data.Sqlite | 10.0.15 | SQLite persistence in Infrastructure | MIT; account for transitive SQLite native bundle notices when distributing. |
| NAudio | 3.3.0 | WASAPI endpoint enumeration/render and audio readers/providers in Audio | MIT. |
| NAudio.Vorbis | 3.0.0 | OGG Vorbis decoding in Audio | MIT; managed NVorbis dependency, no native codec binary. |
| xunit.v3 | 4.0.2 | Tests in all four test projects | Apache-2.0. |
| Microsoft.NET.Test.Sdk | 18.11.0 | Test host/runner integration | MIT; runner selection is configured in `global.json`. |

Check current package metadata and licenses again before adding/updating packages or preparing redistribution. SoundTouch is **not installed or implemented**; it is a possible Phase 5 option with LGPL-2.1 obligations.

The implemented and advertised audio formats are WAV, MP3, FLAC, OGG **Vorbis**, and M4A containing AAC. Standalone AAC and OGG Opus are not supported. MP3, FLAC and M4A decoding goes through Windows Media Foundation and depends on the Windows installation having the required codec support. OGG Vorbis uses NAudio.Vorbis/NVorbis managed decoding. Import and playback share the Audio decoder path; extension alone is not considered validation.

Playback currently decodes a complete clip into an in-memory float array. Memory therefore scales with clip duration and number of concurrent clips. Import inspection decodes in bounded blocks and discards samples, but playback is not streaming.

## 3. Actual solution structure and dependencies

```text
SoundForge/
  AGENTS.md                         Permanent agent rules
  SoundForge.sln
  Directory.Build.props             net10.0-windows, nullable, implicit usings, analyzers
  Directory.Packages.props          Central package versions
  global.json                       SDK/test runner selection
  references/                       Four supplied visual reference screenshots
  src/
    SoundForge.App/
      App.xaml(.cs), MainWindow.xaml(.cs), AsyncHostShutdown.cs
      Resources/Theme.xaml
      Views/{SoundboardView,AudioLibraryView}.xaml(.cs)
      ViewModels/{MainWindow,Soundboard,AudioLibrary,AudioTest,Page,NavigationItem}ViewModel.cs
      Converters/LibraryConverters.cs; Diagnostics/{BindingTraceListener,LocalFileLoggerProvider}.cs
    SoundForge.Core/
      Interfaces/{IAudioFileInspector,ISettingsStore,ISoundLibrary,ISoundOrganizationService}.cs
      Models/{AppSettings,AudioFileInfo,Category,DecodedAudio,ImportResult,ManagedSoundIntegrity,
              NavigationPage,Sound,SoundSet}.cs
    SoundForge.Audio/
      Devices/WasapiOutputDeviceService.cs
      Playback/{AudioFileDecoder,AudioFileInspector,AudioPlaybackEngine,Contracts,RealtimeMixer}.cs
    SoundForge.Infrastructure/
      Configuration/JsonSettingsStore.cs
      FileStorage/{AppPaths,ManagedAudioStore}.cs
      Persistence/{SoundForgeDatabase,SqliteSoundLibrary,SqliteSoundOrganizationService}.cs
  tests/
    SoundForge.{Core,Audio,Infrastructure,App}.Tests/
    ManualWindowsUiAutomation.ps1; ManualWindowsShutdownAcceptance.ps1
```

Actual project references:

```mermaid
flowchart LR
  App[SoundForge.App] --> Core[SoundForge.Core]
  App --> Audio[SoundForge.Audio]
  App --> Infra[SoundForge.Infrastructure]
  Audio --> Core
  Infra --> Core
  TCore[Core tests] --> Core
  TAudio[Audio tests] --> Audio
  TInfra[Infrastructure tests] --> Infra
  TInfra --> Audio
  TApp[App tests] --> App
```

The Infrastructure test project references Audio for end-to-end tests; production Infrastructure does not. The required production boundary is App → Core/Audio/Infrastructure, Audio → Core, Infrastructure → Core, Core → no application-specific dependency. Do not add Infrastructure → Audio. `Core/IAudioFileInspector` is the decoding-independent inspection contract; `Audio/AudioFileInspector` delegates to `IAudioDecoder`. NAudio types stay in Audio.

`App.xaml.cs` is the composition root. It registers settings, database, managed storage, library/organization services, decoder/inspector, output service and **one singleton** `IAudioPlaybackEngine`. MainWindowViewModel and both page ViewModels share that engine. CommunityToolkit.Mvvm supports commands and observable state. XAML is thin; code-behind is for WPF-specific file dialogs, drag/drop, confirmations, dispatcher timer and close lifecycle.

## 4. Persistence, imports and organization

`ISoundLibrary` is in Core; its SQLite implementation is `Infrastructure/Persistence/SqliteSoundLibrary.cs`. It imports multiple files with per-file `ImportItemResult`, summary counts, progress and cancellation; searches by display/original filename and optional category/SoundSet; checks managed-file integrity; renames metadata; saves gain; and deletes. `ISoundOrganizationService` is implemented by `SqliteSoundOrganizationService` for Category and SoundSet operations.

Domain models are `Sound`, `Category` and `SoundSet`. A sound has a GUID ID, display name, managed relative path, original filename (metadata), SHA-256, format and available media metadata, optional Category ID, gain/order and import timestamp. Runtime-only `Sound.AvailabilityError`/`IsAvailable` are not SQLite columns.

Relationship rules:

- Each sound has zero or one Category (`Sounds.CategoryId`, `ON DELETE SET NULL`). Deleting a Category does not delete sounds/files.
- A sound may be in many SoundSets (`SoundSetSounds` junction, composite key, cascading membership cleanup). Deleting a SoundSet does not delete sounds.
- Deleting a sound removes memberships and its managed file; it does not delete the original import source.
- Rename changes only the database display name. Sound names may duplicate; Category and SoundSet names are case-insensitively unique.

Current SQLite schema is initialized by `SoundForgeDatabase`: migration 1 creates `Categories`, `Collections`, `Sounds`, `SoundCollections`, indexes and `SchemaMigrations`; migration 2 transactionally renames Collections to SoundSets and SoundCollections to SoundSetSounds and renames the relationship column. Preserve IDs and existing data. SQLite connections enable foreign keys. Do not rebuild/recreate the DB to simplify schema changes.

Import storage is `%LocalAppData%\SoundForge\Library\`. `ManagedAudioStore` copies source bytes read-only to a unique `Library/.staging` file, computes SHA-256, lets the shared inspector validate it, then commits to a unique managed filename. SQLite insertion is transactional. Duplicate hashes skip entries and return the existing ID; identical filenames alone are not duplicates. Concurrent hash uniqueness is handled. Failed/cancelled operations clean staged/orphan copies where safe. The source is never renamed, modified, or deleted. Deletion stages the managed file with a `.deleting` name, deletes the DB row transactionally, then removes the staged copy; on failure it attempts restore.

`AppPaths` resolves `settings.json`, `soundforge.db`, `Library/` and `Logs/` under one root. Default is `%LocalAppData%\SoundForge\`. If `SOUNDFORGE_DATA_ROOT` is set, the same services resolve beneath that root; an explicit AppPaths constructor path takes precedence. For isolated Windows testing:

```powershell
$env:SOUNDFORGE_DATA_ROOT = Join-Path $env:TEMP "SoundForge-Acceptance-Test"
New-Item -ItemType Directory -Force -Path $env:SOUNDFORGE_DATA_ROOT | Out-Null
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

Leave the same environment variable set to restart against that test profile. Never run import/delete/relink/reconciliation acceptance tests against the default personal profile. Use unique temporary profile names for parallel/repeat tests; clean only test-owned temporary directories after confirming the app is closed.

## 5. Audio engine and playback

The playback API is `Audio/Playback/Contracts.cs` (`IAudioPlaybackEngine`, `IAudioDecoder`, `PlaybackInstance`, `PlaybackDevice`, etc.). `AudioFileDecoder` detects content, checks extension/content match, decodes WAV/MP3/FLAC/OGG Vorbis/M4A, converts channels and resamples to 48,000 Hz stereo floating-point samples, and validates finite samples. `AudioPlaybackEngine` decodes before registering a clip, then adds the clip to the one `RealtimeMixer`. `WasapiOutputDeviceService` enumerates active render endpoints and opens shared-mode WASAPI with event sync. The renderer reads the mixer.

`RealtimeMixer` accepts controls via a concurrent command queue. The audio render thread owns its active source dictionary. Playback IDs are GUIDs. It supports simultaneous clips and multiple instances of one path, per-instance and master gain, pause/resume, individual stop, Stop All, natural completion and clamp limiting to [-1,1]. The UI polls engine snapshots with a 180 ms WPF DispatcherTimer; active instances are keyed by ID and stale/completed instances are removed. Soundboard and Audio Library use the existing engine and persisted tile gain.

Render-path requirements: no disk I/O, SQLite, UI dispatch, blocking locks, sync logging or decoding. Keep buffers/communication thread-safe and resource disposal deterministic. **Observed implementation caveat:** `RealtimeMixer.Read` currently snapshots sources with `_sources.ToArray()` per callback, which allocates. Avoid adding allocations; record this existing optimization debt and measure before changing it. No current render callback logger or disk/database access is intended.

## 6. Playback output lifecycle (critical)

`AppSettings.OutputEndpointId` stores an endpoint ID, never a device index. Startup loads settings in MainWindowViewModel, initializes library/Soundboard state, then starts output asynchronously. On first launch (null saved ID), the existing device service asks Windows Core Audio for the active `DataFlow.Render` / `Role.Multimedia` default; Soundboard verifies it is in the active list, calls `SelectOutputDeviceAsync`, then persists only after successful renderer start. Later launches find the exact saved ID and initialize that device. A saved ID that is missing/inactive becomes `DeviceMissing`; no arbitrary fallback is selected and playback stays disabled.

Output states used by the UI are `Initializing`, `Ready`, `DeviceMissing`, `InitializationFailed`, and `Stopped`. Soundboard commands gate on `IsPlaybackReady`. In Audio Setup/Soundboard, selecting a ComboBox entry alone does not change output; the user presses **Use output**. Initialization must succeed before active ID/settings are updated. Failed candidate renderer startup leaves the prior working session where possible and does not overwrite saved settings.

Refresh explicitly re-enumerates active endpoints through the same Audio service, updates collection on the dispatcher, deduplicates by endpoint ID, tracks selection by ID and reflects friendly-name changes. Duplicate friendly names get a short suffix. It does not reinitialize the renderer. If configured endpoint disappears it marks `DeviceMissing`; if enumeration throws it shows the error and keeps the prior list. Hot-plug detection is not a background notification service: the user refreshes the list; actual native removal/reconnection acceptance remains outstanding.

Latest Windows enumeration names: `CABLE Input (VB-Audio Virtual Cable)`, `Speakers (Realtek(R) Audio)`, `CABLE In 16ch (VB-Audio Virtual Cable)`. Selected device was `Speakers (Realtek(R) Audio)`, endpoint `{0.0.0.00000000}.{ca00dba4-f158-4e10-a9da-77b1e784ff96}`. This is **machine-specific diagnostic data only; never hardcode it**.

## 7. Managed-file integrity and missing entries

`ISoundLibrary.CheckIntegrityAsync` reads persisted sounds, resolves each `ManagedRelativePath` via ManagedAudioStore, verifies access/nonempty content, and inspects actual audio. It returns `ManagedSoundIntegrity` without silently deleting rows or files. Original filename is never used for playback resolution. On app/library refresh, ViewModels project failures into `AvailabilityError`; unavailable Soundboard tiles are disabled and Audio Library displays the reason and allows removing the broken entry. Relink UI is not implemented; current recovery choices are restoring the managed file outside the app or removing the broken entry. Removing within SoundForge refreshes the view.

Automated tests cover source removal leaving managed copy valid, missing managed file detection, corrupt managed file detection without deleting its DB row/file, and App playback gating against unavailable sounds. A live UI test that removes a managed file and reconciles it is still outstanding.

## 8. App UI and visual direction

Navigation sections are Soundboard, Audio Library, Audio Setup and Settings. `MainWindowViewModel` owns navigation/settings and composes `SoundboardViewModel`/`AudioLibraryViewModel`. Soundboard has All Sounds, Uncategorized, Category and SoundSet selection, search, grid tiles, volume, active instance list, output selector/refresh, Stop All, and import. Audio Library has search/filter, refresh, import, metadata, rename, gain, category/set assignment and deletion. Audio Setup currently configures physical playback output only. Microphone capture/routing is not implemented. Settings cover saved window and page/selection state.

Theme is in `App/Resources/Theme.xaml`: charcoal surfaces, violet accent, readable text, shared styles. Four user images exist in `references/`: `Screenshot 2026-11-17 234751.png`, `Screenshot 2026-11-18 170745.png`, `Screenshot 2026-11-18 170852.png`, and `Screenshot 2026-11-18 171005.png`. They were inspected and informed the layout. Inspect them before major future UI changes; do not copy third-party branding/assets.

Historical crash: tile `Run.Text` bindings attempted TwoWay on read-only `DurationText`/`Format`, producing a WPF XamlParseException. They are explicitly OneWay. Dark page/theme inconsistencies, filter display, endpoint ComboBox object-string display, category title/count spacing and input layout have been corrected. Audio Library column headers were shortened for 1200×800. All four sections were visually inspected at 1200×800. The 1920×1080 window capture extended beyond the display and was **not** fully visually validated.

## 9. Startup, logging and shutdown

`App.xaml.cs` creates and starts the Generic Host, registers local logging/binding diagnostics and singleton services, shows the shell, then awaits ViewModel initialization so startup audio setup does not block before the window appears. Settings use `JsonSettingsStore` with camel-case JSON and backward-compatible optional endpoint ID. Logs go under `<AppPaths.RootDirectory>\Logs\` (normal root `%LocalAppData%\SoundForge\Logs\`). WPF dispatcher, unobserved task and AppDomain exceptions are logged; dispatcher failures are not silently marked handled.

An earlier bug closed the window but left `dotnet run` alive because cleanup was not coordinated/awaited with WPF close and asynchronous WASAPI/engine/host disposal. `MainWindow.OnClosing` now cancels initial close, gates window operations, stops its playback timer, awaits ViewModel shutdown/import cancellation, stops active playback, saves window state, awaits memoized host stop/disposal, then authorizes the final close. `AsyncHostShutdown` bounds stop/dispose waits (5 seconds each), attempts disposal after stop failure, and reports errors. Audio engine disposal is idempotent. No `Environment.Exit`, `Process.Kill` or `Thread.Abort` workaround is allowed.

Latest isolated native test: generated 20-second WAV imported via picker, renderer showed `Ready`, Soundboard tile showed `Playing`, user-equivalent X close stopped playback, and app plus `dotnet run` process exited in approximately **362 ms**. This is process-exit evidence, not a new listening/loopback measurement.

## 10. Test layout and validated baseline

- Core: AppSettings compatibility/defaults.
- Audio: generated decoder tests (including invalid input), mixer, lifecycle, endpoint behavior; OGG generated fixtures and provenance in `tests/SoundForge.Audio.Tests/Fixtures/README.md`.
- Infrastructure: settings, SQLite migration, import/hash/storage, organization, cross-layer library-to-decoder/mixer integration.
- App: ViewModel filters/import/organization/playback/device refresh/integrity and host shutdown tests.
- Native Windows scripts: `tests/ManualWindowsUiAutomation.ps1`, `tests/ManualWindowsShutdownAcceptance.ps1`.

Latest native Windows result (SDK 10.0.400): Debug build **0 warnings, 0 errors**; **145 tests passed, 0 failed, 0 skipped**, including focused tests for:
- Audio Effects Stage 2: Distortion and Saturation (`DistortionType`, `DistortionPreset`, SQLite Migration 5, off-callback `AudioClipProcessor` chain extending `Pitch -> Speed -> Distortion -> Delay -> Reverb` using NAudio `SaturationEffect` & `BitCrusherEffect`, numerical harmonic/crest-limit/bit-depth/sample-rate-decimation/wet-dry/stereo/silence/NaN/chain verification, simultaneous Physical/Virtual routing lifecycle, restart persistence across all 5 distortion types, and `AudioLibraryViewModel` presets/Bitcrusher visibility/preview/save/independent `ResetDistortion`).
- Audio Effects Stage 1: Reverb and Echo/Delay (`SoundAudioEffects`, SQLite Migration 4, off-callback `AudioClipProcessor` chain with NAudio `DelayEffect` + `FdnReverbEffect` and bounded tail trimming, numerical impulse decay/timing/feedback/wet-dry/stereo verification, simultaneous routing across Physical/Virtual mixers, and `AudioLibraryViewModel` presets/preview/save/independent resets).
- Per-Sound Pitch and Playback Speed (`SoundProcessingDefaults`, SQLite Migration 3 adding `PlaybackSpeed` and `PitchSemitones`, `AudioClipProcessor` using built-in NAudio `SmbPitchShifter` + `WdlResampler` verified numerically on sine frequencies/durations/stereo separation/combined adjustments, identical physical & virtual mixer output, simultaneous clip lifecycle, and `AudioLibraryViewModel`/`SoundboardViewModel` controls).
- Windows Desktop Release first-run & endpoint-recovery safety (missing VB-CABLE never falls back to physical speakers; vanished saved endpoints report unavailable without arbitrary fallback).
- Independent Soundboard Output Routing (`SoundboardOutputMode` in `Core`, `AppSettings` migration defaulting to `Both`, `AudioPlaybackEngine` per-instance route tracking across `PhysicalOnly`, `VirtualOnly`, and `Both`, independent mixer positions, Pause/Resume/Stop/StopAll synchronization, independent virtual clip gain, mic passthrough/mute independence, strict missing-endpoint validation without fallback, and `AudioSetupViewModel` segmented mode switching & disconnection handling).
- Virtual Microphone MVP (lock-free SPSC ring buffer, multi-format `MicrophoneFrameNormalizer` with `WaveFormatExtensible` float/24-bit support, `VirtualMicMixer` lock-free mixing/metering/completion queue, `VirtualAudioRouter` session & readiness tracking).
- Targeted Windows WPF UI Automation (`tests/ManualWindowsOutputRoutingUiTest.ps1`) plus standalone self-contained Release and Inno Setup installer/upgrade/uninstall verification.

## 11. Phase status and exact next work

| Phase | Status |
|---|---|
| 0 Planning | Approved. |
| 1 Foundation | Approved/implemented. |
| 2 Playback engine | Implemented and manually playback-tested; user confirmed Soundboard playback. |
| 3A Categories/SoundSets | Approved; SQLite service, migration and tests. |
| 3B Import/decode | Approved; five advertised formats, managed import/hash/metadata/cancellation. |
| 3C UI | Implemented; functional Soundboard and Library. |
| 3D Integration/reliability | Soundboard acceptance paused per user priority shift to Virtual Mic MVP. |
| Virtual Mic MVP + Independent Soundboard Output Routing | **Implemented & Physically Verified** (108 tests passing + UIA + Discord/VB-CABLE routing verified). |
| Windows Desktop Release | **Implemented & Upgraded (`1.1.0`)**: self-contained `win-x64` Release publish (`artifacts/publish/win-x64`), `SoundForge.ico` branding (`Version` `1.1.0`, `FileVersion`/`AssemblyVersion` `1.1.0.0`), Inno Setup 6 per-user installer ([installer/SoundForge.iss](../installer/SoundForge.iss) -> `artifacts/installer/SoundForge-Setup-1.1.0-win-x64.exe`), verified in-place upgrade over `1.0.0` at `%LocalAppData%\Programs\SoundForge\SoundForge.App.exe`, Start Menu & Desktop shortcuts intact, and `%LocalAppData%\SoundForge\` preserved with SQLite `v2→v5` migration. |
| Milestone 1: Per-Sound Pitch & Playback Speed | **Implemented & Verified** (124 tests passing + WPF UIA control check). Independent `PlaybackSpeed` (`0.5×–2.0×`) and `PitchSemitones` (`-12..+12`) persisted per sound in SQLite (Migration 3), processed off-callback via `AudioClipProcessor` (`SmbPitchShifter` + `WdlResampler`), exposed in `AudioLibraryView` (sliders, readouts, reset, preview, save) and `SoundboardView`. |
| Audio Effects Stage 1: Reverb & Echo/Delay | **Implemented & Verified** (133 tests passing + responsive WPF UIA verification). Independent `SoundAudioEffects` persisted per sound in SQLite (Migration 4), off-callback NAudio `DelayEffect` + `FdnReverbEffect` with tail handling & bounds, Reverb (`Small Room`, `Large Room`, `Hall`, `Cathedral`) & Echo/Delay presets, live preview, and independent resets in `AudioLibraryView`. |
| Audio Effects Stage 2: Distortion & Saturation | **Implemented & Verified** (145 tests passing). Five independent types (`Soft Clip`, `Hard Clip`, `Overdrive`, `Saturation`, `Bitcrusher`) persisted in SQLite (Migration 5), off-callback NAudio `SaturationEffect` & `BitCrusherEffect` inserted before Delay/Reverb, presets, conditional Bitcrusher controls, live preview, Soundboard badges, and independent reset. |
| UI Improvement Task 1: Checkbox & Toggle States | **Implemented & Verified** (145 tests + live off-hover pixel/UIA checks across `960×640`, `1280×720`, and desktop bounds). Custom dark `CheckBox`, `ToggleSwitchCheckBoxStyle`, `RadioButton`, `ToggleButton`, and `SegmentedOptionStyle` states with distinct ON/OFF/Hover/Focus/Disabled styling. |
| Retro Arcade UI + Dual Theme System | **Implemented & Verified**: complete redesign around **SOUNDFORGE // RETRO ARCADE AUDIO CONSOLE** with live **Dark Mode (*Arcade After Hours*) / Light Mode (*Arcade Day Shift*)** switching via [Theme.Dark.xaml](../src/SoundForge.App/Resources/Theme.Dark.xaml), [Theme.Light.xaml](../src/SoundForge.App/Resources/Theme.Light.xaml), [SharedStyles.xaml](../src/SoundForge.App/Resources/SharedStyles.xaml), and [ThemeManager.cs](../src/SoundForge.App/Services/ThemeManager.cs). Theme choice (`AppTheme` on `AppSettings`, defaulting to `Dark` cleanly for new installs and legacy `settings.json` upgrades) persists across restarts without resetting navigation, active playbacks, sample selection, or audio routing. |
| Release 1.2.0 (Single-EXE + Option A VB-CABLE UX) | **Released (`v1.2.0` – Retro Arcade Edition)**: Release `win-x64` self-contained single-file publish (`PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, 0 single-file warnings -> `artifacts/publish/win-x64/SoundForge.App.exe`) packaged via Inno Setup 6 ([installer/SoundForge.iss](../installer/SoundForge.iss) -> `artifacts/installer/SoundForge-Setup-1.2.0-win-x64.exe`). Added missing-VB-CABLE detection, `OpenVbCableWebsiteCommand` (`https://www.vb-cable.com/`), and `UsePhysicalOnlyOutputCommand` without bundling VB-CABLE. Passed **149/149** Release tests, isolated `DOTNET_MULTILEVEL_LOOKUP=0` single-file runtime isolation check, and live `1.1.0 -> 1.2.0` upgrade preserving real `%LocalAppData%\SoundForge\` DB/library/settings. Clean Windows VM verification was not performed (waived by user for `1.2.0`). |
| Audio Effects Stage 3 (EQ/Filters) / Hotkeys | Not started. |

Complete Phase 3D first, using an isolated profile:

1. Import all five formats through actual WPF picker; verify library record, managed file and playback per format.
2. UI test duplicate, invalid/corrupt/unsupported and partial multi-file outcomes.
3. Test real Explorer drag/drop (single/multi/duplicate/unsupported/invalid); if automation cannot produce genuine drag, document and request user manual check.
4. Exercise complete Category and SoundSet create/rename/assign/membership/remove/delete workflows through WPF.
5. Import/organize/change volume/select filter, close/relaunch with same profile; verify persisted library/organization/volume/filter and actual renderer Ready restoration.
6. Test managed-file deletion then live reconciliation/removal; test source deletion/rename independence in isolated profile.
7. Physical endpoint removal/reconnect only with a safe recovery route. Add loopback measurements if practical; distinguish loopback from listening.
8. Run restore/build/test and native Windows checks after final edits; update existing docs and this handoff with evidence. Report and STOP. **Wait for explicit authorization before Phase 4.**

Phase 4, when authorized: physical microphone capture + soundboard into one mixer → VB-CABLE **CABLE Input** (render endpoint); receiving apps choose **CABLE Output** (record endpoint). User has installed the x64 VB-CABLE driver. Detect/document it; never install/bundle it. Add bounded buffers, independent gains/mutes, drift handling, diagnostics, recovery, opt-in physical monitoring and actual receiving-app tests. Follow latency plan/thresholds in `docs/AUDIO_ROUTING.md`. Phase 5 pitch/tempo/effects, Phase 6 RegisterHotKey, Phase 7 release come later. Never implement phases in advance.

## 12. Required incoming-agent workflow and prohibitions

Read `AGENTS.md`, this handoff, then `docs/ARCHITECTURE.md`, `docs/DEVELOPMENT.md`, `docs/AUDIO_ROUTING.md`, `docs/ROADMAP.md`; inspect relevant code and tests. Check workspace status and pending changes if Git exists. This inspected `SoundForge/` folder currently has **no `.git` directory**; do not initialize one without permission. The parent workspace may have unrelated content.

Identify the explicitly authorized task, reuse existing components, plan targeted edits and tests, preserve user work, then validate on native Windows. Update documentation if behavior/status changes. Do not overwrite source/library data or silently lose migration data. Do not hardcode endpoint IDs, use indexes, add an independent playback engine, add an Infrastructure→Audio reference, leak NAudio into Core, touch WPF from audio callbacks, decode/read disk in callback, suppress warnings, swallow exceptions, force-kill processes, or claim format/hardware/UI behavior without evidence. Stop at phase boundaries.

## 13. Document reconciliation and known documentation differences

The existing `ARCHITECTURE.md`, `DEVELOPMENT.md`, `AUDIO_ROUTING.md` and `ROADMAP.md` are retained; this file complements rather than replaces them. Some phase notes in DEVELOPMENT/ROADMAP report older snapshots (27/37/41/45/46 tests and earlier UI coverage). Those are historical, not current; latest verified baseline is the 56-test run recorded above and in the later targeted stabilization note in ROADMAP. Earlier architecture text names future capture/routing/DSP abstractions and folders; the actual Audio source currently contains `Devices/` and `Playback/` only. Treat unimplemented Phase 4–7 items as plans, not existing code. Phase 3D remains partial despite the latest fixes/tests. Never infer completion from an older status paragraph; verify current source and rerun the suite.
