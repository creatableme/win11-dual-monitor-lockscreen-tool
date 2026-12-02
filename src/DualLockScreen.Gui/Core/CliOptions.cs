namespace DualLockScreen.Core;

/// <summary>命令行参数。GUI 是主入口，这里只为验证与自动化留了少量开关。</summary>
public sealed class CliOptions
{
    public string? ImagePath { get; private set; }
    public string? ConfigRoot { get; private set; }
    public string? SecondarySize { get; private set; }
    public string? ResultPath { get; private set; }
    public string? ScreenshotPath { get; private set; }
    public string? ElevatedWallpaperPath { get; private set; }
    public string? UserSetupPath { get; private set; }
    public string? MicrozelloPath { get; private set; }

#if TEST_INJECTION
    /// <summary>仅验证用：在 --config-root 临时配置下模拟主屏设置结果（fail / fail-once / unconfirmed / unconfirmed-once）。</summary>
    public string? PrimarySetTestMode { get; private set; }

    /// <summary>仅验证用：模拟主屏接口的等待时长，便于在等待期间尝试选图/拖图。</summary>
    public int PrimarySetDelayMs { get; private set; } = 180;

    /// <summary>仅验证用：应用开始后延迟调用一次 LoadImage，验证待应用图片不会被换掉。</summary>
    public string? TestSelectDuringApplyPath { get; private set; }

    /// <summary>仅验证用：模拟主屏设置成功时，把当前主屏图写入这个状态文件，供重开界面读回。</summary>
    public string? PrimaryStatePath { get; private set; }

    /// <summary>仅验证用：把每次主屏设置调用追加到这个文件，用于确认“只换副屏”没有调用主屏接口。</summary>
    public string? PrimaryCallLogPath { get; private set; }

    /// <summary>
    /// 仅验证用：临时配置下模拟提权子进程结果，用于界面验收「拒绝 UAC / 回滚失败 / 首次写入失败」。
    /// 模式：cancel / cancel-rollback-fail / fail-once；不带 --config-root 时忽略。
    /// </summary>
    public string? ElevationTestMode { get; private set; }

    /// <summary>仅验证用：部分成功后自动只给主屏改选这张图（走与「换图」相同的 SelectImage 路径）。</summary>
    public string? ReselectPrimaryPath { get; private set; }

    /// <summary>仅验证用：部分成功后自动只给副屏改选这张图。</summary>
    public string? ReselectSecondaryPath { get; private set; }

    /// <summary>仅验证用：启动时切到「分别设置」模式。</summary>
    public bool TestModeSeparate { get; private set; }

    /// <summary>仅验证用：启动时把这张图预载为主屏待应用（不联动副屏）。</summary>
    public string? TestPrimaryImagePath { get; private set; }

    /// <summary>仅验证用：启动时把这张图预载为副屏待应用（不联动主屏）。</summary>
    public string? TestSecondaryImagePath { get; private set; }

    /// <summary>仅验证用：模拟启动预检场景（目前支持 no-secondary）。</summary>
    public string? TestStartup { get; private set; }
#else
    /// <summary>正式构建不编入模拟主屏写入：保持同一签名，但永远为空。</summary>
    public string? PrimaryStatePath => null;

    /// <summary>正式构建收到注入参数时记录下来，由 Program 直接拒绝启动。</summary>
    public List<string> RejectedTestOptions { get; } = new();
#endif

    /// <summary>仅验证/截图用：启动时展开「诊断详情」。</summary>
    public bool ExpandDiagnostics { get; private set; }

    /// <summary>仅截图用：把完整诊断卡片导出为 PNG（不受滚动视口裁切）。</summary>
    public string? DiagnosticsScreenshotPath { get; private set; }

    /// <summary>只要出现过 --elevated-set-wallpaper 就算进入提权模式，参数缺失也要按错误返回，不落回界面。</summary>
    public bool ElevatedMode { get; private set; }
    public int ScreenshotDelayMs { get; private set; } = 1400;
    public bool ApplyCheck { get; private set; }
    public bool DemoPaths { get; private set; }
    public bool ShowHelp { get; private set; }

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
#if !TEST_INJECTION
            // 正式构建不编入任何 test / primary-set 注入入口：按前缀识别并拒绝，
            // 同时消费掉后面的值，避免它被误当成图片路径。
            if (arg.StartsWith("--test-", StringComparison.Ordinal)
                || arg.StartsWith("--primary-set-", StringComparison.Ordinal))
            {
                options.RejectTestOption(arg, Next(args, ref i));
                continue;
            }
#endif
            switch (arg)
            {
                case "--image":
                    options.ImagePath = Next(args, ref i);
                    break;
                case "--config-root":
                    options.ConfigRoot = Next(args, ref i);
                    break;
                case "--secondary":
                    options.SecondarySize = Next(args, ref i);
                    break;
                case "--result":
                    options.ResultPath = Next(args, ref i);
                    break;
                case "--screenshot":
                    options.ScreenshotPath = Next(args, ref i);
                    break;
                case "--screenshot-delay":
                    if (int.TryParse(Next(args, ref i), out int delay))
                    {
                        options.ScreenshotDelayMs = Math.Max(300, delay);
                    }
                    break;
                case "--apply-check":
                    options.ApplyCheck = true;
                    break;
                case "--elevated-set-wallpaper":
                    options.ElevatedWallpaperPath = Next(args, ref i);
                    options.ElevatedMode = true;
                    break;
                case "--user-setup":
                    options.UserSetupPath = Next(args, ref i);
                    break;
                case "--micro-exe":
                    options.MicrozelloPath = Next(args, ref i);
                    break;
                case "--demo-paths":
                    options.DemoPaths = true;
                    break;
#if TEST_INJECTION
                case "--primary-set-test":
                    options.PrimarySetTestMode = Next(args, ref i);
                    break;
                case "--primary-set-delay":
                    if (int.TryParse(Next(args, ref i), out int primaryDelay))
                    {
                        options.PrimarySetDelayMs = Math.Clamp(primaryDelay, 0, 30000);
                    }
                    break;
                case "--test-select-during-apply":
                    options.TestSelectDuringApplyPath = Next(args, ref i);
                    break;
                case "--test-primary-state":
                    options.PrimaryStatePath = Next(args, ref i);
                    break;
                case "--test-primary-call-log":
                    options.PrimaryCallLogPath = Next(args, ref i);
                    break;
                case "--test-elevation":
                    options.ElevationTestMode = Next(args, ref i);
                    break;
                case "--test-reselect-primary":
                    options.ReselectPrimaryPath = Next(args, ref i);
                    break;
                case "--test-reselect-secondary":
                    options.ReselectSecondaryPath = Next(args, ref i);
                    break;
                case "--test-mode":
                    options.TestModeSeparate = string.Equals(
                        Next(args, ref i), "separate", StringComparison.OrdinalIgnoreCase);
                    break;
                case "--test-primary-image":
                    options.TestPrimaryImagePath = Next(args, ref i);
                    break;
                case "--test-secondary-image":
                    options.TestSecondaryImagePath = Next(args, ref i);
                    break;
                case "--test-startup":
                    options.TestStartup = Next(args, ref i);
                    break;
#endif
                case "--expand-diagnostics":
                    options.ExpandDiagnostics = true;
                    break;
                case "--screenshot-diagnostics":
                    options.DiagnosticsScreenshotPath = Next(args, ref i);
                    break;
                case "--help":
                case "-h":
                case "/?":
                    options.ShowHelp = true;
                    break;
            }
        }
        return options;
    }

