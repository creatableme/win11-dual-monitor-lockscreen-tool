#define MyAppName "双屏锁屏壁纸"
#define MyAppVersion "0.2.0"
#define MyAppPublisher "DualLockScreen"
#define MyAppExeName "DualLockScreen.exe"
#define PayloadRoot "..\work\offline-installer\payload"

[Setup]
AppId={{D5E2A7B4-6C1F-4A8E-9B3D-2F7C1A5E9D42}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} 离线安装原型
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\DualLockScreen
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\dist
OutputBaseFilename=DualLockScreen-Setup-{#MyAppVersion}-win-x64-offline
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
SetupLogging=yes
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=no

[Languages]
Name: "zhcn"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "{#PayloadRoot}\app\DualLockScreen.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\quickstart-zh.txt"; DestDir: "{app}"; DestName: "快速上手.txt"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#PayloadRoot}\microzello\*"; DestDir: "{tmp}\microzello"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\voidvolker\*"; DestDir: "{tmp}\voidvolker"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\runtime\windowsdesktop-runtime-9.0.23-win-x64.exe"; DestDir: "{tmp}\runtime"; Flags: ignoreversion
Source: "{#PayloadRoot}\scripts\install-components.ps1"; DestDir: "{tmp}\scripts"; Flags: ignoreversion; AfterInstall: RunComponentInstall

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: CanLaunchApp

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Code]
var
  InstallFailed: Boolean;
  FinishSummary: string;

procedure RunComponentInstall;
var
  ResultCode: Integer;
  Cmd, LogPath: string;
begin
  LogPath := ExpandConstant('{commonappdata}\DualLockScreen\install.log');
  Cmd := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\scripts\install-components.ps1') + '"'
    + ' -PayloadRoot "' + ExpandConstant('{tmp}') + '"'
    + ' -AppDir "' + ExpandConstant('{app}') + '"'
    + ' -LogPath "' + LogPath + '"';

  WizardForm.StatusLabel.Caption := '正在安装并检查副屏组件，请稍候…';
  if (not Exec('powershell.exe', Cmd, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
  begin
    InstallFailed := True;
    FinishSummary := '安装已结束，但组件就绪检查失败。';
    MsgBox('组件安装或就绪检查失败。' + #13#10 + #13#10 +
      '请查看日志：' + LogPath + #13#10 +
      '报告：' + ExpandConstant('{commonappdata}\DualLockScreen\install-report.txt') + #13#10 + #13#10 +
      '主程序已复制，但请先不要用于锁屏测试。', mbError, MB_OK);
  end
  else
  begin
    FinishSummary := '安装完成：主程序、Microzello、VoidVolker 与 .NET 9 运行时已就绪。';
  end;
end;

function CanLaunchApp(): Boolean;
begin
  Result := not InstallFailed;
end;

function InitializeSetup(): Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  if Version.Major < 10 then
  begin
    MsgBox('需要 Windows 11 x64。', mbError, MB_OK);
    Result := False;
    Exit;
  end;

  if not IsWin64 then
  begin
    MsgBox('需要 64 位 Windows。', mbError, MB_OK);
    Result := False;
    Exit;
  end;

  Result := True;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpFinished then
  begin
    if InstallFailed then
    begin
      WizardForm.FinishedLabel.Caption := FinishSummary + #13#10 +
        '请查看：' + ExpandConstant('{commonappdata}\DualLockScreen\install-report.txt');
    end
    else
    begin
      WizardForm.FinishedLabel.Caption := FinishSummary + #13#10 +
        '安装报告：' + ExpandConstant('{commonappdata}\DualLockScreen\install-report.txt') + #13#10 +
        '点击“完成”后可直接选择壁纸并点“应用到双屏”。';
    end;
  end;
end;
