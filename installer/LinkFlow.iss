; Instalador do LinkFlow (Inno Setup 6). Gerado por scripts\release.ps1, que define
; AppVersion e SourceDir (pasta publicada self-contained, não precisa de .NET instalado).

#ifdef PreflightFixture
  #error PreflightFixture is allowed only in tests/InstallerPreflightFixture.iss, never in the product installer.
#endif

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\release\LinkFlow"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\release"
#endif
#ifndef OfficialSigning
  #ifndef DevelopmentBuild
    #define DevelopmentBuild 1
  #endif
#endif
#define AppGuid "6F1A3C2E-8B4D-4E7A-9C51-2D7F0B9E4A13"

[Setup]
AppId={{{#AppGuid}}
AppName=LinkFlow
AppVersion={#AppVersion}
#ifdef DevelopmentBuild
AppVerName=LinkFlow {#AppVersion} (Development - unsigned)
#else
AppVerName=LinkFlow {#AppVersion}
#endif
AppPublisher=LucasCamy
AppPublisherURL=https://github.com/LucasCamy/LinkFlow
AppSupportURL=https://github.com/LucasCamy/LinkFlow/issues
AppUpdatesURL=https://github.com/LucasCamy/LinkFlow/releases
UsePreviousTasks=yes
DefaultDirName={autopf}\LinkFlow
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
#ifdef DevelopmentBuild
OutputBaseFilename=LinkFlow-Dev-Setup-{#AppVersion}
#else
OutputBaseFilename=LinkFlow-Setup-{#AppVersion}
#endif
#ifdef OfficialSigning
SignTool=linkflow
SignedUninstaller=yes
#endif
SetupIconFile=..\src\LinkFlow.App\Assets\linkflow.ico
UninstallDisplayIcon={app}\LinkFlow.App.exe
UninstallDisplayName=LinkFlow
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupMutex=Global\LinkFlow.Setup
UsedUserAreasWarning=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName=LinkFlow

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ptbr.TaskService=Instalar o serviço do Windows (recomendado: o controle roda sem a janela aberta e inicia antes do logon)
en.TaskService=Install the Windows service (recommended: control runs without the window and starts before logon)
ptbr.TaskAutostart=Abrir o LinkFlow na bandeja ao entrar no Windows
en.TaskAutostart=Open LinkFlow in the tray when signing in to Windows
ptbr.StatusService=Instalando e iniciando o serviço LinkFlow...
en.StatusService=Installing and starting the LinkFlow service...
ptbr.LaunchApp=Abrir o LinkFlow
en.LaunchApp=Open LinkFlow
ptbr.UpdateTargetError=Abra a instalação atual do LinkFlow e verifique novamente se há uma versão mais recente.
en.UpdateTargetError=Open the installed copy of LinkFlow and check again for a newer version.
ptbr.CloseAppError=Não foi possível fechar o LinkFlow. Encerre o aplicativo pela bandeja e tente novamente.
en.CloseAppError=Could not close LinkFlow. Exit the app from the system tray and try again.
ptbr.AppStillRunningError=A saída completa do LinkFlow não pôde ser confirmada. O serviço ainda não foi parado e os arquivos não foram substituídos. Encerre o aplicativo pela bandeja e tente novamente. Se o processo continuar preso, reinicie o Windows antes de atualizar.
en.AppStillRunningError=LinkFlow's complete exit could not be confirmed. The service has not been stopped and no files have been replaced. Exit the app from the tray and retry. If its process remains stuck, restart Windows before updating.
ptbr.StopServiceError=Não foi possível parar o serviço do LinkFlow. Tente novamente.
en.StopServiceError=Could not stop the LinkFlow service. Try again.
ptbr.StartServiceError=Não foi possível reiniciar o serviço do LinkFlow. Você pode tentar de novo nas configurações do aplicativo.
en.StartServiceError=Could not restart the LinkFlow service. You can try again in the app settings.
ptbr.ReopenError=Abra o LinkFlow pelo menu Iniciar.
en.ReopenError=Open LinkFlow from the Start menu.

[Tasks]
Name: "service"; Description: "{cm:TaskService}"
Name: "autostart"; Description: "{cm:TaskAutostart}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\LinkFlow"; Filename: "{app}\LinkFlow.App.exe"
Name: "{autodesktop}\LinkFlow"; Filename: "{app}\LinkFlow.App.exe"; Tasks: desktopicon; Check: IsManualSetup

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "LinkFlow"; \
    ValueData: """{app}\LinkFlow.App.exe"" --tray"; Tasks: autostart; Flags: uninsdeletevalue; Check: IsManualSetup

[Run]
Filename: "{app}\LinkFlow.App.exe"; Parameters: "--install-service"; StatusMsg: "{cm:StatusService}"; \
    Flags: runhidden waituntilterminated; Tasks: service; Check: ShouldInstallService
Filename: "{app}\LinkFlow.App.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\LinkFlow.App.exe"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "ExitApp"
Filename: "{app}\LinkFlow.App.exe"; Parameters: "--uninstall-service"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveService"

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
const
  UninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{{#AppGuid}}_is1';
  ServiceKey = 'SYSTEM\CurrentControlSet\Services\LinkFlowService';

var
  ReopenApp: Boolean;
  InstallServiceTask: Boolean;

#include "ProcessPreflight.iss"
#include "ServiceLifecycle.iss"

function IsAppUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:LINKFLOWUPDATE|0}') = '1');
end;

function IsManualSetup: Boolean;
begin
  Result := not IsAppUpdate;
end;

function ShouldInstallService: Boolean;
begin
  Result := InstallServiceTask;
end;

function IsNewerUpdate(const Directory, Exe: String): Boolean;
var
  Registered: String;
  ExistingVersion, SetupVersion: Int64;
begin
  Result := RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', Registered) and
    (CompareText(RemoveBackslashUnlessRoot(Registered), RemoveBackslashUnlessRoot(Directory)) = 0) and
    GetPackedVersion(Exe, ExistingVersion) and StrToVersion('{#AppVersion}', SetupVersion) and
    (ComparePackedVersion(SetupVersion, ExistingVersion) > 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Directory, Exe, Error: String;
begin
  Result := '';
  Directory := ExpandConstant('{app}');
  Exe := AddBackslash(Directory) + 'LinkFlow.App.exe';
  InstallServiceTask := not IsAppUpdate and WizardIsTaskSelected('service');
  if IsAppUpdate and not IsNewerUpdate(Directory, Exe) then
  begin
    Result := CustomMessage('UpdateTargetError');
    Exit;
  end;
  if not CaptureOriginalService(AddBackslash(Directory) + 'LinkFlow.Service.exe', Error) then
  begin
    Log('Service preflight failed: ' + Error);
    Result := CustomMessage('StopServiceError');
    Exit;
  end;
  if FileExists(Exe) and OriginalServicePresent then
    InstallServiceTask := False;
  if not PFEnsureAppExited(Exe, True, 30000, Error) then
  begin
    Log('App process preflight failed before service stop: ' + Error);
    Result := CustomMessage('AppStillRunningError') + #13#10 + Error;
    Exit;
  end;
  ReopenApp := IsAppUpdate;
  ServiceRestoreArmed := True; { before RM: restore an original running service even if RM stops it }
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Error: String;
begin
  if CurStep <> ssInstall then Exit;
  { Inno queries RM after PrepareToInstall, then calls ssInstall before
    PerformInstall/RmShutdown/file copying. Do not stop the service earlier. }
  if not PFEnsureAppExited(ExpandConstant('{app}\LinkFlow.App.exe'), False, 3000, Error) then
  begin
    Log('App reappeared or exit proof failed before installation: ' + Error);
    MsgBox(CustomMessage('AppStillRunningError') + #13#10 + Error, mbError, MB_OK);
    Abort;
  end;
  if not StopInstalledService then
  begin
    Log('Could not stop the verified LinkFlow service before file installation.');
    MsgBox(CustomMessage('StopServiceError'), mbError, MB_OK);
    Abort;
  end;
end;

procedure DeinitializeSetup;
var
  Exe, Directory: String;
  Code: Integer;
begin
  Directory := ExpandConstant('{app}');
  Exe := AddBackslash(Directory) + 'LinkFlow.App.exe';
  if not RestoreOriginalService then
    MsgBox(CustomMessage('StartServiceError'), mbError, MB_OK);
  if ReopenApp and not ExecAsOriginalUser(Exe, '', Directory, SW_SHOWNORMAL, ewNoWait, Code) then
    MsgBox(CustomMessage('ReopenError'), mbError, MB_OK);
end;
