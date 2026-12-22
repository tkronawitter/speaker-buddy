; Per-user installer for speaker-buddy.exe (#52). Built by tools/build-installer.ps1, which passes:
;   /DExePath=<published speaker-buddy.exe>
;   /DAppTag=<product version of the exe, the git describe, e.g. v0.3.0>
;   /DAppNumericVersion=<file version of the exe, e.g. 0.3.0.40000>
; No admin rights: everything goes under the user's profile and the uninstall entry under HKCU.

#ifndef ExePath
  #error ExePath is not set: build with tools/build-installer.ps1
#endif
#ifndef AppTag
  #error AppTag is not set: build with tools/build-installer.ps1
#endif
#ifndef AppNumericVersion
  #error AppNumericVersion is not set: build with tools/build-installer.ps1
#endif

; The data folder the program writes its logs and rehearsal files to (FileLog.cs)
#define DataDir "{localappdata}\speaker-buddy"

; "Installed apps" shows the version without the tag's leading v
#if Copy(AppTag, 1, 1) == "v"
  #define DisplayVersion Copy(AppTag, 2)
#else
  #define DisplayVersion AppTag
#endif

[Setup]
; Never change the AppId: it names the uninstall entry, and a new one would leave existing installs
; orphaned next to a second "Installed apps" entry
AppId={{E01F6DE9-E6B9-4CEC-A317-68E8A0E80A09}
AppName=Speaker Buddy
AppVersion={#DisplayVersion}
AppVerName=Speaker Buddy {#DisplayVersion}
; "Installed apps" shows it as the publisher; the copyright holder in LICENSE
AppPublisher=Thomas Kronawitter
AppPublisherURL=https://github.com/tkronawitter/speaker-buddy
AppSupportURL=https://github.com/tkronawitter/speaker-buddy/issues
VersionInfoVersion={#AppNumericVersion}
VersionInfoProductVersion={#AppNumericVersion}
VersionInfoProductTextVersion={#AppTag}
VersionInfoProductName=Speaker Buddy
VersionInfoDescription=Speaker Buddy setup
PrivilegesRequired=lowest
DefaultDirName={autopf}\Speaker Buddy
DisableDirPage=yes
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
DisableReadyPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=speaker-buddy-setup-{#AppTag}
SetupIconFile=..\assets\logo\speaker-buddy.ico
UninstallDisplayIcon={app}\speaker-buddy.exe
UninstallDisplayName=Speaker Buddy
WizardStyle=modern
SetupLogging=yes
UninstallLogging=yes
; Running copies are handled in [Code] (step 3 of the plan), not by the Restart Manager, which
; cannot close a tray program without a window
CloseApplications=no
#ifdef SignToolName
; Signing hook for #3, not used yet: build-installer.ps1 -SignTool defines the tool. It signs the
; setup and the uninstaller; the job that signs must not hold the key while it runs Inno Setup
; downloaded from outside, or that is recorded as an accepted risk (plan, R9)
SignTool={#SignToolName}
SignedUninstaller=yes
#endif

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; ignoreversion: the exe is always replaced, also by an older or equal version (downgrades are
; allowed after a warning, see PrepareToInstall)
Source: "{#ExePath}"; DestDir: "{app}"; DestName: "speaker-buddy.exe"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Speaker Buddy"; Filename: "{app}\speaker-buddy.exe"
Name: "{autoprograms}\Speaker Buddy (no auto-start)"; Filename: "{app}\speaker-buddy.exe"; Parameters: "--no-auto-start"
Name: "{autodesktop}\Speaker Buddy"; Filename: "{app}\speaker-buddy.exe"; Tasks: desktopicon

[Run]
; Not when the setup restarts a program it stopped for the upgrade (with that program's options)
Filename: "{app}\speaker-buddy.exe"; Description: "Start Speaker Buddy (icon at the right end of the taskbar)"; Flags: nowait postinstall skipifsilent; Check: NotRestarted

[UninstallDelete]
; The logs and rehearsal files (owner requirement, #52). Runs last, after the program was stopped
Type: filesandordirs; Name: "{#DataDir}"

[Messages]
; %% is a literal percent sign
ConfirmUninstall=Are you sure you want to completely remove %1?%n%nThis also deletes its settings, logs and rehearsal files. To keep them, copy them first: press the Windows key and R, enter %%LOCALAPPDATA%%\speaker-buddy and press Enter.

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  { Set by the installer to stop a running tray program like its "Quit" menu entry (StopSignal.cs) }
  StopEventName = 'Local\SpeakerBuddy-Stop';
  { Both menu names: the running copy can be older than this setup }
  QuitHint = 'right-click its icon at the right end of the taskbar (perhaps behind the small arrow) and choose "Quit" (older versions: "Stop and release port")';

type
  TCopy = record
    Pid: Cardinal;
    Path: String;
    Args: String;
    InApp: Boolean;
    Tray: Boolean;
  end;
  TCopies = array of TCopy;

var
  RestartWanted: Boolean;
  Restarted: Boolean;
  RestartArgs: String;
  StopDeclined: Boolean;
  HowToQuit: String;

function OpenEvent(Access: Cardinal; Inherit: Boolean; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): Boolean;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(Pid: Cardinal; var Session: Cardinal): Boolean;
  external 'ProcessIdToSessionId@kernel32.dll stdcall';
function GetTickCount: Cardinal;
  external 'GetTickCount@kernel32.dll stdcall';
function GetLongPathName(ShortPath: String; LongPathBuf: String; Size: Cardinal): Cardinal;
  external 'GetLongPathNameW@kernel32.dll stdcall';

{ The long form of the deepest part of Path that exists, with the rest appended }
function LongPath(Path: String): String;
var
  Existing, Rest, Parent, Buffer: String;
  Len: Cardinal;
begin
  Existing := RemoveBackslashUnlessRoot(ExpandFileName(Path));
  Rest := '';
  while not DirExists(Existing) and not FileExists(Existing) do
  begin
    Parent := ExtractFileDir(Existing);
    if (Parent = '') or (Parent = Existing) then
      Break;
    Rest := '\' + ExtractFileName(Existing) + Rest;
    Existing := Parent;
  end;
  Buffer := StringOfChar(' ', 1024);
  Len := GetLongPathName(Existing, Buffer, 1024);
  if (Len > 0) and (Len < 1024) then
    Existing := Copy(Buffer, 1, Len);
  Result := Lowercase(AddBackslash(RemoveBackslashUnlessRoot(Existing) + Rest));
end;

{ The uninstaller deletes the data folder, so the program must never live in it or around it }
function AppDirProblem: String;
var
  App, Data: String;
begin
  Result := '';
  App := LongPath(ExpandConstant('{app}'));
  Data := LongPath(ExpandConstant('{#DataDir}'));
  Log('Install folder ' + App + ', data folder ' + Data);
  if (Pos(Data, App) <> 1) and (Pos(App, Data) <> 1) then
    Exit;
  if IsUninstaller then
    Result := 'Speaker Buddy cannot be uninstalled from ' + ExpandConstant('{app}') +
      ', because its folder and the data folder ' + ExpandConstant('{#DataDir}') + ' lie inside each other. ' +
      'Nothing was removed. Please ask for help at https://github.com/tkronawitter/speaker-buddy/issues'
  else
    Result := 'Speaker Buddy cannot be installed to ' + ExpandConstant('{app}') +
      ': the uninstaller deletes ' + ExpandConstant('{#DataDir}') + ' with all settings and logs, so the program must not be installed in it or above it.';
end;

{ A downgrade is allowed after a warning; a silent run answers it with yes (owner decision 7) }
function DowngradeRefused: Boolean;
var
  Installed, Offered: Int64;
  Exe: String;
begin
  Result := False;
  Exe := ExpandConstant('{app}\speaker-buddy.exe');
  if not FileExists(Exe) or not GetPackedVersion(Exe, Installed) then
    Exit;
  if not StrToVersion('{#AppNumericVersion}', Offered) then
    Exit;
  if ComparePackedVersion(Offered, Installed) >= 0 then
    Exit;
  Log('Downgrade: installed ' + VersionToStr(Installed) + ', this setup {#AppNumericVersion}');
  { No has the focus: an interactive downgrade is almost always an accident. IDYES is the answer
    when message boxes are suppressed, so a silent run (/VERYSILENT /SUPPRESSMSGBOXES) still rolls
    back on purpose }
  Result := SuppressibleMsgBox('A newer Speaker Buddy (' + VersionToStr(Installed) + ') is installed.' + #13#10#13#10 +
    'Install the older version {#AppNumericVersion} over it? Settings, logs and rehearsal files stay.' + #13#10#13#10 +
    'No keeps the newer version and changes nothing.',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDYES) <> IDYES;
end;

{ True when the command line has the switch, such as /STOPRUNNING }
function HasSwitch(Name: String): Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), Name) = 0 then
      Result := True;
end;

{
  The options of a process's command line: what follows its executable path, quoted or not (an
  unquoted path may contain spaces), else what follows the first quoted part or the first space.
}
function ArgsOf(CommandLine, ExePath: String): String;
var
  I: Integer;
begin
  Result := '';
  CommandLine := Trim(CommandLine);
  if CommandLine = '' then
    Exit;
  if (ExePath <> '') and (Pos(Lowercase('"' + ExePath + '"'), Lowercase(CommandLine)) = 1) then
    Result := Copy(CommandLine, Length(ExePath) + 3, Length(CommandLine))
  else if (ExePath <> '') and (Pos(Lowercase(ExePath), Lowercase(CommandLine)) = 1) then
    Result := Copy(CommandLine, Length(ExePath) + 1, Length(CommandLine))
  else if CommandLine[1] = '"' then
  begin
    I := Pos('"', Copy(CommandLine, 2, Length(CommandLine)));
    if I > 0 then
      Result := Copy(CommandLine, I + 2, Length(CommandLine));
  end
  else
  begin
    I := Pos(' ', CommandLine);
    if I > 0 then
      Result := Copy(CommandLine, I + 1, Length(CommandLine));
  end;
  Result := Trim(Result);
end;

{ A tray program: not one of the console modes, which have no stop signal }
function IsTrayArgs(Args: String): Boolean;
begin
  Result := (Pos('--demo', Args) = 0) and (Pos('--check', Args) = 0) and (Pos('--help', Args) = 0);
end;

{
  The speaker-buddy.exe processes of this logon session, from WMI: process id, path, options,
  whether it runs from the install folder and whether it is a tray program. False when they cannot
  be listed (logged).
}
function FindCopies(var Copies: TCopies): Boolean;
var
  Locator, Service, Items, Item, Value: Variant;
  I, N: Integer;
  Own, Session: Cardinal;
  AppExe: String;
begin
  Result := False;
  SetArrayLength(Copies, 0);
  if not ProcessIdToSessionId(GetCurrentProcessId, Own) then
    Own := $FFFFFFFF;
  AppExe := LongPath(ExpandConstant('{app}\speaker-buddy.exe'));
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Items := Service.ExecQuery('SELECT ProcessId, SessionId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name = ''speaker-buddy.exe''');
    N := 0;
    for I := 0 to Items.Count - 1 do
    begin
      Item := Items.ItemIndex(I);
      Session := Item.SessionId;
      if (Own = $FFFFFFFF) or (Session = Own) then
      begin
        SetArrayLength(Copies, N + 1);
        Copies[N].Pid := Item.ProcessId;
        Value := Item.ExecutablePath;
        if VarIsNull(Value) then
          Copies[N].Path := ''
        else
          Copies[N].Path := Value;
        Value := Item.CommandLine;
        if VarIsNull(Value) then
          Copies[N].Args := ''
        else
          Copies[N].Args := ArgsOf(Value, Copies[N].Path);
        Copies[N].InApp := (Copies[N].Path <> '') and (LongPath(Copies[N].Path) = AppExe);
        Copies[N].Tray := IsTrayArgs(Copies[N].Args);
        N := N + 1;
      end;
    end;
    Result := True;
  except
    Log('Running copies could not be listed: ' + GetExceptionMessage);
  end;
end;

{ True while a program holds the stop signal, that is while a tray program runs in this session }
function StopSignalExists: Boolean;
var
  Event: THandle;
begin
  Event := OpenEvent(EVENT_MODIFY_STATE, False, StopEventName);
  Result := Event <> 0;
  if Result then
    CloseHandle(Event);
end;

{
  How many copies still run that this run stops: all of them (uninstall) or those in the install
  folder. -1 when they cannot be listed, which counts as still running.
}
function TargetCount(All: Boolean): Integer;
var
  Copies: TCopies;
  I: Integer;
begin
  Result := -1;
  if not FindCopies(Copies) then
    Exit;
  Result := 0;
  for I := 0 to GetArrayLength(Copies) - 1 do
    if All or Copies[I].InApp then
      Result := Result + 1;
end;

{ Waits up to Seconds of wall time until no targeted copy runs }
function WaitTargetsGone(All: Boolean; Seconds: Integer): Boolean;
var
  Start: Cardinal;
begin
  Start := GetTickCount;
  Result := TargetCount(All) = 0;
  while not Result and (GetTickCount - Start < Seconds * 1000) do
  begin
    Sleep(500);
    Result := TargetCount(All) = 0;
  end;
end;

{ Asks a running tray program to stop the way its "Quit" menu entry does (#52, step 2a) }
procedure RequestGracefulStop;
var
  Event: THandle;
begin
  Event := OpenEvent(EVENT_MODIFY_STATE, False, StopEventName);
  if Event = 0 then
  begin
    Log('No stop signal ' + StopEventName + ': no tray program that knows it runs in this session');
    Exit;
  end;
  if SetEvent(Event) then
    Log('Stop requested through ' + StopEventName)
  else
    Log('Setting ' + StopEventName + ' failed');
  CloseHandle(Event);
end;

{
  One line in today's program log, in its format, so a forced end does not read as a crash. On an
  upgrade it stays; on an uninstall [UninstallDelete] removes it with the rest.
}
procedure AppendAppLog(Line: String);
var
  Dir: String;
begin
  Dir := ExpandConstant('{#DataDir}\logs');
  if not DirExists(Dir) then
    Exit;
  SaveStringToFile(Dir + '\speaker-buddy-' + GetDateTimeString('yyyy/mm/dd', '-', ':') + '.log',
    GetDateTimeString('hh:nn:ss.zzz', '-', ':') + ' ' + Line + #13#10, True);
end;

{
  Stops the targeted copies. The stop signal first, so a tray program releases its port and logs
  its last lines; it ends within about 6 s. A second request for a tray program that took over in
  the meantime, again with a wait longer than its teardown. Only then a forced end by process id.
  UseSignal is false when the signal would reach only a tray program this run must not stop (the
  signal is per session, not per folder). True when no targeted copy runs any more.
}
function StopTargets(All, UseSignal: Boolean; Who: String): Boolean;
var
  Copies: TCopies;
  I, Code: Integer;
begin
  if UseSignal then
  begin
    RequestGracefulStop;
    if WaitTargetsGone(All, 12) then
    begin
      Result := True;
      Exit;
    end;
    RequestGracefulStop;
    if WaitTargetsGone(All, 10) then
    begin
      Result := True;
      Exit;
    end;
  end;
  if FindCopies(Copies) then
    for I := 0 to GetArrayLength(Copies) - 1 do
      if All or Copies[I].InApp then
      begin
        AppendAppLog('stopped by the ' + Who + ' (forced, process ' + IntToStr(Copies[I].Pid) + ')');
        Exec(ExpandConstant('{sys}\taskkill.exe'), '/PID ' + IntToStr(Copies[I].Pid) + ' /F', '',
          SW_HIDE, ewWaitUntilTerminated, Code);
        Log('Forced end of process ' + IntToStr(Copies[I].Pid) + ' ' + Copies[I].Path + ': taskkill exit code ' + IntToStr(Code));
      end;
  Result := WaitTargetsGone(All, 5);
end;

{
  Starts the tray program again with the options it had, once (after the upgrade, or after a failed
  or cancelled one). Outcome is what the user reads about the setup when that start fails.
}
procedure RestartIfWanted(When, Outcome: String);
var
  Code: Integer;
begin
  if not RestartWanted or Restarted then
    Exit;
  Restarted := True;
  if ShellExec('', ExpandConstant('{app}\speaker-buddy.exe'), RestartArgs, '', SW_SHOWNORMAL, ewNoWait, Code) then
    Log('Started again ' + When + ' with: ' + RestartArgs)
  else
  begin
    Log('Starting the program again failed: ' + SysErrorMessage(Code));
    { /VERYSILENT alone still shows message boxes, and nobody may be there to close this one }
    if not WizardSilent then
      SuppressibleMsgBox(Outcome + ' Speaker Buddy could not be started again. Start it from the Start menu. If that does not work, run setup again.',
        mbError, MB_OK, IDOK);
  end;
end;

{
  Closes the "already running" message of a second start (AlreadyRunningTitle in Program.cs). Its
  process looks like a tray program, but only waits for OK: counted as a running copy it could pass
  its options to the restart or cost the forced end. It is only information, so nobody is asked.
}
procedure CloseSecondStartMessage;
var
  Wnd: HWND;
  Start: Cardinal;
begin
  Wnd := FindWindowByWindowName('Speaker Buddy is already running');
  if Wnd = 0 then
    Exit;
  Start := GetTickCount;
  { Several can be open; each round closes the one found first. $0010 is WM_CLOSE }
  while (Wnd <> 0) and (GetTickCount - Start < 2000) do
  begin
    PostMessage(Wnd, $0010, 0, 0);
    Sleep(100);
    Wnd := FindWindowByWindowName('Speaker Buddy is already running');
  end;
  if Wnd = 0 then
    Log('Closed the message of a second start')
  else
    Log('The message of a second start did not close');
  { The process ends a moment after its window }
  Sleep(1000);
end;

{
  Running copies (owner decisions 8, 12, 13): the uninstaller stops every copy, the setup the
  copies in the install folder, both only after a yes (or /STOPRUNNING on the command line; with
  /SUPPRESSMSGBOXES alone the answer is no). Copies elsewhere are only reported by the setup. The
  setup starts a tray program it stopped again after the install, with the same options. When the
  copies cannot be listed, a running tray program (its stop signal exists) stops the run.
}
function EnsureAppNotRunning(IsUninstall: Boolean): Boolean;
var
  Copies: TCopies;
  I, Targets: Integer;
  List, Other, Who, Question: String;
  Consent, TargetTray, OtherTray: Boolean;
begin
  Result := True;
  RestartWanted := False;
  Restarted := False;
  CloseSecondStartMessage;
  StopDeclined := False;
  HowToQuit := QuitHint;
  if not FindCopies(Copies) then
  begin
    if StopSignalExists then
    begin
      Log('Running copies could not be listed, but a tray program runs: stopped here');
      SuppressibleMsgBox('Speaker Buddy is running, but its running copies could not be listed. Nothing was changed.' + #13#10#13#10 +
        'To quit it, ' + QuitHint + '. Then try again. If that does not help, restart the laptop and try again.',
        mbError, MB_OK, IDOK);
      Result := False;
    end;
    Exit;
  end;
  Targets := 0;
  TargetTray := False;
  OtherTray := False;
  List := '';
  Other := '';
  for I := 0 to GetArrayLength(Copies) - 1 do
    if IsUninstall or Copies[I].InApp then
    begin
      Targets := Targets + 1;
      TargetTray := TargetTray or Copies[I].Tray;
      List := List + #13#10 + '    ' + Copies[I].Path + ' ' + Copies[I].Args;
    end
    else
    begin
      OtherTray := OtherTray or Copies[I].Tray;
      Other := Other + #13#10 + '    ' + Copies[I].Path + ' ' + Copies[I].Args;
    end;
  if Other <> '' then
  begin
    Log('Running from another folder, left running:' + Other);
    if (Targets = 0) and OtherTray then
      SuppressibleMsgBox('Another copy of Speaker Buddy is running:' + Other + #13#10#13#10 +
        'Setup leaves it running. The installed program cannot start until you quit that copy: ' + QuitHint + '.',
        mbInformation, MB_OK, IDOK);
  end;
  if Targets = 0 then
    Exit;
  { A console copy such as --demo has a window and no icon }
  if not TargetTray then
    HowToQuit := 'close the window in which it runs';

  if IsUninstall then
  begin
    Who := 'uninstaller';
    Question := 'Stop it and uninstall? The timer keeps counting, but without colours.' + #13#10#13#10 +
      'Stopping can take up to 30 seconds. No keeps Speaker Buddy installed and running.';
  end
  else
  begin
    Who := 'installer';
    { Only a tray program is started again, see RestartWanted below }
    if TargetTray then
      Question := 'until setup has started Speaker Buddy again.'
    else
      Question := 'until you start Speaker Buddy again.';
    Question := 'Stop it and continue? The timer keeps counting, but without colours ' + Question + #13#10#13#10 +
      'During a talk, choose No: nothing is changed.';
  end;
  Log('Running copies to stop:' + List);
  Consent := HasSwitch('/STOPRUNNING');
  if Consent then
    Log('/STOPRUNNING given: stopping without asking')
  else
    { No has the focus: Enter must not stop a timer that may be on stage. IDNO is the answer
      when message boxes are suppressed (/SUPPRESSMSGBOXES); only /STOPRUNNING stops silently }
    Consent := SuppressibleMsgBox('Speaker Buddy is running:' + List + #13#10#13#10 +
      Question, mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
  if not Consent then
  begin
    Log('Not agreed to stop the running copies: nothing is changed');
    StopDeclined := True;
    Result := False;
    Exit;
  end;

  { The first tray program in the install folder comes back after the upgrade, with its options }
  if not IsUninstall then
    for I := 0 to GetArrayLength(Copies) - 1 do
      if Copies[I].InApp and Copies[I].Tray and not RestartWanted then
      begin
        RestartWanted := True;
        RestartArgs := Copies[I].Args;
      end;

  { Stopping can take almost 30 s, mostly in Sleep, which repaints nothing: so the text is painted
    at once. The label of the "Preparing to Install" page is hidden unless there is an error; the
    uninstaller has no window yet and says it in its question }
  if not IsUninstall then
  begin
    WizardForm.PreparingLabel.Caption := 'Stopping Speaker Buddy. This can take up to 30 seconds.';
    WizardForm.PreparingLabel.AdjustHeight;
    WizardForm.PreparingLabel.Visible := True;
    WizardForm.PreparingLabel.Repaint;
  end;
  { The signal would stop a tray program elsewhere that an upgrade must leave alone }
  Result := StopTargets(IsUninstall, IsUninstall or TargetTray or not OtherTray, Who);
  if not IsUninstall then
    WizardForm.PreparingLabel.Visible := False;
  if not Result then
  begin
    Log('Running copies could not be stopped');
    SuppressibleMsgBox('Speaker Buddy could not be stopped.' + #13#10#13#10 +
      'To quit it, ' + HowToQuit + '. Then try again. If that does not help, restart the laptop and try again.',
      mbError, MB_OK, IDOK);
  end;
end;

function NotRestarted: Boolean;
begin
  Result := not RestartWanted;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := AppDirProblem;
  if Result <> '' then
    Exit;
  if DowngradeRefused then
  begin
    Result := 'Setup was cancelled: the installed newer version stays.';
    Exit;
  end;
  if not EnsureAppNotRunning(False) then
  begin
    { Not "you chose No": /SUPPRESSMSGBOXES can have answered }
    if StopDeclined then
      Result := 'Speaker Buddy was not stopped, so nothing was changed. Run setup again when you do not need the timer, for example after your talk.'
    else
      Result := 'Nothing was installed, because setup could not make sure that Speaker Buddy has stopped.' + #13#10#13#10 +
        'To quit it, ' + HowToQuit + '. Then run setup again. If that does not help, restart the laptop and run setup again.';
    { A tray program stopped before the failure comes back }
    RestartIfWanted('after the cancelled setup', 'Speaker Buddy was not updated.');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RestartIfWanted('after the upgrade', 'The installation is finished.');
end;

{ A setup that stopped the tray program and then failed or was cancelled starts it again }
procedure DeinitializeSetup;
begin
  RestartIfWanted('after the setup ended without installing', 'The installation was not finished.');
end;

{ The uninstaller checks the install folder first (a previous folder could come from the registry) }
function InitializeUninstall: Boolean;
var
  Problem: String;
begin
  Result := True;
  Problem := AppDirProblem;
  if Problem <> '' then
  begin
    Log(Problem);
    SuppressibleMsgBox(Problem, mbCriticalError, MB_OK, IDOK);
    Result := False;
  end;
end;

{
  Running copies are stopped only after the user confirmed the uninstall (Inno asks between
  InitializeUninstall and this step), and before anything is removed; a no aborts the uninstall.
}
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usAppMutexCheck then
    if not EnsureAppNotRunning(True) then
      Abort;
end;
