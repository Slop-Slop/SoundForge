# SoundForge architecture

## Scope and platform

SoundForge is an offline, 64-bit Windows 10/11 soundboard. The target is `net10.0-windows`, using WPF for its desktop UI. It is deliberately a Windows application: WPF, WASAPI capture/render, endpoint notifications, and Windows global hotkeys are core requirements.

The repository root also contains an unrelated web project. All SoundForge files live beneath `SoundForge/` and must not modify that project.

## Solution layout

```text
SoundForge/
  SoundForge.sln                         # introduced in Phase 1
  Directory.Build.props                  # introduced in Phase 1
  Directory.Packages.props               # introduced in Phase 1
  src/
    SoundForge.App/                      # WPF views, view models, theme, composition root
    SoundForge.Core/                     # domain models, use cases, interfaces
    SoundForge.Audio/                    # devices, capture, decoding, mixing, routing, DSP adapters
    SoundForge.Infrastructure/           # SQLite, file store, JSON settings, logging sinks
  tests/
    SoundForge.Core.Tests/
    SoundForge.Audio.Tests/              # introduced in Phase 2 with audio behavior
    SoundForge.Infrastructure.Tests/
    SoundForge.App.Tests/                # View-model/navigation tests; no WPF renderer tests
  docs/
```

Project references flow only toward lower-level concerns:

```mermaid
flowchart LR
  App[SoundForge.App\nWPF + ViewModels] --> Core[SoundForge.Core\nmodels + interfaces]
  App --> Audio[SoundForge.Audio\nWASAPI + mixer]
  App --> Infra[SoundForge.Infrastructure\nSQLite + file store]
  Audio --> Core
  Infra --> Core
  CoreTests[Core tests] --> Core
  AudioTests[Audio tests, Phase 2+] --> Audio
  InfraTests[Infrastructure tests] --> Infra
  AppTests[App tests] --> App
```

`Core` must contain no WPF, NAudio, SQLite, or P/Invoke references. `App` owns UI-thread concerns only. `SoundForge.App.Tests` tests view-model state, commands, and navigation against fakes; it does not attempt to automate WPF rendering/layout. Window rendering, resize behavior, keyboard navigation, and accessibility remain deliberate manual acceptance checks. Audio devices and all resources with native handles are owned by `Audio` services and disposed through controlled application shutdown.

## Application composition

Phase 1 will compose services with `Microsoft.Extensions.DependencyInjection` and use `Microsoft.Extensions.Logging`. View models use `CommunityToolkit.Mvvm`; views remain thin XAML bindings and commands. The app creates a host at startup, starts long-lived services asynchronously, and shuts them down before disposing the service provider.

Settings are a small JSON document under `%LocalAppData%\\SoundForge`; the sound library database and managed audio files live below that same application-owned root. User-selected source audio is copied, never renamed, modified, or deleted in place.

## Audio design

The audio engine is independent of WPF and exposes application-oriented commands such as play, stop, stop-all, device selection, and gain/mute changes. It has one render pipeline rather than an output device per clip.

```mermaid
flowchart LR
  Files[Managed audio files] --> Decode[Worker decoding / prepared sources]
  Decode --> Clips[Concurrent clip sources]
  Mic[Physical microphone\nWASAPI capture] --> Convert[Convert/resample\nto 48 kHz stereo float]
  Convert --> MicBuffer[Bounded microphone buffer]
  Clips --> Mix[Central mixer]
  MicBuffer --> Mix
  Mix --> Gain[Source gains, mute, limiter]
  Gain --> Cable[CABLE Input\nWASAPI render]
  Gain -. opt-in mirror .-> Monitor[Selected physical monitor output]
  Cable --> CableOut[CABLE Output\nselected by Discord/Meet/Zoom/OBS]
```

The internal working format is 48 kHz, stereo, IEEE floating point. Device boundaries negotiate their supported format, with conversion at the boundaries. Decoding, file access, database access, UI dispatch, and expensive DSP are prohibited from the render callback. Active sources are mixed centrally; a conservative limiter/headroom policy protects the device stream from clipping.

### Phase 2 playback implementation

