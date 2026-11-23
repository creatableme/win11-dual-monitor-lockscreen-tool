# 应用期图片保护与看门狗失败补救验证

基线：`bc7424a`。本轮只收紧两处：应用/重试期间的待应用图片保护，以及看门狗对真实失败的补救。
未改壁纸应用、提权、回滚逻辑；未推送、未发布。

## 一、应用/重试期间保护待应用图片

### 改动

- 应用或重试主屏期间：禁用「选择图片…」、关闭窗口拖图入口；`LoadImage` 再加一层兜底拒绝，
  防止已排队的拖图/程序化选图绕过按钮状态。
- 完成收尾时先断开三个预览控件对图片的引用，再 `Dispose` 待应用图片；随后主动
  `Invalidate(true) + Update()` 重绘一次，把“读回期间重绘”变成每次应用都会走的路径。
- 新增仅验证用的 `--primary-set-delay` 与 `--test-select-during-apply`（仅 `--config-root` 生效），
  用于在主屏等待期内强制调用一次选图，验证不会串图。

### 验证（已安装 0.3.4 界面）

临时配置：初始 A；应用 A 时主屏模拟等待 3 秒，并在等待期内强制加载 B。

| 检查 | 结果 |
|---|---|
| 应用等待期「选择图片…」 | 禁用（`IsWindowEnabled=0`） |
| 等待期内加载 B | 被拒绝，状态栏提示「正在应用或重试主屏，完成前不能更换图片」 |
| 待应用图片 | 仍是 `lock-A.png`，未变成 B |
| 主屏模拟失败 | 结果两行、重试入口可用；重试等待期选图入口仍禁用 |
| 重试成功 | 状态「主屏重试成功…界面已刷新为当前配置」；当前配置为 A；无 B 残留 |
| 读回期间重绘 | `Invalidate/Update` 执行完成，无异常弹窗 |
| 弹窗/异常 | 无残留对话框 |

## 二、看门狗对真实失败的补救

### 改动

- `OverlayManager` 关闭窗口时不再先把跟踪数量清零：
  `Close/Dispose` 后仍存活的窗口进入 `stubborn` 列表，`Count` 保持非零；
  下一轮先重试 `stubborn`，仍存活再用 `DestroyWindow` 兜底。
- 首次显示与兜底重试分开计数：通知路径显示 0 个窗口时只记警告，不阻止看门狗补建；
  看门狗每轮锁定最多补建一次，补建仍失败才停止并记录。
- 排队到 UI 线程的显示/清理动作带期望状态；执行前用 WTS 会话状态复核，
  过期的“显示/清理”动作直接 `SKIPPED`，避免快速锁定/解锁时改回新状态。
- 故障注入：`%APPDATA%\LockScreenWallpaper\test-faults.txt`（正常安装不存在），
  标记 `skip-unlock` / `fail-first-show` / `fail-first-close`。已安装的 uiAccess 进程
  会丢弃调用方环境变量，因此验收使用该文件；正常运行时全部为 `faults=none`。

### 场景 A：漏解锁通知

故障：`skip-unlock`。托盘 1.0.1.998，锁屏后正常解锁，但通知被吞掉。

```
10:47:25.516  TEST: SessionUnlock notification suppressed; watchdog must recover
10:47:25.715  watchdog: state -> UNLOCKED (matching notification NEVER received)
10:47:25.723  watchdog: unlocked with 1 overlay(s); grace 1200 ms before forced cleanup
10:47:27.209  watchdog: overlay(s) still present after unlock; forcing cleanup
10:47:27.229    overlay hwnd=0x7D1318 ... close took 15 ms, windowAlive=False
10:47:27.230    watchdog cleanup done (before=1, remaining=0, stubborn=0) in 15 ms
```

结果：解锁后约 1.5 秒由看门狗关闭覆盖层；可见大窗口 0。

### 场景 B：第一次关闭失败

故障：`fail-first-close`。收到解锁通知，但第一次关闭被故意跳过。

```
10:48:00.158    TEST: simulating first close failure (window left alive)
10:48:00.165      overlay ... close took 0 ms, windowAlive=True, simulatedSkip=True
10:48:00.171    WARNING: 1 overlay(s) still tracked after close (reason=HideAll)
10:48:00.249    overlay hidden (before=1, remaining=1, stubborn=1, reason=SessionUnlock)
10:48:01.971    retrying 1 stubborn overlay(s), reason=HideAll
10:48:01.986      overlay ... close took 15 ms, windowAlive=False
10:48:01.987    watchdog cleanup done (before=1, remaining=0, stubborn=0) in 15 ms
```

结果：旧实现会在第一次关闭失败后把数量清零；现在 `stubborn=1` 被保留，
看门狗 1.8 秒后重试成功，可见大窗口 0。

### 场景 C：第一次建窗失败

故障：`fail-first-show`。锁屏通知到达，但第一次显示故意不建窗。

```
10:48:28.004    TEST: simulating first show failure (no overlay created)
10:48:28.006    WARNING: overlay show produced 0 windows; watchdog will retry once
10:48:28.009    overlay state after show: active=0, stubborn=0 in 31 ms
10:48:30.629  watchdog: locked for 2485 ms without overlay; SessionLock notification was received but no overlay exists; fallback show 1/1
10:48:30.756      overlay shown hwnd=0x710582 bounds=(-2560,0,2560,1600)
10:48:30.757    watchdog show done (active=1, stubborn=0)
```

结果：首次显示失败没有被标记成“已尝试”；看门狗约 2.5 秒后补建成功，
用户可见副屏在锁屏后约 2 秒亮起；解锁后 `remaining=0`。

