; Inno Setup script for App Launcher.
; Built by .github/workflows/release-installer.yml, which passes:
;   /DAppVersion=x.y.z  /DSourceDir=<publish folder>  /DOutputDir=<output folder>
; Local build example (after `dotnet publish GameDock\GameDock\GameDock.csproj -c Release -r win-x64 -o publish`, Native AOT):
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
; Versions before Native AOT shipped the .NET runtime next to the exe (about 220 files). The app is one native
; executable now, so an upgrade removes them; [Files] then installs the few native libraries that are still needed.
; Only when the folder holds such a version (GameDock.dll), and the *.dll entry stays last: it deletes that file,
; which the check of every entry looks for.
Type: files; Name: "{app}\GameDock.deps.json"; Check: HasManagedRuntime
Type: files; Name: "{app}\GameDock.runtimeconfig.json"; Check: HasManagedRuntime
Type: files; Name: "{app}\createdump.exe"; Check: HasManagedRuntime
Type: files; Name: "{app}\*.dll"; Check: HasManagedRuntime

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; Auto-update: start the new version again after ANY silent install. App Launcher always restarts after its own update,
; and the decision must not depend on the version that started the installer: older builds passed /RELAUNCH=0 when
; "Start app after update" was off (that setting is now only for managed apps).
; runasoriginaluser keeps the app un-elevated even if the update needed admin rights.
; --after-update makes it wait for the old version to release its single-instance lock instead of just activating it.
Filename: "{app}\{#AppExeName}"; Parameters: "--after-update"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[Code]
// /RELAUNCH is deliberately ignored (see [Run]); an interactive install offers "Launch App Launcher" instead.
function ShouldRelaunch: Boolean;
begin
  Result := WizardSilent;
end;

// True when the install folder holds a version that ran on the .NET runtime (see [InstallDelete]).
function HasManagedRuntime: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\GameDock.dll'));
end;
