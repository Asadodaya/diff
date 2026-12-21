; Diff's installer (roadmap step 7), built with Inno Setup 6 (founder's choice, Dec 11, 2026).
; Build it with installer\build.ps1 (it publishes Diff, then runs this script).
; Installs to C:\Program Files\RigDiff (Diff's code expects that folder), sets up the background service, the
; sign-in notifier and Start menu shortcut, and adds Diff to Settings > Apps with an uninstaller.

#define AppName "Diff"
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#define Files "out\files"

[Setup]
; Never change this id: Windows uses it to know a newer setup updates the same app.
AppId={{EB2C0F1D-5581-43FD-A6F7-8400323CA5A7}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
; Publisher: the studio, Asadodaya (founder, Dec 17, 2026). Folder names stay RigDiff: Diff's code expects them.
AppPublisher=Asadodaya
DefaultDirName={autopf}\RigDiff
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=out
OutputBaseFilename=Diff-Setup-{#AppVersion}
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\rigdiff-app.exe
SetupIconFile=..\src\RigDiff.App\Assets\diff.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; The beta terms must be accepted to install; the privacy notice is shown next (founder, Dec 15, 2026).
LicenseFile=legal\BETA-TERMS.txt
InfoBeforeFile=legal\PRIVACY.txt
; Close Diff's own windows (app, notifier) if they're open, so files can be updated; open them again afterwards.
CloseApplications=yes
RestartApplications=no
CloseApplicationsFilter=rigdiff*.exe

[Tasks]
Name: "desktopicon"; Description: "Put a Diff shortcut on the desktop"; Flags: unchecked

[Files]
Source: "{#Files}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "legal\*.txt"; DestDir: "{app}\Legal"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\rigdiff-app.exe"; Comment: "What every update changed on your PC"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\rigdiff-app.exe"; Tasks: desktopicon

[Registry]
; The notifier: starts when this person signs in and shows Diff's early warnings (as "rigdiff notifier install" does).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "RigDiff notifier"; ValueData: """{app}\rigdiff-notifier.exe"""; Flags: uninsdeletevalue

[Run]
; Set up (or update) and start the background service.
Filename: "{app}\rigdiff.exe"; Parameters: "service install"; StatusMsg: "Starting Diff's background service..."; Flags: runhidden waituntilterminated
Filename: "{app}\rigdiff-notifier.exe"; Flags: nowait runasoriginaluser skipifdoesntexist
Filename: "{app}\rigdiff-app.exe"; Description: "Open Diff now"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; Remove the service, the notifier at sign-in and any Windows task Diff added, and close Diff's windows.
Filename: "{app}\rigdiff.exe"; Parameters: "setup-remove"; RunOnceId: "DiffRemove"; Flags: runhidden waituntilterminated

[Code]
var
  ServiceStopped, Finished: Boolean;

// Before files are replaced: stop the running service (an update over an older Diff).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code, I: Integer;
begin
  Result := '';
  // The notifier has no window, so Windows can't ask it to close and the setup would stop at "close Diff"
  // (founder's PC, Dec 15, 2026). It only reads Diff's records, so ending it is safe; it starts again at the end.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im rigdiff-notifier.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  // Not installed yet (first install): nothing to stop.
  Exec(ExpandConstant('{sys}\sc.exe'), 'query RigDiff', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code <> 0 then Exit;
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop RigDiff', '', SW_HIDE, ewWaitUntilTerminated, Code);
  ServiceStopped := True;
  // Give it up to 30 seconds to stop.
  for I := 1 to 30 do
  begin
    Exec(ExpandConstant('{cmd}'), '/c sc query RigDiff | find "STOPPED" >nul', '', SW_HIDE, ewWaitUntilTerminated, Code);
    if Code = 0 then Break;
    Sleep(1000);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then Finished := True;
end;

// A setup that stopped part-way (cancelled, or a file in use) never leaves Diff's service off: start it again.
procedure DeinitializeSetup();
var
  Code: Integer;
begin
  if ServiceStopped and not Finished then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'start RigDiff', '', SW_HIDE, ewWaitUntilTerminated, Code);
    ExecAsOriginalUser(ExpandConstant('{app}\rigdiff-notifier.exe'), '', '', SW_HIDE, ewNoWait, Code);
  end;
end;

// After uninstalling: ask whether to delete Diff's records too (default: keep them, so a reinstall keeps the history).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if not UninstallSilent() then
      if MsgBox('Diff is removed.' + #13#10#13#10 +
        'Also delete Diff''s records on this PC (update history, scores, settings, and any copies kept so changes could be undone)?' + #13#10#13#10 +
        'Choose No to keep them, so Diff remembers your history if you install it again.',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(ExpandConstant('{commonappdata}\RigDiff'), True, True, True);
        DelTree(ExpandConstant('{localappdata}\RigDiff'), True, True, True);
      end;
  end;
end;
