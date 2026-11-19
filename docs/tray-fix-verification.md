# 托盘修复验证记录（2026-11-19）

- 代码提交：`ed5371f` + 本次收尾提交
- 安装包：`DualLockScreen-Setup-0.3.1-win-x64-offline.exe`
- SHA-256：`ed7f9f8a5592ef77b807c6e98ec22338d9c41ac35e1ab0c82482beae4897051d`
- Microzello：`1.0.1.995`（上游 `f009730` + `installer/patches/microzello-tray.patch`）
- VoidVolker：`1.0.1.993`（复用，未改动）
- .NET 10 Desktop Runtime：`10.0.15`（复用）

## 升级路径

升级前：

- Microzello `1.0.0.0`，PID 23548，签名 Valid。
- 用户配置 SHA-256 `65CEF4E0…05728`。

升级后：

- Microzello `1.0.1.995`，签名 Valid，进程以 `HHH` 启动。
- 用户配置 SHA-256 未变。
- `HKLM\SOFTWARE\DualLockScreen\GuiPath` =
  `C:\Program Files\DualLockScreen\DualLockScreen.exe`。
- `LogonService` 仍为 Running，路径未变。
- `install-report.txt`：`Payload 33/33`、`errors (none)`、`reused=False`（组件被替换）。

再次运行安装包时为 `reused=True`，说明版本门槛生效后不会重复替换。

## 托盘与窗口

| 场景 | 结果 |
|---|---|
| 左键单击托盘 | 打开主界面，前台窗口 = 主界面 |
| 双击托盘（界面已开） | 仍只有 1 个主窗口、1 个进程 |
| 双击托盘（界面已关） | 只新建 1 个窗口 |
| 界面最小化后左键 | 恢复并置前 |
| 右键菜单 | 只有「打开主界面」「退出后台」 |
| 右键「打开主界面」 | 恢复并置前，不新建窗口 |
| 关闭主界面 | 托盘进程继续运行，可再次打开 |
| 退出后台 → 否 | 托盘继续运行 |
| 退出后台 → 是 | 托盘进程退出 |

界面进程令牌：`TokenUIAccess=0`、`TokenElevation=0`、完整性级别 `8192 (Medium)`；
父进程为 `explorer.exe`，不是 `LockScreenWallpaper.exe`。打开界面未触发 UAC。

## 锁屏 / 解锁

`%APPDATA%\LockScreenWallpaper\events.log`：

```
11:47:26.529  SessionLock (+18983 ms since previous event)
11:47:26.695    overlay shown (1)
11:48:28.072  SessionUnlock (+61545 ms since previous event)
11:48:28.274    overlay hidden (1 closed, reason=SessionUnlock)
```

解锁后枚举 `LockScreenWallpaper` 进程的可见大窗口：0 个覆盖窗口。
真实锁屏两阶段（时钟 / 空格密码框）需肉眼确认，见下方待确认项。

## 待确认

- 用户肉眼确认主屏、副屏时钟、空格密码框三处均正常。
- 重启登录后：托盘自启动、`LogonService` Running、再次 Win+L 两阶段正常。
- 干净 Win11 x64 断网首次安装仍未执行（本机非干净环境）。
