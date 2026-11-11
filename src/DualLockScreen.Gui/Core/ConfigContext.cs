namespace DualLockScreen.Core;

/// <summary>
/// 两处配置文件的定位逻辑。
/// 正常模式下直接指向两个上游程序的真实路径；带 --config-root 时整体重定向到临时目录，
/// 便于在不碰系统配置的前提下验证「应用」流程。
/// </summary>
public sealed class ConfigContext
{
    private readonly string? _rootOverride;

    public ConfigContext(string? rootOverride = null)
    {
        _rootOverride = string.IsNullOrWhiteSpace(rootOverride) ? null : Path.GetFullPath(rootOverride);
    }

    /// <summary>true 表示当前写入的是临时测试目录，不会影响本机真实配置。</summary>
    public bool IsTemporary => _rootOverride is not null;

    /// <summary>临时配置根目录；为 null 时使用系统真实路径。提权子进程需要同一个根才能解析出相同目标。</summary>
    public string? RootOverride => _rootOverride;

    public string ModeLabel => IsTemporary ? "临时测试配置" : "系统配置";

    public string MicrozelloConfigPath => IsTemporary
        ? Path.Combine(_rootOverride!, "microzello", "settings.json")
        // Microzello 的 AppSettings：%APPDATA%\LockScreenWallpaper\settings.json
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LockScreenWallpaper", "settings.json");

    public string VoidVolkerConfigPath => IsTemporary
        ? Path.Combine(_rootOverride!, "voidvolker", "settings.json")
        : ResolveVoidVolkerConfigPath();

    /// <summary>副屏裁切副图的输出目录。</summary>
    public string OutputDirectory => IsTemporary
        ? Path.Combine(_rootOverride!, "output")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DualLockScreen", "fitted");

    /// <summary>
    /// 每张原图对应一个独立的裁切文件名（设备 + 尺寸 + 原图 SHA-256 前 8 位）。
    /// 这样换图时不会覆盖上一次成功应用、仍被配置引用的裁切图；同一张图重复应用则复用同一文件。
    /// </summary>
    public string BuildFittedPath(DisplayInfo secondary, string sourceImagePath)
    {
        string devicePart = secondary.DeviceName.Replace(@"\\.\", string.Empty).Replace('\\', '-').Replace('.', '-');
        string hash = Hashing.ShortSha256File(sourceImagePath);
        return Path.Combine(OutputDirectory, $"fitted-{devicePart}-{secondary.Width}x{secondary.Height}-{hash}.png");
    }

    /// <summary>
    /// VoidVolker 用 %ProgramData%\{Company}\{Product}\settings.json，
    /// 实际安装即 C:\ProgramData\VoidVolker\LockScreen\settings.json。
    /// 组合名可能随版本变化，找不到时回退为扫描 ProgramData 下的 LockScreen 目录。
    /// </summary>
    private static string ResolveVoidVolkerConfigPath()
    {
        string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string preferred = Path.Combine(common, "VoidVolker", "LockScreen", "settings.json");
        if (File.Exists(preferred))
        {
            return preferred;
        }

        try
        {
            foreach (string productDir in Directory.EnumerateDirectories(common))
            {
                if (!Path.GetFileName(productDir).Contains("LockScreen", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string candidate = Path.Combine(productDir, "settings.json");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // 枚举 ProgramData 失败时保持默认路径，由预检给出"未找到配置"的提示。
        }
        catch (IOException)
        {
        }

        return preferred;
    }
}
