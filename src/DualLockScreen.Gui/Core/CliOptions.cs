namespace DualLockScreen.Core;

/// <summary>命令行参数。GUI 是主入口，这里只为验证与自动化留了少量开关。</summary>
public sealed class CliOptions
{
    public string? ImagePath { get; private set; }
    public string? ConfigRoot { get; private set; }
    public string? SecondarySize { get; private set; }
    public string? ResultPath { get; private set; }
    public string? ScreenshotPath { get; private set; }
    public string? ElevatedApplyPath { get; private set; }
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
                case "--elevated-apply":
                    options.ElevatedApplyPath = Next(args, ref i);
                    break;
                case "--demo-paths":
                    options.DemoPaths = true;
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

    private static string? Next(string[] args, ref int index)
    {
        if (index + 1 >= args.Length)
        {
            return null;
        }
        return args[++index];
    }

    public static string HelpText =>
        """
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
          --elevated-apply <计划文件>
                                 提权子进程入口：只写计划里已确认的 VoidVolker 配置
        """;
}
