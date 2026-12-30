; CaseSnap MCP per-user Windows x64 installer (Inno Setup 6)
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\stage\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\dist"
#endif

[Setup]
AppId={{7E8B4D21-9A3C-4C1B-8E55-4B9E3E5F2C10}
AppName=CaseSnap MCP
AppVersion={#AppVersion}
AppPublisher=CaseSnap
DefaultDirName={localappdata}\casesnap-mcp\app
DefaultGroupName=CaseSnap MCP
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=casesnap-mcp-setup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\CaseSnap.Server.exe
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\CaseSnap MCP\CaseSnap MCP Setup & Repair"; Filename: "{app}\CaseSnap.Server.exe"; Parameters: "setup"; WorkingDir: "{app}"
Name: "{userprograms}\CaseSnap MCP\CaseSnap MCP Doctor"; Filename: "{app}\CaseSnap.Server.exe"; Parameters: "doctor"; WorkingDir: "{app}"
Name: "{userprograms}\CaseSnap MCP\Uninstall CaseSnap MCP"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\CaseSnap.Server.exe"; Parameters: "{code:GetSetupArgs}"; WorkingDir: "{app}"; Description: "Launch CaseSnap MCP setup and connect AI clients"; Flags: postinstall nowait skipifsilent; Check: ShouldRunSetupInteractive
Filename: "{app}\CaseSnap.Server.exe"; Parameters: "{code:GetSetupArgs}"; WorkingDir: "{app}"; Flags: runhidden waituntilterminated; Check: ShouldRunSetupSilent

[UninstallRun]
Filename: "{app}\CaseSnap.Server.exe"; Parameters: "uninstall"; WorkingDir: "{app}"; RunOnceId: "CaseSnapMcpUninstall"; Flags: runhidden waituntilterminated; Check: FileExists(ExpandConstant('{app}\CaseSnap.Server.exe'))

[Code]
function HasSwitch(const SwitchName: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    if CompareText(ParamStr(I), SwitchName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function GetSwitchValue(const Prefix, DefaultValue: String): String;
var
  I: Integer;
  Arg: String;
begin
  Result := DefaultValue;
  for I := 1 to ParamCount do
  begin
    Arg := ParamStr(I);
    if CompareText(Copy(Arg, 1, Length(Prefix)), Prefix) = 0 then
    begin
      Result := Copy(Arg, Length(Prefix) + 1, MaxInt);
      Exit;
    end;
  end;
end;

function ShouldRunSetupInteractive(): Boolean;
begin
  Result := (not HasSwitch('/NOSETUP')) and (not WizardSilent());
end;

function ShouldRunSetupSilent(): Boolean;
begin
  Result := (not HasSwitch('/NOSETUP')) and WizardSilent();
end;

function GetSetupArgs(Param: String): String;
begin
  Result := GetSwitchValue('/SETUPARGS=', 'setup');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ServerExe: String;
  ResultCode: Integer;
begin
  Result := '';
  ServerExe := ExpandConstant('{app}\CaseSnap.Server.exe');
  if FileExists(ServerExe) then
  begin
    Exec(ServerExe, 'stop', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
