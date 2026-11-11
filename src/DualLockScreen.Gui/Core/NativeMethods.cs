using System.Runtime.InteropServices;

namespace DualLockScreen.Core;

internal static class NativeMethods
{
    private const int AttachParentProcess = -1;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    public const uint PrintWindowRenderFullContent = 0x00000002;

    /// <summary>调用 Windows 公开的锁屏命令（等价于 Win+L）。</summary>
    public static bool Lock()
    {
        return LockWorkStation();
    }

    /// <summary>WinExe 没有控制台；带命令行参数运行时附着到调用它的终端，便于输出验证结果。</summary>
    public static void AttachConsole()
    {
        if (!AttachConsole(AttachParentProcess))
        {
            return;
        }

        var writer = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        Console.SetOut(writer);
        var errorWriter = new StreamWriter(Console.OpenStandardError()) { AutoFlush = true };
        Console.SetError(errorWriter);
    }
}
