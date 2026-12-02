// Shared by the production installer and the separately compiled fixture.
// No termination API is imported. A mutex acknowledgement is not process-exit proof.
// WMI deliberately complements Toolhelp: an exiting process can remain visible to
// Win32_Process/Restart Manager after OpenProcess has stopped finding its PID.

const
  PFMaxProcesses = 64;
  PFMaxSnapshotEntries = 16384;
  PFQueryAccess = $00101000; { SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION }
  PFWaitObject = 0;
  PFWaitTimeout = 258;
  PFWbemFalse = 1;
  PFWbemTimedOut = $00040004;

type
  TPFProcess = record
    Pid: DWORD;
    Session: DWORD;
    Birth: Int64; { UTC FILETIME ticks; WMI has microsecond precision }
    Image: String;
    Handle: THandle;
    NativeSeen: Boolean;
    WmiSeen: Boolean;
  end;
  TPFProcesses = array of TPFProcess;
  TPFEntryBuffer = array[0..567] of Byte;
  TPFSystemTime = record
    Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds: Word;
  end;

  IPFWbemObject = interface(IUnknown)
    '{DC12A681-737F-11CF-884D-00AA004B2E24}'
    procedure GetQualifierSetUnused;
    function Get(Name: String; Flags: Longint; out Value: Variant;
      out CimType, Flavor: Longint): HResult;
  end;
  IPFWbemEnumerator = interface(IUnknown)
    '{027947E1-D731-11CE-A357-000000000001}'
    procedure ResetUnused;
    function Next(Timeout: Longint; Count: DWORD; out Item: IPFWbemObject;
      out Returned: DWORD): HResult;
  end;
  IPFWbemServices = interface(IUnknown)
    '{9556DC99-828C-11CF-A37E-00AA003240C7}'
    procedure OpenNamespaceUnused;
    procedure CancelAsyncCallUnused;
    procedure QueryObjectSinkUnused;
    procedure GetObjectUnused;
    procedure GetObjectAsyncUnused;
    procedure PutClassUnused;
    procedure PutClassAsyncUnused;
    procedure DeleteClassUnused;
    procedure DeleteClassAsyncUnused;
    procedure CreateClassEnumUnused;
    procedure CreateClassEnumAsyncUnused;
    procedure PutInstanceUnused;
    procedure PutInstanceAsyncUnused;
    procedure DeleteInstanceUnused;
    procedure DeleteInstanceAsyncUnused;
    procedure CreateInstanceEnumUnused;
    procedure CreateInstanceEnumAsyncUnused;
    function ExecQuery(Language, Query: WideString; Flags: Longint;
      Context: THandle; out Items: IPFWbemEnumerator): HResult;
  end;
  IPFWbemLocator = interface(IUnknown)
    '{DC12A687-737F-11CF-884D-00AA004B2E24}'
    function ConnectServer(Namespace: WideString; User, Password, Locale: THandle;
      Flags: Longint; Authority, Context: THandle;
      out Services: IPFWbemServices): HResult;
  end;

var
  PFWmi: IPFWbemServices;

#ifdef PreflightFixture
var
  PFTestMode: Boolean;
  PFTestNow: Int64;
  PFTestNative, PFTestWmi: TPFProcesses;
  PFTestNativeAfter, PFTestWmiAfter: TPFProcesses;
  PFTestNativeReappeared, PFTestWmiReappeared: TPFProcesses;
  PFTestDisappearAt, PFTestReappearAt, PFTestHandlesExitAt: Int64;
  PFTestCollectError: String;
  PFTestNativeErrorBeforeUntil, PFTestNativeErrorAfterFrom, PFTestNativeErrorAfterUntil: Int64;
  PFTestNativeObservationFailures: Integer;
  PFTestNativeErrorHandle: THandle;
  PFTestReleasedErrorHandles: Integer;
  PFTestSignalSucceeds, PFTestSignalled, PFTestHandlesExited: Boolean;
  PFTestNativeExitEvent: THandle;
  PFTestSignalCount: Integer;
#endif

function PFGetCurrentProcess: THandle;
  external 'GetCurrentProcess@kernel32.dll stdcall';
