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

        // 提权子进程入口：不初始化界面，只按计划写一处配置。
        if (!string.IsNullOrWhiteSpace(options.ElevatedApplyPath))
        {
            NativeMethods.AttachConsole();
            return ElevatedConfigWriter.Run(options.ElevatedApplyPath, options.ConfigRoot);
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
