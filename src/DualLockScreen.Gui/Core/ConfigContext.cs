namespace DualLockScreen.Core;

/// <summary>
/// 两处配置文件的定位逻辑。
///
/// 生产路径是**固定**的：不再扫描 ProgramData 找"看起来像 LockScreen"的目录，
/// 因为提权写入必须落到一个可预期、可核验的目标上。
/// 带 --config-root 时整体重定向到临时目录，只用于测试，且这条路径永远不提权。
/// </summary>
public sealed class ConfigContext
{
    private readonly string? _rootOverride;

    public ConfigContext(string? rootOverride = null, string? testPrimaryStatePath = null)
    {
        _rootOverride = string.IsNullOrWhiteSpace(rootOverride) ? null : Path.GetFullPath(rootOverride);
        TestPrimaryStatePath = string.IsNullOrWhiteSpace(testPrimaryStatePath)
            ? null
            : Path.GetFullPath(testPrimaryStatePath);
    }

    /// <summary>
    /// 仅测试用：临时配置模式下，用这个文件模拟 Windows 当前主屏锁屏图。
    /// 生产模式忽略；不会读写真实锁屏图。
    /// </summary>
    public string? TestPrimaryStatePath { get; }

    /// <summary>true 表示当前写入的是临时测试目录，不会影响本机真实配置。</summary>
    public bool IsTemporary => _rootOverride is not null;

    /// <summary>临时配置根目录；为 null 时使用系统真实路径。</summary>
    public string? RootOverride => _rootOverride;

    public string ModeLabel => IsTemporary ? "临时测试配置" : "系统配置";

    public string MicrozelloConfigPath => IsTemporary
        ? Path.Combine(_rootOverride!, "microzello", "settings.json")
        // Microzello 的 AppSettings：%APPDATA%\LockScreenWallpaper\settings.json
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LockScreenWallpaper", "settings.json");

    /// <summary>
    /// VoidVolker 的配置：%ProgramData%\VoidVolker\LockScreen\settings.json。
    /// 生产模式下是固定值，提权子进程也用同一份计算，不再有目录扫描回退。
    /// </summary>
    public string VoidVolkerConfigPath => IsTemporary
        ? Path.Combine(_rootOverride!, "voidvolker", "settings.json")
        : ProductionVoidVolkerConfigPath;

    public static string ProductionVoidVolkerConfigPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "VoidVolker",
        "LockScreen",
        "settings.json");

    /// <summary>生产模式下裁切副本固定输出到这里；提权端只接受这个目录内的 PNG。</summary>
    public static string ProductionFittedDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DualLockScreen",
        "fitted");

    /// <summary>裁切副本的输出目录。</summary>
    public string OutputDirectory => IsTemporary
        ? Path.Combine(_rootOverride!, "output")
        : ProductionFittedDirectory;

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
}
