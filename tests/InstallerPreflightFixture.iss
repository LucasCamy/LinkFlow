; Compile ONLY this fixture with /DPreflightFixture. It has no product payload,
; service/registry actions or production installer entry point.
#ifndef PreflightFixture
  #error Define PreflightFixture when compiling the isolated fixture.
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\installer-preflight-fixture"
#endif

[Setup]
AppName=LinkFlow installer preflight fixture
AppVersion=1.0.0
DefaultDirName={tmp}\LinkFlowPreflightFixture
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
MinVersion=10.0.17763
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
CloseApplications=no
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=LinkFlow.PreflightFixture

[Code]
const
  ServiceKey = 'UNUSED-IN-FIXTURE';

#include "..\installer\ProcessPreflight.iss"
#include "..\installer\ServiceLifecycle.iss"

var
  FixturePassed, FixtureFailed: Integer;
  FixtureResults: String;
  FixtureSession: DWORD;

function FixtureCreateEvent(Security: THandle; ManualReset, InitialState: BOOL; Name: String): THandle;
  external 'CreateEventW@kernel32.dll stdcall';
function FixtureOpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function FixtureCreateMutex(Security: THandle; InitialOwner: BOOL; Name: String): THandle;
  external 'CreateMutexW@kernel32.dll stdcall';
function FixtureOpenMutex(Access: DWORD; Inherit: BOOL; Name: String): THandle;
  external 'OpenMutexW@kernel32.dll stdcall';
function FixtureReleaseMutex(Handle: THandle): BOOL;
  external 'ReleaseMutex@kernel32.dll stdcall';
function FixtureCopyFile(Source, Destination: String; FailIfExists: BOOL): BOOL;
  external 'CopyFileW@kernel32.dll stdcall';

procedure FixtureAssert(Condition: Boolean; const Message: String);
begin
  if not Condition then RaiseException(Message);
end;

procedure FixtureReset;
begin
  PFTestMode := True;
  PFTestNow := 0;
  SetArrayLength(PFTestNative, 0);
  SetArrayLength(PFTestWmi, 0);
  SetArrayLength(PFTestNativeAfter, 0);
  SetArrayLength(PFTestWmiAfter, 0);
  SetArrayLength(PFTestNativeReappeared, 0);
  SetArrayLength(PFTestWmiReappeared, 0);
  PFTestDisappearAt := 1000000;
  PFTestReappearAt := 1000000;
  PFTestHandlesExitAt := 1000000;
  PFTestHandlesExited := False;
  PFTestCollectError := '';
  PFTestNativeErrorBeforeUntil := 0;
  PFTestNativeErrorAfterFrom := 0;
  PFTestNativeErrorAfterUntil := 0;
  PFTestNativeObservationFailures := 0;
  PFTestNativeErrorHandle := 777;
  PFTestReleasedErrorHandles := 0;
  PFTestSignalSucceeds := True;
  PFTestSignalled := False;
  PFTestSignalCount := 0;
  PFTestNativeExitEvent := 0;
  OriginalServiceCaptured := False;
  OriginalServicePresent := False;
  OriginalServiceRunning := False;
  ServiceRestoreArmed := False;
  OriginalServiceExe := '';
  PFTestServicePresent := True;
  PFTestServiceImage := 'C:\fixture\LinkFlow.Service.exe';
  PFTestServiceState := 'RUNNING';
  PFTestServiceStops := 0;
  PFTestServiceStarts := 0;
  PFTestServiceStopFails := False;
  PFTestServiceStartFails := False;
end;

procedure FixtureSeed(var Items: TPFProcesses; Pid, Session: DWORD; Birth: Int64; Native: Boolean);
begin
  SetArrayLength(Items, 1);
  Items[0].Pid := Pid;
  Items[0].Session := Session;
  Items[0].Birth := Birth;
  Items[0].Image := 'C:\fixture\LinkFlow.App.exe';
  Items[0].Handle := 0;
  Items[0].NativeSeen := Native;
  Items[0].WmiSeen := not Native;
end;

procedure FixtureCase(Number: Integer);
var
  Error: String;
  BirthA, BirthB: Int64;
