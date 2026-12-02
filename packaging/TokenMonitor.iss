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

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupCommand: String;
begin
  if (CurUninstallStep = usUninstall) and
     RegQueryStringValue(HKCU, '{#StartupKey}', 'CodexLiveMonitor', StartupCommand) and
     (CompareText(StartupCommand, ExpandConstant('"{app}\TokenMonitor.exe" --startup')) = 0) then
    RegDeleteValue(HKCU, '{#StartupKey}', 'CodexLiveMonitor');
end;
