using System.Diagnostics;

namespace DualLockScreen.Core;

public enum StartupCheckState
{
    Ready,
    NotReady,
    Unconfirmed,
}

/// <summary>一条启动预检问题。Unconfirmed 表示存在但读不到/无法判断，不是“缺失”。</summary>
public sealed record StartupCheckIssue(string Area, string Summary, string NextStep, bool Unconfirmed);

/// <summary>
/// 启动预检结果。只描述“是否具备应用条件”，不代表已经验证换图或锁屏效果。
/// Summary 用于顶部状态行，Detail 用于下一步提示，Details 用于诊断详情逐项展示。
/// </summary>
public sealed record StartupCheckResult(
    StartupCheckState State,
    string Summary,
    string Detail,
    IReadOnlyList<string> Details,
    IReadOnlyList<StartupCheckIssue> Issues)
{
    public bool IsReady => State == StartupCheckState.Ready;
}

/// <summary>
/// 启动时的只读预检：双屏扩展环境 + 两个副屏组件及配置。
/// 不写配置、不生成裁切图、不弹 UAC、不启动组件、不锁屏。
/// </summary>
public static class StartupCheck
{
    public static StartupCheckResult Run(
        ConfigContext context,
        IReadOnlyList<DisplayInfo> displays,
        DisplayInfo? primary,
        DisplayInfo? secondary,
        IReadOnlyList<DisplayInfo> secondaryCandidates,
        string? displayLoadError)
    {
        var issues = new List<StartupCheckIssue>();
        var details = new List<string>();

        CheckDisplays(displays, primary, secondary, secondaryCandidates, displayLoadError, issues, details);
        CheckMicrozello(context, issues, details);
        CheckVoidVolker(context, issues, details);

        var blocking = issues.Where(i => !i.Unconfirmed).ToList();
        var unconfirmed = issues.Where(i => i.Unconfirmed).ToList();

        if (blocking.Count == 0 && unconfirmed.Count == 0)
        {
            return new StartupCheckResult(
                StartupCheckState.Ready,
                "双屏已就绪",
                "预检通过；选择图片后可应用。锁屏效果需自行验证。",
                details,
                issues);
        }

        if (blocking.Count > 0)
        {
            string detail = blocking[0].NextStep;
            int extra = blocking.Count - 1 + unconfirmed.Count;
            if (extra > 0)
            {
                detail += $"（另有 {extra} 项，详情见诊断）";
            }

            return new StartupCheckResult(
                StartupCheckState.NotReady,
                blocking[0].Summary,
                detail,
                details,
                issues);
        }

        string unconfirmedDetail = unconfirmed[0].NextStep;
        if (unconfirmed.Count > 1)
        {
            unconfirmedDetail += $"（另有 {unconfirmed.Count - 1} 项无法确认，详情见诊断）";
        }

        return new StartupCheckResult(
            StartupCheckState.Unconfirmed,
            unconfirmed.Count == 1 ? unconfirmed[0].Summary : "部分状态无法确认",
            unconfirmedDetail,
            details,
            issues);
    }

    private static void CheckDisplays(
        IReadOnlyList<DisplayInfo> displays,
        DisplayInfo? primary,
        DisplayInfo? secondary,
        IReadOnlyList<DisplayInfo> secondaryCandidates,
        string? displayLoadError,
        List<StartupCheckIssue> issues,
        List<string> details)
    {
        if (!string.IsNullOrWhiteSpace(displayLoadError))
        {
            issues.Add(new StartupCheckIssue(
                "显示器",
                "无法确认显示器状态",
                "请重新检查或重启界面。",
                Unconfirmed: true));
            details.Add("显示器：无法确认（" + displayLoadError + "）");
            return;
        }

        if (displays.Count == 0)
        {
            issues.Add(new StartupCheckIssue(
                "显示器",
                "未检测到显示器",
                "请检查显示器连接后重新检查。",
                Unconfirmed: false));
            details.Add("显示器：未检测到");
            return;
        }

        if (primary is null)
        {
            issues.Add(new StartupCheckIssue(
                "显示器",
                "无法确认主屏",
                "Windows 没有返回主屏信息，请重新检查。",
                Unconfirmed: true));
            details.Add("显示器：无法确认主屏");
        }

        if (secondary is null)
        {
            issues.Add(new StartupCheckIssue(
                "显示器",
                "未检测到副屏",
                "请在「设置 → 系统 → 显示」选择「扩展这些显示器」，确认副屏已连接。",
                Unconfirmed: false));
            details.Add("显示器：未检测到副屏");
            return;
        }

        if (secondaryCandidates.Count > 1)
        {
            issues.Add(new StartupCheckIssue(
                "显示器",
                $"检测到 {secondaryCandidates.Count} 台副屏",
                "第一轮仅支持单副屏，请先断开多余显示器。",
                Unconfirmed: false));
        }

        details.Add(
            $"显示器：{displays.Count} 台 · {((displays.Count > 1) ? "扩展模式" : "单屏模式")}"
            + (primary is null ? string.Empty : $" · 主屏 {primary.Summary}")
            + $" · 副屏 {secondary.Summary}");
    }