`IAudioPlaybackEngine` is the application-facing boundary. `AudioFileDecoder` decodes and validates on worker tasks, converts supported mono/multichannel inputs to stereo, resamples to 48 kHz, and returns float samples to `RealtimeMixer`. The engine buffers decoded clips before playback; that is the existing clip source model. Inspection uses the same decoder and conversion pipeline but discards each decoded block after validating it, so importing a large file does not retain the complete decoded sample array. The callback owns mixer state: control calls enqueue lock-free commands, then each callback drains commands, mixes active source buffers, applies per-clip/master gain, clamps output to `[-1, 1]`, and queues completion notifications. It never reads files, logs, dispatches UI work, or takes a blocking lock.

`WasapiOutputDeviceService` enumerates active render endpoints by endpoint ID and creates one shared-mode `WasapiPlayer` around the persistent mixer. Selecting a missing device throws a visible error and does not fall back to another endpoint.

### Phase 3B decoding and imports

The `IAudioDecoder` implementation in Audio is shared by playback and the Core `IAudioFileInspector` contract. It checks file signatures against the declared extension, opens one of the format-specific readers, validates decoded samples and metadata, converts channel/sample-rate boundaries to 48 kHz stereo float, and disposes the reader on both success and failure. Supported formats in this Windows build are PCM/float WAV, MP3, FLAC, Ogg Vorbis, and AAC audio in M4A containers. The MP3/FLAC/M4A paths use NAudio's Windows Media Foundation reader and the codecs available on Windows; Ogg Vorbis uses the managed NAudio.Vorbis/NVorbis decoder. It does not rely on a bundled native codec binary or require network access at runtime.

The managed importer streams source bytes to a unique file in `Library/.staging`, hashes the staged copy with SHA-256, validates and decodes it through `IAudioFileInspector` without retaining all decoded samples, checks the database for duplicates, moves the staged copy to a unique final name, then inserts its metadata in a SQLite transaction. A uniqueness constraint on the content hash resolves concurrent identical imports; the losing staged/final copy is removed and the existing sound ID is reported. Each file in a multi-file operation is isolated so a bad or missing item does not discard completed imports. Cancellation cleans up the in-progress staged copy while committed earlier items remain. Original files are opened read-only and never renamed, modified, or deleted. No schema change was needed for Phase 3B because the existing sound schema already stores format, duration, source sample rate, channels, file size, source name and SHA-256.

The compressed Windows readers depend on Media Foundation codec availability in the Windows installation; a file that cannot be opened by that host is rejected with a decode error and is not added to the library. Ogg Vorbis decoding is managed and does not have that OS codec dependency. The Phase 2 playback engine intentionally retains a complete decoded float buffer per active clip, so very long clips can require substantial memory during playback even though import inspection is bounded-memory.

### Phase 3A organization persistence

`ISoundOrganizationService` is a Core application contract implemented by `SqliteSoundOrganizationService` in Infrastructure. Categories use `Sounds.CategoryId` with `ON DELETE SET NULL`. Sound sets use a `SoundSets` table and `SoundSetSounds` many-to-many table with cascading membership cleanup. Migration 2 renames the original `Collections` and `SoundCollections` tables and their relationship column in a transaction, preserving existing IDs and data.

### Phase 3C desktop library UI

The WPF `MainWindow` hosts the four navigation sections and binds dedicated `SoundboardView` and `AudioLibraryView` controls to `SoundboardViewModel` and `AudioLibraryViewModel`. These view models call `ISoundLibrary` and `ISoundOrganizationService`; neither contains SQL or managed-file implementation logic. The Soundboard resolves managed relative paths through `ManagedAudioStore` and invokes the existing `IAudioPlaybackEngine`, preserving the single central mixer. Library playback uses the same engine.

Category selection and SoundSet selection are distinct filters. Search text is passed together with the chosen category or set ID to the existing search operation; Uncategorized is filtered by the nullable category ID. Category and set management uses stable IDs. The library page exposes persisted rename/volume/category and many-to-many set membership actions. Delete confirmation is in the view; the view model stops active instances for that managed file before calling the library delete operation.

Playback status is projected from engine snapshots by a WPF `DispatcherTimer` at 180 ms. Playback instances are keyed by engine GUID, so repeated playback creates distinct rows. Completion and stop naturally disappear from the next snapshot; pause/resume/stop/instance gain commands target only that ID. Stop All refreshes the projection immediately. No audio callback touches WPF objects. Import runs through the existing multi-file library method with UI-context progress reporting; each result and final counts/errors are surfaced. Drag/drop handlers mark the routed event handled so a single drop cannot trigger a second import at the window level. Closing cancels and awaits an active import, stops the timer, persists window/selection settings, then disposes the view model and host.

