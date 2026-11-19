using System.Diagnostics;
using Windows.Storage;
using Windows.System.UserProfile;

namespace DualLockScreen.Core;

public enum PrimarySetState
{
    /// <summary>设置完成，且读回路径与原图一致。</summary>
    Success,

    /// <summary>接口调用返回了，但读回路径与原图不一致或读不到，无法确认是否生效。</summary>
    Unconfirmed,

    /// <summary>接口调用抛出异常，主屏没有确认修改。</summary>
    Error,
}

public sealed record PrimarySetResult(PrimarySetState State, string Message, string Detail)
{
    public bool IsSuccess => State == PrimarySetState.Success;

    public bool IsUnconfirmed => State == PrimarySetState.Unconfirmed;

    public bool IsError => State == PrimarySetState.Error;
}

/// <summary>主屏锁屏图的只读结果。Path 为空表示没有读到本地文件。</summary>
public sealed record PrimaryReadResult(bool Ok, string? Path, string Detail);

/// <summary>
/// 主屏锁屏图：调用 Windows.System.UserProfile.LockScreen。
///
/// 实测 Windows 11 25H2（build 26200）上，免安装的传统桌面进程也能调用成功，
/// 不需要 MSIX 包标识；是否可用以实际调用结果为准。
/// WinRT 的异步调用统一放到线程池（MTA）执行，界面只 await 结果，不阻塞消息循环。
/// </summary>
public static class PrimaryLockScreen
{
    /// <summary>
    /// 只读检查：读取当前主屏锁屏图路径，不测试写入。
    /// 成功只代表接口可读，不代表 SetImageFileAsync 一定能写。
    /// </summary>
    public static async Task<PrimarySetResult> ProbeAsync()
    {
        try
        {
            return await Task.Run(() =>
            {
                Uri? current = LockScreen.OriginalImageFile;
                return new PrimarySetResult(
                    PrimarySetState.Success,
                    "LockScreen 接口可读",
                    current is null
                        ? "仅读取当前壁纸，未读到路径；未测试写入。"
                        : "仅读取当前壁纸，未测试写入；当前：" + current);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new PrimarySetResult(
                PrimarySetState.Error,
                "主屏锁屏图读取失败",
                $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
        }
    }

    public static PrimarySetResult Probe() => ProbeAsync().GetAwaiter().GetResult();

    /// <summary>
    /// 只读读取当前主屏锁屏图，不调用任何写入接口。
    /// 没有设置图片、接口不可用、路径不是本地文件都如实返回，供界面显示“当前配置”。
    /// </summary>
    public static async Task<PrimaryReadResult> ReadCurrentImageAsync()
    {
        try
        {
            return await Task.Run(() =>
            {
                Uri? current = LockScreen.OriginalImageFile;
                if (current is null)
                {
                    return new PrimaryReadResult(true, null, "当前没有设置锁屏图。");
                }

                string? localPath = null;
                try
                {
                    localPath = current.LocalPath;
                }
                catch
                {
                    // 非文件 URI（例如主题包）没有本地路径。
                }

                return string.IsNullOrWhiteSpace(localPath)
                    ? new PrimaryReadResult(true, null, "当前锁屏图不是本地文件：" + current)
                    : new PrimaryReadResult(true, localPath, "当前：" + localPath);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new PrimaryReadResult(
                false,
                null,
                $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
        }
    }

    /// <summary>
    /// 把主屏锁屏图设置为指定原图。调用完成后读回 OriginalImageFile，
    /// 只有读回路径与原图一致才算 Success；读回不一致或读不到返回 Unconfirmed。
    /// </summary>
    public static async Task<PrimarySetResult> SetImageAsync(string path)
    {
        string fullPath = Path.GetFullPath(path);
        try
        {
            return await Task.Run(async () =>
            {
                StorageFile file = await StorageFile.GetFileFromPathAsync(fullPath);
                await LockScreen.SetImageFileAsync(file);

                Uri? current;
                try
                {
                    current = LockScreen.OriginalImageFile;
                }
                catch (Exception ex)
                {
                    return new PrimarySetResult(
                        PrimarySetState.Unconfirmed,
                        "主屏接口调用完成，但未能确认",
                        "读取当前锁屏图失败：" + $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
                }

                string? readback = null;
                try
                {
                    readback = current?.LocalPath;
                }
                catch
                {
                    // 非文件 URI 时 LocalPath 会抛异常，按读回不一致处理。
                }

                return ClassifyReadback(fullPath, readback);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new PrimarySetResult(
                PrimarySetState.Error,
                "主屏锁屏图设置失败",
                $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}");
        }
    }

    public static PrimarySetResult SetImage(string path) => SetImageAsync(path).GetAwaiter().GetResult();

    /// <summary>
    /// 读回判定：只有路径完全一致才算成功。供设置流程和自检共用。
    /// </summary>
    public static PrimarySetResult ClassifyReadback(string expectedPath, string? readbackPath)
    {
        string expected = Path.GetFullPath(expectedPath);
        if (string.IsNullOrWhiteSpace(readbackPath))
        {
            return new PrimarySetResult(
                PrimarySetState.Unconfirmed,
                "主屏接口调用完成，但未能确认",
                $"原图：{expected}；读回：空。无法确认主屏是否已切换。");
        }

        string actual;
        try
        {
            actual = Path.GetFullPath(readbackPath);
        }
        catch (Exception ex)
        {
            return new PrimarySetResult(
                PrimarySetState.Unconfirmed,
                "主屏接口调用完成，但未能确认",
                $"原图：{expected}；读回路径无法解析：{readbackPath}（{ex.Message}）。");
        }

        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            return new PrimarySetResult(
                PrimarySetState.Unconfirmed,
                "主屏接口调用完成，但未能确认",
                $"原图：{expected}；读回：{actual}。路径不一致，不能确认主屏已切换。");
        }

        return new PrimarySetResult(
            PrimarySetState.Success,
            "主屏锁屏图已设置并确认",
            "读回一致：" + actual);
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
