[Code]
const
  WinStickerProcessName = 'WinSticker.exe';
  WinStickerDataSettingsPath = '{localappdata}\WinSticker\data\settings.json';
  WinStickerDefaultManagedStorageRootPath = '{%USERPROFILE}\WinSticker';
  WinStickerAppDataRootPath = '{localappdata}\WinSticker';
  WinStickerRecoveryRootPath = '{localappdata}\WinSticker-Recovery';
  // Identity Name of the Microsoft Store (MSIX) package declared in
  // src\WinSticker\Package.appxmanifest. The Store edition keeps its data inside
  // its own MSIX LocalCache, separate from the two data roots above, so this
  // uninstaller never deletes Store data; while the Store edition is present
  // (or its state cannot be verified) those roots are still kept as a
  // conservative safety measure.
  WinStickerStorePackageIdentityName = 'WinSticker';
  WinStickerTemporaryRootPath = '{%TEMP}\WinSticker';
  WinStickerProductRegistryKey = 'Software\WinSticker';
  WinStickerStartupRunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  WinStickerStartupTaskNamePrefix = 'WinSticker User Startup';
  WinStickerAppUserModelId = 'WinSticker.WinSticker';
  WinStickerAppUserModelIdRegistryKey = 'Software\Classes\AppUserModelId';
  WinStickerNotificationSettingsRegistryKey = 'Software\Microsoft\Windows\CurrentVersion\Notifications\Settings';
  WinStickerClassesClsidRegistryKey = 'Software\Classes\CLSID';
  WinStickerPurgeUserDataParameter = '/PURGEUSERDATA';
  WinStickerManagedStorageShortcutFileName = 'WinSticker Files.lnk';
  WinStickerManagedStorageShortcutDescription = 'WinSticker managed storage';
  // Three states of the Microsoft Store edition probe: not registered for the
  // current user, registered for the current user, or unverifiable. Unknown
  // is handled exactly like installed (fail closed) so shared user content is
  // never purged while the Store edition's presence is in doubt.
  StoreWinStickerStateNotInstalled = 0;
  StoreWinStickerStateInstalled = 1;
  StoreWinStickerStateUnknown = 2;

var
  PurgeWinStickerAppData: Boolean;

function TrimString(Value: string): string;
begin
  Result := Trim(Value);
end;

