# Windows 11 双屏锁屏壁纸工具

**Windows 11 Dual-Monitor Lock Screen Wallpaper Tool** · [English](README.en.md)

这套工具帮助你配置 Windows 11 的双屏锁屏壁纸。在扩展显示模式下，从刚锁屏到呼出密码输入界面，主屏和副屏都能显示壁纸。副屏按自身比例铺满，保留 Windows 原生锁屏与登录流程。

## 两个锁屏阶段

| 阶段 | 副屏由谁绘制 | 壁纸设置 |
| --- | --- | --- |
| 刚锁屏，主屏显示时钟 | [Microzello 的 Lock Screen Wallpaper](https://github.com/Microzello/win11-lockscreen-wallpaper) | 使用原图，程序居中裁切并铺满 |
| 呼出 Windows 密码或 PIN 输入界面 | [VoidVolker 的 LockScreen](https://github.com/VoidVolker/LockScreen) | 使用预先裁成副屏比例的副本，消除等比缩放产生的黑边 |

此组合在 Windows 11 25H2 的 16∶9 主屏和 16∶10 副屏上实测通过，测试时用 .NET 9 本地编译了 Microzello 的源码。其他系统版本、显示组合和登录策略需要现场验证。

## 图形界面

`src/DualLockScreen.Gui` 是一个 C# / WinForms 单窗口程序，把上面手工做的几步收在一起：读取显示器 → 选图（两屏同图 / 分别设置）→ 双屏预览 → 按屏写入。

### 构建与启动

~~~powershell
# 需要 .NET 10 SDK；运行时需要 .NET 10 桌面运行时
dotnet build src/DualLockScreen.Gui/DualLockScreen.Gui.csproj -c Release
dotnet run --project src/DualLockScreen.Gui
~~~

也可以直接运行 `src/DualLockScreen.Gui/bin/Release/net10.0-windows/DualLockScreen.exe`。

正式构建（默认）不编入测试注入：`--test-*` / `--primary-set-*` 参数会被直接拒绝，
模拟提权替身也不参与编译。异常场景验收需要单独构建测试版本（不进入安装包）：

~~~powershell
dotnet build src/DualLockScreen.Gui/DualLockScreen.Gui.csproj -c Release -p:EnableTestInjection=true
~~~

`--config-root` + `--apply-check` 的 16 项无界面自检在正式构建中保留。

### 便携 ZIP（自带 .NET 运行时）

不需要装 .NET，解压即用：

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools\pack-portable.ps1
```

产物写到仓库同级的 `dist\`：`DualLockScreen-<版本>-win-x64-portable.zip` 与同名 `.sha256.txt`。
ZIP 内只有一个顶层文件夹，放四个文件：`DualLockScreen.exe`（自包含单文件，win-x64）、`快速上手.txt`、
`示例壁纸-16x9.png`、`LICENSE.txt`。`快速上手.txt` 的源文件是 [`docs/quickstart-zh.txt`](docs/quickstart-zh.txt)，
里面列出两个上游组件的官方入口、安装后如何确认就绪，以及主屏锁屏图如何按本次改动自动切换、失败时如何手动兜底。

### 离线安装包（一个 EXE，断网可装）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\build-offline-installer.ps1
```

产物为 `dist\DualLockScreen-Setup-0.4.0-win-x64-offline.exe`。包内是主程序、按固定提交重建的
Microzello、VoidVolker 1.0.1.993（.NET 10 重建，LogonService 取自官方 7z）以及
.NET 10.0.15 Desktop Runtime。33 个载荷文件全部列入 `checksums.sha256`，安装前逐项校验；
证书、服务、组件文件与当前用户启动项会记录到 `C:\ProgramData\DualLockScreen\install-state.json`，
供失败回滚或卸载时按记录清理。细节见 [`installer/README.md`](installer/README.md)。

托盘由 Microzello 提供：左键单击或双击打开主界面，右键只有「打开主界面」「退出后台」；
打开界面通过 Explorer 以普通用户权限启动，不继承 uiAccess、不触发 UAC，
已打开时只恢复并激活。原先的 5 秒全屏预览入口已移除。

### 界面做了什么

- 按物理像素读取主屏与副屏（PerMonitorV2），预览按各自屏幕比例显示，例如 16∶9 的 1920 × 1080 和 16∶10 的 2560 × 1600。
- 主界面只保留必要信息：顶部左侧「两屏同图 / 分别设置」两段式切换、右侧状态（小圆点 +「双屏已就绪」；异常时换成具体原因，下一行给下一步），中间两张预览，图下用普通文字标「当前壁纸 / 待应用」和「换图」，底部一条细分隔线 + 固定操作条（诊断详情 / 锁屏测试 / 应用）。普通窗口不需要滚动就能点到主操作。
- 顶部切换是键盘可达的：Tab 到它后用左右键选择、Enter 或空格切换；「换图」「诊断详情」「锁屏测试」「应用」也都能 Tab 到并有焦点提示，Enter 或空格触发。**切模式、取消选图、关闭窗口都不写入任何配置。**
- 「两屏同图」下选一次图两块预览一起更新；「分别设置」下每张图下的「换图」只影响对应屏幕，拖图落在哪一屏就只换哪一屏。启动首次读回若发现主屏与副屏本来就是两张不同的图，会自动落在「分别设置」，不把 A/B 说成同一张。
- 底部仍只有一个「应用」。确认框按屏列出「换成什么 / 保持当前」：只换主屏就只写主屏（不碰副屏两份配置、不生成裁切图），只换副屏就不调用主屏接口。副屏的时钟与密码框始终来自同一张副屏原图，密码框用现有裁切流程。显示器按 Windows 当前的主副屏角色识别，不写死设备名。
- 「诊断详情」默认折叠：组件状态、两份配置路径、显示器参数、裁切信息、主屏接口验证和「重新检查环境」都在里面；展开后内容区滚动，底部操作条保持可见。主界面不显示组件名和路径。
- 启动时只读预检双屏扩展、两个组件进程和两份配置；不写配置、不生成裁切图、不弹 UAC、不启动组件、不锁屏。预检通过只表示具备应用条件，不代表已验证换图或锁屏效果。
- 普通窗口在跨屏（100% ↔ 200%）、拖动/拉伸结束、最大化还原之后，都会按所在屏幕的工作区复核一次：先收尺寸再挪回屏内，窗口下沿和底部操作条不会被屏幕边缘切掉。拖动过程中不调整窗口，只是等到松手；最大化/最小化仍交给系统。
- 校正只改窗口本身，内容区的纵向滚动照旧；收尺寸时会把滚动位置还原，不会把标题顶出视野。
- 跨屏缩放期间会挂起整棵控件树的布局、临时关掉自动滚动，并推迟窗口校正到缩放落定之后：DPI 缩放处理从约 3.5 s 降到约 0.4 s。窗口尺寸变化（含程序化改尺寸）会防抖后重算预览高度，拖动中不重排。
- 「诊断详情」里的显示器摘要显示"显示器数量 · 扩展模式 · Windows 版本"。版本按 build 号判定（Windows 11 的注册表 `ProductName` 至今仍写着 Windows 10），例如 `Windows 11 25H2 (build 26200)`。
- 副屏预览使用与 `Export-FittedWallpaper.ps1` 完全相同的居中裁切公式。这份公式在 C# 里只有一处实现，预览和导出共用，所以预览画面就是写入磁盘的 PNG。
- 「应用」会：
  1. 以副屏分辨率生成裁切副本，输出到 `%LOCALAPPDATA%\DualLockScreen\fitted\`，文件名带原图指纹（`fitted-<设备>-<宽>x<高>-<原图 SHA-256 前 8 位>.png`）。换图一定落到新文件，上一张仍被配置引用的裁切图不会被覆盖；同一张图重复应用则复用同一文件。
  2. 把原图路径写入 Microzello 的 `%APPDATA%\LockScreenWallpaper\settings.json`（`DefaultImagePath` 与 `PerMonitorImages[设备名]`，该程序自己裁切）；
  3. 把裁切副本路径写入 VoidVolker 的 `%ProgramData%\VoidVolker\LockScreen\settings.json`（`wallpaper` 加 `wallpaperMode=one`，该模式只作用于非主屏）；
  4. 主屏只在本次改动了主屏时，才用所选原图调用 `LockScreen.SetImageFileAsync` 并读回 `LockScreen.OriginalImageFile` 核对。副屏写入与主屏写入各自独立判定，一屏失败不回滚另一屏。
- 应用结果按屏显示：某一屏成功、另一屏失败或待确认时，**已成功的那一屏立即退出待写清单**，预览继续显示本次真正写入的图片；按钮变为「重试未完成」，只重试未完成的那一屏。若此时只给未完成的那一屏「换图」，确认框会把已成功的一侧明确标成「保持当前」，第二轮不会重写它的配置、裁切图或接口。全部成功后才清除「待应用」并只读刷新当前配置；关闭重开后主屏与副屏分别读回，A/B 两张图不会合并。
- Microzello 的锁屏覆层在每次锁定时会重新读取配置（SessionLock 分支调用 `AppSettings.Load()`），换图后下次锁屏即生效，无需重启托盘程序。
- 两份配置在**任何写入之前**就完成解析与新内容生成，解析失败不会留下半套改动。写入顺序是先 Microzello（用户目录、可回滚），再 VoidVolker（受保护）。
- 写完后一律读回两份实际配置再下结论；失败时按实际内容回滚，并清理本次新生成、又没有任何配置引用的裁切图。**恢复失败会点名具体文件**；配置读不到、状态无法确认时单独列成"需要人工检查"。
- 在确认框点取消不写任何文件；确认框按屏列出改动，没改的一侧明确标「保持当前」。
- 「诊断详情」里有两个组件的只读状态：程序是否安装、配置是否存在、Logon Service 是否在运行。

### VoidVolker 配置需要管理员授权

`%ProgramData%\VoidVolker\LockScreen\settings.json` 默认只有 Administrators 可写，`BUILTIN\Users` 只有读权限，普通权限的程序写不进去。

- 程序平时以普通权限运行（清单是 `asInvoker`，没有改成 requireAdministrator）。
- 只有点「应用」、且探测到该文件确实不可写时，才通过 UAC 拉起一次提权子进程（`--elevated-set-wallpaper`），只写这一处配置。
- 提权入口的输入面很窄：目标路径固定为 `%ProgramData%\VoidVolker\LockScreen\settings.json`（去掉了目录扫描回退），**不接受 `--config-root`**，也不接收 target、resultPath 或整份替换 JSON，只接收一个裁切图路径。
- 这个路径还必须通过校验：绝对路径、位于固定输出目录 `%LOCALAPPDATA%\DualLockScreen\fitted\` 内、扩展名 `.png`、文件存在、PNG 签名正确。任何一条不满足都在写入之前返回拒绝。
- 提权端自己读取当前配置，只改 `wallpaper` 与 `wallpaperMode`，其余字段（`screens`、`locale`、未知字段）原样保留；写入后读回校验，失败立即恢复原文。
- 结果只通过**退出码**返回（0 成功、2 请求被拒、3 配置无效、4 写入失败已恢复、5 写入失败且恢复失败、9 拒绝测试目录）。普通进程随后读回实际配置核对——所以"子进程写了但结果丢失"不会被误判。
- 用户拒绝 UAC（错误码 1223）时**本次操作立即结束**：副屏整体取消并回滚 Microzello，主屏显示「未尝试」、不调用主屏接口、不进入「重试未完成」。提示语按**实际恢复结果**给出：只有两份配置都回到应用前的内容才说"已恢复"，回滚失败时改为"恢复未完成"并逐条列出未恢复的文件。待应用选图保留，可重新点「应用」。
- 超时后会尝试终止子进程，并再等 5 秒确认是否结束。**只有确认已结束**才按"结果未知"回滚；确认不了时视为"可能仍在运行"——此时不删除裁切图（子进程可能马上引用它）、不改写 VoidVolker 配置，界面标注该配置"状态待确认，未做回滚"。
- 测试目录（`--config-root`）走的是独立的普通权限路径，永远不进入提权入口。

### 主屏锁屏图

主屏锁屏图由 Windows 原生锁屏绘制。**只有本次改动了主屏**，点「应用」时才会调用 `Windows.System.UserProfile.LockScreen.SetImageFileAsync`，把它设置为所选原图，并读回 `LockScreen.OriginalImageFile` 核对。「只换副屏」时不调用这个接口。

实测 Windows 11 25H2 (build 26200)：免安装桌面进程（无 MSIX 包标识）可以直接调用；用两张不同文件名的图片做 A→B→A，按 Win+L 肉眼确认主屏确实切换。旧资料常说该接口要求 MSIX 包标识和 `userProfile` 能力，本机实测不受此限制，以实际结果为准。

如果调用失败（旧系统、策略限制或图片格式不支持），结果按屏分开显示：已成功的副屏保持「副屏：已应用」，主屏标成「主屏：设置失败（可重试）」，按钮变为「重试未完成」，只重试主屏、不重写副屏。也可以点「打开 Windows 锁屏设置」（`ms-settings:lockscreen`）手动选择这张原图。「验证主屏接口」按钮只读取当前锁屏图路径，不测试写入。

只有调用完成且读回路径与原图一致，才显示「主屏：已同步」；调用完成但读回路径不一致或读不到时显示「主屏：待确认」，接口报错时显示「主屏：设置失败」。这三种情况下另一侧的成功结果都保留，不会因为一屏未确认而回滚。用 `--config-root` 做临时配置验证时不会碰真实锁屏图：主屏结果写进模拟状态文件，并可用调用日志确认「只换副屏」没有调用主屏接口。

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

交付截图都用这张示例图 + `--demo-paths` 生成，不含本机用户名：[默认主界面（100%）](docs/images/gui-minimal-default.png)、[展开诊断详情](docs/images/gui-minimal-diagnostics.png)、[副屏 200% 缩放](docs/images/gui-minimal-200.png)、[A/B 分别设置](docs/images/gui-ab-separate.png)、[A/B 关闭重开读回](docs/images/gui-ab-readback.png)、[键盘焦点提示](docs/images/gui-ab-keyboard-focus.png)。

### 范围与限制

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
