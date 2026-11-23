# 应用后即时刷新与托盘覆盖层计时验证

基线：`2c2b97b`。本轮只处理两件事：应用后立即更新界面、托盘与覆盖层的计时诊断/自愈。
未改壁纸应用、提权、回滚逻辑；未推送、未发布。

## 一、应用后立即更新界面

### 行为

| 场景 | 界面行为 |
|---|---|
| 副屏 + 主屏全部成功 | 清除「待应用」，释放待应用图片，只读刷新当前配置；不关窗、不重开 |
| 副屏成功、主屏失败 | 结果分两行：`副屏：已应用` / `主屏：设置失败（可重试）`；保留图片与「重试主屏」 |
| 副屏成功、主屏待确认 | `副屏：已应用` / `主屏：待确认（可重试）`；同样保留重试入口 |
| 重试主屏成功 | 只重试主屏，不重写副屏；成功后清除待应用并刷新当前配置 |
| 重试仍失败 | 结果与状态栏更新，重试按钮保留，可再次重试 |
| 副屏失败 | `副屏：未应用（已回滚）` 或 `未完成，需人工检查`；主屏标为未尝试 |

打开界面仍然只读：不写系统设置、不生成裁切图、不弹 UAC、不重启组件。
`--config-root` 临时模式默认跳过真实主屏；`--primary-set-test` 只在临时模式下模拟主屏结果，
用于验证界面状态机，不调用真实锁屏接口。

### 验收

| 场景 | 结果 |
|---|---|
| 临时配置：应用成功，不关窗 | 图片名变为「当前配置（只读）」；副屏/主屏结果分别为「已应用（临时验证）」「临时配置跳过」；重试按钮不显示；应用按钮禁用 |
| 真实配置：应用当前示例图，不关窗 | 主屏、时钟、密码框三处均读回同一张图；结果「副屏：已应用」「主屏：已同步」；状态栏「界面已刷新为当前配置」 |
| 主屏模拟失败（fail-once） | 结果分两行；「重试主屏」可见且可用；不谎报整体成功 |
| 点击「重试主屏」 | 第二次调用成功；结果「主屏：已同步（重试）」；清除待应用并刷新当前配置；重试按钮消失 |
| 16 项 `--apply-check` | 全部 PASS |

取证截图（工程内 `work/`，不随包发布）：

- `work/ui-apply-success.png`：临时模式应用成功、未关窗；
- `work/ui-real-apply-success.png`：真实模式应用成功、未关窗；
- `work/ui-primary-failed-verified.png`：副屏成功、主屏失败，重试入口保留；
- `work/ui-retry-success-verified.png`：重试成功后的当前配置。

## 二、托盘与覆盖层计时

### 改动

- `SessionSwitch` 事件只入队，覆盖层创建/销毁全部回到 WinForms UI 线程。
- `Log.Write` 加锁，事件线程与看门狗并发写日志不再互相丢行。
- 每个覆盖层记录：句柄、显示器 bounds、关闭耗时、关闭后 `IsWindow` 是否仍存活。
- 新增 `SessionStateProbe`：用 `WTSQuerySessionInformation(WTSSessionInfoEx)` 只读轮询锁定状态。
- 新增 500ms 看门狗：
  - 解锁后覆盖层仍在：宽限 1.2 秒后强制清理；
  - 锁定后 2 秒仍无覆盖层：重试显示一次；
  - 状态变化时记录与 `SessionSwitch` 通知的先后关系。

### 日志判读

| 日志行 | 含义 |
|---|---|
| `SessionLock/Unlock notified (...)` | 通知到达时间、线程、是否 UI 线程 |
| `watchdog: state -> LOCKED/UNLOCKED` | 轮询观察到的真实状态变化（分辨率 500ms） |
| `begin on UI thread` / `queue delay X ms` | UI 线程开始处理；队列延迟 |
| `overlay shown ... in X ms` | 覆盖层创建完成耗时 |
| `overlay hwnd=... close took X ms, windowAlive=False` | 单个覆盖层关闭结果 |
| `overlay hidden (before=N, remaining=0)` | 清理后的剩余数量 |
| `watchdog: ... forcing cleanup` | 通知未到/清理失败时的兜底动作 |

判断优先级：通知与真实状态的先后，以 `notified` 与 `watchdog: state ->` 两行时间差为准。
通知行末尾的 `probe ...` 备注只是最近一次状态变化的时间提示，不作为延迟依据。

### 验收

安装包 0.3.2，托盘 1.0.1.996，签名 `Valid`。托盘进程 PID `22072`，
启动时间 `2026-11-19 14:36:26`；本轮两次 Win+L 与托盘打开界面后 PID 未变，未重启托盘。

**第 1 次 Win+L（2026-11-23 10:08–10:12）**

```
10:08:35.057  SessionLock notified
10:08:35.158  overlay shown hwnd=0x421456 bounds=(-2560,0,2560,1600)
10:08:35.166  overlay shown (1) in 94 ms
10:12:46.838  SessionUnlock notified
10:12:46.966  overlay hwnd=0x421456 close took 0 ms, windowAlive=False
10:12:46.980  overlay hidden (before=1, remaining=0) in 62 ms
```

**第 2 次 Win+L（2026-11-23 10:13）**

```
10:13:21.171  SessionLock notified
10:13:21.219  overlay shown hwnd=0xA71176 bounds=(-2560,0,2560,1600)
10:13:21.225  overlay shown (1) in 47 ms
10:13:26.608  SessionUnlock notified
10:13:26.686  overlay hwnd=0xA71176 close took 47 ms, windowAlive=False
10:13:26.741  overlay hidden (before=1, remaining=0) in 125 ms
```

两次解锁后枚举托盘进程的可见大窗口均为 **0**；托盘窗口响应检查分别为 `9/9`、`7/7`。
解锁后从托盘左键打开界面成功（GUI PID `5184`），关闭界面后托盘继续运行。

用户肉眼确认：两次锁屏的时钟阶段与密码框阶段均铺满副屏。

**历史真实日志（2026-11-19 至 11-23）**

0.3.2 安装后经历了多次真实锁屏/解锁，所有 `SessionUnlock` 均对应一次
`overlay hidden (... remaining=0)`，逐窗口 `windowAlive=False`；未出现需要看门狗强制清理的残留。
例如：

```
2026-11-20 18:32:52.722  SessionUnlock notified
2026-11-20 18:32:52.808  overlay hwnd=0x891588 close took 47 ms, windowAlive=False
2026-11-20 18:32:52.839  overlay hidden (before=1, remaining=0) in 94 ms
```

## 三、产物

- 安装包：`dist\DualLockScreen-Setup-0.3.2-win-x64-offline.exe`
- SHA-256：`315dd3d26dca2788043a1f2ce1d9c46440266d81027ce25af621aa230eedfc97`
- Microzello：`1.0.1.996`，补丁 `installer\patches\microzello-tray.patch`
- 构建脚本在 `checkout -f` 后先清理源目录未跟踪文件，再强制应用补丁并校验版本

## 四、边界与未覆盖项

- 干净机断网首次安装未执行；留到新包稳定后单独验收。
- 主屏失败/待确认场景使用 `--primary-set-test` 模拟，未真实制造 Windows 锁屏接口故障；
  真实主屏成功路径已实测。
- 打开界面前后未写入配置：当前两份配置的修改时间仍为用户 2026-11-19 19:01 手动换图的时间，
  早于本轮所有界面打开操作。
