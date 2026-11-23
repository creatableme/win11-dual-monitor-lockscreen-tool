# 干净机断网首次安装验收清单

适用对象：干净的 Windows 11 x64 物理机或 VM，未装过本工具、Microzello、VoidVolker。
本轮只准备清单，不在本机执行。

## 交付物

- 安装包：`DualLockScreen-Setup-0.3.5-win-x64-offline.exe`
- SHA-256：`621d7f11ec0548cc21dfc1538060cf3738dfcd501f09f7ea717e192e30bbbe58`
- 只运行这一个安装包，不需要联网，不需要单独装 .NET。

## 先说明签名状态

| 对象 | 当前状态 | 说明 |
|---|---|---|
| 安装器 EXE | `NotSigned` | 没有 Authenticode 签名；首次运行会出现“未知发布者”/SmartScreen |
| 包内托盘载荷 | 安装前 `NotSigned` | 安装器复制后用本机生成的证书签名 |
| 安装后的托盘 | `Valid` | 签名者 `CN=LockScreenWallpaper Local Dev`，本机信任，不是公共 CA |

安装器会生成/复用本机代码签名证书，导入 `LocalMachine\Root` 与
`LocalMachine\TrustedPublisher`，再给托盘签名。干净机上托盘应为 `Valid`，
但安装器本身仍是 `NotSigned`，两者不是一回事。

## 验收步骤

### 1. 准备

1. 使用干净 Win11 x64（建议 VM 快照），管理员账户可登录。
2. 断开网络（拔网线/关闭 VM 网卡）。
3. 只把安装包复制到本机；先核对哈希：

```powershell
Get-FileHash .\DualLockScreen-Setup-0.3.5-win-x64-offline.exe -Algorithm SHA256
# 期望 621D7F11EC0548CC21DFC1538060CF3738DFCD501F09F7EA717E192E30BBBE58
```

### 2. 安装

1. 双击安装包；出现“未知发布者”/SmartScreen 时，确认文件名与哈希后选择继续。
2. 完成安装，记录是否出现额外的 .NET 运行时安装提示（包内已带 10.0.15）。
3. 打开 `C:\ProgramData\DualLockScreen\install-report.txt`，核对：
   - `Payload: 33/33 files verified`
   - `Microzello: reused=False version=1.0.1.999 ... signature=Valid running=True`
   - `VoidVolker` 的 `service=Running`
   - `Errors: (none)`

```powershell
Get-Content C:\ProgramData\DualLockScreen\install-report.txt
(Get-Item 'C:\Program Files\LockScreenWallpaper\LockScreenWallpaper.exe').VersionInfo.FileVersion
Get-AuthenticodeSignature 'C:\Program Files\LockScreenWallpaper\LockScreenWallpaper.exe' |
  Select-Object Status, @{n='Subject';e={$_.SignerCertificate.Subject}}
Test-Path "$env:APPDATA\LockScreenWallpaper\test-faults.txt"   # 期望 False
```

### 3. 首次应用一张新图

1. 从托盘左键打开主界面，确认显示“当前配置（只读）”。
2. 选择一张**新的**图片（不要用包内示例图），应用。
3. 主屏应自动切换；副屏时钟和密码框应分别使用原图/裁切副本。
4. 按 Win+L，肉眼确认：
   - 时钟阶段：副屏铺满；
   - 按空格后密码框阶段：副屏仍铺满；
   - 解锁后桌面无残留覆盖。

### 4. 重启后不手动启动

1. 重启，正常登录；**不要**手动打开托盘或任何组件。
2. 等待 30 秒，检查：
   - `LockScreenWallpaper.exe` 是否自动运行，版本 `1.0.1.999`；
   - `LogonService` 是否为 `Running`；
   - `%APPDATA%\LockScreenWallpaper\events.log` 是否有 `tray started` 和
     `watchdog: initial state=UNLOCKED`；
   - 托盘左键能否打开主界面，显示的是刚才应用的图片；
   - 再按 Win+L，两个阶段是否仍铺满；解锁后枚举可见大窗口是否为 0。

```powershell
Get-Process LockScreenWallpaper | Select-Object Id,StartTime
Get-CimInstance Win32_Service -Filter "Name='LogonService'" | Select-Object State,StartMode
Get-Content "$env:APPDATA\LockScreenWallpaper\events.log" -Tail 20
```

### 5. 只读与配置核对

打开主界面前后各取一次哈希与修改时间，确认打开界面不写配置：

```powershell
$p1="$env:APPDATA\LockScreenWallpaper\settings.json"
$p2="C:\ProgramData\VoidVolker\LockScreen\settings.json"
Get-FileHash $p1 -Algorithm SHA256; (Get-Item $p1).LastWriteTime
Get-FileHash $p2 -Algorithm SHA256; (Get-Item $p2).LastWriteTime
```

## 记录模板

| 项 | 结果 | 证据 |
|---|---|---|
| 安装包哈希 | 通过 / 不通过 | `Get-FileHash` 输出 |
| 安装器签名提示 | 未知发布者（预期） | 截图 |
| 33/33 载荷校验 | | `install-report.txt` |
| 托盘版本/签名 | 1.0.1.999 / Valid | `Get-AuthenticodeSignature` |
| 首次应用新图 | | 主屏 + 副屏两阶段截图 |
| 重启后托盘自启动 | | 进程与启动时间 |
| 重启后 LogonService | Running | 服务状态 |
| 托盘打开主界面 | | 界面截图 |
| Win+L 两阶段 | | 肉眼确认 |
| 解锁后残留覆盖 | 0 | 窗口枚举 |
| 打开界面前后配置哈希 | 未变 | 哈希/修改时间 |

## 已知预期现象

- 安装器未签名，SmartScreen/UAC 会提示未知发布者；这是当前交付方式，不是安装失败。
- 安装器会向本机 `Root`/`TrustedPublisher` 导入一张本地开发证书，用于托盘 uiAccess；
  这是本机信任，不是公共 CA。验收机上应记录指纹，卸载时按 `install-state.json` 清理。
- 若机器没有 .NET 10 Desktop Runtime，安装器会静默安装包内 10.0.15，耗时会更长。
- 干净机首次安装是本轮**未执行**项；结果需在朋友机器/VM 上回填。
