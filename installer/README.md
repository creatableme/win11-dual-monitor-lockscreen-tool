# Windows 11 x64 离线安装包

一个 EXE，断网可装。当前版本不再携带 .NET 9（已于 2026-11-10 结束支持），
两个副屏组件都改为用 .NET 10 LTS 从固定源码构建。

## 包内固定内容

| 内容 | 来源 / 版本 | 说明 |
|---|---|---|
| 主程序 | 当前仓库提交，自包含单文件 | 不依赖机器上的 .NET |
| Microzello | 上游提交 `f00973029b9195766e02167783a4f2e4f6422ef0` + `installer\patches\microzello-tray.patch` | 仅把目标框架改为 `net10.0-windows`，并加入托盘集成；FileVersion `1.0.1.999` |
| VoidVolker | 标签 `1.0.1.993`（提交 `12e69edb…`） | `LockScreen` / `Wallpaper` / `Lib` 用 .NET 10 重建；`LogonService` 取自官方 7z（上游未公开其源码） |
| .NET 10 Desktop Runtime | `10.0.15` x64 | Microsoft 签名；仅在本机缺少 `Microsoft.WindowsDesktop.App 10.x` 时安装 |

构建前会先校验官方 `LockScreen.x64.7z` 的 SHA-256
（`41a2519d0c8b365595d13480eeb154de01af13c89686b69bbdf781addc58ae3b`），
不匹配则拒绝解包。所有随包文件写入 `checksums.sha256`，安装器在动系统之前逐项校验，
数量或哈希不符即中止。

许可证：`licenses\Microzello-LICENSE.txt`、`licenses\VoidVolker-LICENSE.txt`、
`THIRD-PARTY-NOTICES.txt`。安装向导的“信息”页会先展示第三方声明。

## 签名状态

- **安装器 EXE 本身未做 Authenticode 签名**：`Get-AuthenticodeSignature` 为 `NotSigned`。
  干净机首次运行会出现“未知发布者”/SmartScreen；先核对 SHA-256 再继续。
- **包内托盘载荷在安装前也是 `NotSigned`**。安装器复制后用本机生成的
  `CN=LockScreenWallpaper Local Dev` 证书签名，并把证书导入
  `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`；安装后托盘应为 `Valid`。
  这是本机信任，不是公共 CA 签名。两者不要混为一谈。
- **故障注入不编入正式包**。正式构建不传 `-p:EnableFaultInjection=true`，
  `FaultInjection` 使用空实现，二进制中不存在 `test-faults.txt` / `LSW_TEST_*` /
  `delay-queued` 等入口。测试构建需单独发布，不进入安装包。
- **主程序的测试注入同样不编入正式产物**。正式构建（默认）不定义 `TEST_INJECTION`：
  `--test-*` / `--primary-set-*` 参数在解析前按前缀拒绝并返回退出码 2，
  模拟提权替身 `Core/TestElevationRunners.cs` 不参与编译。测试构建需加
  `-p:EnableTestInjection=true`，不进入安装包；`--config-root` + `--apply-check`
  的 16 项自检在正式构建中保留。

## 安装流程

1. 校验 Windows 11 x64、管理员权限、`checksums.sha256`（33 个文件）。
2. 缺少 `Microsoft.WindowsDesktop.App 10.x` 时静默安装随包的 .NET 10 Desktop Runtime。
3. **Microzello**
   - 已有签名有效、`runtimeconfig` 为 `net10.0` 且 FileVersion ≥ `1.0.1.999` 的安装：
     复用，不重签、不动配置。
   - 版本低于 `1.0.1.999`（例如旧包只有托盘预览），或签名/runtimeconfig 不满足：
     结束旧进程、备份目录、复制新载荷；生成/复用本机代码签名证书，
     导入 `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`，重新签名并验证 `Valid`。
