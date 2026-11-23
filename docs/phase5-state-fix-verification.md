# 五期第二轮：两个状态问题修复与验收

- 基线：`384db3d`（`feat/desktop-gui`）
- 范围：**只修两个状态问题**，不改版面、不改安装器、不改提权与回滚算法。
- 产物 exe：`src\DualLockScreen.Gui\bin\Release\net10.0-windows10.0.19041.0\DualLockScreen.exe`
  SHA-256 `efc45619f594ac948d7a2c3841c8ce9dc3181a15be944bf8d316ea193b7ac3f0`
- 编译：0 警告 0 错误。本轮所有截图都来自这个新编译的 exe。
- 未打包、未替换本机已安装的 0.3.5、未推送。

## 一、修复内容

### 1. 副屏返回 Cancelled 时立即结束本次操作

`MainForm.RunPassAsync` 在副屏 `_applyService.Apply` 返回后先判断 `outcome.Cancelled`：

- 立即 `return`，**不再执行 `RunPrimarySetAsync`，主屏接口 0 次调用**；
- 结果面板写「副屏：已取消（未写入，配置已恢复）」/「主屏：未尝试（副屏已取消，未调用接口）」，主屏接口徽标写「未尝试」；
- 配置状态与状态栏同样写明「主屏：未尝试，未调用接口」，并说明本次操作已结束、待应用选图保留，可重新点「应用」；
- 不设 `NeedsRetry`，因此**不会误进「重试未完成」**（重试会错误地去调用主屏接口）；
- 回滚结论不粉饰：`ShowCancelledMessage` 用 `BuildOutcomeDetail` 把 `Summary`、
  `NotRestored`（未恢复文件）、`NeedsManualCheck`（状态待确认文件）、`Steps` 原样列出；
  回滚失败时结论改成「恢复未完成」，结果面板写「回滚未完成，需人工检查」，不声称「已恢复」。

`ShowPassMessages` 复用同一个 `BuildOutcomeDetail`，取消与失败两条路径的提示口径一致。

### 2. 已成功的屏幕退出待写清单、保留实际预览

`ScreenSelection` 增加 `Done` 与 `MarkDone()`：一轮写入成功后 `HasPending=false`，
但保留 `Path` / `Image` / `Fitted`。预览、确认框、第二轮应用都据此判定：

- `UpdatePrimaryPreviewContent` / `UpdateSecondaryPreviewContent` 的 `Done` 分支显示
  **本次真正写入的图片**（标「当前壁纸」），不回退到启动时的旧快照；
- `SelectImage` 只重置「本轮被改选」的那一屏；`ResetApplyResults` 不再把已成功的一侧清回待写项；
- `DescribeCurrentPrimary/Secondary` 对 `Done` 侧按本次实际图片描述，
  确认框因此显示「保持当前（wallpaper-B.png（本次已应用））· 不写入」；
- `ResultLine` 对未参与本轮的 `Done` 侧写「保持当前（本次已应用，不重写）」；
- 第二轮 `ApplyPendingAsync` 只把 `HasPending` 的那一屏列入写入计划，
  成功侧不重建 `ApplyPlan`、不写两份副屏配置、不生成新裁切图、不再调用接口。

## 二、仅验证用开关（不带 `--config-root` 一律不生效）

| 开关 | 作用 |
|---|---|
| `--test-elevation cancel` | 临时配置下模拟「用户拒绝 UAC」，副屏返回 Cancelled |
| `--test-elevation cancel-rollback-fail` | 拒绝 UAC 且把 Microzello 配置设为只读，让回滚必然失败 |
| `--test-elevation fail-once` | 首次提权写入失败（副屏失败但主屏继续），后续调用按真实语义写入配置 |
| `--test-reselect-primary <图>` | 一轮部分成功后，只给主屏改选指定图 |
| `--test-reselect-secondary <图>` | 一轮部分成功后，只给副屏改选指定图 |

后两个开关调用的是与界面「换图」完全相同的 `SelectImage` 路径，只触发一次。
`MainForm.CreateApplyService` 与 `ApplyTestReselection` 都以 `_context.IsTemporary` 为前置条件，
正式运行（不带 `--config-root`）仍走 `ElevationClient` 真实提权链路。

## 三、临时配置验收结果

