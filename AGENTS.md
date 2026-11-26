# SoundForge Agent Instructions

## Project

SoundForge is an offline-first native Windows soundboard. It imports and organizes local audio, plays multiple effects through one shared WASAPI output engine, and is intended to gain a virtual-microphone/microphone-mixing path in a later phase. The unrelated parent Codex workspace contains a TypeScript project: keep all SoundForge work under this `SoundForge/` directory.

**Before modifying code, read `docs/AGENT_HANDOFF.md`**, then read the relevant existing docs and source. The handoff is the current ownership/status guide; `docs/ARCHITECTURE.md`, `docs/DEVELOPMENT.md`, `docs/AUDIO_ROUTING.md`, and `docs/ROADMAP.md` remain the detailed reference documents.

## Stack and environment

- C#, .NET 10 (`net10.0-windows`), WPF, Windows 10/11 x64.
- MVVM with CommunityToolkit.Mvvm; Generic Host, DI and Microsoft.Extensions.Logging.
- NAudio/WASAPI and NAudio.Vorbis; SQLite through Microsoft.Data.Sqlite; JSON settings.
- xUnit v3 / Microsoft Testing Platform. Actual pinned package versions are in `Directory.Packages.props`; do not duplicate or guess versions.
- Build, launch and hardware-validate on native Windows/PowerShell. WSL/Linux cannot launch native WPF or validate WASAPI.

## Architecture rules

Required dependency direction:

```text
App -> Core, Audio, Infrastructure
Audio -> Core
Infrastructure -> Core
Core -> no application-specific projects
```

Infrastructure must not reference SoundForge.Audio. Use Core abstractions such as `IAudioFileInspector`; keep NAudio, SQLite and WPF types out of Core. `SoundForge.App` is the composition root. `IAudioPlaybackEngine` is registered as one singleton and shared by ViewModels; never introduce a second UI playback engine.

Keep database and filesystem logic in Infrastructure, decoding/mixing/device logic in Audio, domain contracts/models in Core, and UI state/commands in App. Persist endpoint IDs, never device indexes. Keep original imported files untouched.

## Authorized scope and workflow

The work is phase-gated. Do only the phase or subtask explicitly authorized by the user; do not advance phases automatically. Current next task is the remaining Phase 3D acceptance work, **not Phase 4**. Before editing, inspect workspace changes (use Git status if available; do not initialize Git if absent), relevant code/tests, and project references. Preserve useful user changes. Make a targeted plan, implement incrementally, update documentation when behavior changes, validate after the final source edit, report evidence/limitations, and stop at the phase boundary.

Never replace working subsystems wholesale, add placeholders, duplicate application logic, add unnecessary packages, suppress warnings, or weaken tests just to obtain a green build. Ask only when required information/authorization is missing; otherwise make a reasonable documented choice.

## Validation commands

From the project root in Windows PowerShell:

```powershell
dotnet restore SoundForge.sln
dotnet build SoundForge.sln --configuration Debug
dotnet test SoundForge.sln --configuration Debug
dotnet run --project .\src\SoundForge.App\SoundForge.App.csproj
```

Use isolated test profiles for destructive acceptance checks (see handoff). Unit tests should use temporary databases/files and fake audio devices; they must not depend on speakers. Report exact commands, test counts, warnings/errors, native UI tests and hardware tests separately. Latest known baseline is 56 passing tests, 0 skipped, 0 build warnings/errors; rerun rather than assuming it still applies.

## Data safety, errors and logs

Normal user data is under `%LocalAppData%\SoundForge\`. Never run destructive acceptance testing against it, delete user files, alter originals, or silently discard library data. Set `SOUNDFORGE_DATA_ROOT` to an isolated `%TEMP%` directory for acceptance. Do not install, download, bundle or redistribute VB-CABLE.

Use structured logging and useful user-facing errors. No empty catches or silent fallback. Preserve recoverable data on filesystem/database failures. Verify managed relative paths; never resolve playback using the original source filename/path.

## Audio safety

Internal format is 48 kHz, stereo, float. Decode and perform file/database work off the real-time callback. The callback must not perform disk I/O, SQLite, UI dispatch, blocking locks, synchronous logging, or expensive decoding. Keep one central mixer, stable playback IDs, bounded/thread-safe control communication, clipping protection, and deterministic async disposal. Preserve startup endpoint restoration, playback readiness gating, refresh behavior and graceful asynchronous shutdown. The current full-buffer clip model and mixer allocation caveat are documented in the handoff.

## Current roadmap

Phases 0–2 and 3A–3C are implemented/approved. Phase 3D is substantially implemented but acceptance is still partial. The immediate task is to finish its remaining UI import, drag/drop, organization, restart persistence, endpoint recovery and integrity acceptance checks in an isolated profile. Stop and report before Phase 4. Pitch/effects, microphone/VB-CABLE routing and global hotkeys are later phases. See `docs/AGENT_HANDOFF.md` for exact status and next steps.
