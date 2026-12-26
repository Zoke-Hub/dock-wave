; Dock Wave · the Windows setup file (Inno Setup 6). Build it with build-setup.ps1, which passes the version.
;
; Installs for the person only (no administrator prompt) into %LOCALAPPDATA%\Programs\Dock Wave, with .NET included,
; so it needs nothing else. Opened by hand, it first asks GitHub for the latest release and, when that is newer, fetches
; and runs that setup instead; with no internet it installs the version it carries. The same file updates an older copy
; in place: the app runs it with /VERYSILENT /relaunch=1 (Updater.cs), the setup waits for the app to quit, replaces it,
; and opens the new one. Settings (%APPDATA%\Dock Wave) are never touched, by an update or by the uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
; where the latest release is asked for (a test build may point it elsewhere: ISCC /DFeed=...)
#ifndef Feed
  #define Feed "https://api.github.com/repos/Zoke-Hub/dock-wave/releases/latest"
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

{ The text value that follows "Key" in GitHub's reply, looked for from the place From on; '' when there is none. }
function JsonText(Json, Key: String; From: Integer): String;
var
  P: Integer;
begin
  Result := '';
  Json := Copy(Json, From, Length(Json));
  P := Pos('"' + Key + '"', Json);
  if P = 0 then Exit;
  Json := Copy(Json, P + Length(Key) + 2, Length(Json));
  P := Pos('"', Json);
  Json := Copy(Json, P + 1, Length(Json));
  Result := Copy(Json, 1, Pos('"', Json) - 1);
end;

{ Asks GitHub for the latest release. True when it is newer than this file and has a Windows setup with a fingerprint. }
function FindNewer(var Tag, Name, Sha: String): Boolean;
var
  Http: Variant;
  Json: String;
  Mine, Latest: Int64;
  P: Integer;
begin
  Result := False;
  try
    Http := CreateOleObject('WinHttp.WinHttpRequest.5.1');
    Http.SetTimeouts(5000, 5000, 5000, 8000);
    Http.Open('GET', '{#Feed}', False);
    Http.SetRequestHeader('User-Agent', 'DockWave-Setup/{#AppVersion}');
    Http.SetRequestHeader('Accept', 'application/vnd.github+json');
    Http.Send('');
    if Http.Status <> 200 then Exit;
    Json := Http.ResponseText;
    Tag := JsonText(Json, 'tag_name', 1);
    if not StrToVersion('{#AppVersion}', Mine) or not StrToVersion(Copy(Tag, 2, Length(Tag)), Latest) then Exit;
    if ComparePackedVersion(Latest, Mine) <= 0 then Exit;
    Name := 'Dock-Wave-' + Copy(Tag, 2, Length(Tag)) + '-windows-setup.exe';
    P := Pos('"' + Name + '"', Json);
    if P = 0 then Exit;
    Sha := JsonText(Json, 'digest', P);
    if (Pos('sha256:', Sha) <> 1) or (Length(Sha) <> 71) then Exit;
    Sha := Copy(Sha, 8, 64);
    Result := True;
  except
    Log('Update check: ' + GetExceptionMessage);
  end;
end;

type
  TWinMsg = record
    Wnd: HWND;
    Message, WParam: LongWord;
    LParam: Longint;
    Time: LongWord;
    X, Y: Longint;
  end;

function PeekMessage(var Msg: TWinMsg; Wnd: HWND; First, Last, Remove: LongWord): BOOL; external 'PeekMessageW@user32.dll stdcall';
function TranslateMessage(const Msg: TWinMsg): BOOL; external 'TranslateMessage@user32.dll stdcall';
function DispatchMessage(const Msg: TWinMsg): Longint; external 'DispatchMessageW@user32.dll stdcall';

var
  FetchForm: TSetupForm;
  FetchBar: TNewProgressBar;

{ Lets the window draw and move: the download itself doesn't, and Windows would call it "not responding". }
procedure KeepWindowAlive;
var
  Msg: TWinMsg;
begin
  while PeekMessage(Msg, 0, 0, 0, 1) do
  begin
    TranslateMessage(Msg);
    DispatchMessage(Msg);
  end;
end;

function FetchProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  if (FetchForm <> nil) and (ProgressMax > 0) then
  begin
    FetchBar.Position := (Progress * 100) div ProgressMax;
    KeepWindowAlive;
  end;
  Result := True;
end;

{ The small window shown while the newer setup file comes down. }
procedure ShowFetchForm(Version: String);
var
  Line: TLabel;
  W: Integer;
begin
  FetchForm := CreateCustomForm(ScaleX(360), ScaleY(84), False, False);
  FetchForm.Caption := 'Dock Wave Setup';
  FetchForm.BorderIcons := [];
  FetchForm.Position := poScreenCenter;
  W := FetchForm.ClientWidth - ScaleX(40);
  Line := TLabel.Create(FetchForm);
  Line.Parent := FetchForm;
  Line.AutoSize := False;
  Line.SetBounds(ScaleX(20), ScaleY(18), W, ScaleY(18));
  Line.Caption := 'Getting the newest version, Dock Wave ' + Version + '...';
  FetchBar := TNewProgressBar.Create(FetchForm);
  FetchBar.Parent := FetchForm;
  FetchBar.SetBounds(ScaleX(20), ScaleY(46), W, ScaleY(16));
  FetchForm.Show;
  KeepWindowAlive;
end;

{ This run's own switches, handed on to the newer setup: not the ones Inno Setup adds for itself, nor the log, which
  this run still holds open. }
function HandedOn: String;
var
  I: Integer;
begin
  Result := '/latest=1';
  for I := 1 to ParamCount do
    if (Pos('/SL5=', ParamStr(I)) <> 1) and (Pos('/SPAWNWND=', ParamStr(I)) <> 1) and (Pos('/NOTIFYWND=', ParamStr(I)) <> 1)
      and (Pos('/LOG', Uppercase(ParamStr(I))) <> 1) then
      Result := Result + ' ' + AddQuotes(ParamStr(I));
end;

{ A newer release is fetched, checked against GitHub's fingerprint and run in place of this file. Anything that goes
  wrong on the way, the newer setup not starting included (its code 1), leaves this setup to install its own version.
  Skipped when this is already the latest, handed over by an older setup (/latest=1) or by the app (/relaunch=1). }
function InitializeSetup: Boolean;
var
  Tag, Name, Sha: String;
  Code: Integer;
begin
  Result := True;
  if Relaunch or (ExpandConstant('{param:latest|0}') = '1') or not FindNewer(Tag, Name, Sha) then Exit;
  Log('Update check: getting ' + Name);
  if not WizardSilent then ShowFetchForm(Copy(Tag, 2, Length(Tag)));
  try
    DownloadTemporaryFile('https://github.com/Zoke-Hub/dock-wave/releases/download/' + Tag + '/' + Name, Name, Sha, @FetchProgress);
    if FetchForm <> nil then FetchForm.Hide;
    Result := not Exec(ExpandConstant('{tmp}\') + Name, HandedOn, '', SW_SHOWNORMAL, ewWaitUntilTerminated, Code) or (Code = 1);
  except
    Log('Update check: ' + GetExceptionMessage);
  end;
  if FetchForm <> nil then
  begin
    FetchForm.Free;
    FetchForm := nil;
  end;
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