function PFGetCurrentProcessId: DWORD;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function PFGetTickCount64: Int64;
  external 'GetTickCount64@kernel32.dll stdcall';
function PFGetLastError: DWORD;
  external 'GetLastError@kernel32.dll stdcall';
function PFCloseHandle(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';
function PFOpenProcess(Access: DWORD; Inherit: BOOL; Pid: DWORD): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function PFWaitForSingleObject(Handle: THandle; Milliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function PFProcessIdToSessionId(Pid: DWORD; out Session: DWORD): BOOL;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function PFQueryFullProcessImageName(Process: THandle; Flags: DWORD;
  Image: String; var Size: DWORD): BOOL;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function PFGetProcessTimes(Process: THandle; out Birth, Exited, Kernel, User: TFileTime): BOOL;
  external 'GetProcessTimes@kernel32.dll stdcall';
function PFCreateToolhelp32Snapshot(Flags, Pid: DWORD): THandle;
  external 'CreateToolhelp32Snapshot@kernel32.dll stdcall';
function PFProcess32First(Snapshot: THandle; var Entry: TPFEntryBuffer): BOOL;
  external 'Process32FirstW@kernel32.dll stdcall';
function PFProcess32Next(Snapshot: THandle; var Entry: TPFEntryBuffer): BOOL;
  external 'Process32NextW@kernel32.dll stdcall';
function PFIsWow64Process2(Process: THandle; out ProcessMachine, NativeMachine: Word): BOOL;
  external 'IsWow64Process2@kernel32.dll stdcall';
function PFSystemTimeToFileTime(var Time: TPFSystemTime; out FileTime: TFileTime): BOOL;
  external 'SystemTimeToFileTime@kernel32.dll stdcall';
function PFCoSetProxyBlanket(Proxy: IUnknown; Authentication, Authorization: DWORD;
  Principal: THandle; Level, Impersonation: DWORD; AuthenticationInfo: THandle;
  Capabilities: DWORD): HResult;
  external 'CoSetProxyBlanket@ole32.dll stdcall';
#ifdef PreflightFixture
function PFSetEvent(Event: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
#endif

function PFNow: Int64;
begin
#ifdef PreflightFixture
  if PFTestMode then begin Result := PFTestNow; Exit; end;
#endif
  Result := PFGetTickCount64;
end;

procedure PFPause(Milliseconds: Integer);
begin
#ifdef PreflightFixture
  if PFTestMode then begin PFTestNow := PFTestNow + Milliseconds; Exit; end;
#endif
  Sleep(Milliseconds);
end;

function PFPath(const Value: String): String;
var
  S: String;
begin
  S := Value;
  if Copy(S, 1, 4) = '\\?\' then Delete(S, 1, 4);
  Result := RemoveBackslashUnlessRoot(ExpandFileName(S));
end;

function PFSamePath(const A, B: String): Boolean;
begin
  Result := (A <> '') and (B <> '') and (CompareText(PFPath(A), PFPath(B)) = 0);
end;

function PFTicks(const Value: TFileTime): Int64;
begin
  Result := Int64(Value.dwHighDateTime) * 4294967296 + Value.dwLowDateTime;
end;

function PFDigits(const S: String; Start, Count: Integer; var Value: Int64): Boolean;
var
  I: Integer;
begin
  Value := 0;
  Result := False;
  if (Count < 1) or (Start < 1) or (Start + Count - 1 > Length(S)) then Exit;
  for I := Start to Start + Count - 1 do
  begin
    if (S[I] < '0') or (S[I] > '9') then Exit;
    Value := Value * 10 + Ord(S[I]) - Ord('0');
  end;
  Result := True;
end;

function PFWmiBirth(const S: String; var Birth: Int64): Boolean;
var
  Time: TPFSystemTime;
  FileTime: TFileTime;
  N, Micros, Offset: Int64;
begin
  Result := False;
  if (Length(S) <> 25) or (S[15] <> '.') or
    ((S[22] <> '+') and (S[22] <> '-')) then Exit;
  if not PFDigits(S, 1, 4, N) then Exit;
  Time.Year := N;
  if not PFDigits(S, 5, 2, N) then Exit;
  Time.Month := N;
  if not PFDigits(S, 7, 2, N) then Exit;
  Time.Day := N;
  if not PFDigits(S, 9, 2, N) then Exit;
  Time.Hour := N;
  if not PFDigits(S, 11, 2, N) then Exit;
  Time.Minute := N;
  if not PFDigits(S, 13, 2, N) then Exit;
  Time.Second := N;
  Time.DayOfWeek := 0;
  Time.Milliseconds := 0;
  if not PFDigits(S, 16, 6, Micros) or not PFDigits(S, 23, 3, Offset) then Exit;
  if not PFSystemTimeToFileTime(Time, FileTime) then Exit;
  Birth := PFTicks(FileTime) + Micros * 10;
  if S[22] = '+' then Birth := Birth - Offset * 600000000
    else Birth := Birth + Offset * 600000000;
  Result := Birth > 0;
end;

procedure PFRelease(var Items: TPFProcesses);
var
  I: Integer;
begin
  for I := 0 to GetArrayLength(Items) - 1 do
    if Items[I].Handle <> 0 then
    begin
#ifdef PreflightFixture
      if PFTestMode then
      begin
        if Items[I].Handle = PFTestNativeErrorHandle then
          PFTestReleasedErrorHandles := PFTestReleasedErrorHandles + 1;
      end
      else
#endif
        PFCloseHandle(Items[I].Handle);
      Items[I].Handle := 0;
    end;
  SetArrayLength(Items, 0);
end;

function PFAdd(var Items: TPFProcesses; const Item: TPFProcess; var Error: String): Boolean;
var
  Count: Integer;
begin
  Count := GetArrayLength(Items);
  Result := Count < PFMaxProcesses;
  if not Result then begin Error := 'process-count-limit'; Exit; end;
  SetArrayLength(Items, Count + 1);
  Items[Count] := Item;
end;

function PFEntryDword(const Entry: TPFEntryBuffer; Offset: Integer): DWORD;
begin
  Result := DWORD(Entry[Offset]) or (DWORD(Entry[Offset + 1]) shl 8) or
    (DWORD(Entry[Offset + 2]) shl 16) or (DWORD(Entry[Offset + 3]) shl 24);
end;

function PFEntryName(const Entry: TPFEntryBuffer; Offset: Integer): String;
var
  I, Code: Integer;
begin
  Result := '';
  for I := 0 to 259 do
  begin
    Code := Entry[Offset + I * 2] + Integer(Entry[Offset + I * 2 + 1]) * 256;
    if Code = 0 then Exit;
    Result := Result + Chr(Code);
  end;
end;

function PFNative(const Exe: String; var Items: TPFProcesses; var Error: String): Boolean;
var
  Snapshot, Process: THandle;
  Entry: TPFEntryBuffer;
  Size, NameOffset, I, Seen: Integer;
  ProcessMachine, NativeMachine: Word;
  More: Boolean;
  LastError, ImageSize: DWORD;
  Item: TPFProcess;
  Birth, Exited, Kernel, User: TFileTime;
begin
  Result := False;
  SetArrayLength(Items, 0);
#ifdef PreflightFixture
  if PFTestMode then
  begin
    if PFTestCollectError <> '' then begin Error := PFTestCollectError; Exit; end;
    if ((not PFTestSignalled) and (PFTestNow < PFTestNativeErrorBeforeUntil)) or
      (PFTestSignalled and (PFTestNow >= PFTestNativeErrorAfterFrom) and
       (PFTestNow < PFTestNativeErrorAfterUntil)) then
    begin
      PFTestNativeObservationFailures := PFTestNativeObservationFailures + 1;
      { A failed scan may already own handles for earlier, fully read entries. }
      if PFTestNativeErrorHandle <> 0 then
      begin
        SetArrayLength(Items, 1);
        Items[0].Handle := PFTestNativeErrorHandle;
      end;
      Error := 'process-image:123:31';
      Exit;
    end;
    if PFTestNow >= PFTestReappearAt then Items := PFTestNativeReappeared
    else if PFTestSignalled and (PFTestNow >= PFTestDisappearAt) then Items := PFTestNativeAfter
      else Items := PFTestNative;
    Result := True;
    Exit;
  end;
#endif
  if not PFIsWow64Process2(PFGetCurrentProcess, ProcessMachine, NativeMachine) then
  begin Error := 'process-architecture:' + IntToStr(PFGetLastError); Exit; end;
  { PROCESSENTRY32W includes ULONG_PTR. Its offsets depend on THIS process,
    not on the OS or the target application's architecture. }
  if (ProcessMachine = $014C) or ((ProcessMachine = 0) and (NativeMachine = $014C)) then
    begin Size := 556; NameOffset := 36; end
    else begin Size := 568; NameOffset := 44; end;
  for I := 0 to 567 do Entry[I] := 0;
  Entry[0] := Size and $FF;
  Entry[1] := (Size shr 8) and $FF;
  Snapshot := PFCreateToolhelp32Snapshot(2, 0);
  if (Snapshot = 0) or (Snapshot = PFGetCurrentProcess) then
  begin Error := 'toolhelp-snapshot:' + IntToStr(PFGetLastError); Exit; end;
  try
    More := PFProcess32First(Snapshot, Entry);
    LastError := PFGetLastError;
    Seen := 0;
    while More do
    begin
      Seen := Seen + 1;
      if Seen > PFMaxSnapshotEntries then begin Error := 'snapshot-entry-limit'; Exit; end;
      if CompareText(PFEntryName(Entry, NameOffset), ExtractFileName(Exe)) = 0 then
      begin
        Item.Pid := PFEntryDword(Entry, 8);
        Item.Handle := 0;
        Item.NativeSeen := True;
        Item.WmiSeen := False;
        Process := PFOpenProcess(PFQueryAccess, False, Item.Pid);
        LastError := PFGetLastError;
        if Process = 0 then
        begin
          { A process may leave Toolhelp between enumeration and OpenProcess.
            WMI below is still mandatory; INVALID_PARAMETER is not exit proof. }
          if LastError <> 87 then
          begin Error := 'open-process:' + IntToStr(Item.Pid) + ':' + IntToStr(LastError); Exit; end;
        end
        else
        begin
          try
            ImageSize := 32768;
            SetLength(Item.Image, ImageSize);
            if not PFQueryFullProcessImageName(Process, 0, Item.Image, ImageSize) then
            begin
              LastError := PFGetLastError;
              Error := 'process-image:' + IntToStr(Item.Pid) + ':' + IntToStr(LastError);
              Exit;
            end;
            SetLength(Item.Image, ImageSize);
            if PFSamePath(Item.Image, Exe) then
            begin
              if not PFGetProcessTimes(Process, Birth, Exited, Kernel, User) then
              begin
                LastError := PFGetLastError;
                Error := 'process-birth:' + IntToStr(Item.Pid) + ':' + IntToStr(LastError);
                Exit;
              end;
              if not PFProcessIdToSessionId(Item.Pid, Item.Session) then
              begin
                LastError := PFGetLastError;
                Error := 'process-session:' + IntToStr(Item.Pid) + ':' + IntToStr(LastError);
                Exit;
              end;
              Item.Birth := PFTicks(Birth);
              Item.Handle := Process;
              if not PFAdd(Items, Item, Error) then Exit;
              Process := 0; { ownership transferred to Items }
            end;
          finally
            if Process <> 0 then PFCloseHandle(Process);
          end;
        end;
      end;
      More := PFProcess32Next(Snapshot, Entry);
      LastError := PFGetLastError;
    end;
    if LastError <> 18 then begin Error := 'toolhelp-enumeration:' + IntToStr(LastError); Exit; end;
    Result := True;
  finally
    PFCloseHandle(Snapshot);
  end;
end;

function PFConnectWmi(var Error: String): Boolean;
var
  Locator: IPFWbemLocator;
begin
  Result := False;
#ifdef PreflightFixture
  if PFTestMode then begin Result := True; Exit; end;
#endif
  try
    if PFWmi = nil then
    begin
      Locator := IPFWbemLocator(CreateComObject(StringToGuid('{4590F811-1D3A-11D0-891F-00AA004B2E24}')));
      { Local connection only. USE_MAX_WAIT bounds WMI connection at 120s.
        Enumeration below uses its own short, monotonic deadline. }
      OleCheck(Locator.ConnectServer('ROOT\CIMV2', 0, 0, 0, $80, 0, 0, PFWmi));
      OleCheck(PFCoSetProxyBlanket(PFWmi, 10, 0, 0, 3, 3, 0, 0));
    end;
    Result := True;
  except
    PFWmi := nil;
    Error := 'wmi-connect:' + Copy(GetExceptionMessage, 1, 240);
  end;
end;

function PFWmiValue(const Item: IPFWbemObject; const Name: String): Variant;
var
  CimType, Flavor: Longint;
begin
  OleCheck(Item.Get(Name, 0, Result, CimType, Flavor));
end;

function PFWmiProcesses(const Exe: String; Deadline: Int64;
  var Items: TPFProcesses; var Error: String): Boolean;
var
  Rows: IPFWbemEnumerator;
  Row: IPFWbemObject;
  Item: TPFProcess;
  Value: Variant;
  N: Int64;
  Hr: HResult;
  Returned: DWORD;
  Seen, Timeout: Integer;
  Query, S: String;
begin
  Result := False;
  SetArrayLength(Items, 0);
#ifdef PreflightFixture
  if PFTestMode then
  begin
    if PFTestCollectError <> '' then begin Error := PFTestCollectError; Exit; end;
    if PFTestNow >= PFTestReappearAt then Items := PFTestWmiReappeared
    else if PFTestSignalled and (PFTestNow >= PFTestDisappearAt) then Items := PFTestWmiAfter
      else Items := PFTestWmi;
    Result := True;
    Exit;
  end;
#endif
  try
    S := ExtractFileName(Exe);
    StringChangeEx(S, '\', '\\', True);
    StringChangeEx(S, '''', '\''', True);
    Query := 'SELECT ProcessId, CreationDate, ExecutablePath, SessionId FROM Win32_Process WHERE Name=''' + S + '''';
    OleCheck(PFWmi.ExecQuery('WQL', Query, $30, 0, Rows)); { return immediately, forward only }
    OleCheck(PFCoSetProxyBlanket(Rows, 10, 0, 0, 3, 3, 0, 0));
    Seen := 0;
    repeat
      if PFNow >= Deadline then begin Error := 'wmi-deadline'; Exit; end;
      Timeout := Deadline - PFNow;
      if Timeout > 500 then Timeout := 500;
      Row := nil;
      Returned := 0;
      Hr := Rows.Next(Timeout, 1, Row, Returned);
      if Hr < 0 then OleCheck(Hr);
      if Returned > 1 then begin Error := 'wmi-invalid-count'; Exit; end;
      if Returned = 1 then
      begin
        Seen := Seen + 1;
        if Seen > PFMaxProcesses then begin Error := 'wmi-process-count-limit'; Exit; end;
        Value := PFWmiValue(Row, 'ExecutablePath');
        if VarIsNull(Value) or VarIsEmpty(Value) then
        begin Error := 'wmi-image-unavailable'; Exit; end;
        Item.Image := Value;
        if Item.Image = '' then begin Error := 'wmi-image-empty'; Exit; end;
        if PFSamePath(Item.Image, Exe) then
        begin
          S := PFWmiValue(Row, 'ProcessId');
          if not PFDigits(S, 1, Length(S), N) or (Length(S) > 10) or
            (N < 1) or (N > 4294967295) then begin Error := 'wmi-invalid-pid'; Exit; end;
          Item.Pid := N;
          S := PFWmiValue(Row, 'SessionId');
          if not PFDigits(S, 1, Length(S), N) or (Length(S) > 10) or
            (N > 4294967295) then begin Error := 'wmi-invalid-session'; Exit; end;
          Item.Session := N;
          S := PFWmiValue(Row, 'CreationDate');
          if not PFWmiBirth(S, Item.Birth) then begin Error := 'wmi-invalid-birth'; Exit; end;
          Item.Handle := 0;
          Item.NativeSeen := False;
          Item.WmiSeen := True;
          if not PFAdd(Items, Item, Error) then Exit;
        end;
      end;
      if Hr = PFWbemFalse then begin Result := True; Exit; end;
      if (Returned = 0) and (Hr <> PFWbemTimedOut) then
      begin Error := 'wmi-incomplete-enumeration'; Exit; end;
    until False;
  except
    Error := 'wmi-query:' + Copy(GetExceptionMessage, 1, 240);
  end;
end;

function PFCollect(const Exe: String; Session: DWORD; Deadline: Int64;
  var Native, Wmi: TPFProcesses; var Error: String): Boolean;
var
  I, J: Integer;
  Difference: Int64;
begin
  Result := False;
  if not PFNative(Exe, Native, Error) then Exit;
  if not PFWmiProcesses(Exe, Deadline, Wmi, Error) then Exit;
  for I := 0 to GetArrayLength(Native) - 1 do
  begin
    if Native[I].Session <> Session then
    begin Error := 'app-other-session:' + IntToStr(Native[I].Pid); Exit; end;
    for J := 0 to GetArrayLength(Wmi) - 1 do
      if Native[I].Pid = Wmi[J].Pid then
      begin
        Difference := Native[I].Birth - Wmi[J].Birth;
        if (Difference < 0) or (Difference > 9) or
          (Native[I].Session <> Wmi[J].Session) or
          not PFSamePath(Native[I].Image, Wmi[J].Image) then
        begin Error := 'process-identity-changed:' + IntToStr(Native[I].Pid); Exit; end;
      end;
  end;
  for I := 0 to GetArrayLength(Wmi) - 1 do
    if Wmi[I].Session <> Session then
    begin Error := 'app-other-session:' + IntToStr(Wmi[I].Pid); Exit; end;
  Result := True;
end;

function PFHandlesExited(const Items: TPFProcesses; var Error: String): Boolean;
var
  I: Integer;
  State: DWORD;
begin
  Result := False;
  if GetArrayLength(Items) = 0 then begin Result := True; Exit; end;
#ifdef PreflightFixture
  if PFTestMode then begin Result := PFTestHandlesExited or
    (PFTestNow >= PFTestHandlesExitAt); Exit; end;
#endif
  for I := 0 to GetArrayLength(Items) - 1 do
    if Items[I].Handle <> 0 then
    begin
      State := PFWaitForSingleObject(Items[I].Handle, 0);
      if State = PFWaitTimeout then Exit;
      if State <> PFWaitObject then
      begin Error := 'process-wait:' + IntToStr(Items[I].Pid) + ':' + IntToStr(PFGetLastError); Exit; end;
    end;
  Result := True;
end;

function PFRequestClose(const Exe: String; var Error: String): Boolean;
var
  Code: Integer;
begin
#ifdef PreflightFixture
  if PFTestMode then
  begin
    PFTestSignalCount := PFTestSignalCount + 1;
    PFTestSignalled := True;
    Result := PFTestSignalSucceeds;
    if not Result then Error := 'fixture-signal-failed';
    Exit;
  end;
  if PFTestNativeExitEvent <> 0 then
  begin
    PFTestSignalCount := PFTestSignalCount + 1;
    Result := PFSetEvent(PFTestNativeExitEvent);
    if not Result then Error := 'fixture-native-signal:' + IntToStr(PFGetLastError);
    Exit;
  end;
#endif
  { Do not wait on the legacy --exit helper: it may release the instance mutex
    before exiting, or itself remain alive during native cleanup. }
  Result := ExecAsOriginalUser(Exe, '--exit', ExtractFileDir(Exe), SW_HIDE, ewNoWait, Code);
  if not Result then Error := 'exit-launch:' + IntToStr(Code);
end;

function PFRetryableObservation(const Error: String): Boolean;
begin
  { An incomplete OS read can be retried. A complete observation that identifies
    another session/a changed identity, or a violated bound, cannot authorize any
    action and stays a hard preflight failure. }
  Result := (Pos('app-other-session:', Error) <> 1) and
    (Pos('process-identity-changed:', Error) <> 1) and
    (Error <> 'process-count-limit') and (Error <> 'snapshot-entry-limit') and
    (Error <> 'wmi-process-count-limit') and (Pos('wmi-invalid-', Error) <> 1);
end;

function PFEnsureAppExited(const Exe: String; RequestExit: Boolean;
  WaitMilliseconds: Integer; var Error: String): Boolean;
var
  Session: DWORD;
  Original, Native, Wmi: TPFProcesses;
  Deadline, Remaining: Int64;
  EmptyCount, ObservationFailures: Integer;
  Collected, HandlesExited: Boolean;
  LastObservationError: String;
begin
  Result := False;
  Error := '';
  SetArrayLength(Original, 0);
  SetArrayLength(Native, 0);
  SetArrayLength(Wmi, 0);
  if not PFProcessIdToSessionId(PFGetCurrentProcessId, Session) then
  begin Error := 'installer-session:' + IntToStr(PFGetLastError); Exit; end;
  if not PFConnectWmi(Error) then Exit;
  Deadline := PFNow + WaitMilliseconds;
  ObservationFailures := 0;
  LastObservationError := '';
  try
    { A snapshot can race an exiting process: e.g. QueryFullProcessImageName
      returns ERROR_GEN_FAILURE(31) after Toolhelp has listed that PID. Such an
      observation is UNKNOWN, never absence. Obtain a complete identity proof
      before requesting exit; retry without extending the original deadline. }
    Collected := False;
    while (not Collected) and (PFNow < Deadline) do
    begin
      PFRelease(Original);
      PFRelease(Wmi);
      Error := '';
      Collected := PFCollect(Exe, Session, Deadline, Original, Wmi, Error);
      if not Collected then
      begin
        if not PFRetryableObservation(Error) then Exit;
        ObservationFailures := ObservationFailures + 1;
        if (ObservationFailures = 1) or (Error <> LastObservationError) then
          Log('App exit identity observation incomplete; retrying: ' + Error);
        LastObservationError := Copy(Error, 1, 240);
        PFRelease(Original);
        PFRelease(Wmi);
        Remaining := Deadline - PFNow;
        if Remaining > 250 then Remaining := 250;
        if Remaining > 0 then PFPause(Remaining);
      end;
    end;
    if (not Collected) or (PFNow >= Deadline) then
    begin
      Error := 'app-exit-observation-timeout:attempts=' + IntToStr(ObservationFailures) +
        ',last=' + LastObservationError;
      Exit;
    end;
    if RequestExit and ((GetArrayLength(Original) > 0) or (GetArrayLength(Wmi) > 0)) then
      if not PFRequestClose(Exe, Error) then Exit;
    PFRelease(Wmi);
    EmptyCount := 0;
    repeat
      PFRelease(Native);
      PFRelease(Wmi);
      Error := '';
      Collected := False;
      if PFNow < Deadline then Collected := PFCollect(Exe, Session, Deadline, Native, Wmi, Error);
      if Collected then
      begin
        HandlesExited := PFHandlesExited(Original, Error);
        if Error <> '' then Collected := False
        else if HandlesExited and (GetArrayLength(Native) = 0) and (GetArrayLength(Wmi) = 0) then
          EmptyCount := EmptyCount + 1
        else EmptyCount := 0;
      end;
      if not Collected then
      begin
        EmptyCount := 0;
        if not PFRetryableObservation(Error) then Exit;
        if Error <> '' then
        begin
          ObservationFailures := ObservationFailures + 1;
          if (ObservationFailures = 1) or (Error <> LastObservationError) then
            Log('App exit observation incomplete; retrying: ' + Error);
          LastObservationError := Copy(Error, 1, 240);
        end;
        { Do not retain incomplete scans, or treat their empty/partial lists as
          proof. The original validated process handles remain pinned. }
        PFRelease(Native);
        PFRelease(Wmi);
      end;
      { Two separate complete observations also detect an immediate relaunch. }
      if (EmptyCount >= 2) and (PFNow < Deadline) then
      begin Result := True; Error := ''; Exit; end;
      if PFNow >= Deadline then
      begin
        if not Collected then Error := 'app-exit-observation-timeout:attempts=' +
          IntToStr(ObservationFailures) + ',last=' + LastObservationError
        else Error := 'app-still-present:toolhelp=' + IntToStr(GetArrayLength(Native)) +
          ',wmi=' + IntToStr(GetArrayLength(Wmi));
        Exit;
      end;
      Remaining := Deadline - PFNow;
      if Remaining > 250 then Remaining := 250;
      if Remaining > 0 then PFPause(Remaining);
    until False;
  finally
    PFRelease(Wmi);
    PFRelease(Native);
    PFRelease(Original);
  end;
end;
