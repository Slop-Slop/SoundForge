# Development guide

## Current status

Phases 1, 2, 3A, 3B and 3C are complete. The Soundboard and Audio Library WPF pages use the existing library, organization and playback services. Microphone routing, DSP and global hotkeys remain later-phase work and are not implemented.

## Required Windows development environment

- Windows 10/11 64-bit, with a supported .NET 10 SDK.
- Visual Studio 2026 (or another Windows-capable .NET development setup) with the Desktop development with .NET workload, including WPF build tools.
- Git and a current NuGet client.
- VB-CABLE installed manually only when running Phase 4 hardware validation.

Validation for Phase 3B used native Windows 11, .NET SDK 10.0.400 and Windows Media Foundation. This environment can build and run WPF and Media Foundation codec tests; physical speaker/headphone checks remain separate manual tests.

## Build and test commands

Run from `SoundForge/` on Windows:

```powershell
dotnet restore SoundForge.sln
dotnet build SoundForge.sln --configuration Debug
dotnet test SoundForge.sln --configuration Debug
dotnet run --project src/SoundForge.App/SoundForge.App.csproj
```

`global.json` pins the .NET 10 feature band and selects Microsoft.Testing.Platform for `dotnet test`, as required by the xUnit v3 test projects on the .NET 10 SDK.

CI/release builds will treat compiler warnings as review items, not suppress them. Formatters and analyzers must not rewrite source as part of verification commands unless explicitly requested.

## Engineering rules

- Target `net10.0-windows`, x64; persist audio endpoint IDs and do not use device list positions.
- The real-time render path must not do disk I/O, SQLite work, synchronous logging, UI dispatch, or expensive decoding/DSP.
- Native/audio resources must have deterministic ownership and disposal; repeated playback and device reconnects must not leak handles or buffers.
- Imported media remains intact. Validation failures identify the file and reason where available.
- Add packages only after verifying maintenance, framework compatibility, and license; update `ARCHITECTURE.md` and third-party notices at the same time. `NAudio.Vorbis` 3.0.0 is MIT-licensed, targets .NET 9+, depends on NAudio 3/NVorbis 0.10.5, and has no native runtime requirement.
- Keep audio behavior behind interfaces that can be tested with deterministic sample providers and fake device services.

## Test strategy

| Layer | Automated focus | Hardware/manual focus |
| --- | --- | --- |
| Core | metadata, validation, categories, settings, hotkey conflicts | n/a |
| Audio | gain, limiter, concurrent mixing, source rate/channel conversion, WAV/MP3/FLAC/Ogg Vorbis/M4A decode, corrupted/unsupported input | output quality, endpoint loss, long sessions |
| Infrastructure | SQLite migrations, transactions, staged copy, source preservation, hash duplicates, concurrent/partial imports, cancellation and decode validation | LocalAppData permissions/upgrades |
| App | `SoundForge.App.Tests`: deterministic view-model commands, page navigation, settings/load failures against fakes | launch, resize, keyboard/accessibility, visual hierarchy, responsive UI |
| Routing | fake endpoint/device-state behavior | VB-CABLE and Discord/Meet/Zoom/OBS end-to-end |

Every phase reports changed files, architecture decisions, exact build/test commands and results, known issues, acceptance criteria, and manual test instructions. A phase is not complete when a relevant test fails or could not be run without being clearly documented.

Windows Media Foundation format tests generate MP3, FLAC and AAC/M4A from synthetic PCM at test time. Ogg Vorbis tests use generated sine-tone fixtures from the NAudio.Vorbis test corpus; fixture provenance is recorded in `tests/SoundForge.Audio.Tests/Fixtures/README.md`. Tests do not silently skip if a Windows encoder or decoder is unavailable.

Phase 4 additionally records the impulse-correlation latency measurements and thresholds in `AUDIO_ROUTING.md`; requested device latency alone is not evidence of routing latency.

## Data locations and privacy

- Settings: `%LocalAppData%\\SoundForge\\settings.json`
- Database: `%LocalAppData%\\SoundForge\\soundforge.db`
- Managed library: `%LocalAppData%\\SoundForge\\Library\\`
- Logs: `%LocalAppData%\\SoundForge\\Logs\\`

For isolated acceptance runs, set `SOUNDFORGE_DATA_ROOT` before launching. The UIA harness creates a unique `%TEMP%\\SoundForge-Acceptance-Test-{guid}` root. Settings, SQLite, logs, and managed audio resolve under that root; without the variable, the normal LocalAppData location is unchanged.

