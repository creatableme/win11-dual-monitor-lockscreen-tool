using System.Diagnostics;
using Windows.Storage;
using Windows.System.UserProfile;

namespace DualLockScreen.Core;

public sealed record PrimarySetResult(bool Available, string Message, string Detail);

/// <summary>
/// 主屏锁屏图：直接调用 Windows.System.UserProfile.LockScreen.SetImageFileAsync。
///
/// 实测 Windows 11 25H2（build 26200）上，免安装的传统桌面进程也能调用成功，
/// 不需要 MSIX 包标识，因此这里不再用 GetCurrentPackageFullName 做前置拦截；
/// 是否可用以实际调用结果为准。
/// WinRT 的异步调用统一放到线程池（MTA）执行，避免阻塞 WinForms 的 STA 消息循环。
/// </summary>
public static class PrimaryLockScreen
{
    public static PrimarySetResult Probe()
    {
        try
        {
            return Task.Run(() =>
            {
                Uri? current = LockScreen.OriginalImageFile;
                return new PrimarySetResult(
                    true,
                    "主屏可自动设置",
                    current is null
                        ? "LockScreen.SetImageFileAsync 可调用；当前未读到锁屏图路径。"
                        : "LockScreen.SetImageFileAsync 可调用；当前锁屏图：" + current);
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return new PrimarySetResult(
                false,
                "主屏接口不可用，请手动设置",
                $"LockScreen 调用失败：{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
        }
    }

    /// <summary>把主屏锁屏图设置为指定原图，并读回 OriginalImageFile 核对。</summary>
    public static PrimarySetResult SetImage(string path)
    {
        string fullPath = Path.GetFullPath(path);
        try
        {
            return Task.Run(async () =>
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(fullPath);
                await LockScreen.SetImageFileAsync(file);

                Uri? current = LockScreen.OriginalImageFile;
                string readback = current?.ToString() ?? "(null)";
                bool matches = current is not null
                    && string.Equals(Path.GetFullPath(current.LocalPath), fullPath, StringComparison.OrdinalIgnoreCase);

                return new PrimarySetResult(
                    true,
                    "主屏锁屏图已设置",
                    matches ? "读回一致：" + readback : "调用成功；读回路径：" + readback);
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            return new PrimarySetResult(
                false,
                "主屏锁屏图设置失败",
                $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
        }
    }

    public static bool OpenWindowsLockScreenSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:lockscreen") { UseShellExecute = true });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