The dark violet theme and shared control styles live in App resources. The design synthesizes the supplied visual references: navigation rail and tile grid, purple selected/playing states, moderate round corners, clear metadata hierarchy, and an active-playback strip. It does not introduce a UI package or reuse reference branding.

### Phase 3C stabilization

The first native interaction pass exposed a WPF template crash when sound tiles were created: `TextBlock` `Run.Text` bindings to read-only `DurationText` and `Format` properties defaulted to two-way behavior. Both bindings now explicitly use `Mode=OneWay`. The logged exception was a `XamlParseException` wrapping `InvalidOperationException` (“A TwoWay or OneWayToSource binding cannot work on the read-only property 'DurationText'”); its stack entered sound-tile item-template layout after navigating to Soundboard.

The app composition root installs a local rolling-by-day logger at `%LocalAppData%\\SoundForge\\Logs\\`, traces WPF binding warnings, and records Dispatcher, unobserved-task and AppDomain failures with full exception data. Recoverable operation errors continue to be logged by the affected view model and displayed in that page. Global handlers do not mark dispatcher failures handled. Window timers, view-model event subscriptions and active imports are stopped/awaited at shutdown.

All WPF pages and root surfaces use the shared charcoal/violet palette in `Resources/Theme.xaml`. The theme now includes a matching muted-text resource alias, themed scroll thumbs, and explicit selection templates for category/SoundSet filters. This prevents filter model type names from appearing in the selection box. No page-specific white surface or default black text is intended.

### Output endpoint lifecycle

`AppSettings.OutputEndpointId` stores the WASAPI endpoint ID, never an enumeration position. On first launch `WasapiOutputDeviceService` asks Core Audio for the active `DataFlow.Render` / `Role.Multimedia` default. On later launches the saved ID must exactly match an active endpoint; a missing endpoint remains `DeviceMissing` with no fallback. The single DI singleton `IAudioPlaybackEngine` opens and starts its WASAPI session before Soundboard tiles become enabled. An explicit “Use output” selection is persisted only after initialization succeeds. Existing JSON settings omit the optional property and deserialize with null.

`AppPaths` also accepts the optional `SOUNDFORGE_DATA_ROOT` environment variable when no constructor root is supplied. Settings, SQLite, logs, and the managed library all resolve beneath this same canonical root. Without the variable the existing `%LocalAppData%\\SoundForge` location is unchanged. This is used for isolated acceptance profiles.

Phase 3D reliability status: test coverage remains split across isolated SQLite/storage integration tests, generated format decoder tests, deterministic mixer/engine tests, and fake-backed App view-model tests. The Windows UIA smoke test is not a substitute for audio hardware or UI import acceptance. The playback engine retains decoded float arrays until each clip completes; long clips and simultaneous playback therefore use memory proportional to total decoded duration. The Phase 3D pass did not change this architecture because streaming was not justified by measured evidence.

The Phase 3D cross-layer test uses a temporary AppPaths root and fake output session to verify import through playback rendering without touching LocalAppData or physical hardware. Renderer endpoint switching now starts a candidate session before replacing the active session; if candidate startup throws, that candidate is disposed and the prior session remains usable. Device removal/reconnection itself still needs native hardware testing.

Microphone capture and output operate on different clocks. Phase 4 will use bounded, thread-safe buffers with a target fill level and controlled drift correction/resampling, plus explicit underflow/overflow diagnostics. Device IDs—not enumeration indexes—are persisted. Endpoint notifications move the routing state to degraded/recovering instead of crashing or silently routing to a different device.

## Virtual microphone routing

SoundForge does not supply an audio driver. It supports a separately installed VB-AUDIO VB-CABLE driver:

1. SoundForge enumerates active Windows playback endpoints and identifies the VB-Audio **CABLE Input** endpoint.
2. The central renderer writes the mixed microphone and soundboard signal to CABLE Input.
3. VB-CABLE forwards that signal to its recording endpoint, **CABLE Output**.
4. Discord, Meet, Zoom, OBS, games, and similar applications select CABLE Output as their microphone.

This follows the vendor's documented playback-to-recording model. SoundForge will not download, execute, bundle, install, or redistribute VB-CABLE. Missing-cable diagnostics link to the official installer and explain the two endpoint names. Monitoring is disabled by default and can only target an explicitly selected non-cable physical output to reduce feedback risk.

### Independent Soundboard Output Routing

