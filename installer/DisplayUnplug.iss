; Builds artifacts\DisplayUnplug-Setup.exe from artifacts\full. Needs Inno Setup 6.
#define Name "DisplayUnplug"
#define Exe "..\artifacts\full\DisplayUnplug.exe"
#define Version GetStringFileInfo(Exe, "ProductVersion")
#if Pos("+", Version) > 0
  #define Version Copy(Version, 1, Pos("+", Version) - 1)
#endif

; Name of the running copy and of the data folders. Tests use DisplayUnplug.Demo.
#ifndef Instance
  #define Instance "DisplayUnplug"
#endif

[Setup]
AppId={{B0C6B3B5-6E0E-4C1B-9D53-7C6A1E0F2D84}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=Karol Kolodziejczyk
; For the current user only, so no administrator rights.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#Name}
DisableProgramGroupPage=yes
DisableDirPage=auto
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
; The app is closed below, in its own way.
CloseApplications=no
OutputDir=..\artifacts
OutputBaseFilename={#Name}-Setup
SetupIconFile=..\src\DisplayUnplug\Assets\app.ico
UninstallDisplayIcon={app}\{#Name}.exe
UninstallDisplayName={#Name}
WizardStyle=modern dynamic
Compression=lzma2
SolidCompression=yes

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Exe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; DestName: "THIRD-PARTY-NOTICES.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Name}.exe"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#Name}.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Name}.exe"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  EventModifyState = 2;
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function OpenEvent(Access: LongWord; Inherit: Boolean; Name: String): THandle; external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Boolean; external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean; external 'CloseHandle@kernel32.dll stdcall';

function IsRunning: Boolean;
begin
  Result := CheckForMutexes('Local\{#Instance}');
end;

{ Asks the app to exit as if Exit was chosen in the tray. It may still have to undo an unconfirmed layout. }
function CloseApp: Boolean;
var
  Event: THandle;
  Waited: Integer;
begin
  while IsRunning do
  begin
    Event := OpenEvent(EventModifyState, False, 'Local\{#Instance}.Exit');
    if Event <> 0 then
    begin
      SetEvent(Event);
      CloseHandle(Event);
      Waited := 0;
      while IsRunning and (Waited < 20000) do
      begin
        Sleep(200);
        Waited := Waited + 200;
      end;
      { The process ends a moment after it released its name. }
      Sleep(1000);
    end;
    if IsRunning and (SuppressibleMsgBox('{#Name} is still running. Right-click its icon in the system tray, choose Exit, and then Retry.',
      mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY) then
    begin
      Result := False;
      exit;
    end;
  end;
  Result := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not CloseApp then Result := '{#Name} is still running.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseApp;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Command: String;
begin
  if Step <> usPostUninstall then exit;

  { Only our own entry: another copy of the app may be the one that starts with Windows. }
  if RegQueryStringValue(HKCU, RunKey, '{#Name}', Command) and (Pos(Lowercase(ExpandConstant('"{app}\')), Lowercase(Command)) = 1) then
    RegDeleteValue(HKCU, RunKey, '{#Name}');

  if SuppressibleMsgBox('Also delete your settings and saved configurations?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
  begin
    DelTree(ExpandConstant('{userappdata}\{#Instance}'), True, True, True);
    DelTree(ExpandConstant('{localappdata}\{#Instance}'), True, True, True);
  end;
end;