| 项目 | 结果 |
|---|---|
| 新增 4 组状态场景（`work/state_fix_scenarios.py`） | **46 / 46 通过** |
| 既有 5 组 A/B 场景（`work/ab_scenarios.py`） | **43 / 43 通过** |
| 键盘与焦点（`work/ab_keyboard.py`） | **22 / 22 通过** |
| `--apply-check` 16 项 | **16 / 16 通过**（`ok=true`） |
| 真机只读启动 + 100% 双屏移动（`work/state_real_readonly.py`） | **7 / 7 通过** |
| 真实鼠标 100% ↔ 200% 跨屏拖动（`work/state_dpi_drag.py`） | **8 / 8 通过** |
| 程序化 `SetWindowPos` 跨 DPI 100% → 200% → 100%（`work/state_dpi_crosscheck.py`） | **11 / 11 通过** |

### 场景 1：A/B 同时选 + 模拟拒绝 UAC（11/11）

`--test-mode separate --test-primary-image A --test-secondary-image B --test-elevation cancel`

- 主屏调用日志 **0 行**、模拟主屏状态文件未写入；
- Microzello / VoidVolker 哈希与应用前一致，裁切目录无新增；
- 结果面板「主屏：未尝试」「副屏：已取消」，配置状态写「主屏：未尝试，未调用接口」；
- 按钮仍是「应用」，不是「重试未完成」。

### 场景 2：拒绝 UAC 且回滚失败（7/7）

- 主屏仍为「未尝试」、调用 0 次；结果面板写「回滚未完成」；
- 弹窗结论为「恢复未完成」，逐条点名 `microzello\settings.json（目标文件为只读，未写入…）`；
- 如实反映 Microzello 确实仍指向 B 图，没有谎称已恢复。

### 场景 3：副屏 B 成功 / 主屏 A 失败 → 只给主屏改选 C（13/13）

- 首轮副屏写入 B、主屏失败且调用 1 次；改选后副屏预览仍显示 B（标「当前壁纸」），
  配置状态写「本次图片已写入、退出待写清单」；
- 第二轮确认框：`主屏 Windows 锁屏图 ← wallpaper-C.png`、
  `副屏 保持当前（wallpaper-B.png（本次已应用））· 不写入`；
- 第二轮两份副屏配置哈希不变、裁切目录无新增，主屏累计调用 2 次。

### 场景 4（反向）：主屏 A 成功 / 副屏 B 失败 → 只改选副屏 C（15/15）

- 首轮主屏写入模拟状态 A、调用 1 次；副屏失败并回滚，两份配置哈希与裁切目录均未变；
- 第二轮确认框主屏「保持当前」且按实际 A 图描述，副屏列出 C；
- 第二轮**主屏累计调用仍为 1 次**、模拟状态未改动；副屏写入 C 并生成对应裁切副本；
- 关闭重开后主屏 A / 副屏 C 分别读回，无「重试未完成」。

### 真实配置只读核对

用新 exe 不带 `--config-root` 启动截图（只读取、不写入），前后：

- Microzello `65cef4e0…5728`、mtime `1795086066.085` 未变；
- VoidVolker `358d0e9a…67881`、mtime `1795086066.087` 未变；
- 裁切目录 3 个文件未变。

## 四、100% ↔ 200% 跨屏复验（真实混合 DPI，未改动系统缩放）

**先纠正一个测量口径**：`work/monitors.py` 不是 DPI 感知进程，会把有效 DPI 虚拟成 96。
用 `SetProcessDpiAwarenessContext(PER_MONITOR_AWARE_V2)` 后的 `work/check_dpi_aware.py` 实测：

| 显示器 | 有效 DPI | 缩放 | 物理区域 |
|---|---|---|---|
| DISPLAY1（主屏） | 96 | 100% | 0,0 – 1920,1080 |
| DISPLAY2（副屏） | 192 | 200% | -2560,0 – 0,1600 |

机器本来就处于 100%/200% 混合 DPI，因此**没有改动任何系统缩放设置**。

- `work/state_dpi_drag.py`：真实鼠标拖动窗口做 200% → 100% → 200%，
  `GetDpiForWindow` 依次 192 → 96 → 192，窗口宽度 2246 → 1123 → 2246，
  三个状态下模式切换、状态点、两个「换图」、诊断入口、锁屏测试、应用文字齐全（8/8）。
- `work/state_dpi_crosscheck.py`：用 `SetWindowPos` 做 100% → 200% → 100%，
  DPI 与窗口尺寸变化一致，控件矩形都在窗口内（11/11）。
- 交付截图：`gui-state-crossdpi-100.png` 取自 `work/state_dpi_native100.py` 的
  「启动即在 100% 主屏创建」原生画面（1136×599，无回程裁切）、
  `gui-state-crossdpi-200.png` 取自原生 200% 画面。跨屏回程状态本身有已知裁切
  （见下），不作为交付截图；两张都由本轮新编译 exe 生成。