function UnescapeJsonString(Value: string): string;
begin
  StringChangeEx(Value, '\/', '/', True);
  StringChangeEx(Value, '\\', '\', True);
  StringChangeEx(Value, '\"', '"', True);
  Result := Value;
end;

function TryReadJsonStringValue(Json: string; PropertyName: string; var Value: string): Boolean;
var
  Key: string;
  KeyPosition: Integer;
  ColonPosition: Integer;
  StartPosition: Integer;
  EndPosition: Integer;
  CurrentPosition: Integer;
  BackslashCount: Integer;
begin
  Result := False;
  Value := '';
  Key := '"' + PropertyName + '"';
  KeyPosition := Pos(Key, Json);
  if KeyPosition = 0 then
    Exit;

  ColonPosition := KeyPosition + Length(Key);
  while (ColonPosition <= Length(Json)) and (Copy(Json, ColonPosition, 1) <> ':') do
    ColonPosition := ColonPosition + 1;

  if ColonPosition > Length(Json) then
    Exit;

  StartPosition := ColonPosition + 1;
  while (StartPosition <= Length(Json)) and
        ((Copy(Json, StartPosition, 1) = ' ') or
         (Copy(Json, StartPosition, 1) = #9) or
         (Copy(Json, StartPosition, 1) = #10) or
         (Copy(Json, StartPosition, 1) = #13)) do
    StartPosition := StartPosition + 1;

  if (StartPosition > Length(Json)) or (Copy(Json, StartPosition, 1) <> '"') then
    Exit;

  CurrentPosition := StartPosition + 1;
  while CurrentPosition <= Length(Json) do
  begin
    if Copy(Json, CurrentPosition, 1) = '"' then
    begin
      BackslashCount := 0;
      EndPosition := CurrentPosition - 1;
      while (EndPosition >= StartPosition + 1) and (Copy(Json, EndPosition, 1) = '\') do
      begin
        BackslashCount := BackslashCount + 1;
        EndPosition := EndPosition - 1;
      end;

      if (BackslashCount mod 2) = 0 then
      begin
        Value := UnescapeJsonString(Copy(Json, StartPosition + 1, CurrentPosition - StartPosition - 1));
        Result := True;
        Exit;
      end;
    end;

    CurrentPosition := CurrentPosition + 1;
  end;
end;

function GetManagedStorageRootPath: string;
var
  SettingsPath: string;
  Json: AnsiString;
  ConfiguredPath: string;
begin
  Result := ExpandConstant(WinStickerDefaultManagedStorageRootPath);
  SettingsPath := ExpandConstant(WinStickerDataSettingsPath);

  if not FileExists(SettingsPath) then
    Exit;

  if not LoadStringFromFile(SettingsPath, Json) then
    Exit;

  if TryReadJsonStringValue(Json, 'defaultManagedStorageRootPath', ConfiguredPath) then
  begin
    ConfiguredPath := TrimString(ConfiguredPath);
    if ConfiguredPath <> '' then
      Result := ConfiguredPath;
  end;
end;

procedure GetManagedStorageShortcutPath(var ShortcutPath: string);
var
  SettingsPath: string;
  Json: AnsiString;
  ConfiguredPath: string;
begin
  ShortcutPath := '';
  SettingsPath := ExpandConstant(WinStickerDataSettingsPath);

  if not FileExists(SettingsPath) then
    Exit;

  if not LoadStringFromFile(SettingsPath, Json) then
    Exit;

  if TryReadJsonStringValue(Json, 'managedStorageDesktopShortcutPath', ConfiguredPath) then
    ShortcutPath := TrimString(ConfiguredPath);
end;

function IsSafeDesktopShortcutPath(ShortcutPath: string): Boolean;
begin
  Result :=
    (ShortcutPath <> '') and
    (CompareText(ExtractFileExt(ShortcutPath), '.lnk') = 0) and
    SameInstallPath(ExtractFileDir(ShortcutPath), ExpandConstant('{userdesktop}'));
end;

function ShortcutTargetsManagedStorage(
  ShortcutPath: string;
  FolderPath: string): Boolean;
var
  TargetPath: string;
begin
  Result :=
    IsSafeDesktopShortcutPath(ShortcutPath) and
    TryReadShortcutTarget(ShortcutPath, TargetPath) and
    SameInstallPath(TargetPath, FolderPath);
end;

function FindManagedStorageShortcut(
  FolderPath: string;
  ConfiguredShortcutPath: string;
  var ShortcutPath: string): Boolean;
var
  CandidatePath: string;
  CandidateName: string;
  Number: Integer;
begin
  Result := False;
  ShortcutPath := '';

  if ShortcutTargetsManagedStorage(ConfiguredShortcutPath, FolderPath) then
  begin
    ShortcutPath := ConfiguredShortcutPath;
    Result := True;
    Exit;
  end;

  for Number := 1 to 99 do
  begin
    if Number = 1 then
      CandidateName := WinStickerManagedStorageShortcutFileName
    else
      CandidateName := 'WinSticker Files (' + IntToStr(Number) + ').lnk';

    CandidatePath := AddBackslash(ExpandConstant('{userdesktop}')) + CandidateName;
    if ShortcutTargetsManagedStorage(CandidatePath, FolderPath) then
    begin
      ShortcutPath := CandidatePath;
      Result := True;
      Exit;
    end;
  end;
end;

function GetAvailableManagedStorageShortcutPath(
  ConfiguredShortcutPath: string): string;
var
  CandidatePath: string;
  CandidateName: string;
  Number: Integer;
begin
  Result := '';
  if IsSafeDesktopShortcutPath(ConfiguredShortcutPath) and
     (not FileExists(ConfiguredShortcutPath)) and
     (not DirExists(ConfiguredShortcutPath)) then
  begin
    Result := ConfiguredShortcutPath;
    Exit;
  end;

  for Number := 1 to 99 do
  begin
    if Number = 1 then
      CandidateName := WinStickerManagedStorageShortcutFileName
    else
      CandidateName := 'WinSticker Files (' + IntToStr(Number) + ').lnk';

    CandidatePath := AddBackslash(ExpandConstant('{userdesktop}')) + CandidateName;
    if (not FileExists(CandidatePath)) and (not DirExists(CandidatePath)) then
    begin
      Result := CandidatePath;
      Exit;
    end;
  end;
end;

function CreateManagedStorageShortcut(
  ShortcutPath: string;
  FolderPath: string): Boolean;
var
  ShellObject: Variant;
  ShortcutObject: Variant;
begin
  Result := False;
  if (ShortcutPath = '') or (not DirExists(FolderPath)) then
    Exit;

  try
    ShellObject := CreateOleObject('WScript.Shell');
    ShortcutObject := ShellObject.CreateShortcut(ShortcutPath);
    ShortcutObject.TargetPath := FolderPath;
    ShortcutObject.WorkingDirectory := FolderPath;
    ShortcutObject.Description := WinStickerManagedStorageShortcutDescription;
    ShortcutObject.Save;
    Result := FileExists(ShortcutPath);
  except
    Log('WinSticker uninstall could not create the managed storage shortcut: ' + ShortcutPath);
  end;
end;

function FolderContainsManagedStorageItems(FolderPath: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(FolderPath) then
    Exit;

  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure OfferManagedStorageShortcut;
var
  FolderPath: string;
  ConfiguredShortcutPath: string;
  ExistingShortcutPath: string;
  NewShortcutPath: string;
begin
  FolderPath := GetManagedStorageRootPath;

  // The shortcut is a recovery affordance for a person watching the
  // uninstaller; silent runs have nobody to ask and must not spawn desktop
  // icons (a suppressed prompt would fall through to the default Yes).
  if UninstallSilent then
  begin
    Log('WinSticker silent uninstall skipped the managed storage shortcut offer. Managed storage root: ' + FolderPath);
    Exit;
  end;

  if not FolderContainsManagedStorageItems(FolderPath) then
    Exit;

  GetManagedStorageShortcutPath(ConfiguredShortcutPath);

  if FindManagedStorageShortcut(
       FolderPath,
       ConfiguredShortcutPath,
       ExistingShortcutPath) then
  begin
    Log('WinSticker managed storage shortcut already exists: ' + ExistingShortcutPath);
    Exit;
  end;

  if SuppressibleMsgBox(
       FmtMessage(ExpandConstant('{cm:ManagedStorageShortcutPrompt}'), [FolderPath]),
       mbConfirmation,
       MB_YESNO or MB_DEFBUTTON1,
       IDYES) <> IDYES then
  begin
    Log('WinSticker managed storage shortcut creation was declined.');
    Exit;
  end;

  NewShortcutPath := GetAvailableManagedStorageShortcutPath(ConfiguredShortcutPath);
  if CreateManagedStorageShortcut(NewShortcutPath, FolderPath) then
    Log('WinSticker uninstall created managed storage shortcut: ' + NewShortcutPath)
  else
    SuppressibleMsgBox(
      FmtMessage(ExpandConstant('{cm:ManagedStorageShortcutCreateFailed}'), [FolderPath]),
      mbError,
      MB_OK,
      IDOK);
end;

function CountFolderContents(FolderPath: string; var FileCount: Integer; var FolderCount: Integer): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  FileCount := 0;
  FolderCount := 0;

  if not DirExists(FolderPath) then
    Exit;

  Result := True;
  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
            FolderCount := FolderCount + 1
          else
            FileCount := FileCount + 1;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function BuildManagedStorageSummary(FolderPath: string): string;
var
  FindRec: TFindRec;
  DisplayedCount: Integer;
  ItemLine: string;
begin
  Result := '';
  DisplayedCount := 0;

  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          if DisplayedCount < 12 then
          begin
            if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
              ItemLine := '  ' + ExpandConstant('{cm:FolderItem}') + ' ' + FindRec.Name
            else
              ItemLine := '  ' + ExpandConstant('{cm:FileItem}') + ' ' + FindRec.Name;

            Result := Result + ItemLine + #13#10;
          end;

          DisplayedCount := DisplayedCount + 1;
        end;
      until FindNext(FindRec) = False;
    finally
      FindClose(FindRec);
    end;
  end;

  if DisplayedCount > 12 then
    Result := Result + '  ' + FmtMessage(ExpandConstant('{cm:MoreItems}'), [IntToStr(DisplayedCount - 12)]) + #13#10;
end;

function ConfirmManagedStoragePreserved: Boolean;
var
  FolderPath: string;
  FileCount: Integer;
  FolderCount: Integer;
  Summary: string;
  MessageText: string;
begin
  Result := True;
  FolderPath := GetManagedStorageRootPath;

  if not CountFolderContents(FolderPath, FileCount, FolderCount) then
    Exit;

  if (FileCount = 0) and (FolderCount = 0) then
    Exit;

  Summary := BuildManagedStorageSummary(FolderPath);
  MessageText :=
    ExpandConstant('{cm:ConfirmStorageTitle}') + ':' + #13#10 +
    FolderPath + #13#10#13#10 +
    FmtMessage(ExpandConstant('{cm:ConfirmStorageBody}'), [IntToStr(FolderCount), IntToStr(FileCount)]) + #13#10#13#10 +
    Summary +
    ExpandConstant('{cm:ConfirmStorageFooter}');

  Result := SuppressibleMsgBox(
    MessageText,
    mbConfirmation,
    MB_YESNO or MB_DEFBUTTON2,
    IDYES) = IDYES;
end;

function HasUninstallParameter(ParameterName: string): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), ParameterName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function GetStoreWinStickerInstallState: Integer;
var
  ResultCode: Integer;
begin
  // Three-state probe for the Microsoft Store edition. The Store edition
  // stores its data in its own MSIX LocalCache, not in the data roots this
  // uninstaller manages, so the result only decides whether the direct
  // edition's data may be purged. Get-AppxPackage without -AllUsers only
  // reports packages registered for the current user, which is the same
  // profile whose data this uninstaller would purge: purging only happens
  // outside admin install mode (see InitializeUninstall), and even an
  // all-users uninstaller is elevated from the initiating user's session, so
  // that user's package registration is the one that matters. PowerShell exit
  // codes: 0 = the package is registered for this user, 1 = Get-AppxPackage
  // returned nothing (not installed), 2 = the probe itself failed, 3 = the
  // probe exceeded its 30-second Wait-Job budget, anything else = the probe
  // failed unexpectedly. A failed or timed-out probe never silently becomes
  // "not installed": systems without the AppX platform are short-circuited
  // by the pre-check below before PowerShell is spawned, and every other
  // failure stays Unknown, which callers treat as installed.
  Result := StoreWinStickerStateUnknown;

  // Platform pre-check, using only native Inno Setup calls so no extra
  // process is spawned. LTSC and stripped-down Windows ship without the AppX
  // platform: with neither the %WINDIR%\System32\WindowsApps directory nor
  // the AppXSvc service present, no Store edition can be installed at all,
  // so the purge may proceed. It runs before the PowerShell probe so those
  // systems never spawn a process that cannot answer the question. On an
  // AppX-capable system the state stays Unknown and callers must fail closed.
  if (not DirExists(ExpandConstant('{win}\System32\WindowsApps'))) and
     (not RegKeyExists(HKEY_LOCAL_MACHINE, 'SYSTEM\CurrentControlSet\Services\AppXSvc')) then
  begin
    Result := StoreWinStickerStateNotInstalled;
    Log('WinSticker uninstall found no AppX platform (WindowsApps directory and AppXSvc service are absent); the Microsoft Store edition cannot be installed.');
    Exit;
  end;

  // The Get-AppxPackage probe runs inside a PowerShell job with a hard
  // 30-second budget: a wedged AppX repository must not hang the uninstall
  // entry points that call this function. A job's exit code does not
  // propagate to the parent, so the job scriptblock reports 0/1/2 as its
  // output and the outer script maps that output to its own exit codes;
  // a timeout stops and removes the job and exits 3, which lands in the
  // catch-all branch below (Unknown, fail closed).
  if not Exec(
       ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
       '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "try { $job = Start-Job { try { if (Get-AppxPackage -Name ''' +
         WinStickerStorePackageIdentityName +
         ''' -ErrorAction Stop) { 0 } else { 1 } } catch { 2 } }; if (Wait-Job -Job $job -Timeout 30) { $code = Receive-Job -Job $job; ' +
         'Remove-Job -Job $job -Force; if ($code -eq 0) { exit 0 }; if ($code -eq 1) { exit 1 }; exit 2 }; ' +
         'Stop-Job -Job $job; Remove-Job -Job $job -Force; exit 3 } catch { exit 2 }"',
       '',
       SW_HIDE,
       ewWaitUntilTerminated,
       ResultCode) then
    Log('WinSticker uninstall could not start the Microsoft Store edition detection.')
  else
  begin
    case ResultCode of
      0:
        begin
          Result := StoreWinStickerStateInstalled;
          Log('WinSticker uninstall detected the Microsoft Store edition for the current user.');
          Exit;
        end;
      1:
        begin
          Result := StoreWinStickerStateNotInstalled;
          Log('WinSticker uninstall found no Microsoft Store edition for the current user.');
          Exit;
        end;
    else
      Log('WinSticker uninstall could not detect the Microsoft Store edition (PowerShell exit code ' + IntToStr(ResultCode) + ').');
    end;
  end;

  Log('WinSticker uninstall could not verify the Microsoft Store edition on an AppX-capable system; treating it as installed to protect user data.');
end;

function ChooseAppDataRemoval: Boolean;
var
  Choice: Integer;
  DataPaths: string;
  ButtonLabels: TArrayOfString;
begin
  Result := False;
  PurgeWinStickerAppData := HasUninstallParameter(WinStickerPurgeUserDataParameter);
  if PurgeWinStickerAppData then
  begin
    case GetStoreWinStickerInstallState of
      StoreWinStickerStateInstalled:
        begin
          PurgeWinStickerAppData := False;
          Log('WinSticker uninstall skipped the /PURGEUSERDATA purge because the Microsoft Store edition is still installed for this user.');
          // Interactive callers deserve the same explanation the Unknown
          // branch gets; silent runs suppress this automatically.
          SuppressibleMsgBox(
            ExpandConstant('{cm:StoreEditionDataPreserved}'),
            mbInformation,
            MB_OK,
            IDOK);
        end;
      StoreWinStickerStateUnknown:
        begin
          PurgeWinStickerAppData := False;
          Log('WinSticker uninstall skipped the /PURGEUSERDATA purge because the Microsoft Store edition state could not be verified.');
          SuppressibleMsgBox(
            ExpandConstant('{cm:StoreEditionStateUnknown}'),
            mbInformation,
            MB_OK,
            IDOK);
        end;
    else
      Log('WinSticker uninstall will purge application data because /PURGEUSERDATA was specified.');
    end;
    Result := True;
    Exit;
  end;

  DataPaths :=
    ExpandConstant(WinStickerAppDataRootPath) + #13#10 +
    ExpandConstant(WinStickerRecoveryRootPath);
  ButtonLabels := [
    ExpandConstant('{cm:KeepAppDataButton}'),
    ExpandConstant('{cm:RemoveAppDataButton}')];
  Choice := SuppressibleTaskDialogMsgBox(
    ExpandConstant('{cm:AppDataChoiceTitle}'),
    FmtMessage(ExpandConstant('{cm:ConfirmRemoveAppData}'), [DataPaths]),
    mbConfirmation,
    MB_YESNOCANCEL,
    ButtonLabels,
    0,
    IDYES);

  case Choice of
    IDYES:
      begin
        PurgeWinStickerAppData := False;
        Log('WinSticker uninstall will preserve application data and recovery snapshots.');
        Result := True;
      end;
    IDNO:
      begin
        case GetStoreWinStickerInstallState of
          StoreWinStickerStateInstalled:
            begin
              PurgeWinStickerAppData := False;
              Log('WinSticker uninstall preserved application data because the Microsoft Store edition is still installed for this user.');
              SuppressibleMsgBox(
                ExpandConstant('{cm:StoreEditionDataPreserved}'),
                mbInformation,
                MB_OK,
                IDOK);
            end;
          StoreWinStickerStateUnknown:
            begin
              PurgeWinStickerAppData := False;
              Log('WinSticker uninstall preserved application data because the Microsoft Store edition state could not be verified.');
              SuppressibleMsgBox(
                ExpandConstant('{cm:StoreEditionStateUnknown}'),
                mbInformation,
                MB_OK,
                IDOK);
            end;
        else
          begin
            PurgeWinStickerAppData := True;
            Log('WinSticker uninstall will permanently remove application data and recovery snapshots.');
          end;
        end;
        Result := True;
      end;
    else
      Log('WinSticker uninstall was cancelled at the application data choice.');
  end;
end;

procedure StopWinStickerProcess;
begin
  Log('正在停止 WinSticker 进程。');
  if not StopWinStickerProcessesAtPath(ExpandConstant('{app}')) then
    Log('WinSticker uninstall could not stop only the current installation processes.');
end;

function ShortcutTargetsCurrentInstall(ShortcutPath: string): Boolean;
var
  TargetPath: string;
begin
  Result :=
    TryReadShortcutTarget(ShortcutPath, TargetPath) and
    SameInstallPath(ExtractFileDir(TargetPath), ExpandConstant('{app}')) and
    (CompareText(ExtractFileName(TargetPath), WinStickerProcessName) = 0);
end;

procedure RemoveStartupRegistryEntry;
var
  Value: string;
  StartupExecutablePath: string;
  StartupShortcutPath: string;
begin
  if RegQueryStringValue(HKEY_CURRENT_USER, WinStickerStartupRunKey, 'WinSticker', Value) then
  begin
    StartupExecutablePath := ExtractExecutablePath(Value);
    if SameInstallPath(ExtractFileDir(StartupExecutablePath), ExpandConstant('{app}')) and
       (CompareText(ExtractFileName(StartupExecutablePath), WinStickerProcessName) = 0) and
       RegDeleteValue(HKEY_CURRENT_USER, WinStickerStartupRunKey, 'WinSticker') then
      Log('WinSticker uninstall removed startup registry entry.')
    else
      Log('WinSticker uninstall preserved startup registry entry owned by another WinSticker installation.')
  end;

  // Also remove the legacy startup folder shortcut.
  StartupShortcutPath := ExpandConstant('{userstartup}\WinSticker.lnk');
  if ShortcutTargetsCurrentInstall(StartupShortcutPath) then
  begin
    if DeleteFile(StartupShortcutPath) then
      Log('WinSticker uninstall removed legacy startup shortcut.')
    else
      Log('WinSticker uninstall failed to remove legacy startup shortcut.');
  end;
end;

function IsWinStickerStartupTaskName(TaskName: string): Boolean;
begin
  Result :=
    (CompareText(TaskName, WinStickerStartupTaskNamePrefix) = 0) or
    (Pos(Uppercase(WinStickerStartupTaskNamePrefix + '-'), Uppercase(TaskName)) = 1);
end;

procedure RemoveStartupScheduledTasks;
var
  ScheduleService: Variant;
  RootFolder: Variant;
  RegisteredTasks: Variant;
  RegisteredTask: Variant;
  TaskDefinition: Variant;
  Actions: Variant;
  Action: Variant;
  ActionPath: string;
  TaskName: string;
  TaskIndex: Integer;
begin
  try
    ScheduleService := CreateOleObject('Schedule.Service');
    ScheduleService.Connect;
    RootFolder := ScheduleService.GetFolder('\');
    RegisteredTasks := RootFolder.GetTasks(1);

    for TaskIndex := RegisteredTasks.Count downto 1 do
    begin
      RegisteredTask := RegisteredTasks.Item(TaskIndex);
      TaskName := RegisteredTask.Name;
      if IsWinStickerStartupTaskName(TaskName) then
      begin
        TaskDefinition := RegisteredTask.Definition;
        Actions := TaskDefinition.Actions;

        if Actions.Count < 1 then
          Log('WinSticker uninstall preserved a startup task with no executable action: ' + TaskName)
        else
        begin
          Action := Actions.Item(1);
          ActionPath := Action.Path;
          if SameInstallPath(ExtractFileDir(ActionPath), ExpandConstant('{app}')) and
             (CompareText(ExtractFileName(ActionPath), WinStickerProcessName) = 0) then
          begin
            RootFolder.DeleteTask(TaskName, 0);
            Log('WinSticker uninstall removed startup scheduled task: ' + TaskName);
          end
          else
            Log('WinSticker uninstall preserved a startup task owned by another WinSticker installation: ' + TaskName);
        end;
      end;
    end;
  except
    Log('WinSticker startup scheduled tasks could not be fully inspected.');
  end;
end;

procedure RemoveTaskbarPinnedShortcut;
var
  Path: string;
begin
  Path := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\WinSticker.lnk');
  if ShortcutTargetsCurrentInstall(Path) then
  begin
    if DeleteFile(Path) then
      Log('WinSticker uninstall removed taskbar pinned shortcut.')
    else
      Log('WinSticker uninstall failed to remove taskbar pinned shortcut.');
  end;
end;

procedure RemoveAppCompatFlag;
var
  ExePath: string;
  Value: string;
begin
  ExePath := ExpandConstant('{app}\WinSticker.exe');
  if RegQueryStringValue(HKEY_CURRENT_USER, WinStickerAppCompatLayersKey, ExePath, Value) then
  begin
    if RegDeleteValue(HKEY_CURRENT_USER, WinStickerAppCompatLayersKey, ExePath) then
      Log('WinSticker uninstall removed AppCompat value: ' + ExePath)
    else
      Log('WinSticker uninstall failed to remove AppCompat value: ' + ExePath);
  end;
end;

function DeleteExpectedDirectory(
  Path: string;
  ExpectedPath: string;
  ExpectedLeafName: string): Boolean;
begin
  Result := False;
  if (not SameInstallPath(Path, ExpectedPath)) or
     (CompareText(
        ExtractFileName(RemoveBackslashUnlessRoot(Path)),
        ExpectedLeafName) <> 0) then
  begin
    Log('WinSticker uninstall refused to delete an unexpected directory: ' + Path);
    Exit;
  end;

  Result := True;
  if DirExists(Path) then
  begin
    Result := DelTree(Path, True, True, True);
    if Result then
      Log('WinSticker uninstall removed directory: ' + Path)
    else
      Log('WinSticker uninstall could not completely remove directory: ' + Path);
  end;
end;

procedure AppendFailedCleanupPath(var FailedPaths: string; Path: string);
begin
  if FailedPaths <> '' then
    FailedPaths := FailedPaths + #13#10;
  FailedPaths := FailedPaths + Path;
end;

procedure RemoveWinStickerDataDirectories;
var
  AppDataPath: string;
  RecoveryPath: string;
  TemporaryPath: string;
  FailedPaths: string;
begin
  FailedPaths := '';
  TemporaryPath := ExpandConstant(WinStickerTemporaryRootPath);
  if not DeleteExpectedDirectory(
      TemporaryPath,
      ExpandConstant(WinStickerTemporaryRootPath),
      'WinSticker') then
    AppendFailedCleanupPath(FailedPaths, TemporaryPath);

  if PurgeWinStickerAppData then
  begin
    AppDataPath := ExpandConstant(WinStickerAppDataRootPath);
    RecoveryPath := ExpandConstant(WinStickerRecoveryRootPath);
    if not DeleteExpectedDirectory(
        AppDataPath,
        ExpandConstant(WinStickerAppDataRootPath),
        'WinSticker') then
      AppendFailedCleanupPath(FailedPaths, AppDataPath);
    if not DeleteExpectedDirectory(
        RecoveryPath,
        ExpandConstant(WinStickerRecoveryRootPath),
        'WinSticker-Recovery') then
      AppendFailedCleanupPath(FailedPaths, RecoveryPath);

  end;

  if RegKeyExists(HKEY_CURRENT_USER, WinStickerProductRegistryKey) and
     not RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, WinStickerProductRegistryKey) then
    Log('WinSticker uninstall could not remove the WinSticker product registry key.');

  if FailedPaths <> '' then
    SuppressibleMsgBox(
      FmtMessage(ExpandConstant('{cm:AppDataCleanupFailed}'), [FailedPaths]),
      mbError,
      MB_OK,
      IDOK);
end;

function NotificationRegistrationTargetsCurrentInstall(ActivatorId: string): Boolean;
var
  LocalServerPath: string;
  ExecutablePath: string;
begin
  Result := False;
  if ActivatorId = '' then
    Exit;

  if not RegQueryStringValue(
      HKEY_CURRENT_USER,
      WinStickerClassesClsidRegistryKey + '\' + ActivatorId + '\LocalServer32',
      '',
      LocalServerPath) then
    Exit;

  ExecutablePath := ExtractExecutablePath(LocalServerPath);
  Result :=
    SameInstallPath(ExtractFileDir(ExecutablePath), ExpandConstant('{app}')) and
    (CompareText(ExtractFileName(ExecutablePath), WinStickerProcessName) = 0);
end;

procedure RemoveNotificationRegistration;
var
  AppUserModelKey: string;
  ActivatorId: string;
  IconPath: string;
  PathAppUserModelId: string;
  OwnsRegistration: Boolean;
begin
  AppUserModelKey := WinStickerAppUserModelIdRegistryKey + '\' + WinStickerAppUserModelId;
  ActivatorId := '';
  IconPath := '';
  RegQueryStringValue(HKEY_CURRENT_USER, AppUserModelKey, 'CustomActivator', ActivatorId);
  RegQueryStringValue(HKEY_CURRENT_USER, AppUserModelKey, 'IconUri', IconPath);
  OwnsRegistration :=
    (ActivatorId = '') or
    NotificationRegistrationTargetsCurrentInstall(ActivatorId);
  if IconPath = '' then
    IconPath := ExpandConstant(
      '{localappdata}\Microsoft\WindowsAppSDK\WinSticker.WinSticker.png');

  PathAppUserModelId := ExpandConstant('{app}\' + WinStickerProcessName);
  StringChangeEx(PathAppUserModelId, '\', '.', True);
  RegDeleteKeyIncludingSubkeys(
    HKEY_CURRENT_USER,
    WinStickerAppUserModelIdRegistryKey + '\' + PathAppUserModelId);

  if OwnsRegistration then
  begin
    if ActivatorId <> '' then
      RegDeleteKeyIncludingSubkeys(
        HKEY_CURRENT_USER,
        WinStickerClassesClsidRegistryKey + '\' + ActivatorId);
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, AppUserModelKey);
    RegDeleteKeyIncludingSubkeys(
      HKEY_CURRENT_USER,
      WinStickerNotificationSettingsRegistryKey + '\' + WinStickerAppUserModelId);

    if (IconPath <> '') and
       SameInstallPath(
         ExtractFileDir(IconPath),
         ExpandConstant('{localappdata}\Microsoft\WindowsAppSDK')) then
      DeleteFile(IconPath);

    Log('WinSticker uninstall removed the notification registration owned by this installation.');
  end
  else if ActivatorId <> '' then
    Log('WinSticker uninstall preserved a notification registration owned by another WinSticker executable.');
end;

function InitializeUninstall: Boolean;
begin
  if IsAdminInstallMode then
  begin
    // A machine-wide uninstaller can run under a different administrator
    // account from the person who started it. Never interpret that elevated
    // account's LocalAppData as the data of every WinSticker user.
    PurgeWinStickerAppData := False;
    Log('WinSticker all-users uninstall will preserve every user profile''s application data.');
    // The usual split-token elevation keeps the initiating user's profile, so
    // their settings file is a safe signal that this uninstaller can offer an
    // access shortcut for that same profile. If different administrator
    // credentials were supplied, do not guess another user's storage path.
    if FileExists(ExpandConstant(WinStickerDataSettingsPath)) then
      OfferManagedStorageShortcut
    else
      Log('WinSticker all-users uninstall skipped the managed storage shortcut offer because the current account has no WinSticker settings.');
    Result := True;
  end
  else
  begin
    Result := ConfirmManagedStoragePreserved;
    if Result then
      OfferManagedStorageShortcut;
    if Result then
      Result := ChooseAppDataRemoval;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  SearchService: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopWinStickerProcess;
    #if WinStickerBundledRuntime
    if IsAdminInstallMode then
    begin
      SearchService := ExpandConstant('{app}\WinSticker.SearchService.exe');
      if not FileExists(SearchService) then
        RaiseException('WinSticker search service removal requires WinSticker.SearchService.exe. Reinstall WinSticker and retry.');
      if not Exec(SearchService, 'uninstall --purge-data', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) or
         (ResultCode <> 0) then
        RaiseException('WinSticker search service removal failed. Check the uninstall log and retry.');
    end;
    #endif
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    // Scheduled tasks live outside the per-user registry and can be safely
    // removed when their executable action targets this exact installation.
    RemoveStartupScheduledTasks;

    if IsAdminInstallMode then
    begin
      // The usual split-token elevation keeps HKCU on the initiating user,
      // and RemoveStartupRegistryEntry is owner-checked against {app}, so
      // calling it here removes the initiating user's dead Run entry without
      // touching another installation. Other per-user surfaces (notifications,
      // settings, content) stay preserved as before.
      RemoveStartupRegistryEntry;
      Log('WinSticker all-users uninstall preserved per-user notifications, settings, and content.')
    end
    else
    begin
      RemoveStartupRegistryEntry;
      RemoveTaskbarPinnedShortcut;
      RemoveAppCompatFlag;
      RemoveNotificationRegistration;
      RemoveWinStickerDataDirectories;
      if PurgeWinStickerAppData then
        Log('WinSticker uninstall removed local app data and recovery snapshots.')
      else
        Log('WinSticker uninstall kept local app data and recovery snapshots.');
    end;
  end;
end;
