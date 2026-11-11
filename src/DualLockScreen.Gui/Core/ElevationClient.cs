using System.ComponentModel;
using System.Diagnostics;

namespace DualLockScreen.Core;

/// <summary>
/// 提权结果。
/// ResultLost 表示"子进程没有给出可信退出码"，调用方必须去读实际配置再判断。
/// MayStillBeRunning 表示"无法确认子进程已经结束"（超时且终止失败），
/// 这时子进程可能稍后仍会提交配置，调用方不得删除它可能引用的文件，也不得宣称已完整回滚。
/// </summary>
public sealed record ElevationResult(bool Ok, bool Cancelled, bool ResultLost, bool MayStillBeRunning, string Detail);

public interface IElevationRunner
{
    ElevationResult Run(string wallpaperPath);
}

/// <summary>
/// 通过 UAC 拉起一次提权子进程，只传一个裁切图路径。
/// 不传 --config-root、不传目标路径、不写结果文件；结果只认退出码。
/// </summary>
internal sealed class ElevationClient : IElevationRunner
{
    private const int ErrorCancelled = 1223;
    private const int TimeoutMilliseconds = 120_000;

    public ElevationResult Run(string wallpaperPath)
    {
        string? executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            return new ElevationResult(false, false, false, false, "无法定位当前可执行文件，未发起提权。");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add(ElevatedConfigWriter.Argument);
        startInfo.ArgumentList.Add(wallpaperPath);

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return new ElevationResult(false, true, false, false, "用户拒绝了管理员授权");
        }
        catch (Exception ex)
        {
            return new ElevationResult(false, false, false, false, "无法启动提权进程：" + ex.Message);
        }

        if (process is null)
        {
            return new ElevationResult(false, false, false, false, "无法启动提权进程。");
        }

        using (process)
        {
            if (!process.WaitForExit(TimeoutMilliseconds))
            {
                // 超时后必须确认进程是否真的结束了：没结束就不能当它已经停手。
                bool exitConfirmed = false;
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 终止失败也继续尝试确认状态。
                }

                try
                {
                    exitConfirmed = process.WaitForExit(5000);
                }
                catch
                {
                    exitConfirmed = false;
                }

                return exitConfirmed
                    ? new ElevationResult(false, false, true, false, "提权子进程超时，已终止但未取得结果")
                    : new ElevationResult(false, false, true, true, "提权子进程超时且未能确认结束，状态未知");
            }

            return MapExitCode(process.ExitCode);
        }
    }

    private static ElevationResult MapExitCode(int exitCode) => exitCode switch
    {
        ElevatedConfigWriter.ExitOk => new ElevationResult(true, false, false, false, string.Empty),
        ElevatedConfigWriter.ExitRejectedRequest => new ElevationResult(false, false, false, false, "提权端拒绝了写入请求（裁切图路径不在允许范围）"),
        ElevatedConfigWriter.ExitConfigInvalid => new ElevationResult(false, false, false, false, "提权端未能读取或解析 VoidVolker 配置"),
        ElevatedConfigWriter.ExitWriteFailedRestored => new ElevationResult(false, false, false, false, "提权端写入失败，已恢复原配置"),
        ElevatedConfigWriter.ExitWriteFailedNotRestored => new ElevationResult(false, false, false, false, "提权端写入失败且未能恢复原配置"),
        ElevatedConfigWriter.ExitRejectedConfigRoot => new ElevationResult(false, false, false, false, "提权端拒绝了测试目录参数"),
        _ => new ElevationResult(false, false, true, false, $"提权子进程异常退出（退出码 {exitCode}），结果未知"),
    };
}
