#define AppFile AddBackslash(SourcePath) + "..\driv.exe"
#define Major
#define Minor
#define Patch
#define Revision
#define FileVersion GetVersionComponents(AppFile, Major, Minor, Patch, Revision)
#if FileVersion == ""
  #error Build driv.exe before compiling the installer.
#endif
#if Revision == 0
  #define ReleaseVersion Str(Major) + "." + Str(Minor) + "." + Str(Patch)
#else
  #define ReleaseVersion FileVersion
#endif

[Setup]
AppId=driv
AppName=driv
AppVersion={#ReleaseVersion}
AppVerName=driv {#ReleaseVersion}
AppPublisher=driv
VersionInfoVersion={#FileVersion}
VersionInfoProductName=driv
VersionInfoDescription=Установка driv
MinVersion=10.0
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\driv
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
ShowLanguageDialog=no
UninstallDisplayName=driv
UninstallDisplayIcon={app}\driv.exe
CloseApplications=no
RestartApplications=no
SetupIconFile=..\src\driv.ico
WizardStyle=modern dynamic windows11 hidebevels
#ifdef AppIconPng
  WizardImageFile={#AppIconPng}
  WizardSmallImageFile={#AppIconPng}
#endif
Compression=lzma2
SolidCompression=yes
OutputDir=..
OutputBaseFilename=driv-{#ReleaseVersion}-Setup

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
WizardSelectTasks=driv {#ReleaseVersion}
SelectTasksDesc=Проверка и восстановление драйверов Windows
SelectTasksLabel2=Приложение будет доступно только вам. Открыть его можно из меню «Пуск».%n%nДрайверы и резервные копии при установке приложения не изменятся.%n%nПеред обновлением закройте driv.
FinishedHeadingLabel=Приложение driv установлено
FinishedLabel=Откройте приложение, чтобы проверить устройства и найти обновления драйверов.
FinishedLabelNoIcons=Откройте приложение, чтобы проверить устройства и найти обновления драйверов.
ClickFinish=
UninstallAppTitle=Удаление
UninstallAppFullTitle=Удаление — %1

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на &рабочем столе"; Flags: unchecked

[Files]
Source: "{#AppFile}"; DestDir: "{app}"; Flags: replacesameversion

[Icons]
Name: "{userprograms}\driv"; Filename: "{app}\driv.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\driv"; Filename: "{app}\driv.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\driv.exe"; Description: "Открыть driv"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
function InitializeSetup: Boolean;
begin
  Result := IsDotNetInstalled(net48, 0);
  if not Result then
    SuppressibleMsgBox('Для driv нужен Microsoft .NET Framework 4.8 или 4.8.1. Установите его с сайта Microsoft и повторите попытку.', mbError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Installed: Int64;
begin
  Result := '';
  if GetPackedVersion(ExpandConstant('{app}\driv.exe'), Installed) then
    if ComparePackedVersion(Installed, PackVersionComponents({#Major}, {#Minor}, {#Patch}, {#Revision})) > 0 then
      Result := 'У вас уже установлена более новая версия driv.';
end;

#ifdef AppIconPng
procedure InitializeWizard;
var
  Side: Integer;
begin
  { Keep the app icon square on the completion page at every display scale. }
  with WizardForm.WizardBitmapImage2 do begin
    Anchors := [akLeft, akTop];
    Side := Width * 3 div 5;
    SetBounds((Width - Side) div 2, (Height - Side) div 3, Side, Side);
  end;
  with WizardForm.WizardSmallBitmapImage do begin
    Side := Width * 3 div 4;
    SetBounds(Left, Top + (Height - Side) div 2, Side, Side);
  end;
end;
#endif

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then
    WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  SettingsKey = 'Software\driv';
  WatchArgument = ' --watch';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, Expected: String;
  Removed: Boolean;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  if not RegQueryStringValue(HKCU, RunKey, 'drivWatch', Command) then Exit;
  Expected := '"' + ExpandConstant('{app}\driv.exe') + '"' + WatchArgument;
  { A portable copy can own this entry. Do not change its interval or command. }
  if CompareText(Command, Expected) <> 0 then Exit;
  if Copy(Command, Length(Command) - Length(WatchArgument) + 1, Length(WatchArgument)) <> WatchArgument then Exit;
  Removed := RegDeleteValue(HKCU, RunKey, 'drivWatch');
  if Removed and RegValueExists(HKCU, SettingsKey, 'WatchHours') then
    Removed := RegDeleteValue(HKCU, SettingsKey, 'WatchHours');
  if not Removed then begin
    Log('Could not clear the driv watch registration.');
    SuppressibleMsgBox('Не удалось полностью убрать настройки фоновой проверки driv. Проверьте раздел «Автозагрузка» в параметрах Windows.', mbError, MB_OK, IDOK);
  end;
end;