**已知问题（本轮按「不改布局」未修，如实记录）**：
200% → 100% 回程后窗口是 1123×564，比原生 100% 的 1136×599 略小，
右上角状态文字、图下状态文字与「应用」按钮右侧会出现可见裁切。
用桌面 DC `BitBlt` 直接抓屏（`work/state_dpi_verify_screen.py`）也复现，**不是 `PrintWindow` 抓图假象**；
真实鼠标拖动同样复现。窗口以 100% 原生创建时完全正常（`native-100.png`），
200% 下也完全正常。属于跨屏 DPI 缩小重排的遗留问题，与本次两个状态修复无关。

## 五、真机 A/B 锁屏验收：本轮未执行（需现场肉眼确认）

**本轮记录里所有「主屏结果」都来自 `--config-root` 临时配置下的模拟**：
`--test-primary-state` 写模拟状态文件、`--test-primary-call-log` 记调用次数，
`--primary-set-test` / `--test-elevation` 都是替身。
它们**不能替代真机验收**：本轮没有调用真实 `LockScreen.SetImageFileAsync`、
没有真实 UAC、没有按 Win+L、没有观察过安全桌面上的锁屏画面。

按你的选择，真实 A/B 锁屏留给你现场执行。清单：

1. 用本轮新编译 exe（不带 `--config-root`），切到「分别设置」，
   主屏选 A、副屏选 B，确认框核对「主屏 A / 副屏 B」，点「确认应用」；
   首次写 VoidVolker 配置时会弹 UAC，正常授权。
2. 按 Win+L，肉眼确认**主屏**显示 A 图。
3. 在锁屏界面确认**副屏时钟阶段**（Microzello 用 B 原图），
   再切到**密码框阶段**（VoidVolker 用 B 的裁切副本）：两阶段都应是 B 图、无黑边/拉伸异常。
4. 解锁后重新打开界面，确认主屏 A / 副屏 B 分别只读读回，没有被合并成一张图。
5. 再做 A→B→A（把主屏换回 A）确认真实锁屏接口可重复切换。
6. 如需恢复原壁纸，记录应用前的 `%APPDATA%\LockScreenWallpaper\settings.json`、
   `%ProgramData%\VoidVolker\LockScreen\settings.json` 与
   `LockScreen.OriginalImageFile`，验收后按原值还原。
7. 若同时要做 100% ↔ 200% 跨屏，按第四节步骤拖动窗口，并留意上述 200%→100% 回程裁切。

## 六、截图与脚本

- `docs/images/gui-state-cancel.png`：取消后默认视图，状态栏写明「主屏未尝试、未调用接口」。
- `docs/images/gui-state-cancel-diagnostics.png`：展开诊断后的「主屏：未尝试 / 副屏：已取消」结果行。
- `docs/images/gui-state-partial-reselect.png`：副屏 B 已应用（当前壁纸）、主屏 C 待应用，两张实际预览不同。
- `docs/images/gui-state-reselect-confirm.png`：确认框副屏「保持当前（wallpaper-B.png（本次已应用））· 不写入」。
- `docs/images/gui-state-crossdpi-100.png` / `gui-state-crossdpi-200.png`：原生 100% 主屏 / 原生 200% 副屏界面，均未经跨屏重排。
- `docs/images/gui-ab-*.png`：A/B 回归截图，用本轮新 exe 在原生 100% 主屏重拍。
- 验收脚本与原始结果：`work/state_fix_scenarios.py`、`work/ab-verify/state-fix/results.json`、
  `work/ab-verify/state-dpi-drag/results.json`、`work/state-check-final.json`。
  `work/` 是本地忽略目录（不随提交进仓库），脚本与原始结果只在本机留存；
  文档结论以第三节表格数字与 `docs/images/` 截图为准。

## 七、边界

- 未打包、未推送、未替换本机已安装版；所有写入验证都在 `--config-root` 临时目录完成。
- 未执行真实 A/B 锁屏写入与 Win+L 肉眼确认（第五节）。
- 200%→100% 回程的窗口裁切为既有版面问题，本轮未修（第四节）。
- 新增的 3 个验证替身类（`Core/TestElevationRunners.cs`）**会随正式 exe 一起编译**，
  本轮未做条件编译隔离（不同于 0.3.5 对 `FaultInjection` 的处理）。它们只在
  `--config-root` 临时配置且显式传 `--test-elevation` 时才被 `MainForm.CreateApplyService`
  注入；`--test-reselect-*` 同样以 `IsTemporary` 为前置条件，正式运行一律走
  `ElevationClient` 真实提权链路。若要发布新包，建议先按 0.3.5 的做法隔离。
