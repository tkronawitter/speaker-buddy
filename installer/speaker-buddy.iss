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
Filename: "{app}\speaker-buddy.exe"; Description: "{cm:LaunchProgram,Speaker Buddy}"; Flags: nowait postinstall skipifsilent

[Code]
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
  if (Pos(Data, App) = 1) or (Pos(App, Data) = 1) then
    Result := 'Speaker Buddy cannot be installed to ' + ExpandConstant('{app}') +
      ': the uninstaller deletes ' + ExpandConstant('{#DataDir}') + ' with all logs, so the program must not be installed in it or above it.';
end;

{ A downgrade is allowed, after a warning that defaults to yes (owner decision 7) }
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
  Result := SuppressibleMsgBox('A newer Speaker Buddy (' + VersionToStr(Installed) + ') is installed.' + #13#10#13#10 +
    'Install the older version {#AppTag} over it? Logs and rehearsal files stay.',
    mbConfirmation, MB_YESNO, IDYES) <> IDYES;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := AppDirProblem;
  if Result <> '' then
    Exit;
  if DowngradeRefused then
    Result := 'Setup was cancelled: the installed newer version stays.';
end;