begin
  FixtureReset;
  case Number of
    1: begin
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), Error);
      FixtureAssert(PFTestSignalCount = 0, 'No helper should be launched when no App exists.');
    end;
    2: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      FixtureSeed(PFTestWmi, 123, FixtureSession, 1000000, False);
      PFTestDisappearAt := 1000;
      PFTestHandlesExitAt := 1000;
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 3000, Error), Error);
      FixtureAssert((PFTestNow >= 1250) and (PFTestSignalCount = 1), 'Expected actual exit and two absent observations.');
    end;
    3: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      PFTestHandlesExited := True; { mutex/ack may have completed, but the process is still enumerated }
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Still-present process accepted.');
      FixtureAssert(PFTestNow <= 1250, 'Graceful wait exceeded its budget.');
    end;
    4: begin
      FixtureSeed(PFTestWmi, 123, FixtureSession, 1000000, False);
      PFTestHandlesExited := True;
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'WMI-only residual process accepted.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Failed preflight changed the service.');
      FixtureAssert(RestoreOriginalService, 'Unarmed restoration should be a no-op.');
      FixtureAssert(PFTestServiceStarts = 0, 'Failed preflight restarted the service.');
    end;
    5: begin
      FixtureSeed(PFTestWmi, 123, FixtureSession + 1, 1000000, False);
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Foreign-session process accepted.');
      FixtureAssert(PFTestSignalCount = 0, 'A foreign-session process was signalled.');
    end;
    6: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      FixtureSeed(PFTestWmi, 123, FixtureSession, 2000000, False);
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Reused PID accepted.');
      FixtureAssert(PFTestSignalCount = 0, 'Identity mismatch was signalled.');
    end;
    7: begin
      PFTestCollectError := 'fixture-wmi-unavailable';
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Unknown acquisition accepted.');
      FixtureAssert(PFTestSignalCount = 0, 'Unknown identity was signalled.');
    end;
    8: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      PFTestSignalSucceeds := False;
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Failed --exit launch accepted.');
    end;
    9: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      PFTestDisappearAt := 0;
      PFTestHandlesExitAt := 1000;
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 3000, Error), Error);
      FixtureAssert(PFTestNow >= 1250, 'Enumeration absence replaced process-handle exit proof.');
    end;
    10: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      PFTestDisappearAt := 0;
      PFTestHandlesExitAt := 0;
      PFTestReappearAt := 250;
      FixtureSeed(PFTestNativeReappeared, 124, FixtureSession, 2000000, True);
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Immediate relaunch accepted.');
      FixtureAssert(PFTestSignalCount = 1, 'Relaunched process should not be signalled again.');
    end;
    11: begin
      PFTestReappearAt := 250;
      FixtureSeed(PFTestWmiReappeared, 124, FixtureSession, 2000000, False);
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', False, 1000, Error), 'App reappearing before install accepted.');
      FixtureAssert(PFTestSignalCount = 0, 'Second preflight should never signal a newly launched App.');
    end;
    12: begin
      FixtureAssert(PFWmiBirth('20261201120000.123456+000', BirthA), 'Valid UTC birth rejected.');
      FixtureAssert(PFWmiBirth('20261201160000.123456+240', BirthB), 'Valid offset birth rejected.');
      FixtureAssert(BirthA = BirthB, 'WMI birth offset changed process identity.');
      FixtureAssert(not PFWmiBirth('20261201120000.******+000', BirthB), 'Unknown birth accepted.');
      FixtureAssert(not PFWmiBirth('20261301120000.123456+000', BirthB), 'Invalid birth date accepted.');
    end;
    13: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      FixtureAssert(StopInstalledService, 'Verified running service did not stop.');
      FixtureAssert(RestoreOriginalService, 'Stopped original service did not restore.');
      FixtureAssert((PFTestServiceStops = 1) and (PFTestServiceStarts = 1), 'Unexpected lifecycle action count.');
    end;
    14: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      PFTestServiceState := 'STOPPED'; { Restart Manager, not our stop call }
      FixtureAssert(RestoreOriginalService, 'RM-stopped service did not restore.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 1), 'RM recovery action count incorrect.');
    end;
    15: begin
      PFTestServiceState := 'STOPPED';
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      FixtureAssert(StopInstalledService and RestoreOriginalService, 'Originally stopped service failed.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Originally stopped service was started.');
    end;
    16: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      PFTestServiceImage := 'C:\another\LinkFlow.Service.exe';
      FixtureAssert(not StopInstalledService and not RestoreOriginalService, 'Foreign service image accepted.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Foreign service was controlled.');
    end;
    17: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      PFTestServiceStopFails := True;
      FixtureAssert(not StopInstalledService, 'SCM stop error accepted.');
      FixtureAssert(RestoreOriginalService, 'Still-running service should need no start.');
      FixtureAssert(PFTestServiceStarts = 0, 'Failed stop triggered unnecessary restart.');
    end;
    18: begin
      PFTestServiceState := '';
      FixtureAssert(not CaptureOriginalService(PFTestServiceImage, Error), 'Unknown original SCM state accepted.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Unknown service was changed.');
    end;
    19: begin
      PFTestServicePresent := False;
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      ServiceRestoreArmed := True;
      PFTestServicePresent := True;
      FixtureAssert(not StopInstalledService, 'Service appearing after preflight was controlled.');
      FixtureAssert(RestoreOriginalService and (PFTestServiceStarts = 0), 'Absent original service was started.');
    end;
    20: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      FixtureSeed(PFTestWmi, 123, FixtureSession, 1000000, False);
      PFTestDisappearAt := 0;
      PFTestHandlesExitAt := 0;
      PFTestNativeErrorAfterUntil := 500;
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 3000, Error), Error);
      FixtureAssert((PFTestNow >= 750) and (PFTestSignalCount = 1), 'Transient observation failed or resent exit.');
      FixtureAssert((PFTestNativeObservationFailures > 0) and
        (PFTestReleasedErrorHandles = PFTestNativeObservationFailures), 'Partial failed-scan handles were retained.');
    end;
    21: begin
      PFTestNativeErrorBeforeUntil := 500; { after a racing initial read, both providers prove absence }
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 3000, Error), Error);
      FixtureAssert((PFTestNow >= 750) and (PFTestSignalCount = 0), 'Unvalidated initial identity caused a signal or early success.');
      FixtureAssert(PFTestReleasedErrorHandles = PFTestNativeObservationFailures, 'Initial partial handles were retained.');
    end;
    22: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      PFTestNativeErrorBeforeUntil := 1000000;
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Persistent initial observation error accepted.');
      FixtureAssert((PFTestNow = 1000) and (PFTestSignalCount = 0), 'Initial retries extended deadline or signalled an unknown target.');
      FixtureAssert((Pos('process-image:123:31', Error) > 0) and
        (PFTestReleasedErrorHandles = PFTestNativeObservationFailures), 'Final error/partial-handle cleanup was lost.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Persistent observation error changed SCM.');
    end;
    23: begin
      FixtureAssert(CaptureOriginalService(PFTestServiceImage, Error), Error);
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      FixtureSeed(PFTestWmi, 123, FixtureSession, 1000000, False);
      PFTestDisappearAt := 0;
      PFTestHandlesExitAt := 0;
      PFTestNativeErrorAfterUntil := 1000000;
      FixtureAssert(not PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 1000, Error), 'Persistent post-exit error accepted as absence.');
      FixtureAssert((PFTestNow = 1000) and (PFTestSignalCount = 1), 'Post-exit retries extended deadline or resent exit.');
      FixtureAssert((Pos('process-image:123:31', Error) > 0) and
        (PFTestReleasedErrorHandles = PFTestNativeObservationFailures), 'Post-exit error/partial cleanup was lost.');
      FixtureAssert((PFTestServiceStops = 0) and (PFTestServiceStarts = 0), 'Post-exit observation error changed SCM.');
    end;
    24: begin
      FixtureSeed(PFTestNative, 123, FixtureSession, 1000000, True);
      PFTestDisappearAt := 0;
      PFTestHandlesExitAt := 0;
      PFTestNativeErrorAfterFrom := 250;
      PFTestNativeErrorAfterUntil := 500;
      FixtureAssert(PFEnsureAppExited('C:\fixture\LinkFlow.App.exe', True, 3000, Error), Error);
      FixtureAssert((PFTestNow >= 750) and (PFTestNativeObservationFailures > 0), 'Error between empty observations did not reset the streak.');
      FixtureAssert(PFTestSignalCount = 1, 'Observation recovery resent exit.');
    end;
  end;
