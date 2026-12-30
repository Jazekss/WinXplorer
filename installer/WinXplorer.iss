; WinXplorer installer (Inno Setup 6). Built by build-installer.ps1, which publishes the app first.
; Installs to Program Files\JKapps\WinXplorer (settings: %LOCALAPPDATA%\JKapps\WinXplorer); .NET is included.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
; ISCC /DTestName=WinXplorerTest builds a harmless copy for trying out installing, updating and uninstalling next to the
; real WinXplorer: its own id, folders and data, current user only, and it never touches the real registry entries
#ifdef TestName
  #define App TestName
  #define Id "{{7B0C6B0E-6E55-4C0B-9B57-3F1D5E0A7E57}"
#else
  #define App "WinXplorer"
  #define Id "{{2D784AD2-0C79-4041-96B3-A4656BD75681}"
#endif

[Setup]
AppId={#Id}
AppName={#App}
AppVersion={#AppVersion}
AppVerName={#App} {#AppVersion}
AppPublisher=Jazekss
AppPublisherURL=https://buymeacoffee.com/jazeknom
DefaultDirName={autopf}\JKapps\{#App}
DisableProgramGroupPage=yes
DisableDirPage=auto
#ifdef TestName
PrivilegesRequired=lowest
#else
PrivilegesRequired=admin
#endif
PrivilegesRequiredOverridesAllowed=dialog
UsePreviousAppDir=no
OutputDir=..\artifacts
OutputBaseFilename={#App}-Setup-{#AppVersion}
SetupIconFile=..\src\WinXplorer\Assets\WinXplorer.ico
UninstallDisplayIcon={app}\WinXplorer.exe
UninstallDisplayName={#App}
#ifdef TestName
Compression=zip/1
#else
Compression=lzma2/ultra64
SolidCompression=yes
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
CloseApplications=yes
MinVersion=10.0.17763

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "latvian"; MessagesFile: "Languages\Latvian.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "norwegian"; MessagesFile: "compiler:Languages\Norwegian.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "swedish"; MessagesFile: "compiler:Languages\Swedish.isl"

[CustomMessages]
OpenWindows=Open WinXplorer windows – closed while installing; they can be reopened afterwards:
WindowN=Window %1
ReopenWindows=Reopen the WinXplorer windows as they were
latvian.OpenWindows=Atvērtie WinXplorer logi – instalējot tiks aizvērti, pēc tam tos var atvērt atkal:
latvian.WindowN=%1. logs
latvian.ReopenWindows=Atvērt WinXplorer logus atkal, kā tie bija
german.OpenWindows=Geöffnete WinXplorer-Fenster – werden während der Installation geschlossen und können danach wieder geöffnet werden:
german.WindowN=Fenster %1
german.ReopenWindows=WinXplorer-Fenster wieder so öffnen, wie sie waren
norwegian.OpenWindows=Åpne WinXplorer-vinduer – lukkes under installasjonen og kan åpnes igjen etterpå:
norwegian.WindowN=Vindu %1
norwegian.ReopenWindows=Åpne WinXplorer-vinduene igjen slik de var
polish.OpenWindows=Otwarte okna WinXplorer – zostaną zamknięte podczas instalacji, potem można je otworzyć ponownie:
polish.WindowN=Okno %1
polish.ReopenWindows=Otwórz ponownie okna WinXplorer tak, jak były
russian.OpenWindows=Открытые окна WinXplorer – будут закрыты при установке, после неё их можно открыть снова:
russian.WindowN=Окно %1
russian.ReopenWindows=Снова открыть окна WinXplorer такими, какими они были
swedish.OpenWindows=Öppna WinXplorer-fönster – stängs under installationen och kan öppnas igen efteråt:
swedish.WindowN=Fönster %1
swedish.ReopenWindows=Öppna WinXplorer-fönstren igen som de var

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\artifacts\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Registry]
; JKapps convention: Program Files\JKapps\<App>, %LOCALAPPDATA%\JKapps\<App>, registry Software\JKapps\<App>
Root: HKA; Subkey: "Software\JKapps"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\JKapps\{#App}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\JKapps\{#App}"; ValueType: string; ValueName: "InstallPath"; ValueData: "{app}"
Root: HKA; Subkey: "Software\JKapps\{#App}"; ValueType: string; ValueName: "Version"; ValueData: "{#AppVersion}"

[Icons]
Name: "{autoprograms}\{#App}"; Filename: "{app}\WinXplorer.exe"
Name: "{autodesktop}\{#App}"; Filename: "{app}\WinXplorer.exe"; Tasks: desktopicon

#ifndef TestName
[Run]
; first start after installing is slow because the antivirus scans every new DLL as it is loaded:
; load them all once here (hidden), so the user's first start is a normal one
Filename: "{app}\WinXplorer.exe"; Parameters: "--warmup"; StatusMsg: "Preparing WinXplorer..."; Flags: runhidden waituntilterminated
; windows closed for the update (WinXplorer saved them when Windows asked it to close): all of them again, with their tabs
Filename: "{app}\WinXplorer.exe"; Parameters: "--restore-windows"; Description: "{cm:ReopenWindows}"; Flags: postinstall waituntilterminated runasoriginaluser; Check: HasWindowsToRestore
Filename: "{app}\WinXplorer.exe"; Description: "{cm:LaunchProgram,WinXplorer}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: not HasWindowsToRestore
; updated from WinXplorer itself (silent): open it again even when no window was left to restore – unless it was put off
; until WinXplorer was closed (/NORUN)
Filename: "{app}\WinXplorer.exe"; Flags: nowait runasoriginaluser; Check: Relaunch

[UninstallRun]
; folders go back to Windows Explorer, everything WinXplorer put into the registry and the Start menu is removed
Filename: "{app}\WinXplorer.exe"; Parameters: "--unregister"; RunOnceId: "WinXplorerUnregister"; Flags: waituntilterminated
#endif

[Code]
// WinXplorer keeps a small file per open window (…\JKapps\WinXplorer\windows\<process>.txt): one line per tab,
// "*" in front of the tab on top, then the tab's name, a tab character and its folder.
function DataDir: String;
begin
  Result := ExpandConstant('{localappdata}\JKapps\{#App}');
end;

function HasWindowsToRestore: Boolean;
begin
  Result := FileExists(DataDir + '\restore.txt');
end;

function Relaunch: Boolean;
begin
  Result := WizardSilent and (Pos('/NORUN', UpperCase(GetCmdTail)) = 0) and not HasWindowsToRestore;
end;

function OpenWindowsText(Space, NewLine: String): String;
var
  FindRec: TFindRec;
  Lines: TArrayOfString;
  I, N, P: Integer;
  Line, Title, Folder: String;
begin
  Result := '';
  N := 0;
  if FindFirst(DataDir + '\windows\*.txt', FindRec) then
  try
    repeat
      if LoadStringsFromFile(DataDir + '\windows\' + FindRec.Name, Lines) and (GetArrayLength(Lines) > 0) then
      begin
        N := N + 1;
        Result := Result + Space + FmtMessage(CustomMessage('WindowN'), [IntToStr(N)]) + NewLine;
        for I := 0 to GetArrayLength(Lines) - 1 do
        begin
          Line := Lines[I];
          if Length(Line) < 2 then Continue;
          Line := Copy(Line, 2, Length(Line));
          P := Pos(#9, Line);
          if P > 0 then
          begin
            Title := Copy(Line, 1, P - 1);
            Folder := Copy(Line, P + 1, Length(Line));
          end else begin
            Title := Line;
            Folder := '';
          end;
          if (Folder <> '') and (Folder <> Title) then
            Result := Result + Space + Space + Title + '   (' + Folder + ')' + NewLine
          else
            Result := Result + Space + Space + Title + NewLine;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  if N > 0 then Result := CustomMessage('OpenWindows') + NewLine + Result;
end;

// the "Ready to install" page also says which windows (and their tabs) will be closed
function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
var
  W: String;
begin
  Result := '';
  if MemoDirInfo <> '' then Result := Result + MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then Result := Result + MemoTasksInfo + NewLine + NewLine;
  W := OpenWindowsText(Space, NewLine);
  if W <> '' then Result := Result + W;
end;

// Each window may have a search-index helper running (WinXplorer.exe --build-index …). It has no window, so Windows
// can't ask it to close, and then the open windows weren't all closed (and remembered) before the update. Stop the
// helpers first – they only build the search index (built again later) or read a phone (--device-helper).
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -WindowStyle Hidden -Command "Get-CimInstance Win32_Process | Where-Object { $_.Name -eq ''WinXplorer.exe'' -and ($_.CommandLine -like ''*--build-index*'' -or $_.CommandLine -like ''*--device-helper*'') } | Invoke-CimMethod -Name Terminate | Out-Null"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// not reopened (the box was unticked): forget them, so they don't open by themselves at the next sign-in
procedure CurStepChanged(CurStep: TSetupStep);
var
  FindRec: TFindRec;
begin
  if CurStep <> ssDone then Exit;
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\RunOnce', 'WinXplorerRestore');
  if not HasWindowsToRestore then Exit;
  DeleteFile(DataDir + '\restore.txt');
  if FindFirst(DataDir + '\restore\*.json', FindRec) then
  try
    repeat
      DeleteFile(DataDir + '\restore\' + FindRec.Name);
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

// ---- uninstalling leaves nothing behind ----
// WinXplorer running from this folder is closed first (politely, then for good), or its files and settings would stay
function InitializeUninstall: Boolean;
var
  Code: Integer;
begin
  Result := True;
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -WindowStyle Hidden -Command "$p = Get-Process WinXplorer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq ''' + ExpandConstant('{app}\WinXplorer.exe') + ''' }; ' +
    'if ($p) { $p | ForEach-Object { [void]$_.CloseMainWindow() }; $p | Wait-Process -Timeout 4 -ErrorAction SilentlyContinue; $p | Where-Object { -not $_.HasExited } | Stop-Process -Force; Start-Sleep -Milliseconds 500 }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// settings, search index, icons and temporary files; the JKapps folder too when no other JKapps program uses it.
// The user's own files (and the view.wxv files in their folders) are never touched.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  DelTree(DataDir, True, True, True);
  RemoveDir(ExpandConstant('{localappdata}\JKapps'));
#ifndef TestName
  DelTree(ExpandConstant('{%TEMP}\WinXplorer'), True, True, True);
  DelTree(ExpandConstant('{%TEMP}\WinXplorer-update'), True, True, True);
#endif
end;
