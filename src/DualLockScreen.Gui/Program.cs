using DualLockScreen.Core;

namespace DualLockScreen;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        CliOptions options = CliOptions.Parse(args);

        if (options.ShowHelp)
        {
            NativeMethods.AttachConsole();
            Console.WriteLine(CliOptions.HelpText);
            return 0;
        }

        // 提权子进程入口：不初始化界面，只把固定路径的 VoidVolker 配置指向给定裁切图。
        // 这里刻意只传壁纸路径；--config-root 会被提权端拒绝，测试一律走普通权限路径。
        if (options.ElevatedMode)
        {
            NativeMethods.AttachConsole();
            return ElevatedConfigWriter.Run(options.ElevatedWallpaperPath ?? string.Empty, options.ConfigRoot);
        }

        // 安装器后置步骤：以当前登录用户身份写配置 / 启动项并拉起托盘进程。
        if (!string.IsNullOrWhiteSpace(options.UserSetupPath))
        {
            return UserStateSetup.Run(options.UserSetupPath!, options.MicrozelloPath ?? string.Empty);
        }

        ApplicationConfiguration.Initialize();

        // 验证/截图/提权入口可以并行运行；普通界面只允许一个实例，
        // 重复启动时广播激活消息后立即退出，由已运行窗口负责恢复。
        bool headless = options.ApplyCheck
            || options.ElevatedMode
            || !string.IsNullOrWhiteSpace(options.ScreenshotPath);
        Mutex? instanceMutex = null;
        if (!headless)
        {
            instanceMutex = SingleInstance.TryAcquire();
            if (instanceMutex is null)
            {
                SingleInstance.ActivateExisting();
                return 0;
            }
        }

        try
        {
            if (options.ApplyCheck)
            {
                NativeMethods.AttachConsole();
                return ApplyCheckCommand.Run(options);
            }

            Application.Run(new MainForm(options));
            return 0;
        }
        finally
        {
            if (instanceMutex is not null)
            {
                instanceMutex.ReleaseMutex();
                instanceMutex.Dispose();
            }
        }
    }
}
