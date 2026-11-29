# Third-Party Notices

SoundForge builds on and distributes the following third-party libraries in its self-contained Windows x64 release (`artifacts/publish/win-x64/` and `SoundForge-Setup-1.1.0-win-x64.exe`):

| Package / Component | Version | Author / Publisher | License | Source / Metadata |
|---|---|---|---|---|
| .NET 10 Runtime & WPF (`Microsoft.NETCore.App`, `Microsoft.WindowsDesktop.App.WPF`) | 10.0.x | Microsoft Corporation | MIT | https://licenses.nuget.org/MIT |
| `CommunityToolkit.Mvvm` | 8.4.2 | .NET Foundation and Contributors | MIT | https://licenses.nuget.org/MIT |
| `Microsoft.Data.Sqlite` / `Microsoft.Data.Sqlite.Core` | 10.0.15 | Microsoft Corporation | MIT | https://licenses.nuget.org/MIT |
| `Microsoft.Extensions.Hosting` & `Microsoft.Extensions.*` | 10.0.15 | Microsoft Corporation | MIT | https://licenses.nuget.org/MIT |
| `NAudio` (`NAudio.Core`, `NAudio.Wasapi`, `NAudio.WinMM`, `NAudio.Midi`) | 3.3.0 | Mark Heath | MIT | https://licenses.nuget.org/MIT |
| `NAudio.Vorbis` | 3.0.0 | Andrew Ward | MIT | https://licenses.nuget.org/MIT |
| `NVorbis` | 0.10.5 | Andrew Ward | MIT | Packaged `LICENSE` (MIT, Copyright (c) 2020 Andrew Ward) |
| `SQLitePCLRaw` (`core`, `bundle_e_sqlite3`, `provider.e_sqlite3`, `lib.e_sqlite3`) | 2.1.13 | SourceGear, LLC | Apache-2.0 | https://licenses.nuget.org/Apache-2.0 |
| SQLite (`e_sqlite3.dll`) | Bundled via `SQLitePCLRaw.lib.e_sqlite3` | SQLite Consortium / D. Richard Hipp | Public Domain | https://www.sqlite.org/copyright.html |
| `System.Numerics.Tensors` | 9.0.0 | Microsoft Corporation | MIT | https://licenses.nuget.org/MIT |

## Note on VB-CABLE

**VB-Audio Virtual Cable (VB-CABLE)** is third-party virtual audio driver software. SoundForge **does not bundle, install, modify, or redistribute VB-CABLE**. Users wishing to route soundboard and microphone audio into chat/conferencing applications download and install VB-CABLE separately from VB-Audio Software subject to VB-Audio's own licensing terms.
