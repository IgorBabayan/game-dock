; Inno Setup script for App Launcher.
; Built by .github/workflows/release-installer.yml, which passes:
;   /DAppVersion=x.y.z  /DSourceDir=<publish folder>  /DOutputDir=<output folder>
; Local build example (after `dotnet publish GameDock\GameDock\GameDock.csproj -c Release -r win-x64 --self-contained -o publish`):
;   iscc /DAppVersion=0.1.0 /DSourceDir=..\publish /DOutputDir=..\dist installer\GameDock.iss

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "App Launcher"
#define AppExeName "GameDock.exe"
#define AppPublisher "IgorBabayan"
#define AppUrl "https://github.com/IgorBabayan/game-dock"

[Setup]
; Keep this GUID the same forever - it's how Windows recognises upgrades.
AppId={{D6C6B171-4699-44DB-96C0-F220C232F89D}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} Setup
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\GameDock\GameDock\App.ico
UninstallDisplayIcon={app}\{#AppExeName}
OutputDir={#OutputDir}
OutputBaseFilename=GameDock-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Install per-user by default (no admin), user can choose all-users in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
; Auto-update runs this installer silently while the app may still be closing:
; close it via Restart Manager, reuse the previous install folder and per-user/all-users mode.
CloseApplications=force
UsePreviousAppDir=yes
UsePreviousPrivileges=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Versions before the rename were called "Game Dock". An upgrade keeps their shortcuts,
; so remove them here; the [Icons] section below creates the "App Launcher" ones.
Type: files; Name: "{userprograms}\Game Dock.lnk"
Type: files; Name: "{commonprograms}\Game Dock.lnk"
Type: files; Name: "{userdesktop}\Game Dock.lnk"
Type: files; Name: "{commondesktop}\Game Dock.lnk"
Type: filesandordirs; Name: "{userprograms}\Game Dock"
Type: filesandordirs; Name: "{commonprograms}\Game Dock"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; Auto-update (silent install started by the app with /RELAUNCH=1, i.e. "Start app after update" is on): start the
; new version again. runasoriginaluser keeps the app un-elevated even if the update needed admin rights.
; --after-update makes it wait for the old version to release its single-instance lock instead of just activating it.
Filename: "{app}\{#AppExeName}"; Parameters: "--after-update"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
