using System.Text;

namespace DualLockScreen.Core;

/// <summary>
/// 提权子进程：把「固定路径的 VoidVolker 配置」里的 wallpaper / wallpaperMode 改成指定裁切图。
///
/// 这一层只信任自己的推导结果，不信任命令行里除壁纸路径以外的任何东西：
/// - 目标路径固定为 %ProgramData%\VoidVolker\LockScreen\settings.json，不接受 --config-root；
/// - 只接收一个已存在的、位于固定输出目录内的 PNG 路径，不接收 target / resultPath / 整份替换 JSON；
/// - 自己读取当前配置，只改 wallpaper 与 wallpaperMode，其余字段原样保留；
/// - 结果通过退出码返回，由普通进程读回实际配置核对。
/// </summary>
public static class ElevatedConfigWriter
{
    public const string Argument = "--elevated-set-wallpaper";

    // 退出码：普通进程据此判断结果，不依赖任何结果文件。
    public const int ExitOk = 0;
    public const int ExitRejectedRequest = 2;
    public const int ExitConfigInvalid = 3;
    public const int ExitWriteFailedRestored = 4;
    public const int ExitWriteFailedNotRestored = 5;
    public const int ExitRejectedConfigRoot = 9;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static int Run(string wallpaperPath, string? configRoot)
    {
        // 测试目录不允许走生产提权入口，直接拒绝。
        if (!string.IsNullOrWhiteSpace(configRoot))
        {
            Console.WriteLine("[拒绝] 提权入口不接受 --config-root。测试请走普通权限路径。");
            return ExitRejectedConfigRoot;
        }

        string target = ConfigContext.ProductionVoidVolkerConfigPath;

        if (!ValidateRequest(wallpaperPath, out string requestError))
        {
            Console.WriteLine("[拒绝] " + requestError);
            return ExitRejectedRequest;
        }

        if (!File.Exists(target))
        {
            Console.WriteLine("[失败] 配置文件不存在：" + target);
            return ExitConfigInvalid;
        }

        string current;
        string updated;
        try
        {
            current = JsonConfigDocument.ReadRaw(target) ?? string.Empty;
            // 只更新 wallpaper 与 wallpaperMode，其余字段（screens、locale 等）原样保留。
            updated = VoidVolkerConfig.Compose(current, wallpaperPath);
        }
        catch (Exception ex)
        {
            Console.WriteLine("[失败] 配置无法解析，未写入：" + ex.Message);
            return ExitConfigInvalid;
        }

        try
        {
            JsonConfigDocument.WriteAtomic(target, updated);
        }
        catch (Exception ex)
        {
            Console.WriteLine("[失败] 写入失败：" + ex.Message);
            return RestoreOrReport(target, current);
        }

        if (!VoidVolkerConfig.Verify(target, wallpaperPath, out string verifyDetail))
        {
            Console.WriteLine("[失败] 读回校验未通过：" + verifyDetail);
            return RestoreOrReport(target, current);
        }

        Console.WriteLine("[OK] 已更新 " + target);
        return ExitOk;
    }

    /// <summary>写入失败或校验失败时把配置恢复成原文；恢复也失败就明确回报。</summary>
    private static int RestoreOrReport(string target, string originalContent)
    {
        try
        {
            JsonConfigDocument.WriteAtomic(target, originalContent);
            Console.WriteLine("[失败] 已恢复原配置");
            return ExitWriteFailedRestored;
        }
        catch (Exception restoreError)
        {
            Console.WriteLine("[失败] 恢复原配置失败：" + restoreError.Message);
            return ExitWriteFailedNotRestored;
        }
    }

    /// <summary>
    /// 请求校验：绝对路径、位于固定输出目录内、扩展名 .png、文件存在、PNG 签名正确。
    /// 任何一条不满足都不进入写配置阶段。
    /// </summary>
    private static bool ValidateRequest(string wallpaperPath, out string error)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath))
        {
            error = "缺少壁纸路径参数";
            return false;
        }

        if (!Path.IsPathFullyQualified(wallpaperPath))
        {
            error = "壁纸路径必须是绝对路径：" + wallpaperPath;
            return false;
        }

        string full = Path.GetFullPath(wallpaperPath);
        string allowedRoot = ConfigContext.ProductionFittedDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(allowedRoot, StringComparison.OrdinalIgnoreCase))
        {
            error = "壁纸路径不在固定输出目录内：" + allowedRoot;
            return false;
        }

        if (!string.Equals(Path.GetExtension(full), ".png", StringComparison.OrdinalIgnoreCase))
        {
            error = "只接受 PNG 裁切副本：" + full;
            return false;
        }

        if (!File.Exists(full))
        {
            error = "壁纸文件不存在：" + full;
            return false;
        }

        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> signature = stackalloc byte[PngSignature.Length];
            int read = stream.Read(signature);
            if (read != PngSignature.Length || !signature.SequenceEqual(PngSignature))
            {
                error = "文件不是有效的 PNG：" + full;
                return false;
            }
        }
        catch (Exception ex)
        {
            error = "无法读取壁纸文件：" + ex.Message;
            return false;
        }

        error = string.Empty;
        return true;
    }
}
