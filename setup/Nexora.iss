#ifndef PublishDir
  #error "Supply /DPublishDir=<absolute folder containing the published application>"
#endif
#ifndef OutputFolder
  #error "Supply /DOutputFolder=<absolute artifact output folder>"
#endif
#ifndef BuildVersion
  #error "Supply /DBuildVersion=<major.minor.patch>"
#endif

#define AppExe "Nexora.exe"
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
MinVersion=10.0.22000
UninstallDisplayIcon={app}\{#AppExe}
OutputDir={#OutputFolder}
OutputBaseFilename=NEXORA-{#BuildVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
AppMutex=Local\NEXORA.Foundation.v1
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\NEXORA"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; Description: "Launch NEXORA"; Flags: nowait postinstall skipifsilent unchecked

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, ExistingCommand, InstalledCommand: String;
begin
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if CurUninstallStep <> usUninstall then
    Exit;
  InstalledCommand := '"' + AddBackslash(ExpandConstant('{app}')) + 'Nexora.exe" --tray';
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
