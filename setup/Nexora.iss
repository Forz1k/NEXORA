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
// Refusal only: the worker and Studio share Nexora.exe and the worker starts
// before the Studio mutex. Never infer ownership from a command line or kill a PID.
const
  Registration = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1';
type
  // The script ABI follows the installer process, not the x64 product/install mode.
#if Ver >= EncodeVer(7, 0, 0)
  TGuardNativeInt = NativeInt;
#else
  // Inno Setup 6 runs a 32-bit process, also on x64 Windows.
  TGuardNativeInt = Integer;
#endif
  TGuardFileInfo = record
    Attr, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh: Cardinal;
    Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow: Cardinal;
  end;
function WinCurrentProcessId(): Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function WinProcessIdToSessionId(ProcessId: Cardinal; var SessionId: Cardinal): LongBool;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function GuardDriveType(Root: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';
function GuardOpen(Path: String; Access, Share: Cardinal; Security: TGuardNativeInt;
  Disposition, Flags: Cardinal; Template: TGuardNativeInt): TGuardNativeInt;
  external 'CreateFileW@kernel32.dll stdcall';
function GuardInfo(Handle: TGuardNativeInt; var Info: TGuardFileInfo): LongBool;
  external 'GetFileInformationByHandle@kernel32.dll stdcall';
function GuardFinalPath(Handle: TGuardNativeInt; Buffer: String; Capacity, Flags: Cardinal): Cardinal;
  external 'GetFinalPathNameByHandleW@kernel32.dll stdcall';
function GuardClose(Handle: TGuardNativeInt): LongBool;
  external 'CloseHandle@kernel32.dll stdcall';
function GuardCompare(First: String; FirstLen: Integer; Second: String;
  SecondLen: Integer; IgnoreCase: LongBool): Integer;
  external 'CompareStringOrdinal@kernel32.dll stdcall';

function FinalLocalName(Path: String; Directory: Boolean; var Name: String): Boolean;
var
  H: TGuardNativeInt;
  Count: Cardinal;
  Info: TGuardFileInfo;
begin
  Result := False;
  Name := '';
  // Do not open a network path reported by an unrelated process.
  if (Length(Path) < 3) or (Copy(Path, 2, 2) <> ':\') then Exit;
  if GuardDriveType(Copy(Path, 1, 3)) <> 3 then Exit;
  if Directory then Path := RemoveBackslashUnlessRoot(Path);
  H := GuardOpen(Path, $80, 7, 0, 3, $02000000, 0);
  if H = -1 then Exit;
  try
    if not GuardInfo(H, Info) then Exit;
    if Directory <> ((Info.Attr and $10) <> 0) then Exit;
    if (not Directory) and (Info.Links <> 1) then Exit;
    SetLength(Name, 32768);
    // VOLUME_NAME_GUID + FILE_NAME_NORMALIZED avoids 8.3, drive and junction aliases.
    Count := GuardFinalPath(H, Name, 32768, 1);
    if (Count = 0) or (Count >= 32768) then Exit;
    SetLength(Name, Count);
    Result := True;
  finally
    GuardClose(H);
  end;
end;

function OutsideRoot(Image, Root: String): Boolean;
var
  Prefix: String;
  Compared: Integer;
begin
  Result := False;
  if not FinalLocalName(Root, True, Prefix) then Exit;
  Prefix := AddBackslash(Prefix);
  if Length(Image) < Length(Prefix) then begin Result := True; Exit; end;
  Compared := GuardCompare(Image, Length(Prefix), Prefix, Length(Prefix), True);
  // Comparison failure is ambiguous, not evidence that the file is foreign.
  Result := (Compared = 1) or (Compared = 3);
end;

function RuntimeStopped(Target: String): Boolean;
var
  Session: Cardinal;
  Locator, Services, Matches, Row, ImageValue: Variant;
  I, Count: Integer;
  RegisteredRoot, DefaultRoot, Image: String;
begin
  Result := False;
  try
    if not WinProcessIdToSessionId(WinCurrentProcessId(), Session) then Exit;
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Services := Locator.ConnectServer('', 'root\CIMV2');
    Matches := Services.ExecQuery('SELECT ExecutablePath FROM Win32_Process WHERE ' +
      '(Name = ''nexora-host.exe'' OR Name = ''Nexora.exe'' OR Name = ''Nexora.Connect.exe'') AND SessionId = ' + IntToStr(Session));
    Count := Matches.Count;
    if (Count < 0) or (Count > 128) then Exit;
    DefaultRoot := ExpandConstant('{localappdata}\Programs\NEXORA');
    RegisteredRoot := '';
    if RegKeyExists(HKCU, Registration) then
      if not RegQueryStringValue(HKCU, Registration, 'InstallLocation', RegisteredRoot) or
        (RegisteredRoot = '') then Exit;
    for I := 0 to Count - 1 do begin
      Row := Matches.ItemIndex(I);
      ImageValue := Row.ExecutablePath;
      if VarIsNull(ImageValue) or VarIsEmpty(ImageValue) then Exit;
      if not FinalLocalName(ImageValue, False, Image) then Exit;
      if (RegisteredRoot <> '') and not OutsideRoot(Image, RegisteredRoot) then Exit;
      if DirExists(DefaultRoot) and not OutsideRoot(Image, DefaultRoot) then Exit;
      if (Target <> '') and DirExists(Target) and not OutsideRoot(Image, Target) then Exit;
    end;
    Result := True;
  except
    Log('Runtime identity check unavailable; refusing changes.');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not RuntimeStopped(ExpandConstant('{app}')) then
    Result := 'Exit NEXORA and its Connect window completely before updating.';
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
  if not RuntimeStopped('') then begin
    Result := False;
    Log('NEXORA runtime check blocked installer.');
    if not WizardSilent then MsgBox('Exit NEXORA and Connect completely, then retry. No processes were stopped.', mbError, MB_OK);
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
  if not RuntimeStopped(ExpandConstant('{app}')) then begin
    Result := False;
    Log('NEXORA runtime check blocked uninstaller.');
    if not UninstallSilent then MsgBox('Exit NEXORA and Connect completely before uninstalling.', mbError, MB_OK);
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
