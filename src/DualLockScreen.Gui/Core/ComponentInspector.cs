using System.Diagnostics;
using Microsoft.Win32;

namespace DualLockScreen.Core;

public enum StatusTone
{
    Ok,
    Warning,
    Idle,
}

/// <summary>
/// 组件的只读状态。ConfigPath 单独给出，便于界面按当前显示模式（含截图脱敏）格式化，
/// 避免把路径直接拼进 Detail 字符串里漏掉脱敏。
/// </summary>
public sealed record ComponentStatus(
    string Name,
    string Stage,
    string ConfigPath,
    string Note,
    string Badge,
    StatusTone Tone);

/// <summary>只读检测两个上游组件是否就绪：程序、配置、后台服务。不修改任何状态。</summary>
public static class ComponentInspector
{
    private const string MicrozelloStage = "刚锁屏时的时钟画面 · 使用原图，由该程序居中裁切";
    private const string VoidVolkerStage = "呼出密码框后的画面 · 使用裁切成副屏比例的副本";

    public static ComponentStatus InspectMicrozello(ConfigContext context)
    {
        string exePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "LockScreenWallpaper",
            "LockScreenWallpaper.exe");

        bool exeFound = File.Exists(exePath);
        bool running = ApplyService.ProcessIsRunning("LockScreenWallpaper");
        bool configFound = File.Exists(context.MicrozelloConfigPath);

        string badge;
        StatusTone tone;
        if (running && configFound)
        {
            badge = "运行中";
            tone = StatusTone.Ok;
        }
        else if (exeFound && configFound)
        {
            badge = "已安装";
            tone = StatusTone.Ok;
        }
        else if (exeFound || configFound)
        {
            badge = configFound ? "程序未运行" : "配置缺失";
            tone = StatusTone.Warning;
        }
        else
        {
            badge = "未检测到";
            tone = StatusTone.Idle;
        }

        string note = configFound
            ? (running ? "进程运行中" : "进程未运行")
            : "未找到配置文件，请先安装并运行一次";

        return new ComponentStatus(
            MicrozelloConfig.ComponentName,
            MicrozelloStage,
            context.MicrozelloConfigPath,
            note,
            badge,
            tone);
    }

    public static ComponentStatus InspectVoidVolker(ConfigContext context)
    {
        bool configFound = File.Exists(context.VoidVolkerConfigPath);
        bool serviceRunning = ApplyService.ProcessIsRunning("LogonService");
        bool appInstalled = configFound || Directory.Exists(Path.GetDirectoryName(context.VoidVolkerConfigPath) ?? string.Empty);

        string badge;
        StatusTone tone;
        if (!appInstalled)
        {
            badge = "未检测到";
            tone = StatusTone.Idle;
        }
        else if (!configFound)
        {
            badge = "配置缺失";
            tone = StatusTone.Warning;
        }
        else if (serviceRunning)
        {
            badge = "服务运行中";
            tone = StatusTone.Ok;
        }
        else
        {
            badge = "服务未运行";
            tone = StatusTone.Warning;
        }

        string note = configFound
            ? ("Logon Service " + (serviceRunning ? "运行中" : "未运行") + " · 写入需管理员授权")
            : "未找到配置文件，请先安装并保存一次壁纸";

        return new ComponentStatus(
            VoidVolkerConfig.ComponentName,
            VoidVolkerStage,
            context.VoidVolkerConfigPath,
            note,
            badge,
            tone);
    }

    /// <summary>
    /// 读取系统版本，用于界面注明验证范围。
    /// Windows 11 的注册表 ProductName 仍是 "Windows 10 ..."（历史遗留），
    /// 所以主版本按 build 号判断（22000 起为 Windows 11），版本号优先用 DisplayVersion。
    /// </summary>
    public static string DescribeWindows()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? displayVersion = key?.GetValue("DisplayVersion") as string;
            string? buildText = key?.GetValue("CurrentBuildNumber") as string;

            if (!int.TryParse(buildText, out int build) || build <= 0)
            {
                return Environment.OSVersion.VersionString;
            }

            string product = build >= 22000 ? "Windows 11" : "Windows 10";
            string release = string.IsNullOrWhiteSpace(displayVersion) ? ReleaseFromBuild(build) : displayVersion!;
            string suffix = string.IsNullOrWhiteSpace(release) ? $"build {build}" : $"{release} (build {build})";
            return $"{product} {suffix}";
        }
        catch
        {
            return Environment.OSVersion.VersionString;
        }
    }

    /// <summary>DisplayVersion 缺失时按 build 号回退到对应版本名。</summary>
    private static string ReleaseFromBuild(int build) => build switch
    {
        >= 26200 => "25H2",
        >= 26100 => "24H2",
        >= 22631 => "23H2",
        >= 22621 => "22H2",
        >= 22000 => "21H2",
        _ => string.Empty,
    };

    public static string DescribeProcess(string name)
    {
        var processes = Process.GetProcessesByName(name);
        return processes.Length == 0 ? "未运行" : "运行中";
    }
}
