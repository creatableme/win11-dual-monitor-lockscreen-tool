using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DualLockScreen.Core;

public sealed record PrimarySetResult(bool Available, string Message, string Detail);

/// <summary>
/// 主屏锁屏图的可行性验证。
///
/// Windows 里能改锁屏图的公开接口是 Windows.System.UserProfile.LockScreen.SetImageFileAsync。
/// 它要求进程具有包标识（MSIX）并在清单里声明 userProfile 能力；传统 Win32 桌面进程调用会被
/// 系统以 E_ACCESSDENIED 拒绝。本工具是免安装的桌面程序，没有包标识，因此这里先做前置条件判定：
/// 判定为不满足时直接给出「接口不可用」，不再发起注定失败的写入，并把用户引导到系统设置。
/// 这样界面上显示的是验证结论，而不是一次失败的调用堆栈。
/// </summary>
public static class PrimaryLockScreen
{
    private const int AppModelErrorNoPackage = 15700;

    public static PrimarySetResult Probe()
    {
        string build = Environment.OSVersion.Version.Build.ToString();

        if (!HasPackageIdentity(out string identityDetail))
        {
            return new PrimarySetResult(
                false,
                "Windows 公开接口不可用，主屏需要手动设置",
                $"LockScreen.SetImageFileAsync 只对具有 MSIX 包标识、且声明了 userProfile 能力的进程开放。"
                + $"当前进程为传统桌面程序（{identityDetail}，Windows build {build}），调用会被系统拒绝（E_ACCESSDENIED），"
                + "因此不发起写入。请用「打开 Windows 锁屏设置」手动指定主屏图片。");
        }

        return new PrimarySetResult(
            false,
            "检测到包标识，但第一轮未打包 WinRT 投影",
            $"进程具有包标识（{identityDetail}），但本版本按传统桌面程序编译，未引用 Windows SDK 的 WinRT 投影，"
            + "无法直接调用 LockScreen API。请用「打开 Windows 锁屏设置」为主屏选图。");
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

    private static bool HasPackageIdentity(out string detail)
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        if (result == AppModelErrorNoPackage)
        {
            detail = "APPMODEL_ERROR_NO_PACKAGE 15700";
            return false;
        }

        if (result == 0 || result == 122)
        {
            detail = "GetCurrentPackageFullName 成功";
            return true;
        }

        detail = $"GetCurrentPackageFullName 返回 {result}";
        return false;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);
}