`SoundboardOutputMode` in `SoundForge.Core.Models` (`PhysicalOnly`, `VirtualOnly`, `Both`) controls where newly triggered soundboard clips are routed without affecting physical microphone passthrough:

- **Physical Only (`PhysicalOnly`):** Submits newly played clips exclusively to `RealtimeMixer` (physical WASAPI render session) and does not require VB-CABLE.
- **Virtual Microphone Only (`VirtualOnly`):** Submits newly played clips exclusively to `VirtualMicMixer` (virtual WASAPI render session) and does not require physical speakers.
- **Both (`Both`, default):** Submits newly played clips to both `RealtimeMixer` and `VirtualMicMixer` with independent per-mixer playback cursors and synchronized Pause, Resume, Stop, Stop All, and per-clip volume updates.

`AudioPlaybackEngine` captures the active `SoundboardOutputMode` per playback instance ID when `PlayAsync` starts. Changing the mode updates newly triggered clips while allowing active clips to finish cleanly on their original routes. Endpoint readiness is checked strictly for the selected mode via `IVirtualAudioRouter.IsVirtualOutputReady` and physical session state, rejecting missing endpoints without silent fallback. `AppSettings.OutputMode` persists the selection and defaults older `settings.json` files to `Both`.

### Per-Sound Pitch and Playback Speed

Every library `Sound` persists independent `PlaybackSpeed` (`0.5×`–`2.0×`, default `1.0×`) and `PitchSemitones` (`-12`–`+12`, default `0`) settings in SQLite (Schema Migration 3 adds both columns with default values without altering existing sounds, categories, or `SoundSetSounds` memberships).

- `AudioClipProcessor` in `SoundForge.Audio` applies DSP off the real-time audio callback after `IAudioDecoder.DecodeAsync` completes in `AudioPlaybackEngine.PlayAsync`:
  - **Identity bypass:** When `PlaybackSpeed == 1.0` and `PitchSemitones == 0.0`, the decoded float buffer is passed straight through with zero processing or copy.
  - **Pitch shift:** Uses NAudio's built-in MIT-licensed `NAudio.Dsp.SmbPitchShifter` independently per stereo channel (2048-point STFT, 16× oversampling, latency-aligned via 1920-frame tail padding and offset trim) so duration is preserved cleanly.
  - **Playback speed:** Uses NAudio's `NAudio.Dsp.WdlResampler` (`SetRates(sampleRate * speed, sampleRate)`) for continuous varispeed resampling that adjusts duration proportionally and raises/lowers natural pitch without changing playback device sample rate.
- Because processing executes once per `PlayAsync` call before queueing to `RealtimeMixer` and/or `VirtualMicMixer`, both mixers receive identical processed sample buffers while maintaining independent playback cursors and zero callback DSP allocations. No third-party LGPL package (such as SoundTouch) was added.

### Per-Sound Audio Effects (Stage 1: Reverb & Echo/Delay)

`SoundAudioEffects` in `SoundForge.Core.Models` adds per-sound non-destructive **Reverb** (`ReverbEnabled`, `ReverbRoomSize` `0.10–2.00`, `ReverbDecaySeconds` `0.20–8.00 s`, `ReverbMix`, presets `Small Room`, `Large Room`, `Hall`, `Cathedral`) and **Echo/Delay** (`DelayEnabled`, `DelayMilliseconds` `50–1500 ms`, `DelayFeedback` `0–85%`, `DelayMix`, presets `Slapback`, `Tight Echo`, `Long Echo`, `Ambient Repeat`), persisted in SQLite via Schema Migration 4 (all effects disabled by default for existing entries).

- `AudioClipProcessor` extends the off-callback chain after pitch and speed using NAudio `3.3.0`'s built-in MIT-licensed `DelayEffect` followed by `FdnReverbEffect` on 48 kHz stereo float buffers.
- Tail handling appends the computed decay/repeat tail (`MaxEffectTailSeconds = 8.0 s` hard safety ceiling), trims trailing silence below `-72 dBFS` (`0.00025f`), and applies a 20 ms cosine fade-out so short clips preserve smooth, click-free tails without unbounded memory growth.
- Bypassed/zero-mix effects skip DSP work cleanly, and resetting effects never alters Pitch, Speed, Volume, Category, or SoundSet assignments.

### Per-Sound Audio Effects (Stage 2: Distortion & Saturation)

