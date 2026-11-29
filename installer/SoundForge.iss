; SoundForge per-user Windows Desktop Installer (Inno Setup 6)
; Installs binaries under {localappdata}\Programs\SoundForge so user data in
; %LocalAppData%\SoundForge\ (settings, SQLite DB, Library, Logs) is preserved across
; install, upgrade, and uninstall.

#define MyAppName "SoundForge"
#define MyAppVersion "1.1.0"
#define MyAppPublisher "SoundForge"
#define MyAppDescription "Offline-first Windows soundboard and virtual microphone mixer"
#define MyAppExeName "SoundForge.App.exe"
#define MyPublishDir "..\artifacts\publish\win-x64"

[Setup]
AppId={{8F5E3B7D-2C41-4A9E-9A56-7D1F3C8E2B40}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppComments={#MyAppDescription}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=SoundForge-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\src\SoundForge.App\Resources\SoundForge.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; IconFilename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