4. **VoidVolker**
   - 已有 `LogonService` 时，先核对 `PathName` 必须指向
     `C:\Program Files\VoidVolker\LockScreen\LogonService\LogonService.exe`；
     指向别处则中止，绝不改动别人的服务。
   - 载荷哈希全部匹配且服务运行中：复用。
   - 否则停止服务、按完整路径结束 `LockScreen.exe` / `Wallpaper.exe`，备份后替换，
     必要时 `LogonService.exe /install`，设为自动并启动。
5. **当前登录用户**
   - 安装器是提权的，HKCU/%APPDATA% 可能不是桌面上那个人；因此用 Explorer 以交互用户启动
     `DualLockScreen.exe --user-setup`。
   - 该助手创建/保留 `%APPDATA%\LockScreenWallpaper\settings.json`，写
     `HKCU\...\Run\LockScreenWallpaper`，拉起托盘进程，并把用户名、SID、配置路径、
     启动项、进程 PID/路径写入 `user-state.json`。
   - 提权端核对 SID、启动项目标、进程路径与属主，全部一致才算通过。
6. 就绪检查并写报告。

## 启动只读恢复（界面）

主界面启动时只读读取当前配置，不写系统设置、不生成裁切图、不弹 UAC、不重启组件：

- 主屏：`Windows.System.UserProfile.LockScreen.OriginalImageFile`；
- 副屏时钟：Microzello 的 `PerMonitorImages[当前显示器]`，没有条目时回落 `DefaultImagePath`；
- 密码框：VoidVolker 按 `wallpaperMode` 取 `one` 的 `wallpaper` 或 `multiple` 的 `screens` 对应条目。

能读到的图片标为「当前配置」；手动选图、拖图或 `--image` 标为「待应用」，不点应用不写入。
副屏两阶段会分别预览；文件缺失、读取失败、两阶段不是同一张原图都会如实提示。
`--config-root` 临时模式不读取真实主屏，只读临时目录里的两份配置。

## 应用后的界面状态

- 副屏与主屏全部成功：清除「待应用」、释放待应用图片，并只读刷新当前配置；不关窗、不重开。
- 副屏成功、主屏失败或待确认：结果拆成「副屏：已应用」和「主屏：设置失败/待确认（可重试）」两行，
  保留本次图片与「重试主屏」按钮；重试只写主屏，不重写副屏。
- 副屏失败：按回滚结果显示「未应用（已回滚）」或「未完成，需人工检查」，主屏标为未尝试。
- 应用/重试期间禁用「换图」并关闭拖图入口；`LoadImage` 还有一层兜底拒绝。
  完成收尾时先断开三个预览控件对图片的引用，再释放图片，避免读回期间重绘碰到已释放对象。
- 临时配置模式（`--config-root`）默认跳过主屏；`--primary-set-test` 仅供界面状态机验证，
  不调用真实锁屏接口，不带 `--config-root` 时忽略。

## 托盘集成（本次修复）

Microzello 的托盘不再承担壁纸设置或预览：

- **左键单击 / 双击**：打开 `DualLockScreen.exe`。500ms 防抖合并双击；主界面自身用命名互斥体 +
  广播消息做单实例，已打开时只恢复并激活，不会出现第二个窗口。
- **右键菜单**：只有“打开主界面”和“退出后台”。退出前提示
  “退出后台后，锁屏时钟阶段的副屏画面将停止显示”，默认按钮为“否”。
- 已移除“Preview overlay (5s)”入口。原实现的 5 秒计时器依赖 UI 线程消息循环，
  在锁屏/安全桌面切换期间不保证触发，预览覆盖层可能留到解锁；现在预览入口不再存在，
  解锁/注销/远程断开时统一执行 `TopMost=false → Hide → Close → Dispose`。
- 托盘通过 `HKLM\SOFTWARE\DualLockScreen\GuiPath` 找主界面；缺失时退回
  `%ProgramFiles%\DualLockScreen\DualLockScreen.exe`。安装器写入该指针，卸载时按记录清理。
- 托盘用 Explorer 启动界面，避免把 uiAccess 令牌继承给界面进程；界面以普通用户权限运行，
  打开不触发 UAC。