`SoundAudioEffects` in `SoundForge.Core.Models` extends per-sound effects with non-destructive **Distortion / Saturation** (`DistortionEnabled`, `DistortionType` across `SoftClip`, `HardClip`, `Overdrive`, `Saturation`, and `Bitcrusher`, `DistortionDrive` `0–100%`, `DistortionMix` `0–100%`, `BitcrusherBitDepth` `4–16` bits default `8`, `BitcrusherSampleRate` `4,000–48,000 Hz` default `16,000 Hz`, presets `Warm Soft Clip`, `Punchy Hard Clip`, `Crunch Overdrive`, `Tape Saturation`, `Retro Bitcrusher`), persisted in SQLite via Schema Migration 5 (`DistortionEnabled = 0` by default).

- `AudioClipProcessor` inserts Distortion/Saturation right before Echo/Delay and Reverb (`Pitch Shift -> Playback Speed -> Distortion/Saturation -> Echo/Delay -> Reverb`), sanitizing non-finite inputs to zero and clamping outputs strictly to `[-1.0, 1.0]` without altering original buffers.
- Uses NAudio `3.3.0`'s built-in MIT-licensed `SaturationEffect` (`Cubic` with 4× oversampling for Soft Clip, `HardClip` with 1× oversampling for exact flat ceiling limiting on Hard Clip, `ArcTan` with 4× oversampling for Overdrive, `Tanh` with 4× oversampling for Saturation) and `BitCrusherEffect` (4–16 bit quantization + controlled sample-rate decimation hold with dry/wet blending and pre-drive scaling).
- Zero new NuGet packages or third-party native codecs were added. Resetting distortion via `ResetDistortion()` leaves Reverb, Echo/Delay, Pitch, Speed, Volume, Category, and SoundSets intact.

## Interfaces and ownership

The following boundaries will be introduced only as their owning phase needs them:

- Core: `ISoundLibrary`, `ISoundRepository`, `IAudioFileStore`, `ISettingsStore`, sound/category/collection models, and validation results.
- Audio: `IAudioDeviceService`, `IAudioEngine`, `IAudioDecoder`, `IClipSource`, `IAudioRouteService`, and a later `IAudioProcessor` abstraction for SoundTouch.
- App: page navigation, view-model commands, and a UI-safe diagnostics projection. App code does not manipulate NAudio sample providers directly.

## High-risk items and mitigations

| Risk | Design response | Validation phase |
| --- | --- | --- |
| Two independent device clocks drift | Bounded buffer, fill-level control, diagnostics, and long-session hardware tests | 4, 7 |
| Feedback through a cable/monitor loop | Monitoring off by default; reject cable as monitor; clear setup guidance | 4 |
| Windows codec availability can vary by Windows edition/build | Use Media Foundation codecs, verify the complete pipeline on native Windows, report per-file decode failures, retain source untouched | 3B |
| Real-time dropouts or clicks | One mixer, no blocking work in callback, prebuffer/worker preparation, bounded queues | 2, 4, 7 |
| DSP licensing and native deployment | Dynamically load SoundTouch behind an adapter; ship LGPL notices and compliance material | 5, 7 |
| Endpoint removal/reorder | Persist endpoint IDs, listen for device changes, enter visible recovery state | 4, 7 |
| Routing latency too high or unstable | Measure impulse correlation at CABLE Output across repeated runs and long sessions; enforce Phase 4 latency thresholds | 4, 7 |

## Dependency and license register

Versions are pinned centrally when Phase 1 creates the solution and reviewed again before release.

| Dependency | Planned version | Purpose | License / obligation |
| --- | ---: | --- | --- |
| .NET SDK / WPF | 10.x | Windows desktop runtime and UI | Microsoft license; build on supported Windows host |
| NAudio | 3.3.0 | WASAPI, decoding, conversion, mixing | MIT; include third-party notice |
| NAudio.Vorbis | 3.0.0 | Managed Ogg Vorbis decode adapter; depends on NVorbis 0.10.5 | MIT; no native runtime; include NAudio.Vorbis and NVorbis notices |
| CommunityToolkit.Mvvm | 8.4.2 | MVVM commands and observable state | MIT; include third-party notice |
| Microsoft.Extensions.* | 10.0.15 | DI, hosting, logging | MIT; include third-party notice |
| Microsoft.Data.Sqlite | 10.0.15 | SQLite ADO.NET provider | MIT; include notice and transitive SQLite notices |
| xunit.v3 | 4.0.2 | automated unit and integration tests | Apache-2.0; include third-party notice |
| Microsoft.NET.Test.Sdk | 18.11.0 | `dotnet test` / test-host integration | MIT; include third-party notice |
| SoundTouch | current vetted native release, Phase 5 | pitch/tempo processing | LGPL-2.1; dynamic-link compliance, notices, relinking/source materials |
| VB-CABLE | user-installed | virtual playback/recording cable | Vendor donationware; not bundled or redistributed |

