; Built by build.ps1, which passes AppVersion, Stage and OutDir.
#ifndef AppVersion
  #error Run build.ps1
#endif
#define BepInExVersion "5.4.23.6"

[Setup]
AppId={{6E0B6C0B-1B0C-4E0E-9C55-3D0B1C5A7F42}
AppName=Darkwood: Extraction
AppVersion={#AppVersion}
AppVerName=Darkwood: Extraction {#AppVersion}
AppPublisher=Kierkegaardist
AppPublisherURL=https://github.com/Kierkegaardist/darkwood-extraction
VersionInfoVersion={#AppVersion}
DefaultDirName={code:DefaultDir}
AppendDefaultDirName=no
UsePreviousAppDir=no
DirExistsWarning=no
DisableProgramGroupPage=yes
; Asks for administrator rights only if the game folder needs them.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
UninstallFilesDir={app}\DarkwoodExtraction-Uninstall
UninstallDisplayName=Darkwood: Extraction
; The game is checked below. Nothing else can hold the files.
CloseApplications=no
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
OutputDir={#OutDir}
OutputBaseFilename=DarkwoodExtraction-v{#AppVersion}-Setup

[Messages]
SetupAppTitle=Darkwood: Extraction
SetupWindowTitle=Darkwood: Extraction {#AppVersion}
WizardSelectDir=GAME FOLDER
SelectDirDesc=Folder with Darkwood.exe
SelectDirLabel3=Darkwood folder:
SelectDirBrowseLabel=
WizardReady=READY
ReadyLabel1=
ReadyLabel2a=
ReadyLabel2b=
FinishedHeadingLabel=INSTALLED
FinishedLabel=Main menu > EXTRACTION
FinishedLabelNoIcons=Main menu > EXTRACTION
ClickFinish=

[InstallDelete]
; Files that this version no longer has.
Type: filesandordirs; Name: "{app}\BepInEx\plugins\DarkwoodExtraction"

[Files]
; Left alone by the uninstaller, see CurUninstallStepChanged.
Source: "{#Stage}\bepinex\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs uninsneveruninstall; Check: NeedsLoader
Source: "{#Stage}\mod\*"; DestDir: "{app}\BepInEx\plugins\DarkwoodExtraction"; Flags: ignoreversion recursesubdirs createallsubdirs

[UninstallDelete]
Type: filesandordirs; Name: "{app}\BepInEx\plugins\DarkwoodExtraction"

[Run]
Filename: "steam://rungameid/274520"; Description: "LAUNCH DARKWOOD"; Flags: postinstall shellexec nowait skipifsilent; Check: IsSteam
Filename: "{app}\Darkwood.exe"; WorkingDir: "{app}"; Description: "LAUNCH DARKWOOD"; Flags: postinstall nowait skipifsilent runasoriginaluser; Check: not IsSteam

[Code]
var
  Found, Labels: TStringList;
  Pick: TInputOptionWizardPage;
  LoaderChecked, LoaderNeeded, LoaderWasThere: Boolean;

// ---- finding the game ----

procedure AddGame(Kind, Dir: String);
var I: Integer;
begin
  Dir := RemoveBackslashUnlessRoot(Trim(Dir));
  StringChangeEx(Dir, '/', '\', True);
  if (Dir = '') or not FileExists(AddBackslash(Dir) + 'Darkwood.exe') then Exit;
  for I := 0 to Found.Count - 1 do
    if CompareText(Found[I], Dir) = 0 then Exit;
  Found.Add(Dir);
  Labels.Add(Kind + ':  ' + Dir);
end;

// A line of libraryfolders.vdf: "path"  "D:\\Games\\Steam"
function PathInLine(Line: String): String;
var P: Integer;
begin
  Result := '';
  Line := Trim(Line);
  if Pos('"path"', Lowercase(Line)) <> 1 then Exit;
  Delete(Line, 1, 6);
  P := Pos('"', Line);
  if P = 0 then Exit;
  Delete(Line, 1, P);
  P := Pos('"', Line);
  if P = 0 then Exit;
  Result := Copy(Line, 1, P - 1);
  StringChangeEx(Result, '\\', '\', True);
end;

procedure AddSteam(Steam: String);
var
  Lines: TArrayOfString;
  I: Integer;
  Dir: String;
begin
  if Steam = '' then Exit;
  StringChangeEx(Steam, '/', '\', True);
  Steam := AddBackslash(Steam);
  AddGame('STEAM', Steam + 'steamapps\common\Darkwood');
  if LoadStringsFromFile(Steam + 'steamapps\libraryfolders.vdf', Lines) then
    for I := 0 to GetArrayLength(Lines) - 1 do
    begin
      Dir := PathInLine(Lines[I]);
      if Dir <> '' then AddGame('STEAM', AddBackslash(Dir) + 'steamapps\common\Darkwood');
    end;
end;

// Galaxy and the offline installers both write here. Any id, as long as Darkwood.exe is in the folder.
procedure AddGog(Root: Integer);
var
  Ids: TArrayOfString;
  I: Integer;
  Dir: String;
begin
  if RegGetSubkeyNames(Root, 'SOFTWARE\GOG.com\Games', Ids) then
    for I := 0 to GetArrayLength(Ids) - 1 do
      if RegQueryStringValue(Root, 'SOFTWARE\GOG.com\Games\' + Ids[I], 'path', Dir) then AddGame('GOG', Dir);
end;

procedure FindGames;
var Dir: String;
begin
  Found := TStringList.Create;
  Labels := TStringList.Create;
  if RegQueryStringValue(HKLM32, 'SOFTWARE\Valve\Steam', 'InstallPath', Dir) then AddSteam(Dir);
  if RegQueryStringValue(HKCU, 'Software\Valve\Steam', 'SteamPath', Dir) then AddSteam(Dir);
  AddGog(HKLM32);
  if IsWin64 then AddGog(HKLM64);
#ifdef TestGog
  AddGog(HKCU);
#endif
  AddGame('GOG', ExpandConstant('{sd}\GOG Games\Darkwood'));
  AddGame('GOG', ExpandConstant('{commonpf32}\GOG Galaxy\Games\Darkwood'));
end;

function DefaultDir(Param: String): String;
begin
  if Found.Count > 0 then Result := Found[0] else Result := ExpandConstant('{sd}\Darkwood');
end;

function IsSteam: Boolean;
begin
  Result := Pos('\steamapps\common\', Lowercase(ExpandConstant('{app}'))) > 0;
end;

// ---- checking the game ----

// Only this copy counts.
function IsRunning(Dir: String): Boolean;
var
  Locator, Service, List: Variant;
  I: Integer;
  Path: String;
begin
  Result := False;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    List := Service.ExecQuery('SELECT ExecutablePath FROM Win32_Process WHERE Name="Darkwood.exe"');
    for I := 0 to List.Count - 1 do
    begin
      Path := '';
      if not VarIsNull(List.ItemIndex(I).ExecutablePath) then Path := List.ItemIndex(I).ExecutablePath;
      // Hidden from this user: rather too careful.
      if (Path = '') or (CompareText(Path, AddBackslash(Dir) + 'Darkwood.exe') = 0) then Result := True;
    end;
  except
    Log('Process list not available: ' + GetExceptionMessage);
  end;
end;

function Is64Bit(FileName: String): Boolean;
var
  Stream: TFileStream;
  Bytes: AnsiString;
  At: Integer;
begin
  Result := False;
  try
    Stream := TFileStream.Create(FileName, fmOpenRead or fmShareDenyNone);
    try
      SetLength(Bytes, 1024);
      if Stream.Read(Bytes, 1024) < 1024 then Exit;
      At := Ord(Bytes[61]) + Ord(Bytes[62]) * 256;
      // Machine type 8664 behind the PE signature.
      if At + 6 <= 1024 then
        Result := (Ord(Bytes[At + 5]) = $64) and (Ord(Bytes[At + 6]) = $86);
    finally
      Stream.Free;
    end;
  except
    Log('Cannot read ' + FileName + ': ' + GetExceptionMessage);
  end;
end;

function Problem(Dir: String): String;
begin
  Dir := AddBackslash(Dir);
  Result := '';
  if not FileExists(Dir + 'Darkwood.exe') then
    Result := 'Darkwood.exe NOT FOUND IN THIS FOLDER'
  else if not Is64Bit(Dir + 'Darkwood.exe') then
    Result := '32-BIT GAME VERSION NOT SUPPORTED'
  else if not DirExists(Dir + 'MonoBleedingEdge') or not FileExists(Dir + 'Darkwood_Data\Managed\Assembly-CSharp.dll') then
    Result := 'GAME VERSION NOT SUPPORTED: UPDATE DARKWOOD'
  else if FileExists(Dir + 'BepInEx\core\BepInEx.Core.dll') then
    Result := 'BepInEx 6 INSTALLED: BepInEx 5 REQUIRED'
  else if IsRunning(Dir) then
    Result := 'DARKWOOD IS RUNNING: CLOSE IT FIRST';
end;

function CanWrite(Dir: String): Boolean;
var Probe: String;
begin
  Probe := AddBackslash(Dir) + 'dwx_write_test.tmp';
  Result := SaveStringToFile(Probe, '', False);
  if Result then DeleteFile(Probe);
end;

// ---- BepInEx ----

function NeedsLoader: Boolean;
var
  Dir: String;
  Have, Want: Int64;
begin
  // Asked once per file, while they are being replaced.
  if not LoaderChecked then
  begin
    Dir := AddBackslash(WizardDirValue);
    LoaderWasThere := FileExists(Dir + 'BepInEx\core\BepInEx.dll');
    StrToVersion('5.4.23.0', Want);
    LoaderNeeded := not LoaderWasThere or not FileExists(Dir + 'winhttp.dll') or not FileExists(Dir + 'doorstop_config.ini')
      or not GetPackedVersion(Dir + 'BepInEx\core\BepInEx.dll', Have) or (ComparePackedVersion(Have, Want) < 0);
  end;
  Result := LoaderNeeded;
end;

// ---- pages ----

function InitializeSetup: Boolean;
begin
  FindGames;
  Result := True;
end;

procedure InitializeWizard;
var
  I: Integer;
  Asked: String;
begin
  Pick := CreateInputOptionPage(wpWelcome, 'GAME VERSION', 'Steam or GOG', '', True, False);
  for I := 0 to Labels.Count - 1 do Pick.Add(Labels[I]);
  Pick.Add('OTHER FOLDER');
  Pick.SelectedValueIndex := 0;
  Asked := RemoveBackslashUnlessRoot(ExpandConstant('{param:DIR|}'));
  if Asked <> '' then
  begin
    Pick.SelectedValueIndex := Found.Count;
    for I := 0 to Found.Count - 1 do
      if CompareText(Found[I], Asked) = 0 then Pick.SelectedValueIndex := I;
  end;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := ((PageID = Pick.ID) and (Found.Count = 0))
    or ((PageID = wpSelectDir) and (Pick.SelectedValueIndex < Found.Count));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Text: String;
  Code: Integer;
begin
  Result := True;
  // The silent mode has its folder already and is checked in PrepareToInstall.
  if WizardSilent then Exit;
  if (CurPageID = Pick.ID) and (Pick.SelectedValueIndex < Found.Count) then
    WizardForm.DirEdit.Text := Found[Pick.SelectedValueIndex]
  else if CurPageID <> wpSelectDir then
    Exit;
  Text := Problem(WizardDirValue);
  if Text <> '' then
  begin
    MsgBox(Text, mbError, MB_OK);
    Result := False;
  end
  else if not CanWrite(WizardDirValue) then
  begin
    Result := False;
    if IsAdmin then
      MsgBox('NO WRITE ACCESS TO THIS FOLDER', mbError, MB_OK)
    else if MsgBox('THIS FOLDER NEEDS ADMINISTRATOR RIGHTS. RESTART AS ADMINISTRATOR?', mbConfirmation, MB_YESNO) = IDYES then
      if ShellExec('runas', ExpandConstant('{srcexe}'), '/ALLUSERS /DIR="' + WizardDirValue + '"', '', SW_SHOWNORMAL, ewNoWait, Code) then
      begin
        // This one makes way without asking.
        Pick.Tag := 1;
        WizardForm.Close;
      end;
  end;
end;

procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if Pick.Tag = 1 then Confirm := False;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := 'FOLDER:  ' + WizardDirValue + NewLine + 'MOD:  {#AppVersion}' + NewLine;
  if NeedsLoader then
    Result := Result + 'BepInEx:  {#BepInExVersion}'
  else
    Result := Result + 'BepInEx:  INSTALLED';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := Problem(WizardDirValue);
  if (Result = '') and not CanWrite(WizardDirValue) then Result := 'NO WRITE ACCESS TO THIS FOLDER';
  if Result <> '' then Exit;
  LoaderChecked := False;
  NeedsLoader;
  LoaderChecked := True;
end;

function Marker: String;
begin
  Result := ExpandConstant('{app}\DarkwoodExtraction-Uninstall\bepinex.txt');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // The uninstaller only takes away a BepInEx that came with the mod.
  if (CurStep = ssPostInstall) and LoaderNeeded and not LoaderWasThere then
  begin
    ForceDirectories(ExtractFileDir(Marker));
    SaveStringToFile(Marker, '{#BepInExVersion}', False);
  end;
end;

// ---- uninstalling ----

function InitializeUninstall: Boolean;
begin
  Result := not IsRunning(ExpandConstant('{app}'));
  if not Result then
    SuppressibleMsgBox('DARKWOOD IS RUNNING: CLOSE IT FIRST', mbError, MB_OK, IDOK);
end;

function IsEmptyDir(Dir: String): Boolean;
var Rec: TFindRec;
begin
  Result := True;
  if FindFirst(AddBackslash(Dir) + '*', Rec) then
  try
    repeat
      if (Rec.Name <> '.') and (Rec.Name <> '..') then Result := False;
    until not Result or not FindNext(Rec);
  finally
    FindClose(Rec);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var Dir: String;
begin
  if (CurUninstallStep <> usPostUninstall) or not FileExists(Marker) then Exit;
  Dir := ExpandConstant('{app}\');
  // Other mods still need it.
  if IsEmptyDir(Dir + 'BepInEx\plugins') and IsEmptyDir(Dir + 'BepInEx\patchers') then
  begin
    DelTree(Dir + 'BepInEx', True, True, True);
    DeleteFile(Dir + 'winhttp.dll');
    DeleteFile(Dir + 'doorstop_config.ini');
    DeleteFile(Dir + '.doorstop_version');
    DeleteFile(Dir + 'changelog.txt');
  end;
  DeleteFile(Marker);
  RemoveDir(ExtractFileDir(Marker));
end;