    private static void CheckMicrozello(
        ConfigContext context, List<StartupCheckIssue> issues, List<string> details)
    {
        string exePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "LockScreenWallpaper",
            "LockScreenWallpaper.exe");
        bool exeFound = File.Exists(exePath);
        string configPath = context.MicrozelloConfigPath;
        bool configFound = File.Exists(configPath);

        if (!configFound)
        {
            bool componentKnown = exeFound;
            issues.Add(new StartupCheckIssue(
                "时钟组件",
                componentKnown ? "时钟组件配置缺失" : "未检测到时钟组件",
                componentKnown
                    ? "请先启动一次 LockScreenWallpaper 生成配置，或重新运行安装器修复。"
                    : "请安装 Microzello（LockScreenWallpaper）后重新检查。",
                Unconfirmed: false));
            details.Add("时钟组件：" + (componentKnown ? "配置缺失" : "未检测到"));
            return;
        }

        if (!exeFound)
        {
            issues.Add(new StartupCheckIssue(
                "时钟组件",
                "时钟组件未安装完整",
                "配置存在但未找到 LockScreenWallpaper.exe，请修复安装。",
                Unconfirmed: false));
            details.Add("时钟组件：未找到程序（配置存在）");
            return;
        }

        string? configError = TryReadConfig(configPath);
        if (configError is not null)
        {
            issues.Add(new StartupCheckIssue(
                "时钟组件",
                "无法确认时钟组件配置",
                "请检查配置文件的读取权限或 JSON 内容。",
                Unconfirmed: true));
            details.Add("时钟组件：无法确认配置（" + configError + "）");
            return;
        }

        bool? running = TryProcessRunning("LockScreenWallpaper");
        if (running is null)
        {
            issues.Add(new StartupCheckIssue(
                "时钟组件",
                "无法确认时钟组件运行状态",
                "读取进程状态失败，请重新检查。",
                Unconfirmed: true));
            details.Add("时钟组件：无法确认运行状态");
            return;
        }

        if (running == false)
        {
            issues.Add(new StartupCheckIssue(
                "时钟组件",
                "时钟组件未运行",
                "请从开始菜单启动 LockScreenWallpaper，或重启后台托盘。",
                Unconfirmed: false));
            details.Add("时钟组件：配置可读，但进程未运行");
            return;
        }

        details.Add("时钟组件：运行中 · 配置可读");
    }

    private static void CheckVoidVolker(
        ConfigContext context, List<StartupCheckIssue> issues, List<string> details)
    {
        string configPath = context.VoidVolkerConfigPath;
        bool configFound = File.Exists(configPath);
        string logonExe = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "VoidVolker",
            "LockScreen",
            "LogonService",
            "LogonService.exe");
        bool logonExeFound = File.Exists(logonExe);
        bool directoryFound = Directory.Exists(Path.GetDirectoryName(configPath) ?? string.Empty);

        if (!configFound)
        {
            bool componentKnown = logonExeFound || directoryFound;
            issues.Add(new StartupCheckIssue(
                "密码框组件",
                componentKnown ? "密码框组件配置缺失" : "未检测到密码框组件",
                componentKnown
                    ? "请先保存一次壁纸生成配置，或重新运行安装器修复。"
                    : "请安装 VoidVolker LockScreen 后重新检查。",
                Unconfirmed: false));
            details.Add("密码框组件：" + (componentKnown ? "配置缺失" : "未检测到"));
            return;
        }

        string? configError = TryReadConfig(configPath);
        if (configError is not null)
        {
            issues.Add(new StartupCheckIssue(
                "密码框组件",
                "无法确认密码框组件配置",
                "请检查配置文件的读取权限或 JSON 内容。",
                Unconfirmed: true));
            details.Add("密码框组件：无法确认配置（" + configError + "）");
            return;
        }

        if (!logonExeFound)
        {
            issues.Add(new StartupCheckIssue(
                "密码框组件",
                "密码框组件未安装完整",
                "未找到 LogonService.exe，请修复安装。",
                Unconfirmed: false));
            details.Add("密码框组件：未找到 LogonService.exe");
            return;
        }

        bool? running = TryProcessRunning("LogonService");
        if (running is null)
        {
            issues.Add(new StartupCheckIssue(
                "密码框组件",
                "无法确认密码框服务状态",
                "读取服务进程状态失败，请重新检查。",
                Unconfirmed: true));
            details.Add("密码框组件：无法确认服务状态");
            return;
        }

        if (running == false)
        {
            issues.Add(new StartupCheckIssue(
                "密码框组件",
                "密码框服务未运行",
                "请在服务管理器中启动 LogonService，或重新运行安装器修复。",
                Unconfirmed: false));
            details.Add("密码框组件：配置可读，但 LogonService 未运行");
            return;
        }

        details.Add("密码框组件：服务运行中 · 配置可读");
    }

    private static string? TryReadConfig(string path)
    {
        try
        {
            string? raw = JsonConfigDocument.ReadRaw(path);
            if (raw is null)
            {
                return "文件在检查时不存在";
            }

            JsonConfigDocument.Parse(raw, path);
            return null;
        }
        catch (Exception ex)
        {
            // 异常消息可能带完整路径；顶部提示不展示路径，诊断里也只保留文件名。
            return ex.Message.Replace(path, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool? TryProcessRunning(string name)
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (Process process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch
        {
            return null;
        }
    }
}
