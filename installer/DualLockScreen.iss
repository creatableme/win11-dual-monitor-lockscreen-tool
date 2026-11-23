#define MyAppName "双屏锁屏壁纸"
#define MyAppVersion "0.3.4"
#define MyAppPublisher "DualLockScreen"
#define MyAppExeName "DualLockScreen.exe"
#define PayloadRoot "..\work\offline-installer\payload"

[Setup]
AppId={{D5E2A7B4-6C1F-4A8E-9B3D-2F7C1A5E9D42}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion} 离线安装包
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
InfoBeforeFile=THIRD-PARTY-NOTICES.txt

[Languages]
Name: "zhcn"; MessagesFile: "languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
; 全部载荷先落到 {tmp}\payload，由安装脚本逐项核对 checksums.sha256 后再使用。
Source: "{#PayloadRoot}\*"; DestDir: "{tmp}\payload"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\app\DualLockScreen.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\quickstart-zh.txt"; DestDir: "{app}"; DestName: "快速上手.txt"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#PayloadRoot}\licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "{#PayloadRoot}\notices\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\checksums.sha256"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadRoot}\scripts\uninstall-components.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: CanLaunchApp

[UninstallRun]
; 只按 install-state.json 记录清理本次产品创建的证书、服务与文件；用户配置保留。
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-components.ps1"" -StatePath ""{commonappdata}\DualLockScreen\install-state.json"" -LogPath ""{commonappdata}\DualLockScreen\uninstall.log"""; Flags: runhidden waituntilterminated; RunOnceId: "CleanupRecordedComponents"

[Code]
var
  InstallFailed: Boolean;
  FinishSummary: string;
  CertNoticePage: TOutputMsgWizardPage;

procedure InitializeWizard;
begin
  CertNoticePage := CreateOutputMsgPage(wpSelectDir,
    '安装前的系统更改',
    '本安装包会修改以下系统级设置，请先确认：',
    '· 向“受信任的根证书颁发机构”和“受信任的发布者”添加一张本机代码签名证书。' + #13#10 +
    '  该证书用于 Microzello 的 uiAccess（锁屏界面置顶绘制），私钥不可导出。' + #13#10 +
    '· 注册或更新 Windows 服务 LogonService（VoidVolker 的登录界面组件）。' + #13#10 +
    '· 安装 .NET 10 Desktop Runtime（本机尚未安装时；.NET 9 已于 2026-11-10 停止支持）。' + #13#10 +
    '· 为当前登录用户创建 Microzello 配置与开机启动项，并以该用户身份启动托盘程序。' + #13#10 + #13#10 +
    '安装程序会把本次新增的证书指纹、服务名、文件清单和用户启动项写入：' + #13#10 +
    'C:\ProgramData\DualLockScreen\install-state.json' + #13#10 +
    '安装失败回滚或卸载时只按该记录清理；两个组件的 settings.json 会保留。');
end;

procedure RunComponentInstall;
var
  ResultCode: Integer;
  Cmd, LogPath: string;
begin
  LogPath := ExpandConstant('{commonappdata}\DualLockScreen\install.log');
  Cmd := '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\payload\scripts\install-components.ps1') + '"'
    + ' -PayloadRoot "' + ExpandConstant('{tmp}\payload') + '"'
    + ' -AppDir "' + ExpandConstant('{app}') + '"'
    + ' -LogPath "' + LogPath + '"';

  WizardForm.StatusLabel.Caption := '正在校验载荷、迁移运行时并安装副屏组件，请稍候…';
  if (not Exec('powershell.exe', Cmd, '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
  begin
    InstallFailed := True;
    FinishSummary := '安装已结束，但组件校验或就绪检查失败。';
    MsgBox('组件校验、安装或就绪检查失败。' + #13#10 + #13#10 +
      '请查看日志：' + LogPath + #13#10 +
      '报告：' + ExpandConstant('{commonappdata}\DualLockScreen\install-report.txt') + #13#10 + #13#10 +
      '安装程序已尝试回滚本次新增的证书、服务与组件文件；' + #13#10 +
      '请先不要用于锁屏测试。', mbError, MB_OK);
  end
  else
  begin
    FinishSummary := '安装完成：主程序、两个副屏组件与 .NET 10 运行时已就绪。';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RunComponentInstall;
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
