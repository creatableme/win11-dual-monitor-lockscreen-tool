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

        ApplicationConfiguration.Initialize();

        if (options.ApplyCheck)
        {
            NativeMethods.AttachConsole();
            return ApplyCheckCommand.Run(options);
        }

        Application.Run(new MainForm(options));
        return 0;
    }
}
