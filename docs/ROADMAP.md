# SoundForge roadmap

## Phase 0 — Repository inspection and technical planning

**Status: complete after this documentation is reviewed.**

Delivered:

- Confirmed this workspace is an unrelated, unversioned TypeScript project and created an isolated planned location: `SoundForge/`.
- Confirmed the current planning host lacks `dotnet`, MSBuild, Visual Studio, Windows WPF support, and Windows audio endpoints; Windows is required for implementation validation.
- Documented project boundaries, central audio-mixing/routing design, VB-CABLE setup, dependency licenses, risks, and test strategy.
- Verified NAudio 3.x is available and MIT-licensed; selected dynamic SoundTouch integration for its LGPL-2.1 obligations; confirmed VB-CABLE's CABLE Input-to-CABLE Output model.

Not delivered:

- No `.sln`, projects, packages, application code, driver installation, or executable was created.

## Phase 1 — Application foundation

**Status: complete.**

- Create the solution and project boundaries, central package/version configuration, WPF shell, dark theme, MVVM foundation, host/DI/logging, navigation, resize behavior, JSON settings, and Core/Infrastructure/App test projects. Add the Audio test project in Phase 2 with actual audio-engine behavior to test.
- Verify restore, build, xUnit tests, launch, navigation, and basic settings persistence on Windows.

Delivered and validated on native Windows with .NET SDK 10.0.400: a clean Debug build (0 warnings, 0 errors); five passing Core, Infrastructure, and App/ViewModel tests; and a successful WPF launch smoke test. The application intentionally presents phase-status panels rather than nonfunctional audio controls.

## Phase 2 — Core audio playback engine

- Implement decoder abstraction, prepared clip sources, central mixer, concurrent playback, pause/resume where appropriate, stop/stop-all, gain, conversion, limiter, cleanup, and normal-device output.
- Verify automated mixing/resource tests and hardware listening tests without UI-thread blocking.

Status: complete and manually approved. The centralized decoding/mixing/WASAPI engine, temporary WPF playback controls, deterministic tests, and physical playback checks were completed in the prior phase pass.

## Phase 3 — Sound library and import system

**Phase 3A status: complete. Phase 3B status: complete on the validated Windows environment. Phase 3C implementation is complete; final restore/build/test and Windows UI smoke checks pass.**

- Added Core `ISoundOrganizationService` and SQLite implementation for category and SoundSet create/read/rename/delete/reorder, category assignment, set membership, and retrieving related sounds.
- Migration 2 renames the former collection tables/column transactionally and retains their records and foreign-key behavior.
- One infrastructure integration test covers category uniqueness/deletion behavior and idempotent, cross-set membership.

Phase 3B delivered:

- One Audio decoder handles PCM/float WAV, MP3, FLAC, Ogg Vorbis and AAC audio in M4A. WAV/MP3/FLAC/M4A use NAudio readers with Windows Media Foundation for compressed formats; Ogg Vorbis uses the managed NAudio.Vorbis adapter. All five formats decoded through the real playback decoder on native Windows; MP3, FLAC and M4A fixtures are generated with the Windows media encoders during tests, while OGG fixtures are documented synthetic tones.
- The Core inspector validates by decoding bounded blocks and discarding them, so importing large files does not hold a complete decoded copy in memory. Playback uses the same decoder and preserves the existing full-buffer clip behavior.
- Imports stage a managed copy, hash and inspect that copy, report existing duplicate IDs, commit to a unique managed path, then insert metadata. Concurrent identical imports, partial failures, cancellation cleanup, and original-file preservation are covered.
- No metadata migration was required; the existing schema stores the required source format and audio metadata. A regression test verifies migration 2 preserves legacy collection/SoundSet identifiers and memberships.
- Final native Windows .NET SDK 10.0.400 validation: restore succeeded, Debug build passed with 0 warnings/0 errors, and all 27 solution tests passed (0 failed, 0 skipped).

Phase 3C provides the navigation rail, category/SoundSet navigation and editing, searchable soundboard tiles, physical playback selection, stable active-instance controls, file-picker and drag/drop import, per-file result details, and a searchable/filtered library with rename, volume, category, SoundSet membership, play and confirmed delete. Ten new App tests use fake services/engine and cover filters, edits, import summaries, categories/SoundSets, repeated instances, per-instance volume, natural completion, and Stop All. Final native Windows SDK 10.0.400 validation: restore succeeded; Debug build succeeded with 0 warnings and 0 errors; all 37 solution tests passed (0 failed, 0 skipped). UI Automation launched the app, switched to both pages, and verified key Soundboard and Library controls. Full interactive import/playback/organization acceptance still requires a user-operated manual pass. No Phase 3D or Phase 4 work is included.

