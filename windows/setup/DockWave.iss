; Dock Wave · the Windows setup file (Inno Setup 6). Build it with build-setup.ps1, which passes the version.
;
; Installs for the person only (no administrator prompt) into %LOCALAPPDATA%\Programs\Dock Wave, with .NET included,
; so it needs nothing else and no internet. The same file updates an older copy in place: the app runs it with
; /VERYSILENT /relaunch=1 (Updater.cs), the setup waits for the app to quit, replaces it, and opens the new one.
; Settings (%APPDATA%\Dock Wave) are never touched, by an update or by the uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppExe "Dock Wave.exe"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId={{E02D0D54-60A5-44E8-BD0A-55C2D299449D}
AppName=Dock Wave
AppVersion={#AppVersion}
AppVerName=Dock Wave {#AppVersion}
AppPublisher=Zoke
AppPublisherURL=https://github.com/Zoke-Hub/dock-wave
AppSupportURL=https://github.com/Zoke-Hub/dock-wave/issues
AppUpdatesURL=https://github.com/Zoke-Hub/dock-wave/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\Dock Wave
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=out
OutputBaseFilename=Dock-Wave-{#AppVersion}-windows-setup
SetupIconFile=..\src\DockWave\Assets\DockWave.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName=Dock Wave
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; the app is closed by the code below (it is a tray app with no window for Windows to close)
CloseApplications=no

[Tasks]
Name: login; Description: "Open Dock Wave when I sign in to Windows"; Check: not IsUpdate

[Files]
Source: "stage\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\Dock Wave"; Filename: "{app}\{#AppExe}"

[Registry]
; the same entry the menu's "Open at login" writes, so the two stay in step; an update leaves it as the person set it
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "Dock Wave"; ValueData: """{app}\{#AppExe}"""; Tasks: login

[Run]
Filename: "{app}\{#AppExe}"; Description: "Open Dock Wave now"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: Relaunch

[UninstallDelete]
; status file, logs and the update check's time (not the settings, which are in Roaming)
Type: filesandordirs; Name: "{localappdata}\Dock Wave"
Type: filesandordirs; Name: "{%TEMP}\Dock Wave update"

[Code]
const
  AppMutex = 'Local\DockWave.SingleInstance';

{ The app updating itself passes /relaunch=1: open the new version when done. }
function Relaunch: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|0}') = '1';
end;

{ An older Dock Wave is installed here already. }
function IsUpdate: Boolean;
begin
  Result := RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{E02D0D54-60A5-44E8-BD0A-55C2D299449D}_is1');
end;

{ Asks a running Dock Wave to quit (it closes TranslucentTB too) and waits up to 20 s. True when it's gone. }
function QuitDockWave(Exe: String): Boolean;
var
  Code, I: Integer;
begin
  if CheckForMutexes(AppMutex) and FileExists(Exe) then
    Exec(Exe, '--send quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  I := 0;
  while CheckForMutexes(AppMutex) and (I < 80) do
  begin
    Sleep(250);
    I := I + 1;
  end;
  Result := not CheckForMutexes(AppMutex);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not QuitDockWave(ExpandConstant('{app}\{#AppExe}')) then
    Result := 'Dock Wave is still running. Quit it from its tray menu, then run the setup again.';
end;

function InitializeUninstall: Boolean;
begin
  Result := QuitDockWave(ExpandConstant('{app}\{#AppExe}'));
  if not Result then
    MsgBox('Dock Wave is still running. Quit it from its tray menu, then uninstall again.', mbError, MB_OK);
end;

{ The login entry goes with the app, whether the setup or the menu wrote it. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  V: String;
begin
  if (CurUninstallStep = usPostUninstall) and RegQueryStringValue(HKCU, '{#RunKey}', 'Dock Wave', V) then
    if Pos(Lowercase(ExpandConstant('{app}')), Lowercase(V)) > 0 then
      RegDeleteValue(HKCU, '{#RunKey}', 'Dock Wave');
end;
