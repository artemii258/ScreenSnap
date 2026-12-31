#define MyAppName "ScreenSnap"
#ifdef AppVersion
  #define MyAppVersion AppVersion
#endif
#ifndef MyAppVersion
  #define MyAppVersion "1.1.1"
#endif
#define MyAppPublisher "ScreenSnap"
#define MyAppExeName "ScreenSnap.exe"
#define DotNetDownloadUrl "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe"
#define DotNetManualPage "https://dotnet.microsoft.com/download/dotnet/10.0"

[Setup]
AppId={{8F3D9A1E-4C2B-4E7A-9B51-2D6F0E8A7C34}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
AllowNoIcons=yes
OutputDir=output
OutputBaseFilename=ScreenSnap-Setup
SetupIconFile=..\src\ScreenSnap\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
CloseApplications=yes
AppMutex=Local\ScreenSnap_SingleInstance_Mutex_v1
DisableProgramGroupPage=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startmenu"; Description: "Создать ярлык в меню «Пуск»"; GroupDescription: "Ярлыки:"
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Ярлыки:"; Flags: unchecked
Name: "startup"; Description: "Запускать ScreenSnap вместе с Windows"; GroupDescription: "Дополнительно:"

[Files]
Source: "..\publish\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\publish\ScreenSnap.pdb"; DestDir: "{app}"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startmenu
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: """{app}\{#MyAppExeName}"""; Flags: uninsdeletevalue; Tasks: startup; Check: ShouldRegisterStartupRegistry

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName} сейчас"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchNormal
Filename: "{app}\{#MyAppExeName}"; Parameters: "--minimized"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchMinimized

[Code]
function ShouldRegisterStartupRegistry(): Boolean;
begin
  Result := not WizardSilent();
end;

function ShouldRelaunchNormal(): Boolean;
begin
  Result := (ExpandConstant('{param:RELAUNCH|0}') <> '0') and (ExpandConstant('{param:MINIMIZED|0}') <> '1');
end;

function ShouldRelaunchMinimized(): Boolean;
begin
  Result := (ExpandConstant('{param:RELAUNCH|0}') <> '0') and (ExpandConstant('{param:MINIMIZED|0}') = '1');
end;
function HasDotNet10InDirectory(const BaseDir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(BaseDir) then
    Exit;

  if FindFirst(AddBackslash(BaseDir) + '10.*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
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

function HasDotNet10InRegistry(): Boolean;
var
  ValueNames: TArrayOfString;
  I: Integer;
  SubKey: String;
begin
  Result := False;
  SubKey := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  if RegGetValueNames(HKLM64, SubKey, ValueNames) then
  begin
    for I := 0 to GetArrayLength(ValueNames) - 1 do
    begin
      if Pos('10.', ValueNames[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsDotNet10DesktopInstalled(): Boolean;
var
  SharedDir: String;
begin
  SharedDir := ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App');
  Result := HasDotNet10InDirectory(SharedDir) or HasDotNet10InRegistry();
end;

function TryInstallViaWinget(): Boolean;
var
  WingetPath: String;
  ResultCode: Integer;
begin
  Result := False;
  WingetPath := ExpandConstant('{localappdata}\Microsoft\WindowsApps\winget.exe');
  if not FileExists(WingetPath) then
    WingetPath := 'winget.exe';

  if Exec(
    WingetPath,
    'install --id Microsoft.DotNet.DesktopRuntime.10 --architecture x64 -e --accept-source-agreements --accept-package-agreements',
    '',
    SW_SHOW,
    ewWaitUntilTerminated,
    ResultCode) then
  begin
    Result := IsDotNet10DesktopInstalled();
  end;
end;

function TryInstallViaOfficialInstaller(var NeedsRestart: Boolean): Boolean;
var
  InstallerPath: String;
  ResultCode: Integer;
begin
  Result := False;
  InstallerPath := ExpandConstant('{tmp}\windowsdesktop-runtime-10-win-x64.exe');

  try
    DownloadTemporaryFile('{#DotNetDownloadUrl}', ExtractFileName(InstallerPath), '', nil);
  except
    Exit;
  end;

  if not FileExists(InstallerPath) then
    Exit;

  if Exec(InstallerPath, '/install /passive /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
  begin
    if ResultCode = 3010 then
      NeedsRestart := True;
    Result := (ResultCode = 0) or (ResultCode = 3010) or IsDotNet10DesktopInstalled();
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Answer: Integer;
  ContinueAnyway: Integer;
begin
  Result := '';

  if IsDotNet10DesktopInstalled() then
    Exit;

  Answer := MsgBox(
    'Для работы ScreenSnap требуется компонент Microsoft .NET 10 Desktop Runtime (x64), но он не найден на этом компьютере.' + #13#10 + #13#10 +
    'Установить его автоматически сейчас (через winget или официальный установщик Microsoft)?',
    mbConfirmation,
    MB_YESNO);

  if Answer = IDYES then
  begin
    WizardForm.StatusLabel.Caption := 'Установка Microsoft .NET 10 Desktop Runtime (x64)…';

    if TryInstallViaWinget() then
      Exit;

    if TryInstallViaOfficialInstaller(NeedsRestart) then
      Exit;

    ContinueAnyway := MsgBox(
      'Не удалось автоматически установить Microsoft .NET 10 Desktop Runtime (x64).' + #13#10 + #13#10 +
      'Пожалуйста, установите его вручную со страницы:' + #13#10 +
      '{#DotNetManualPage}' + #13#10 + #13#10 +
      'Продолжить установку ScreenSnap без него?',
      mbError,
      MB_YESNO);

    if ContinueAnyway <> IDYES then
      Result := 'Установка отменена: отсутствует Microsoft .NET 10 Desktop Runtime (x64).';
  end
  else
  begin
    ContinueAnyway := MsgBox(
      'Без Microsoft .NET 10 Desktop Runtime (x64) программа ScreenSnap не запустится.' + #13#10 + #13#10 +
      'Продолжить установку файлов?',
      mbInformation,
      MB_YESNO);

    if ContinueAnyway <> IDYES then
      Result := 'Установка отменена пользователем.';
  end;
end;