SoundForge is offline by design. It contains no telemetry, account requirement, or normal-operation network dependency.

## Phase 2 manual playback checks

The Phase 2 test UI can select an active physical playback endpoint, play a WAV, and start additional instances. Verify independent stop/pause/resume and clip/master gains. Listen for flattened peaks (distortion), discontinuities (clicks), and gaps (dropouts); unsupported, empty, missing, incorrectly named, and corrupted files should surface decoder errors. Repeat play/stop cycles while monitoring Task Manager handle growth.

Phase 3A organization tests use temporary SQLite databases and generated rows. They cover category uniqueness and uncategorization, SoundSet membership idempotence and preservation. Migration 2 renames the prior collection tables while retaining records and memberships. Phase 3B adds decoder tests against all five supported formats, source metadata and sample conversion, generated invalid/corrupt inputs, plus import tests for managed copies, source preservation, duplicates, concurrency, partial failure and cancellation. Existing library metadata schema required no additional migration in Phase 3B.

## Phase 3C visual direction and manual review

All four images under `references/` were inspected. The selected design combines the dark tiled sound grid and purple accent from the 234751 and 170745 references, the quieter professional desktop spacing from 170852, and the explicit All Sounds / Uncategorized / Categories / SoundSets rail from the SoundForge wireframe (171005). The result uses charcoal surfaces, violet selected/playing states, rounded sound tiles, compact metadata and a bottom active-playback area. Teal from one reference was not carried into the theme so playing/selected feedback stays consistent. No supplied logos or third-party branding are used.

The WPF Soundboard and Audio Library use shared resources in `Resources/Theme.xaml`, with no added UI framework. Search, file import, category/SoundSet selection, playback and editing are bound to the existing Core services and Phase 2 engine. The Soundboard's 180 ms dispatcher refresh reflects actual engine instances and is stopped/unsubscribed on close. Shutdown cancels and awaits an active import before the host is disposed.

Final Windows validation used SDK 10.0.400: restore succeeded, Debug build succeeded with 0 warnings and 0 errors, and `dotnet test SoundForge.sln --configuration Debug` passed all 37 tests (0 failed, 0 skipped). The App test project contains 12 tests, including 10 new Phase 3C ViewModel tests.

The Phase 3C stabilization pass reproduced and fixed a Soundboard navigation crash: WPF attempted a TwoWay binding to read-only `SoundTileViewModel.DurationText` (and `Format`) while realizing the tile template. Both `Run.Text` bindings now explicitly use `Mode=OneWay`. A later visual correction gave category and SoundSet filters explicit item templates; the temporary `DisplayMemberPath` plus `ItemTemplate` combination caused a startup `XamlParseException` and was removed before final validation. The final launch succeeds.

The final Windows UI Automation pass repeated navigation through all four sections twice, invoked Stop All, opened/cancelled the Add Sounds picker, set/cleared library search, opened/closed both filter dropdowns, resized the window, and closed cleanly. Screenshots were captured to `%TEMP%\\SoundForge-Stability`. The Windows desktop reported 1200x800 at its smallest requested size and clipped the 1920x1080 capture to the available desktop, so those captures do not establish visual inspection at all three physical display sizes. Navigation and these controls passed; this pass did not import/delete user library content or claim physical playback verification.

Native validation on .NET SDK 10.0.400 after the final source change: restore succeeded; Debug build succeeded with 0 warnings and 0 errors; all 41 tests passed (0 failed, 0 skipped). The final successful UIA run shut the application down cleanly. Earlier failed harness runs are retained in the local log; the last launch produced no unhandled exception or binding warning.

## Device refresh, managed-file integrity, and shutdown checks

The endpoint picker uses the friendly display name and keeps the endpoint ID as its `SelectedValue`. Duplicate names get a short suffix. Refresh re-enumerates active Windows endpoints; it updates names and membership on the UI dispatcher without reinitializing the active renderer. A vanished configured endpoint enters `DeviceMissing` and does not choose a replacement. Enumeration failures are shown while preserving the previous selection/list.

Use the Audio Library **Refresh library** command to reload metadata and organization filters and check every managed relative path. Missing, inaccessible, empty, and invalid managed copies are marked unavailable without deleting or mutating data; their soundboard tiles are disabled. The Audio Library offers removal of an unavailable record. Original source paths are not used for playback; the integration test removes the source after import and verifies that the managed copy remains valid.

