# Windows 11 双屏锁屏壁纸工具

**Windows 11 Dual-Monitor Lock Screen Wallpaper Tool** · [English](README.en.md)

这套工具帮助你配置 Windows 11 的双屏锁屏壁纸。在扩展显示模式下，从刚锁屏到呼出密码输入界面，主屏和副屏都能显示壁纸。副屏按自身比例铺满，保留 Windows 原生锁屏与登录流程。

## 两个锁屏阶段

| 阶段 | 副屏由谁绘制 | 壁纸设置 |
| --- | --- | --- |
| 刚锁屏，主屏显示时钟 | [Microzello 的 Lock Screen Wallpaper](https://github.com/Microzello/win11-lockscreen-wallpaper) | 使用原图，程序居中裁切并铺满 |
| 呼出 Windows 密码或 PIN 输入界面 | [VoidVolker 的 LockScreen](https://github.com/VoidVolker/LockScreen) | 使用预先裁成副屏比例的副本，消除等比缩放产生的黑边 |

此组合在 Windows 11 25H2 的 16∶9 主屏和 16∶10 副屏上实测通过，测试时用 .NET 9 本地编译了 Microzello 的源码。其他系统版本、显示组合和登录策略需要现场验证。

## 图形界面（第一轮）

`src/DualLockScreen.Gui` 是一个 C# / WinForms 单窗口程序，把上面手工做的几步收在一起：读取显示器 → 选图 → 双屏预览 → 一次写入两处配置。

### 构建与启动

~~~powershell
# 需要 .NET 10 SDK；运行时需要 .NET 10 桌面运行时
dotnet build src/DualLockScreen.Gui/DualLockScreen.Gui.csproj -c Release
dotnet run --project src/DualLockScreen.Gui
~~~

也可以直接运行 `src/DualLockScreen.Gui/bin/Release/net10.0-windows/DualLockScreen.exe`。

### 便携 ZIP（自带 .NET 运行时）

不需要装 .NET，解压即用：

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-portable.ps1
```

产物写到仓库同级的 `dist\`：`DualLockScreen-<版本>-win-x64-portable.zip` 与同名 `.sha256.txt`。
ZIP 内只有一个顶层文件夹，放四个文件：`DualLockScreen.exe`（自包含单文件，win-x64）、`快速上手.txt`、
`示例壁纸-16x9.png`、`LICENSE.txt`。`快速上手.txt` 的源文件是 [`docs/quickstart-zh.txt`](docs/quickstart-zh.txt)，
里面列出两个上游组件的官方入口、安装后如何确认就绪，以及主屏锁屏图如何随应用自动切换、失败时如何手动兜底。

### 离线安装包（一个 EXE，断网可装）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-offline-installer.ps1
```

产物为 `dist\DualLockScreen-Setup-0.3.5-win-x64-offline.exe`。包内是主程序、按固定提交重建的
Microzello、VoidVolker 1.0.1.993（.NET 10 重建，LogonService 取自官方 7z）以及
.NET 10.0.15 Desktop Runtime。33 个载荷文件全部列入 `checksums.sha256`，安装前逐项校验；
证书、服务、组件文件与当前用户启动项会记录到 `C:\ProgramData\DualLockScreen\install-state.json`，
供失败回滚或卸载时按记录清理。细节见 [`installer/README.md`](installer/README.md)。

托盘由 Microzello 提供：左键单击或双击打开主界面，右键只有「打开主界面」「退出后台」；
打开界面通过 Explorer 以普通用户权限启动，不继承 uiAccess、不触发 UAC，
已打开时只恢复并激活。原先的 5 秒全屏预览入口已移除。

### 界面做了什么

- 按物理像素读取主屏与副屏（PerMonitorV2），显示各自的设备名、分辨率和比例，例如 16∶10 的 2560 × 1600。
- 界面按内容高度排布：窗口富余时自动放大预览填满空间；窗口偏小或高 DPI 放不下时出现滚动条，不会压缩控件、也不会裁掉按钮。主屏 100%、副屏 200% 缩放、最大化与窄窗口都已实测。
- 普通窗口在跨屏（100% ↔ 200%）、拖动/拉伸结束、最大化还原之后，都会按所在屏幕的工作区复核一次：先收尺寸再挪回屏内，窗口下沿和底部状态栏不会被屏幕边缘切掉。拖动过程中不调整窗口，只是等到松手；最大化/最小化仍交给系统。
- 校正只改窗口本身，内容区的纵向滚动照旧；收尺寸时会把滚动位置还原，不会把标题顶出视野。
- 跨屏缩放期间会挂起整棵控件树的布局、临时关掉自动滚动，并推迟窗口校正到缩放落定之后：DPI 缩放处理从约 3.5 s 降到约 0.4 s。预览高度同步不再由内容尺寸变化反向触发（原来会形成「改高度 → 重排 → 再改高度」的循环，一次拖动里触发上百次），拖动中也不再同步预览高度。
- 顶部信息行显示"显示器数量 · 扩展模式 · Windows 版本"。版本按 build 号判定（Windows 11 的注册表 `ProductName` 至今仍写着 Windows 10），例如 `Windows 11 25H2 (build 26200)`。
- 副屏预览使用与 `Export-FittedWallpaper.ps1` 完全相同的居中裁切公式。这份公式在 C# 里只有一处实现，预览和导出共用，所以预览画面就是写入磁盘的 PNG。
- 「应用」会：
  1. 以副屏分辨率生成裁切副本，输出到 `%LOCALAPPDATA%\DualLockScreen\fitted\`，文件名带原图指纹（`fitted-<设备>-<宽>x<高>-<原图 SHA-256 前 8 位>.png`）。换图一定落到新文件，上一张仍被配置引用的裁切图不会被覆盖；同一张图重复应用则复用同一文件。
  2. 把原图路径写入 Microzello 的 `%APPDATA%\LockScreenWallpaper\settings.json`（`DefaultImagePath` 与 `PerMonitorImages[设备名]`，该程序自己裁切）；
  3. 把裁切副本路径写入 VoidVolker 的 `%ProgramData%\VoidVolker\LockScreen\settings.json`（`wallpaper` 加 `wallpaperMode=one`，该模式只作用于非主屏）；
  4. 副屏写入成功后，把主屏锁屏图设置为同一张原图（`LockScreen.SetImageFileAsync`），并读回 `LockScreen.OriginalImageFile` 核对；主屏失败不回滚已生效的副屏配置。
- Microzello 的锁屏覆层在每次锁定时会重新读取配置（SessionLock 分支调用 `AppSettings.Load()`），换图后下次锁屏即生效，无需重启托盘程序。
- 两份配置在**任何写入之前**就完成解析与新内容生成，解析失败不会留下半套改动。写入顺序是先 Microzello（用户目录、可回滚），再 VoidVolker（受保护）。
- 写完后一律读回两份实际配置再下结论；失败时按实际内容回滚，并清理本次新生成、又没有任何配置引用的裁切图。**恢复失败会点名具体文件**；配置读不到、状态无法确认时单独列成"需要人工检查"。
- 在确认框点取消不写任何文件。
- 界面上有两个组件的只读状态：程序是否安装、配置是否存在、Logon Service 是否在运行。

### VoidVolker 配置需要管理员授权

`%ProgramData%\VoidVolker\LockScreen\settings.json` 默认只有 Administrators 可写，`BUILTIN\Users` 只有读权限，普通权限的程序写不进去。

- 程序平时以普通权限运行（清单是 `asInvoker`，没有改成 requireAdministrator）。
- 只有点「应用」、且探测到该文件确实不可写时，才通过 UAC 拉起一次提权子进程（`--elevated-set-wallpaper`），只写这一处配置。
- 提权入口的输入面很窄：目标路径固定为 `%ProgramData%\VoidVolker\LockScreen\settings.json`（去掉了目录扫描回退），**不接受 `--config-root`**，也不接收 target、resultPath 或整份替换 JSON，只接收一个裁切图路径。
- 这个路径还必须通过校验：绝对路径、位于固定输出目录 `%LOCALAPPDATA%\DualLockScreen\fitted\` 内、扩展名 `.png`、文件存在、PNG 签名正确。任何一条不满足都在写入之前返回拒绝。
- 提权端自己读取当前配置，只改 `wallpaper` 与 `wallpaperMode`，其余字段（`screens`、`locale`、未知字段）原样保留；写入后读回校验，失败立即恢复原文。
- 结果只通过**退出码**返回（0 成功、2 请求被拒、3 配置无效、4 写入失败已恢复、5 写入失败且恢复失败、9 拒绝测试目录）。普通进程随后读回实际配置核对——所以"子进程写了但结果丢失"不会被误判。
- 用户拒绝 UAC（错误码 1223）时整体取消并回滚 Microzello；提示语按**实际恢复结果**给出：只有两份配置都回到应用前的内容才说"已恢复"，回滚失败时改为"恢复未完成"并逐条列出未恢复的文件。
- 超时后会尝试终止子进程，并再等 5 秒确认是否结束。**只有确认已结束**才按"结果未知"回滚；确认不了时视为"可能仍在运行"——此时不删除裁切图（子进程可能马上引用它）、不改写 VoidVolker 配置，界面标注该配置"状态待确认，未做回滚"。
- 测试目录（`--config-root`）走的是独立的普通权限路径，永远不进入提权入口。

### 主屏锁屏图

主屏锁屏图由 Windows 原生锁屏绘制。点「应用到双屏」时，工具会调用 `Windows.System.UserProfile.LockScreen.SetImageFileAsync`，把主屏也设置为同一张原图，并读回 `LockScreen.OriginalImageFile` 核对。

实测 Windows 11 25H2 (build 26200)：免安装桌面进程（无 MSIX 包标识）可以直接调用；用两张不同文件名的图片做 A→B→A，按 Win+L 肉眼确认主屏确实切换。旧资料常说该接口要求 MSIX 包标识和 `userProfile` 能力，本机实测不受此限制，以实际结果为准。

如果调用失败（旧系统、策略限制或图片格式不支持），副屏配置保持已应用，界面提示「副屏已应用，主屏未完成」；可以再点一次「应用到双屏」重试，或点「打开 Windows 锁屏设置」（`ms-settings:lockscreen`）手动选择同一张原图。「验证主屏接口」按钮只读取当前锁屏图路径，不测试写入。

只有调用完成且读回路径与原图一致，才显示「主屏锁屏图已同步」；调用完成但读回路径不一致或读不到时显示「主屏状态待确认」，接口报错时显示「主屏设置失败」。这两种情况下副屏结果都保留，不会因为主屏未确认而回滚。用 `--config-root` 做临时配置验证时跳过真实主屏写入，确认框和结果都会标明只验证临时副屏配置。

### 用临时配置验证应用流程

~~~powershell
dotnet run --project src/DualLockScreen.Gui -- --apply-check `
  --image samples/sample-wallpaper-16x9.png `
  --config-root .\work\apply-check --result .\work\apply-check.json
~~~

`--apply-check` 只在 `--config-root` 指定的临时目录里读写，覆盖 16 项检查（不经过界面，也不会设置主屏）：

1. 确认框取消时两份配置一字未改；
2. 应用成功并生成副屏裁切图（尺寸等于副屏分辨率）；
3. Microzello 写入原图路径；
4. VoidVolker 写入裁切副本路径与 `wallpaperMode=one`；
5. 上游其它字段（`RunAtStartup`、`screens`）原样保留；
6. 重复应用同一张图是幂等的：判成功、不重写裁切图、配置不变；
7. **换图被拒时不覆盖旧图**：先成功应用图 A，再把临时 VoidVolker 配置设为只读并尝试应用图 B，要求报告失败、两份原配置内容一致、A 的裁切图 SHA-256 不变、B 落到独立文件名；
8. 回滚失败时会点名未恢复的文件；
9. 提权入口拒绝 `--config-root`（并比对真实配置 SHA-256 未变）；
10. 提权入口拒绝固定输出目录以外的图片；
11. 提权入口拒绝非 PNG、缺失文件与伪造 PNG 签名；
12. 提权端更新只改 `wallpaper` 与 `wallpaperMode`，其余字段逐字段比对不变；
13. **子进程结果丢失但配置已写入**：主进程读回两份配置，判定为已生效并给出提醒；
14. **子进程结果丢失且未写入**：判定失败，Microzello 回滚、VoidVolker 保持原样；
15. **拒绝授权且回滚失败**：取消提示不再声称"保持不变"，而是列出未恢复的 Microzello 配置，并确认它确实还指向新图；
16. **超时未确认结束**：不删除可能被引用的裁切图、标注 VoidVolker 状态待确认；模拟子进程稍后完成写入后，配置指向的图片必须仍然存在。

`--screenshot <文件>` 启动后自动截图；`--demo-paths` 把界面上的用户目录显示成虚构路径（只影响显示，不改变写入目标），用于对外截图。`samples\sample-wallpaper-16x9.png` 是脚本生成的 3840 × 2160 示例图，不含个人素材。

交付截图都用这张示例图 + `--demo-paths` 生成，不含本机用户名：[`docs/images/gui-sample.png`](docs/images/gui-sample.png)（主屏 100% 启动）、[`docs/images/gui-sample-200.png`](docs/images/gui-sample-200.png)（从 100% 主屏拖到 200% 副屏后）、[`docs/images/gui-sample-200-restored.png`](docs/images/gui-sample-200-restored.png)（200% 副屏最大化后还原）、[`docs/images/gui-sample-100-back.png`](docs/images/gui-sample-100-back.png)（再拖回 100% 主屏后）。

### 第一轮范围

不包含开机后首次登录前的时钟画面、多副屏，以及受系统限制的主屏自动设置。锁屏效果需要在真机上按「锁屏测试」验收。

## 配置

> 使用离线安装包时跳过本节：安装器已装入两个组件、.NET 10 运行时、证书与当前用户启动项。
> 下面是不使用安装包时的手动配置流程。

1. 在 Windows「设置 → 系统 → 显示」中选择「扩展这些显示器」，并在「个性化 → 锁屏界面」为主屏选图。
2. 从 [VoidVolker 的发布页](https://github.com/VoidVolker/LockScreen/releases/tag/1.0.1.993) 安装对应架构的版本。该版本使用 .NET 9 Desktop Runtime。打开 LockScreen 设置，确认 Logon Service 正在运行。
3. 按 [Microzello 的安装说明](https://github.com/Microzello/win11-lockscreen-wallpaper#install) 从源码构建并安装。上游流程需要 .NET 8 SDK，并为 UIAccess 添加本机代码签名证书。请先阅读上游的[安全说明](https://github.com/Microzello/win11-lockscreen-wallpaper#security-considerations)。在托盘菜单设置原图，并勾选 **Start with Windows**。
4. 在 PowerShell 中运行下面的命令。脚本会自动识别单个副屏的分辨率，把原图居中裁切成副屏尺寸并保存为新的 PNG。

   ~~~powershell
   .\Export-FittedWallpaper.ps1 -InputPath .\wallpaper.png -OutputPath .\wallpaper-filled.png
   ~~~

   如果连接了多个副屏，可以用 **DisplayName** 选中目标显示器，或用 **Width** 和 **Height** 指定尺寸。

   ~~~powershell
   .\Export-FittedWallpaper.ps1 -InputPath .\wallpaper.png -OutputPath .\wallpaper-filled.png -Width 2560 -Height 1600
   ~~~

5. 在 VoidVolker 的 LockScreen 中把生成的 PNG 设为副屏壁纸。请把原图和生成的 PNG 放在两款程序都能读取的本地目录。设置好后，按 **Win+L** 检查刚锁屏的画面，再按空格呼出登录界面，确认两个阶段的副屏都铺满。

如果锁屏后显示器过一会儿熄灭，请另外检查 Windows 当前电源计划的锁屏显示关闭超时。壁纸适配脚本只生成图像文件。

## 卸载

1. 在 Microzello 的托盘菜单取消 **Start with Windows**，再用上游的 [uninstall.cmd](https://github.com/Microzello/win11-lockscreen-wallpaper/blob/master/uninstall.cmd) 卸载程序和对应的本机签名证书。
2. 从 Windows「已安装的应用」卸载 VoidVolker LockScreen，或使用它自带的卸载程序。

本仓库提供配置指南和适配脚本。两个上游项目分别维护，各自采用 MIT 许可证。
