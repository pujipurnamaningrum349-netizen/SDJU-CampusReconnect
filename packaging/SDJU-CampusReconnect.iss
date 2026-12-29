#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MyAppNumericVersion
  #define MyAppNumericVersion "1.0.0.0"
#endif
#ifndef StageDir
  #define StageDir "..\dist\stage"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
#ifdef SandboxId
AppId={#SandboxId}
UninstallDisplayName=SDJU CampusReconnect Setup Test {#SandboxId}
#else
AppId={{6D8F3A21-9C4E-4B7A-A152-7E3B9D4C2086}
UninstallDisplayName=上海电机学院校园网自动重连
#endif
AppName=上海电机学院校园网自动重连 (SDJU-CampusReconnect)
AppVerName=上海电机学院校园网自动重连 {#MyAppVersion}
AppVersion={#MyAppVersion}
AppPublisher=Sunrise
AppPublisherURL=https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect
AppSupportURL=https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/issues
AppUpdatesURL=https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/releases
DefaultDirName={localappdata}\Programs\SDJU-CampusReconnect
DefaultGroupName=上海电机学院校园网自动重连
UsePreviousAppDir=yes
AllowNoIcons=yes
DisableStartupPrompt=yes
LicenseFile=..\LICENSE
InfoBeforeFile=installer-notes.txt
OutputDir={#OutputDir}
OutputBaseFilename=SDJU-CampusReconnect-Setup-{#MyAppVersion}
SetupIconFile=..\assets\campus-reconnect.ico
UninstallDisplayIcon={app}\校园网自动重连.exe
VersionInfoVersion={#MyAppNumericVersion}
VersionInfoProductName=SDJU-CampusReconnect
VersionInfoDescription=上海电机学院专用校园网自动重连安装程序
Compression=lzma2/normal
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
ShowLanguageDialog=no
WizardStyle=modern
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
CloseApplications=yes
CloseApplicationsFilter=校园网自动重连.exe
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
chinesesimplified.DesktopIconTask=创建桌面快捷方式
english.DesktopIconTask=Create a desktop shortcut
chinesesimplified.ScopeNotice=本程序专为上海电机学院（SDJU）校园有线网设计（网关 172.29.255.254，认证地址 10.100.10.130）。
english.ScopeNotice=Designed exclusively for Shanghai Dianji University (SDJU) campus Ethernet (gateway 172.29.255.254, portal 10.100.10.130).
chinesesimplified.PreserveDataNote=覆盖升级将自动保留 %LocalAppData%\CampusReconnect 中的加密账号与联网日志。
english.PreserveDataNote=Upgrading automatically preserves your encrypted settings and logs in %LocalAppData%\CampusReconnect.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIconTask}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\上海电机学院校园网自动重连"; Filename: "{app}\校园网自动重连.exe"; IconFilename: "{app}\campus-reconnect.ico"
Name: "{group}\使用说明"; Filename: "{app}\使用说明.md"
Name: "{group}\卸载 校园网自动重连"; Filename: "{uninstallexe}"
Name: "{autodesktop}\校园网自动重连"; Filename: "{app}\校园网自动重连.exe"; IconFilename: "{app}\campus-reconnect.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\校园网自动重连.exe"; Description: "{cm:LaunchProgram,上海电机学院校园网自动重连}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\校园网自动重连.exe"; Parameters: "--background"; Flags: nowait skipifnotsilent; Check: ShouldLaunch

[Code]
function ShouldLaunch: Boolean;
var I: Integer;
begin
  Result := True;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/NOLAUNCH') = 0 then Result := False;
end;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel2.Caption :=
    WizardForm.WelcomeLabel2.Caption + #13#10#13#10 +
    CustomMessage('ScopeNotice') + #13#10 +
    CustomMessage('PreserveDataNote');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunValue: String;
  AppExe: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    AppExe := ExpandConstant('"{app}\校园网自动重连.exe" --background');
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CampusReconnect.Drcom', RunValue) then
    begin
      if CompareText(Trim(RunValue), AppExe) = 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CampusReconnect.Drcom');
    end;
  end;
end;