- 真实锁屏仍由 `SessionLock` 显示覆盖层、`SessionUnlock` 清理，两阶段（时钟/密码框）不变。
- 覆盖层只在 WinForms UI 线程创建/销毁，`SessionSwitch` 事件线程只入队；日志记录
  通知到达、UI 线程开始处理（含队列延迟）、每个覆盖层的关闭耗时与 `windowAlive`。
- 新增会话状态看门狗（`WTSQuerySessionInformation`，500ms）：解锁后覆盖层仍在时，
  宽限 1.2 秒后强制清理；锁定后 2 秒仍无覆盖层时允许一次兜底重试。
- 关闭失败的窗口不会被当作已清理：仍活着的窗口保留跟踪（`stubborn`），
  看门狗下一轮继续关；`Close/Dispose` 后仍存活再用 `DestroyWindow` 兜底。
- 首次显示成功与否不再用一次性布尔量：通知路径显示 0 个窗口时，看门狗仍可补建一次；
  补建失败才停止本轮重试。
- 排队到 UI 线程的显示/清理动作，执行前复核会话状态；快速锁定/解锁时过期动作会跳过。
- 日志用 `watchdog: state -> LOCKED/UNLOCKED` 与 `notified` 两行对照，可区分通知未到、
  处理迟到和清理失败；`stubborn` 数量可判断是否仍有未关闭窗口。

安装状态记录在 `C:\ProgramData\DualLockScreen\install-state.json`：
本次新增的证书指纹/存储区、服务名/ImagePath、组件文件清单、用户启动项、GUI 指针注册表值。
安装失败回滚与卸载都只按这份记录清理。

## 卸载与回滚边界

- 卸载只删除“本产品新建”的证书、服务和组件文件；**预存在的组件不删**，
  避免把用户原有的 Microzello / VoidVolker 卸坏。
- 预存在 Microzello 使用的证书标记为 `keep`，卸载时保留。
- 两个组件的 `settings.json` 始终保留。
- 不再 `taskkill /IM Wallpaper.exe`，也不再有“递归删除整个安装目录”的规则。
- 安装失败时按本次备份恢复组件文件；只删除本次新建的证书（`created=true`），
  预存在的证书/服务不动。

## 构建

需要 Inno Setup 6 与 .NET 10 SDK。构建脚本会自动：

1. 克隆/检出两个固定提交并校验 HEAD；
2. 在干净检出的 Microzello 上应用 `installer\patches\microzello-tray.patch`，
   再校验 FileVersion 为 `1.0.1.999`（补丁丢失会直接构建失败）；
3. 校验官方 VoidVolker 7z 的 SHA-256 后再解包；
4. 用 .NET 10 重建 Microzello 与 VoidVolker；
5. 组装 `work\offline-installer\payload`，生成 `checksums.sha256`；
6. 编译 `installer\DualLockScreen.iss`，输出 `dist\DualLockScreen-Setup-0.4.0-win-x64-offline.exe`。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-offline-installer.ps1
```

## 干净机验收清单

1. 一台从未装过 Microzello / VoidVolker 的 Windows 11 x64，断网。
2. 只运行安装包；确认向导“安装前的系统更改”页列出证书、服务、运行时、启动项。
3. 安装完成应显示“主程序、两个副屏组件与 .NET 10 运行时已就绪”，
   `install-report.txt` 中 `Payload: 33/33`、`Microzello: reused=False`、
   `VoidVolker: reused=False`、`errors: (none)`。
4. 选一张与示例不同的图，点「应用」，确认「主屏锁屏图已同步」。
5. Win+L：主屏为新图；副屏时钟阶段铺满；按空格后密码框阶段仍铺满。
6. 重启并登录：不手动启动任何东西，确认托盘进程存在、
   `LogonService` 为 Running、再次 Win+L 两阶段仍正常。
7. 留档 `install-report.txt`、`install-state.json`、`user-state.json` 与截图。