Primary verification sources: [NAudio 3.3.0](https://github.com/naudio/NAudio/releases/tag/v3.3.0), [NAudio.Vorbis 3.0.0 package requirements and license](https://www.nuget.org/packages/NAudio.Vorbis/3.0.0), [NAudio Media Foundation reader documentation](https://github.com/naudio/NAudio/blob/main/Docs/ConvertMp3ToWav.md), and [Microsoft's supported Windows codecs](https://learn.microsoft.com/en-us/windows/apps/develop/media-authoring-processing/supported-codecs), plus [CommunityToolkit.Mvvm](https://www.nuget.org/packages/CommunityToolkit.Mvvm/), [Microsoft.Data.Sqlite](https://www.nuget.org/packages/Microsoft.Data.Sqlite/), [xunit.v3](https://www.nuget.org/packages/xunit.v3/), [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/), [SoundTouch license](https://soundtouch.surina.net/license.html), and [VB-CABLE documentation](https://vb-audio.com/Cable/VBCABLE_ReferenceManual.pdf).

## Device, library-integrity, and shutdown stabilization

The output ComboBoxes bind `SelectedValuePath` to `PlaybackDevice.Id` and render `PlaybackDevice.DisplayName` through an explicit item template. Duplicate friendly names receive a short disambiguating suffix while the endpoint ID remains the selection key. Refresh calls the existing output-device service for a new active-endpoint enumeration, replaces the view-model collection on the WPF dispatcher, and preserves the selected endpoint by ID. It updates renamed names and newly connected devices without reopening the renderer. If the configured ID disappears, the view model retains that ID for recovery diagnostics, exposes `DeviceMissing`, and gates Soundboard playback until explicit selection. An enumeration exception leaves the last list and active selection intact and displays the actual failure.

`ISoundLibrary.CheckIntegrityAsync` reconciles database rows against the managed relative path only. It resolves paths through `ManagedAudioStore`, checks readability and non-empty content, and validates audio using the shared `IAudioFileInspector`. The result reports missing, inaccessible, empty, or invalid managed copies without changing database rows or deleting files. Soundboard tiles for unavailable managed copies are disabled, and Audio Library displays the error and offers removal of the broken entry. The original filename is metadata only; deleting or renaming the source after import does not affect the managed copy. A library refresh reloads the authoritative library/organization data and reruns integrity checks.

Graceful window close is asynchronous while the WPF dispatcher remains alive: the window rejects duplicate close requests, stops its playback snapshot timer, gates operations, cancels and awaits the active import, stops clips, persists window state, then awaits the single Generic Host shutdown/disposal before authorizing the final close. `AsyncHostShutdown` memoizes the operation, bounds stop/dispose waits, attempts disposal after stop failure, and reports failures instead of hiding them. The engine's asynchronous disposal is idempotent and stops the renderer and active instances. `OnExit` is synchronous and logs if shutdown bypasses this normal close path.

Native Windows UI automation verified the output dropdown's expanded entries as friendly names (`CABLE Input (VB-Audio Virtual Cable)`, `Speakers (Realtek(R) Audio)`, `CABLE In 16ch (VB-Audio Virtual Cable)`), confirmed `Ready`, refreshed devices without leaving `Ready`, created and renamed a category through the WPF controls, refreshed the library, repeated navigation, cancelled the picker, used search/filters, and closed normally. A separate isolated-profile `dotnet run` test imported and triggered a generated 20-second WAV from a Soundboard tile, observed its active `Playing` instance with renderer `Ready`, then closed the window; both the app and `dotnet run` parent exited in 362 ms. This verifies the exercised shutdown path while playback was active; it is not a new physical listening or endpoint-removal test.

Final validation after these code changes used native Windows/.NET SDK 10.0.400: restore succeeded; the Debug build completed with 0 warnings and 0 errors; all 56 tests passed (0 failed, 0 skipped). Windows endpoint hot-plug, actual Windows endpoint rename, destructive missing-file reconciliation, source deletion via Explorer, and all format import workflows through the UI were not exercised in this stabilization pass.
