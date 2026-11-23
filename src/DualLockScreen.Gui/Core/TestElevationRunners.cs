namespace DualLockScreen.Core;

/// <summary>
/// 仅验证用的提权替身：只有 --config-root 临时配置 + 显式 --test-elevation 才会被 MainForm 注入。
/// 正式运行（不带 --config-root）一律走 ElevationClient 的真实提权链路，不经过这里。
/// </summary>
internal sealed class CancelElevationRunner : IElevationRunner
{
    public ElevationResult Run(string wallpaperPath) =>
        new(false, true, false, false, "模拟：用户拒绝了管理员授权");
}

/// <summary>拒绝授权的同时把 Microzello 配置设为只读，让取消后的回滚必然失败。</summary>
internal sealed class CancelWithRollbackFailureRunner : IElevationRunner
{
    private readonly string _microPath;

    public CancelWithRollbackFailureRunner(string microPath) => _microPath = microPath;

    public ElevationResult Run(string wallpaperPath)
    {
        try
        {
            File.SetAttributes(_microPath, File.GetAttributes(_microPath) | FileAttributes.ReadOnly);
        }
        catch
        {
            // 属性设置失败时仍按取消返回；验收以界面是否如实点名未恢复文件为准。
        }

        return new ElevationResult(false, true, false, false, "模拟：用户拒绝了管理员授权，且回滚目标不可写");
    }
}

/// <summary>
/// 首次提权写入失败（副屏失败但主屏仍继续），后续调用按真实提权端语义写入 VoidVolker 配置。
/// 用于验证「一屏成功、另一屏失败后只改选失败的一侧」不会重写成功侧。
/// </summary>
internal sealed class FailOnceElevationRunner : IElevationRunner
{
    private readonly ConfigContext _context;
    private int _calls;

    public FailOnceElevationRunner(ConfigContext context) => _context = context;

    public ElevationResult Run(string wallpaperPath)
    {
        if (++_calls == 1)
        {
            return new ElevationResult(false, false, false, false, "模拟：提权子进程首次写入失败");
        }

        string raw = JsonConfigDocument.ReadRaw(_context.VoidVolkerConfigPath) ?? string.Empty;
        JsonConfigDocument.WriteAtomic(_context.VoidVolkerConfigPath, VoidVolkerConfig.Compose(raw, wallpaperPath));
        return new ElevationResult(true, false, false, false, string.Empty);
    }
}