The normal close path stops the playback timer, cancels/awaits import, blocks new playback, stops the engine, persists settings, and stops/disposes the singleton host before closing the WPF window. Shutdown is idempotent and bounded. To repeat the native process test safely, run `tests/ManualWindowsShutdownAcceptance.ps1` with a fresh temporary `-DataRoot` and the isolated build output. The script generates a 20-second PCM WAV, waits until the renderer is `Ready`, imports it through the file picker, invokes its Soundboard tile, confirms an active `Playing` row, closes the window normally, and checks that both the app and `dotnet run` process exit. It never force-kills a process. The final Windows run completed in 362 ms with playback active. A failed automation attempt may leave the test app open; close it through the window before rerunning.

Final native Windows validation for the device/library/shutdown fixes: SDK 10.0.400 restore succeeded; build succeeded with 0 warnings and 0 errors; all 56 tests passed (0 failed, 0 skipped). UI Automation reported friendly output entries `CABLE Input (VB-Audio Virtual Cable)`, `Speakers (Realtek(R) Audio)`, and `CABLE In 16ch (VB-Audio Virtual Cable)` and renderer state `Ready`; it refreshed endpoints without losing readiness, created/renamed a category, invoked Refresh library, and exercised repeated navigation, Stop All, file-picker cancellation, library search/filters, resize requests, and normal close. Actual endpoint rename/hot-plug, removal of a managed test file and reconciliation in the live UI, multi-format UI imports, and source deletion via Explorer were not exercised. Screenshots at the actual 1200x800 window size showed the dark page surfaces and the shortened Audio Library headings without clipping; at 1280x800 the layout remained readable. The 1920x1080 window capture extended beyond the 1200x800 desktop and was not fully visually validated. The active-playback shutdown test establishes process exit while the tile reported Playing and renderer Ready, not audible output or loopback signal quality.

For a manual Windows pass, run the app and check: opening to Soundboard; browse import and drag/drop of supported files; duplicate and invalid-file summaries; category and SoundSet creation/selection and assignment; search combined with each filter; simultaneous and repeated playback; instance pause/resume/stop and Stop All; sound rename/volume/delete; restart persistence; and resize down to the 960 × 640 minimum. Confirm deleted sounds stop active instances and original imported files remain present. The automated App tests use fake services/engine and cover filters, edits, imports, categories/SoundSets, repeated instances, per-instance volume, completion snapshots and Stop All without hardware.

## Phase 3D integration pass

Final native Windows validation after the acceptance changes: restore succeeded; Debug build succeeded with 0 warnings/errors; 45 tests passed (0 failed, 0 skipped). The cross-layer test imports generated PCM through SQLite and managed storage, retrieves metadata, resolves and decodes the managed copy, exercises category/SoundSet relationships, and passes the stored path and persisted gain into the playback engine with a fake output session. It verifies nonzero rendered samples, individual stop, and Stop All. Two engine regression tests cover endpoint disappearance and a candidate renderer throwing during startup; failed candidate startup is disposed without replacing the prior session.

The final UI Automation run launched the actual app, navigated all four sections twice, invoked Stop All, opened/cancelled the importer, changed search, opened/closed category and SoundSet filters, resized and exited cleanly. The settings file retained an output endpoint ID after launch. This confirms app startup and persisted endpoint data, but does not prove renderer restoration, endpoint identity/friendly name, media import in the UI, drag/drop, or physical output. The desktop work area was 1200x800: a 960x640 request resolved to 1200x800, 1280x720 to 1280x800, and the 1920x1080 screenshot exceeded the visible work area. Do not count the latter as fully visually inspected.

Not performed in this pass: UI-driven WAV/MP3/FLAC/OGG/M4A import matrix, category/SoundSet CRUD walkthrough, restart library-content verification, physical device removal/reconnection, WASAPI loopback, genuine drag-and-drop automation, and a new physical listening session. The isolated UIA run did verify live `Ready` output state after startup with a blank profile, navigation, picker cancellation, search/filter controls, and clean shutdown. Screenshot inspection at 1200x800 showed consistent dark surfaces and readable text with no obvious overlap; 1920x1080 remains outside the available work area. The user previously confirmed basic playback manually; this pass did not repeat listening. Long files are decoded into complete float buffers per active clip, so memory use scales with duration and concurrent clips; streaming playback remains a known limitation.

## Windows Desktop Release & Installer

SoundForge packages a self-contained Windows x64 (`win-x64`, .NET 10) desktop build without altering the Debug development workflow:

```powershell
dotnet publish src\SoundForge.App\SoundForge.App.csproj -c Release -r win-x64 --self-contained true -o artifacts\publish\win-x64
```