end;

procedure FixtureRecord(const Name: String; Passed: Boolean; const Detail: String);
var
  S: String;
begin
  if Passed then FixturePassed := FixturePassed + 1 else FixtureFailed := FixtureFailed + 1;
  S := Detail;
  StringChangeEx(S, '\', '\\', True);
  StringChangeEx(S, '"', '\"', True);
  StringChangeEx(S, #13, ' ', True);
  StringChangeEx(S, #10, ' ', True);
  if FixtureResults <> '' then FixtureResults := FixtureResults + ',';
  FixtureResults := FixtureResults + '{"name":"' + Name + '","passed":';
  if Passed then FixtureResults := FixtureResults + 'true' else FixtureResults := FixtureResults + 'false';
  FixtureResults := FixtureResults + ',"detail":"' + Copy(S, 1, 1000) + '"}';
end;

function FixtureChild: Boolean;
var
  EventName, OwnExe, Ready: String;
  EventHandle, Mutex: THandle;
  Hold: Integer;
begin
  Result := False;
  EventName := ExpandConstant('{param:PREFLIGHTCHILD|}');
  if EventName = '' then Exit;
  Result := True;
  if Pos('Local\LinkFlow.PreflightFixture.', EventName) <> 1 then Exit;
  OwnExe := ExpandConstant('{srcexe}');
  Ready := ChangeFileExt(OwnExe, '.ready');
  EventHandle := FixtureOpenEvent($00100000, False, EventName);
  if EventHandle = 0 then Exit;
  Mutex := FixtureCreateMutex(0, True, EventName + '.Mutex');
  try
    if Mutex = 0 then Exit;
    FixtureReleaseMutex(Mutex); { deliberate legacy contract: mutex gone before process }
    if FileExists(Ready) or not SaveStringToFile(Ready, 'ready', False) then Exit;
    PFWaitForSingleObject(EventHandle, 10000); { the child always exits on its own }
    Hold := StrToIntDef(ExpandConstant('{param:HOLD|1200}'), 1200);
    if (Hold < 0) or (Hold > 5000) then Hold := 1200;
    Sleep(Hold);
  finally
    if Mutex <> 0 then PFCloseHandle(Mutex);
    PFCloseHandle(EventHandle);
  end;
end;

procedure FixtureNativeCase(Hold, Iteration: Integer);
var
  Source, Path, Ready, EventName, Error, ParentDirectory, Nonce, Parameters, ReadyText: String;
  ReadyJson: AnsiString;
  Code, I: Integer;
  CopyError: DWORD;
  ProcessMachine, NativeMachine: Word;
  EventHandle, Mutex: THandle;
  Started: Int64;
  Children: TPFProcesses;
  Complete, ExternalChild: Boolean;
begin
  FixtureReset;
  PFTestMode := False;
  PFWmi := nil;
  FixtureAssert(PFConnectWmi(Error), Error); { connect before starting the bounded own child }
  Nonce := IntToStr(PFGetCurrentProcessId) + '-' + IntToStr(PFGetTickCount64) + '-' + IntToStr(Iteration);
  Source := ExpandConstant('{param:NATIVECHILD|}');
  ExternalChild := Source <> '';
  if ExternalChild then
  begin
    Source := PFPath(Source);
    Path := Source;
    Ready := ExpandConstant('{tmp}\LinkFlow.PreflightReady-') + Nonce + '.ready';
  end
  else
  begin
    Source := ExpandConstant('{srcexe}');
    Path := ExpandConstant('{tmp}\LinkFlow.PreflightChild-') + Nonce + '.exe';
    Ready := ChangeFileExt(Path, '.ready');
  end;
  ParentDirectory := ExtractFileDir(Ready);
  EventName := 'Local\LinkFlow.PreflightFixture.' + Nonce;
  Log('Own fixture child: source=' + Source + '; image=' + Path + '; ready=' + Ready);
  FixtureAssert(FileExists(Source), 'Own fixture source does not exist: ' + Source);
  FixtureAssert(ForceDirectories(ParentDirectory) and DirExists(ParentDirectory),
    'Could not prepare own fixture directory: ' + ParentDirectory);
  FixtureAssert(not FileExists(Ready), 'Fixture ready target already exists.');
  { Direct CopyFileW preserves its error code; no overwrite/lock-bypassing fallback. }
  if not ExternalChild then
  begin
    FixtureAssert(not FileExists(Path), 'Fixture image target already exists.');
    if not FixtureCopyFile(Source, Path, True) then
    begin
      CopyError := PFGetLastError;
      RaiseException('Could not copy own fixture image: win32=' + IntToStr(CopyError) +
        '; source=' + Source + '; destination=' + Path);
    end;
  end;
  EventHandle := FixtureCreateEvent(0, True, False, EventName);
  FixtureAssert(EventHandle <> 0, 'Could not create own fixture event.');
  SetArrayLength(Children, 0);
  Mutex := 0;
  Complete := False;
  try
    FixtureAssert(PFNative(Path, Children, Error), Error);
    FixtureAssert(GetArrayLength(Children) = 0, 'Native helper image is already running; refusing to adopt it.');
    if ExternalChild then Parameters := '--preflight-child "' + EventName + '" "' + Ready + '" ' + IntToStr(Hold)
    else Parameters := '/VERYSILENT /SUPPRESSMSGBOXES /PREFLIGHTCHILD=' + EventName + ' /HOLD=' + IntToStr(Hold);
    FixtureAssert(Exec(Path, Parameters,
      ExtractFileDir(Path), SW_HIDE, ewNoWait, Code), 'Could not start fixture child.');
    Started := PFGetTickCount64;
    while not FileExists(Ready) and (PFGetTickCount64 - Started < 5000) do Sleep(25);
    FixtureAssert(FileExists(Ready), 'Own child did not become ready.');
    FixtureAssert(PFNative(Path, Children, Error), Error);
    FixtureAssert(GetArrayLength(Children) > 0, 'Toolhelp did not capture the own child image.');
    if ExternalChild then
    begin
      FixtureAssert(LoadStringFromFile(Ready, ReadyJson), 'Native child ready record could not be read.');
      ReadyText := ReadyJson;
      StringChangeEx(ReadyText, ' ', '', True);
      StringChangeEx(ReadyText, #9, '', True);
      StringChangeEx(ReadyText, #13, '', True);
      StringChangeEx(ReadyText, #10, '', True);
      FixtureAssert(Pos('"is64Bit":true', ReadyText) > 0, 'Native child did not report a 64-bit process.');
      for I := 0 to GetArrayLength(Children) - 1 do
      begin
        FixtureAssert(PFIsWow64Process2(Children[I].Handle, ProcessMachine, NativeMachine),
          'Could not independently validate own native child architecture.');
        FixtureAssert((ProcessMachine = $8664) or ((ProcessMachine = 0) and
          ((NativeMachine = $8664) or (NativeMachine = $AA64))), 'Native helper is not a 64-bit process.');
      end;
    end;
    Mutex := FixtureOpenMutex($00100001, False, EventName + '.Mutex');
    FixtureAssert(Mutex <> 0, 'Own child mutex is unavailable.');
    FixtureAssert(PFWaitForSingleObject(Mutex, 0) = PFWaitObject, 'Legacy mutex should already be released.');
    FixtureReleaseMutex(Mutex);
    FixtureAssert(not PFHandlesExited(Children, Error), 'Own child should still be alive after mutex release.');
    PFTestNativeExitEvent := EventHandle;
    Started := PFGetTickCount64;
    FixtureAssert(PFEnsureAppExited(Path, True, 5000, Error), Error);
    FixtureAssert(PFTestSignalCount = 1, 'Own child expired without receiving the fixture exit request.');
    FixtureAssert(PFGetTickCount64 - Started >= Hold, 'Preflight accepted mutex release before process exit.');
    Complete := True;
  finally
    PFTestNativeExitEvent := 0;
    PFSetEvent(EventHandle);
    for I := 0 to GetArrayLength(Children) - 1 do
      if PFWaitForSingleObject(Children[I].Handle, 20000) <> PFWaitObject then Complete := False;
    PFRelease(Children);
    if Mutex <> 0 then PFCloseHandle(Mutex);
    PFCloseHandle(EventHandle);
    if Complete then
    begin
      if FileExists(Ready) and not DeleteFile(Ready) then Complete := False;
      if not ExternalChild and FileExists(Path) and not DeleteFile(Path) then Complete := False;
    end;
  end;
  FixtureAssert(Complete, 'Own child exit/cleanup was not confirmed.');
end;

function InitializeSetup: Boolean;
var
  I: Integer;
  Report, Json, Error: String;
begin
  Result := False;
  if FixtureChild then Exit;
  if not PFProcessIdToSessionId(PFGetCurrentProcessId, FixtureSession) then
    RaiseException('Could not determine fixture session.');
  FixturePassed := 0;
  FixtureFailed := 0;
  FixtureResults := '';
  for I := 1 to 24 do
  begin
    Error := '';
    try FixtureCase(I); except Error := GetExceptionMessage; end;
    FixtureRecord('policy-' + IntToStr(I), Error = '', Error);
  end;
  Error := '';
  try FixtureNativeCase(1200, 0); except Error := GetExceptionMessage; end;
  FixtureRecord('native-released-mutex-still-live', Error = '', Error);
  for I := 1 to 3 do
  begin
    Error := '';
    try FixtureNativeCase(0, I); except Error := GetExceptionMessage; end;
    FixtureRecord('native-rapid-exit-' + IntToStr(I), Error = '', Error);
  end;
  Json := '{"passed":' + IntToStr(FixturePassed) + ',"failed":' + IntToStr(FixtureFailed) +
    ',"productHardwareOrServiceActions":false,"cases":[' + FixtureResults + ']}';
  Report := ExpandConstant('{param:REPORT|}');
  if Report = '' then RaiseException('Specify /REPORT=<new JSON file> for the isolated fixture.');
  if FileExists(Report) then RaiseException('Refusing to overwrite an existing fixture report.');
  if not SaveStringToFile(Report, Json, False) then RaiseException('Could not save fixture report.');
  if FixtureFailed <> 0 then RaiseException('Installer preflight fixture failed; see report.');
  Result := True;
end;