#if !TEST_INJECTION
    /// <summary>正式构建：记录被拒绝的测试注入参数（值一并消费掉，避免被误当成图片路径）。</summary>
    private void RejectTestOption(string name, string? value)
    {
        RejectedTestOptions.Add(string.IsNullOrEmpty(value) ? name : name + " " + value);
    }

#endif

    private static string? Next(string[] args, ref int index)
    {
        if (index + 1 >= args.Length)
        {
            return null;
        }
        return args[++index];
    }

    public static string HelpText
    {
        get
        {
            const string head = """
        双屏锁屏壁纸工具（图形界面）

        用法：
          DualLockScreen.exe                       启动图形界面
          DualLockScreen.exe --image <图片路径>     启动并预载图片

        验证用参数（不进入产品界面）：
          --config-root <目录>   把两处配置与裁切输出重定向到临时目录，避免改写系统配置
          --apply-check          无界面执行一次应用流程（成功 / 取消 / 回滚），输出 JSON 结果
          --secondary WxH        apply-check 时用指定尺寸模拟副屏，例如 2560x1600
          --result <文件>        apply-check 的 JSON 结果写入指定文件
          --screenshot <文件>    启动后自动截图并退出（用于交付界面截图）
          --demo-paths           截图时把本机用户目录显示为虚构路径（只影响显示文本）
        """;
            const string tail = """
          --expand-diagnostics   仅验证/截图用：启动时展开「诊断详情」
          --screenshot-diagnostics <文件>
                                 仅截图用：导出完整诊断卡片 PNG，不受滚动视口裁切
          --elevated-set-wallpaper <png>
                                 提权子进程入口：只写固定路径的 VoidVolker 配置，
                                 且只接受固定输出目录内的 PNG；不接受 --config-root
          --user-setup <结果文件>  以当前登录用户身份写 Microzello 配置与启动项并拉起托盘，
                                 结果写入指定 JSON（由安装器调用，不进入产品界面）
          --micro-exe <路径>       --user-setup 使用的 Microzello 可执行文件
        """;
#if TEST_INJECTION
            const string injection = """
          --primary-set-test <模式>
                                 仅与 --config-root 同用：模拟主屏结果，验证界面状态机。
                                 模式：fail / fail-once / unconfirmed / unconfirmed-once；
                                 不调用真实锁屏接口，不带 --config-root 时忽略
          --primary-set-delay <毫秒>
                                 仅与 --primary-set-test 同用：模拟主屏等待时长
          --test-select-during-apply <图片>
                                 仅与 --config-root 同用：应用开始后延迟尝试选这张图，
                                 验证待应用图片不会被换掉
          --test-primary-state <文件>
                                 仅与 --config-root / --primary-set-test 同用：
                                 模拟主屏当前锁屏图，供关闭重开后读回 A/B
          --test-primary-call-log <文件>
                                 仅验证用：记录每次主屏设置调用，确认“只换副屏”没有调用主屏接口
          --test-elevation <模式>
                                 仅与 --config-root 同用：模拟提权子进程结果，验证界面状态机。
                                 模式：cancel（拒绝 UAC）/ cancel-rollback-fail（拒绝且回滚失败）
                                 / fail-once（首次写入失败、后续成功）；不调用真实提权
          --test-reselect-primary <图片>
                                 仅与 --config-root 同用：部分成功后只给主屏改选这张图
          --test-reselect-secondary <图片>
                                 仅与 --config-root 同用：部分成功后只给副屏改选这张图
          --test-mode separate   仅与 --config-root 同用：启动时切到「分别设置」
          --test-primary-image <图片>
                                 仅与 --config-root 同用：把这张图预载为主屏待应用
          --test-secondary-image <图片>
                                 仅与 --config-root 同用：把这张图预载为副屏待应用
          --test-startup <模式>  仅验证用：模拟启动预检场景；目前支持 no-secondary
        """;
            return head + injection + tail;
#else
            return head + tail;
#endif
        }
    }
}
