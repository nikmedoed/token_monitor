#define AppName "Codex Live Monitor"
#define StartupKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId=CodexLiveMonitor
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\{#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed={#AppArchitecture}
ArchitecturesInstallIn64BitMode={#AppArchitecture}
MinVersion=10.0.19045
SetupIconFile=..\TokenMonitor.ico
UninstallDisplayIcon={app}\TokenMonitor.exe
CloseApplications=yes
RestartApplications=no
Compression=lzma2/fast

[Files]
Source: "{#AppBinary}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\TokenMonitor.exe"; Parameters: "--requests"

[Registry]
Root: HKCU; Subkey: "Software\Codex Live Monitor"; ValueType: string; ValueName: "InstalledExecutable"; ValueData: "{app}\TokenMonitor.exe"; Flags: uninsdeletevalue uninsdeletekeyifempty

[Run]
Filename: "{app}\TokenMonitor.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\TokenMonitor.exe"; Parameters: "{code:UpdateArguments}"; Flags: nowait skipifnotsilent; Check: IsMonitorUpdate

[Code]
function OpenProcess(Access: LongWord; InheritHandle: Boolean; ProcessId: LongWord): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function UpdateParentId: Integer;
begin
  Result := StrToIntDef(ExpandConstant('{param:TOKENMONITORUPDATE|0}'), 0);
end;

function IsMonitorUpdate: Boolean;
begin
  Result := UpdateParentId > 0;
end;

function UpdateArguments(Param: String): String;
begin
  Result := '';
  if ExpandConstant('{param:TOKENMONITORCOMPACT|0}') = '1' then
    Result := '--compact';
end;

function InitializeSetup: Boolean;
var
  Parent: THandle;
begin
  Result := True;
  if not IsMonitorUpdate then
    Exit;

  { Wait for the monitor to release its executable before Setup replaces it. }
  Parent := OpenProcess($00100000, False, UpdateParentId);
  if Parent <> 0 then
  begin
    Result := WaitForSingleObject(Parent, 30000) = 0;
    CloseHandle(Parent);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if (CurUninstallStep = usUninstall) and
     RegQueryStringValue(HKCU, '{#StartupKey}', 'CodexLiveMonitor', StartupCommand) and
     (CompareText(StartupCommand, ExpandConstant('"{app}\TokenMonitor.exe" --startup')) = 0) then
    RegDeleteValue(HKCU, '{#StartupKey}', 'CodexLiveMonitor');
end;
