# 启动只读恢复验证记录（2026-11-19）

基于 `522f2d7`，本轮只改 GUI 启动读回，未改托盘、应用、提权、回滚逻辑。

最终安装包：`DualLockScreen-Setup-0.3.1-win-x64-offline.exe`
SHA-256：`5d0c7d428db086a444f8617d37f39711050d7a1f49e8d8b2b06c27f7e5712958`

## 读取来源

| 阶段 | 来源 |
|---|---|
| 主屏 | `LockScreen.OriginalImageFile`（只读） |
| 副屏时钟 | Microzello `PerMonitorImages[当前显示器]`，缺失时回落 `DefaultImagePath` |
| 副屏密码框 | VoidVolker `wallpaperMode=one` 的 `wallpaper`；`multiple` 时取 `screens` 中当前显示器条目 |

`--config-root` 临时模式跳过真实主屏读取，只读临时目录中的两份配置。

## 只读性

真实配置在打开界面前后对比：

| 文件 | 打开前 | 打开后 |
|---|---|---|
| `%APPDATA%\LockScreenWallpaper\settings.json` | `65CEF4E0…` | `65CEF4E0…` |
| `%ProgramData%\VoidVolker\LockScreen\settings.json` | `358D0E9A…` | `358D0E9A…` |
| 裁切目录文件数 | 3 | 3 |

应用 A 后再打开（托盘左键）：

| 文件 | 打开前 | 打开后 |
|---|---|---|
| Microzello | `8C934075…` | `8C934075…` |
| VoidVolker | `8D5BD77B…` | `8D5BD77B…` |
| 裁切目录文件数 | 3 | 3 |

打开界面未产生新的裁切文件，未触发 UAC。

## 场景

| 场景 | 结果 |
|---|---|
| 应用 A → 关闭界面 → 托盘左键重开 | 显示当前配置 A（示例渐变图）；主屏、时钟、密码框均正确；按钮禁用 |
| 最终安装版从托盘左键重开 | 仍显示 A；打开后 Microzello `8C934075…`、VoidVolker `8D5BD77B…`、裁切文件数 3 均未变 |
| `--image B` 不应用 → 关闭 → 正常重开 | 重开仍显示 A；两张截图状态不同，重开截图与 A 状态逐字节一致 |
| `--image B` 待应用 | 图片名显示「待应用：lock-B.png」，预览为 B，状态说明「尚未写入」，按钮可用 |
| 临时配置：时钟 A / 密码框 B | 副屏分别显示 A、B 两张预览，提示两阶段不是同一张原图；显示 `DefaultImagePath` 与 `wallpaperMode=one` 来源 |
| 临时配置：两个图片文件都不存在 | 主屏显示「临时模式不读取主屏」；时钟/密码框分别「未读到」；配置说明指出文件不存在；按钮禁用 |
| VoidVolker `multiple` | 当前副屏 `\\.\DISPLAY1` 取到对应 `screens` 条目（B），来源显示 `wallpaperMode=multiple · screens[...]` |
| 16 项 `--apply-check` | 全 PASS |

## 读回竞态

`RestoreCurrentConfigAsync` 带自增 generation：读取完成时若 generation 已变化或已存在待应用选择，
直接丢弃结果；`LoadImage` 成功后才设置 `_hasPendingSelection` 并递增 generation。
因此启动读回延迟返回不会覆盖用户刚选的新图。该路径为代码审查 + 现有单实例/截图验证，
未额外注入延时做定时测试。

## 待办

- 干净 Win11 x64 断网首次安装仍未执行（本机非干净环境）。
- 本轮的托盘重开验收使用的是升级后的安装包；配置哈希见上表。
