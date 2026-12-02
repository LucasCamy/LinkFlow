// The original state is captured before Restart Manager runs. Restoration also
// covers an RM-initiated stop, and always rechecks the registered image path.
var
  OriginalServiceCaptured, OriginalServicePresent, OriginalServiceRunning: Boolean;
  ServiceRestoreArmed: Boolean;
  OriginalServiceExe: String;

#ifdef PreflightFixture
var
  PFTestServiceImage, PFTestServiceState: String;
  PFTestServicePresent, PFTestServiceStopFails, PFTestServiceStartFails: Boolean;
  PFTestServiceStops, PFTestServiceStarts: Integer;
#endif

function RegisteredServiceImage(var Image: String): Boolean;
begin
#ifdef PreflightFixture
  Result := PFTestServicePresent;
  Image := PFTestServiceImage;
#else
  Result := RegQueryStringValue(HKLM64, ServiceKey, 'ImagePath', Image);
#endif
end;

function ServiceRegistrationExists: Boolean;
begin
#ifdef PreflightFixture
  Result := PFTestServicePresent;
#else
  Result := RegKeyExists(HKLM64, ServiceKey);
#endif
end;

function ServiceImageMatches(const Image, Expected: String): Boolean;
var
  S: String;
begin
  S := Trim(Image);
  if (Length(S) >= 2) and (S[1] = '"') and (S[Length(S)] = '"') then
    S := Copy(S, 2, Length(S) - 2);
  { Arguments or another installation do not identify our service. }
  Result := PFSamePath(S, Expected);
end;

function QueryServiceState: String;
var
  Code, I: Integer;
  Output: TExecOutput;
begin
#ifdef PreflightFixture
  Result := PFTestServiceState;
#else
  Result := '';
  if not ExecAndCaptureOutput(ExpandConstant('{sys}\sc.exe'), 'query LinkFlowService', '', SW_HIDE,
    ewWaitUntilTerminated, Code, Output) then Exit;
  if (Code <> 0) or Output.Error then Exit;
  { The field label is localized; the state after the colon is fixed. }
  for I := 0 to GetArrayLength(Output.StdOut) - 1 do
  begin
    if Pos(' RUNNING', Output.StdOut[I]) > 0 then Result := 'RUNNING';
    if Pos(' START_PENDING', Output.StdOut[I]) > 0 then Result := 'START_PENDING';
    if Pos(' STOP_PENDING', Output.StdOut[I]) > 0 then Result := 'STOP_PENDING';
    if Pos(' STOPPED', Output.StdOut[I]) > 0 then Result := 'STOPPED';
  end;
#endif
end;

function WaitForServiceState(const TargetState: String): Boolean;
var
  I: Integer;
  State: String;
begin
  Result := False;
  for I := 1 to 40 do
  begin
    State := QueryServiceState;
    Result := State = TargetState;
    if Result or (State = '') then Exit;
    PFPause(500);
  end;
end;

function RunServiceControl(const Action: String): Boolean;
var
  Code: Integer;
begin
#ifdef PreflightFixture
  Result := False;
  if Action = 'stop' then
  begin
    PFTestServiceStops := PFTestServiceStops + 1;
    if PFTestServiceStopFails then Exit;
    PFTestServiceState := 'STOPPED';
  end
  else if Action = 'start' then
  begin
    PFTestServiceStarts := PFTestServiceStarts + 1;
    if PFTestServiceStartFails then Exit;
    PFTestServiceState := 'RUNNING';
  end
  else Exit;
  Result := True;
#else
  Result := ExecAndLogOutput(ExpandConstant('{sys}\sc.exe'), Action + ' LinkFlowService', '', SW_HIDE,
    ewWaitUntilTerminated, Code, nil) and
    ((Code = 0) or ((Action = 'stop') and (Code = 1062)) or
     ((Action = 'start') and (Code = 1056)));
#endif
end;

function CaptureOriginalService(const Expected: String; var Error: String): Boolean;
var
  Image, State: String;
begin
  Result := False;
  if OriginalServiceCaptured then
  begin
    Result := PFSamePath(OriginalServiceExe, Expected);
    if not Result then Error := 'service-target-changed';
    Exit;
  end;
  OriginalServiceExe := Expected;
  OriginalServicePresent := ServiceRegistrationExists;
  OriginalServiceRunning := False;
  if OriginalServicePresent then
  begin
    if not RegisteredServiceImage(Image) or not ServiceImageMatches(Image, Expected) then
    begin Error := 'service-image-mismatch'; Exit; end;
    State := QueryServiceState;
    if (State <> 'RUNNING') and (State <> 'STOPPED') then
    begin Error := 'service-original-state-unknown:' + State; Exit; end;
    OriginalServiceRunning := State = 'RUNNING';
  end;
  OriginalServiceCaptured := True;
  Log('Original LinkFlow service state captured: present=' + IntToStr(Ord(OriginalServicePresent)) +
    ', running=' + IntToStr(Ord(OriginalServiceRunning)));
  Result := True;
end;

function StopInstalledService: Boolean;
var
  Image, State: String;
begin
  Result := False;
  if not OriginalServiceCaptured then Exit;
  if not OriginalServicePresent then
  begin
    { A service appearing after preflight is an identity change, not a new target. }
    Result := not ServiceRegistrationExists;
    Exit;
  end;
  if not RegisteredServiceImage(Image) or not ServiceImageMatches(Image, OriginalServiceExe) then Exit;
  State := QueryServiceState;
  if State = 'STOPPED' then begin Result := True; Exit; end;
  if (State <> 'RUNNING') and (State <> 'STOP_PENDING') then Exit;
  if (State = 'RUNNING') and not RunServiceControl('stop') then Exit;
  Result := WaitForServiceState('STOPPED');
end;

function RestoreOriginalService: Boolean;
var
  Image, State: String;
begin
  Result := True;
  if not ServiceRestoreArmed or not OriginalServiceCaptured or
    not OriginalServicePresent or not OriginalServiceRunning then Exit;
  Result := False;
  if not RegisteredServiceImage(Image) or not ServiceImageMatches(Image, OriginalServiceExe) then Exit;
  State := QueryServiceState;
  if State = 'RUNNING' then begin Result := True; Exit; end;
  if State = 'START_PENDING' then begin Result := WaitForServiceState('RUNNING'); Exit; end;
  if State = 'STOP_PENDING' then
    if not WaitForServiceState('STOPPED') then Exit;
  if (State <> 'STOPPED') and (State <> 'STOP_PENDING') then Exit;
  Result := RunServiceControl('start') and WaitForServiceState('RUNNING');
end;