Standard (non-single-file) self-contained deployment is used so WPF native libraries (`PresentationNative_cor3.dll`, `wpfgfx_cor3.dll`), `SQLitePCLRaw` (`e_sqlite3.dll`), and NAudio/NVorbis assemblies sit cleanly beside `SoundForge.App.exe` without single-file extraction caveats.

The per-user installer uses **Inno Setup 6** ([installer/SoundForge.iss](../installer/SoundForge.iss)):

```powershell
& "$env:LocalAppData\Programs\Inno Setup 6\ISCC.exe" installer\SoundForge.iss
```

- **Current Release Version:** `1.2.0` (Assembly/File version `1.2.0.0`, preserving existing Inno Setup `AppId` for seamless in-place upgrades over `1.0.0` / `1.1.0`)
- **Single-File Self-Contained Publish:** `dotnet publish src\SoundForge.App\SoundForge.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugSymbols=false -p:DebugType=none -p:PublishTrimmed=false -p:PublishAot=false -p:EnableSingleFileAnalyzer=true -o artifacts\publish\win-x64` (emits single self-contained `SoundForge.App.exe`, 0 single-file compatibility warnings).
- **Installer Output:** `artifacts\installer\SoundForge-Setup-1.2.0-win-x64.exe` (single primary downloadable asset; see GitHub Release `v1.2.0` notes for exact SHA-256 and byte size).
- **Install directory:** `%LocalAppData%\Programs\SoundForge\SoundForge.App.exe` (`PrivilegesRequired=lowest`, no elevation needed; `[InstallDelete]` cleans legacy loose `1.x` `.dll`/`.json`/locale files on upgrade while leaving `unins000.*` and `%LocalAppData%\SoundForge\` untouched).
- **Optional VB-CABLE Dependency (Option A):** VB-CABLE is not bundled or redistributed; when missing, `AudioSetupViewModel`/`AudioSetupView` report the missing driver (`IsVirtualCableMissing`), preserve existing saved/physical device behavior, provide `Use Physical Only` (`UsePhysicalOnlyOutputCommand`), and provide a direct button to open `https://www.vb-cable.com/` (`OpenVbCableWebsiteCommand`).
- **Upgrade workflow:** Run `SoundForge-Setup-1.2.0-win-x64.exe` directly over `1.1.0` without uninstalling first; `%LocalAppData%\SoundForge\` (`settings.json`, `soundforge.db`, `Library\`, `Logs\`) is preserved and `AppTheme.Dark` applies cleanly without disturbing device IDs or routing modes.
- **Shortcuts:** Start Menu (`SoundForge`) and optional Desktop shortcut (`SoundForge`).
- **User data separation:** `%LocalAppData%\SoundForge\` (`settings.json`, `soundforge.db`, `Library\`, `Logs\`) is never touched or deleted by install, in-place upgrade, or uninstall.
- **First-run safety:** Startup creates required data subdirectories automatically; `AudioSetupViewModel` leaves Virtual Output unselected if VB-CABLE is missing (never falling back to physical speakers) and reports unavailable saved endpoints instead of selecting arbitrary replacements.
- **Per-Sound Pitch & Playback Speed:** Implemented in `SoundForge.Core` (`SoundProcessingDefaults`, `Sound`, `ISoundLibrary`), `SoundForge.Infrastructure` (SQLite Migration 3 + `SqliteSoundLibrary`), `SoundForge.Audio` (`AudioClipProcessor` using NAudio `SmbPitchShifter` + `WdlResampler` off-callback, wired into `AudioPlaybackEngine.PlayAsync`), and `SoundForge.App` (`AudioLibraryViewModel`/`AudioLibraryView` speed/pitch sliders, numerical values, per-control & combined reset, live preview, save, plus `SoundboardViewModel`/`SoundboardView` modified tile badges, `FX` shortcut, and Now Playing labels).
- **Audio Effects Stage 1 (Reverb & Echo/Delay):** Implemented in `SoundForge.Core` (`SoundAudioEffects`, `ReverbPreset`, `DelayPreset`, `ISoundLibrary`), `SoundForge.Infrastructure` (SQLite Migration 4 adding 8 effect columns with disabled defaults), `SoundForge.Audio` (`AudioClipProcessor` extending the off-callback chain with NAudio `DelayEffect` + `FdnReverbEffect`, 8 s tail cap, silence trim, cosine fade-out), and `SoundForge.App` (`AudioLibraryViewModel`/`AudioLibraryView` responsive Reverb & Echo/Delay controls, presets, per-effect & combined resets, live preview, and save).
- **Audio Effects Stage 2 (Distortion & Saturation):** Implemented in `SoundForge.Core` (`DistortionType`, `DistortionPreset`, 6 new parameters on `SoundAudioEffects`), `SoundForge.Infrastructure` (SQLite Migration 5 adding distortion/bitcrusher columns with disabled defaults), `SoundForge.Audio` (`AudioClipProcessor.ApplyDistortion` inserted before Echo/Delay and Reverb using NAudio `SaturationEffect` and `BitCrusherEffect`), and `SoundForge.App` (`AudioLibraryViewModel`/`AudioLibraryView` responsive Distortion/Saturation card with conditional Bitcrusher sliders, presets, live preview, independent `Reset distortion` button, and Soundboard badges).
- **UI Improvement Task 1 (Checkbox & Toggle States):** Centralized custom dark charcoal/purple `CheckBox`, `ToggleSwitchCheckBoxStyle`, `RadioButton`, and `ToggleButton` templates in [Theme.xaml](../src/SoundForge.App/Resources/Theme.xaml), refined `SegmentedOptionStyle` in `AudioSetupView.xaml`, applied `ToggleSwitchCheckBoxStyle` cleanly to Effect `Enable` switches in `AudioLibraryView.xaml`, and ensured `AudioLibraryViewModel.RefreshAsync()` populates `SoundSetMemberships` automatically upon selection refresh.
- **Retro Arcade Audio Console UI + Dual-Theme System:** Implemented the **SOUNDFORGE // RETRO ARCADE AUDIO CONSOLE** redesign and runtime Dark/Light theme switching without altering audio, routing, persistence, or ViewModel business logic:
  - **Separate Theme Dictionaries & Dynamic Styling:** Split palettes into [Theme.Dark.xaml](../src/SoundForge.App/Resources/Theme.Dark.xaml) (*Arcade After Hours*) and [Theme.Light.xaml](../src/SoundForge.App/Resources/Theme.Light.xaml) (*Arcade Day Shift*) paired with [SharedStyles.xaml](../src/SoundForge.App/Resources/SharedStyles.xaml) (`Segoe UI Variable` / `Bahnschrift` / `Consolas` font hierarchy, hardware bevel buttons/sliders/switches/DataGrid/menus/tooltips via `DynamicResource`) and [ThemeManager.cs](../src/SoundForge.App/Services/ThemeManager.cs).
  - **Persistence & Immediate Switching:** Added [AppTheme.cs](../src/SoundForge.Core/Models/AppTheme.cs) and `AppSettings.Theme` (defaulting first launch and migrated settings to `AppTheme.Dark`), persisted safely alongside existing window/device settings via `MainWindowViewModel.ToggleThemeCommand` / `SetThemeCommand`, accessible both from the global header toggle in [MainWindow.xaml](../src/SoundForge.App/MainWindow.xaml) and **01 // Console Appearance** in [SettingsView.xaml](../src/SoundForge.App/Views/SettingsView.xaml).
  - **Console Views:** Redesigned [SoundboardView.xaml](../src/SoundForge.App/Views/SoundboardView.xaml) (responsive [AdaptivePadPanel.cs](../src/SoundForge.App/Controls/AdaptivePadPanel.cs) tactile numbered pads `#01..`, category swatches, live playing LEDs, compact Now Playing bus), [AudioLibraryView.xaml](../src/SoundForge.App/Views/AudioLibraryView.xaml) (sample inventory browser + hardware rack modules `01..06`), and [AudioSetupView.xaml](../src/SoundForge.App/Views/AudioSetupView.xaml) (Signal Command Centre audio path diagram + routing selector).
- **Latest validation baseline:** Release & Debug builds **0 warnings / 0 errors**; `dotnet test SoundForge.sln -c Release` passed **149/149** tests (0 skipped, including missing-VB-CABLE detection, `OpenVbCableWebsite`, `UsePhysicalOnlyOutput`, Dark/Light theme normalization, JSON persistence, and ViewModel preservation tests); single-file `SoundForge.App.exe` verified with `DOTNET_MULTILEVEL_LOOKUP=0` + empty `DOTNET_ROOT` (0 shared `.NET` DLLs loaded); `1.1.0 -> 1.2.0` upgrade on the Windows development machine preserved real `%LocalAppData%\SoundForge\` DB/library/settings (`VirtualOnly`, endpoint IDs, `masterVirtualVolume`) and passed installed-exe playback, Bitcrusher DSP, Dark/Light switching, restart persistence, and routing checks. Clean Windows VM verification was not performed (waived for `1.2.0`).
