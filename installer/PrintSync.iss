; PrintSync — Inno Setup 6 installer script
; Build from repo root with:
;   iscc /DMyAppVersion=1.17.0 installer\PrintSync.iss
; Expects a self-contained publish at publish\win-x64 (see scripts\build-release.ps1).

#define MyAppName "PrintSync"
#ifndef MyAppVersion
  #define MyAppVersion "1.17.0"
#endif
#define MyAppPublisher "PrintSync"
#define MyAppExeName "PrintSync.exe"
#define MyAppAssocName "PrintSync"

[Setup]
AppId={{8F2C9D14-7B3A-4E52-9C61-2D4A5E8B1F30}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Installer
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes
LicenseFile=..\LICENSE-MIT
OutputDir=..\artifacts
OutputBaseFilename=PrintSync-{#MyAppVersion}-Setup
SetupIconFile=..\src\PrintSync\Assets\PrintSync.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
CloseApplications=force
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\Portuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "{cm:RunAtStartup}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; IconFilename: "{app}\{#MyAppExeName}"

[Registry]
; Persist the wizard language ("english" or "portuguese") so first-run UI matches the installer.
Root: HKCU; Subkey: "Software\PrintSync"; ValueType: string; ValueName: "InstallerLanguage"; ValueData: "{language}"; Flags: uninsdeletevalue

; Launch at Windows sign-in by default (same HKCU Run entry managed by StartupService).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "PrintSync"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: startup; Flags: uninsdeletevalue

; Register an "Open with PrintSync" action for PNG/JPG/WebP images.
Root: HKCU; Subkey: "Software\Classes\PrintSync.Image\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.png\OpenWithProgids"; ValueType: string; ValueName: "PrintSync.Image"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\.jpg\OpenWithProgids"; ValueType: string; ValueName: "PrintSync.Image"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\.jpeg\OpenWithProgids"; ValueType: string; ValueName: "PrintSync.Image"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\.webp\OpenWithProgids"; ValueType: string; ValueName: "PrintSync.Image"; ValueData: ""; Flags: uninsdeletevalue

; Editable project files open directly in PrintSync and remain available through Open With.
Root: HKCU; Subkey: "Software\Classes\PrintSync.Project"; ValueType: string; ValueName: ""; ValueData: "PrintSync editable project"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PrintSync.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKCU; Subkey: "Software\Classes\PrintSync.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\.psync\OpenWithProgids"; ValueType: string; ValueName: "PrintSync.Project"; ValueData: ""; Flags: uninsdeletevalue

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[CustomMessages]
english.RunAtStartup=Launch PrintSync when I sign in to Windows
portuguese.RunAtStartup=Iniciar o PrintSync ao entrar no Windows

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  { Ask any running instance (including one started with an older executable path)
    to exit gracefully through its IPC pipe before files are replaced. }
  if FileExists(ExpandConstant('{app}\{#MyAppExeName}')) then
    Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
