#ifndef PublishDir
  #error "Supply /DPublishDir=<absolute folder containing the published application>"
#endif
#ifndef OutputFolder
  #error "Supply /DOutputFolder=<absolute artifact output folder>"
#endif
#ifndef BuildVersion
  #error "Supply /DBuildVersion=<major.minor.patch>"
#endif

#ifdef RuntimeSlot
  ; An isolated app-local directory is required. Inno's uninstaller/log are not trusted CLR modules.
  #define AppExe "packages\" + RuntimeSlot + "\Nexora.exe"
  #define InstallPayload "{app}\packages\" + RuntimeSlot
#else
  #define AppExe "Nexora.exe"
  #define InstallPayload "{app}"
#endif
[Setup]
AppId=NEXORA-Desktop-PerUser
AppName=NEXORA
AppVersion={#BuildVersion}
AppPublisher=NEXORA
VersionInfoVersion={#BuildVersion}
DefaultDirName={localappdata}\Programs\NEXORA
DefaultGroupName=NEXORA
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19045
UninstallDisplayIcon={app}\{#AppExe}
OutputDir={#OutputFolder}
OutputBaseFilename=NEXORA-{#BuildVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\NEXORA.Foundation.v1
#ifdef RuntimeSlot
CloseApplications=no
#else
CloseApplications=yes
#endif
RestartApplications=no
SetupLogging=yes

[Files]
Source: "{#PublishDir}\*"; DestDir: "{#InstallPayload}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\NEXORA"; Filename: "{app}\{#AppExe}"; WorkingDir: "{#InstallPayload}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch NEXORA"; Flags: nowait postinstall skipifsilent unchecked

[Code]
#ifdef RuntimeSlot
// Refusal only. Never close, suspend or otherwise modify another process. A
// same-name false positive is preferable to replacing files under an active host.
function WinCurrentProcessId(): Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function WinProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function RuntimeStopped(): Boolean;
var
  Session: Cardinal;
  Locator, Services, Matches: Variant;
begin
  Result := False;
  try
    if not WinProcessIdToSessionId(WinCurrentProcessId(), Session) then Exit;
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');
    Matches := Services.ExecQuery('SELECT ProcessId FROM Win32_Process WHERE Name = ''nexora-host.exe'' AND SessionId = ' + IntToStr(Session));
    Result := Matches.Count = 0;
  except
    Log('Runtime stop check unavailable; refusing changes.');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not RuntimeStopped() then
    Result := 'Exit NEXORA completely from the native tray before updating.';
end;
#endif

function HasUnresolvedRecovery(): Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\NEXORA\wallpaper-rollback\wallpaper-undo.json')) or
    FileExists(ExpandConstant('{localappdata}\NEXORA\wallpaper-batch\batch-pending.json')) or
    FileExists(ExpandConstant('{localappdata}\NEXORA\customizer\pointer-trail-preview-v1.txt'));
end;

function InitializeSetup(): Boolean;
begin
#ifdef RuntimeSlot
  if not RuntimeStopped() then begin
    Result := False;
    Log('NEXORA runtime check blocked installer.');
    if not WizardSilent then MsgBox('Exit NEXORA completely from the tray, then retry. No processes were stopped.', mbError, MB_OK);
    Exit;
  end;
#endif
  Result := not HasUnresolvedRecovery();
  if not Result then begin
    Log('Install blocked: a NEXORA recovery record is still pending.');
    if not WizardSilent then
      MsgBox('Resolve the pending recovery with the NEXORA version that created it before installing this candidate.', mbError, MB_OK);
  end;
end;

function InitializeUninstall(): Boolean;
begin
#ifdef RuntimeSlot
  if not RuntimeStopped() then begin
    Result := False;
    Log('NEXORA runtime check blocked uninstaller.');
    if not UninstallSilent then MsgBox('Exit NEXORA completely from the tray before uninstalling.', mbError, MB_OK);
    Exit;
  end;
#endif
  Result := not HasUnresolvedRecovery();
  if not Result then begin
    Log('Uninstall blocked: a NEXORA recovery record is still pending.');
    if not UninstallSilent then
      MsgBox('NEXORA left the installed files and pending recovery record in place. Resolve recovery before uninstalling.', mbError, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, ExistingCommand, InstalledCommand: String;
begin
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if CurUninstallStep <> usUninstall then
    Exit;
  InstalledCommand := '"' + AddBackslash(ExpandConstant('{app}')) + '{#AppExe}" --tray';
  if not RegQueryStringValue(HKCU, RunKey, 'NEXORA', ExistingCommand) then begin
    Log('NEXORA startup value is absent or not a string.');
    Exit;
  end;
  if CompareText(ExistingCommand, InstalledCommand) <> 0 then begin
    Log('NEXORA startup value belongs to a different command; preserved.');
    Exit;
  end;
  if RegDeleteValue(HKCU, RunKey, 'NEXORA') then
    Log('Removed this installation''s startup value.')
  else
    Log('NEXORA startup value could not be removed.');
end;
