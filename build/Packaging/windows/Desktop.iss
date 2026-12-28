[Setup]
AppId={{01B12F46-AC3D-4268-B0F9-2094CC2DB504}
AppName=AI Client Desktop
AppVersion={#Version}
DefaultDirName={localappdata}\Programs\AI Client Desktop
DefaultGroupName=AI Client
PrivilegesRequired=lowest
ArchitecturesAllowed={#Architecture}
OutputDir={#OutputDir}
OutputBaseFilename={#BaseName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern dynamic
SetupIconFile=..\..\..\src\AI.Desktop\Assets\app-icon.ico
WizardImageFile=..\..\..\src\AI.Desktop\Assets\app-icon.png
WizardSmallImageFile=..\..\..\src\AI.Desktop\Assets\app-icon.png
CloseApplications=yes
#ifdef LocalAiDir
; Built only into the Local AI installer. It is run to get the model, so it opens on the default that
; installs it, not on the setup type and components remembered from the regular installer, which never
; offers it.
UsePreviousSetupType=no
#endif

[Components]
Name: "main"; Description: "Application"; Types: full compact custom; Flags: fixed
#ifdef LocalAiDir
Name: "localai"; Description: "Local AI: offline Qwen3.5 2B model"; Types: full
#endif

#include "McpComponents.iss"

[Files]
Source: "{#SourceDir}\stop-installed-app.ps1"; Flags: dontcopy noencryption
Source: "{#SourceDir}\*"; DestDir: "{app}"; Excludes: "local-ai\*,mcp\components\*,mcp\assist\*"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef LocalAiDir
Source: "{#LocalAiDir}\*"; DestDir: "{app}\local-ai"; Components: localai; Flags: ignoreversion recursesubdirs createallsubdirs
#endif

[InstallDelete]
#ifdef LocalAiDir
; Local AI is optional: clearing the component on a later install removes a copy an earlier one put there.
; The regular installer, which updates use, has no component and leaves an installed one alone.
Type: filesandordirs; Name: "{app}\local-ai"; Components: not localai
#endif
; The retired optional C# scripting tools lived here; C# scripts now run in the built-in tools.
Type: filesandordirs; Name: "{app}\mcp-csharp"

[Icons]
Name: "{autoprograms}\AI Client"; Filename: "{app}\AI.Desktop.exe"

[Run]
Filename: "{app}\AI.Desktop.exe"; Description: "Start AI Client"; Flags: nowait postinstall skipifsilent

[Code]
#include "ApplicationBranding.iss"

function StopDesktop(ScriptPath: String): Boolean;
var
  ExitCode: Integer;
  Arguments: String;
begin
  Arguments := '-NoProfile -ExecutionPolicy Bypass -File "' + ScriptPath +
    '" "' + ExpandConstant('{app}') + '" AI.Desktop.exe';
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    Arguments, '', SW_HIDE, ewWaitUntilTerminated, ExitCode) and (ExitCode = 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  ExtractTemporaryFile('stop-installed-app.ps1');
  if StopDesktop(ExpandConstant('{tmp}\stop-installed-app.ps1')) then
    Result := ''
  else
    Result := 'Close AI Client Desktop before continuing.';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usUninstall) and
    not StopDesktop(ExpandConstant('{app}\stop-installed-app.ps1')) then
  begin
    MsgBox('Close AI Client Desktop before uninstalling it.', mbError, MB_OK);
    Abort;
  end;
end;