### 场景 D：快速锁定再解锁

无故障注入。锁屏到解锁约 3.8 秒：

```
10:49:04.586  SessionLock notified
10:49:04.743    overlay state after show: active=1, stubborn=0 in 156 ms
10:49:08.405  SessionUnlock notified
10:49:08.618      overlay ... close took 94 ms, windowAlive=False
10:49:08.630    overlay hidden (before=1, remaining=0, stubborn=0) in 172 ms
```

结果：对话/通知内联执行（`queue delay 0`），解锁后无残留。此场景没有产生需要跳过的过期排队动作；
`SKIPPED` 状态复核路径用于看门狗从后台线程排队的动作，代码已接入，正常 Win+L 不会触发。

### 正常 Win+L 回归

0.3.4 正常托盘（`faults=none`）：

```
10:49:36.175  SessionLock notified
10:49:36.250    overlay state after show: active=1, stubborn=0 in 63 ms
10:49:39.711  SessionUnlock notified
10:49:39.839      overlay ... close took 16 ms, windowAlive=False
10:49:39.853    overlay hidden (before=1, remaining=0, stubborn=0) in 109 ms
```

用户肉眼确认：时钟阶段和密码框阶段均铺满副屏。解锁后可见大窗口 0；
从托盘左键打开界面成功，托盘 PID `21036` 自 10:48:53 未重启。

## 三、0.3.4 产物（异常场景验收时）

- 安装包：`dist\DualLockScreen-Setup-0.3.4-win-x64-offline.exe`
- SHA-256：`341cc7b79ce506fa08659853d4a6ce81fbc6723ad8ebb721d0cd2d6af97e3f4d`
- Microzello：`1.0.1.998`，签名 `Valid`
- 测试故障文件已删除；托盘 `faults=none`
- 两份真实配置哈希：`65CEF4E0…` / `358D0E9A…`；修改时间仍为 2026-11-19 19:01:06

## 四、0.3.5 正式包：隔离故障注入与过期动作实证

### 故障注入只留在测试构建

- `FaultInjection.cs` 整体放在 `#if TEST_FAULT_INJECTION` 内；正式构建不传
  `-p:EnableFaultInjection=true`，使用只返回 false 的空实现。
- 正式 DLL（构建产物与安装后文件）检索 `test-faults`、`LSW_TEST`、`skip-unlock`、
  `delay-queued`、`fail-first-close` 均为 **未命中**（UTF-16 与 ASCII 都查过）。
- 测试 DLL 含上述字符串，测试构建通过 `-p:EnableFaultInjection=true` 单独发布，
  不进入安装包。
- 测试构建为了能 detached 运行，嵌入 `uiAccess=false` 的测试清单；正式包仍为
  `uiAccess=true`，由安装器签名。

### 过期动作：排队后改变会话状态，再放行

测试构建注入 `fail-first-close,delay-queued=6000`：第一次解锁关闭失败，
看门狗排队清理；清理动作在 UI 线程先睡眠 6 秒，期间再次锁定，醒来后复核状态。

```
11:28:28.285    TEST: simulating first close failure (window left alive)
11:28:28.383    overlay hidden (before=1, remaining=1, stubborn=1, reason=SessionUnlock)
11:28:30.014    [watchdog-cleanup] TEST: delaying queued action 6000 ms before state check
11:28:31.011  watchdog: state -> LOCKED (...)
11:28:36.028    [watchdog-cleanup] SKIPPED: session is LOCKED, expected UNLOCKED (queue delay 6016 ms)
11:28:36.037    retrying 1 stubborn overlay(s), reason=Rebuild
11:28:36.120      overlay shown hwnd=0x61079C ...
11:28:36.122  SessionLock notified (... probe observed the state 5110 ms earlier (notification late))
11:28:43.252      overlay close took 78 ms, windowAlive=False
11:28:43.305    overlay hidden (before=1, remaining=0, stubborn=0) in 140 ms
```

结果：过期的解锁清理动作被 `SKIPPED`，随后锁定动作补建覆盖层；第二次解锁关闭成功，
`remaining=0`，可见大窗口 0。迟到的锁定通知也在 `SessionLock notified` 行中如实标出。

### 最终 0.3.5 正常 Win+L 与托盘

```
11:31:22.155  SessionLock notified
11:31:22.355    overlay state after show: active=1, stubborn=0 in 187 ms
11:31:28.059  SessionUnlock notified
11:31:28.248      overlay close took 156 ms, windowAlive=False
11:31:28.277    overlay hidden (before=1, remaining=0, stubborn=0) in 187 ms
```

- 用户肉眼确认：时钟阶段和密码框阶段均铺满副屏；解锁后可见大窗口 0。
- 从托盘左键打开界面成功（GUI PID `33152`），关闭后托盘继续运行；
  托盘 PID `37696` 自 11:30:54 未重启。
- 托盘 `1.0.1.999`，签名 `Valid`，签名者 `CN=LockScreenWallpaper Local Dev`
  （指纹 `2443F5B0…`）；安装器本身 `NotSigned`，两者不是一回事。
- 包哈希：`621d7f11ec0548cc21dfc1538060cf3738dfcd501f09f7ea717e192e30bbbe58`。

## 五、边界

- 异常场景 A–C 与过期动作使用测试构建 + `test-faults.txt`；正式包已排除全部入口。
- 测试构建使用 `uiAccess=false` 以便 detached 运行；正式托盘仍由安装器签名并提供 uiAccess，
  正常 Win+L 已按正式组件验收。
- 干净机断网首次安装未执行，验收清单见 `docs\clean-machine-acceptance.md`。