Phase 3C stabilization reproduced and fixed the read-only `Run.Text` TwoWay binding crash, unified page/control resources under the dark palette, corrected filter labels, and added local exception/binding diagnostics. The latest native validation passed all 41 tests with 0 failures, 0 skips, 0 build warnings and 0 errors. UI Automation verified repeated navigation, Stop All, picker open/cancel, search, filter dropdowns, resizing requests and clean shutdown. Full sound import/playback/category/SoundSet/delete workflows and a full 1920x1080 visual capture remain unverified in this pass; do not treat them as acceptance-tested until manually completed.

Phase 3D integration pass: added an end-to-end temporary-profile test spanning import, SQLite metadata, managed-file resolution, decode, category/SoundSet operations and engine/mixer rendering with a fake endpoint. Added engine recovery tests proving a removed endpoint is rejected and failed candidate renderer startup preserves the prior session. Added `SOUNDFORGE_DATA_ROOT` for isolated test profiles. Final Windows restore/build succeeded (0 warnings/errors), and 46 tests passed. UI Automation verified navigation, Stop All, picker open/cancel, search/filter interaction, Ready renderer status in the blank isolated profile, resize requests and clean exit. UI format imports, drag/drop, CRUD walkthrough, restart library persistence, loopback, native device disconnect recovery, and a new physical listening test were not exercised. Acceptance remains partial; no Phase 4 work was started.

Targeted UI/device/library/shutdown stabilization after that pass: output ComboBoxes now show endpoint friendly names while selecting by ID; fresh endpoint refresh retains selection by ID without restarting the renderer and reports device removal/errors. Managed-file reconciliation now marks missing/inaccessible/invalid files unavailable, blocks their Soundboard play command, and supports removal from Audio Library without using the original source path. Category count layout and text inputs were refined, and compact Audio Library headers remain readable at 1200x800. Native UI Automation enumerated friendly names, invoked endpoint refresh while Ready, created/renamed a category, invoked library refresh, and passed navigation/search/filter/file-picker-cancel/Stop All and clean close. The isolated native `dotnet run` test imported a generated 20-second WAV, observed its Soundboard instance in Playing while renderer Ready, and confirmed both processes exited after window close in 362 ms. Final restore/build succeeded with 0 warnings/errors; all 56 automated tests passed. This is not completion of every Phase 3D acceptance workflow: actual endpoint rename/hot-plug, live managed-file deletion/reconciliation, five-format UI imports, genuine drag/drop, SoundSet CRUD walkthrough, restart persistence walkthrough, WASAPI loopback and a new physical listening session remain unverified. No Phase 4 functionality was started.

## Phase 4 — Virtual microphone and live mixing

- Add endpoint enumeration, physical mic capture, VB-CABLE detection and selected CABLE Input rendering, microphone/soundboard mixing and controls, diagnostics, recovery, and opt-in monitoring.
- Validate with user-installed VB-CABLE and at least one receiving app selecting CABLE Output. Measure impulse-correlation routing latency: soundboard p50 <= 75 ms/p95 <= 120 ms, microphone p50 <= 100 ms/p95 <= 150 ms, and no unhandled buffer faults in a 30-minute run.

## Phase 5 — Pitch and effects

- Add dynamically loaded SoundTouch processing behind an adapter: independent pitch/tempo, fades, loops, preview, caching, persistence, and LGPL notices/compliance artifacts.
- Test pitch and duration behavior independently; no processing work may freeze the UI or run directly in the output callback.

## Phase 6 — Global hotkeys

- Implement Windows `RegisterHotKey` integration, per-sound and stop-all shortcuts, conflict/invalid-input feedback, persistence, and shutdown cleanup.
- Validate shortcuts while SoundForge is minimized and another app is focused.

## Phase 7 — Integration and release preparation

- Run endurance, large-file, malformed/missing-file, device-removal, restart, permission, missing-cable, and shutdown tests; fix confirmed defects.
- Produce a clean release build, installer decision/implementation, application metadata, setup/troubleshooting documentation, and full third-party notices. VB-CABLE remains separately obtained by the user.

## Phase gates

Only the explicitly authorized phase may be worked on. At the end of every phase, report implementation/test status and stop. Beginning the next phase requires explicit authorization.
