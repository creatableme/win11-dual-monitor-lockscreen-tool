# 离线安装包原型（Windows 11 x64）

一个 EXE，离线安装：

- 主程序 `DualLockScreen.exe`（当前提交 `a587cfb` 的自包含单文件版）
- Microzello `LockScreenWallpaper`（固定载荷，SHA-256 `daf0a36d…`）
- VoidVolker `Lock Screen 1.0.1.993`（官方 x64 7z 载荷，SHA-256 `41a2519d…`）
- .NET 9 Desktop Runtime `9.0.23` x64（Microsoft 签名，SHA-256 `eefb60bd…`）

安装包输出：

```
dist\DualLockScreen-Setup-0.2.0-win-x64-offline.exe
```

## 安装流程

1. 校验 Windows 11 x64、管理员权限、载荷完整性。
2. 如果 `Microsoft.WindowsDesktop.App 9.x` 不存在，静默安装随包的 .NET 9 Desktop Runtime。
3. **Microzello**
   - 已有 `C:\Program Files\LockScreenWallpaper\LockScreenWallpaper.exe` 且 Authenticode 签名有效：复用，不动配置。
   - 否则复制固定载荷到 `C:\Program Files\LockScreenWallpaper`，生成/复用本机代码签名证书，
     导入 `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`，给 exe 重新签名并验证 `Valid`。
   - 保留已有的 `%APPDATA%\LockScreenWallpaper\settings.json`；缺失时写最小默认配置。
   - 通过 Explorer 以当前登录用户启动托盘程序（不继承安装器的管理员令牌）。
4. **VoidVolker**
   - 已有 `1.0.1.993` 且 `LogonService` 存在：复用，不动配置。
   - 否则停止旧服务/进程，复制固定载荷到 `C:\Program Files\VoidVolker\LockScreen`，
     执行 `LogonService.exe /install` 与 `/start`，设为自动启动。
   - 保留已有的 `%ProgramData%\VoidVolker\LockScreen\settings.json`；缺失时写最小默认配置。
5. 就绪检查：Microzello 进程/签名/配置、LogonService 运行、VoidVolker 版本/配置、主程序文件。
6. 写报告：
   - `C:\ProgramData\DualLockScreen\install-report.txt`
   - `C:\ProgramData\DualLockScreen\install-report.json`
   - `C:\ProgramData\DualLockScreen\install.log`

安装器不会删除或覆盖已有的两个组件配置；卸载只删主程序目录，不删共享组件和配置。

## 构建

需要本机已安装 Inno Setup 6、.NET 10 SDK，并先在 `work\` 下准备好载荷：

```
work\vendor\microzello-payload\        # LockScreenWallpaper.exe/.dll/.runtimeconfig.json
work\vendor\voidvolker\1.0.1.993\      # 官方 7z 解包内容
work\vendor\runtime\windowsdesktop-runtime-9.0.23-win-x64.exe
```

然后：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-offline-installer.ps1
```

脚本会重新发布主程序、校验三个载荷的 SHA/版本、编译 `installer\DualLockScreen.iss`，并在 `dist\` 生成
安装包与 `.sha256.txt`。

## 干净机验收步骤

1. 一台从未装过 Microzello / VoidVolker 的 Windows 11 x64 电脑，断网。
2. 只运行 `DualLockScreen-Setup-0.2.0-win-x64-offline.exe`，按向导完成安装。
3. 安装结束会启动主程序；选一张与示例不同的图，点一次「应用到双屏」。
4. 确认界面显示「主屏锁屏图已同步」，右侧组件状态为「运行中」「服务运行中」。
5. 按 Win+L：
   - 主屏显示所选图片；
   - 副屏时钟画面铺满；
   - 按空格呼出密码框后，副屏仍铺满。
6. 把 `C:\ProgramData\DualLockScreen\install-report.txt` 和结果一起留档。

## 安全说明

- 为了让 Microzello 的 `uiAccess="true"` 生效，安装器会创建一张**本机自签名代码签名证书**，
  并把公钥导入 `LocalMachine\Root` 和 `LocalMachine\TrustedPublisher`。私钥不可导出。
  这是 Microzello 官方安装方式的必要步骤；卸载主程序不会删除这张证书，因为共享组件仍在使用它。
- .NET 9 Desktop Runtime 是机器级安装，安装器只在缺失时运行。
- `--config-root` 的临时副屏验证模式仍然不会修改真实主屏锁屏图；与本安装包无关。
